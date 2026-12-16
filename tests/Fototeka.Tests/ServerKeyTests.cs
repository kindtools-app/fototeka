using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Fototeka.Tests;

/// <summary>The per-run key: other programs on the PC (which don't have it) get nothing from the API.</summary>
public sealed class ServerKeyTests : IAsyncLifetime
{
    const string Key = "0123456789abcdef0123456789abcdef";
    readonly TempDir _data = new();
    WebApplication _app = null!;
    Library _library = null!;
    Uri _base = null!;

    public async Task InitializeAsync()
    {
        _library = new Library(_data.Path);
        _app = Program.BuildServer(_library, () => null, port: 0, key: Key);
        await _app.StartAsync();
        _base = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _data.Dispose();
    }

    HttpClient Client(CookieContainer? jar = null) =>
        new(new HttpClientHandler { CookieContainer = jar ?? new CookieContainer(), UseCookies = true }) { BaseAddress = _base };

    [Fact]
    public async Task Api_without_the_key_is_refused()
    {
        using var http = Client();
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/photos")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/photos?k=wrong")).StatusCode);
        var post = new HttpRequestMessage(HttpMethod.Post, "/api/scan") { Content = new StringContent("{}") };
        post.Headers.Add(Api.ClientHeader, "1");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(post)).StatusCode);
        // a wrong cookie does not help either
        var jar = new CookieContainer();
        jar.Add(_base, new Cookie(Program.KeyCookie(_base.Port), "wrong"));
        using var guessed = Client(jar);
        Assert.Equal(HttpStatusCode.Forbidden, (await guessed.GetAsync("/api/photos")).StatusCode);
        // the page itself (no data in it) still opens
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Window_opening_the_page_with_the_key_gets_a_cookie_for_the_api()
    {
        var jar = new CookieContainer();
        using var http = Client(jar);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/?k={Key}")).StatusCode);
        Assert.Equal(Key, jar.GetCookies(_base)[Program.KeyCookie(_base.Port)]?.Value);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/photos")).StatusCode);
        var post = new HttpRequestMessage(HttpMethod.Post, "/api/scan") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        post.Headers.Add(Api.ClientHeader, "1");
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(post)).StatusCode);
    }

    [Fact]
    public async Task Pictures_carry_the_key_in_their_address()
    {
        using var http = Client();
        // no such photo, but past the guard (404, not 403)
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/thumb/999?k={Key}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/thumb/999")).StatusCode);
    }
}

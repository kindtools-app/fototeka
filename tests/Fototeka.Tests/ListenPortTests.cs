using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fototeka.Tests;

/// <summary>Several copies (different data folders) started at the same moment: each gets a port of its own (#40).</summary>
public class ListenPortTests
{
    [Fact]
    public async Task Servers_started_at_the_same_moment_all_start_and_answer()
    {
        // a free port in place of the real one: a Fototeka running on this PC must not matter
        int wanted;
        using (var probe = ListenPort.Bind(new IPEndPoint(IPAddress.Loopback, 0))) wanted = ((IPEndPoint)probe.LocalEndPoint!).Port;

        var apps = Enumerable.Range(0, 6).Select(n =>
        {
            var b = WebApplication.CreateBuilder();
            b.WebHost.UseUrls($"http://127.0.0.1:{wanted}");
            b.WebHost.UseSockets(o => o.CreateBoundListenSocket = ListenPort.Bind);
            b.Logging.ClearProviders();
            var app = b.Build();
            app.MapGet("/", () => n.ToString());
            return app;
        }).ToList();
        try
        {
            await Task.WhenAll(apps.Select(a => Task.Run(() => a.StartAsync())));
            var urls = apps.Select(a => a.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).ToList();
            Assert.Equal(apps.Count, urls.Distinct().Count());
            Assert.Contains(urls, u => new Uri(u).Port == wanted); // the first one keeps the wanted port
            using var http = new HttpClient();
            for (int n = 0; n < urls.Count; n++) Assert.Equal(n.ToString(), await http.GetStringAsync(urls[n])); // the address is the real one
        }
        finally { foreach (var a in apps) await a.DisposeAsync(); }
    }

    [Fact]
    public void A_free_port_is_kept()
    {
        int free;
        using (var probe = ListenPort.Bind(new IPEndPoint(IPAddress.Loopback, 0))) free = ((IPEndPoint)probe.LocalEndPoint!).Port;
        using var s = ListenPort.Bind(new IPEndPoint(IPAddress.Loopback, free));
        Assert.Equal(free, ((IPEndPoint)s.LocalEndPoint!).Port);
    }
}

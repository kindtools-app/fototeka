using System.Net;
using System.Net.Http;
using Xunit;

namespace Fototeka.Tests;

/// <summary>The AI model is downloaded only on request and only the exact published files are kept (AiModel.cs, 11.12.2026).</summary>
public class AiModelTests
{
    sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<string> Asked = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            lock (Asked) Asked.Add(r.RequestUri!.ToString());
            return Task.FromResult(answer(r));
        }
    }

    static async Task<object> WaitIdle(AiModel m)
    {
        for (int i = 0; i < 200 && m.Downloading; i++) await Task.Delay(25);
        return m.State();
    }

    static string Get(object state, string name) => state.GetType().GetProperty(name)!.GetValue(state)?.ToString() ?? "";

    [Fact]
    public async Task A_file_that_is_not_the_published_one_is_rejected_and_removed()
    {
        using var d = new TempDir();
        var m = new AiModel(d.Path, "https://github.com/kindtools-app/fototeka/releases/download/models-1/");
        Assert.False(m.Ready);
        var fake = new Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[1000]) });
        m.StartDownload(() => new HttpClient(fake));
        var s = await WaitIdle(m);
        Assert.False(m.Ready);
        Assert.Contains("kontroli", Get(s, "error"));
        Assert.Empty(Directory.GetFiles(d.Path)); // no .part and no model file left
        Assert.Equal("https://github.com/kindtools-app/fototeka/releases/download/models-1/clip-vision-q8.onnx", Assert.Single(fake.Asked));
    }

    [Fact]
    public async Task No_connection_gives_a_plain_message()
    {
        using var d = new TempDir();
        var m = new AiModel(d.Path, "https://example.invalid/");
        m.StartDownload(() => new HttpClient(new Fake(_ => throw new HttpRequestException("offline"))));
        var s = await WaitIdle(m);
        Assert.Contains("internet", Get(s, "error"));
        Assert.Null(m.Delete());
    }

    [Fact]
    public void Without_the_model_nothing_is_indexed_and_a_search_says_so()
    {
        using var d = new TempDir();
        var lib = new Library(d.Path);
        using var ai = new AiIndex(lib, d.Path, (_, _) => Task.FromResult<string?>(null), new AiModel(Path.Combine(d.Path, "models")));
        ai.StartForSearch();
        Assert.False(ai.Running);
        Assert.Throws<AiIndex.ModelMissingException>(() => ai.Search("góry"));
    }
}

using Fototeka;

namespace Fototeka.Tests;

public class AiTests
{
    static readonly WordPiece Tok = new(System.Text.Encoding.UTF8.GetString(AiIndex.Resource("vocab.txt")));

    [Fact]
    public void Polish_words_tokenize_without_unknown_pieces()
    {
        foreach (var q in new[] { "góry", "zachód słońca nad morzem", "paragon ze sklepu", "Źdźbło, żółw!" })
        {
            var ids = Tok.Encode(q);
            Assert.Equal(Tok.Cls, ids[0]);
            Assert.Equal(Tok.Sep, ids[^1]);
            Assert.DoesNotContain(Tok.Unk, ids);
        }
        Assert.Equal(WordPiece.MaxLength, Tok.Encode(string.Join(' ', Enumerable.Repeat("góry", 500))).Count);
    }

    [Fact]
    public void Same_meaning_in_two_languages_gives_close_vectors()
    {
        using var tmp = new TempDir();
        var dir = tmp.Path;
        {
            var lib = new Library(dir);
            // the model is not in git: models\*.onnx of a developer copy (README: release models-1); without it, skip
            var model = ApiTests.RepoModel;
            if (!model.Ready) return;
            using var ai = new AiIndex(lib, dir, (_, _) => Task.FromResult<string?>(null), model);
            float Sim(string a, string b) => ai.EmbedText(a).Zip(ai.EmbedText(b), (x, y) => x * y).Sum();
            // (text vectors of this model all lie fairly close together: ~0.9 even for unrelated words)
            Assert.True(Sim("góry", "mountains") > Sim("góry", "a dog") + 0.04f);
            Assert.True(Sim("pies na plaży", "a dog on the beach") > Sim("pies na plaży", "a receipt from a shop") + 0.1f);
        }
    }

    [Fact]
    public void Indexing_runs_only_while_the_computer_is_idle_until_an_AI_search_was_made()
    {
        var busy = TimeSpan.FromSeconds(2);
        var away = TimeSpan.FromMinutes(5);
        // no AI search yet: start only when idle, stop an idle-started run as soon as the user is back
        Assert.Equal(AiIndex.IdleStep.None, AiIndex.Decide(searched: false, running: false, idleRun: false, busy));
        Assert.Equal(AiIndex.IdleStep.Start, AiIndex.Decide(searched: false, running: false, idleRun: false, away));
        Assert.Equal(AiIndex.IdleStep.Stop, AiIndex.Decide(searched: false, running: true, idleRun: true, busy));
        Assert.Equal(AiIndex.IdleStep.None, AiIndex.Decide(searched: false, running: true, idleRun: true, away));
        // a run asked for by an AI search is never stopped, and the idle check leaves it alone
        Assert.Equal(AiIndex.IdleStep.None, AiIndex.Decide(searched: true, running: true, idleRun: false, busy));
        Assert.Equal(AiIndex.IdleStep.None, AiIndex.Decide(searched: true, running: false, idleRun: false, away));
    }
}

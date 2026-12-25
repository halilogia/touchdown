using System.Text.Encodings.Web;
using System.Text.Json;

namespace Touchdown.GameBench;

internal sealed record GameResult(string Game, string Model, string State, int DonePercent, string Score, string Ending, int Turns, double Cost, double Seconds);

/// <summary>Lets Touchdown play one practice game of the bench and reads how it ended.</summary>
internal static class GameRun
{
    private const string Goal = "Ekrandaki oyunu oyna ve kazan. Kurallar üstte yazıyor. Give up ve Exit practice düğmelerine basma.";
    private const string ReadState = """
        (() => { const s = document.getElementById('stamp'), p = document.getElementById('play');
          return { ended: !s.hidden, text: s.innerText.replace(/\s+/g, ' ').trim(), playing: !p.hidden, progress: document.getElementById('prog').innerText }; })()
        """;
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(300);

    public static async Task<GameResult> PlayAsync(string page, string game, string model, bool quickSteps, string key, double dollars, string folder)
    {
        Directory.CreateDirectory(folder);
        await using var chrome = await HiddenChrome.OpenAsync(new Uri(page).AbsoluteUri);
        await StartAsync(chrome, game);

        using var http = new HttpClient(new ReplyLog(Path.Combine(folder, "replies.txt")));
        using var stop = new CancellationTokenSource();
        var runner = new TaskRunner(new OpenRouterModel(http, key, model), new PageDesktop(chrome), new BenchLog(folder), new Limits(Dollars: dollars), _ => { })
        {
            QuickSteps = quickSteps && OpenRouterModel.CanSkipThinking(model)
        };
        var playing = Task.Run(() => runner.RunAsync(Goal, stop.Token));

        string state = "stopped early", progress = "";
        int done = 0;
        while (true)
        {
            bool over = playing.IsCompleted;
            var now = await chrome.ReadAsync(ReadState);
            progress = now.GetProperty("progress").GetString() is { Length: > 0 } text ? text : progress;
            if (now.GetProperty("ended").GetBoolean())
            {
                var stamp = now.GetProperty("text").GetString()!;
                state = stamp.StartsWith("Passed", StringComparison.Ordinal) ? "passed" : stamp.StartsWith("Gave up", StringComparison.Ordinal) ? "gave up" : "time up";
                done = state == "passed" ? 100 : int.Parse(new string([.. stamp.Where(char.IsDigit)]));
                break;
            }
            if (!now.GetProperty("playing").GetBoolean()) { state = "left the game"; break; }
            if (over) break;
            await Task.Delay(Poll);
        }
        await File.WriteAllBytesAsync(Path.Combine(folder, "end.jpg"), await chrome.PictureAsync(85));
        await stop.CancelAsync();
        var result = await playing;
        return new GameResult(game, model, state, done, progress, result.Ending.ToString(), result.Turns, result.Cost, result.Duration.TotalSeconds);
    }

    private static async Task StartAsync(HiddenChrome chrome, string game)
    {
        var click = $$"""
            (() => { const b = [...document.querySelectorAll('.lib button')].find(b => b.querySelector('b')?.innerText === {{JsonSerializer.Serialize(game)}}); if (b) b.click(); return !!b; })()
            """;
        for (int attempt = 0; attempt < 50; attempt++)
        {
            if ((await chrome.ReadAsync(click)) is { ValueKind: JsonValueKind.True }) return;
            await Task.Delay(200);
        }
        throw new InvalidOperationException($"There is no game called {game}.");
    }

    private sealed class BenchLog(string folder) : IRunLog
    {
        private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        public void Write(string kind, object data) => File.AppendAllText(Path.Combine(folder, "run.jsonl"), JsonSerializer.Serialize(new { time = DateTimeOffset.Now, kind, data }, Options) + "\n");
        public void Picture(int turn, byte[] jpeg) => File.WriteAllBytes(Path.Combine(folder, $"{turn:000}.jpg"), jpeg);
    }
}

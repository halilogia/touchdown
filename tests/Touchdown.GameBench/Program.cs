using System.Globalization;
using Touchdown;
using Touchdown.GameBench;

// Touchdown.GameBench <index.html of skydive-game-bench> <output folder> <model> <quick|think> <dollars per game> <game> [<game> ...]
const int AtOnce = 2; // more would slow the games down on a four-core PC
if (args.Length < 6 || args[3] is not ("quick" or "think"))
{
    Console.WriteLine("Touchdown.GameBench <index.html> <output folder> <model> <quick|think> <dollars per game> <game> [<game> ...]");
    return 1;
}
if (KeyStore.Load() is not { } key)
{
    Console.WriteLine("Touchdown has no OpenRouter key yet. Enter it in its settings first.");
    return 1;
}

Texts.Language = Texts.Turkish;
var (page, output, model, quickSteps) = (args[0], args[1], args[2], args[3] == "quick");
double dollars = double.Parse(args[4], CultureInfo.InvariantCulture);
var folder = Path.Combine(output, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_" + model.Split('/')[^1] + "_" + args[3]);
Directory.CreateDirectory(folder);

using var places = new SemaphoreSlim(AtOnce);
await Task.WhenAll(args[5..].Select(async game =>
{
    await places.WaitAsync();
    string line;
    try
    {
        var r = await GameRun.PlayAsync(page, game, model, quickSteps, key, dollars, Path.Combine(folder, game.Replace(' ', '-')));
        line = string.Create(CultureInfo.InvariantCulture, $"{r.Game} | {r.State} | {r.DonePercent}% | {r.Score} | {r.Ending} | {r.Turns} turns | {r.Seconds:0} s | ${r.Cost:0.0000}");
    }
    catch (Exception error) { line = $"{game} | failed | {error.Message}"; }
    finally { places.Release(); }
    lock (places)
    {
        Console.WriteLine(line);
        File.AppendAllText(Path.Combine(folder, "results.txt"), line + "\n");
    }
}));
Console.WriteLine(folder);
return 0;

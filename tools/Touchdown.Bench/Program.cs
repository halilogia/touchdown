using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Touchdown.ChatGPT;

namespace Touchdown.Bench;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            return RunAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();
        return command switch
        {
            "list" => PrintList(),
            "compare" => RunCompare(rest),
            "screenspot" => await RunScreenSpotAsync(rest),
            "windows" => await RunWindowsAsync(rest),
            _ => throw new ArgumentException($"Unknown command '{command}'. Run with --help for usage.")
        };
    }

    private static int PrintList()
    {
        Console.WriteLine("ScreenSpot-Pro canonical 50-task allocation (25 text / 25 icon):");
        foreach (var alloc in ScreenSpotProLoader.CanonicalAllocation)
            Console.WriteLine($"  {alloc.FileName,-32} text={alloc.TextCount} icon={alloc.IconCount} (total={alloc.Total})");

        var suitePath = FindRepoRelativePath(Path.Combine("benchmarks", "windows-suite.json"));
        if (File.Exists(suitePath))
        {
            var tasks = WindowsSuite.LoadManifest(suitePath);
            Console.WriteLine($"\nWindows sandbox suite ({tasks.Count} tasks): {suitePath}");
            foreach (var task in tasks)
                Console.WriteLine($"  {task.Id,-26} [{task.Category}] {task.Instruction}");
        }
        return 0;
    }

    private static int RunCompare(string[] args)
    {
        if (args.Length < 2)
            throw new ArgumentException("Usage: compare <baseline.json> <candidate.json>");
        var baseline = BenchReport.Load(args[0]);
        var candidate = BenchReport.Load(args[1]);
        var diff = BenchReport.Compare(baseline, candidate);
        Console.WriteLine(BenchReport.FormatComparisonMarkdown(diff));
        return 0;
    }

    private static async Task<int> RunScreenSpotAsync(string[] args)
    {
        var opts = ParseOptions(args);
        int limit = GetInt(opts, "limit", ScreenSpotProLoader.CanonicalLimit);
        var modeText = Get(opts, "mode", "standard");
        var mode = Enum.TryParse<GroundingMode>(modeText, ignoreCase: true, out var parsedMode)
            ? parsedMode
            : throw new ArgumentException($"Invalid --mode '{modeText}'. Use 'standard' or 'cascade'.");
        int width = GetInt(opts, "width", WindowsDesktop.DefaultPictureWidth);
        string effort = Get(opts, "effort", "low");
        double budget = GetDouble(opts, "budget", 1.50);
        string? appFilter = opts.GetValueOrDefault("app");
        string tag = Get(opts, "tag", mode.ToString().ToLowerInvariant());
        string cacheDir = Get(opts, "cache", ScreenSpotProLoader.DefaultCacheDir);
        string resultsDir = Get(opts, "out", FindRepoRelativePath(Path.Combine("benchmarks", "results")));

        var settings = AppSettings.Load();
        string provider = Get(opts, "provider", settings.Provider);
        string modelId = Get(opts, "model", provider == AppSettings.ChatGptProvider ? ChatGPTPlanModel.DefaultModelId : settings.Model);

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Touchdown.Bench/0.11.71");
        var model = CreateModel(http, provider, modelId);

        Console.WriteLine($"Loading ScreenSpot-Pro (limit={limit}, mode={mode}, width={width}, provider={provider}, model={modelId}, budget=${budget:F2})...");
        var samples = await ScreenSpotProLoader.LoadSamplesAsync(http, cacheDir, limit, appFilter, msg => Console.WriteLine(msg));
        if (samples.Count == 0)
            throw new InvalidOperationException("No ScreenSpot-Pro samples matched the filter.");

        var groundingOptions = new GroundingOptions(mode, width, effort, MaxTurns: 3, BudgetUsd: budget);
        var results = new List<BenchTaskResult>(samples.Count);
        var startedAt = DateTimeOffset.Now;
        var totalClock = Stopwatch.StartNew();
        double spent = 0;

        for (int i = 0; i < samples.Count; i++)
        {
            if (spent >= budget)
            {
                Console.WriteLine($"Budget cap ${budget:F2} reached at {i}/{samples.Count} samples.");
                break;
            }

            var (sample, imagePath) = samples[i];
            using var bitmap = new Bitmap(imagePath);
            var item = await GroundingRunner.RunSampleAsync(model, sample, bitmap, groundingOptions);
            results.Add(item);
            spent += item.CostUsd;

            var status = item.Passed ? "PASS" : "FAIL";
            var dist = item.DistanceToCenterPx is double d && !double.IsNaN(d) ? $"{d:F1}px" : "n/a";
            var extra = string.IsNullOrWhiteSpace(item.Note) ? "" : $" | {item.Note}";
            Console.WriteLine($"[{i + 1}/{samples.Count}] {status} {item.Id} ({item.Subcategory}, dist={dist}, turns={item.Turns}, closeup={(item.UsedCloseUp ? "yes" : "no")}, ${item.CostUsd:F4}, {item.Seconds:F1}s){extra}");
        }

        var summary = new BenchRunSummary(
            Suite: "screenspot-pro",
            Tag: tag,
            Provider: provider,
            Model: modelId,
            Mode: mode.ToString().ToLowerInvariant(),
            ViewWidth: width,
            Effort: effort,
            StartedAt: startedAt,
            TotalCostUsd: Math.Round(spent, 4),
            TotalSeconds: Math.Round(totalClock.Elapsed.TotalSeconds, 1),
            Results: results);

        var (jsonPath, mdPath) = BenchReport.Save(summary, resultsDir);
        Console.WriteLine();
        Console.WriteLine($"Score: {summary.PassedCount}/{summary.TotalCount} ({summary.AccuracyPercent:F1}%) | Avg: {summary.AverageSeconds:F2}s, {summary.AverageTurns:F2} turns, CloseUp {summary.CloseUpRatePercent:F1}% | Cost: ${summary.TotalCostUsd:F4}");
        Console.WriteLine($"JSON: {jsonPath}");
        Console.WriteLine($"MD:   {mdPath}");
        return 0;
    }

    private static async Task<int> RunWindowsAsync(string[] args)
    {
        var opts = ParseOptions(args);
        string suitePath = Get(opts, "suite", FindRepoRelativePath(Path.Combine("benchmarks", "windows-suite.json")));
        string? taskFilter = opts.GetValueOrDefault("task");
        int limit = GetInt(opts, "limit", 15);
        double budget = GetDouble(opts, "budget", 2.00);
        string tag = Get(opts, "tag", "windows");
        string resultsDir = Get(opts, "out", FindRepoRelativePath(Path.Combine("benchmarks", "results")));

        var settings = AppSettings.Load();
        string provider = Get(opts, "provider", settings.Provider);
        string modelId = Get(opts, "model", provider == AppSettings.ChatGptProvider ? ChatGPTPlanModel.DefaultModelId : settings.Model);

        var tasks = WindowsSuite.LoadManifest(suitePath)
            .Where(t => string.IsNullOrWhiteSpace(taskFilter) || string.Equals(t.Id, taskFilter, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .ToList();
        if (tasks.Count == 0)
            throw new InvalidOperationException("No Windows suite tasks matched the filter.");

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        var model = CreateModel(http, provider, modelId);

        Console.WriteLine($"Running {tasks.Count} live sandboxed Windows tasks (provider={provider}, model={modelId}, budget=${budget:F2})...");
        var startedAt = DateTimeOffset.Now;
        var totalClock = Stopwatch.StartNew();
        var results = await WindowsSuite.RunAsync(model, tasks, settings, budget, msg => Console.WriteLine(msg), provider: provider, modelId: modelId);

        var summary = new BenchRunSummary(
            Suite: "windows",
            Tag: tag,
            Provider: provider,
            Model: modelId,
            Mode: "live",
            ViewWidth: WindowsDesktop.CaptureProfile(settings.FastCapture).Width,
            Effort: WindowsSuite.ShouldUseQuickSteps(settings, provider, modelId) ? "quick" : "low",
            StartedAt: startedAt,
            TotalCostUsd: Math.Round(results.Sum(r => r.CostUsd), 4),
            TotalSeconds: Math.Round(totalClock.Elapsed.TotalSeconds, 1),
            Results: results);

        var (jsonPath, mdPath) = BenchReport.Save(summary, resultsDir);
        Console.WriteLine($"\nScore: {summary.PassedCount}/{summary.TotalCount} ({summary.AccuracyPercent:F1}%) | Cost: ${summary.TotalCostUsd:F4}");
        Console.WriteLine($"JSON: {jsonPath}");
        Console.WriteLine($"MD:   {mdPath}");
        return 0;
    }

    private static IModel CreateModel(HttpClient http, string provider, string modelId)
    {
        if (string.Equals(provider, AppSettings.ChatGptProvider, StringComparison.OrdinalIgnoreCase))
        {
            var session = new ChatGPTSession();
            if (!session.IsSignedIn)
                throw new InvalidOperationException("ChatGPT Plus/Pro is not signed in. Sign in via Touchdown Settings first or pass --provider openrouter.");
            return new ChatGPTPlanModel(session, http, modelId);
        }

        var apiKey = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
            apiKey = KeyStore.Load();
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("No OpenRouter key found. Set OPENROUTER_API_KEY or configure it in Touchdown Settings.");
        return new OpenRouterModel(http, apiKey, modelId);
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
                continue;
            var key = arg[2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                dict[key] = args[++i];
            else
                dict[key] = "true";
        }
        return dict;
    }

    private static string Get(Dictionary<string, string> opts, string key, string fallback) =>
        opts.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val) ? val : fallback;

    private static int GetInt(Dictionary<string, string> opts, string key, int fallback) =>
        opts.TryGetValue(key, out var val) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static double GetDouble(Dictionary<string, string> opts, string key, double fallback) =>
        opts.TryGetValue(key, out var val) && double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static string FindRepoRelativePath(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Touchdown.sln")))
                return Path.Combine(dir.FullName, relative);
            dir = dir.Parent;
        }
        return Path.GetFullPath(relative);
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            Touchdown.Bench — Independent evaluation harness for Touchdown

            Commands:
              list
              screenspot [--limit 50] [--mode standard|cascade] [--provider openrouter|chatgpt]
                         [--model <id>] [--width 1280] [--effort low|medium|quick]
                         [--budget 1.50] [--app <filter>] [--tag <label>]
              windows    [--suite benchmarks/windows-suite.json] [--task <id>] [--limit 15]
                         [--provider openrouter|chatgpt] [--model <id>] [--budget 2.00] [--tag <label>]
              compare <baseline.json> <candidate.json>
            """);
    }
}

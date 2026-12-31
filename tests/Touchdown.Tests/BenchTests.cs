using System.Drawing;
using Touchdown.Bench;

namespace Touchdown.Tests;

public sealed class BenchTests
{
    [Test]
    public void ScreenSpotLoader_StratifiedSelection_IsDeterministicAndBalanced()
    {
        var byFile = new Dictionary<string, IReadOnlyList<ScreenSpotSample>>();
        foreach (var alloc in ScreenSpotProLoader.CanonicalAllocation)
        {
            var items = new List<ScreenSpotSample>();
            for (int i = 0; i < 10; i++)
            {
                items.Add(new ScreenSpotSample($"{alloc.FileName}_t{i}", alloc.FileName, "windows", "OS", "text", $"text {i}", $"dir/{i}.png", [10, 10, 50, 40], [1920, 1080]));
                items.Add(new ScreenSpotSample($"{alloc.FileName}_i{i}", alloc.FileName, "windows", "OS", "icon", $"icon {i}", $"dir/i{i}.png", [100, 100, 140, 140], [1920, 1080]));
            }
            byFile[alloc.FileName] = items;
        }

        var fullA = ScreenSpotProLoader.SelectStratified(byFile, limit: 50);
        var fullB = ScreenSpotProLoader.SelectStratified(byFile, limit: 50);
        Assert.That(fullA.Count, Is.EqualTo(50));
        Assert.That(fullA.Select(s => s.Id), Is.EqualTo(fullB.Select(s => s.Id)));
        Assert.That(fullA.Count(s => s.UiType == "text"), Is.EqualTo(25));
        Assert.That(fullA.Count(s => s.UiType == "icon"), Is.EqualTo(25));

        var prefix10 = ScreenSpotProLoader.SelectStratified(byFile, limit: 10);
        Assert.That(prefix10.Select(s => s.Application).Distinct().Count(), Is.EqualTo(10));
        Assert.That(prefix10.Count(s => s.UiType == "text"), Is.EqualTo(5));
        Assert.That(prefix10.Count(s => s.UiType == "icon"), Is.EqualTo(5));
    }

    [Test]
    public void GroundingRunner_CoordinateMappingAndBboxHit_WorksOn4KAndUltrawide()
    {
        var view4k = GroundingRunner.ScaleViewSize(3840, 2160, 1280);
        Assert.That(view4k, Is.EqualTo((1280, 720)));
        var (origX, origY) = GroundingRunner.ToOriginalCoords(640, 360, view4k.Width, view4k.Height, 3840, 2160);
        Assert.That(origX, Is.EqualTo(1920).Within(0.01));
        Assert.That(origY, Is.EqualTo(1080).Within(0.01));

        var (hit, dist) = GroundingRunner.EvaluatePoint(origX, origY, [1900, 1060, 1940, 1100]);
        Assert.That(hit, Is.True);
        Assert.That(dist, Is.EqualTo(0).Within(0.1));

        var viewUltra = GroundingRunner.ScaleViewSize(5120, 1440, 1280);
        Assert.That(viewUltra, Is.EqualTo((1280, 360)));
        var (uX, uY) = GroundingRunner.ToOriginalCoords(660, 35, viewUltra.Width, viewUltra.Height, 5120, 1440);
        var (uHit, _) = GroundingRunner.EvaluatePoint(uX, uY, [2626, 138, 2880, 163]);
        Assert.That(uHit, Is.True);

        var (miss, missDist) = GroundingRunner.EvaluatePoint(100, 100, [500, 500, 600, 600]);
        Assert.That(miss, Is.False);
        Assert.That(missDist, Is.GreaterThan(600));
    }

    [Test]
    public async Task GroundingRunner_StandardMode_HandlesCloseUpThenClick()
    {
        using var bmp = new Bitmap(2560, 1440);
        var sample = new ScreenSpotSample("s1", "blender", "windows", "creative", "icon", "render icon", "b/1.png", [1240, 680, 1320, 760], [2560, 1440]);
        var seenCloseUps = new List<bool>();

        var model = new FakeGroundingModel((turn, view) =>
        {
            seenCloseUps.Add(view.CloseUpJpeg is { Length: > 0 } && view.CloseUpRegion is not null);
            return turn == 1
                ? new Plan("zooming", "", [new AgentAction("closeup", X: 640, Y: 360)], false, 0, null, "continue", "", true)
                : new Plan("clicking", "", [new AgentAction("click", X: 640, Y: 360)], false, 0, null, "finished", "done", false);
        });

        var result = await GroundingRunner.RunSampleAsync(model, sample, bmp, new GroundingOptions(GroundingMode.Standard, 1280));
        Assert.That(result.Passed, Is.True);
        Assert.That(result.Turns, Is.EqualTo(2));
        Assert.That(result.UsedCloseUp, Is.True);
        Assert.That(seenCloseUps, Is.EqualTo(new[] { false, true }));
    }

    [Test]
    public async Task GroundingRunner_CascadeMode_ForcesCloseUpRefinement()
    {
        using var bmp = new Bitmap(2560, 1440);
        var sample = new ScreenSpotSample("s2", "photoshop", "windows", "creative", "icon", "brush tool", "p/1.png", [200, 400, 260, 460], [2560, 1440]);
        var seenCloseUps = new List<bool>();

        var model = new FakeGroundingModel((turn, view) =>
        {
            seenCloseUps.Add(view.CloseUpJpeg is { Length: > 0 } && view.CloseUpRegion is not null);
            // Turn 1 returns a slightly off coarse click; cascade must still zoom and ask Turn 2.
            return turn == 1
                ? new Plan("rough", "", [new AgentAction("click", X: 140, Y: 240)], false, 0, null, "continue", "", false)
                : new Plan("refined", "", [new AgentAction("click", X: 115, Y: 215)], false, 0, null, "finished", "done", false);
        });

        var result = await GroundingRunner.RunSampleAsync(model, sample, bmp, new GroundingOptions(GroundingMode.Cascade, 1280));
        Assert.That(result.Passed, Is.True);
        Assert.That(result.Turns, Is.EqualTo(2));
        Assert.That(result.UsedCloseUp, Is.True);
        Assert.That(seenCloseUps, Is.EqualTo(new[] { false, true }));
    }

    [Test]
    public async Task GroundingRunner_CascadeMode_RetriesCloseUpAfterEmptyTurn1()
    {
        using var bmp = new Bitmap(2560, 1440);
        var sample = new ScreenSpotSample("s3", "vscode", "macos", "dev", "icon", "close tab", "v/1.png", [500, 880, 520, 910], [2560, 1440]);
        var seenCloseUps = new List<bool>();

        var model = new FakeGroundingModel((turn, view) =>
        {
            seenCloseUps.Add(view.CloseUpJpeg is { Length: > 0 } && view.CloseUpRegion is not null);
            return turn switch
            {
                1 => new Plan("empty", "", [], false, 0, null, "continue", "", false),
                2 => new Plan("zoom", "", [new AgentAction("closeup", X: 255, Y: 448)], false, 0, null, "continue", "", true),
                _ => new Plan("hit", "", [new AgentAction("click", X: 255, Y: 448)], false, 0, null, "finished", "done", false)
            };
        });

        var result = await GroundingRunner.RunSampleAsync(model, sample, bmp, new GroundingOptions(GroundingMode.Cascade, 1280, MaxTurns: 3));
        Assert.That(result.Passed, Is.True);
        Assert.That(result.Turns, Is.EqualTo(3));
        Assert.That(result.UsedCloseUp, Is.True);
        Assert.That(seenCloseUps, Is.EqualTo(new[] { false, false, true }));
    }

    [Test]
    public async Task GroundingRunner_CascadeMode_UsesDrawingAnchorAndFinalTurnFallback()
    {
        using var bmp = new Bitmap(2560, 1440);
        var sample = new ScreenSpotSample("s4", "autocad", "windows", "cad", "icon", "Stretch", "a/1.png", [1220, 660, 1340, 780], [2560, 1440]);
        var seenCloseUps = new List<bool>();

        var model = new FakeGroundingModel((turn, view) =>
        {
            seenCloseUps.Add(view.CloseUpJpeg is { Length: > 0 } && view.CloseUpRegion is not null);
            return turn switch
            {
                1 => new Plan("box", "", [new AgentAction("box", X: 620, Y: 340, X2: 660, Y2: 380)], false, 0, null, "continue", "", false),
                _ => new Plan("still zooming", "", [new AgentAction("closeup", X: 640, Y: 360)], false, 0, null, "continue", "", true)
            };
        });

        var result = await GroundingRunner.RunSampleAsync(model, sample, bmp, new GroundingOptions(GroundingMode.Cascade, 1280, MaxTurns: 2));
        Assert.That(result.Passed, Is.True);
        Assert.That(result.Turns, Is.EqualTo(2));
        Assert.That(result.UsedCloseUp, Is.True);
        Assert.That(result.Note, Is.EqualTo("final-turn fallback"));
        Assert.That(seenCloseUps, Is.EqualTo(new[] { false, true }));
    }

    [Test]
    public void WindowsSuite_Evaluators_VerifyAllSixModes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "touchdown-bench-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "note.txt"), "  Hello Touchdown World  ");
            File.WriteAllText(Path.Combine(dir, "cfg.json"), """{"settings":{"theme":"dark","count":3}}""");
            Directory.CreateDirectory(Path.Combine(dir, "out"));
            File.WriteAllText(Path.Combine(dir, "out", "a.txt"), "a");
            File.WriteAllText(Path.Combine(dir, "out", "b.txt"), "b");

            Assert.That(WindowsSuite.Evaluate(new("file_exists", "note.txt"), dir).Passed, Is.True);
            Assert.That(WindowsSuite.Evaluate(new("file_exists", "missing.txt"), dir).Passed, Is.False);
            Assert.That(WindowsSuite.Evaluate(new("file_contains_all", "note.txt", Contains: ["Hello", "World"]), dir).Passed, Is.True);
            Assert.That(WindowsSuite.Evaluate(new("file_contains_all", "note.txt", Contains: ["Hello", "Absent"]), dir).Passed, Is.False);
            Assert.That(WindowsSuite.Evaluate(new("file_exact_trimmed", "note.txt", Expected: "Hello Touchdown World"), dir).Passed, Is.True);
            Assert.That(WindowsSuite.Evaluate(new("file_regex", "note.txt", Expected: @"touchdown\s+world", IgnoreCase: true), dir).Passed, Is.True);
            Assert.That(WindowsSuite.Evaluate(new("json_property_equals", "cfg.json", Property: "settings.theme", Expected: "dark"), dir).Passed, Is.True);
            Assert.That(WindowsSuite.Evaluate(new("json_property_equals", "cfg.json", Property: "settings.theme", Expected: "light"), dir).Passed, Is.False);
            Assert.That(WindowsSuite.Evaluate(new("directory_has_files", "out", Files: ["a.txt", "b.txt"]), dir).Passed, Is.True);
            Assert.That(WindowsSuite.Evaluate(new("directory_has_files", "out", Files: ["a.txt", "c.txt"]), dir).Passed, Is.False);
        }
        finally
        {
            WindowsSuite.CleanupSandbox(dir);
        }
    }

    [Test]
    public void BenchReport_SaveAndCompare_ProducesAccurateDiffAndMarkdown()
    {
        var dir = Path.Combine(Path.GetTempPath(), "touchdown-report-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var t0 = new DateTimeOffset(2026, 12, 31, 3, 0, 0, TimeSpan.FromHours(3));
            var baseline = new BenchRunSummary("screenspot-pro", "base", "openrouter", "m", "standard", 1280, "low", t0, 0.05, 10,
            [
                new("t1", "win", "text", "a", Passed: true, 1, false, 0.02, 4.0),
                new("t2", "win", "icon", "b", Passed: false, 1, false, 0.03, 6.0, DistanceToCenterPx: 42.5)
            ]);
            var candidate = new BenchRunSummary("screenspot-pro", "cand", "openrouter", "m", "cascade", 1280, "low", t0, 0.09, 14,
            [
                new("t1", "win", "text", "a", Passed: true, 2, true, 0.04, 6.0),
                new("t2", "win", "icon", "b", Passed: true, 2, true, 0.05, 8.0)
            ]);

            var (jsonPath, mdPath) = BenchReport.Save(baseline, dir);
            Assert.That(File.Exists(jsonPath), Is.True);
            Assert.That(File.Exists(mdPath), Is.True);
            var loaded = BenchReport.Load(jsonPath);
            Assert.That(loaded.PassedCount, Is.EqualTo(1));
            Assert.That(File.ReadAllText(mdPath), Does.Contain("KV-Ground-V2"));

            var diff = BenchReport.Compare(loaded, candidate);
            Assert.That(diff.SharedTaskCount, Is.EqualTo(2));
            Assert.That(diff.AccuracyDeltaPoints, Is.EqualTo(50.0).Within(0.01));
            Assert.That(diff.NewlyPassed, Is.EqualTo(new[] { "t2" }));
            Assert.That(diff.Regressed, Is.Empty);
            Assert.That(BenchReport.FormatComparisonMarkdown(diff), Does.Contain("+50.0 pts"));
        }
        finally
        {
            WindowsSuite.CleanupSandbox(dir);
        }
    }

    [Test]
    public void WindowsSuite_Manifest_Loads15ValidTasks()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Touchdown.sln")))
            dir = dir.Parent;
        Assert.That(dir, Is.Not.Null);

        var path = Path.Combine(dir!.FullName, "benchmarks", "windows-suite.json");
        var tasks = WindowsSuite.LoadManifest(path);
        Assert.That(tasks.Count, Is.EqualTo(15));
        Assert.That(tasks.Select(t => t.Id).Distinct().Count(), Is.EqualTo(15));
        Assert.That(tasks.All(t => !string.IsNullOrWhiteSpace(t.Instruction) && !string.IsNullOrWhiteSpace(t.Evaluator.Type)), Is.True);
    }

    [Test]
    public void WindowsSuite_ShouldUseQuickSteps_GatesNonHaikuAndChatGpt()
    {
        var enabled = new AppSettings(QuickSteps: true);
        var disabled = new AppSettings(QuickSteps: false);

        Assert.That(WindowsSuite.ShouldUseQuickSteps(enabled, AppSettings.OpenRouterProvider, "anthropic/claude-haiku-5.5"), Is.True);
        Assert.That(WindowsSuite.ShouldUseQuickSteps(enabled, AppSettings.OpenRouterProvider, "openai/gpt-6.1-terra"), Is.False);
        Assert.That(WindowsSuite.ShouldUseQuickSteps(enabled, AppSettings.ChatGptProvider, "anthropic/claude-haiku-5.5"), Is.False);
        Assert.That(WindowsSuite.ShouldUseQuickSteps(disabled, AppSettings.OpenRouterProvider, "anthropic/claude-haiku-5.5"), Is.False);
    }

    [Test]
    public void WindowsSuite_FormatTaskNote_AndFatalAccountError_PreserveReason()
    {
        var outcome = new EvaluatorOutcome(false, "Missing file: out.txt");
        var finished = new RunResult(Ending.Finished, "done", 2, 0.01, TimeSpan.FromSeconds(5));
        var failedCreditTr = new RunResult(Ending.Failed, "OpenRouter bakiyesi yetersiz.", 1, 0, TimeSpan.FromSeconds(0.3));
        var failedCreditEn = new RunResult(Ending.Failed, "Not enough OpenRouter credit.", 1, 0, TimeSpan.FromSeconds(0.3));
        var failedAuth = new RunResult(Ending.Failed, "OpenRouter 401: invalid key", 1, 0, TimeSpan.FromSeconds(0.3));
        var failedTimeout = new RunResult(Ending.Failed, "The model did not answer in 120 seconds.", 2, 0.01, TimeSpan.FromSeconds(120));

        Assert.That(WindowsSuite.FormatTaskNote(finished, outcome, "ignored"), Is.EqualTo("Finished: Missing file: out.txt"));
        Assert.That(WindowsSuite.FormatTaskNote(failedCreditEn, outcome, "402 detail"), Is.EqualTo("Failed (Not enough OpenRouter credit. | 402 detail): Missing file: out.txt"));
        Assert.That(WindowsSuite.IsFatalAccountError(failedCreditTr), Is.True);
        Assert.That(WindowsSuite.IsFatalAccountError(failedCreditEn), Is.True);
        Assert.That(WindowsSuite.IsFatalAccountError(failedAuth), Is.True);
        Assert.That(WindowsSuite.IsFatalAccountError(failedTimeout), Is.False);
        Assert.That(WindowsSuite.IsFatalAccountError(finished), Is.False);
    }

    [Test]
    public void OpenRouterModel_ResolveMaxTokens_CapsVerdictWithoutShrinkingLowEffort()
    {
        Assert.That(OpenRouterModel.ResolveMaxTokens("medium", 1, 4000), Is.EqualTo(4000));
        Assert.That(OpenRouterModel.ResolveMaxTokens("medium", 1, null), Is.EqualTo(16000));
        Assert.That(OpenRouterModel.ResolveMaxTokens("low", 1, 4000), Is.EqualTo(3000));
        Assert.That(OpenRouterModel.ResolveMaxTokens("low", 2, 4000), Is.EqualTo(4000));
    }

    private sealed class FakeGroundingModel(Func<int, ScreenView, Plan> respond) : IModel
    {
        private int _turn;

        public Task<Reply<Plan>> DecideAsync(string goal, string history, ScreenView view, string effort, CancellationToken ct)
        {
            _turn++;
            return Task.FromResult(new Reply<Plan>(respond(_turn, view), 0.01, 0.2, 50));
        }

        public Task<Reply<Verdict>> VerifyAsync(string goal, string history, string claim, ScreenView view, string effort, CancellationToken ct) =>
            Task.FromResult(new Reply<Verdict>(new Verdict(true, ""), 0, 0, 0));

        public Task<Reply<Strategy>> ReviewAsync(string goal, string history, ScreenView view, CancellationToken ct) =>
            Task.FromResult(new Reply<Strategy>(new Strategy("", []), 0, 0, 0));
    }
}

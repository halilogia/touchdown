using Touchdown.Watching;

namespace Touchdown.Tests;

[TestFixture]
public class WatchDeskTests
{
    private const int GridSize = ScreenWatch.GridWidth * ScreenWatch.GridHeight;
    private string _originalLanguage = Texts.English;

    [SetUp]
    public void SetUp()
    {
        _originalLanguage = Texts.Language;
        Texts.Language = Texts.English;
    }

    [TearDown]
    public void TearDown()
    {
        Texts.Language = _originalLanguage;
    }

    private static byte[] Frame(byte value, int changedPixels = 0, byte changedValue = 255)
    {
        var grid = new byte[GridSize];
        Array.Fill(grid, value);
        for (int i = 0; i < changedPixels && i < grid.Length; i++)
            grid[i] = changedValue;
        return grid;
    }

    private static WatchOrder Order(
        IntPtr? hwnd = null,
        string title = "Build Terminal",
        string process = "pwsh",
        string condition = "build finishes",
        bool closeOnMatch = false,
        double maxCostUsd = 1.0) =>
        new(
            Guid.NewGuid(),
            hwnd ?? new IntPtr(0x1234),
            title,
            process,
            condition,
            closeOnMatch,
            maxCostUsd,
            DateTimeOffset.UtcNow);

    [Test]
    public async Task BaselineAndUnchangedFrames_DoNotCallJudge()
    {
        var frame = new WindowSnapshot(true, Frame(100), [1, 2, 3]);
        int judgeCalls = 0;

        using var desk = new WatchDesk(
            _ => frame,
            (_, _, _) =>
            {
                judgeCalls++;
                return Task.FromResult((false, "no", 0.05));
            },
            interval: TimeSpan.FromMinutes(10));

        desk.Start(Order());

        await desk.PollOnceAsync(); // Baseline frame ($0)
        await desk.PollOnceAsync(); // Identical frame ($0)
        await desk.PollOnceAsync(); // Still identical ($0)

        Assert.That(judgeCalls, Is.EqualTo(0));
        Assert.That(desk.Active, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ChangedFrame_CallsJudge_AndUpdatesBaseline()
    {
        var current = new WindowSnapshot(true, Frame(100), [10]);
        var seenJpegs = new List<byte[]>();

        using var desk = new WatchDesk(
            _ => current,
            (_, jpeg, _) =>
            {
                seenJpegs.Add(jpeg);
                return Task.FromResult((false, "still running", 0.01));
            },
            interval: TimeSpan.FromMinutes(10));

        desk.Start(Order());

        await desk.PollOnceAsync(); // Baseline = 100
        current = new WindowSnapshot(true, Frame(100, changedPixels: 25, changedValue: 200), [20]);
        await desk.PollOnceAsync(); // Changed -> judge call #1, baseline updated
        await desk.PollOnceAsync(); // Same as updated baseline -> skipped

        Assert.That(seenJpegs, Has.Count.EqualTo(1));
        Assert.That(seenJpegs[0], Is.EqualTo(new byte[] { 20 }));
    }

    [Test]
    public async Task MatchedWithCloseOnMatch_ClosesWindowAndAlerts()
    {
        var current = new WindowSnapshot(true, Frame(10), [1]);
        var alerts = new List<WatchAlert>();
        var closed = new List<IntPtr>();
        var order = Order(hwnd: new IntPtr(0xBEEF), closeOnMatch: true);

        using var desk = new WatchDesk(
            _ => current,
            (_, _, _) => Task.FromResult((true, "Download completed", 0.025)),
            closeWindow: h => closed.Add(h),
            interval: TimeSpan.FromMinutes(10));

        desk.Alerted += alerts.Add;
        desk.Start(order);

        await desk.PollOnceAsync();
        current = new WindowSnapshot(true, Frame(200), [2]);
        await desk.PollOnceAsync();

        Assert.That(closed, Is.EqualTo(new[] { new IntPtr(0xBEEF) }));
        Assert.That(desk.Active, Is.Empty);
        Assert.That(desk.StatusLine, Is.Null);
        Assert.That(alerts, Has.Count.EqualTo(1));
        Assert.That(alerts[0].Kind, Is.EqualTo(WatchAlertKind.Matched));
        Assert.That(alerts[0].Summary, Is.EqualTo("Download completed"));
        Assert.That(alerts[0].TotalCost, Is.EqualTo(0.025).Within(1e-9));
    }

    [Test]
    public async Task WindowClosed_EmitsAlertAndRemovesWatch()
    {
        var alerts = new List<WatchAlert>();
        using var desk = new WatchDesk(
            _ => new WindowSnapshot(false, [], []),
            (_, _, _) => Task.FromResult((false, "unused", 0.5)),
            interval: TimeSpan.FromMinutes(10));

        desk.Alerted += alerts.Add;
        desk.Start(Order(title: "Export Dialog"));

        await desk.PollOnceAsync();

        Assert.That(desk.Active, Is.Empty);
        Assert.That(alerts, Has.Count.EqualTo(1));
        Assert.That(alerts[0].Kind, Is.EqualTo(WatchAlertKind.WindowClosed));
        Assert.That(alerts[0].TotalCost, Is.EqualTo(0));
    }

    [Test]
    public async Task BudgetReached_StopsWatch_AndIgnoresInvalidCosts()
    {
        var current = new WindowSnapshot(true, Frame(0), [1]);
        double[] costs = [double.NaN, -0.5, 0.04, 0.07];
        int step = 0;
        var alerts = new List<WatchAlert>();

        using var desk = new WatchDesk(
            _ => current,
            (_, _, _) => Task.FromResult((false, "working", costs[step++])),
            interval: TimeSpan.FromMinutes(10));

        desk.Alerted += alerts.Add;
        desk.Start(Order(maxCostUsd: 0.10));

        await desk.PollOnceAsync(); // Baseline

        for (int i = 1; i <= costs.Length; i++)
        {
            current = new WindowSnapshot(true, Frame((byte)(i * 40)), [(byte)i]);
            await desk.PollOnceAsync();
        }

        Assert.That(step, Is.EqualTo(4));
        Assert.That(desk.Active, Is.Empty);
        Assert.That(alerts, Has.Count.EqualTo(1));
        Assert.That(alerts[0].Kind, Is.EqualTo(WatchAlertKind.BudgetReached));
        Assert.That(alerts[0].TotalCost, Is.EqualTo(0.11).Within(1e-9));
    }

    [Test]
    public async Task IsBusy_SkipsCaptureAndJudge()
    {
        bool busy = true;
        int captures = 0;
        int judges = 0;

        using var desk = new WatchDesk(
            _ =>
            {
                captures++;
                return new WindowSnapshot(true, Frame((byte)(captures * 50)), [1]);
            },
            (_, _, _) =>
            {
                judges++;
                return Task.FromResult((false, "no", 0.01));
            },
            isBusy: () => busy,
            interval: TimeSpan.FromMinutes(10));

        desk.Start(Order());

        await desk.PollOnceAsync();
        Assert.That(captures, Is.EqualTo(0));
        Assert.That(judges, Is.EqualTo(0));

        busy = false;
        await desk.PollOnceAsync(); // Baseline capture
        Assert.That(captures, Is.EqualTo(1));
        Assert.That(judges, Is.EqualTo(0));
    }

    [Test]
    public void MaxActive_Cancel_CancelAll_And_StatusLine()
    {
        using var desk = new WatchDesk(
            _ => new WindowSnapshot(true, Frame(10), []),
            (_, _, _) => Task.FromResult((false, "no", 0.0)),
            interval: TimeSpan.FromMinutes(10));

        int changedCount = 0;
        desk.Changed += () => changedCount++;

        Assert.That(desk.StatusLine, Is.Null);

        var first = Order(hwnd: new IntPtr(1), title: "Browser", condition: "upload completes");
        Assert.That(desk.TryStart(first, out var err), Is.True);
        Assert.That(err, Is.Empty);

        Texts.Language = Texts.English;
        Assert.That(desk.StatusLine, Does.Contain("Watching").And.Contain("Browser"));
        Texts.Language = Texts.Turkish;
        Assert.That(desk.StatusLine, Does.Contain("İzleniyor").And.Contain("Browser"));

        for (int i = 2; i <= WatchDesk.MaxActive; i++)
            Assert.That(desk.TryStart(Order(hwnd: new IntPtr(i)), out _), Is.True);

        Assert.That(desk.Active, Has.Count.EqualTo(WatchDesk.MaxActive));
        Assert.That(desk.TryStart(Order(hwnd: new IntPtr(99)), out var limitError), Is.False);
        Assert.That(limitError, Is.Not.Empty);

        Texts.Language = Texts.English;
        Assert.That(desk.StatusLine, Is.EqualTo($"Watching {WatchDesk.MaxActive} windows"));
        Texts.Language = Texts.Turkish;
        Assert.That(desk.StatusLine, Is.EqualTo($"{WatchDesk.MaxActive} pencere izleniyor"));

        Assert.That(desk.Cancel(first.Id), Is.True);
        Assert.That(desk.Cancel(first.Id), Is.False);
        Assert.That(desk.Active, Has.Count.EqualTo(WatchDesk.MaxActive - 1));

        desk.CancelAll();
        Assert.That(desk.Active, Is.Empty);
        Assert.That(desk.StatusLine, Is.Null);
        Assert.That(changedCount, Is.EqualTo(WatchDesk.MaxActive + 2));
    }

    [Test]
    public async Task ConsecutiveJudgeErrors_AlertsOnThirdError_AndResetsOnSuccess()
    {
        var current = new WindowSnapshot(true, Frame(0), [1]);
        bool shouldFail = true;
        int calls = 0;
        var alerts = new List<WatchAlert>();

        using var desk = new WatchDesk(
            _ => current,
            (_, _, _) =>
            {
                calls++;
                if (shouldFail) throw new InvalidOperationException("boom");
                return Task.FromResult((false, "ok", 0.01));
            },
            interval: TimeSpan.FromMinutes(10));

        desk.Alerted += alerts.Add;
        desk.Start(Order());

        await desk.PollOnceAsync(); // Baseline

        // 2 failures, then 1 success resets streak
        current = new WindowSnapshot(true, Frame(30), [1]);
        await desk.PollOnceAsync();
        current = new WindowSnapshot(true, Frame(60), [1]);
        await desk.PollOnceAsync();
        Assert.That(alerts, Is.Empty);

        shouldFail = false;
        current = new WindowSnapshot(true, Frame(90), [1]);
        await desk.PollOnceAsync();

        // 2 more failures should still not trigger Error
        shouldFail = true;
        current = new WindowSnapshot(true, Frame(120), [1]);
        await desk.PollOnceAsync();
        current = new WindowSnapshot(true, Frame(150), [1]);
        await desk.PollOnceAsync();
        Assert.That(alerts, Is.Empty);

        // 3rd consecutive failure triggers Error alert and removes watch
        current = new WindowSnapshot(true, Frame(180), [1]);
        await desk.PollOnceAsync();

        Assert.That(calls, Is.EqualTo(6));
        Assert.That(desk.Active, Is.Empty);
        Assert.That(alerts, Has.Count.EqualTo(1));
        Assert.That(alerts[0].Kind, Is.EqualTo(WatchAlertKind.Error));
        Assert.That(alerts[0].Summary, Does.Contain("boom"));
        Assert.That(alerts[0].TotalCost, Is.EqualTo(0.01).Within(1e-9));
    }

    [Test]
    public void FindBestWindow_RanksExactOverPrefixOverSubstring_CaseInsensitive()
    {
        var candidates = new[]
        {
            new WindowCandidate(new IntPtr(1), "My Code Notes - Editor", "editor"),
            new WindowCandidate(new IntPtr(2), "Code - Visual Studio Code", "Code"),
            new WindowCandidate(new IntPtr(3), "code", "custom"),
            new WindowCandidate(new IntPtr(4), "Discord", "Discord")
        };

        Assert.That(WindowCapture.FindBestWindow(candidates, "CODE")?.Handle, Is.EqualTo(new IntPtr(3)));
        Assert.That(WindowCapture.FindBestWindow(candidates, "code -")?.Handle, Is.EqualTo(new IntPtr(2)));
        Assert.That(WindowCapture.FindBestWindow(candidates, "notes")?.Handle, Is.EqualTo(new IntPtr(1)));
        Assert.That(WindowCapture.FindBestWindow(candidates, "dis")?.Handle, Is.EqualTo(new IntPtr(4)));
        Assert.That(WindowCapture.FindBestWindow(candidates, "   "), Is.Null);
        Assert.That(WindowCapture.FindBestWindow(candidates, "nonexistent"), Is.Null);
    }
}

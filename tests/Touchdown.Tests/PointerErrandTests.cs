using Touchdown;
using Touchdown.Errands;

namespace Touchdown.Tests;

[TestFixture]
public class PointerErrandTests
{
    // -------------------- BorrowedPointer --------------------

    [Test]
    public void BorrowedPointer_ReturnsHomeWhenStillWhereLeft()
    {
        var pos = (X: 100, Y: 200);
        var moved = new List<(int X, int Y)>();
        var pointer = new BorrowedPointer(() => pos, (x, y) => { pos = (x, y); moved.Add(pos); });

        pointer.Take();
        pos = (500, 400);
        int turn = pointer.Leave(500, 400);
        pointer.GiveBack(turn);

        Assert.That(pos, Is.EqualTo((100, 200)));
        Assert.That(moved, Has.Count.EqualTo(1));
    }

    [Test]
    public void BorrowedPointer_RespectsFourPixelTolerance()
    {
        var pos = (X: 50, Y: 60);
        var pointer = new BorrowedPointer(() => pos, (x, y) => pos = (x, y));

        // Exactly 4px drift -> still returns home.
        pointer.Take();
        pos = (304, 400);
        int turn1 = pointer.Leave(300, 400);
        pointer.GiveBack(turn1);
        Assert.That(pos, Is.EqualTo((50, 60)));

        // > 4px drift (5px) -> NEVER yanks back.
        pointer.Take();
        pos = (305, 400);
        int turn2 = pointer.Leave(300, 400);
        pointer.GiveBack(turn2);
        Assert.That(pos, Is.EqualTo((305, 400)));

        // Diagonal (3, 3) => distance ~4.24 > 4 -> NEVER yanks back.
        pointer.Take();
        pos = (303, 403);
        int turn3 = pointer.Leave(300, 400);
        pointer.GiveBack(turn3);
        Assert.That(pos, Is.EqualTo((303, 403)));
    }

    [Test]
    public void BorrowedPointer_DoubleTakePreservesOriginalHomeWhenNotMoved()
    {
        var pos = (X: 120, Y: 240);
        var pointer = new BorrowedPointer(() => pos, (x, y) => pos = (x, y));

        pointer.Take();
        pos = (600, 300);
        int firstTurn = pointer.Leave(600, 300);

        // Second Take while still at (600, 300) preserves original home (120, 240).
        pointer.Take();
        pointer.GiveBack(firstTurn); // stale turn does nothing
        Assert.That(pos, Is.EqualTo((600, 300)));

        pos = (800, 500);
        int secondTurn = pointer.Leave(800, 500);
        pointer.GiveBack(secondTurn);
        Assert.That(pos, Is.EqualTo((120, 240)));
    }

    [Test]
    public void BorrowedPointer_DoubleTakeAdoptsNewHomeAfterUserMoves()
    {
        var pos = (X: 120, Y: 240);
        var pointer = new BorrowedPointer(() => pos, (x, y) => pos = (x, y));

        pointer.Take();
        pos = (600, 300);
        pointer.Leave(600, 300);

        // User moves the mouse elsewhere.
        pos = (900, 700);
        pointer.Take();
        pos = (400, 400);
        int turn = pointer.Leave(400, 400);
        pointer.GiveBack(turn);

        Assert.That(pos, Is.EqualTo((900, 700)));
    }

    [Test]
    public void BorrowedPointer_ScreenIsAtRestAndStaysAndBroughtMore()
    {
        var pos = (X: 10, Y: 20);
        var pointer = new BorrowedPointer(() => pos, (x, y) => pos = (x, y));

        pointer.Take();
        pos = (200, 200);
        int turn = pointer.Leave(200, 200, stays: true);
        pointer.ScreenIsAtRest();
        Assert.That(pos, Is.EqualTo((200, 200)));

        // Non-staying leave + broughtMore invalidates previous turn until next rest.
        pointer.Take();
        pos = (250, 250);
        turn = pointer.Leave(250, 250, stays: false);
        pointer.ScreenIsAtRest(broughtMore: true);
        pointer.GiveBack(turn);
        Assert.That(pos, Is.EqualTo((250, 250)));

        pointer.ScreenIsAtRest(broughtMore: false);
        Assert.That(pos, Is.EqualTo((10, 20)));
    }

    [Test]
    public void BorrowedPointer_ResetClearsHome()
    {
        var pos = (X: 10, Y: 20);
        var pointer = new BorrowedPointer(() => pos, (x, y) => pos = (x, y));

        pointer.Take();
        pos = (200, 200);
        int turn = pointer.Leave(200, 200);
        pointer.Reset();
        pointer.GiveBack(turn);

        Assert.That(pos, Is.EqualTo((200, 200)));
    }

    [Test]
    public void BorrowedPointer_ThreadSafetyStress()
    {
        var pos = (X: 10, Y: 20);
        var gate = new object();
        var pointer = new BorrowedPointer(
            () => { lock (gate) return pos; },
            (x, y) => { lock (gate) pos = (x, y); });

        Assert.DoesNotThrow(() =>
            Parallel.For(0, 200, i =>
            {
                pointer.Take();
                int t = pointer.Leave(100 + i, 200 + i);
                if (i % 2 == 0) pointer.ScreenIsAtRest();
                else pointer.GiveBack(t);
            }));
    }

    // -------------------- ErrandRules --------------------

    [TestCase("https://example.com")]
    [TestCase("https://en.wikipedia.org/wiki/Main_Page")]
    [TestCase("http://172.15.0.1/")]
    [TestCase("http://172.32.0.1/")]
    [TestCase("https://8.8.8.8/")]
    public void RefuseUrl_AllowsPublicHttpUrls(string url)
    {
        Assert.That(ErrandRules.RefuseUrl(new Uri(url)), Is.Null);
    }

    [TestCase("file:///C:/Windows/System32/cmd.exe")]
    [TestCase("javascript:alert(1)")]
    [TestCase("ftp://example.com/file")]
    [TestCase("https://user:pass@example.com/")]
    [TestCase("http://localhost/")]
    [TestCase("http://localhost:8080/api")]
    [TestCase("http://127.0.0.1/")]
    [TestCase("http://127.255.0.1/")]
    [TestCase("http://[::1]/")]
    [TestCase("http://0.0.0.0/")]
    [TestCase("http://[::]/")]
    [TestCase("http://10.0.0.1/")]
    [TestCase("http://172.16.0.1/")]
    [TestCase("http://172.31.255.255/")]
    [TestCase("http://192.168.1.1/")]
    [TestCase("http://169.254.169.254/latest/meta-data")]
    [TestCase("http://[fe80::1]/")]
    [TestCase("http://printer.local/")]
    [TestCase("http://service.internal/")]
    [TestCase("http://app.localhost/")]
    [TestCase("http://[::ffff:127.0.0.1]/")]
    [TestCase("http://[::ffff:192.168.1.10]/")]
    [TestCase("http://2130706433/")]
    [TestCase("http://0x7f000001/")]
    [TestCase("https://www.garantibbva.com.tr/")]
    [TestCase("https://sub.isbank.com.tr/login")]
    [TestCase("https://www.paypal.com/checkout")]
    [TestCase("https://vault.bitwarden.com/")]
    [TestCase("https://my.1password.com/")]
    public void RefuseUrl_BlocksUnsafeAndSensitiveUrls(string url)
    {
        Assert.That(ErrandRules.RefuseUrl(new Uri(url)), Is.Not.Null);
    }

    [Test]
    public void RefuseUrl_BlocksNull()
    {
        Assert.That(ErrandRules.RefuseUrl(null), Is.Not.Null);
    }

    [TestCase("click", "Send", null)]
    [TestCase("click", "Buy now", null)]
    [TestCase("click", "Pay", null)]
    [TestCase("click", "Book room", null)]
    [TestCase("click", "Post", null)]
    [TestCase("click", "Delete", null)]
    [TestCase("click", "Submit", null)]
    [TestCase("click", "Checkout", null)]
    [TestCase("click", "Sign-up", null)]
    [TestCase("click", "Transfer", null)]
    [TestCase("click", "Unsubscribe", null)]
    [TestCase("click", "Gönder", null)]
    [TestCase("click", "Satın Al", null)]
    [TestCase("click", "Öde", null)]
    [TestCase("click", "Rezervasyon Yap", null)]
    [TestCase("click", "Sil", null)]
    [TestCase("click", "Onayla", null)]
    [TestCase("click", "Havale", null)]
    [TestCase("click", "Abonelikten Çık", null)]
    [TestCase("click", "Hesap Oluştur", null)]
    [TestCase("type", "Password", "secret")]
    [TestCase("type", "Şifre", "secret")]
    [TestCase("type", "CVV", "123")]
    [TestCase("type", "OTP Code", "999999")]
    public void NeedsApproval_FlagsRiskyAndSecretActions(string op, string? label, string? text)
    {
        Assert.That(ErrandRules.NeedsApproval(op, label, text), Is.True);
    }

    [TestCase("click", "Display settings", null)]
    [TestCase("click", "Facebook", null)]
    [TestCase("click", "Bookmark", null)]
    [TestCase("click", "Silver plan", null)]
    [TestCase("click", "Next", null)]
    [TestCase("type", "Search", "how to buy apples")]
    [TestCase("scroll", "Delete button", null)]
    [TestCase("navigate", "Checkout", null)]
    public void NeedsApproval_DoesNotFlagSafeActions(string op, string? label, string? text)
    {
        Assert.That(ErrandRules.NeedsApproval(op, label, text), Is.False);
    }

    // -------------------- ErrandDesk --------------------

    [Test]
    public void ErrandDesk_RejectsNullFactoryAndRefusedInitialUrl()
    {
        using var nullDesk = new ErrandDesk(null);
        var r1 = nullDesk.Start("test", "Find info", null, (_, _, _) => Task.FromResult("""{"op":"done"}"""), (_, _, _) => Task.FromResult(false));
        Assert.That(r1.Started, Is.False);

        using var desk = new ErrandDesk(_ => new FakeErrandPage());
        var r2 = desk.Start("bad", "Open local", "http://127.0.0.1/", (_, _, _) => Task.FromResult("""{"op":"done"}"""), (_, _, _) => Task.FromResult(false));
        Assert.That(r2.Started, Is.False);
        Assert.That(desk.Active, Is.Empty);
    }

    [Test]
    public async Task ErrandDesk_RunsLoopAndCompletes()
    {
        var page = new FakeErrandPage
        {
            Snapshot = new ErrandSnapshot(
                "https://example.com/",
                "Example",
                "Search here",
                [new ErrandControl(1, "textbox", "Search", "input", "text"), new ErrandControl(2, "button", "Go", "button")])
        };

        int turn = 0;
        using var desk = new ErrandDesk(_ => page);
        var completed = new TaskCompletionSource<ErrandState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var changedStates = new List<ErrandStatus>();
        desk.Changed += s => { lock (changedStates) changedStates.Add(s.Status); };
        desk.Completed += s => completed.TrySetResult(s);

        var start = desk.Start(
            "Weather",
            "Look up weather",
            "https://example.com/",
            (_, _, _) =>
            {
                turn++;
                return Task.FromResult(turn switch
                {
                    1 => """{"op":"type","id":1,"text":"Istanbul"}""",
                    2 => """{"op":"click","id":2}""",
                    _ => """{"op":"done","result":"Sunny 22C"}"""
                });
            },
            (_, _, _) => Task.FromResult(false));

        Assert.That(start.Started, Is.True);
        var finalState = await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(finalState.Status, Is.EqualTo(ErrandStatus.Done));
        Assert.That(finalState.Result, Is.EqualTo("Sunny 22C"));
        Assert.That(page.Log, Is.EqualTo(new[]
        {
            "navigate:https://example.com/",
            "type:1:Istanbul",
            "click:2"
        }));
        Assert.That(page.Disposed, Is.True);
        Assert.That(desk.Active, Is.Empty);
        Assert.That(changedStates, Does.Contain(ErrandStatus.Done));
    }

    [Test]
    public async Task ErrandDesk_EnforcesApprovalOnRiskyClick()
    {
        var page = new FakeErrandPage
        {
            Snapshot = new ErrandSnapshot("https://example.com/cart", "Cart", "", [new ErrandControl(5, "button", "Buy now", "button")])
        };

        var approvalPrompts = new List<string>();
        int turn = 0;
        using var desk = new ErrandDesk(_ => page);
        var completed = new TaskCompletionSource<ErrandState>(TaskCreationOptions.RunContinuationsAsynchronously);
        desk.Completed += s => completed.TrySetResult(s);

        desk.Start(
            "Buy",
            "Buy item",
            null,
            (_, _, _) =>
            {
                turn++;
                return Task.FromResult(turn switch
                {
                    1 => """{"op":"click","id":5}""",
                    _ => """{"op":"done","result":"Stopped before purchase"}"""
                });
            },
            (_, desc, _) =>
            {
                approvalPrompts.Add(desc);
                return Task.FromResult(false);
            });

        var finalState = await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(finalState.Status, Is.EqualTo(ErrandStatus.Done));
        Assert.That(approvalPrompts, Has.Count.EqualTo(1));
        Assert.That(page.Log, Is.Empty);
    }

    [Test]
    public async Task ErrandDesk_BlocksRefusedNavigationAndPasswordTyping()
    {
        var page = new FakeErrandPage
        {
            Snapshot = new ErrandSnapshot("https://example.com/login", "Login", "", [new ErrandControl(1, "textbox", "Email", "input", "password")])
        };

        int turn = 0;
        using var desk = new ErrandDesk(_ => page);
        var completed = new TaskCompletionSource<ErrandState>(TaskCreationOptions.RunContinuationsAsynchronously);
        desk.Completed += s => completed.TrySetResult(s);

        desk.Start(
            "Guard",
            "Try unsafe steps",
            null,
            (_, _, _) =>
            {
                turn++;
                return Task.FromResult(turn switch
                {
                    1 => """{"op":"navigate","url":"http://192.168.1.1/admin"}""",
                    2 => """{"op":"type","id":1,"text":"hunter2"}""",
                    _ => """{"op":"blocked","reason":"Cannot proceed safely"}"""
                });
            },
            (_, _, _) => Task.FromResult(true));

        var finalState = await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(finalState.Status, Is.EqualTo(ErrandStatus.Blocked));
        Assert.That(page.Log, Is.Empty);
    }

    [Test]
    public async Task ErrandDesk_EnforcesMaxRunningAndStopAll()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pages = new List<FakeErrandPage>();
        using var desk = new ErrandDesk(_ =>
        {
            var p = new FakeErrandPage();
            lock (pages) pages.Add(p);
            return p;
        });

        Task<string> WaitModel(string _, string __, CancellationToken ct) =>
            gate.Task.WaitAsync(ct).ContinueWith(_ => """{"op":"done"}""", ct);

        Assert.That(desk.Start("E1", "Goal 1", null, WaitModel, (_, _, _) => Task.FromResult(false)).Started, Is.True);
        Assert.That(desk.Start("E2", "Goal 2", null, WaitModel, (_, _, _) => Task.FromResult(false)).Started, Is.True);
        Assert.That(desk.Start("E3", "Goal 3", null, WaitModel, (_, _, _) => Task.FromResult(false)).Started, Is.True);
        Assert.That(desk.Start("E4", "Goal 4", null, WaitModel, (_, _, _) => Task.FromResult(false)).Started, Is.False);
        Assert.That(desk.Active, Has.Count.EqualTo(ErrandDesk.MaxRunning));

        desk.StopAll();
        await Task.Delay(100);
        Assert.That(desk.Active, Is.Empty);
        Assert.That(pages.All(p => p.Disposed), Is.True);
    }

    [Test]
    public async Task ErrandDesk_StopsAfterMaxSteps()
    {
        var page = new FakeErrandPage();
        using var desk = new ErrandDesk(_ => page);
        var completed = new TaskCompletionSource<ErrandState>(TaskCreationOptions.RunContinuationsAsynchronously);
        desk.Completed += s => completed.TrySetResult(s);

        desk.Start("Loop", "Scroll forever", null, (_, _, _) => Task.FromResult("""{"op":"scroll","dy":100}"""), (_, _, _) => Task.FromResult(false));
        var finalState = await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(finalState.Status, Is.EqualTo(ErrandStatus.Stopped));
        Assert.That(finalState.Step, Is.EqualTo(ErrandDesk.MaxSteps));
        Assert.That(page.Log, Has.Count.EqualTo(ErrandDesk.MaxSteps));
    }

    private sealed class FakeErrandPage : IErrandPage
    {
        public ErrandSnapshot Snapshot { get; set; } = new("https://example.com/", "Example", "", []);
        public List<string> Log { get; } = [];
        public bool Disposed { get; private set; }
        public string? Url => Snapshot.Url;

        public Task NavigateAsync(string url, CancellationToken ct)
        {
            Log.Add("navigate:" + url);
            return Task.CompletedTask;
        }

        public Task<ErrandSnapshot> SnapshotAsync(CancellationToken ct) => Task.FromResult(Snapshot);

        public Task ClickAsync(int id, CancellationToken ct)
        {
            Log.Add($"click:{id}");
            return Task.CompletedTask;
        }

        public Task TypeAsync(int id, string text, CancellationToken ct)
        {
            Log.Add($"type:{id}:{text}");
            return Task.CompletedTask;
        }

        public Task SelectAsync(int id, string value, CancellationToken ct)
        {
            Log.Add($"select:{id}:{value}");
            return Task.CompletedTask;
        }

        public Task ScrollAsync(int dy, CancellationToken ct)
        {
            Log.Add($"scroll:{dy}");
            return Task.CompletedTask;
        }

        public void StopLoading() { }
        public void Dispose() => Disposed = true;
    }
}

using System.Net.Http;
using System.Text.Json;

namespace Touchdown.Tests;

public class TaskRunnerTests
{
    private static readonly AgentAction Click = new("click", 10, 10);

    private static Plan Turn(string status, params AgentAction[] actions) => new("ekran", "not", actions, false, 15, null, status, "sonuç", false);

    private sealed class FakeModel(IEnumerable<Plan> plans, params bool[] verdicts) : IModel
    {
        private readonly Queue<Plan> _plans = new(plans);
        private readonly Queue<bool> _verdicts = new(verdicts);
        public List<string> Efforts { get; } = [];
        public List<string> Histories { get; } = [];

        public Task<Reply<Plan>> DecideAsync(string goal, string history, ScreenView view, string effort, CancellationToken ct)
        {
            Efforts.Add(effort);
            Histories.Add(history);
            return Task.FromResult(new Reply<Plan>(_plans.Dequeue(), 0.01, 1, 10));
        }

        public Task<Reply<Verdict>> VerifyAsync(string goal, string history, string claim, ScreenView view, string effort, CancellationToken ct) =>
            Task.FromResult(new Reply<Verdict>(new Verdict(_verdicts.Dequeue(), "maç sürüyor"), 0.01, 1, 10));

        public Func<Task<Reply<Strategy>>> Review = () => Task.FromResult(new Reply<Strategy>(new Strategy("altın biriktir", [new("bag", "opens the shop")]), 0.02, 1, 10));
        public Task<Reply<Strategy>> ReviewAsync(string goal, string history, ScreenView view, CancellationToken ct) => Review();
    }

    private sealed class FakeDesktop : IDesktop
    {
        public Task<ScreenView> LookAsync(CancellationToken ct) => Task.FromResult(new ScreenView([], 100, 100, "test (test)", []));
        public Task<ActionResult> RunAsync(AgentAction a, ScreenView v, CancellationToken ct) { Actions++; OnRun?.Invoke(); ct.ThrowIfCancellationRequested(); return Task.FromResult(new ActionResult(true, "")); }
        public Action? OnRun;
        public Task<bool> WaitForChangeAsync(Region? r, ScreenView v, bool a, bool reply, TimeSpan l, CancellationToken ct) => Task.FromResult(true);
        public bool Changed;
        public int Actions;
        public bool ChangedSinceLook(Region r, ScreenView v) => Changed;
        public Queue<bool> Targets = new();
        public bool TargetsChanged(IReadOnlyList<AgentAction> a, ScreenView v) => Targets.TryDequeue(out var changed) && changed;
        public Task SettleAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NoLog : IRunLog
    {
        public void Write(string kind, object data) { }
        public void Picture(int turn, byte[] jpeg) { }
    }

    private static Task<RunResult> Run(FakeModel model, Limits? limits = null, CancellationToken ct = default) =>
        new TaskRunner(model, new FakeDesktop(), new NoLog(), limits ?? new Limits(), _ => { }).RunAsync("maçı sonuna kadar oyna", ct);

    [Test]
    public async Task ClaimWithoutProof_DoesNotEndTheTask()
    {
        // The Benson failure: "done" without any step, in the middle of a game.
        var model = new FakeModel([Turn("continue", Click), Turn("finished"), Turn("continue", Click), Turn("finished")], false, true);
        var result = await Run(model);
        Assert.That(result.Ending, Is.EqualTo(Ending.Finished));
        Assert.That(result.Turns, Is.EqualTo(4));
        Assert.That(model.Histories[2], Does.Contain("maç sürüyor"));
        Assert.That(result.Cost, Is.EqualTo(0.06).Within(1e-9));
    }

    [Test]
    public async Task ControlsAndPurposes_StayKnownWhenTheNotesChange()
    {
        var wrong = Turn("continue", Click with { Why = "close the shop" });
        var learned = Turn("continue", Click) with { Controls = [new("round icon", "closes the shop")] };
        var corrected = Turn("continue", Click) with { Notes = "yeni not", Controls = [new("Round icon", "opens the planner")] };
        var model = new FakeModel([wrong, learned, corrected, Turn("finished")], true);
        await Run(model);
        Assert.That(model.Histories[1], Does.Contain("click 10,10 (to close the shop) -> ok"));
        Assert.That(model.Histories[3], Does.Contain("Round icon: opens the planner").And.Not.Contain("closes the shop"));
    }

    [Test]
    public void ControlsAndPurposes_AreRead()
    {
        using var json = JsonDocument.Parse("""{"actions":[{"op":"click","x":1,"y":2,"why":"open the shop"}],"status":"continue","controls":[{"control":"bag","does":"opens the shop"},{"control":"x"},"y"]}""");
        var plan = PlanReader.ReadPlan(json.RootElement);
        Assert.That(plan.Actions[0].Why, Is.EqualTo("open the shop"));
        Assert.That(plan.Controls, Is.EqualTo(new[] { new KnownControl("bag", "opens the shop") }));
    }

    private static FakeModel LongTask() => new([.. Enumerable.Repeat(Turn("continue", Click), 11), Turn("finished")], true);

    [Test]
    public async Task ALongTask_GetsAStrategyAfterTenSteps()
    {
        var model = LongTask();
        var result = await Run(model);
        Assert.That(model.Histories[9], Does.Not.Contain("altın biriktir"));
        Assert.That(model.Histories[10], Does.Contain("altın biriktir").And.Contain("bag: opens the shop"));
        Assert.That(result.Cost, Is.EqualTo(0.15).Within(1e-9));
    }

    [Test, CancelAfter(5000)]
    public async Task ASlowOrFailedReview_NeitherDelaysNorEndsTheTask()
    {
        foreach (var review in new[] { new TaskCompletionSource<Reply<Strategy>>().Task, Task.FromException<Reply<Strategy>>(new ModelException("yok")) })
        {
            var model = LongTask();
            model.Review = () => review;
            Assert.That((await Run(model)).Ending, Is.EqualTo(Ending.Finished));
        }
    }

    [Test]
    public async Task FalseClaims_EndAsUnconfirmed_NotAsFinished()
    {
        var result = await Run(new FakeModel(Enumerable.Repeat(Turn("finished"), 4), false, false, false, false));
        Assert.That(result.Ending, Is.EqualTo(Ending.Unconfirmed));
    }

    [Test]
    public async Task GivingUp_IsQuestionedOnce()
    {
        var model = new FakeModel([Turn("blocked"), Turn("blocked")]);
        var result = await Run(model);
        Assert.That(result.Ending, Is.EqualTo(Ending.NeedsUser));
        Assert.That(model.Histories[1], Does.Contain("Make the decision yourself"));
    }

    [Test]
    public async Task IdleTurns_RaiseEffortAndKeepIt()
    {
        var idle = Turn("continue");
        var act = Turn("continue", Click);
        var model = new FakeModel([idle, act, idle, act, act, Turn("finished")], true);
        await Run(model);
        Assert.That(model.Efforts, Is.EqualTo(new[] { "low", "medium", "low", "medium", "medium", "medium" }));
    }

    [Test]
    public async Task WhatWasRead_IsKept_AndReadingIsNeverDoneWithoutThinking()
    {
        Plan Read(string found) => Turn("continue", new AgentAction("scroll", 10, 10, Amount: -4)) with { Found = found };
        var model = new FakeModel([.. Enumerable.Range(1, 20).Select(i => Read($"mesaj {i}")), Turn("finished")], true);
        await new TaskRunner(model, new FakeDesktop(), new NoLog(), new Limits(), _ => { }) { QuickSteps = true }.RunAsync("oku", default);
        Assert.That(model.Histories[^1], Does.Contain("mesaj 1\n").And.Contain("mesaj 20"));
        Assert.That(model.Efforts, Has.None.EqualTo("quick"));
    }

    [Test]
    public async Task QuickSteps_FollowOnlyAStepThatWorked()
    {
        var act = Turn("continue", Click);
        var move = act with { WaitForChange = true, WaitForReply = true };
        var hard = act with { NextIsHard = true };
        var model = new FakeModel([act, act, Turn("continue"), move, hard, act, Turn("finished"), act, Turn("finished")], false, true);
        await new TaskRunner(model, new FakeDesktop(), new NoLog(), new Limits(), _ => { }) { QuickSteps = true }.RunAsync("iş", default);
        Assert.That(model.Efforts, Is.EqualTo(new[] { "low", "quick", "quick", "low", "low", "medium", "quick", "low", "quick" }));
    }

    [Test]
    public async Task OnlyPausing_CountsAsWatching_AndIsNeverOutdated()
    {
        // A game with a clock: the screen changes all the time, and the model did nothing but pause.
        var pause = Turn("continue", new AgentAction("pause", Amount: 3000)) with { WaitForChange = true, WaitForReply = true, WaitRegion = new Region(0, 0, 50, 50) };
        var model = new FakeModel([pause, pause, Turn("continue", Click), Turn("finished")], true);
        await new TaskRunner(model, new FakeDesktop { Changed = true, Targets = new([false]) }, new NoLog(), new Limits(), _ => { }).RunAsync("oyna", default);
        Assert.That(model.Histories[1], Does.Not.Contain("only watched"));
        Assert.That(model.Histories[2], Does.Contain("only watched for 2 turns"));
    }

    private sealed class FakeService(params string[] answers) : HttpMessageHandler
    {
        private readonly Queue<string> _answers = new(answers);
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            var answer = _answers.Dequeue();
            return new HttpResponseMessage(answer.Length == 0 ? System.Net.HttpStatusCode.BadRequest : System.Net.HttpStatusCode.OK) { Content = new StringContent(answer) };
        }
    }

    [Test]
    public async Task AQuickStepThatIsRefused_IsAskedAgainWithThinking()
    {
        var service = new FakeService("", """{"choices":[{"message":{"tool_calls":[{"function":{"name":"act","arguments":"{\"observation\":\"o\",\"actions\":[],\"status\":\"continue\"}"}}]}}]}""");
        var model = new OpenRouterModel(new HttpClient(service), "test", "anthropic/claude-haiku-5.5");
        await model.DecideAsync("iş", "", new ScreenView([], 100, 100, "test", []), EffortPolicy.Quick, default);
        Assert.That(service.Bodies[0], Does.Contain("\"reasoning\":{\"enabled\":false}").And.Contain("\"tool_choice\":{"));
        Assert.That(service.Bodies[1], Does.Contain("\"reasoning\":{\"effort\":\"low\"}").And.Contain("\"tool_choice\":\"auto\""));
    }

    [TestCase(7, 1, 7)]
    [TestCase(null, 2, 30)]
    [TestCase(900, 1, 60)]
    public void ARequestLimit_IsWaitedFor(int? asked, int attempt, int expected)
    {
        using var response = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
        if (asked is int seconds) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        Assert.That(OpenRouterModel.LimitPause(response, attempt), Is.EqualTo(TimeSpan.FromSeconds(expected)));
    }

    [Test]
    public async Task AnAnswerCutWhileThinking_IsAskedAgainWithMoreRoom()
    {
        var service = new FakeService("""{"choices":[{"finish_reason":"length","message":{"content":""}}]}""",
            """{"choices":[{"message":{"tool_calls":[{"function":{"name":"act","arguments":"{\"observation\":\"o\",\"actions\":[],\"status\":\"continue\"}"}}]}}]}""");
        await new OpenRouterModel(new HttpClient(service), "test", "deepseek/test").DecideAsync("iş", "", new ScreenView([], 100, 100, "test", []), "low", default);
        Assert.That(service.Bodies[0], Does.Contain("\"max_tokens\":3000"));
        Assert.That(service.Bodies[1], Does.Contain("\"max_tokens\":6000"));
    }

    [Test]
    public void StepsWithoutAStatus_Continue_ButAnEmptyAnswerIsRefused()
    {
        using var steps = System.Text.Json.JsonDocument.Parse("""{"observation":"o","actions":[{"op":"click","x":1,"y":2}]}""");
        using var empty = System.Text.Json.JsonDocument.Parse("""{"observation":"o","actions":[]}""");
        Assert.That(PlanReader.ReadPlan(steps.RootElement).Status, Is.EqualTo("continue"));
        Assert.That(() => PlanReader.ReadPlan(empty.RootElement), Throws.TypeOf<FormatException>());
    }

    [TestCase("{\"op\":\"click\",\"idcause\":33}", false)]
    [TestCase("{\"op\":\"click\",\"xaa\":1090,\"yax\":725}", false)]
    [TestCase("{\"op\":\"scroll\",\"amountm\":4}", false)]
    [TestCase("{\"op\":\"click\",\"id\":33}", true)]
    [TestCase("{\"op\":\"click\",\"x\":0,\"y\":5}", true)]
    [TestCase("{\"op\":\"key\",\"text\":\"enter\"}", true)]
    public void AStepWithoutAPlace_IsRefused(string step, bool good)
    {
        // Muse Ember on Google garbled the names, and the program clicked the corner of the screen instead.
        using var plan = System.Text.Json.JsonDocument.Parse($"{{\"observation\":\"o\",\"status\":\"continue\",\"actions\":[{step}]}}");
        Assert.That(() => PlanReader.ReadPlan(plan.RootElement), good ? Throws.Nothing : Throws.TypeOf<FormatException>());
    }

    [Test]
    public void AScrollAfterAMove_HappensWhereThePointerIs()
    {
        using var plan = System.Text.Json.JsonDocument.Parse("{\"observation\":\"o\",\"status\":\"continue\",\"actions\":[{\"op\":\"move\",\"x\":1090,\"y\":400},{\"op\":\"scroll\",\"amount\":4}]}");
        Assert.That(PlanReader.ReadPlan(plan.RootElement).Actions[1], Is.EqualTo(new AgentAction("scroll", 1090, 400, Text: "", Amount: 4)));
    }

    [Test]
    public async Task AMoveThatChangesNothing_IsNotWaitedForLong()
    {
        // An illegal chess move: the board stayed the same and the program waited 15 seconds, twice.
        var board = new byte[ScreenWatch.GridWidth * ScreenWatch.GridHeight];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool changed = await ScreenWatch.WaitForReplyAsync(() => board, TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(400), default, board);
        Assert.That(changed, Is.False);
        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(6)));
    }

    [Test]
    public async Task Budget_StopsTheTask()
    {
        var result = await Run(new FakeModel(Enumerable.Repeat(Turn("continue", Click), 10)), new Limits(Dollars: 0.03));
        Assert.That(result.Ending, Is.EqualTo(Ending.LimitReached));
        Assert.That(result.Turns, Is.LessThanOrEqualTo(4));
    }

    [Test]
    public async Task AtALimit_TheUserCanLetItGoOn()
    {
        int asked = 0;
        var model = new FakeModel([.. Enumerable.Repeat(Turn("continue", Click), 6), Turn("finished")], true);
        var result = await new TaskRunner(model, new FakeDesktop(), new NoLog(), new Limits(Turns: 3), _ => { }) { AskToGoOn = (_, _) => { asked++; return Task.FromResult(true); } }.RunAsync("maç", default);
        Assert.That(result.Ending, Is.EqualTo(Ending.Finished));
        Assert.That(asked, Is.EqualTo(2));
    }

    [Test]
    public async Task EarlierTasksAndWishes_ReachTheNextTask()
    {
        var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"), "memory.json");
        try
        {
            var first = new FakeModel([Turn("continue", Click) with { Controls = [new("bag", "opens the shop")] }, Turn("finished")], true);
            await new TaskRunner(first, new FakeDesktop(), new NoLog(), new Limits(), _ => { }) { Memory = new TaskMemory(file) }.RunAsync("ilk maç" + TaskRunner.SpokenNote, default);
            var second = new FakeModel([Turn("finished")], true);
            await new TaskRunner(second, new FakeDesktop(), new NoLog(), new Limits(), _ => { }) { Memory = new TaskMemory(file), Instructions = "Gmail kullan" }.RunAsync("ikinci", default);
            Assert.That(second.Histories[0], Does.Contain("\"ilk maç\" -> Finished: sonuç").And.Contain("Gmail kullan").And.Contain("bag: opens the shop (from an earlier task)"));
            new TaskMemory(file).Forget();
            Assert.That(new TaskMemory(file).LatestTasks(), Is.Empty);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [TestCase("TacticsUI (DEBUG) (Godot_v4.8)", "TacticsUI (DEBUG) (godot_v4.8)")]
    [TestCase("liste.txt - Not Defteri (notepad)", "Not Defteri (notepad)")]
    [TestCase("Maç - Chess.com - Google Chrome (chrome)", "Chess.com - Google Chrome (chrome)")]
    public void ControlsBelongToAProgramOrSite(string window, string name) => Assert.That(TaskMemory.NameOf(window), Is.EqualTo(name));

    [Test]
    public async Task SessionHistory_CarriesContextAcrossFollowUpTasks_AndResetsStrategy()
    {
        var session = new TaskHistory();
        session.SetStrategy("eski strateji", 1);
        var first = new FakeModel([Turn("continue", Click) with { Notes = "maç notu", Found = "bulunan metin" }, Turn("finished") with { Notes = "" }], true);
        await new TaskRunner(first, new FakeDesktop(), new NoLog(), new Limits(), _ => { }) { History = session }.RunAsync("ilk istek", default);
        session.SetStrategy("ilk iş stratejisi", 2);
        var second = new FakeModel([Turn("finished")], true);
        await new TaskRunner(second, new FakeDesktop(), new NoLog(), new Limits(), _ => { }) { History = session }.RunAsync("devam et", default);
        Assert.That(second.Histories[0], Does.Contain("EARLIER IN THIS SESSION")
            .And.Contain("\"ilk istek\" -> Finished: sonuç")
            .And.Contain("maç notu")
            .And.Contain("bulunan metin")
            .And.Contain("--- NEW REQUEST: \"devam et\" ---"));
        Assert.That(second.Histories[0], Does.Not.Contain("ilk iş stratejisi"));
    }

    [Test]
    public void Memory_RemembersUpdatesForgetsFacts_AndRejectsSecrets()
    {
        var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"), "memory.json");
        try
        {
            var memory = new TaskMemory(file);
            memory.Remember([
                new("user_name", "Halil"),
                new("editor", "VS Code"),
                new("password", "secret123"),
                new("openrouter", "sk-or-v1-secret")
            ]);
            var reloaded = new TaskMemory(file);
            Assert.That(reloaded.SavedFacts(), Does.Contain("user_name: Halil").And.Contain("editor: VS Code"));
            Assert.That(reloaded.SavedFacts(), Does.Not.Contain("secret123").And.Not.Contain("sk-or-"));

            reloaded.Remember([new("editor", "Rider"), new("user_name", "")]);
            var again = new TaskMemory(file);
            Assert.That(again.SavedFacts(), Does.Contain("editor: Rider").And.Not.Contain("user_name"));
            Assert.That(again.Counts().Facts, Is.EqualTo(1));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Test]
    public void Memory_KeepsRecentSessionNotes_AndExpiresOldOnes()
    {
        var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"), "memory.json");
        try
        {
            var memory = new TaskMemory(file);
            memory.Finish("iş", Ending.Finished, "bitti", "satrançta beyazız, kale d4'te");
            var reloaded = new TaskMemory(file);
            Assert.That(reloaded.RecentSessionNotes(), Does.Contain("satrançta beyazız, kale d4'te"));
            Assert.That(reloaded.RecentSessionNotes(DateTime.Now.AddHours(25)), Is.Empty);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Test]
    public void Memory_ReadsOldJsonWithoutFactsOrLastSession()
    {
        var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"), "memory.json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, """{"Tasks":[{"When":"2026-12-27T20:00:00","Goal":"eski","Ending":"Finished","Message":"tamam"}],"Programs":[]}""");
            var memory = new TaskMemory(file);
            Assert.That(memory.LatestTasks(), Does.Contain("\"eski\" -> Finished: tamam"));
            Assert.That(memory.SavedFacts(), Is.Empty);
            Assert.That(memory.RecentSessionNotes(), Is.Empty);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Test]
    public void PlanReader_ReadsRememberEntriesIncludingForget()
    {
        using var json = JsonDocument.Parse("""
            {"observation":"o","actions":[],"status":"finished","message":"ok","remember":[{"key":"name","fact":"Halil"},{"key":"old","fact":""}]}
            """);
        var plan = PlanReader.ReadPlan(json.RootElement);
        Assert.That(plan.Remember, Is.EqualTo(new[] { new MemoryFact("name", "Halil"), new MemoryFact("old", "") }));
    }

    [Test]
    public async Task RememberedFacts_ReachTheNextTaskAcrossReload()
    {
        var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"), "memory.json");
        try
        {
            var first = new FakeModel([Turn("continue", Click) with { Notes = "oturum notu", Remember = [new("project_folder", @"C:\GitHub")] }, Turn("finished") with { Notes = "" }], true);
            await new TaskRunner(first, new FakeDesktop(), new NoLog(), new Limits(), _ => { }) { Memory = new TaskMemory(file) }.RunAsync("ilk", default);
            var second = new FakeModel([Turn("finished")], true);
            await new TaskRunner(second, new FakeDesktop(), new NoLog(), new Limits(), _ => { }) { Memory = new TaskMemory(file) }.RunAsync("sonraki", default);
            Assert.That(second.Histories[0], Does.Contain("WHAT YOU REMEMBER ABOUT THE USER AND THIS PC")
                .And.Contain("project_folder: C:\\GitHub")
                .And.Contain("NOTES FROM PREVIOUS SESSION")
                .And.Contain("oturum notu"));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Test]
    public async Task Stop_EndsAsStopped()
    {
        var result = await Run(new FakeModel([]), ct: new CancellationToken(true));
        Assert.That(result.Ending, Is.EqualTo(Ending.Stopped));
    }

    [TestCase("Sil", true)]
    [TestCase("GÖNDER", true)]
    [TestCase("Satın Al", true)]
    [TestCase("Ödeme yap", true)]
    [TestCase("Send message", true)]
    [TestCase("Silver Oyuncular", false)]
    [TestCase("Yeni maç", false)]
    [TestCase("", false)]
    public void RiskyButtons(string name, bool risky) => Assert.That(SafetyRules.IsRiskyButton(name), Is.EqualTo(risky));

    [Test]
    public void DangerousRoutes_AreClosed()
    {
        Assert.That(SafetyRules.IsBlockedKey("win+r"));
        Assert.That(SafetyRules.IsBlockedKey("win"), Is.False);
        Assert.That(SafetyRules.IsTerminal("WindowsTerminal"));
        Assert.That(SafetyRules.IsPasswordManager("KeePassXC"));
        Assert.That(SafetyRules.IsPasswordManager("notepad"), Is.False);
        Assert.That(SafetyRules.IsAllowedAddress("file:///C:/x.exe"), Is.False);
        Assert.That(SafetyRules.IsAllowedAddress("https://www.chess.com"));
    }

    [Test]
    public void InputSize_MatchesWindows() =>
        Assert.That(System.Runtime.InteropServices.Marshal.SizeOf<Native.Input>(), Is.EqualTo(40));

    [Test]
    public void Keys_AreParsed()
    {
        Assert.That(InputSender.ParseKeys("ctrl+l"), Is.EqualTo(new ushort[] { 0x11, 0x4C }));
        Assert.That(InputSender.ParseKeys("f5"), Is.EqualTo(new ushort[] { 0x74 }));
        Assert.That(InputSender.ParseKeys("nonsense"), Is.Null);
    }

    [TestCase("a", "Notepad", true)]
    [TestCase("YENİ ARAŞTIRMA — İki eklemli", "Notepad", true)]
    [TestCase("satır 1\nsatır 2", "chrome", true)]
    [TestCase("gibi açmak atmak onlar ", "chrome", false)]
    [TestCase("notepad", "StartMenuExperienceHost", false)]
    [TestCase("line1\nline2", "SearchHost", true)]
    public void ClipboardPaste_PolicyChoosesPasteForNotepadAndMultiline_AndKeysForSingleLineBrowser(string text, string process, bool paste) =>
        Assert.That(ClipboardPaste.ShouldPaste(text, process), Is.EqualTo(paste));

    [Test]
    public void ClipboardPaste_NormalizesLineEndingsToCrLf() =>
        Assert.That(ClipboardPaste.NormalizeForClipboard("\n\nA\r\nB\rC"), Is.EqualTo("\r\n\r\nA\r\nB\r\nC"));

    [Test]
    public void UnicodeInputs_PairDownAndUpAtomically_IncludingSpaceAndSurrogates()
    {
        int i = 0;
        var turkish = InputSender.BuildUnicodeInputs("ğ", ref i);
        Assert.That(turkish, Has.Length.EqualTo(2));
        Assert.That(turkish[0].u.key.wScan, Is.EqualTo((ushort)'ğ'));
        Assert.That(turkish[1].u.key.dwFlags & 2u, Is.EqualTo(2u));

        i = 0;
        var space = InputSender.BuildUnicodeInputs(" ", ref i);
        Assert.That(space, Has.Length.EqualTo(2));
        Assert.That(space[0].u.key.wVk, Is.EqualTo((ushort)0x20));

        i = 0;
        var newline = InputSender.BuildUnicodeInputs("\n", ref i);
        Assert.That(newline, Has.Length.EqualTo(2));
        Assert.That(newline[0].u.key.wVk, Is.EqualTo((ushort)0x0D));

        i = 0;
        var emoji = InputSender.BuildUnicodeInputs("🚀", ref i);
        Assert.That(emoji, Has.Length.EqualTo(4));
        Assert.That(i, Is.EqualTo(1));
    }

    [Test]
    public void WordBatches_SeparateWordsAndSpacesAtomically()
    {
        var batches = InputSender.BuildWordBatches("gibi açmak ");
        Assert.That(batches, Has.Count.EqualTo(4));
        Assert.That(batches[0].IsSpace, Is.False);
        Assert.That(batches[0].Inputs, Has.Length.EqualTo(8));
        Assert.That(batches[1].IsSpace, Is.True);
        Assert.That(batches[1].Inputs[0].u.key.wVk, Is.EqualTo((ushort)0x20));
        Assert.That(batches[2].IsSpace, Is.False);
        Assert.That(batches[2].Inputs, Has.Length.EqualTo(10));
        Assert.That(batches[3].IsSpace, Is.True);
    }

    [Test]
    public void WordBatchGaps_LeaveRoomForBrowserCommitAndSpaceReset()
    {
        Assert.That(InputSender.BatchGaps(Pace.Balanced), Is.EqualTo((25, 150)));
        Assert.That(InputSender.BatchGaps(Pace.Of(ActionSpeed.Fast)), Is.EqualTo((20, 130)));
        Assert.That(InputSender.WordGapFor(25, 8), Is.EqualTo(25));
        Assert.That(InputSender.WordGapFor(25, 22), Is.EqualTo(33));
    }

    [Test]
    public void ClickRestoreGuard_RestoresNormalClicks_AndSkipsLongHolds()
    {
        Assert.That(InputSender.ShouldRestoreCursor(0), Is.True);
        Assert.That(InputSender.ShouldRestoreCursor(150), Is.True);
        Assert.That(InputSender.ShouldRestoreCursor(500), Is.False);
    }

    private sealed class FakeClipboardBackend : ClipboardPaste.IClipboardBackend
    {
        public Dictionary<uint, byte[]> Formats { get; } = new();
        public uint Sequence { get; private set; } = 1;
        public int OpenCount { get; private set; }
        public int EmptyCount { get; private set; }
        public uint? UnreadableFormat { get; set; }
        public Action<int>? OnBeforeOpen { get; set; }

        public void SetUnicodeText(string text)
        {
            Formats[ClipboardPaste.CfUnicodeText] = System.Text.Encoding.Unicode.GetBytes(text + "\0");
            Sequence++;
        }

        public void SimulateExternalCopy(uint format, byte[] data)
        {
            Formats.Clear();
            Formats[format] = data;
            Sequence++;
        }

        public bool TryOpen()
        {
            OpenCount++;
            OnBeforeOpen?.Invoke(OpenCount);
            return true;
        }

        public void Close() { }

        public bool Empty()
        {
            EmptyCount++;
            Formats.Clear();
            Sequence++;
            return true;
        }

        public uint GetSequenceNumber() => Sequence;

        public bool TryEnumFormats(out IReadOnlyList<uint> formats)
        {
            formats = Formats.Keys.ToArray();
            return true;
        }

        public bool TryReadBytes(uint format, long maxBytes, out byte[] data)
        {
            if (UnreadableFormat == format || !Formats.TryGetValue(format, out var raw) || raw.Length == 0 || raw.Length > maxBytes)
            {
                data = [];
                return false;
            }
            data = [.. raw];
            return true;
        }

        public bool TryWriteBytes(uint format, byte[] data)
        {
            Formats[format] = [.. data];
            Sequence++;
            return true;
        }
    }

    [Test]
    public async Task ClipboardPaste_SetsNormalizedTextDuringPaste_AndRestoresPrevious()
    {
        var backend = new FakeClipboardBackend();
        backend.SetUnicodeText("önceki pano metni");
        string? seenDuringPaste = null;

        bool pasted = await ClipboardPaste.TryPasteAsync("YENİ ARAŞTIRMA — İki\nsatır", () =>
        {
            seenDuringPaste = ClipboardPaste.ReadUnicodeText(backend);
            return Task.CompletedTask;
        }, Pace.Of(ActionSpeed.Fast), default, backend);

        Assert.That(pasted, Is.True);
        Assert.That(seenDuringPaste, Is.EqualTo("YENİ ARAŞTIRMA — İki\r\nsatır"));
        Assert.That(ClipboardPaste.ReadUnicodeText(backend), Is.EqualTo("önceki pano metni"));
    }

    [Test]
    public async Task ClipboardPaste_RefusesAndPreservesClipboard_WhenUnsupportedFormatIsPresent()
    {
        const uint customFormat = 0xC123;
        var backend = new FakeClipboardBackend();
        backend.SetUnicodeText("metin");
        byte[] customPayload = [1, 2, 3, 4, 5];
        backend.Formats[customFormat] = customPayload;
        uint seqBefore = backend.Sequence;
        bool pasteCalled = false;

        bool pasted = await ClipboardPaste.TryPasteAsync("yeni\nsatır", () =>
        {
            pasteCalled = true;
            return Task.CompletedTask;
        }, Pace.Of(ActionSpeed.Fast), default, backend);

        Assert.That(pasted, Is.False);
        Assert.That(pasteCalled, Is.False);
        Assert.That(backend.EmptyCount, Is.Zero);
        Assert.That(backend.Sequence, Is.EqualTo(seqBefore));
        Assert.That(backend.Formats[customFormat], Is.EqualTo(customPayload));
        Assert.That(ClipboardPaste.ReadUnicodeText(backend), Is.EqualTo("metin"));
    }

    [Test]
    public async Task ClipboardPaste_RefusesAndPreservesClipboard_WhenEntryExceedsLimitOrIsUnreadable()
    {
        var oversized = new FakeClipboardBackend();
        var bigImage = new byte[ClipboardPaste.MaxBackupBytes + 1];
        bigImage[0] = 0x42;
        oversized.Formats[ClipboardPaste.CfDib] = bigImage;
        bool pasteCalled = false;

        bool pastedBig = await ClipboardPaste.TryPasteAsync("a\nb", () => { pasteCalled = true; return Task.CompletedTask; }, Pace.Of(ActionSpeed.Fast), default, oversized);
        Assert.That(pastedBig, Is.False);
        Assert.That(pasteCalled, Is.False);
        Assert.That(oversized.EmptyCount, Is.Zero);
        Assert.That(oversized.Formats[ClipboardPaste.CfDib].Length, Is.EqualTo(ClipboardPaste.MaxBackupBytes + 1));

        var unreadable = new FakeClipboardBackend { UnreadableFormat = ClipboardPaste.CfDib };
        unreadable.Formats[ClipboardPaste.CfDib] = [9, 8, 7];
        bool pastedUnreadable = await ClipboardPaste.TryPasteAsync("a\nb", () => { pasteCalled = true; return Task.CompletedTask; }, Pace.Of(ActionSpeed.Fast), default, unreadable);
        Assert.That(pastedUnreadable, Is.False);
        Assert.That(pasteCalled, Is.False);
        Assert.That(unreadable.EmptyCount, Is.Zero);
        Assert.That(unreadable.Formats[ClipboardPaste.CfDib], Is.EqualTo(new byte[] { 9, 8, 7 }));
    }

    [Test]
    public async Task ClipboardPaste_DoesNotOverwriteConcurrentCopy_BeforeOrDuringRestoreLock()
    {
        // Case 1: User copies new text while sendPaste is running.
        var duringPaste = new FakeClipboardBackend();
        duringPaste.SetUnicodeText("eski");
        bool pasted1 = await ClipboardPaste.TryPasteAsync("geçici\nyapıştır", () =>
        {
            duringPaste.SimulateExternalCopy(ClipboardPaste.CfUnicodeText, System.Text.Encoding.Unicode.GetBytes("kullanıcının yeni kopyası\0"));
            return Task.CompletedTask;
        }, Pace.Of(ActionSpeed.Fast), default, duringPaste);
        Assert.That(pasted1, Is.True);
        Assert.That(ClipboardPaste.ReadUnicodeText(duringPaste), Is.EqualTo("kullanıcının yeni kopyası"));

        // Case 2: User copies new text AFTER pre-check passes and JUST BEFORE TryOpen acquires the restore lock.
        var raceOnLock = new FakeClipboardBackend();
        raceOnLock.SetUnicodeText("eski");
        raceOnLock.OnBeforeOpen = openCount =>
        {
            if (openCount == 2) // restore open
                raceOnLock.SimulateExternalCopy(ClipboardPaste.CfUnicodeText, System.Text.Encoding.Unicode.GetBytes("kilit anında yeni kopya\0"));
        };
        bool pasted2 = await ClipboardPaste.TryPasteAsync("geçici\nyapıştır", () => Task.CompletedTask, Pace.Of(ActionSpeed.Fast), default, raceOnLock);
        Assert.That(pasted2, Is.True);
        Assert.That(ClipboardPaste.ReadUnicodeText(raceOnLock), Is.EqualTo("kilit anında yeni kopya"));
    }

    [Test]
    public void AppUpdater_ParsesAndComparesVersions()
    {
        Assert.That(AppUpdater.ParseVersion("v0.11.23"), Is.EqualTo(new Version(0, 11, 23)));
        Assert.That(AppUpdater.ParseVersion("0.11.23+abc123"), Is.EqualTo(new Version(0, 11, 23)));
        Assert.That(AppUpdater.ParseVersion("not-a-version"), Is.Null);
        Assert.That(AppUpdater.IsNewer(new Version(0, 11, 22), new Version(0, 11, 23)), Is.True);
        Assert.That(AppUpdater.IsNewer(new Version(0, 11, 23), new Version(0, 11, 23)), Is.False);
        Assert.That(AppUpdater.IsNewer(new Version(0, 11, 24), new Version(0, 11, 23)), Is.False);
    }

    [Test]
    public void AppUpdater_SelectsSetupAssetFromReleaseJson()
    {
        const string json = """
            {
              "tag_name": "v0.12.0",
              "html_url": "https://github.com/halilogia/touchdown/releases/tag/v0.12.0",
              "assets": [
                { "name": "Touchdown-v0.12.0-win-x64.zip", "browser_download_url": "https://github.com/halilogia/touchdown/releases/download/v0.12.0/Touchdown-v0.12.0-win-x64.zip" },
                { "name": "Touchdown-Setup.exe", "browser_download_url": "https://github.com/halilogia/touchdown/releases/download/v0.12.0/Touchdown-Setup.exe" }
              ]
            }
            """;
        var update = AppUpdater.ParseRelease(json, new Version(0, 11, 25));
        Assert.That(update, Is.Not.Null);
        Assert.That(update!.Version, Is.EqualTo("0.12.0"));
        Assert.That(update.SetupUrl, Is.EqualTo("https://github.com/halilogia/touchdown/releases/download/v0.12.0/Touchdown-Setup.exe"));
        Assert.That(AppUpdater.ParseRelease(json, new Version(0, 12, 0)), Is.Null);
    }

    [Test]
    public void PlanReader_ExtractsPartialMessageWhileStreaming()
    {
        Assert.That(PlanReader.PartialMessage("""{"observation":"o","actions":[{"op":"type","text":"yok"}],"status":"reply","message":"Evet. """), Is.EqualTo("Evet. "));
        Assert.That(PlanReader.PartialMessage("""{"status":"reply","message":"Sat\u0131r 1\n\"ikinci"""), Is.EqualTo("Satır 1\n\"ikinci"));
        Assert.That(PlanReader.PartialMessage("""{"status":"reply","message":"Tamam.","actions":[]}"""), Is.EqualTo("Tamam."));
        Assert.That(PlanReader.PartialMessage("""{"actions":[{"op":"type","text":"ignored"}]}"""), Is.Empty);
    }

    [Test]
    public async Task ReplyStatus_EndsWithoutVerify_OnlyWhenNoPcInputWasSent()
    {
        var pure = new FakeModel([Turn("reply") with { Message = "Evet, hatırlıyorum." }]);
        var result = await Run(pure);
        Assert.That(result.Ending, Is.EqualTo(Ending.Replied));
        Assert.That(result.Message, Is.EqualTo("Evet, hatırlıyorum."));
        Assert.That(result.Cost, Is.EqualTo(0.01).Within(1e-9), "VerifyAsync must not run for a pure reply");

        var afterClick = new FakeModel([Turn("continue", Click), Turn("reply")], true);
        var checkedResult = await Run(afterClick);
        Assert.That(checkedResult.Ending, Is.EqualTo(Ending.Finished));
        Assert.That(checkedResult.Cost, Is.EqualTo(0.03).Within(1e-9), "VerifyAsync must still run after PC actions");
    }

    [Test]
    public async Task QuickReplyOrReplyWithActions_ContinuesWithThinking_AndWaitForChangeTriggersThought()
    {
        var model = new FakeModel([
            Turn("continue", Click) with { WaitForChange = true },
            Turn("continue", Click),
            Turn("reply") with { Message = "istersen devam edeyim" },
            Turn("reply", Click) with { Message = "tıkladım" },
            Turn("finished") with { Message = "oyun bitti" }
        ], true);

        var result = await new TaskRunner(model, new FakeDesktop(), new NoLog(), new Limits(), _ => { }) { QuickSteps = true }.RunAsync("oyunu oyna", default);

        Assert.That(result.Ending, Is.EqualTo(Ending.Finished));
        Assert.That(result.Message, Is.EqualTo("oyun bitti"));
        Assert.That(model.Efforts, Is.EqualTo(new[] { "low", "low", "quick", "low", "low" }));
        Assert.That(model.Histories[3], Does.Contain("Do not use status `reply`"));
        Assert.That(model.Histories[4], Does.Contain("Do not use status `reply`"));
        Assert.That(result.Cost, Is.EqualTo(0.06).Within(1e-9), "VerifyAsync must run only once for the real finished claim");
    }

    [Test]
    public async Task ScreenWatch_ReturnsOnlyAfterAChangeComesToRest()
    {
        var size = ScreenWatch.GridWidth * ScreenWatch.GridHeight;
        var still = new byte[size];
        var moved = new byte[size];
        Array.Fill(moved, (byte)200, 0, 40);
        int looks = 0;
        Assert.That(await ScreenWatch.WaitAsync(() => ++looks < 4 ? still : moved, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(30), default, 5));
        Assert.That(looks, Is.LessThan(100));
        Assert.That(await ScreenWatch.WaitAsync(() => still, TimeSpan.FromMilliseconds(60), TimeSpan.FromMilliseconds(30), default, 5), Is.False);
    }

    [Test]
    public async Task ScreenWatch_SeesAChangeThatCameBeforeTheWait()
    {
        // The first chess trial: the opponent moved while the model was thinking, and the program then waited 60 s.
        var size = ScreenWatch.GridWidth * ScreenWatch.GridHeight;
        var moved = new byte[size];
        Array.Fill(moved, (byte)200, 0, 40);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.That(await ScreenWatch.WaitAsync(() => moved, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(30), default, 5, seen: new byte[size]));
        Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(2));
    }

    [Test]
    public async Task ScreenWatch_DoesNotWaitForeverOnAMovingPage()
    {
        var size = ScreenWatch.GridWidth * ScreenWatch.GridHeight;
        int looks = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.That(await ScreenWatch.WaitAsync(() => { var a = new byte[size]; Array.Fill(a, (byte)(++looks % 2 * 200)); return a; },
            TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(400), default, 20));
        Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(5));
    }

    [Test]
    public void SeenPart_MatchesAFreshPictureOfTheSamePart()
    {
        // A wait compares a part of the old full picture with a new picture of only that part.
        using var full = new System.Drawing.Bitmap(400, 300, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        for (int x = 0; x < 400; x++) for (int y = 0; y < 300; y++) full.SetPixel(x, y, (x / 25 + y / 25) % 2 == 0 ? System.Drawing.Color.White : System.Drawing.Color.Black);
        var part = new System.Drawing.Rectangle(110, 60, 200, 200);
        using var fresh = full.Clone(part, full.PixelFormat);
        Assert.That(ScreenWatch.Differs(WindowsDesktop.Grey(full, part), WindowsDesktop.Grey(fresh, new System.Drawing.Rectangle(0, 0, 200, 200))), Is.False);
    }

    [Test]
    public async Task StepForAnOldPosition_IsNotDone()
    {
        // The second chess trial: the opponent moved while the model was thinking, and three moves were played on the old board.
        var move = Turn("continue", Click) with { WaitForChange = true, WaitForReply = true, WaitRegion = new Region(0, 0, 50, 50) };
        var desktop = new FakeDesktop { Changed = true };
        var model = new FakeModel([move, move, move, Turn("finished")], true);
        var result = await new TaskRunner(model, desktop, new NoLog(), new Limits(), _ => { }).RunAsync("maç", default);
        Assert.That(result.Ending, Is.EqualTo(Ending.Finished));
        Assert.That(desktop.Actions, Is.EqualTo(2), "the first and the renewed decision act, the outdated one does not");
    }

    [Test]
    public async Task MovingPage_DoesNotCancelSteps_ButAReplacedTargetDoes()
    {
        // The piano page: three good clicks were dropped because something else on the page moved.
        var click = Turn("continue", Click) with { WaitForChange = true, WaitRegion = new Region(0, 0, 90, 90) };
        var desktop = new FakeDesktop { Changed = true, Targets = new([false, false, true, false]) };
        await new TaskRunner(new FakeModel([click, click, click, click, Turn("finished")], true), desktop, new NoLog(), new Limits(), _ => { }).RunAsync("piyano", default);
        Assert.That(desktop.Actions, Is.EqualTo(3));
    }

    [Test]
    public async Task AScreenThatNeverRests_StopsCancellingSteps_ButTheOtherSideStillDoes()
    {
        // The auto battler: every fifth answer was dropped because units moved where the click was meant to go.
        var click = Turn("continue", Click);
        var desktop = new FakeDesktop { Targets = new([true, true, true, true]) };
        await new TaskRunner(new FakeModel([click, click, click, click, click, click, Turn("finished")], true), desktop, new NoLog(), new Limits(), _ => { }).RunAsync("oyna", default);
        Assert.That(desktop.Actions, Is.EqualTo(4), "only the first two moved targets are asked again");

        var move = click with { WaitForChange = true, WaitForReply = true, WaitRegion = new Region(0, 0, 90, 90) };
        var board = new FakeDesktop { Changed = true, Targets = new([true, true, true, true]) };
        await new TaskRunner(new FakeModel([click, click, click, click, move, move, move, Turn("finished")], true), board, new NoLog(), new Limits(), _ => { }).RunAsync("maç", default);
        Assert.That(board.Actions, Is.EqualTo(4), "a step for an old position is still dropped");
    }

    [Test]
    public void PlayedLetters_AreRealKeys()
    {
        Assert.That(InputSender.KeysFor('a', 0x0041), Is.EqualTo(new ushort[] { 0x41 }));
        Assert.That(InputSender.KeysFor('A', 0x0141), Is.EqualTo(new ushort[] { 0x10, 0x41 }));
        Assert.That(InputSender.KeysFor(' ', 0x0020), Is.Empty);
        Assert.That(InputSender.KeysFor('@', 0x0651), Is.Empty);
    }

    [Test]
    public async Task WaitForReply_DoesNotStopAtTheAgentsOwnMove()
    {
        var size = ScreenWatch.GridWidth * ScreenWatch.GridHeight;
        byte[] Board(int cells) { var b = new byte[size]; Array.Fill(b, (byte)200, 0, cells); return b; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        byte[] Now() => clock.ElapsedMilliseconds < 1200 ? Board(40) : Board(400);
        Assert.That(await ScreenWatch.WaitForReplyAsync(Now, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(300), default, Board(0), 30));
        Assert.That(clock.ElapsedMilliseconds, Is.InRange(1400, 3500));
    }

    private sealed class ThinkingModel(Action whileThinking) : IModel
    {
        public List<string> Goals { get; } = [];
        public async Task<Reply<Plan>> DecideAsync(string goal, string history, ScreenView view, string effort, CancellationToken ct)
        {
            Goals.Add(goal);
            if (Goals.Count == 1) { whileThinking(); await Task.Delay(Timeout.Infinite, ct); }
            return new Reply<Plan>(Turn("finished"), 0.01, 1, 10);
        }
        public Task<Reply<Verdict>> VerifyAsync(string goal, string history, string claim, ScreenView view, string effort, CancellationToken ct) =>
            Task.FromResult(new Reply<Verdict>(new Verdict(goal.Contains("e4"), "e4 yok"), 0.01, 1, 10));
        public Task<Reply<Strategy>> ReviewAsync(string goal, string history, ScreenView view, CancellationToken ct) => throw new NotSupportedException();
    }

    [Test, CancelAfter(5000)]
    public async Task WordsSaidDuringTheTask_InterruptThinking_AndChangeTheTask()
    {
        TaskRunner runner = null!;
        var model = new ThinkingModel(() => runner.Tell("önce e4 oyna"));
        runner = new TaskRunner(model, new FakeDesktop(), new NoLog(), new Limits(), _ => { });
        var result = await runner.RunAsync("maçı oyna", default);
        Assert.That(result.Ending, Is.EqualTo(Ending.Finished));
        Assert.That(model.Goals, Has.Count.EqualTo(2));
        Assert.That(model.Goals[1], Does.StartWith("maçı oyna").And.Contain("- önce e4 oyna"));
    }

    [Test]
    public void ToolCall_IsRead()
    {
        using var json = JsonDocument.Parse("""
            {"choices":[{"message":{"tool_calls":[{"function":{"name":"act","arguments":"{\"observation\":\"o\",\"notes\":\"n\",\"actions\":[{\"op\":\"click\",\"id\":3}],\"status\":\"continue\",\"wait\":\"other_side\"}"}}]}}]}
            """);
        using var arguments = JsonDocument.Parse(PlanReader.ToolArguments(json.RootElement)!);
        var plan = PlanReader.ReadPlan(arguments.RootElement);
        Assert.That(plan.Actions.Single().Id, Is.EqualTo(3));
        Assert.That(plan.WaitForChange && plan.WaitForReply);
        Assert.That(plan.MaxWaitSeconds, Is.EqualTo(15));
    }

    private static async Task<(FakeDesktop Desktop, List<Phase> Phases, FakeModel Model)> RunWithTouch(TimeSpan busy, bool whileActing)
    {
        var desktop = new FakeDesktop();
        var phases = new List<Phase>();
        TaskRunner? runner = null;
        var model = new FakeModel([Turn("continue", Click, Click), Turn("continue", Click), Turn("finished")], true);
        bool touched = false;
        runner = new TaskRunner(model, desktop, new NoLog(), new Limits(), p =>
        {
            phases.Add(p.Phase);
            if (!whileActing && p.Phase == Phase.Acting && !touched) { touched = true; runner!.Touched(); }
        }) { Busy = busy };
        if (whileActing) desktop.OnRun = () => { if (!touched) { touched = true; runner.Touched(); } };
        var result = await runner.RunAsync("iş", default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(result.Ending, Is.EqualTo(Ending.Finished));
        return (desktop, phases, model);
    }

    [Test]
    public async Task TouchingTheMouseDuringAStep_StopsIt_AndGoesOnByItself()
    {
        var (desktop, phases, model) = await RunWithTouch(TimeSpan.FromMilliseconds(200), whileActing: true);
        Assert.That(phases, Does.Contain(Phase.Paused));
        Assert.That(desktop.Actions, Is.EqualTo(2), "the second click of the first turn must not happen");
        Assert.That(model.Histories[1], Does.Contain("stopped halfway"));
    }

    [Test]
    public async Task TouchingTheMouseRightBeforeAStep_Pauses()
    {
        var (desktop, phases, _) = await RunWithTouch(TimeSpan.FromMilliseconds(500), whileActing: false);
        Assert.That(phases, Does.Contain(Phase.Paused));
        Assert.That(desktop.Actions, Is.EqualTo(1));
    }

    [Test]
    public async Task WhileTheUserKeepsTouching_ItStaysPaused()
    {
        var desktop = new FakeDesktop();
        var model = new FakeModel([Turn("continue", Click), Turn("finished")], true);
        var busy = TimeSpan.FromMilliseconds(400);
        var runner = new TaskRunner(model, desktop, new NoLog(), new Limits(), _ => { }) { Busy = busy };
        bool touched = false;
        desktop.OnRun = () => { if (!touched) { touched = true; runner.Touched(); } };
        var run = runner.RunAsync("iş", default);
        for (int i = 0; i < 8; i++) { await Task.Delay(100); runner.Touched(); }
        Assert.That(model.Histories, Has.Count.EqualTo(1), "it must not look again while the user is busy");
        Assert.That((await run.WaitAsync(TimeSpan.FromSeconds(5))).Ending, Is.EqualTo(Ending.Finished));
    }

    [Test]
    public async Task ATouchThatIsOver_OnlyMakesItLookAgain()
    {
        var (desktop, phases, _) = await RunWithTouch(TimeSpan.Zero, whileActing: false);
        Assert.That(phases, Does.Not.Contain(Phase.Paused));
        Assert.That(desktop.Actions, Is.EqualTo(1));
    }

    [TestCase(0x41u, false, true)]
    [TestCase(0x11u, true, false)]
    [TestCase(0x20u, true, false)]
    [TestCase(0xAFu, false, false)]
    public void ModifiersSoundKeysAndTheShortcut_AreNotTakingOver(uint key, bool ctrl, bool work) => Assert.That(UserInput.IsWork(key, ctrl), Is.EqualTo(work));

    [Test]
    public async Task AdaptiveSettle_ReturnsEarlyWhenScreenAlreadyChanged_AndFastCaptureIsTighter()
    {
        var size = ScreenWatch.GridWidth * ScreenWatch.GridHeight;
        var before = new byte[size];
        var after = new byte[size];
        Array.Fill(after, (byte)200);

        var balanced = WindowsDesktop.SettleTimings(ActionSpeed.Balanced, fastCapture: false);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool changed = await ScreenWatch.WaitAsync(() => after, balanced.Limit, balanced.Quiet, default, intervalMs: balanced.IntervalMs, seen: before);
        clock.Stop();

        Assert.That(changed, Is.True);
        Assert.That(clock.ElapsedMilliseconds, Is.LessThan((long)balanced.Limit.TotalMilliseconds - 150));

        var normalProfile = WindowsDesktop.CaptureProfile(false);
        var fastProfile = WindowsDesktop.CaptureProfile(true);
        Assert.That(normalProfile.Width, Is.EqualTo(1280));
        Assert.That(fastProfile.Width, Is.EqualTo(1024));
        Assert.That(fastProfile.JpegQuality, Is.EqualTo(75L));
        Assert.That(fastProfile.ElementTimeoutMs, Is.EqualTo(350));

        var fastSettle = WindowsDesktop.SettleTimings(ActionSpeed.Balanced, fastCapture: true);
        Assert.That(fastSettle.Limit, Is.LessThan(balanced.Limit));
        Assert.That(fastSettle.Quiet, Is.LessThan(balanced.Quiet));

        var normalWatch = WindowsDesktop.WatchTimings(ActionSpeed.Balanced, fastCapture: false);
        var fastWatch = WindowsDesktop.WatchTimings(ActionSpeed.Balanced, fastCapture: true);
        Assert.That(fastWatch.PageRest, Is.LessThan(normalWatch.PageRest));
        Assert.That(fastWatch.ReplyRest, Is.LessThan(normalWatch.ReplyRest));
        Assert.That(fastWatch.PageIntervalMs, Is.LessThan(normalWatch.PageIntervalMs));
    }

    [Test]
    public void AppUpdater_RejectsUntrustedReleaseAndSetupUrls()
    {
        Assert.That(AppUpdater.IsTrustedReleaseUrl("https://github.com/halilogia/touchdown/releases/tag/v0.12.0"), Is.True);
        Assert.That(AppUpdater.IsTrustedReleaseUrl("https://objects.githubusercontent.com/github-production-release-asset/Touchdown-Setup.exe"), Is.True);
        Assert.That(AppUpdater.IsTrustedReleaseUrl("http://github.com/halilogia/touchdown"), Is.False);
        Assert.That(AppUpdater.IsTrustedReleaseUrl("https://evil.example/Touchdown-Setup.exe"), Is.False);
        Assert.That(AppUpdater.IsTrustedReleaseUrl("file:///C:/Windows/System32/cmd.exe"), Is.False);

        const string maliciousJson = """
            {
              "tag_name": "v9.9.9",
              "html_url": "https://evil.example/phish",
              "assets": [
                { "name": "Touchdown-Setup.exe", "browser_download_url": "https://evil.example/Touchdown-Setup.exe" }
              ]
            }
            """;
        var parsed = AppUpdater.ParseRelease(maliciousJson, new Version(0, 11, 35));
        Assert.That(parsed, Is.Not.Null);
        Assert.That(parsed!.SetupUrl, Is.Null);
        Assert.That(parsed.ReleaseUrl, Is.EqualTo(AppUpdater.ReleasesUrl));
    }

    [Test]
    public async Task FileRunLog_SupportsConcurrentWrites_AndPrunesOldLogs()
    {
        var root = Path.Combine(Path.GetTempPath(), "touchdown-log-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var log = new FileRunLog(false, root, maxKeep: 50);
            var writers = Enumerable.Range(0, 8)
                .Select(w => Task.Run(() => { for (int i = 0; i < 20; i++) log.Write("ev", new { w, i }); }))
                .ToArray();
            await Task.WhenAll(writers);

            var lines = File.ReadAllLines(Path.Combine(log.Folder, "run.jsonl"));
            Assert.That(lines, Has.Length.EqualTo(160));
            foreach (var line in lines) Assert.DoesNotThrow(() => JsonDocument.Parse(line).Dispose());

            for (int i = 0; i < 5; i++)
            {
                var d = Path.Combine(root, $"2026-01-01_00-00-0{i}_000");
                Directory.CreateDirectory(d);
                Directory.SetCreationTimeUtc(d, new DateTime(2026, 1, 1, 0, 0, i, DateTimeKind.Utc));
            }
            FileRunLog.PruneOldLogs(root, maxKeep: 3);
            Assert.That(Directory.GetDirectories(root), Has.Length.EqualTo(3));
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public void PlanReader_AcceptsWholeNumberFloatElementId()
    {
        using var json = JsonDocument.Parse("""{"observation":"o","actions":[{"op":"click","id":3.0}],"status":"continue"}""");
        var plan = PlanReader.ReadPlan(json.RootElement);
        Assert.That(plan.Actions[0].Id, Is.EqualTo(3));
    }

    [Test]
    public void OpenRouterModel_LimitPause_RespectsRetryAfterDate()
    {
        using var resp = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
        resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(12));
        var pause = OpenRouterModel.LimitPause(resp, 1);
        Assert.That(pause.TotalSeconds, Is.InRange(8, 13));

        resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.That(OpenRouterModel.LimitPause(resp, 1), Is.EqualTo(TimeSpan.FromSeconds(60)));
    }

    [Test]
    public void TaskMemory_BlocksExtendedSecretPatterns()
    {
        var file = Path.Combine(Path.GetTempPath(), "touchdown-mem-sec-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var mem = new TaskMemory(file);
            mem.Remember([
                new MemoryFact("cvv", "123"),
                new MemoryFact("note1", "sk-ant-api03-secret"),
                new MemoryFact("note2", "Bearer eyJhbGciOi"),
                new MemoryFact("preferred_editor", "VS Code")
            ]);
            var saved = mem.SavedFacts();
            Assert.That(saved, Does.Contain("preferred_editor: VS Code"));
            Assert.That(saved, Does.Not.Contain("123"));
            Assert.That(saved, Does.Not.Contain("sk-ant-"));
            Assert.That(saved, Does.Not.Contain("Bearer "));
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }

    [Test]
    public void InputSender_TabCharacter_UsesRealVkTab()
    {
        int i = 0;
        var tab = InputSender.BuildUnicodeInputs("\t", ref i);
        Assert.That(tab, Has.Length.EqualTo(2));
        Assert.That(tab[0].u.key.wVk, Is.EqualTo((ushort)0x09));
        Assert.That(tab[1].u.key.wVk, Is.EqualTo((ushort)0x09));
        Assert.That(tab[1].u.key.dwFlags & 2u, Is.EqualTo(2u));
    }

    [Test]
    public void TrayIcon_FitTooltip_CapsAt63Characters()
    {
        var longText = new string('A', 90);
        var fitted = Touchdown.UI.TrayIcon.FitTooltip(longText);
        Assert.That(fitted.Length, Is.EqualTo(63));
        Assert.That(fitted, Does.EndWith("…"));
        Assert.That(Touchdown.UI.TrayIcon.FitTooltip("Touchdown v0.11.35"), Is.EqualTo("Touchdown v0.11.35"));
    }

    private sealed class IntegrationFakeDesktop : IDesktop
    {
        public Func<int, ScreenView> Look { get; init; } = _ => new ScreenView([], 100, 100, "App", []);
        public List<AgentAction> Executed { get; } = [];
        private int _looks;
        public Task<ScreenView> LookAsync(CancellationToken ct) => Task.FromResult(Look(++_looks));
        public Task<ActionResult> RunAsync(AgentAction action, ScreenView view, CancellationToken ct) { Executed.Add(action); return Task.FromResult(new ActionResult(true, "")); }
        public Task<bool> WaitForChangeAsync(Region? region, ScreenView view, bool afterActions, bool forReply, TimeSpan limit, CancellationToken ct) => Task.FromResult(false);
        public bool ChangedSinceLook(Region region, ScreenView view) => false;
        public bool TargetsChanged(IReadOnlyList<AgentAction> actions, ScreenView view) => false;
        public Task SettleAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class IntegrationFakeModel : IModel
    {
        public Queue<Plan> Plans { get; } = new();
        public Action<Action<AgentAction>?>? OnStream { get; init; }
        public List<string> Efforts { get; } = [];
        public int VerifyCalls { get; private set; }
        public Task<Reply<Plan>> DecideAsync(string goal, string history, ScreenView view, string effort, CancellationToken ct) =>
            DecideAsync(goal, history, view, effort, null, null, ct);
        public Task<Reply<Plan>> DecideAsync(string goal, string history, ScreenView view, string effort, Action<string>? onText, Action<AgentAction>? onAction, CancellationToken ct)
        {
            Efforts.Add(effort);
            OnStream?.Invoke(onAction);
            return Task.FromResult(new Reply<Plan>(Plans.Dequeue(), 0.01, 0.1, 10));
        }
        public Task<Reply<Verdict>> VerifyAsync(string goal, string history, string claim, ScreenView view, string effort, CancellationToken ct)
        {
            VerifyCalls++;
            return Task.FromResult(new Reply<Verdict>(new Verdict(true, ""), 0.01, 0.1, 5));
        }
        public Task<Reply<Strategy>> ReviewAsync(string goal, string history, ScreenView view, CancellationToken ct) =>
            Task.FromResult(new Reply<Strategy>(new Strategy("ok", []), 0.0, 0.1, 5));
    }

    private sealed class NullRunLog : IRunLog
    {
        public void Write(string kind, object data) { }
        public void Picture(int turn, byte[] jpeg) { }
    }

    [Test]
    public async Task DoneGate_BouncesOnce_OnNewlyAppearedCommitButton()
    {
        var baseView = new ScreenView([], 100, 100, "App", [new ScreenElement(1, "Button", "Open", 10, 10)]);
        var confirmView = new ScreenView([], 100, 100, "App", [
            new ScreenElement(1, "Button", "Open", 10, 10),
            new ScreenElement(2, "Button", "Confirm transfer", 50, 50)
        ]);
        var desktop = new IntegrationFakeDesktop { Look = n => n == 1 ? baseView : confirmView };
        var model = new IntegrationFakeModel();
        model.Plans.Enqueue(new Plan("clicked", "", [new AgentAction("click", Id: 1)], false, 15, null, "finished", "Done", false));
        model.Plans.Enqueue(new Plan("confirmed", "", [new AgentAction("click", Id: 2)], false, 15, null, "finished", "Done", false));
        var runner = new TaskRunner(model, desktop, new NullRunLog(), new Limits(), _ => { });
        var result = await runner.RunAsync("Send transfer", CancellationToken.None);
        Assert.That(result.Ending, Is.EqualTo(Ending.Finished));
        Assert.That(model.VerifyCalls, Is.EqualTo(1));
        Assert.That(desktop.Executed.Select(a => a.Id), Is.EqualTo(new int?[] { 1, 2 }));
    }

    [Test]
    public async Task SpendingGuard_DailyLimit_TriggersAskToGoOnAndStopsOnRefusal()
    {
        var file = Path.Combine(Path.GetTempPath(), "touchdown-spend-int-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var spending = new SpendingGuard(file);
            spending.Record(5.0);
            var asked = false;
            var model = new IntegrationFakeModel();
            var runner = new TaskRunner(model, new IntegrationFakeDesktop(), new NullRunLog(), new Limits(Dollars: 1.0), _ => { })
            {
                Spending = spending,
                DailyLimit = 5.0,
                AskToGoOn = (_, _) => { asked = true; return Task.FromResult(false); }
            };
            var result = await runner.RunAsync("Do work", CancellationToken.None);
            Assert.That(asked, Is.True);
            Assert.That(result.Ending, Is.EqualTo(Ending.LimitReached));
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }

    [Test]
    public async Task CloseUpAction_IsNotInput_AndTriggersThinkNext()
    {
        var model = new IntegrationFakeModel();
        model.Plans.Enqueue(new Plan("zoom", "", [new AgentAction("closeup", X: 50, Y: 50)], false, 15, null, "continue", "", false));
        model.Plans.Enqueue(new Plan("done", "", [], false, 15, null, "reply", "Read it", false));
        var desktop = new IntegrationFakeDesktop();
        var runner = new TaskRunner(model, desktop, new NullRunLog(), new Limits(), _ => { }) { QuickSteps = true };
        var result = await runner.RunAsync("Read small text", CancellationToken.None);
        Assert.That(result.Ending, Is.EqualTo(Ending.Replied));
        Assert.That(model.Efforts, Is.EqualTo(new[] { "low", "medium" }));
        Assert.That(desktop.Executed.Select(a => a.Op), Is.EqualTo(new[] { "closeup" }));
    }

    [Test]
    public async Task StreamActions_ExecutesStreamedPrefixOnceWithoutDoubling()
    {
        var first = new AgentAction("click", X: 10, Y: 10);
        var second = new AgentAction("click", X: 20, Y: 20);
        var model = new IntegrationFakeModel { OnStream = cb => cb?.Invoke(first) };
        model.Plans.Enqueue(new Plan("two clicks", "", [first, second], false, 15, null, "finished", "Done", false));
        var desktop = new IntegrationFakeDesktop();
        var runner = new TaskRunner(model, desktop, new NullRunLog(), new Limits(), _ => { }) { StreamActions = true };
        var result = await runner.RunAsync("Click both", CancellationToken.None);
        Assert.That(result.Ending, Is.EqualTo(Ending.Finished));
        Assert.That(desktop.Executed, Has.Count.EqualTo(2));
        Assert.That(desktop.Executed[0].X, Is.EqualTo(10));
        Assert.That(desktop.Executed[1].X, Is.EqualTo(20));
    }

    /// <summary>Moves the real mouse a little and back, so it runs only when asked for by name.</summary>
    [Test, Explicit]
    public async Task TheAgentsOwnMouse_IsNotTheUser()
    {
        int touches = 0;
        GC.KeepAlive(new UserInput(() => { }, () => { }, () => Interlocked.Increment(ref touches), () => false));
        Native.GetCursorPos(out var start);
        for (int i = 1; i <= 10; i++) { InputSender.Move(start.X + i * 12, start.Y); await Task.Delay(20); }
        await InputSender.ScrollAsync(start.X, start.Y, 0, default);
        InputSender.Move(start.X, start.Y);
        await Task.Delay(200);
        Assert.That(touches, Is.Zero);
    }
}

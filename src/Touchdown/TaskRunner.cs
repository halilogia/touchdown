namespace Touchdown;

public sealed record Limits(int Turns = 300, double Dollars = 0.50, int Minutes = 60);

public enum Ending { Finished, Replied, NeedsUser, Unconfirmed, LimitReached, Stopped, Failed }

public sealed record RunResult(Ending Ending, string Message, int Turns, double Cost, TimeSpan Duration);

/// <summary>
/// Works on one task until it is proven finished. The model never ends a task alone: a claim of being finished is
/// checked against a fresh screen, and giving up is questioned once.
/// </summary>
public sealed class TaskRunner(IModel model, IDesktop desktop, IRunLog log, Limits limits, Action<Progress> report)
{
    private const string SaidHeading =
        "\n\nWHAT THE USER SAID WHILE YOU WORKED (newest last. Each line adds to the task; it replaces something earlier only if the two cannot both be done. " +
        "A question is answered in passing with a bubble: then status stays `continue` and the unfinished work goes on, such as a game that is still running. Lines without (typed) were heard " +
        "by speech recognition, so read those as the closest sensible request. Ignore it if it clearly was not meant for you, such as talk in the room or a video):";

    /// <summary>Added to a spoken task. The model that reads the task corrects it, so no word list is needed.</summary>
    public const string SpokenNote =
        "\n(This was spoken and written down by speech recognition, which can mishear words and spells unknown names as they sound, and numbers as words. " +
        "Read it as the closest sensible request. Before sending, deleting or buying, treat a doubtful name or number as risky.)";

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _said = new();
    private volatile CancellationTokenSource? _interrupt;

    /// <summary>Adds something the user said while the task runs. Thinking and waiting stop at once, so it counts for the very next step.</summary>
    public void Tell(string words, bool typed = false)
    {
        _said.Enqueue(typed ? $"(typed) {words}" : words);
        try { _interrupt?.Cancel(); }
        catch (ObjectDisposedException) { } // that turn just ended; the next one reads the words
    }

    private long _touched;
    private int _touches;
    private volatile CancellationTokenSource? _hands;

    /// <summary>Easy steps are decided without thinking.</summary>
    public bool QuickSteps { get; init; }

    /// <summary>What the user always wants, whatever the task is.</summary>
    public string Instructions { get; init; } = "";

    /// <summary>What earlier tasks left behind. Null when the user does not want it.</summary>
    public TaskMemory? Memory { get; init; }

    /// <summary>Shared history of the open session. When omitted, this task runs with a fresh history.</summary>
    public TaskHistory? History { get; init; }

    /// <summary>Asks whether to go on when a limit is reached. Without it the task ends there.</summary>
    public Func<string, CancellationToken, Task<bool>>? AskToGoOn { get; init; }

    /// <summary>Called while the model is streaming its reply message, so the user can read it word by word.</summary>
    public Action<string>? OnStreamText { get; init; }

    /// <summary>Runs safe non-risky actions sequentially as soon as they finish streaming.</summary>
    public bool StreamActions { get; init; }

    /// <summary>Persistent daily spend ledger. Null disables daily spending tracking.</summary>
    public SpendingGuard? Spending { get; init; }

    /// <summary>Daily USD cap enforced when <see cref="Spending"/> is set. Zero disables the daily cap.</summary>
    public double DailyLimit { get; init; }

    /// <summary>The user counts as busy for this long after the last touch. Then the task goes on by itself.</summary>
    internal TimeSpan Busy { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>The user used the mouse or keyboard. A click or typing that is under way stops at once.</summary>
    public void Touched()
    {
        Interlocked.Exchange(ref _touched, Environment.TickCount64);
        Interlocked.Increment(ref _touches);
        try { _hands?.Cancel(); }
        catch (ObjectDisposedException) { } // that step just ended
    }

    private const int MaxRejectedClaims = 4;
    private const int MaxIdleTurns = 8;
    private const int MaxWatchingTurns = 2;
    /// <summary>A place to click that changes this often belongs to a screen that moves by itself, such as a game with a clock.</summary>
    private const int MaxMovedTargets = 2;
    private const int ShortTask = 3; // turns; there is little in it that could be missing

    public async Task<RunResult> RunAsync(string goal, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var history = History ?? new TaskHistory();
        bool includeLastSession = !history.HasExchanges;
        history.Background = Background(includeLastSession);
        var asked = goal.Replace(SpokenNote, "").Trim();
        history.StartTask(asked);
        var most = limits;
        var programs = new HashSet<string>();
        var effort = new EffortPolicy(QuickSteps);
        var doneGate = new DoneGate();
        using var review = new StrategyReview(model, log, Memory);
        double cost = 0, extraDaily = 0;
        int turn = 0, rejected = 0, idle = 0, watching = 0, movedTargets = 0;
        bool gaveUpBefore = false, askedAgain = false, anyActed = false;
        Region? watched = null;

        void RecordSpend(double delta)
        {
            if (delta <= 0) return;
            cost += delta;
            Spending?.Record(delta);
        }

        RunResult End(Ending ending, string message)
        {
            var result = new RunResult(ending, message, turn, cost, clock.Elapsed);
            history.EndTask(asked, ending, message);
            log.Write("end", new { ending = ending.ToString(), message, turn, cost, seconds = clock.Elapsed.TotalSeconds });
            try { Memory?.Finish(asked, ending, message, history.Notes); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write("memory_failed", new { e.Message }); }
            return result;
        }

        TimeSpan BusyLeft() => Busy - TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _touched));

        async Task PauseAsync()
        {
            log.Write("paused", new { turn });
            clock.Stop();
            report(new Progress(Phase.Paused, turn, cost));
            // Every new touch makes the wait longer.
            while (BusyLeft() is var left && left > TimeSpan.Zero) await Task.Delay(left, ct);
            clock.Start();
            log.Write("resumed", new { turn });
        }

        log.Write("start", new { goal, QuickSteps });
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (LimitReached(most, turn, cost, clock.Elapsed) is { } reached)
                {
                    clock.Stop();
                    bool goOn = AskToGoOn is not null && await AskToGoOn(reached, ct);
                    clock.Start();
                    log.Write("limit", new { turn, cost, reached, goOn });
                    if (!goOn) return End(Ending.LimitReached, reached);
                    // As much again from here, so that the next question does not follow at once for another limit.
                    most = new Limits(turn + limits.Turns, cost + limits.Dollars, (int)clock.Elapsed.TotalMinutes + limits.Minutes);
                }
                else if (Spending is not null && DailyLimit > 0 && Spending.IsDailyLimitReached(DailyLimit, extraDaily))
                {
                    var dailyMsg = SpendingGuard.DailyLimitMessage(Spending.TodaySpend(), DailyLimit + extraDaily);
                    clock.Stop();
                    bool goOn = AskToGoOn is not null && await AskToGoOn(dailyMsg, ct);
                    clock.Start();
                    log.Write("daily_limit", new { turn, today = Spending.TodaySpend(), limit = DailyLimit + extraDaily, goOn });
                    if (!goOn) return End(Ending.LimitReached, dailyMsg);
                    extraDaily += DailyLimit;
                }

                using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _interrupt = interrupt;
                if (!_said.IsEmpty && !goal.Contains(SaidHeading, StringComparison.Ordinal)) goal += SaidHeading;
                while (_said.TryDequeue(out var words))
                {
                    goal += $"\n- {words}";
                    gaveUpBefore = false;
                    effort.ThinkNext();
                    log.Write("said", new { turn, words });
                }

                turn++;
                report(new Progress(Phase.Thinking, turn, cost));
                int touches = Volatile.Read(ref _touches);
                var view = await desktop.LookAsync(ct);
                doneGate.Saw(view.Elements);
                log.Picture(turn, view.Jpeg);
                if (Memory is not null && programs.Add(view.Window))
                    foreach (var control in Memory.ControlsOf(view.Window)) history.Recall(control);
                RecordSpend(review.Update(turn, goal, history, view));
                var used = effort.Next;

                var streamedResults = new List<string>();
                int streamedCount = 0;
                bool streamedActed = false, streamedFailed = false, streamedUserActed = false, streamedHalfway = false, streamedClosed = false;
                var streamChannel = StreamActions && !askedAgain && watched is null
                    ? System.Threading.Channels.Channel.CreateUnbounded<AgentAction>()
                    : null;
                Task? streamWorker = null;
                var pressedThisTurn = new List<ScreenElement>();
                if (streamChannel is not null)
                {
                    streamWorker = Task.Run(async () =>
                    {
                        await foreach (var action in streamChannel.Reader.ReadAllAsync(ct))
                        {
                            if (streamedFailed || streamedUserActed || !_said.IsEmpty) break;
                            bool usesInput = UsesInput(action);
                            if (usesInput && Volatile.Read(ref _touches) != touches) { streamedUserActed = true; break; }
                            if (usesInput && action.IsClick && desktop.TargetsChanged([action], view)) break;
                            using var hands = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            if (usesInput) _hands = hands;
                            ActionResult res;
                            try { res = await desktop.RunAsync(action, view, hands.Token); }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                            {
                                streamedResults.Add($"{Describe(action)} -> stopped halfway, because the user used the mouse or keyboard");
                                streamedUserActed = streamedHalfway = true;
                                break;
                            }
                            finally { _hands = null; }
                            streamedCount++;
                            streamedResults.Add($"{Describe(action)} -> {(res.Ok ? "ok" : "FAILED: " + res.Detail)}");
                            streamedActed |= res.Ok && action.Op != "pause";
                            if (res.Ok && action.IsClick && action.Id is int cid && view.Elements.FirstOrDefault(e => e.Id == cid) is { } el)
                                pressedThisTurn.Add(el);
                            if (!res.Ok) { streamedFailed = true; break; }
                        }
                    }, ct);
                }

                bool CanStreamAction(AgentAction a) =>
                    !streamedClosed && !a.Risky && a.Op is "click" or "double_click" or "move" or "scroll" or "type" or "key" or "pause";

                Action<AgentAction>? onAction = streamChannel is null ? null : action =>
                {
                    // Stop streaming prefix as soon as a risky/dependent/drawing/closeup op appears so execution order stays exact.
                    if (!CanStreamAction(action)) { streamedClosed = true; return; }
                    streamChannel.Writer.TryWrite(action);
                };

                Reply<Plan> reply;
                try
                {
                    reply = onAction is not null
                        ? await model.DecideAsync(goal, history.ToString(), view, used, OnStreamText, onAction, interrupt.Token)
                        : await model.DecideAsync(goal, history.ToString(), view, used, OnStreamText, interrupt.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    streamChannel?.Writer.TryComplete();
                    if (streamWorker is not null) { try { await streamWorker; } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } }
                    continue;
                }
                finally
                {
                    streamChannel?.Writer.TryComplete();
                }
                if (streamWorker is not null) await streamWorker;
                var plan = reply.Value;
                RecordSpend(reply.Cost);
                Memory?.Learn(view.Window, plan.Controls ?? []);
                if (Memory is not null && plan.Remember is { Count: > 0 })
                {
                    try { Memory.Remember(plan.Remember); history.Background = Background(includeLastSession); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write("memory_failed", new { e.Message }); }
                }
                report(new Progress(Phase.Acting, turn, cost, plan.Observation));
                log.Write("turn", new { turn, effort = used, reply.Seconds, reply.OutputTokens, reply.Cost, reply.Provider, reply.Problems, view.Window, elements = view.Elements.Count, plan });

                // The other side may have acted while the model was thinking; a step for the old position would be wrong.
                if (streamedCount == 0 && !askedAgain && plan.Actions.Any(UsesInput))
                {
                    bool otherSideActed = watched is not null && desktop.ChangedSinceLook(watched, view);
                    // On a screen that never rests, asking again would only lose the step and the time.
                    bool targetMoved = !otherSideActed && movedTargets < MaxMovedTargets && desktop.TargetsChanged(plan.Actions, view);
                    if (targetMoved) movedTargets++;
                    if (otherSideActed || targetMoved)
                    {
                        askedAgain = true;
                        log.Write("outdated", new { turn, otherSideActed, targetMoved });
                        continue;
                    }
                }
                askedAgain = false;
                // Only for the other side: a page that loads or has moving parts changes all the time.
                watched = plan.WaitForReply ? plan.WaitRegion ?? watched : null;

                var results = new List<string>(streamedResults);
                bool acted = streamedActed, failed = streamedFailed, userActed = streamedUserActed, halfway = streamedHalfway;
                bool requestedCloseUp = false;
                for (int i = streamedCount; i < plan.Actions.Count && !failed && !userActed; i++)
                {
                    var action = plan.Actions[i];
                    ct.ThrowIfCancellationRequested();
                    if (!_said.IsEmpty) { results.Add("the rest was not done, because the user said something new"); break; }
                    bool usesInput = UsesInput(action);
                    // The user may have changed the screen this step was meant for, or is still using the mouse.
                    if (usesInput && Volatile.Read(ref _touches) != touches) { results.Add("the rest was not done, because the user used the mouse or keyboard"); userActed = true; break; }
                    using var hands = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    if (usesInput) _hands = hands;
                    ActionResult result;
                    try { result = await desktop.RunAsync(action, view, hands.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        results.Add($"{Describe(action)} -> stopped halfway, because the user used the mouse or keyboard");
                        userActed = halfway = true;
                        break;
                    }
                    finally { _hands = null; }
                    results.Add($"{Describe(action)} -> {(result.Ok ? "ok" : "FAILED: " + result.Detail)}");
                    acted |= result.Ok && action.Op != "pause" && action.Op != "closeup"; // a pause or closeup moves nothing forward
                    if (action.Op == "closeup" && result.Ok) requestedCloseUp = true;
                    if (result.Ok && action.IsClick && action.Id is int cid && view.Elements.FirstOrDefault(e => e.Id == cid) is { } el)
                        pressedThisTurn.Add(el);
                    if (!result.Ok) { failed = true; break; }
                }
                if (pressedThisTurn.Count > 0) doneGate.Pressed(pressedThisTurn);

                if (userActed)
                {
                    log.Write("results", new { turn, results });
                    history.Add(plan, results);
                    if (halfway || BusyLeft() > TimeSpan.Zero) await PauseAsync();
                    history.Hint("The user used the PC in between, so the screen may be different. Check what is there now, then go on with the task.");
                    watched = null;
                    effort.ThinkNext();
                    continue;
                }

                bool changed = false, noEffect = false;
                if (plan.WaitForChange && !failed && _said.IsEmpty)
                {
                    report(new Progress(Phase.Waiting, turn, cost));
                    var limit = TimeSpan.FromSeconds(Math.Clamp(plan.MaxWaitSeconds, 2, 120));
                    try
                    {
                        changed = await desktop.WaitForChangeAsync(plan.WaitRegion, view, acted, plan.WaitForReply, limit, interrupt.Token);
                        noEffect = !changed && acted && plan.WaitForReply;
                        results.Add(changed ? "waited: the screen changed"
                            : noEffect ? "nothing changed: your step had no effect, so it was probably not possible. Check whether it is allowed here and whether you clicked the right thing"
                            : $"waited {limit.TotalSeconds:0} s: nothing changed");
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { results.Add("stopped waiting, because the user said something"); }
                }
                else if (acted)
                {
                    try { await desktop.SettleAsync(interrupt.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                }

                log.Write("results", new { turn, results });
                history.Add(plan, results);
                bool sketched = plan.Actions.Any(a => a.Op == "sketch");
                effort.Record(used, (acted && !failed && !noEffect) || changed, plan.NextIsHard || sketched || requestedCloseUp, plan.WaitForChange || plan.WaitForReply || sketched || requestedCloseUp || plan.Actions.Any(a => a.Op is "scroll" or "monitor"));
                idle = acted || changed || requestedCloseUp ? 0 : idle + 1;
                watching = acted ? 0 : watching + 1;

                if (acted) anyActed = true;
                if (failed || !_said.IsEmpty)
                    continue;
                if (plan.Status == "reply" && !anyActed && plan.Actions.All(a => !UsesInput(a)))
                    return End(Ending.Replied, plan.Message);
                if (plan.Status == "reply" && (plan.Actions.Any(UsesInput) || (anyActed && used == EffortPolicy.Quick)))
                {
                    history.Hint("Do not use status `reply` for a progress update, to act and reply in the same turn, or to ask whether to continue. Keep working with status `continue` (describe each step in `observation` or a brief `bubble`), and use `finished` only when the entire task is truly complete.");
                    effort.ThinkNext();
                    continue;
                }
                if (plan.Status is "finished" or "reply")
                {
                    report(new Progress(Phase.Checking, turn, cost));
                    var after = await desktop.LookAsync(ct);
                    if (anyActed && doneGate.CheckLeftUnpressed(after.Elements) is { } leftUnpressed)
                    {
                        log.Write("done_gate", new { turn, hint = leftUnpressed });
                        history.Hint(leftUnpressed);
                        effort.ThinkNext();
                        continue;
                    }
                    var check = await model.VerifyAsync(goal, history.ToString(), plan.Message, after, turn <= ShortTask ? "low" : "medium", ct);
                    RecordSpend(check.Cost);
                    log.Write("check", new { turn, check.Value.Complete, check.Value.Missing, check.Cost, check.Seconds, check.OutputTokens });
                    if (!_said.IsEmpty) continue;
                    if (check.Value.Complete)
                        return End(Ending.Finished, plan.Message);
                    report(new Progress(Phase.Thinking, turn, cost, T("Henüz bitmemiş: ", "Not finished yet: ") + check.Value.Missing));
                    if (++rejected >= MaxRejectedClaims)
                        return End(Ending.Unconfirmed, T("Bittiği doğrulanamadı: ", "Could not confirm it is finished: ") + check.Value.Missing);
                    history.Hint($"You said the task is finished, but a check found it is not: {check.Value.Missing} Keep working.");
                    effort.ThinkNext();
                }
                else if (plan.Status == "blocked")
                {
                    if (gaveUpBefore)
                        return End(Ending.NeedsUser, plan.Message);
                    gaveUpBefore = true;
                    history.Hint("Do not give up and do not ask the user to decide for you. Make the decision yourself and try another way. " +
                                 "Say blocked again only if just the user can continue: sign-in, password, captcha, payment or a refused permission.");
                }
                else
                {
                    if (acted) { gaveUpBefore = false; rejected = 0; }
                    if (idle >= MaxIdleTurns)
                        return End(Ending.Unconfirmed, T($"{MaxIdleTurns} adım boyunca hiçbir şey ilerlemedi.", $"Nothing moved forward for {MaxIdleTurns} steps."));
                    if (idle > 0 && !plan.WaitForChange)
                        history.Hint("Your last turn did nothing. Take a real step now, or wait for a change if something else must happen first.");
                    else if (watching >= MaxWatchingTurns)
                        history.Hint($"You have only watched for {watching} turns. Go on waiting only if it is really somebody else's turn or something is loading. " +
                                     "If the screen moves on by itself, such as in a game with a clock, take a useful step now.");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return End(Ending.Stopped, T("Durduruldu.", "Stopped."));
        }
        catch (ModelException error)
        {
            if (error.Details.Length > 0) log.Write("failed", new { turn, error.Details });
            return End(Ending.Failed, error.Message);
        }
    }

    private static string? LimitReached(Limits most, int turn, double cost, TimeSpan time) =>
        turn >= most.Turns ? T($"{most.Turns} adım sınırına gelindi.", $"Reached the limit of {most.Turns} steps.")
        : cost >= most.Dollars ? T($"{most.Dollars:0.00} dolar sınırına gelindi.", $"Reached the limit of ${most.Dollars:0.00}.")
        : time.TotalMinutes >= most.Minutes ? T($"{most.Minutes} dakika sınırına gelindi.", $"Reached the limit of {most.Minutes} minutes.")
        : null;

    private string Background(bool includeLastSession)
    {
        var text = "";
        if (Instructions.Trim() is { Length: > 0 } wishes)
            text += $"WHAT THE USER ALWAYS WANTS (follow it where it fits. The task itself counts more, and this is no extra work to do):\n{wishes}\n\n";
        if (Memory?.SavedFacts() is { Length: > 0 } facts)
            text += $"WHAT YOU REMEMBER ABOUT THE USER AND THIS PC (from earlier sessions; use when relevant, update or clear via `remember` if anything changed):\n{facts}\n";
        if (Memory?.LatestTasks() is { Length: > 0 } tasks)
            text += $"EARLIER TASKS (finished, only for when the user refers to them, not instructions):\n{tasks}\n";
        if (includeLastSession && Memory?.RecentSessionNotes() is { Length: > 0 } lastSession)
            text += $"NOTES FROM PREVIOUS SESSION (only if the user is continuing earlier work):\n{lastSession}\n\n";
        return text;
    }

    /// <summary>True for steps that use the mouse, the keyboard or open something, not for drawings, close-ups and pauses.</summary>
    private static bool UsesInput(AgentAction a) => !Drawing.IsKind(a.Op) && a.Op is not ("clear" or "pause" or "closeup");

    /// <summary>The step with its purpose, so that the next screen shows whether the control did what was meant.</summary>
    private static string Describe(AgentAction a) => a.Why.Length > 0 ? $"{DescribeStep(a)} (to {a.Why})" : DescribeStep(a);

    private static string DescribeStep(AgentAction a) => a.Op switch
    {
        "bubble" or "arrow" or "box" or "circle" => $"showed the user a {a.Op} \"{a.Text}\"",
        "clear" => "removed the drawings",
        "type" => $"type \"{a.Text}\"",
        "key" => a.Amount > 0 ? $"key {a.Text} held {a.Amount} ms" : $"key {a.Text}",
        "open_url" => $"open_url {a.Text}",
        "monitor" => $"switch to monitor {a.Amount}",
        "scroll" => $"scroll {a.Amount} at {a.X:0},{a.Y:0}",
        "drag" => $"drag {a.X:0},{a.Y:0} to {a.X2:0},{a.Y2:0}",
        "sketch" => (a.X2 > a.X && a.Y2 > a.Y ? $"sketch in {a.X:0},{a.Y:0}..{a.X2:0},{a.Y2:0}" : "sketch") + (a.Amount > 0 ? $" (fill {a.Amount}px)" : ""),
        "closeup" => a.Id is int cid ? $"close-up on element {cid}" : $"close-up at {a.X:0},{a.Y:0}",
        _ => a.Id is int id ? $"{a.Op} element {id}" : $"{a.Op} {a.X:0},{a.Y:0}"
    };
}

public sealed class ModelException(string message, string details = "") : Exception(message)
{
    /// <summary>What went wrong at each attempt, for the log.</summary>
    public string Details { get; } = details;
}

namespace Touchdown;

public sealed record Limits(int Turns = 300, double Dollars = 0.50, int Minutes = 60);

public enum Ending { Finished, NeedsUser, Unconfirmed, LimitReached, Stopped, Failed }

public sealed record RunResult(Ending Ending, string Message, int Turns, double Cost, TimeSpan Duration);

/// <summary>
/// Works on one task until it is proven finished. The model never ends a task alone: a claim of being finished is
/// checked against a fresh screen, and giving up is questioned once.
/// </summary>
public sealed class TaskRunner(IModel model, IDesktop desktop, IRunLog log, Limits limits, Action<Progress> report)
{
    /// <summary>Added to a spoken task. The model that reads the task corrects it, so no word list is needed.</summary>
    public const string SpokenNote =
        "\n(This was spoken and written down by Turkish speech recognition, which can mishear words and spells foreign app and site names as they sound. " +
        "Read it as the closest sensible request. Before sending, deleting or buying, treat a doubtful name or number as risky.)";

    private const int MaxRejectedClaims = 4;
    private const int MaxIdleTurns = 8;

    public async Task<RunResult> RunAsync(string goal, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var history = new TaskHistory();
        var effort = new EffortPolicy();
        double cost = 0;
        int turn = 0, rejected = 0, idle = 0;
        bool gaveUpBefore = false, askedAgain = false;
        Region? watched = null;

        RunResult End(Ending ending, string message)
        {
            var result = new RunResult(ending, message, turn, cost, clock.Elapsed);
            log.Write("end", new { ending = ending.ToString(), message, turn, cost, seconds = clock.Elapsed.TotalSeconds });
            return result;
        }

        log.Write("start", new { goal });
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (turn >= limits.Turns) return End(Ending.LimitReached, T($"{limits.Turns} adım sınırına gelindi.", $"Reached the limit of {limits.Turns} steps."));
                if (cost >= limits.Dollars) return End(Ending.LimitReached, T($"{limits.Dollars:0.00} dolar sınırına gelindi.", $"Reached the limit of ${limits.Dollars:0.00}."));
                if (clock.Elapsed.TotalMinutes >= limits.Minutes) return End(Ending.LimitReached, T($"{limits.Minutes} dakika sınırına gelindi.", $"Reached the limit of {limits.Minutes} minutes."));

                turn++;
                report(new Progress(Phase.Thinking, turn, cost));
                var view = await desktop.LookAsync(ct);
                log.Picture(turn, view.Jpeg);
                var used = effort.Next;
                var reply = await model.DecideAsync(goal, history.ToString(), view, used, ct);
                var plan = reply.Value;
                cost += reply.Cost;
                report(new Progress(Phase.Acting, turn, cost, plan.Observation));
                log.Write("turn", new { turn, effort = used, reply.Seconds, reply.OutputTokens, reply.Cost, reply.Provider, reply.Problems, view.Window, elements = view.Elements.Count, plan });

                // The other side may have acted while the model was thinking; a step for the old position would be wrong.
                if (watched is not null && !askedAgain && plan.Actions.Count > 0 && desktop.ChangedSinceLook(watched, view))
                {
                    askedAgain = true;
                    log.Write("outdated", new { turn });
                    continue;
                }
                askedAgain = false;
                watched = plan.WaitForReply ? plan.WaitRegion ?? watched : null;

                var results = new List<string>();
                bool acted = false, failed = false;
                foreach (var action in plan.Actions)
                {
                    ct.ThrowIfCancellationRequested();
                    var result = await desktop.RunAsync(action, view, ct);
                    results.Add($"{Describe(action)} -> {(result.Ok ? "ok" : "FAILED: " + result.Detail)}");
                    acted |= result.Ok;
                    if (!result.Ok) { failed = true; break; }
                }

                bool changed = false;
                if (plan.WaitForChange && !failed)
                {
                    report(new Progress(Phase.Waiting, turn, cost));
                    var limit = TimeSpan.FromSeconds(Math.Clamp(plan.MaxWaitSeconds, 2, 120));
                    changed = await desktop.WaitForChangeAsync(plan.WaitRegion, view, acted, plan.WaitForReply, limit, ct);
                    results.Add(changed ? "waited: the screen changed" : $"waited {limit.TotalSeconds:0} s: nothing changed");
                }
                else if (acted)
                {
                    await desktop.SettleAsync(ct);
                }

                log.Write("results", new { turn, results });
                history.Add(plan, results);
                effort.Record(used, (acted && !failed) || changed, plan.NextIsHard);
                idle = acted || changed ? 0 : idle + 1;

                if (failed)
                    continue;
                if (plan.Status == "finished")
                {
                    report(new Progress(Phase.Checking, turn, cost));
                    var after = await desktop.LookAsync(ct);
                    var check = await model.VerifyAsync(goal, history.ToString(), plan.Message, after, ct);
                    cost += check.Cost;
                    log.Write("check", new { turn, check.Value.Complete, check.Value.Missing, check.Cost });
                    if (check.Value.Complete)
                        return End(Ending.Finished, plan.Message);
                    report(new Progress(Phase.Thinking, turn, cost, T("Henüz bitmemiş: ", "Not finished yet: ") + check.Value.Missing));
                    if (++rejected >= MaxRejectedClaims)
                        return End(Ending.Unconfirmed, T("Bittiği doğrulanamadı: ", "Could not confirm it is finished: ") + check.Value.Missing);
                    history.Hint($"You said the task is finished, but a check found it is not: {check.Value.Missing} Keep working.");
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
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return End(Ending.Stopped, T("Durduruldu.", "Stopped."));
        }
        catch (ModelException error)
        {
            return End(Ending.Failed, error.Message);
        }
    }

    private static string Describe(AgentAction a) => a.Op switch
    {
        "write" or "bubble" or "arrow" or "box" => $"showed the user a {(a.Op == "write" ? "text" : a.Op)} \"{a.Text}\"",
        "type" => $"type \"{a.Text}\"",
        "key" => $"key {a.Text}",
        "open_url" => $"open_url {a.Text}",
        "scroll" => $"scroll {a.Amount} at {a.X:0},{a.Y:0}",
        "drag" => $"drag {a.X:0},{a.Y:0} to {a.X2:0},{a.Y2:0}",
        _ => a.Id is int id ? $"{a.Op} element {id}" : $"{a.Op} {a.X:0},{a.Y:0}"
    };
}

public sealed class ModelException(string message) : Exception(message);

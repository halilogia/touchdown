namespace Touchdown;

/// <summary>One step the model asks for. Coordinates are pixels of the screenshot it was given.</summary>
public sealed record AgentAction(
    string Op, double X = 0, double Y = 0, double X2 = 0, double Y2 = 0,
    int? Id = null, string? Text = null, int Amount = 0, bool Risky = false, string Why = "", string Color = "")
{
    public bool IsClick => Op is "click" or "double_click" or "right_click" or "middle_click";
}

/// <summary>A control of the program or game on the screen, and what it turned out to do.</summary>
public sealed record KnownControl(string Name, string Does);

/// <summary>A lasting fact about the user, this PC, or a workflow to keep across sessions. Empty Fact forgets the Key.</summary>
public sealed record MemoryFact(string Key, string Fact);

/// <summary>Something shown over the screen for the user.</summary>
public sealed record Drawing(string Kind, double X, double Y, double X2, double Y2, string Text, string Color = "")
{
    public static bool IsKind(string op) => op is "bubble" or "arrow" or "box" or "circle";
}

public sealed record Region(double X, double Y, double Width, double Height);

public sealed record Plan(
    string Observation, string Notes, IReadOnlyList<AgentAction> Actions,
    bool WaitForChange, int MaxWaitSeconds, Region? WaitRegion,
    string Status, string Message, bool NextIsHard, bool WaitForReply = false, string Found = "", IReadOnlyList<KnownControl>? Controls = null,
    IReadOnlyList<MemoryFact>? Remember = null);

/// <summary>What a review of the work found: how to go on, and controls that did something else than was meant.</summary>
public sealed record Strategy(string Text, IReadOnlyList<KnownControl> Controls);

public sealed record Verdict(bool Complete, string Missing);

public sealed record Reply<T>(T Value, double Cost, double Seconds, int OutputTokens, string Provider = "", string Problems = "");

public sealed record ScreenElement(int Id, string Kind, string Name, int X, int Y);

public sealed record ScreenView(byte[] Jpeg, int Width, int Height, string Window, IReadOnlyList<ScreenElement> Elements, string Monitors = "", byte[]? CloseUpJpeg = null, Region? CloseUpRegion = null);

public sealed record ActionResult(bool Ok, string Detail);

public enum Phase { Thinking, Acting, Waiting, Checking, Paused }

/// <summary>What the user sees while a task runs. Text is null when only the phase changed.</summary>
public sealed record Progress(Phase Phase, int Turn, double Cost, string? Text = null);

public interface IModel
{
    Task<Reply<Plan>> DecideAsync(string goal, string history, ScreenView view, string effort, CancellationToken ct);
    Task<Reply<Plan>> DecideAsync(string goal, string history, ScreenView view, string effort, Action<string>? onText, CancellationToken ct) =>
        DecideAsync(goal, history, view, effort, ct);
    Task<Reply<Plan>> DecideAsync(string goal, string history, ScreenView view, string effort, Action<string>? onText, Action<AgentAction>? onAction, CancellationToken ct) =>
        DecideAsync(goal, history, view, effort, onText, ct);
    Task<Reply<Verdict>> VerifyAsync(string goal, string history, string claim, ScreenView view, string effort, CancellationToken ct);
    /// <summary>Looks at the work so far from a distance and returns the strategy to go on with.</summary>
    Task<Reply<Strategy>> ReviewAsync(string goal, string history, ScreenView view, CancellationToken ct);
}

public interface IDesktop
{
    Task<ScreenView> LookAsync(CancellationToken ct);
    Task<ActionResult> RunAsync(AgentAction action, ScreenView view, CancellationToken ct);
    /// <summary>
    /// Watches the screen without asking the model. Returns true when it differs from the last look and came to rest.
    /// With <paramref name="forReply"/> the agent's own change is not enough: the answer to it is waited for a while too.
    /// </summary>
    Task<bool> WaitForChangeAsync(Region? region, ScreenView view, bool afterActions, bool forReply, TimeSpan limit, CancellationToken ct);
    /// <summary>True when the region no longer looks as it did in the last look.</summary>
    bool ChangedSinceLook(Region region, ScreenView view);
    /// <summary>True when something else now stands where one of these steps would click.</summary>
    bool TargetsChanged(IReadOnlyList<AgentAction> actions, ScreenView view);
    Task SettleAsync(CancellationToken ct);
}

public interface IRunLog
{
    void Write(string kind, object data);
    void Picture(int turn, byte[] jpeg);
}

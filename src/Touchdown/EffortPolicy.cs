namespace Touchdown;

/// <summary>
/// How long the model may think. Low effort tends to do nothing on hard screens, so a task that twice brought no
/// progress at low effort stays at medium until it ends. With <paramref name="quickSteps"/>, a step after one that
/// worked is decided without thinking, except when somebody else acts in between, such as
/// in a game, or when it scrolled, because then there is something to read.
/// </summary>
public sealed class EffortPolicy(bool quickSteps = false)
{
    public const string Quick = "quick";
    private int _idleLowTurns;
    private bool _hardNext;
    private bool _stuck;
    private bool _quickNext;

    public string Next => _stuck || _hardNext || _idleLowTurns >= 2 ? "medium" : _quickNext ? Quick : "low";

    public void Record(string usedEffort, bool madeProgress, bool nextIsHard, bool nextNeedsThought = false)
    {
        _hardNext = nextIsHard;
        // A quick step that brought nothing is first tried again with normal thinking.
        _stuck = !madeProgress && usedEffort != Quick;
        _quickNext = quickSteps && madeProgress && !nextNeedsThought;
        if (!madeProgress && usedEffort == "low")
            _idleLowTurns++;
    }

    /// <summary>Something unexpected happened, so the next step needs thinking.</summary>
    public void ThinkNext() => _quickNext = false;
}

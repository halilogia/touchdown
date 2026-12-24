namespace Touchdown;

/// <summary>
/// How long the model may think. Low effort is quick but tends to do nothing on hard screens, so a task that
/// twice brought no progress at low effort stays at medium until it ends.
/// </summary>
public sealed class EffortPolicy
{
    private int _idleLowTurns;
    private bool _hardNext;
    private bool _stuck;

    public string Next => _stuck || _hardNext || _idleLowTurns >= 2 ? "medium" : "low";

    public void Record(string usedEffort, bool madeProgress, bool nextIsHard)
    {
        _hardNext = nextIsHard;
        _stuck = !madeProgress;
        if (!madeProgress && usedEffort == "low")
            _idleLowTurns++;
    }
}

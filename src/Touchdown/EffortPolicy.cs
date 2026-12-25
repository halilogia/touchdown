namespace Touchdown;

/// <summary>
/// How long the model may think. Low effort tends to do nothing on hard screens, so after it twice brought no
/// progress the next steps are decided at medium, until <see cref="CarefulSteps"/> of them in a row worked. With <paramref name="quickSteps"/>, a step after one that
/// worked is decided without thinking, except when somebody else acts in between, such as
/// in a game, or when it scrolled, because then there is something to read.
/// </summary>
public sealed class EffortPolicy(bool quickSteps = false)
{
    public const string Quick = "quick";
    internal const int CarefulSteps = 5;
    private const int MaxIdleLowTurns = 2;
    private int _idleLowTurns, _carefulLeft;
    private bool _hardNext;
    private bool _stuck;
    private bool _quickNext;

    public string Next => _stuck || _hardNext || _carefulLeft > 0 ? "medium" : _quickNext ? Quick : "low";

    public void Record(string usedEffort, bool madeProgress, bool nextIsHard, bool nextNeedsThought = false)
    {
        _hardNext = nextIsHard;
        // A quick step that brought nothing is first tried again with normal thinking.
        _stuck = !madeProgress && usedEffort != Quick;
        _quickNext = quickSteps && madeProgress && !nextNeedsThought;
        if (_carefulLeft > 0)
            _carefulLeft = madeProgress ? _carefulLeft - 1 : CarefulSteps;
        else if (!madeProgress && usedEffort == "low" && ++_idleLowTurns >= MaxIdleLowTurns)
            (_idleLowTurns, _carefulLeft) = (0, CarefulSteps);
    }

    /// <summary>Something unexpected happened, so the next step needs thinking.</summary>
    public void ThinkNext() => _quickNext = false;
}

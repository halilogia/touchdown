namespace Touchdown;

public enum ActionSpeed { Deliberate, Balanced, Fast }

/// <summary>How fast the mouse and keyboard are used.</summary>
/// <param name="Wait">Multiplies the short waits around a click or drag.</param>
/// <param name="GlideMs">Time the pointer takes to its target. 0 is a jump.</param>
/// <param name="LetterMs">Wait after each typed letter.</param>
public sealed record Pace(double Wait, int GlideMs, int LetterMs)
{
    public static readonly Pace Balanced = new(1, 0, 4);

    public static Pace Of(ActionSpeed speed) => speed switch
    {
        ActionSpeed.Deliberate => new(2, 450, 25),
        ActionSpeed.Fast => new(0.5, 0, 1),
        _ => Balanced
    };

    public int Of(int ms) => (int)(ms * Wait);
}

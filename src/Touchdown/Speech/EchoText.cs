using System.Globalization;

namespace Touchdown.Speech;

/// <summary>Takes the PC's own voice, such as a game coach or a video, out of what the microphone heard.</summary>
internal static class EchoText
{
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");
    /// <summary>Share of letters that may differ, because the microphone hears the speakers less clearly.</summary>
    private const double MaxDifference = 0.35;
    /// <summary>The user and the PC are often heard as one remark, so a few words at a time are compared.</summary>
    private const int WordsAtOnce = 3;

    /// <summary>The words of the remark that the PC did not say. Empty when all of it came from the PC.</summary>
    public static string Without(string remark, string played)
    {
        var words = remark.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var said = Letters(played);
        if (said.Length == 0 || words.Length == 0) return remark;

        var echo = new bool[words.Length];
        int size = Math.Min(WordsAtOnce, words.Length);
        for (int first = 0; first + size <= words.Length; first++)
            if (Difference(Letters(string.Concat(words.Skip(first).Take(size))), said) <= MaxDifference)
                Array.Fill(echo, true, first, size);
        GiveBackNeighbours(words, echo, said);
        return string.Join(' ', words.Where((_, i) => !echo[i]));
    }

    /// <summary>A word of the user next to the PC's words is caught with them; alone it does not sound like the PC.</summary>
    private static void GiveBackNeighbours(string[] words, bool[] echo, string said)
    {
        bool IsOwn(int i) => echo[i] && Difference(Letters(words[i]), said) > MaxDifference;
        for (int i = 1; i < words.Length; i++)
            if (!echo[i - 1] && IsOwn(i)) echo[i] = false;
        for (int i = words.Length - 2; i >= 0; i--)
            if (!echo[i + 1] && IsOwn(i)) echo[i] = false;
    }

    /// <summary>Edits needed to turn the words into the most similar part of the text, per letter.</summary>
    private static double Difference(string words, string text)
    {
        if (words.Length == 0) return 0;
        // The first row is zero, so the similar part may begin anywhere; the smallest value of the last row is its best end.
        var above = new int[text.Length + 1];
        var row = new int[text.Length + 1];
        for (int i = 1; i <= words.Length; i++)
        {
            row[0] = i;
            for (int j = 1; j <= text.Length; j++)
                row[j] = Math.Min(Math.Min(above[j], row[j - 1]) + 1, above[j - 1] + (words[i - 1] == text[j - 1] ? 0 : 1));
            (above, row) = (row, above);
        }
        return (double)above.Min() / words.Length;
    }

    private static string Letters(string text) =>
        new(text.ToLower(TurkishCulture).Where(char.IsLetterOrDigit).ToArray());
}

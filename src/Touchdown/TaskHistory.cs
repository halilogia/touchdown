using System.Text;

namespace Touchdown;

/// <summary>What the model is told about earlier turns: its own notes plus the latest turns, never old pictures.</summary>
public sealed class TaskHistory(int keep = 14)
{
    private readonly List<string> _turns = [];
    private string _notes = "";
    private string _hint = "";
    private int _count;

    public void Add(Plan plan, IEnumerable<string> results)
    {
        _count++;
        _hint = "";
        if (!string.IsNullOrWhiteSpace(plan.Notes))
            _notes = Cut(plan.Notes, 2500);
        _turns.Add($"[{_count}] saw: {Cut(plan.Observation, 300)} | did: {Cut(string.Join("; ", results), 700)}");
        if (_turns.Count > keep)
            _turns.RemoveAt(0);
    }

    public void Hint(string text) => _hint = text;

    public override string ToString()
    {
        var text = new StringBuilder();
        text.AppendLine($"YOUR NOTES:\n{(_notes.Length == 0 ? "(none yet)" : _notes)}");
        text.AppendLine($"LAST TURNS ({_count} so far):");
        foreach (var turn in _turns)
            text.AppendLine(turn);
        if (_hint.Length > 0)
            text.AppendLine($"IMPORTANT: {_hint}");
        return text.ToString();
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length] + "…";
}

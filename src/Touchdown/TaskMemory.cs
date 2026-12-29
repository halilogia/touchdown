using System.Text;
using System.Text.Json;

namespace Touchdown;

/// <summary>
/// What stays known from one session and task to the next: learned facts and preferences, the last session's notes,
/// recent tasks with their results, and what the controls of a program do. Kept in one file on this PC.
/// </summary>
public sealed class TaskMemory(string file)
{
    private const int MaxTasks = 12, MaxFacts = 40, MaxPrograms = 30, MaxControls = 20, MaxText = 200, MaxKey = 60, MaxSessionNotes = 1000;
    private static readonly TimeSpan SessionFreshness = TimeSpan.FromHours(24);
    private static readonly string[] Browsers = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi"];
    private static readonly string[] SecretKeys = ["password", "parola", "şifre", "sifre", "api_key", "apikey", "secret", "token", "cvv", "card_number", "credit_card", "tc_kimlik"];
    private static readonly string[] SecretPrefixes = ["sk-or-", "sk-proj-", "sk-ant-", "ghp_", "gho_", "ghs_", "xoxb-", "xoxp-", "Bearer ", "AIza"];

    public sealed record PastTask(DateTime When, string Goal, string Ending, string Message);
    public sealed record Program(string Name, List<KnownControl> Controls);
    public sealed record SavedFact(string Key, string Fact, DateTime Updated);
    public sealed record SessionNote(DateTime When, string Notes);
    private sealed record Content(List<PastTask> Tasks, List<Program> Programs, List<SavedFact>? Facts = null, SessionNote? LastSession = null);

    private readonly object _lock = new();
    private Content _content = Read(file);

    public static string DefaultFile => Path.Combine(KeyStore.Folder, "memory.json");

    private static Content Read(string file)
    {
        try
        {
            var read = JsonSerializer.Deserialize<Content>(File.ReadAllText(file));
            if (read is { Tasks: not null, Programs: not null }) return read with { Facts = read.Facts ?? [] };
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new([], [], [], null);
    }

    /// <summary>The latest tasks in words, newest last. Empty when there are none.</summary>
    public string LatestTasks()
    {
        lock (_lock)
        {
            var text = new StringBuilder();
            foreach (var task in _content.Tasks)
                text.AppendLine($"- {task.When:yyyy-MM-dd HH:mm} \"{task.Goal}\" -> {task.Ending}: {task.Message}");
            return text.ToString();
        }
    }

    /// <summary>Lasting facts learned about the user and this PC, newest last. Empty when there are none.</summary>
    public string SavedFacts()
    {
        lock (_lock)
        {
            var text = new StringBuilder();
            foreach (var fact in _content.Facts!)
                text.AppendLine($"- {fact.Key}: {fact.Fact}");
            return text.ToString();
        }
    }

    /// <summary>Working notes from the previous session when recent enough to still matter.</summary>
    public string RecentSessionNotes(DateTime? now = null)
    {
        lock (_lock)
        {
            if (_content.LastSession is { Notes.Length: > 0 } session && (now ?? DateTime.Now) - session.When <= SessionFreshness)
                return $"({session.When:yyyy-MM-dd HH:mm})\n{session.Notes}";
            return "";
        }
    }

    public (int Facts, int Tasks, int Programs) Counts()
    {
        lock (_lock) return (_content.Facts!.Count, _content.Tasks.Count, _content.Programs.Count);
    }

    public IReadOnlyList<KnownControl> ControlsOf(string window)
    {
        var name = NameOf(window);
        lock (_lock) return [.. _content.Programs.Where(p => p.Name == name).SelectMany(p => p.Controls)];
    }

    /// <summary>Saves new or updated facts, or removes a key when its fact is empty. Writes to disk right away.</summary>
    public void Remember(IReadOnlyList<MemoryFact> facts)
    {
        if (facts.Count == 0) return;
        lock (_lock)
        {
            bool changed = false;
            foreach (var item in facts)
            {
                var key = Cut(item.Key.Trim(), MaxKey);
                var value = Cut(item.Fact.Trim(), MaxText);
                if (key.Length == 0) continue;
                if (value.Length > 0 && LooksLikeSecret(key, value)) continue;
                bool removed = _content.Facts!.RemoveAll(known => known.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) > 0;
                if (value.Length > 0)
                {
                    _content.Facts.Add(new SavedFact(key, value, DateTime.Now));
                    Trim(_content.Facts, MaxFacts);
                    changed = true;
                }
                else if (removed)
                {
                    changed = true;
                }
            }
            if (changed) SaveLocked();
        }
    }

    public void Learn(string window, IReadOnlyList<KnownControl> controls)
    {
        var name = NameOf(window);
        if (controls.Count == 0 || name.Length == 0) return;
        lock (_lock)
        {
            var program = _content.Programs.FirstOrDefault(p => p.Name == name) ?? new Program(name, []);
            // The program used last stands last, so the ones that were not used for long are forgotten first.
            _content.Programs.Remove(program);
            _content.Programs.Add(program);
            foreach (var control in controls)
            {
                program.Controls.RemoveAll(known => known.Name.Equals(control.Name, StringComparison.OrdinalIgnoreCase));
                program.Controls.Add(new KnownControl(Cut(control.Name), Cut(control.Does)));
            }
            Trim(program.Controls, MaxControls);
            Trim(_content.Programs, MaxPrograms);
        }
    }

    /// <summary>Adds a task that ended, updates the latest session notes if any, and writes everything to the file.</summary>
    public void Finish(string goal, Ending ending, string message, string sessionNotes = "")
    {
        lock (_lock)
        {
            _content.Tasks.Add(new PastTask(DateTime.Now, Cut(goal), ending.ToString(), Cut(message)));
            Trim(_content.Tasks, MaxTasks);
            if (!string.IsNullOrWhiteSpace(sessionNotes))
                _content = _content with { LastSession = new SessionNote(DateTime.Now, Cut(sessionNotes.Trim(), MaxSessionNotes)) };
            SaveLocked();
        }
    }

    public void Forget()
    {
        lock (_lock)
        {
            _content = new([], [], [], null);
            if (File.Exists(file)) File.Delete(file);
        }
    }

    private void SaveLocked()
    {
        var folder = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(_content));
            File.Move(tmp, file, true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }

    private static bool LooksLikeSecret(string key, string value) =>
        SecretKeys.Any(secret => key.Contains(secret, StringComparison.OrdinalIgnoreCase)) ||
        SecretPrefixes.Any(prefix => value.Contains(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The program of a window "title (process)". Titles name the document first and the program last, and in a browser the
    /// site stands before the program, so that every site has its own controls.
    /// </summary>
    internal static string NameOf(string window)
    {
        int bracket = window.LastIndexOf('(');
        if (bracket < 0) return "";
        var process = window[bracket..].Trim('(', ')').ToLowerInvariant();
        var parts = window[..bracket].Split([" - ", " — "], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var title = string.Join(" - ", parts.TakeLast(Browsers.Contains(process) ? 2 : 1));
        return $"{title} ({process})";
    }

    private static void Trim<T>(List<T> list, int most) { if (list.Count > most) list.RemoveRange(0, list.Count - most); }
    private static string Cut(string text, int length = MaxText) => text.Length <= length ? text : text[..length] + "…";
}

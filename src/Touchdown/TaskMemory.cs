using System.Text;
using System.Text.Json;

namespace Touchdown;

/// <summary>
/// What stays known from one task to the next: the latest tasks with their results, and what the controls of a program do.
/// Kept in one file on this PC. The parts that fit go to the model with the next task.
/// </summary>
public sealed class TaskMemory(string file)
{
    private const int MaxTasks = 5, MaxPrograms = 30, MaxControls = 20, MaxText = 200;
    private static readonly string[] Browsers = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi"];

    public sealed record PastTask(DateTime When, string Goal, string Ending, string Message);
    public sealed record Program(string Name, List<KnownControl> Controls);
    private sealed record Content(List<PastTask> Tasks, List<Program> Programs);

    private readonly object _lock = new();
    private Content _content = Read(file);

    public static string DefaultFile => Path.Combine(KeyStore.Folder, "memory.json");

    private static Content Read(string file)
    {
        try
        {
            var read = JsonSerializer.Deserialize<Content>(File.ReadAllText(file));
            if (read is { Tasks: not null, Programs: not null }) return read;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new([], []);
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

    public IReadOnlyList<KnownControl> ControlsOf(string window)
    {
        var name = NameOf(window);
        lock (_lock) return [.. _content.Programs.Where(p => p.Name == name).SelectMany(p => p.Controls)];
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

    /// <summary>Adds a task that ended and writes everything to the file.</summary>
    public void Finish(string goal, Ending ending, string message)
    {
        lock (_lock)
        {
            _content.Tasks.Add(new PastTask(DateTime.Now, Cut(goal), ending.ToString(), Cut(message)));
            Trim(_content.Tasks, MaxTasks);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(_content));
        }
    }

    public void Forget()
    {
        lock (_lock)
        {
            _content = new([], []);
            File.Delete(file);
        }
    }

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
    private static string Cut(string text) => text.Length <= MaxText ? text : text[..MaxText] + "…";
}

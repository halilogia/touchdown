using System.Text.Encodings.Web;
using System.Text.Json;

namespace Touchdown;

/// <summary>Writes one line per event to this PC only. Pictures are kept only when asked for, because they show the whole screen.</summary>
internal sealed class FileRunLog : IRunLog
{
    private const int DefaultMaxLogs = 50;
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly object _writeLock = new();
    private readonly bool _pictures;
    public string Folder { get; }

    public FileRunLog(bool pictures) : this(pictures, Path.Combine(KeyStore.Folder, "logs")) { }

    internal FileRunLog(bool pictures, string logsRoot, int maxKeep = DefaultMaxLogs)
    {
        _pictures = pictures;
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss_fff");
        var folder = Path.Combine(logsRoot, stamp);
        for (int n = 1; Directory.Exists(folder); n++)
            folder = Path.Combine(logsRoot, $"{stamp}_{n}");
        Folder = folder;
        Directory.CreateDirectory(Folder);
        PruneOldLogs(logsRoot, maxKeep);
    }

    public void Write(string kind, object data)
    {
        var line = JsonSerializer.Serialize(new { time = DateTimeOffset.Now, kind, data }, Options) + "\n";
        lock (_writeLock)
            File.AppendAllText(Path.Combine(Folder, "run.jsonl"), line);
    }

    public void Picture(int turn, byte[] jpeg)
    {
        if (_pictures) File.WriteAllBytes(Path.Combine(Folder, $"{turn:000}.jpg"), jpeg);
    }

    internal static void PruneOldLogs(string logsRoot, int maxKeep = DefaultMaxLogs)
    {
        if (maxKeep <= 0 || !Directory.Exists(logsRoot)) return;
        try
        {
            var dirs = new DirectoryInfo(logsRoot).GetDirectories()
                .OrderByDescending(d => d.CreationTimeUtc)
                .ThenByDescending(d => d.Name, StringComparer.Ordinal)
                .Skip(maxKeep);
            foreach (var dir in dirs)
            {
                try { dir.Delete(recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

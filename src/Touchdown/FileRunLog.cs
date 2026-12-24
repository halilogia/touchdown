using System.Text.Encodings.Web;
using System.Text.Json;

namespace Touchdown;

/// <summary>Writes one line per event to this PC only. Pictures are kept only when asked for, because they show the whole screen.</summary>
internal sealed class FileRunLog : IRunLog
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly bool _pictures;
    public string Folder { get; }

    public FileRunLog(bool pictures)
    {
        _pictures = pictures;
        Folder = Path.Combine(KeyStore.Folder, "logs", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        Directory.CreateDirectory(Folder);
    }

    public void Write(string kind, object data) => File.AppendAllText(Path.Combine(Folder, "run.jsonl"),
        JsonSerializer.Serialize(new { time = DateTimeOffset.Now, kind, data }, Options) + "\n");

    public void Picture(int turn, byte[] jpeg)
    {
        if (_pictures) File.WriteAllBytes(Path.Combine(Folder, $"{turn:000}.jpg"), jpeg);
    }
}

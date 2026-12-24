using System.Security.Cryptography;

namespace Touchdown.Speech;

/// <summary>
/// The Turkish speech model (Powered by mihu). It is downloaded from its publisher on first use, never shipped with
/// the program, and every file is checked against a known hash.
/// </summary>
internal static class SpeechModel
{
    public const string Credit = "Powered by mihu";
    public static readonly string DefaultFolder = Path.Combine(KeyStore.Folder, "models", "turkish-stt-66m-v2");

    private const string Source = "https://huggingface.co/mihuai/turkish-stt-66m-v2/resolve/e93f4b6269d2b13329e0c031c9fdb6d1f2b29e7a/";
    private static readonly (string Name, string Sha256)[] Files =
    [
        ("encoder.int8.onnx", "bb045300f990cd17216f21213069e40e494d9f997b39276efdc74df5a0c25ea5"),
        ("decoder.int8.onnx", "9aabfabc289ce9ae738c1a0d77b7105d26678e75651bf9b696f52d6eb2e33a51"),
        ("joiner.int8.onnx", "ce373faa5d418a66f853406282a247c352e03f00c4d24a8a60bc73e310066757"),
        ("tokens.txt", "fc8914b269d37890a06052c7e63cb096e80edf66e63eb73d3409b05e13267f75"),
        ("LICENSE", "551e083575847adf8be6217ead3f305b7433f0f4c0360c972d66294312659a0e")
    ];

    // A file gets its final name only after its hash was checked, so existing files are complete.
    public static bool IsInstalled(string folder) => Files.All(f => File.Exists(Path.Combine(folder, f.Name)));

    public static async Task InstallAsync(HttpClient http, string folder, Action<double> megabytes, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var buffer = new byte[1 << 17];
        long total = 0;
        foreach (var (name, sha256) in Files)
        {
            var target = Path.Combine(folder, name);
            if (File.Exists(target)) continue;
            var partial = target + ".part";
            using (var response = await http.GetAsync(Source + name, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var from = await response.Content.ReadAsStreamAsync(ct);
                await using var to = File.Create(partial);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                int read;
                while ((read = await from.ReadAsync(buffer, ct)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await to.WriteAsync(buffer.AsMemory(0, read), ct);
                    total += read;
                    megabytes(total / 1048576.0);
                }
                if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(T($"{name} beklenen dosya değil.", $"{name} is not the expected file."));
            }
            File.Move(partial, target, true);
        }
    }
}

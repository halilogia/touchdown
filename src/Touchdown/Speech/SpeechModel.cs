using System.Security.Cryptography;

namespace Touchdown.Speech;

/// <summary>
/// A speech model for one language. It is downloaded from its publisher on first use, never shipped with the
/// program, and every file is checked against a known hash.
/// </summary>
internal sealed record SpeechModel(string Language, string Credit, string FolderName, string Source, string Ending, (string Name, string Sha256)[] Files)
{
    public static readonly SpeechModel Turkish = new(Texts.Turkish, "Powered by mihu", "turkish-stt-66m-v2",
        "https://huggingface.co/mihuai/turkish-stt-66m-v2/resolve/e93f4b6269d2b13329e0c031c9fdb6d1f2b29e7a/", ".int8.onnx",
        [
            ("encoder.int8.onnx", "bb045300f990cd17216f21213069e40e494d9f997b39276efdc74df5a0c25ea5"),
            ("decoder.int8.onnx", "9aabfabc289ce9ae738c1a0d77b7105d26678e75651bf9b696f52d6eb2e33a51"),
            ("joiner.int8.onnx", "ce373faa5d418a66f853406282a247c352e03f00c4d24a8a60bc73e310066757"),
            ("tokens.txt", "fc8914b269d37890a06052c7e63cb096e80edf66e63eb73d3409b05e13267f75"),
            ("LICENSE", "551e083575847adf8be6217ead3f305b7433f0f4c0360c972d66294312659a0e")
        ]);

    public static readonly SpeechModel English = new(Texts.English, "Kroko ASR (Banafo, CC BY-SA)", "kroko-en-2025-08-06",
        "https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-en-kroko-2025-08-06/resolve/572aaf4e2e0c603c3fc2a574d096e755a178faa1/", ".onnx",
        [
            ("encoder.onnx", "d4881c57449d581e0770fd53fa66c2fdc6cd167d92ece7c715e603defc96d9d4"),
            ("decoder.onnx", "455ba38466fce8d5a57e7db68a323b684079ca4d9e1dd93a740d9b2429aae3b1"),
            ("joiner.onnx", "d406f616736350e2a7df3e39398b78eb2fc1a2ca6973a19d3853fa3227e25b52"),
            ("tokens.txt", "396dbeb5f4858875690716084f54e90d339679d0ba3e6b5b584f3d7589254d2d"),
            ("README.md", "f42a5c6d54eb811dd0dd624cbee0e86205fc7bcb05507097f3278cf1b0b5c6af")
        ]);

    public static SpeechModel For(string language) => language == Texts.English ? English : Turkish;

    public string Folder => Path.Combine(KeyStore.Folder, "models", FolderName);

    // A file gets its final name only after its hash was checked, so existing files are complete.
    public bool IsInstalled => Files.All(f => File.Exists(Path.Combine(Folder, f.Name)));

    public async Task InstallAsync(HttpClient http, Action<double> megabytes, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        var buffer = new byte[1 << 17];
        long total = 0;
        foreach (var (name, sha256) in Files)
        {
            var target = Path.Combine(Folder, name);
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

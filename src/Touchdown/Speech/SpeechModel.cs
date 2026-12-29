using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Touchdown.Speech;

/// <summary>
/// A speech model for one language. It is downloaded from its publisher on first use (or during Setup),
/// never shipped inside the executable, supports resuming interrupted downloads, and verifies every file's SHA-256.
/// </summary>
internal sealed record SpeechModel(string Language, string Credit, string FolderName, string Source, string Ending, (string Name, string Sha256)[] Files)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, bool> VerifiedFolders = new(StringComparer.OrdinalIgnoreCase);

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

    // Fast presence check for UI refreshes; actual SHA-256 verification runs asynchronously on load/repair.
    public bool IsInstalled => IsInstalledIn(Folder);

    internal bool IsInstalledIn(string folder) => Files.All(f => File.Exists(Path.Combine(folder, f.Name)));

    /// <summary>Verifies every file in <see cref="Folder"/> against its expected SHA-256 asynchronously.</summary>
    public Task<bool> VerifyAsync(CancellationToken ct) => VerifyInAsync(Folder, ct);

    internal async Task<bool> VerifyInAsync(string folder, CancellationToken ct)
    {
        foreach (var (name, sha256) in Files)
        {
            var target = Path.Combine(folder, name);
            if (!File.Exists(target) || !await FileMatchesHashAsync(target, sha256, ct))
            {
                VerifiedFolders.TryRemove(folder, out _);
                return false;
            }
        }
        VerifiedFolders[folder] = true;
        return true;
    }

    /// <summary>Fast once-per-process integrity check: hashes in background the first time, then caches until invalidated.</summary>
    public Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        if (!IsInstalled)
        {
            VerifiedFolders.TryRemove(Folder, out _);
            return Task.FromResult(false);
        }
        if (VerifiedFolders.ContainsKey(Folder)) return Task.FromResult(true);
        return VerifyInAsync(Folder, ct);
    }

    public void InvalidateVerification() => VerifiedFolders.TryRemove(Folder, out _);

    public Task InstallAsync(HttpClient http, Action<double> megabytes, CancellationToken ct) =>
        InstallToAsync(Folder, http, megabytes, ct);

    internal async Task InstallToAsync(string folder, HttpClient http, Action<double> megabytes, CancellationToken ct)
    {
        var gate = Locks.GetOrAdd(folder, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(folder);
            var valid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long doneBytes = 0;
            foreach (var (name, sha256) in Files)
            {
                var target = Path.Combine(folder, name);
                if (!File.Exists(target)) continue;
                if (await FileMatchesHashAsync(target, sha256, ct))
                {
                    valid.Add(name);
                    doneBytes += new FileInfo(target).Length;
                }
                else
                {
                    VerifiedFolders.TryRemove(folder, out _);
                    try { File.Delete(target); } catch (IOException) { }
                }
            }
            if (doneBytes > 0) megabytes(doneBytes / 1048576.0);

            foreach (var (name, sha256) in Files)
            {
                if (valid.Contains(name)) continue;
                var target = Path.Combine(folder, name);
                var partial = target + ".part";
                long fileBytes = await DownloadFileAsync(http, Source + name, partial, target, name, sha256, doneBytes, megabytes, allowResume: true, ct);
                doneBytes += fileBytes;
            }
            VerifiedFolders[folder] = true;
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<bool> FileMatchesHashAsync(string path, string expectedSha256, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17, useAsync: true);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            return actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException)
        {
            return false;
        }
    }

    private static async Task<long> DownloadFileAsync(
        HttpClient http, string url, string partial, string target, string name, string expectedSha256,
        long priorBytes, Action<double> megabytes, bool allowResume, CancellationToken ct)
    {
        long existing = allowResume && File.Exists(partial) ? new FileInfo(partial).Length : 0;
        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
        {
            if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existing > 0)
            {
                // Existing partial file may already be complete; verify hash below.
            }
            else
            {
                response.EnsureSuccessStatusCode();
                bool append = response.StatusCode == HttpStatusCode.PartialContent && existing > 0;
                if (!append) existing = 0;
                long written = 0;
                var buffer = new byte[1 << 17];
                await using var from = await response.Content.ReadAsStreamAsync(ct);
                await using var to = new FileStream(partial, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true);
                if (existing > 0) megabytes((priorBytes + existing) / 1048576.0);
                int read;
                while ((read = await from.ReadAsync(buffer, ct)) > 0)
                {
                    await to.WriteAsync(buffer.AsMemory(0, read), ct);
                    written += read;
                    megabytes((priorBytes + existing + written) / 1048576.0);
                }
            }
        }

        string actualHash;
        await using (var check = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17, useAsync: true))
            actualHash = Convert.ToHexString(await SHA256.HashDataAsync(check, ct));

        if (!actualHash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(partial); } catch (IOException) { }
            if (allowResume && existing > 0)
                return await DownloadFileAsync(http, url, partial, target, name, expectedSha256, priorBytes, megabytes, allowResume: false, ct);
            throw new InvalidDataException(T($"{name} beklenen dosya değil.", $"{name} is not the expected file."));
        }

        File.Move(partial, target, true);
        return new FileInfo(target).Length;
    }
}

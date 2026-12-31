using System.Text.Json;

namespace Touchdown.Bench;

/// <summary>Quota for one ScreenSpot-Pro application annotation file in the canonical 50-task subset.</summary>
public sealed record AppAllocation(string FileName, int TextCount, int IconCount)
{
    public int Total => TextCount + IconCount;
}

/// <summary>Downloads, caches, and deterministically samples <c>likaixin/ScreenSpot-Pro</c> (MIT).</summary>
public static class ScreenSpotProLoader
{
    public const string DatasetBaseUrl = "https://huggingface.co/datasets/likaixin/ScreenSpot-Pro/resolve/main/";
    public const int DefaultSeed = 2026050;
    public const int CanonicalLimit = 50;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Default local cache root inside Touchdown's app data folder.</summary>
    public static string DefaultCacheDir => Path.Combine(KeyStore.Folder, "bench-cache", "screenspot-pro");

    /// <summary>Balanced 10-app, 50-task manifest (25 text, 25 icon), heavily weighted toward Windows apps.</summary>
    public static readonly IReadOnlyList<AppAllocation> CanonicalAllocation =
    [
        new("windows_common_windows.json", 4, 4),
        new("photoshop_windows.json", 2, 3),
        new("blender_windows.json", 3, 2),
        new("powerpoint_windows.json", 3, 2),
        new("premiere_windows.json", 2, 3),
        new("unreal_engine_windows.json", 3, 2),
        new("autocad_windows.json", 2, 3),
        new("vscode_macos.json", 2, 2),
        new("word_macos.json", 2, 2),
        new("excel_macos.json", 2, 2)
    ];

    /// <summary>
    /// Deterministically shuffles samples per <c>(file, ui_type)</c>, takes each app's quota, and interleaves
    /// round-robin across apps while alternating <c>text</c> and <c>icon</c> so any prefix length stays balanced.
    /// </summary>
    public static IReadOnlyList<ScreenSpotSample> SelectStratified(
        IReadOnlyDictionary<string, IReadOnlyList<ScreenSpotSample>> byFile,
        int limit = CanonicalLimit,
        string? appFilter = null,
        int seed = DefaultSeed)
    {
        if (limit <= 0) return [];

        var rng = new Random(seed);
        var filtered = CanonicalAllocation
            .Where(a => string.IsNullOrWhiteSpace(appFilter) || a.FileName.Contains(appFilter.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();

        var queues = new List<Queue<ScreenSpotSample>>();
        foreach (var alloc in filtered)
        {
            if (!byFile.TryGetValue(alloc.FileName, out var all) || all.Count == 0)
                continue;

            var texts = all.Where(s => IsValid(s) && string.Equals(s.UiType, "text", StringComparison.OrdinalIgnoreCase)).ToList();
            var icons = all.Where(s => IsValid(s) && string.Equals(s.UiType, "icon", StringComparison.OrdinalIgnoreCase)).ToList();

            Shuffle(texts, rng);
            Shuffle(icons, rng);

            int textTake = string.IsNullOrWhiteSpace(appFilter) ? alloc.TextCount : Math.Min(texts.Count, (limit + 1) / 2);
            int iconTake = string.IsNullOrWhiteSpace(appFilter) ? alloc.IconCount : Math.Min(icons.Count, limit / 2);

            var appQueue = new Queue<ScreenSpotSample>();
            int ti = 0, ii = 0;
            bool pickTextFirst = (queues.Count % 2) == 0;
            while ((ti < textTake && ti < texts.Count) || (ii < iconTake && ii < icons.Count))
            {
                if (pickTextFirst)
                {
                    if (ti < textTake && ti < texts.Count) appQueue.Enqueue(texts[ti++]);
                    if (ii < iconTake && ii < icons.Count) appQueue.Enqueue(icons[ii++]);
                }
                else
                {
                    if (ii < iconTake && ii < icons.Count) appQueue.Enqueue(icons[ii++]);
                    if (ti < textTake && ti < texts.Count) appQueue.Enqueue(texts[ti++]);
                }
            }

            if (appQueue.Count > 0)
                queues.Add(appQueue);
        }

        var selected = new List<ScreenSpotSample>(limit);
        bool added;
        do
        {
            added = false;
            foreach (var queue in queues)
            {
                if (queue.Count == 0) continue;
                selected.Add(queue.Dequeue());
                added = true;
                if (selected.Count >= limit) return selected;
            }
        }
        while (added);

        return selected;
    }

    /// <summary>Loads cached annotations/images from HuggingFace (downloading only the selected PNGs).</summary>
    public static async Task<IReadOnlyList<(ScreenSpotSample Sample, string ImagePath)>> LoadSamplesAsync(
        HttpClient http,
        string cacheDir,
        int limit = CanonicalLimit,
        string? appFilter = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var annotationsDir = Path.Combine(cacheDir, "annotations");
        var imagesDir = Path.Combine(cacheDir, "images");
        Directory.CreateDirectory(annotationsDir);
        Directory.CreateDirectory(imagesDir);

        var targets = CanonicalAllocation
            .Where(a => string.IsNullOrWhiteSpace(appFilter) || a.FileName.Contains(appFilter.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();

        var byFile = new Dictionary<string, IReadOnlyList<ScreenSpotSample>>(StringComparer.OrdinalIgnoreCase);
        foreach (var alloc in targets)
        {
            var localJson = SafeCombine(annotationsDir, alloc.FileName);
            if (!File.Exists(localJson))
            {
                var url = DatasetBaseUrl + "annotations/" + EncodePath(alloc.FileName);
                log?.Invoke($"Downloading annotation {alloc.FileName}...");
                await DownloadAtomicAsync(http, url, localJson, ct);
            }

            var text = await File.ReadAllTextAsync(localJson, ct);
            var parsed = JsonSerializer.Deserialize<List<ScreenSpotSample>>(text, JsonOptions) ?? [];
            byFile[alloc.FileName] = parsed;
        }

        var selected = SelectStratified(byFile, limit, appFilter);
        var result = new List<(ScreenSpotSample, string)>(selected.Count);
        for (int i = 0; i < selected.Count; i++)
        {
            var sample = selected[i];
            var localImage = SafeCombine(imagesDir, sample.ImgFilename);
            if (!File.Exists(localImage))
            {
                var url = DatasetBaseUrl + "images/" + EncodePath(sample.ImgFilename);
                log?.Invoke($"[{i + 1}/{selected.Count}] Downloading {sample.ImgFilename}...");
                await DownloadAtomicAsync(http, url, localImage, ct);
            }
            result.Add((sample, localImage));
        }

        return result;
    }

    internal static string EncodePath(string relativePath)
    {
        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('/', segments.Select(Uri.EscapeDataString));
    }

    internal static string SafeCombine(string root, string relativePath)
    {
        var fullRoot = Path.GetFullPath(root);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
            fullRoot += Path.DirectorySeparatorChar;
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var candidate = Path.GetFullPath(Path.Combine(fullRoot, normalized));
        if (!candidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsafe dataset path: {relativePath}");
        return candidate;
    }

    private static bool IsValid(ScreenSpotSample sample) =>
        !string.IsNullOrWhiteSpace(sample.Id)
        && !string.IsNullOrWhiteSpace(sample.ImgFilename)
        && !string.IsNullOrWhiteSpace(sample.Instruction)
        && sample.Bbox is { Length: 4 }
        && sample.Bbox[2] > sample.Bbox[0]
        && sample.Bbox[3] > sample.Bbox[1];

    private static void Shuffle<T>(List<T> items, Random rng)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    private static async Task DownloadAtomicAsync(HttpClient http, string url, string destination, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} downloading {url}", null, response.StatusCode);
            await using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                await response.Content.CopyToAsync(fs, ct);
            File.Move(temp, destination, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }
}

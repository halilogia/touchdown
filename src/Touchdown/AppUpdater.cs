using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Velopack;
using Velopack.Sources;

namespace Touchdown;

/// <summary>Checks GitHub Releases for newer versions and applies Velopack updates when Touchdown was installed with Setup.</summary>
internal static class AppUpdater
{
    public const string RepoUrl = "https://github.com/halilogia/touchdown";
    public const string ReleasesUrl = RepoUrl + "/releases/latest";
    private const string LatestApiUrl = "https://api.github.com/repos/halilogia/touchdown/releases/latest";

    public sealed record UpdateAvailable(string Version, bool CanInstallDirectly, UpdateInfo? Package = null, string? ReleaseUrl = null);

    public static Version CurrentVersion { get; } = ReadCurrentVersion();

    private static Version ReadCurrentVersion()
    {
        var assembly = typeof(AppUpdater).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return ParseVersion(info) ?? ParseVersion(assembly.GetName().Version?.ToString()) ?? new Version(0, 0, 0);
    }

    internal static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim().TrimStart('v', 'V');
        int cut = clean.IndexOfAny(['+', '-']);
        if (cut >= 0) clean = clean[..cut];
        if (!Version.TryParse(clean, out var parsed)) return null;
        return new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
    }

    internal static bool IsNewer(Version current, Version latest) => latest > current;

    public static async Task<UpdateAvailable?> CheckAsync(HttpClient http, CancellationToken ct)
    {
        var manager = new UpdateManager(new GithubSource(RepoUrl, accessToken: null, prerelease: false));
        if (manager.IsInstalled)
        {
            var info = await manager.CheckForUpdatesAsync().WaitAsync(ct);
            return info is null ? null : new UpdateAvailable(info.TargetFullRelease.Version.ToString(), true, info, ReleasesUrl);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, LatestApiUrl);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Touchdown", CurrentVersion.ToString()));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await http.SendAsync(request, timeout.Token);
        if (!response.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        var latest = ParseVersion(tag);
        if (latest is null || !IsNewer(CurrentVersion, latest)) return null;
        var url = root.TryGetProperty("html_url", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : ReleasesUrl;
        return new UpdateAvailable(latest.ToString(), false, null, url);
    }

    /// <summary>
    /// Downloads and stages a Velopack update (returning true when the caller should exit so it can restart into the new version),
    /// or opens the release page for portable runs (returning false).
    /// </summary>
    public static async Task<bool> InstallAndRestartAsync(UpdateAvailable update, Action<int>? onProgress, CancellationToken ct)
    {
        if (update is { CanInstallDirectly: true, Package: not null })
        {
            var manager = new UpdateManager(new GithubSource(RepoUrl, accessToken: null, prerelease: false));
            await manager.DownloadUpdatesAsync(update.Package, onProgress, ct);
            manager.WaitExitThenApplyUpdates(update.Package.TargetFullRelease, silent: false, restart: true);
            return true;
        }
        var url = update.ReleaseUrl ?? ReleasesUrl;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        return false;
    }
}

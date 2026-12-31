using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Touchdown.Bench;

/// <summary>Saves benchmark reports (JSON + Markdown) and compares two runs on matching tasks.</summary>
public static class BenchReport
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>Published external full-benchmark scores for context (never directly equated with subset runs).</summary>
    public static readonly IReadOnlyList<PublishedBaseline> PublishedBaselines =
    [
        new("KV-Ground-V2 / GroundCascade", "screenspot-pro", "Full ScreenSpot-Pro (cascaded zoom)", 82.5, "Published approximate top range (80–85%)"),
        new("Frontier Vision Models", "screenspot-pro", "Full ScreenSpot-Pro (direct single-shot)", 62.5, "Published approximate range (55–70%)"),
        new("Human Baseline", "windows", "Full WAA (154 tasks)", 74.5, "Microsoft Windows Agent Arena paper"),
        new("GPT-5.5", "windows", "Full WAA (154 tasks)", 70.4, "Published UI-Mate technical report table"),
        new("Claude Opus 4.8", "windows", "Full WAA (154 tasks)", 69.3, "Published UI-Mate technical report table"),
        new("UI-Mate-27B", "windows", "Full WAA (154 tasks)", 66.2, "Tencent UI-Mate model card"),
        new("Microsoft Navi Baseline", "windows", "Full WAA (154 tasks)", 19.5, "Original WAA launch baseline")
    ];

    public static (string JsonPath, string MarkdownPath) Save(BenchRunSummary summary, string resultsDir)
    {
        Directory.CreateDirectory(resultsDir);
        var stamp = summary.StartedAt.ToString("yyyyMMdd-HHmmss");
        var safeTag = SanitizeFileToken(summary.Tag);
        var baseName = $"{summary.Suite}-{stamp}-{safeTag}";
        var jsonPath = Path.Combine(resultsDir, baseName + ".json");
        var mdPath = Path.Combine(resultsDir, baseName + ".md");

        File.WriteAllText(jsonPath, JsonSerializer.Serialize(summary, JsonOptions));
        File.WriteAllText(mdPath, FormatSummaryMarkdown(summary));
        return (jsonPath, mdPath);
    }

    public static BenchRunSummary Load(string jsonPath) =>
        JsonSerializer.Deserialize<BenchRunSummary>(File.ReadAllText(jsonPath), JsonOptions)
        ?? throw new InvalidOperationException($"Could not deserialize benchmark summary from {jsonPath}.");

    public static BenchComparison Compare(BenchRunSummary baseline, BenchRunSummary candidate)
    {
        var baseMap = baseline.Results.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
        var candMap = candidate.Results.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
        var sharedIds = baseMap.Keys.Intersect(candMap.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();

        var sharedBase = sharedIds.Select(id => baseMap[id]).ToList();
        var sharedCand = sharedIds.Select(id => candMap[id]).ToList();

        double baseAcc = sharedBase.Count == 0 ? 0 : 100.0 * sharedBase.Count(r => r.Passed) / sharedBase.Count;
        double candAcc = sharedCand.Count == 0 ? 0 : 100.0 * sharedCand.Count(r => r.Passed) / sharedCand.Count;
        double baseSec = sharedBase.Count == 0 ? 0 : sharedBase.Average(r => r.Seconds);
        double candSec = sharedCand.Count == 0 ? 0 : sharedCand.Average(r => r.Seconds);
        double baseCost = sharedBase.Sum(r => r.CostUsd);
        double candCost = sharedCand.Sum(r => r.CostUsd);

        var newlyPassed = sharedIds.Where(id => !baseMap[id].Passed && candMap[id].Passed).ToList();
        var regressed = sharedIds.Where(id => baseMap[id].Passed && !candMap[id].Passed).ToList();

        return new BenchComparison(
            baseline.Tag,
            candidate.Tag,
            sharedIds.Count,
            Math.Round(baseAcc, 1),
            Math.Round(candAcc, 1),
            Math.Round(candAcc - baseAcc, 1),
            Math.Round(baseSec, 2),
            Math.Round(candSec, 2),
            Math.Round(candSec - baseSec, 2),
            Math.Round(baseCost, 4),
            Math.Round(candCost, 4),
            Math.Round(candCost - baseCost, 4),
            newlyPassed,
            regressed);
    }

    public static string FormatSummaryMarkdown(BenchRunSummary summary)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Benchmark Report — {summary.Suite} ({summary.Tag})");
        sb.AppendLine();
        sb.AppendLine($"- **Started:** {summary.StartedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"- **Provider / Model:** `{summary.Provider}` / `{summary.Model}`");
        sb.AppendLine($"- **Mode / View / Effort:** `{summary.Mode}` / `{summary.ViewWidth}px` / `{summary.Effort}`");
        sb.AppendLine(FormattableString.Invariant($"- **Score:** **{summary.PassedCount}/{summary.TotalCount} ({summary.AccuracyPercent:F1}%)**"));
        sb.AppendLine(FormattableString.Invariant($"- **Avg Time / Turns / CloseUp:** {summary.AverageSeconds:F2}s / {summary.AverageTurns:F2} / {summary.CloseUpRatePercent:F1}%"));
        sb.AppendLine(FormattableString.Invariant($"- **Total Cost / Duration:** ${summary.TotalCostUsd:F4} / {summary.TotalSeconds:F1}s"));
        sb.AppendLine();

        var subcategories = summary.Results
            .GroupBy(r => r.Subcategory, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        sb.AppendLine("## By Type");
        sb.AppendLine("| Type | Passed | Total | Accuracy | Avg s | Cost |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var group in subcategories)
        {
            int passed = group.Count(r => r.Passed);
            int total = group.Count();
            sb.AppendLine(FormattableString.Invariant($"| `{group.Key}` | {passed} | {total} | {100.0 * passed / total:F1}% | {group.Average(r => r.Seconds):F2} | ${group.Sum(r => r.CostUsd):F4} |"));
        }
        sb.AppendLine();

        var categories = summary.Results
            .GroupBy(r => r.Category, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        sb.AppendLine("## By App / Category");
        sb.AppendLine("| Category | Passed | Total | Accuracy | Avg s | Cost |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var group in categories)
        {
            int passed = group.Count(r => r.Passed);
            int total = group.Count();
            sb.AppendLine(FormattableString.Invariant($"| `{group.Key}` | {passed} | {total} | {100.0 * passed / total:F1}% | {group.Average(r => r.Seconds):F2} | ${group.Sum(r => r.CostUsd):F4} |"));
        }
        sb.AppendLine();

        var failures = summary.Results.Where(r => !r.Passed).ToList();
        if (failures.Count > 0)
        {
            sb.AppendLine("## Failed Tasks");
            sb.AppendLine("| ID | Type | Dist (px) | Turns | CloseUp | Instruction | Note |");
            sb.AppendLine("| --- | --- | ---: | ---: | --- | --- | --- |");
            foreach (var fail in failures)
            {
                var dist = fail.DistanceToCenterPx is double d && !double.IsNaN(d) ? d.ToString("F1", CultureInfo.InvariantCulture) : "-";
                sb.AppendLine($"| `{fail.Id}` | `{fail.Subcategory}` | {dist} | {fail.Turns} | {(fail.UsedCloseUp ? "yes" : "no")} | {EscapeCell(fail.Instruction)} | {EscapeCell(fail.Note)} |");
            }
            sb.AppendLine();
        }

        var refs = PublishedBaselines.Where(b => string.Equals(b.Suite, summary.Suite, StringComparison.OrdinalIgnoreCase)).ToList();
        if (refs.Count > 0)
        {
            sb.AppendLine("## Published External References (Full Benchmarks — Context Only)");
            sb.AppendLine("| System | Scope | Reference Score | Notes |");
            sb.AppendLine("| --- | --- | ---: | --- |");
            foreach (var b in refs)
                sb.AppendLine(FormattableString.Invariant($"| {b.Name} | {b.Scope} | {b.ScorePercent:F1}% | {b.Notes} |"));
        }

        return sb.ToString();
    }

    public static string FormatComparisonMarkdown(BenchComparison diff)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Benchmark Comparison: `{diff.BaselineTag}` -> `{diff.CandidateTag}`");
        sb.AppendLine();
        sb.AppendLine($"- **Shared tasks:** {diff.SharedTaskCount}");
        sb.AppendLine(FormattableString.Invariant($"- **Accuracy:** {diff.BaselineAccuracyPercent:F1}% -> {diff.CandidateAccuracyPercent:F1}% ({diff.AccuracyDeltaPoints:+0.0;-0.0;0.0} pts)"));
        sb.AppendLine(FormattableString.Invariant($"- **Avg seconds:** {diff.BaselineAvgSeconds:F2}s -> {diff.CandidateAvgSeconds:F2}s ({diff.SpeedDeltaSeconds:+0.00;-0.00;0.00}s)"));
        sb.AppendLine(FormattableString.Invariant($"- **Total cost:** ${diff.BaselineCostUsd:F4} -> ${diff.CandidateCostUsd:F4} ({diff.CostDeltaUsd:+0.0000;-0.0000;0.0000})"));
        sb.AppendLine($"- **Newly passed (+{diff.NewlyPassed.Count}):** {(diff.NewlyPassed.Count == 0 ? "none" : string.Join(", ", diff.NewlyPassed))}");
        sb.AppendLine($"- **Regressed (-{diff.Regressed.Count}):** {(diff.Regressed.Count == 0 ? "none" : string.Join(", ", diff.Regressed))}");
        return sb.ToString();
    }

    private static string SanitizeFileToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "run";
        var chars = value.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray();
        return new string(chars);
    }

    private static string EscapeCell(string text) => text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}

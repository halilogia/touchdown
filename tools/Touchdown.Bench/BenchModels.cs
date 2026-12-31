using System.Text.Json.Serialization;

namespace Touchdown.Bench;

/// <summary>Single annotation entry from <c>likaixin/ScreenSpot-Pro</c>.</summary>
public sealed record ScreenSpotSample(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("application")] string Application,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("group")] string Group,
    [property: JsonPropertyName("ui_type")] string UiType,
    [property: JsonPropertyName("instruction")] string Instruction,
    [property: JsonPropertyName("img_filename")] string ImgFilename,
    [property: JsonPropertyName("bbox")] int[] Bbox,
    [property: JsonPropertyName("img_size")] int[] ImgSize);

/// <summary>How the grounding harness queries Touchdown's model.</summary>
public enum GroundingMode
{
    /// <summary>Model decides on its own whether to click directly or call <c>closeup</c> first.</summary>
    Standard,

    /// <summary>Two-stage coarse-to-fine grounding: Turn 1 locates a target, runner crops a 2× <see cref="CloseUp"/>, Turn 2 clicks precisely.</summary>
    Cascade
}

/// <summary>Configuration for one grounding benchmark run.</summary>
public sealed record GroundingOptions(
    GroundingMode Mode = GroundingMode.Standard,
    int ViewWidth = WindowsDesktop.DefaultPictureWidth,
    string Effort = "low",
    int MaxTurns = 3,
    double BudgetUsd = 1.50);

/// <summary>Outcome of evaluating one benchmark task.</summary>
public sealed record BenchTaskResult(
    string Id,
    string Category,
    string Subcategory,
    string Instruction,
    bool Passed,
    int Turns,
    bool UsedCloseUp,
    double CostUsd,
    double Seconds,
    double? PredictedX = null,
    double? PredictedY = null,
    double? DistanceToCenterPx = null,
    string Note = "");

/// <summary>Published external reference score shown for context alongside local benchmark runs.</summary>
public sealed record PublishedBaseline(
    string Name,
    string Suite,
    string Scope,
    double ScorePercent,
    string Notes);

/// <summary>Full summary saved to JSON and Markdown after a benchmark run.</summary>
public sealed record BenchRunSummary(
    string Suite,
    string Tag,
    string Provider,
    string Model,
    string Mode,
    int ViewWidth,
    string Effort,
    DateTimeOffset StartedAt,
    double TotalCostUsd,
    double TotalSeconds,
    IReadOnlyList<BenchTaskResult> Results)
{
    [JsonIgnore]
    public int PassedCount => Results.Count(r => r.Passed);

    [JsonIgnore]
    public int TotalCount => Results.Count;

    [JsonIgnore]
    public double AccuracyPercent => TotalCount == 0 ? 0.0 : 100.0 * PassedCount / TotalCount;

    [JsonIgnore]
    public double AverageSeconds => TotalCount == 0 ? 0.0 : Results.Average(r => r.Seconds);

    [JsonIgnore]
    public double AverageTurns => TotalCount == 0 ? 0.0 : Results.Average(r => r.Turns);

    [JsonIgnore]
    public double CloseUpRatePercent => TotalCount == 0 ? 0.0 : 100.0 * Results.Count(r => r.UsedCloseUp) / TotalCount;
}

/// <summary>Diff between a baseline run and a candidate run on matching task IDs.</summary>
public sealed record BenchComparison(
    string BaselineTag,
    string CandidateTag,
    int SharedTaskCount,
    double BaselineAccuracyPercent,
    double CandidateAccuracyPercent,
    double AccuracyDeltaPoints,
    double BaselineAvgSeconds,
    double CandidateAvgSeconds,
    double SpeedDeltaSeconds,
    double BaselineCostUsd,
    double CandidateCostUsd,
    double CostDeltaUsd,
    IReadOnlyList<string> NewlyPassed,
    IReadOnlyList<string> Regressed);

/// <summary>Deterministic evaluator specification for a WAA-compatible local Windows task.</summary>
public sealed record WindowsEvaluatorSpec(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("expected")] string? Expected = null,
    [property: JsonPropertyName("contains")] IReadOnlyList<string>? Contains = null,
    [property: JsonPropertyName("files")] IReadOnlyList<string>? Files = null,
    [property: JsonPropertyName("property")] string? Property = null,
    [property: JsonPropertyName("ignore_case")] bool IgnoreCase = false);

/// <summary>Single WAA-compatible sandboxed desktop task definition.</summary>
public sealed record WindowsTaskSpec(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("instruction")] string Instruction,
    [property: JsonPropertyName("setup_files")] IReadOnlyDictionary<string, string>? SetupFiles,
    [property: JsonPropertyName("evaluator")] WindowsEvaluatorSpec Evaluator,
    [property: JsonPropertyName("max_turns")] int MaxTurns = 25,
    [property: JsonPropertyName("max_cost_usd")] double MaxCostUsd = 0.20);

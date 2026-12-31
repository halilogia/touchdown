using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Touchdown.Bench;

/// <summary>Result of a deterministic WAA-compatible post-task evaluator check.</summary>
public sealed record EvaluatorOutcome(bool Passed, string Detail);

/// <summary>Loads and runs WAA-compatible local sandboxed Windows tasks with deterministic file evaluators.</summary>
public static class WindowsSuite
{
    private const string SandboxToken = "{{SANDBOX}}";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static IReadOnlyList<WindowsTaskSpec> LoadManifest(string path)
    {
        var text = File.ReadAllText(path);
        var tasks = JsonSerializer.Deserialize<List<WindowsTaskSpec>>(text, JsonOptions) ?? [];
        if (tasks.Count == 0)
            throw new InvalidOperationException($"No tasks found in {path}.");
        return tasks;
    }

    public static string ResolveInstruction(WindowsTaskSpec task, string sandboxDir) =>
        task.Instruction.Replace(SandboxToken, sandboxDir, StringComparison.Ordinal);

    public static string ResolvePath(string rawPath, string sandboxDir)
    {
        var replaced = rawPath.Replace(SandboxToken, sandboxDir, StringComparison.Ordinal);
        return Path.IsPathRooted(replaced) ? replaced : Path.Combine(sandboxDir, replaced);
    }

    /// <summary>Prepares an isolated temporary sandbox folder containing the task's setup files.</summary>
    public static string PrepareSandbox(WindowsTaskSpec task, string runId)
    {
        var root = Path.Combine(Path.GetTempPath(), "touchdown-bench-sandbox", runId, task.Id);
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);

        if (task.SetupFiles is not null)
        {
            foreach (var (rel, content) in task.SetupFiles)
            {
                var full = ResolveSafeChild(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content.Replace(SandboxToken, root, StringComparison.Ordinal));
            }
        }

        return root;
    }

    public static void CleanupSandbox(string sandboxDir)
    {
        try
        {
            if (Directory.Exists(sandboxDir))
                Directory.Delete(sandboxDir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Deterministically checks the final sandbox state against the task's evaluator spec.</summary>
    public static EvaluatorOutcome Evaluate(WindowsEvaluatorSpec spec, string sandboxDir)
    {
        var target = ResolvePath(spec.Path, sandboxDir);
        var comparison = spec.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        switch (spec.Type.Trim().ToLowerInvariant())
        {
            case "file_exists":
                return File.Exists(target)
                    ? new(true, "File exists.")
                    : new(false, $"Missing file: {target}");

            case "file_contains_all":
                if (!File.Exists(target))
                    return new(false, $"Missing file: {target}");
                var content = File.ReadAllText(target);
                var required = spec.Contains ?? [];
                var missing = required.Where(token => !content.Contains(token, comparison)).ToList();
                return missing.Count == 0
                    ? new(true, $"Matched all {required.Count} expected substrings.")
                    : new(false, $"Missing substrings: {string.Join(", ", missing)}");

            case "file_exact_trimmed":
                if (!File.Exists(target))
                    return new(false, $"Missing file: {target}");
                var actual = File.ReadAllText(target).Trim().Replace("\r\n", "\n");
                var expected = (spec.Expected ?? "").Trim().Replace("\r\n", "\n");
                return string.Equals(actual, expected, comparison)
                    ? new(true, "Exact content matched.")
                    : new(false, $"Expected '{expected}' but got '{actual}'.");

            case "file_regex":
                if (!File.Exists(target))
                    return new(false, $"Missing file: {target}");
                var text = File.ReadAllText(target);
                var pattern = spec.Expected ?? "";
                var regexOptions = spec.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None;
                return Regex.IsMatch(text, pattern, regexOptions, TimeSpan.FromSeconds(2))
                    ? new(true, "Regex matched.")
                    : new(false, $"Regex did not match: {pattern}");

            case "json_property_equals":
                if (!File.Exists(target))
                    return new(false, $"Missing JSON file: {target}");
                return EvaluateJsonProperty(target, spec.Property ?? "", spec.Expected ?? "", comparison);

            case "directory_has_files":
                if (!Directory.Exists(target))
                    return new(false, $"Missing directory: {target}");
                var expectedFiles = spec.Files ?? [];
                var absent = expectedFiles.Where(name => !File.Exists(ResolveSafeChild(target, name))).ToList();
                return absent.Count == 0
                    ? new(true, $"Found all {expectedFiles.Count} files.")
                    : new(false, $"Missing files in directory: {string.Join(", ", absent)}");

            default:
                return new(false, $"Unknown evaluator type: {spec.Type}");
        }
    }

    /// <summary>Executes the live Windows tasks inside isolated sandboxes using Touchdown's real desktop loop.</summary>
    public static bool ShouldUseQuickSteps(AppSettings settings, string provider, string modelId) =>
        settings.QuickSteps
        && !string.Equals(provider, AppSettings.ChatGptProvider, StringComparison.OrdinalIgnoreCase)
        && OpenRouterModel.CanSkipThinking(modelId);

    public static bool IsFatalAccountError(RunResult runResult)
    {
        if (runResult.Ending != Ending.Failed || string.IsNullOrWhiteSpace(runResult.Message))
            return false;
        var msg = runResult.Message;
        return msg.Contains("OpenRouter bakiyesi yetersiz", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("Not enough OpenRouter credit", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("OpenRouter anahtarı kabul edilmedi", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("OpenRouter did not accept the key", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("OpenRouter 401", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("OpenRouter 402", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("OpenRouter 403", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatTaskNote(RunResult runResult, EvaluatorOutcome outcome, string? failureDetails = null)
    {
        if (runResult.Ending == Ending.Finished || string.IsNullOrWhiteSpace(runResult.Message))
            return $"{runResult.Ending}: {outcome.Detail}";

        var reason = runResult.Message.Trim();
        if (!string.IsNullOrWhiteSpace(failureDetails))
        {
            var trimmedDetails = failureDetails.Trim();
            if (!reason.Contains(trimmedDetails, StringComparison.OrdinalIgnoreCase))
            {
                if (trimmedDetails.Length > 400)
                    trimmedDetails = trimmedDetails[..400];
                reason = $"{reason} | {trimmedDetails}";
            }
        }
        return $"{runResult.Ending} ({reason}): {outcome.Detail}";
    }

    public static async Task<IReadOnlyList<BenchTaskResult>> RunAsync(
        IModel model,
        IReadOnlyList<WindowsTaskSpec> tasks,
        AppSettings settings,
        double totalBudgetUsd,
        Action<string>? log = null,
        CancellationToken ct = default,
        string provider = AppSettings.OpenRouterProvider,
        string modelId = "")
    {
        var runId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var results = new List<BenchTaskResult>(tasks.Count);
        double spent = 0;

        foreach (var task in tasks)
        {
            ct.ThrowIfCancellationRequested();
            if (spent >= totalBudgetUsd)
            {
                log?.Invoke($"Budget cap ${totalBudgetUsd:F2} reached; stopping remaining tasks.");
                break;
            }

            var sandbox = PrepareSandbox(task, runId);
            var clock = Stopwatch.StartNew();
            try
            {
                var surface = new BenchUserSurface();
                using var desktop = new WindowsDesktop(surface, settings.Speed, settings.Monitor, settings.FastCapture, settings.PrivacyShield, settings.BorrowPointer);
                var runLog = new CapturingRunLog();
                var limits = new Limits(task.MaxTurns, Math.Min(task.MaxCostUsd, Math.Max(0.01, totalBudgetUsd - spent)), 10);
                var runner = new TaskRunner(model, desktop, runLog, limits, _ => { })
                {
                    QuickSteps = ShouldUseQuickSteps(settings, provider, modelId),
                    StreamActions = settings.StreamActions
                };

                var instruction = ResolveInstruction(task, sandbox);
                var runResult = await runner.RunAsync(instruction, ct);
                spent += runResult.Cost;
                var outcome = Evaluate(task.Evaluator, sandbox);
                var note = FormatTaskNote(runResult, outcome, runLog.LastFailureDetails);
                var item = new BenchTaskResult(
                    task.Id, task.Category, "windows", task.Instruction,
                    outcome.Passed, runResult.Turns, UsedCloseUp: false, runResult.Cost, clock.Elapsed.TotalSeconds,
                    Note: note);
                results.Add(item);
                log?.Invoke($"[{(item.Passed ? "PASS" : "FAIL")}] {task.Id} (${item.CostUsd:F3}, {item.Seconds:F1}s) {note}");

                if (IsFatalAccountError(runResult))
                {
                    log?.Invoke($"Fatal provider/account error ({runResult.Message}); stopping remaining tasks.");
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                results.Add(new BenchTaskResult(
                    task.Id, task.Category, "windows", task.Instruction,
                    Passed: false, 0, UsedCloseUp: false, 0, clock.Elapsed.TotalSeconds,
                    Note: $"Error: {ex.Message}"));
            }
            finally
            {
                CleanupSandbox(sandbox);
            }
        }

        return results;
    }

    private static EvaluatorOutcome EvaluateJsonProperty(string path, string propertyPath, string expected, StringComparison comparison)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var current = doc.RootElement;
            foreach (var segment in propertyPath.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
                    return new(false, $"Missing JSON property: {propertyPath}");
            }

            var actual = current.ValueKind == JsonValueKind.String ? current.GetString() ?? "" : current.GetRawText();
            return string.Equals(actual, expected, comparison)
                ? new(true, $"{propertyPath} == {expected}")
                : new(false, $"Expected {propertyPath} == '{expected}', got '{actual}'.");
        }
        catch (JsonException ex)
        {
            return new(false, $"Invalid JSON: {ex.Message}");
        }
    }

    private static string ResolveSafeChild(string root, string relativePath)
    {
        var fullRoot = Path.GetFullPath(root);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
            fullRoot += Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsafe sandbox path: {relativePath}");
        return candidate;
    }

    private sealed class CapturingRunLog : IRunLog
    {
        public string? LastFailureDetails { get; private set; }

        public void Write(string kind, object data)
        {
            if (kind == "failed")
            {
                var json = JsonSerializer.Serialize(data);
                LastFailureDetails = json.Length > 400 ? json[..400] : json;
            }
        }

        public void Picture(int turn, byte[] jpeg) { }
    }

    private sealed class BenchUserSurface : IUserSurface
    {
        public Task<bool> AskAsync(string question, CancellationToken ct) => Task.FromResult(false);
        public IDisposable StepAside() => NoOpDisposable.Instance;
        public void PointAt(int x, int y) { }
        public void Draw(Drawing drawing) { }
        public void ClearDrawings() { }

        private sealed class NoOpDisposable : IDisposable
        {
            public static readonly NoOpDisposable Instance = new();
            public void Dispose() { }
        }
    }
}

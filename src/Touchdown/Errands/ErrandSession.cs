using System.Text;
using System.Text.Json;

namespace Touchdown.Errands;

/// <summary>An interactive DOM element extracted from an errand page snapshot.</summary>
public sealed record ErrandControl(
    int Id,
    string Role,
    string Label,
    string? Tag = null,
    string? Type = null,
    string? Value = null,
    string? Href = null,
    bool Disabled = false);

/// <summary>A text and interactive-control snapshot of an errand page.</summary>
public sealed record ErrandSnapshot(
    string Url,
    string Title,
    string Text,
    IReadOnlyList<ErrandControl> Controls);

/// <summary>Abstraction over a background browser page so <see cref="ErrandDesk"/> can run with WebView2 or fakes in tests.</summary>
public interface IErrandPage : IDisposable
{
    string? Url { get; }
    Task NavigateAsync(string url, CancellationToken ct);
    Task<ErrandSnapshot> SnapshotAsync(CancellationToken ct);
    Task ClickAsync(int id, CancellationToken ct);
    Task TypeAsync(int id, string text, CancellationToken ct);
    Task SelectAsync(int id, string value, CancellationToken ct);
    Task ScrollAsync(int dy, CancellationToken ct);
    void StopLoading();
}

public enum ErrandStatus
{
    Running,
    WaitingApproval,
    Done,
    Blocked,
    Stopped,
    Failed
}

/// <summary>Immutable snapshot of a background errand's progress.</summary>
public sealed record ErrandState(
    Guid Id,
    string Name,
    string Goal,
    ErrandStatus Status,
    int Step,
    string LastNote,
    string? Result = null,
    string? Url = null,
    DateTimeOffset StartedAt = default,
    DateTimeOffset? EndedAt = null)
{
    public bool IsOver => Status is ErrandStatus.Done or ErrandStatus.Blocked or ErrandStatus.Stopped or ErrandStatus.Failed;
}

public delegate Task<string> ErrandModelFunc(string systemPrompt, string userMessage, CancellationToken ct);
public delegate Task<bool> ErrandApprovalFunc(ErrandState state, string actionDescription, CancellationToken ct);

/// <summary>
/// Manages concurrent background browser errands (up to <see cref="MaxRunning"/>) with a bounded JSON action loop,
/// URL filtering, and mandatory approval for risky or secret actions.
/// </summary>
public sealed class ErrandDesk : IDisposable
{
    public const int MaxRunning = 3;
    public const int MaxSteps = 30;

    private const string SystemPrompt =
        """
        You are executing a background web task inside an isolated browser tab.
        Respond with ONLY one JSON object describing the next single action:
        {"op":"navigate","url":"https://example.com"}
        {"op":"click","id":1}
        {"op":"type","id":2,"text":"query"}
        {"op":"select","id":3,"value":"Option"}
        {"op":"scroll","dy":500}
        {"op":"done","result":"concise summary of the answer"}
        {"op":"blocked","reason":"why the task cannot continue"}
        Never try to read or type passwords. Only use element ids shown in the latest snapshot.
        """;

    private readonly Func<string, IErrandPage>? _pageFactory;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, RunningErrand> _errands = [];
    private bool _disposed;

    public ErrandDesk(Func<string, IErrandPage>? pageFactory) => _pageFactory = pageFactory;

    public event Action<ErrandState>? Changed;
    public event Action<ErrandState>? Completed;

    /// <summary>Snapshots of all errands that are still running or waiting for approval.</summary>
    public IReadOnlyList<ErrandState> Active
    {
        get
        {
            lock (_lock)
                return [.. _errands.Values.Select(e => e.State).Where(s => !s.IsOver).OrderBy(s => s.StartedAt)];
        }
    }

    public (bool Started, Guid? Id, string Message) Start(
        string? name,
        string goal,
        string? initialUrl,
        ErrandModelFunc askModel,
        ErrandApprovalFunc askUser)
    {
        if (string.IsNullOrWhiteSpace(goal))
            return (false, null, T("Görev açıklaması boş olamaz.", "Goal cannot be empty."));

        if (_pageFactory is null)
            return (false, null, T("Arka plan tarayıcısı kullanılamıyor.", "Background browser is unavailable."));

        string? cleanInitialUrl = null;
        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            if (!Uri.TryCreate(initialUrl.Trim(), UriKind.Absolute, out var parsed))
                return (false, null, T("Geçersiz başlangıç adresi.", "Invalid initial URL."));

            if (ErrandRules.RefuseUrl(parsed) is { } refusal)
                return (false, null, refusal);

            cleanInitialUrl = parsed.AbsoluteUri;
        }

        string title = BuildTitle(name, goal);
        RunningErrand errand;

        lock (_lock)
        {
            if (_disposed)
                return (false, null, T("Görev yöneticisi kapatıldı.", "Errand desk is disposed."));

            if (_errands.Values.Count(e => !e.State.IsOver) >= MaxRunning)
                return (false, null, T($"Aynı anda en fazla {MaxRunning} arka plan görevi çalışabilir.", $"At most {MaxRunning} background tasks can run at once."));

            IErrandPage page;
            try
            {
                page = _pageFactory(title);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return (false, null, ex.Message);
            }

            var id = Guid.NewGuid();
            var initialState = new ErrandState(
                id, title, goal.Trim(), ErrandStatus.Running, 0,
                T("Başlatılıyor...", "Starting..."),
                Url: cleanInitialUrl,
                StartedAt: DateTimeOffset.UtcNow);

            errand = new RunningErrand(initialState, page, askModel, askUser);
            _errands[id] = errand;
        }

        RaiseChanged(errand.State);
        _ = Task.Run(() => RunAsync(errand, cleanInitialUrl));
        return (true, errand.State.Id, T($"{title} başlatıldı.", $"{title} started."));
    }

    public bool Stop(Guid id)
    {
        RunningErrand? errand;
        lock (_lock)
        {
            if (!_errands.TryGetValue(id, out errand))
                return false;
        }

        return Terminate(errand, ErrandStatus.Stopped, T("Durduruldu.", "Stopped."), result: null);
    }

    public void StopAll()
    {
        List<RunningErrand> snapshot;
        lock (_lock)
            snapshot = [.. _errands.Values.Where(e => !e.State.IsOver)];

        foreach (var errand in snapshot)
            Terminate(errand, ErrandStatus.Stopped, T("Durduruldu.", "Stopped."), result: null);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        StopAll();
    }

    private async Task RunAsync(RunningErrand errand, string? initialUrl)
    {
        var ct = errand.Cts.Token;
        var history = new List<string>();

        try
        {
            if (initialUrl is not null)
            {
                UpdateState(errand, s => s with { LastNote = T("Sayfa açılıyor...", "Opening page..."), Url = initialUrl });
                await errand.Page.NavigateAsync(initialUrl, ct).ConfigureAwait(false);
                history.Add($"Navigated to {initialUrl}");
            }

            for (int step = 1; step <= MaxSteps; step++)
            {
                ct.ThrowIfCancellationRequested();

                ErrandSnapshot snap = await errand.Page.SnapshotAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(snap.Url) && !snap.Url.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                {
                    if (Uri.TryCreate(snap.Url, UriKind.Absolute, out var currentUri) && ErrandRules.RefuseUrl(currentUri) is { } pageRefusal)
                    {
                        Terminate(errand, ErrandStatus.Blocked, pageRefusal, null);
                        return;
                    }
                }

                UpdateState(errand, s => s with { Status = ErrandStatus.Running, Step = step, Url = snap.Url, LastNote = T($"Adım {step}/{MaxSteps}", $"Step {step}/{MaxSteps}") });

                string prompt = FormatTurnPrompt(errand.State.Goal, step, snap, history);
                string rawReply = await errand.AskModel(SystemPrompt, prompt, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                if (!TryParseAction(rawReply, out var action, out string parseError))
                {
                    history.Add($"Step {step} invalid response: {parseError}");
                    continue;
                }

                switch (action.Op)
                {
                    case "done":
                    {
                        string result = FirstNonEmpty(action.Result, action.Reason, action.Text, T("Tamamlandı.", "Done."));
                        Terminate(errand, ErrandStatus.Done, result, result);
                        return;
                    }
                    case "blocked":
                    {
                        string reason = FirstNonEmpty(action.Reason, action.Result, action.Text, T("Görev engellendi.", "Task blocked."));
                        Terminate(errand, ErrandStatus.Blocked, reason, null);
                        return;
                    }
                    case "navigate":
                    {
                        string target = (action.Url ?? action.Text ?? string.Empty).Trim();
                        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri))
                        {
                            history.Add($"Step {step} navigate rejected: invalid URL '{target}'");
                            continue;
                        }
                        if (ErrandRules.RefuseUrl(uri) is { } refused)
                        {
                            history.Add($"Step {step} navigate refused: {refused}");
                            continue;
                        }
                        await errand.Page.NavigateAsync(uri.AbsoluteUri, ct).ConfigureAwait(false);
                        history.Add($"Step {step} navigated to {uri.AbsoluteUri}");
                        break;
                    }
                    case "click":
                    {
                        if (action.Id is not { } id)
                        {
                            history.Add($"Step {step} click rejected: missing id");
                            continue;
                        }
                        var control = snap.Controls.FirstOrDefault(c => c.Id == id);
                        if (control is not null && string.Equals(control.Type, "password", StringComparison.OrdinalIgnoreCase))
                        {
                            history.Add($"Step {step} click refused: password fields are never touched");
                            continue;
                        }
                        if (ErrandRules.NeedsApproval("click", control?.Label, null))
                        {
                            string desc = BuildApprovalDescription("click", control?.Label, null, snap.Url);
                            if (!await RequestApprovalAsync(errand, desc, ct).ConfigureAwait(false))
                            {
                                history.Add($"Step {step} click denied by user: {control?.Label ?? $"#{id}"}");
                                continue;
                            }
                        }
                        await errand.Page.ClickAsync(id, ct).ConfigureAwait(false);
                        history.Add($"Step {step} clicked #{id} '{control?.Label}'");
                        break;
                    }
                    case "type":
                    {
                        if (action.Id is not { } id)
                        {
                            history.Add($"Step {step} type rejected: missing id");
                            continue;
                        }
                        string value = action.Text ?? action.Value ?? string.Empty;
                        var control = snap.Controls.FirstOrDefault(c => c.Id == id);
                        if (control is not null && string.Equals(control.Type, "password", StringComparison.OrdinalIgnoreCase))
                        {
                            history.Add($"Step {step} type refused: password fields are never filled");
                            continue;
                        }
                        if (ErrandRules.NeedsApproval("type", control?.Label, value))
                        {
                            history.Add($"Step {step} type refused: secret or password fields require user entry");
                            continue;
                        }
                        await errand.Page.TypeAsync(id, value, ct).ConfigureAwait(false);
                        history.Add($"Step {step} typed into #{id} '{control?.Label}'");
                        break;
                    }
                    case "select":
                    {
                        if (action.Id is not { } id)
                        {
                            history.Add($"Step {step} select rejected: missing id");
                            continue;
                        }
                        string value = action.Value ?? action.Text ?? string.Empty;
                        var control = snap.Controls.FirstOrDefault(c => c.Id == id);
                        if (ErrandRules.NeedsApproval("select", control?.Label, value))
                        {
                            string desc = BuildApprovalDescription("select", control?.Label, value, snap.Url);
                            if (!await RequestApprovalAsync(errand, desc, ct).ConfigureAwait(false))
                            {
                                history.Add($"Step {step} select denied by user: {control?.Label ?? $"#{id}"}");
                                continue;
                            }
                        }
                        await errand.Page.SelectAsync(id, value, ct).ConfigureAwait(false);
                        history.Add($"Step {step} selected '{value}' on #{id} '{control?.Label}'");
                        break;
                    }
                    case "scroll":
                    {
                        int dy = action.Dy ?? 500;
                        await errand.Page.ScrollAsync(dy, ct).ConfigureAwait(false);
                        history.Add($"Step {step} scrolled by {dy}");
                        break;
                    }
                    default:
                        history.Add($"Step {step} unknown op '{action.Op}'");
                        break;
                }
            }

            Terminate(errand, ErrandStatus.Stopped, T($"En fazla {MaxSteps} adım sınırına ulaşıldı.", $"Reached maximum of {MaxSteps} steps."), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Terminate(errand, ErrandStatus.Stopped, T("Durduruldu.", "Stopped."), null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Terminate(errand, ErrandStatus.Failed, ex.Message, null);
        }
        finally
        {
            errand.Cts.Dispose();
        }
    }

    private async Task<bool> RequestApprovalAsync(RunningErrand errand, string description, CancellationToken ct)
    {
        var waiting = UpdateState(errand, s => s with { Status = ErrandStatus.WaitingApproval, LastNote = description });
        bool approved = await errand.AskUser(waiting, description, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        UpdateState(errand, s => s with { Status = ErrandStatus.Running, LastNote = approved ? T("Onaylandı.", "Approved.") : T("Reddedildi.", "Denied.") });
        return approved;
    }

    private ErrandState UpdateState(RunningErrand errand, Func<ErrandState, ErrandState> update)
    {
        ErrandState? next = null;
        lock (_lock)
        {
            if (errand.State.IsOver)
                return errand.State;
            next = update(errand.State);
            errand.State = next;
        }

        RaiseChanged(next);
        return next;
    }

    private bool Terminate(RunningErrand errand, ErrandStatus status, string note, string? result)
    {
        ErrandState finalState;
        bool shouldNotify;
        lock (_lock)
        {
            if (errand.State.IsOver)
                return false;

            finalState = errand.State with
            {
                Status = status,
                LastNote = note,
                Result = result,
                EndedAt = DateTimeOffset.UtcNow
            };
            errand.State = finalState;
            shouldNotify = true;
        }

        try { errand.Cts.Cancel(); } catch (ObjectDisposedException) { }
        try { errand.Page.StopLoading(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        try { errand.Page.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }

        if (shouldNotify)
        {
            RaiseChanged(finalState);
            RaiseCompleted(finalState);
        }
        return true;
    }

    private void RaiseChanged(ErrandState state)
    {
        try { Changed?.Invoke(state); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private void RaiseCompleted(ErrandState state)
    {
        try { Completed?.Invoke(state); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private static string BuildTitle(string? name, string goal)
    {
        string raw = string.IsNullOrWhiteSpace(name) ? goal : name;
        string singleLine = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return singleLine.Length <= 40 ? singleLine : singleLine[..40].TrimEnd() + "…";
    }

    private static string BuildApprovalDescription(string op, string? label, string? value, string url)
    {
        string target = string.IsNullOrWhiteSpace(label) ? T("isimsiz öğe", "unnamed control") : $"\"{label}\"";
        string host = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : url;
        if (op == "select" && !string.IsNullOrEmpty(value))
            return T($"{host} üzerinde {target} için \"{value}\" seçilsin mi?", $"Select \"{value}\" for {target} on {host}?");
        return T($"{host} üzerinde {target} öğesine tıklansın mı?", $"Click {target} on {host}?");
    }

    private static string FormatTurnPrompt(string goal, int step, ErrandSnapshot snap, List<string> history)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"GOAL: {goal}");
        sb.AppendLine($"STEP: {step}/{MaxSteps}");
        sb.AppendLine($"URL: {snap.Url}");
        sb.AppendLine($"TITLE: {snap.Title}");

        if (history.Count > 0)
        {
            sb.AppendLine("RECENT HISTORY:");
            foreach (string line in history.TakeLast(6))
                sb.AppendLine("- " + line);
        }

        if (!string.IsNullOrWhiteSpace(snap.Text))
        {
            string excerpt = snap.Text.Length <= 2000 ? snap.Text : snap.Text[..2000];
            sb.AppendLine("PAGE TEXT:");
            sb.AppendLine(excerpt);
        }

        sb.AppendLine("CONTROLS:");
        foreach (var c in snap.Controls.Take(100))
        {
            sb.Append($"[{c.Id}] {c.Role}");
            if (!string.IsNullOrWhiteSpace(c.Label)) sb.Append($" \"{c.Label}\"");
            if (!string.IsNullOrWhiteSpace(c.Value)) sb.Append($" value=\"{c.Value}\"");
            if (!string.IsNullOrWhiteSpace(c.Type)) sb.Append($" type={c.Type}");
            if (c.Disabled) sb.Append(" (disabled)");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static bool TryParseAction(string raw, out ParsedAction action, out string error)
    {
        action = default;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "empty reply";
            return false;
        }

        string json = StripFences(raw);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "expected JSON object";
                return false;
            }

            string op = ReadString(root, "op")?.Trim().ToLowerInvariant() ?? string.Empty;
            if (op.Length == 0)
            {
                error = "missing op";
                return false;
            }

            action = new ParsedAction(
                op,
                ReadString(root, "url"),
                ReadInt(root, "id"),
                ReadString(root, "text"),
                ReadString(root, "value"),
                ReadInt(root, "dy"),
                ReadString(root, "reason"),
                ReadString(root, "result"));
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string StripFences(string raw)
    {
        string trimmed = raw.Trim();
        int start = trimmed.IndexOf('{');
        int end = trimmed.LastIndexOf('}');
        return start >= 0 && end > start ? trimmed[start..(end + 1)] : trimmed;
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static int? ReadInt(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int num)) return num;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int parsed)) return parsed;
        return null;
    }

    private static string FirstNonEmpty(params string?[] candidates)
    {
        foreach (string? c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c)) return c.Trim();
        }
        return string.Empty;
    }

    private readonly record struct ParsedAction(
        string Op,
        string? Url,
        int? Id,
        string? Text,
        string? Value,
        int? Dy,
        string? Reason,
        string? Result);

    private sealed class RunningErrand(
        ErrandState initialState,
        IErrandPage page,
        ErrandModelFunc askModel,
        ErrandApprovalFunc askUser)
    {
        public ErrandState State { get; set; } = initialState;
        public IErrandPage Page { get; } = page;
        public ErrandModelFunc AskModel { get; } = askModel;
        public ErrandApprovalFunc AskUser { get; } = askUser;
        public CancellationTokenSource Cts { get; } = new();
    }
}

using System.Text.Json;

namespace Touchdown;

/// <summary>Reads the model's tool call. Missing optional fields get safe defaults.</summary>
public static class PlanReader
{
    public static string? ToolArguments(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0 ||
            !choices[0].TryGetProperty("message", out var message))
            return null;
        if (message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array && calls.GetArrayLength() > 0)
        {
            var arguments = calls[0].GetProperty("function").GetProperty("arguments");
            return arguments.ValueKind == JsonValueKind.String ? arguments.GetString() : arguments.GetRawText();
        }
        // Some models write the same JSON as plain text.
        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
        {
            var text = content.GetString()!;
            int start = text.IndexOf('{'), end = text.LastIndexOf('}');
            if (start >= 0 && end > start) return text[start..(end + 1)];
        }
        return null;
    }

    public static Plan ReadPlan(JsonElement e)
    {
        var actions = new List<AgentAction>();
        if (e.TryGetProperty("actions", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var a in list.EnumerateArray())
                actions.Add(new AgentAction(
                    Text(a, "op"), Number(a, "x"), Number(a, "y"), Number(a, "x2"), Number(a, "y2"),
                    a.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt32() : null,
                    Text(a, "text"), (int)Number(a, "amount"), Flag(a, "risky")));

        // Some models leave the status out while they send steps. Ending the task must always be said.
        var status = !e.TryGetProperty("status", out _) && actions.Count > 0 ? "continue" : Text(e, "status");
        if (status is not ("continue" or "finished" or "blocked"))
            throw new FormatException("status");
        Region? region = e.TryGetProperty("wait_region", out var r) && r.ValueKind == JsonValueKind.Object
            ? new Region(Number(r, "x"), Number(r, "y"), Number(r, "width"), Number(r, "height"))
            : null;
        int wait = (int)Number(e, "max_wait_seconds");
        return new Plan(Text(e, "observation"), Text(e, "notes"), actions, Text(e, "wait") is "page" or "other_side",
            wait > 0 ? wait : 15, region is { Width: > 0, Height: > 0 } ? region : null, status, Text(e, "message"), Flag(e, "next_is_hard"), Text(e, "wait") == "other_side", Text(e, "found"));
    }

    public static Verdict ReadVerdict(JsonElement e)
    {
        if (!e.TryGetProperty("complete", out _)) throw new FormatException("complete");
        var missing = Text(e, "missing");
        return new Verdict(Flag(e, "complete"), missing.Length > 0 ? missing : T("Eksik kalan kısım belirtilmedi.", "What is missing was not stated."));
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static double Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

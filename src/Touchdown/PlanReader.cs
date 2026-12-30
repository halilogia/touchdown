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

    public static JsonDocument RepairAndParse(string raw) =>
        JsonDocument.Parse(ToolCallRepair.Repair(raw));

    public static AgentAction ReadAction(JsonElement a) => new(
        Text(a, "op"), Number(a, "x"), Number(a, "y"), Number(a, "x2"), Number(a, "y2"),
        TryInt(a, "id"),
        Text(a, "text"), (int)Number(a, "amount"), Flag(a, "risky"), Text(a, "why"), Text(a, "color"));

    public static Plan ReadPlan(JsonElement e)
    {
        var actions = new List<AgentAction>();
        if (e.TryGetProperty("actions", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var a in list.EnumerateArray())
                actions.Add(ReadAction(a));
        if (list.ValueKind == JsonValueKind.Array && list.EnumerateArray().Any(LacksTarget))
            throw new FormatException("a step does not say where");
        ScrollWhereThePointerWasPut(actions);

        // Some models leave the status out while they send steps. Ending the task must always be said.
        var status = !e.TryGetProperty("status", out _) && actions.Count > 0 ? "continue" : Text(e, "status");
        if (status is not ("continue" or "reply" or "finished" or "blocked"))
            throw new FormatException("status");
        Region? region = e.TryGetProperty("wait_region", out var r) && r.ValueKind == JsonValueKind.Object
            ? new Region(Number(r, "x"), Number(r, "y"), Number(r, "width"), Number(r, "height"))
            : null;
        int wait = (int)Number(e, "max_wait_seconds");
        return new Plan(Text(e, "observation"), Text(e, "notes"), actions, Text(e, "wait") is "page" or "other_side",
            wait > 0 ? wait : 15, region is { Width: > 0, Height: > 0 } ? region : null, status, Text(e, "message"), Flag(e, "next_is_hard"), Text(e, "wait") == "other_side", Text(e, "found"), ReadControls(e), ReadRemember(e));
    }

    private static List<MemoryFact> ReadRemember(JsonElement e)
    {
        var facts = new List<MemoryFact>();
        if (e.TryGetProperty("remember", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var item in list.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && Text(item, "key") is { Length: > 0 } key &&
                    item.TryGetProperty("fact", out var fact) && fact.ValueKind == JsonValueKind.String)
                    facts.Add(new MemoryFact(key, fact.GetString()!));
        return facts;
    }

    private static List<KnownControl> ReadControls(JsonElement e)
    {
        var controls = new List<KnownControl>();
        if (e.TryGetProperty("controls", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var c in list.EnumerateArray())
                if (c.ValueKind == JsonValueKind.Object && Text(c, "control") is { Length: > 0 } name && Text(c, "does") is { Length: > 0 } does)
                    controls.Add(new KnownControl(name, does));
        return controls;
    }

    public static Verdict ReadVerdict(JsonElement e)
    {
        if (!e.TryGetProperty("complete", out _)) throw new FormatException("complete");
        var missing = Text(e, "missing");
        return new Verdict(Flag(e, "complete"), missing.Length > 0 ? missing : T("Eksik kalan kısım belirtilmedi.", "What is missing was not stated."));
    }

    public static Strategy ReadStrategy(JsonElement e) =>
        Text(e, "strategy") is { Length: > 0 } strategy ? new Strategy(strategy, ReadControls(e)) : throw new FormatException("strategy");

    /// <summary>Extracts the top-level "message" string value from an incomplete streaming JSON tool-call buffer.</summary>
    internal static string PartialMessage(string partialJson)
    {
        int depth = 0;
        for (int i = 0; i < partialJson.Length; i++)
        {
            char c = partialJson[i];
            if (c is '{' or '[') { depth++; continue; }
            if (c is '}' or ']') { depth--; continue; }
            if (c != '"') continue;

            // Read string literal
            int start = ++i;
            var key = new System.Text.StringBuilder();
            bool closed = false;
            for (; i < partialJson.Length; i++)
            {
                char s = partialJson[i];
                if (s == '\\') { i++; if (i < partialJson.Length) key.Append(partialJson[i]); continue; }
                if (s == '"') { closed = true; break; }
                key.Append(s);
            }
            if (!closed) return "";

            if (depth != 1 || key.ToString() != "message") continue;
            int j = i + 1;
            while (j < partialJson.Length && char.IsWhiteSpace(partialJson[j])) j++;
            if (j >= partialJson.Length || partialJson[j] != ':') continue;
            j++;
            while (j < partialJson.Length && char.IsWhiteSpace(partialJson[j])) j++;
            if (j >= partialJson.Length || partialJson[j] != '"') return "";
            return DecodePartialString(partialJson, j + 1);
        }
        return "";
    }

    private static string DecodePartialString(string json, int start)
    {
        var result = new System.Text.StringBuilder();
        for (int i = start; i < json.Length; i++)
        {
            char c = json[i];
            if (c == '"') break;
            if (c != '\\') { result.Append(c); continue; }
            if (++i >= json.Length) break;
            switch (json[i])
            {
                case '"': result.Append('"'); break;
                case '\\': result.Append('\\'); break;
                case '/': result.Append('/'); break;
                case 'n': result.Append('\n'); break;
                case 'r': result.Append('\r'); break;
                case 't': result.Append('\t'); break;
                case 'b': result.Append('\b'); break;
                case 'f': result.Append('\f'); break;
                case 'u':
                    if (i + 4 >= json.Length) return result.ToString();
                    if (ushort.TryParse(json.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
                        result.Append((char)code);
                    i += 4;
                    break;
            }
        }
        return result.ToString();
    }

    /// <summary>Models often move to a list and then scroll without naming the place again.</summary>
    private static void ScrollWhereThePointerWasPut(List<AgentAction> actions)
    {
        for (int i = 1; i < actions.Count; i++)
            if (actions[i] is { Op: "scroll", Id: null, X: 0, Y: 0 } && actions[i - 1].Op is ("move" or "click" or "scroll"))
                actions[i] = actions[i] with { Id = actions[i - 1].Id, X = actions[i - 1].X, Y = actions[i - 1].Y };
    }

    /// <summary>A click without a place must never become a click in the corner of the screen.</summary>
    private static bool LacksTarget(JsonElement a) => Text(a, "op") switch
    {
        "click" or "double_click" or "right_click" or "middle_click" or "move" or "drag" or "closeup" => !IsNumber(a, "id") && !(IsNumber(a, "x") && IsNumber(a, "y")),
        "scroll" or "monitor" => !IsNumber(a, "amount"),
        "sketch" => string.IsNullOrWhiteSpace(Text(a, "text")),
        _ => false
    };

    private static int? TryInt(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) return null;
        if (v.TryGetInt32(out var i)) return i;
        if (v.TryGetDouble(out var d) && double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-6 && d >= int.MinValue && d <= int.MaxValue)
            return (int)Math.Round(d);
        return null;
    }

    private static bool IsNumber(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number;
    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static double Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

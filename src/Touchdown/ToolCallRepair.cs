using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Touchdown;

/// <summary>
/// Safely repairs small structural mistakes in a model tool-call JSON payload without inventing steps
/// and without ever typo-matching to <c>open_url</c>.
/// </summary>
public static class ToolCallRepair
{
    private static readonly HashSet<string> ValidOps =
    [
        "click", "double_click", "right_click", "middle_click", "move", "drag", "sketch",
        "scroll", "type", "key", "open_url", "monitor", "pause",
        "bubble", "arrow", "box", "circle", "clear", "closeup"
    ];

    /// <summary>Never map a typo to this operation; only an exact name is accepted.</summary>
    private static readonly HashSet<string> ExactOnlyOps = ["open_url"];

    private static readonly string[] TopLevelBools = ["next_is_hard", "complete"];
    private static readonly string[] TopLevelNumbers = ["max_wait_seconds"];
    private static readonly string[] ActionNumbers = ["x", "y", "x2", "y2"];
    private static readonly string[] ActionIntegers = ["id", "amount"];
    private static readonly string[] ActionBools = ["risky"];
    private static readonly string[] RegionNumbers = ["x", "y", "width", "height"];

    public static string Repair(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return rawJson;

        string candidate = ExtractOuterJsonObject(rawJson);
        if (candidate.Length == 0) return rawJson;

        JsonObject root;
        try
        {
            if (JsonNode.Parse(candidate) is not JsonObject parsed)
                return rawJson;
            root = parsed;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return rawJson;
        }

        int changes = 0;

        foreach (string key in TopLevelBools)
            changes += FixBool(root, key);
        foreach (string key in TopLevelNumbers)
            changes += FixNumber(root, key, whole: true);

        if (root["wait_region"] is JsonObject region)
        {
            foreach (string key in RegionNumbers)
                changes += FixNumber(region, key, whole: false);
        }

        if (root.TryGetPropertyValue("actions", out var actionsNode))
        {
            if (actionsNode is JsonObject singleAction)
            {
                root.Remove("actions");
                root["actions"] = new JsonArray(singleAction);
                changes++;
            }

            if (root["actions"] is JsonArray actions)
            {
                foreach (var item in actions.OfType<JsonObject>())
                    changes += FixAction(item);
            }
        }

        if (changes == 0)
            return candidate;

        return root.ToJsonString();
    }

    private static string ExtractOuterJsonObject(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            int firstNewline = trimmed.IndexOf('\n');
            if (firstNewline >= 0)
                trimmed = trimmed[(firstNewline + 1)..];
            int closingFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (closingFence >= 0)
                trimmed = trimmed[..closingFence];
            trimmed = trimmed.Trim();
        }

        int start = trimmed.IndexOf('{');
        int end = trimmed.LastIndexOf('}');
        if (start < 0 || end <= start)
            return "";

        return trimmed[start..(end + 1)];
    }

    private static int FixAction(JsonObject action)
    {
        int changes = 0;

        if (action["op"] is JsonValue opVal && opVal.GetValueKind() == JsonValueKind.String)
        {
            string? rawOp = opVal.GetValue<string>();
            if (CorrectedOp(rawOp) is { } fixedOp)
            {
                action["op"] = fixedOp;
                changes++;
            }
        }

        foreach (string key in ActionNumbers)
            changes += FixNumber(action, key, whole: false);
        foreach (string key in ActionIntegers)
            changes += FixNumber(action, key, whole: true);
        foreach (string key in ActionBools)
            changes += FixBool(action, key);

        return changes;
    }

    private static string? CorrectedOp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || ValidOps.Contains(raw)) return null;

        string normalized = NormalizeOpName(raw);
        if (ValidOps.Contains(normalized))
            return normalized;

        if (normalized.Length < 3) return null;

        var candidates = ValidOps
            .Where(op => !ExactOnlyOps.Contains(op))
            .Select(op => (Op: op, Distance: DamerauLevenshtein(normalized, op)))
            .Where(pair => pair.Distance == 1)
            .ToList();

        return candidates.Count == 1 ? candidates[0].Op : null;
    }

    private static string NormalizeOpName(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        bool wasLowerOrDigit = false;
        foreach (char c in raw.Trim())
        {
            if (char.IsUpper(c) && wasLowerOrDigit)
                sb.Append('_');
            sb.Append(c is '-' or ' ' or '.' ? '_' : char.ToLowerInvariant(c));
            wasLowerOrDigit = char.IsLower(c) || char.IsDigit(c);
        }
        return string.Join('_', sb.ToString().Split('_', StringSplitOptions.RemoveEmptyEntries));
    }

    private static int FixBool(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return 0;
        if (node.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return 0;
        if (node.GetValueKind() != JsonValueKind.String) return 0;

        string? text = node.GetValue<string>()?.Trim().ToLowerInvariant();
        if (text == "true")
        {
            obj[key] = true;
            return 1;
        }
        if (text == "false")
        {
            obj[key] = false;
            return 1;
        }
        return 0;
    }

    private static int FixNumber(JsonObject obj, string key, bool whole)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return 0;
        if (node.GetValueKind() != JsonValueKind.String) return 0;

        string? text = node.GetValue<string>()?.Trim();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            return 0;

        if (whole && Math.Abs(value) <= int.MaxValue)
        {
            double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
            if (rounded == value)
            {
                obj[key] = (int)rounded;
                return 1;
            }
        }

        obj[key] = value;
        return 1;
    }

    private static int DamerauLevenshtein(string a, string b)
    {
        int n = a.Length;
        int m = b.Length;
        if (n == 0) return m;
        if (m == 0) return n;

        var d = new int[n + 1, m + 1];
        for (int i = 0; i <= n; i++) d[i, 0] = i;
        for (int j = 0; j <= m; j++) d[0, j] = j;

        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int val = Math.Min(
                    Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + cost);

                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    val = Math.Min(val, d[i - 2, j - 2] + 1);

                d[i, j] = val;
            }
        }
        return d[n, m];
    }
}

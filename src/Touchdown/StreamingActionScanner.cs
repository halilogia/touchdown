using System.Text;
using System.Text.Json;

namespace Touchdown;

/// <summary>
/// Incremental JSON state-machine scanner that emits complete <see cref="AgentAction"/> objects from a streamed
/// root-level <c>"actions": [ {...}, {...} ]</c> tool-call payload the moment each object's closing <c>}</c> arrives.
/// Halts further emission on the first decode error so post-stream index alignment (<c>plan.Actions.Skip(EmittedCount)</c>) stays exact.
/// </summary>
public sealed class StreamingActionScanner
{
    /// <summary>Maximum number of characters buffered for a single streamed action object (2M chars).</summary>
    public const int MaxActionBufferChars = 2 * 1024 * 1024;

    private enum Phase
    {
        ScanningRoot,
        ReadingKey,
        AwaitingActionsColon,
        AwaitingActionsArray,
        InsideActionsArray,
        CapturingActionObject,
        FinishedActionsArray
    }

    private Phase _phase = Phase.ScanningRoot;
    private int _rootBraceDepth;
    private bool _expectingRootKey;
    private bool _inString;
    private bool _escaped;
    private readonly StringBuilder _currentKey = new(16);
    private readonly StringBuilder _actionBuffer = new(256);
    private int _actionBraceDepth;

    /// <summary>Total number of complete <see cref="AgentAction"/> objects emitted since creation or the last <see cref="Reset"/>.</summary>
    public int EmittedCount { get; private set; }

    /// <summary>Resets the scanner to its initial state for reuse.</summary>
    public void Reset()
    {
        _phase = Phase.ScanningRoot;
        _rootBraceDepth = 0;
        _expectingRootKey = false;
        _inString = false;
        _escaped = false;
        _currentKey.Clear();
        _actionBuffer.Clear();
        _actionBraceDepth = 0;
        EmittedCount = 0;
    }

    /// <summary>Feeds the next partial JSON delta string, invoking <paramref name="onActionReady"/> for each newly completed action.</summary>
    public void Feed(string delta, Action<AgentAction> onActionReady)
    {
        if (string.IsNullOrEmpty(delta) || _phase == Phase.FinishedActionsArray)
            return;

        foreach (char ch in delta)
        {
            switch (_phase)
            {
                case Phase.FinishedActionsArray:
                    return;

                case Phase.ScanningRoot:
                    ProcessScanningRoot(ch);
                    break;

                case Phase.ReadingKey:
                    if (_escaped)
                    {
                        if (_currentKey.Length <= 8)
                            _currentKey.Append(ch);
                        _escaped = false;
                    }
                    else if (ch == '\\')
                    {
                        _escaped = true;
                    }
                    else if (ch == '"')
                    {
                        _expectingRootKey = false;
                        _phase = _currentKey.Length == 7 && _currentKey.ToString() == "actions"
                            ? Phase.AwaitingActionsColon
                            : Phase.ScanningRoot;
                    }
                    else if (_currentKey.Length <= 8)
                    {
                        _currentKey.Append(ch);
                    }
                    break;

                case Phase.AwaitingActionsColon:
                    if (char.IsWhiteSpace(ch))
                        continue;
                    if (ch == ':')
                    {
                        _phase = Phase.AwaitingActionsArray;
                    }
                    else
                    {
                        _phase = Phase.ScanningRoot;
                        ProcessScanningRoot(ch);
                    }
                    break;

                case Phase.AwaitingActionsArray:
                    if (char.IsWhiteSpace(ch))
                        continue;
                    if (ch == '[')
                    {
                        _phase = Phase.InsideActionsArray;
                    }
                    else
                    {
                        _expectingRootKey = false;
                        _phase = Phase.ScanningRoot;
                        ProcessScanningRoot(ch);
                    }
                    break;

                case Phase.InsideActionsArray:
                    if (char.IsWhiteSpace(ch) || ch == ',')
                        continue;
                    if (ch == '{')
                    {
                        _actionBuffer.Clear();
                        _actionBuffer.Append('{');
                        _actionBraceDepth = 1;
                        _inString = false;
                        _escaped = false;
                        _phase = Phase.CapturingActionObject;
                    }
                    else
                    {
                        _phase = Phase.FinishedActionsArray;
                    }
                    break;

                case Phase.CapturingActionObject:
                    if (_actionBuffer.Length >= MaxActionBufferChars)
                    {
                        _actionBuffer.Clear();
                        _phase = Phase.FinishedActionsArray;
                        return;
                    }
                    _actionBuffer.Append(ch);
                    if (_inString)
                    {
                        if (_escaped)
                            _escaped = false;
                        else if (ch == '\\')
                            _escaped = true;
                        else if (ch == '"')
                            _inString = false;
                    }
                    else
                    {
                        if (ch == '"')
                        {
                            _inString = true;
                        }
                        else if (ch == '{')
                        {
                            _actionBraceDepth++;
                        }
                        else if (ch == '}')
                        {
                            _actionBraceDepth--;
                            if (_actionBraceDepth == 0)
                            {
                                string rawAction = _actionBuffer.ToString();
                                _actionBuffer.Clear();
                                if (TryDecodeAction(rawAction, out AgentAction? action))
                                {
                                    _phase = Phase.InsideActionsArray;
                                    EmittedCount++;
                                    onActionReady(action!);
                                }
                                else
                                {
                                    _phase = Phase.FinishedActionsArray;
                                    return;
                                }
                            }
                        }
                    }
                    break;
            }
        }
    }

    private void ProcessScanningRoot(char ch)
    {
        if (_inString)
        {
            if (_escaped)
                _escaped = false;
            else if (ch == '\\')
                _escaped = true;
            else if (ch == '"')
                _inString = false;
            return;
        }

        if (ch == '{')
        {
            _rootBraceDepth++;
            if (_rootBraceDepth == 1)
                _expectingRootKey = true;
        }
        else if (ch == '}')
        {
            if (_rootBraceDepth > 0)
                _rootBraceDepth--;
        }
        else if (_rootBraceDepth == 1 && ch == ':')
        {
            _expectingRootKey = false;
        }
        else if (_rootBraceDepth == 1 && ch == ',')
        {
            _expectingRootKey = true;
        }
        else if (ch == '"')
        {
            if (_rootBraceDepth == 1 && _expectingRootKey)
            {
                _currentKey.Clear();
                _escaped = false;
                _phase = Phase.ReadingKey;
            }
            else
            {
                _inString = true;
            }
        }
    }

    private static bool TryDecodeAction(string rawJson, out AgentAction? action)
    {
        action = null;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var a = doc.RootElement;
            if (a.ValueKind != JsonValueKind.Object) return false;

            var op = Text(a, "op");
            if (op.Length == 0 || LacksTarget(a, op)) return false;

            action = new AgentAction(
                op,
                Number(a, "x"),
                Number(a, "y"),
                Number(a, "x2"),
                Number(a, "y2"),
                TryInt(a, "id"),
                Text(a, "text"),
                (int)Number(a, "amount"),
                Flag(a, "risky"),
                Text(a, "why"),
                Text(a, "color"));
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool LacksTarget(JsonElement a, string op) => op switch
    {
        "click" or "double_click" or "right_click" or "middle_click" or "move" or "drag" => !IsNumber(a, "id") && !(IsNumber(a, "x") && IsNumber(a, "y")),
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

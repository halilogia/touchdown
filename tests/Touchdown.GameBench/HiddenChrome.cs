using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Touchdown.GameBench;

/// <summary>A Chrome without a window and with its own empty profile, driven over the DevTools protocol. It never touches the user's mouse, keyboard or browser.</summary>
internal sealed class HiddenChrome : IAsyncDisposable
{
    public const int Width = 1280, Height = 800;
    private const string Program = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
    private static readonly TimeSpan StartTime = TimeSpan.FromSeconds(20), AnswerTime = TimeSpan.FromSeconds(20);

    private readonly Process _process;
    private readonly string _profile;
    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _open = new();
    private int _lastId;

    private HiddenChrome(Process process, string profile) => (_process, _profile) = (process, profile);

    public static async Task<HiddenChrome> OpenAsync(string address)
    {
        var profile = Directory.CreateTempSubdirectory("touchdown-bench-").FullName;
        var start = new ProcessStartInfo(Program) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in new[] { "--headless=new", "--remote-debugging-port=0", $"--user-data-dir={profile}", $"--window-size={Width},{Height}", "--no-first-run", "--no-default-browser-check", "--hide-scrollbars", "--mute-audio", "about:blank" })
            start.ArgumentList.Add(argument);
        var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var chrome = new HiddenChrome(process, profile);
        try
        {
            await chrome.ConnectAsync();
            await chrome.SendAsync("Emulation.setDeviceMetricsOverride", new() { ["width"] = Width, ["height"] = Height, ["deviceScaleFactor"] = 1, ["mobile"] = false });
            await chrome.SendAsync("Page.navigate", new() { ["url"] = address });
            return chrome;
        }
        catch { await chrome.DisposeAsync(); throw; }
    }

    private async Task ConnectAsync()
    {
        var portFile = Path.Combine(_profile, "DevToolsActivePort");
        using var http = new HttpClient();
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var port = (await File.ReadAllLinesAsync(portFile))[0];
                using var pages = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/json"));
                var page = pages.RootElement.EnumerateArray().First(p => p.GetProperty("type").GetString() == "page");
                await _socket.ConnectAsync(new Uri(page.GetProperty("webSocketDebuggerUrl").GetString()!), CancellationToken.None);
                _ = Task.Run(ReceiveAsync);
                return;
            }
            catch (Exception e) when (e is IOException or HttpRequestException or InvalidOperationException or IndexOutOfRangeException && clock.Elapsed < StartTime) { await Task.Delay(100); }
        }
    }

    public async Task<JsonElement> SendAsync(string method, JsonObject? parameters = null)
    {
        int id = Interlocked.Increment(ref _lastId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _open[id] = answer;
        var message = JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters ?? [] });
        await _sending.WaitAsync();
        try { await _socket.SendAsync(message, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sending.Release(); }
        return await answer.Task.WaitAsync(AnswerTime);
    }

    /// <summary>Runs a script of the harness in the page. Only for starting a game and reading its result, never for the player.</summary>
    public async Task<JsonElement> ReadAsync(string script)
    {
        var result = await SendAsync("Runtime.evaluate", new() { ["expression"] = script, ["returnByValue"] = true });
        if (result.TryGetProperty("exceptionDetails", out var error)) throw new InvalidOperationException(error.GetRawText());
        return result.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
    }

    public async Task<byte[]> PictureAsync(int quality)
    {
        var result = await SendAsync("Page.captureScreenshot", new() { ["format"] = "jpeg", ["quality"] = quality });
        return result.GetProperty("data").GetBytesFromBase64();
    }

    private async Task ReceiveAsync()
    {
        var part = new byte[1 << 16];
        using var whole = new MemoryStream();
        try
        {
            while (true)
            {
                var got = await _socket.ReceiveAsync(part, CancellationToken.None);
                if (got.MessageType == WebSocketMessageType.Close) break;
                whole.Write(part, 0, got.Count);
                if (!got.EndOfMessage) continue;
                using var message = JsonDocument.Parse(whole.GetBuffer().AsMemory(0, (int)whole.Length));
                var root = message.RootElement;
                if (root.TryGetProperty("id", out var id) && _open.TryRemove(id.GetInt32(), out var waiting))
                {
                    if (root.TryGetProperty("result", out var result)) waiting.TrySetResult(result.Clone());
                    else waiting.TrySetException(new InvalidOperationException(root.GetRawText()));
                }
                whole.SetLength(0);
            }
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or OperationCanceledException) { }
        foreach (var waiting in _open.Values) waiting.TrySetException(new IOException("Chrome was closed"));
    }

    public async ValueTask DisposeAsync()
    {
        _socket.Dispose();
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
        _process.Dispose();
        for (int attempt = 0; attempt < 50; attempt++)
        {
            try { Directory.Delete(_profile, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(200); }
        }
    }
}

namespace Touchdown.GameBench;

/// <summary>Writes every raw answer of the model service to a file, so an unreadable one can be looked at later.</summary>
internal sealed class ReplyLog(string file) : DelegatingHandler(new HttpClientHandler())
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var response = await base.SendAsync(request, ct);
        await response.Content.LoadIntoBufferAsync(ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        await File.AppendAllTextAsync(file, $"{(int)response.StatusCode} {body.ReplaceLineEndings(" ").Trim()}\n", CancellationToken.None);
        return response;
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Touchdown.ChatGPT;

/// <summary>Stored tokens for one ChatGPT plan sign-in.</summary>
public sealed record ChatGPTTokens(
    string ClientId,
    string Subject,
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresAt,
    string? Email = null,
    string? AccountId = null,
    DateTimeOffset? EarliestRefreshAt = null,
    string? HostId = null)
{
    public string AccountLabel =>
        !string.IsNullOrWhiteSpace(Email) ? Email
        : !string.IsNullOrWhiteSpace(AccountId) ? AccountId
        : !string.IsNullOrWhiteSpace(Subject) ? Subject
        : "ChatGPT";

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(Subject)
        && !string.IsNullOrWhiteSpace(AccessToken)
        && !string.IsNullOrWhiteSpace(RefreshToken);

    /// <summary>Never leaks tokens into logs or exception messages.</summary>
    public override string ToString() => "ChatGPT tokens";
}

/// <summary>DPAPI-encrypted store for <see cref="ChatGPTTokens"/>, written atomically.</summary>
public sealed class ChatGPTTokenStore
{
    public static string DefaultPath => Path.Combine(KeyStore.Folder, "chatgpt_auth.bin");

    public string FilePath { get; }

    public ChatGPTTokenStore() : this(DefaultPath) { }

    public ChatGPTTokenStore(string filePath)
    {
        FilePath = filePath;
    }

    public ChatGPTTokens? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            byte[] encrypted = File.ReadAllBytes(FilePath);
            byte[] plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            var tokens = JsonSerializer.Deserialize<ChatGPTTokens>(Encoding.UTF8.GetString(plain));
            return tokens is { IsValid: true } ? tokens : null;
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(ChatGPTTokens tokens)
    {
        string? directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(tokens));
            byte[] encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }

    public void Delete()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Manages the signed-in ChatGPT session: browser sign-in, DPAPI persistence, proactive token refresh
/// within 2 minutes of expiry, single-flight refresh locking, and sign-out.
/// </summary>
public sealed class ChatGPTSession
{
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MinimumUsableLifetime = TimeSpan.FromSeconds(5);

    private readonly ChatGPTTokenStore _store;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<Uri, Task<bool>>? _openBrowser;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly object _stateLock = new();
    private ChatGPTTokens? _current;

    public ChatGPTSession(
        ChatGPTTokenStore? store = null,
        HttpClient? http = null,
        Func<DateTimeOffset>? clock = null,
        Func<Uri, Task<bool>>? openBrowser = null)
    {
        _store = store ?? new ChatGPTTokenStore();
        _http = http ?? CreateDefaultHttpClient();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _openBrowser = openBrowser;
        _current = _store.Load();
    }

    public event Action? Changed;

    public bool IsSignedIn
    {
        get { lock (_stateLock) return _current is { IsValid: true }; }
    }

    public string? AccountLabel
    {
        get { lock (_stateLock) return _current?.AccountLabel; }
    }

    public string? AccountId
    {
        get { lock (_stateLock) return _current?.AccountId; }
    }

    public async Task SignInAsync(CancellationToken ct = default)
    {
        ChatGPTTokens? previous;
        lock (_stateLock) previous = _current;
        var registration = previous is null ? null : new ChatGPTRegistration(previous.ClientId, previous.Subject, previous.Email);
        var tokens = await ChatGPTOAuth.SignInAsync(
            _http,
            registration: registration,
            hostId: previous?.HostId,
            openBrowser: _openBrowser,
            clock: _clock,
            ct: ct).ConfigureAwait(false);

        lock (_stateLock)
        {
            _store.Save(tokens);
            _current = tokens;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Returns an access token valid for at least <see cref="RefreshMargin"/> (2 minutes),
    /// refreshing automatically under a single-flight lock when close to expiry.
    /// </summary>
    public async Task<string> GetValidAccessTokenAsync(CancellationToken ct = default)
    {
        ChatGPTTokens snapshot;
        lock (_stateLock)
            snapshot = _current ?? throw new ChatGPTAuthException(ChatGPTAuthProblem.SignInNeeded);

        var now = _clock();
        var remaining = snapshot.ExpiresAt - now;
        if (remaining > RefreshMargin) return snapshot.AccessToken;
        if (remaining > MinimumUsableLifetime && snapshot.EarliestRefreshAt > now) return snapshot.AccessToken;

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
                snapshot = _current ?? throw new ChatGPTAuthException(ChatGPTAuthProblem.SignInNeeded);

            now = _clock();
            remaining = snapshot.ExpiresAt - now;
            if (remaining > RefreshMargin) return snapshot.AccessToken;
            bool stillUsable = remaining > MinimumUsableLifetime;
            if (stillUsable && snapshot.EarliestRefreshAt > now) return snapshot.AccessToken;

            try
            {
                return (await RefreshLockedAsync(snapshot, ct).ConfigureAwait(false)).AccessToken;
            }
            catch (Exception ex) when (stillUsable && !ct.IsCancellationRequested && ex is not ChatGPTAuthException { EndsSignIn: true })
            {
                return snapshot.AccessToken;
            }
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>Forces a token refresh under the single-flight lock.</summary>
    public Task<string> ForceRefreshAsync(CancellationToken ct = default) =>
        ForceRefreshAsync(rejectedAccessToken: null, ct);

    /// <summary>
    /// Refreshes the token unless another caller already replaced <paramref name="rejectedAccessToken"/>.
    /// </summary>
    internal async Task<string> ForceRefreshAsync(string? rejectedAccessToken, CancellationToken ct = default)
    {
        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ChatGPTTokens snapshot;
            lock (_stateLock)
                snapshot = _current ?? throw new ChatGPTAuthException(ChatGPTAuthProblem.SignInNeeded);

            if (rejectedAccessToken is not null && snapshot.AccessToken != rejectedAccessToken)
                return snapshot.AccessToken;

            return (await RefreshLockedAsync(snapshot, ct).ConfigureAwait(false)).AccessToken;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public void SignOut()
    {
        lock (_stateLock)
        {
            _current = null;
            _store.Delete();
        }
        Changed?.Invoke();
    }

    private async Task<ChatGPTTokens> RefreshLockedAsync(ChatGPTTokens old, CancellationToken ct)
    {
        ChatGPTOAuth.TokenReply reply;
        try
        {
            reply = await ChatGPTOAuth.RefreshTokensAsync(old.RefreshToken, old.ClientId, _http, ct).ConfigureAwait(false);
        }
        catch (ChatGPTAuthException ex) when (ex.EndsSignIn)
        {
            ClearIfSame(old);
            throw new ChatGPTAuthException(ChatGPTAuthProblem.SignInNeeded, code: ex.Code, status: ex.Status, reason: ex.Reason);
        }

        var idClaims = reply.IdToken is not null ? ChatGPTOAuth.ReadJwtClaims(reply.IdToken) : null;
        var accessClaims = ChatGPTOAuth.ReadJwtClaims(reply.AccessToken);
        bool sameSubject = idClaims?.Subject is null || idClaims.Subject == old.Subject;
        bool planAllowed = reply.Scopes?.Contains(ChatGPTOAuth.PlanScope) != false;

        if (!sameSubject || !planAllowed)
        {
            await ChatGPTOAuth.RevokeAsync(reply.RefreshToken ?? reply.AccessToken, old.ClientId, _http).ConfigureAwait(false);
            ClearIfSame(old);
            throw new ChatGPTAuthException(planAllowed ? ChatGPTAuthProblem.SignInNeeded : ChatGPTAuthProblem.NotAllowed);
        }

        var fresh = old with
        {
            AccessToken = reply.AccessToken,
            RefreshToken = reply.RefreshToken ?? old.RefreshToken,
            ExpiresAt = _clock() + reply.ExpiresIn,
            Email = idClaims?.Email ?? accessClaims?.Email ?? old.Email,
            AccountId = accessClaims?.AccountId ?? idClaims?.AccountId ?? old.AccountId,
            EarliestRefreshAt = reply.EarliestRefreshAt
        };

        bool replaced = false;
        lock (_stateLock)
        {
            if (_current?.RefreshToken == old.RefreshToken)
            {
                _store.Save(fresh);
                _current = fresh;
                replaced = true;
            }
        }
        if (replaced)
        {
            Changed?.Invoke();
            return fresh;
        }

        await ChatGPTOAuth.RevokeAsync(reply.RefreshToken ?? reply.AccessToken, old.ClientId, _http).ConfigureAwait(false);
        lock (_stateLock)
        {
            if (_current is { IsValid: true } latest) return latest;
        }
        throw new ChatGPTAuthException(ChatGPTAuthProblem.SignInNeeded);
    }

    private void ClearIfSame(ChatGPTTokens expected)
    {
        bool cleared = false;
        lock (_stateLock)
        {
            if (_current?.RefreshToken == expected.RefreshToken)
            {
                _current = null;
                _store.Delete();
                cleared = true;
            }
        }
        if (cleared) Changed?.Invoke();
    }

    private static HttpClient CreateDefaultHttpClient() =>
        new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
}

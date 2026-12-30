using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Touchdown.ChatGPT;

public enum ChatGPTAuthProblem
{
    SignInNeeded,
    LimitReached,
    NotAllowed,
    Cancelled,
    Failed
}

/// <summary>A ChatGPT sign-in or plan authorization error with a clear bilingual user message.</summary>
public sealed class ChatGPTAuthException : Exception
{
    public ChatGPTAuthException(ChatGPTAuthProblem problem, string? message = null, string? code = null, int status = 0, string? reason = null)
        : base(message ?? DefaultMessage(problem, code, status))
    {
        Problem = problem;
        Code = code;
        Status = status;
        Reason = reason;
    }

    public ChatGPTAuthProblem Problem { get; }
    public string? Code { get; }
    public int Status { get; }
    public string? Reason { get; }

    /// <summary>True when the refresh token is used up or revoked and only a fresh sign-in can recover.</summary>
    public bool EndsSignIn => Code is "invalid_grant" or "invalid_refresh_token" or "token_expired"
        or "refresh_token_expired" or "refresh_token_invalidated" or "refresh_token_reused"
        or "subscription_sharing_invalid_user";

    public ModelException ToModelException(string details = "") => new(Message, details);

    internal static string DefaultMessage(ChatGPTAuthProblem problem, string? code = null, int status = 0) => problem switch
    {
        ChatGPTAuthProblem.SignInNeeded => T(
            "ChatGPT oturumu gerekli. Ayarlardan yeniden giriş yap.",
            "ChatGPT sign-in is required. Sign in again in settings."),
        ChatGPTAuthProblem.LimitReached => T(
            "ChatGPT plan kullanım sınırına ulaşıldı.",
            "Your ChatGPT plan usage limit was reached."),
        ChatGPTAuthProblem.NotAllowed => T(
            "Bu ChatGPT hesabı planını bu uygulamada kullanmaya izin vermiyor. Plus veya Pro planı gerekebilir.",
            "This ChatGPT account does not allow using its plan in this app. ChatGPT Plus or Pro may be required."),
        ChatGPTAuthProblem.Cancelled => T(
            "ChatGPT girişi iptal edildi.",
            "ChatGPT sign-in was cancelled."),
        _ when code == "invalid_grant" => T(
            "ChatGPT girişi kabul etmedi. Plus veya Pro planı gerekir; planın varsa yeniden dene.",
            "ChatGPT did not accept the sign-in. It needs ChatGPT Plus or Pro. If you have one, try again."),
        _ when !string.IsNullOrEmpty(code) => T(
            $"ChatGPT girişi tamamlanamadı ({code}). Yeniden dene.",
            $"ChatGPT could not finish sign-in ({code}). Try again."),
        _ when status > 0 => T(
            $"ChatGPT girişi tamamlanamadı (HTTP {status}). Yeniden dene.",
            $"ChatGPT could not finish sign-in (HTTP {status}). Try again."),
        _ => T(
            "ChatGPT girişi başarısız oldu. Yeniden dene.",
            "ChatGPT sign-in failed. Try again.")
    };
}

/// <summary>Saved registration binding Touchdown's client ID to one ChatGPT account/workspace.</summary>
public sealed record ChatGPTRegistration(string ClientId, string? Subject = null, string? Email = null);

/// <summary>Random PKCE and state values generated for one OAuth sign-in attempt.</summary>
public sealed record PkceParameters(string Verifier, string Challenge, string State);

/// <summary>Decoded JWT payload claims read locally without external JWT libraries.</summary>
public sealed record JwtClaims(
    string? Subject,
    string? Email,
    string? AccountId,
    string? PlanType,
    DateTimeOffset? ExpiresAt,
    string? Issuer,
    string? Nonce,
    IReadOnlyList<string> Audiences,
    string? AuthorizedParty)
{
    public string? AccountLabel =>
        !string.IsNullOrWhiteSpace(Email) ? Email
        : !string.IsNullOrWhiteSpace(AccountId) ? AccountId
        : !string.IsNullOrWhiteSpace(Subject) ? Subject
        : null;
}

/// <summary>
/// OpenAI's Sign in with ChatGPT OAuth 2.0 + PKCE flow for open-source apps
/// (<c>developers.openai.com/siwc/token-sharing-open-source</c>, verified from <c>kenveroworks/benson</c>).
/// </summary>
public static partial class ChatGPTOAuth
{
    public const string Issuer = "https://auth.openai.com";
    public const string AuthorizeUrl = "https://auth.openai.com/api/accounts/authorize";
    public const string TokenUrl = "https://auth.openai.com/api/accounts/oauth/token";
    public const string RevokeUrl = "https://auth.openai.com/api/accounts/oauth/revoke";
    public const string SigningKeysUrl = "https://auth.openai.com/.well-known/jwks.json";
    public const string UsageUrl = "https://chatgpt.com/settings/usage";
    public const string Resource = "https://api.openai.com/v1";
    public const string CallbackPath = "/auth/callback";
    /// <summary>Requests a new dynamic client registration on first sign-in. Never saved or used at the token endpoint.</summary>
    public const string NewRegistrationClientId = "dynamic_agent_client";
    public const string AppName = "Touchdown";
    /// <summary>Without this scope the user is signed in but their ChatGPT plan cannot be used.</summary>
    public const string PlanScope = "chatgpt.tokens.use.direct";
    public static readonly string[] Scopes = ["openid", "profile", "email", "offline_access", "resource.invoke", PlanScope];
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    private const int MaxReplyBytes = 1024 * 1024;
    private const double ClockToleranceSeconds = 60;

    public enum CallbackKind
    {
        Code,
        Denied,
        Foreign,
        NotFound
    }

    public sealed record CallbackGrant(string Code, string? ClientId);

    public sealed record SignInAttempt(PkceParameters Pkce, string Nonce)
    {
        public static SignInAttempt Create() => new(MakePkce(), RandomText(32));
    }

    public sealed record TokenReply(
        string AccessToken,
        string? RefreshToken,
        string? IdToken,
        TimeSpan ExpiresIn,
        IReadOnlySet<string>? Scopes,
        DateTimeOffset? EarliestRefreshAt)
    {
        public override string ToString() => "ChatGPT tokens";
    }

    public sealed record SigningKey(string Id, byte[] Modulus, byte[] Exponent)
    {
        internal bool VerifySignature(byte[] data, byte[] signature)
        {
            try
            {
                using var rsa = RSA.Create();
                rsa.ImportParameters(new RSAParameters { Modulus = TrimLeadingZeros(Modulus), Exponent = TrimLeadingZeros(Exponent) });
                return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        private static byte[] TrimLeadingZeros(byte[] bytes) => [.. bytes.SkipWhile(static b => b == 0)];
    }

    // ---------------- PKCE & Authorize URL ----------------

    public static PkceParameters MakePkce()
    {
        string verifier = RandomText(32);
        return new PkceParameters(verifier, CodeChallenge(verifier), RandomText(16));
    }

    /// <summary>PKCE S256: base64url (no padding) of SHA-256(ASCII/UTF-8 verifier).</summary>
    public static string CodeChallenge(string verifier) => Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));

    internal static string RandomText(int byteCount) => Base64Url(RandomNumberGenerator.GetBytes(byteCount));

    internal static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    internal static byte[]? FromBase64Url(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        string padded = text.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight((padded.Length + 3) / 4 * 4, '=');
        try { return Convert.FromBase64String(padded); }
        catch (FormatException) { return null; }
    }

    /// <summary>OpenAI accepts any ephemeral port, but only <c>127.0.0.1</c> (not <c>localhost</c>).</summary>
    public static string CallbackUrl(int port) => $"http://127.0.0.1:{port}{CallbackPath}";

    public static Uri AuthorizationUrl(string callbackUrl, SignInAttempt attempt, ChatGPTRegistration? registration, string hostId)
    {
        List<(string Name, string Value)> items =
        [
            ("client_id", registration?.ClientId ?? NewRegistrationClientId),
            ("response_type", "code"),
            ("redirect_uri", callbackUrl),
            ("scope", string.Join(' ', Scopes)),
            ("resource", Resource),
            ("state", attempt.Pkce.State),
            ("nonce", attempt.Nonce),
            ("code_challenge", attempt.Pkce.Challenge),
            ("code_challenge_method", "S256"),
            ("ext_agent_host_id", hostId)
        ];
        if (registration is null)
            items.Add(("agent_name_hint", AppName));
        else if (!string.IsNullOrWhiteSpace(registration.Email))
            items.Add(("login_hint", registration.Email));
        return new Uri($"{AuthorizeUrl}?{FormEncoded(items)}");
    }

    internal static string FormEncoded(IEnumerable<(string Name, string Value)> items) =>
        string.Join('&', items.Select(static item => $"{item.Name}={Uri.EscapeDataString(item.Value)}"));

    // ---------------- Callback parsing & loopback listener ----------------

    public static (CallbackKind Kind, CallbackGrant? Grant) ReadCallback(string target, string expectedState)
    {
        int mark = target.IndexOf('?');
        string path = mark < 0 ? target : target[..mark];
        if (path != CallbackPath) return (CallbackKind.NotFound, null);
        string query = mark < 0 ? string.Empty : target[(mark + 1)..].Split('#')[0];
        var parts = query.Split('&').Select(static p => p.Split('=', 2)).Where(static p => p.Length == 2).ToList();
        string? Value(string name) =>
            parts.Where(p => p[0] == name).ToList() is [var only] && only[1].Length > 0
                ? Uri.UnescapeDataString(only[1])
                : null;

        if (Value("code") is null && Value("error") is null) return (CallbackKind.NotFound, null);
        if (Value("state") != expectedState) return (CallbackKind.Foreign, null);
        if (Value("iss") is { } sender && sender != Issuer) return (CallbackKind.Foreign, null);
        if (Value("code") is not { } code) return (CallbackKind.Denied, null);
        string? issuedClientId = Value("client_id") is { } id && IsIssuedClientId(id) ? id : null;
        return (CallbackKind.Code, new CallbackGrant(code, issuedClientId));
    }

    internal static string CallbackHtml(CallbackKind kind)
    {
        var (title, bodyTr, bodyEn) = kind switch
        {
            CallbackKind.Code => (
                "Touchdown",
                "Giriş tamamlandı. Touchdown'a dönebilirsin.",
                "Sign-in complete. You can return to Touchdown."),
            CallbackKind.Denied => (
                "Touchdown",
                "Giriş iptal edildi. Bu sekmeyi kapatabilirsin.",
                "Sign-in was cancelled. You can close this tab."),
            CallbackKind.Foreign => (
                "Touchdown",
                "Bu bağlantı Touchdown'ın başlattığı girişe ait değil.",
                "This link is not from the sign-in Touchdown started."),
            _ => (
                "Touchdown",
                "Sayfa bulunamadı.",
                "Not found.")
        };
        return $"<!doctype html><html><head><meta charset=\"utf-8\"><title>{title}</title></head>" +
               $"<body style=\"font:15px system-ui,sans-serif;margin:3em;color:#111\"><h2>{title}</h2>" +
               $"<p>{bodyTr}</p><p style=\"color:#555\">{bodyEn}</p></body></html>";
    }

    public static bool OpenInDefaultBrowser(Uri url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static (HttpListener Listener, int Port) StartLoopbackListener()
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int port = PickFreeLoopbackPort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                return (listener, port);
            }
            catch (HttpListenerException)
            {
                listener.Close();
            }
        }
        throw new ChatGPTAuthException(
            ChatGPTAuthProblem.Failed,
            T("Bu bilgisayarda giriş bağlantısı başlatılamadı. Yeniden dene.",
              "Could not start the local sign-in callback on this computer. Try again."));
    }

    private static int PickFreeLoopbackPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static async Task<(CallbackGrant Grant, string CallbackUrl)> AuthorizeViaBrowserAsync(
        SignInAttempt attempt,
        ChatGPTRegistration? registration,
        string hostId,
        Func<Uri, Task<bool>> openBrowser,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var (listener, port) = StartLoopbackListener();
        using var _ = listener;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(timeout);
        using var closeRegistration = stop.Token.Register(() =>
        {
            try { listener.Stop(); }
            catch (ObjectDisposedException) { }
        });

        string callbackUrl = CallbackUrl(port);
        if (!await openBrowser(AuthorizationUrl(callbackUrl, attempt, registration, hostId)).ConfigureAwait(false))
        {
            throw new ChatGPTAuthException(
                ChatGPTAuthProblem.Failed,
                T("Tarayıcı açılamadı.", "Could not open your browser."));
        }

        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                if (ct.IsCancellationRequested) throw new ChatGPTAuthException(ChatGPTAuthProblem.Cancelled);
                throw new ChatGPTAuthException(
                    ChatGPTAuthProblem.Failed,
                    T("Giriş zaman aşımına uğradı. Yeniden dene.", "Sign-in timed out. Try again."));
            }

            var target = context.Request.RawUrl ?? "/";
            var (kind, grant) = ReadCallback(target, attempt.Pkce.State);
            await WriteCallbackResponseAsync(context.Response, kind).ConfigureAwait(false);

            if (kind == CallbackKind.Code && grant is not null)
                return (grant, callbackUrl);
            if (kind == CallbackKind.Denied)
                throw new ChatGPTAuthException(ChatGPTAuthProblem.Cancelled);
        }
    }

    private static async Task WriteCallbackResponseAsync(HttpListenerResponse response, CallbackKind kind)
    {
        try
        {
            byte[] html = Encoding.UTF8.GetBytes(CallbackHtml(kind));
            response.StatusCode = kind switch
            {
                CallbackKind.Foreign => 400,
                CallbackKind.NotFound => 404,
                _ => 200
            };
            response.ContentType = "text/html; charset=utf-8";
            response.ContentLength64 = html.Length;
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            await response.OutputStream.WriteAsync(html).ConfigureAwait(false);
            response.OutputStream.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException) { }
    }

    // ---------------- Token requests & error mapping ----------------

    public static HttpRequestMessage BuildExchangeRequest(CallbackGrant grant, string clientId, string verifier, string callbackUrl) =>
        BuildFormPost(TokenUrl,
        [
            ("grant_type", "authorization_code"),
            ("client_id", clientId),
            ("code", grant.Code),
            ("code_verifier", verifier),
            ("redirect_uri", callbackUrl),
            ("resource", Resource)
        ]);

    public static HttpRequestMessage BuildRefreshRequest(string refreshToken, string clientId) =>
        BuildFormPost(TokenUrl,
        [
            ("grant_type", "refresh_token"),
            ("client_id", clientId),
            ("refresh_token", refreshToken),
            ("resource", Resource)
        ]);

    public static HttpRequestMessage BuildRevokeRequest(string token, string clientId) =>
        BuildFormPost(RevokeUrl,
        [
            ("token", token),
            ("token_type_hint", "refresh_token"),
            ("client_id", clientId)
        ]);

    private static HttpRequestMessage BuildFormPost(string url, IReadOnlyList<(string Name, string Value)> items)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(FormEncoded(items), Encoding.UTF8, new MediaTypeHeaderValue("application/x-www-form-urlencoded"))
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    public static async Task<TokenReply> ExchangeCodeAsync(
        CallbackGrant grant, string clientId, string verifier, string callbackUrl, HttpClient http, CancellationToken ct = default)
    {
        using var request = BuildExchangeRequest(grant, clientId, verifier, callbackUrl);
        return await SendTokenRequestAsync(request, http, ct).ConfigureAwait(false);
    }

    public static async Task<TokenReply> RefreshTokensAsync(
        string refreshToken, string clientId, HttpClient http, CancellationToken ct = default)
    {
        using var request = BuildRefreshRequest(refreshToken, clientId);
        return await SendTokenRequestAsync(request, http, ct).ConfigureAwait(false);
    }

    internal static async Task<bool> RevokeAsync(string token, string clientId, HttpClient http)
    {
        try
        {
            using var request = BuildRevokeRequest(token, clientId);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return false;
        }
    }

    private static async Task<TokenReply> SendTokenRequestAsync(HttpRequestMessage request, HttpClient http, CancellationToken ct)
    {
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        string body = await ReadBoundedAsync(response.Content, MaxReplyBytes, ct).ConfigureAwait(false);
        return ParseTokenReply((int)response.StatusCode, body);
    }

    public static TokenReply ParseTokenReply(int status, string body)
    {
        var root = ParseObject(body);
        if (status is < 200 or >= 300)
        {
            string? code = CleanCode(GetString(root, "error"))
                ?? CleanCode(GetString(GetObject(root, "error"), "code"))
                ?? ExtractPlanErrorCode(body);
            string? reason = CleanCode(GetString(root, "error_reason"));
            throw MapError(status, code, reason);
        }

        string? accessToken = NonEmptyString(root, "access_token");
        string tokenType = NonEmptyString(root, "token_type") ?? "bearer";
        double? expiresIn = GetNumber(root, "expires_in");
        if (accessToken is null || !tokenType.Equals("bearer", StringComparison.OrdinalIgnoreCase)
            || expiresIn is null or <= 0 || expiresIn > TimeSpan.FromDays(3650).TotalSeconds)
        {
            throw new ChatGPTAuthException(
                ChatGPTAuthProblem.Failed,
                T("ChatGPT beklenmeyen bir yanıt gönderdi. Yeniden dene.", "ChatGPT sent an unexpected reply. Try again."));
        }

        var scopeText = NonEmptyString(root, "scope");
        var scopes = scopeText is null
            ? null
            : scopeText.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return new TokenReply(
            accessToken,
            NonEmptyString(root, "refresh_token"),
            NonEmptyString(root, "id_token"),
            TimeSpan.FromSeconds(expiresIn.Value),
            scopes,
            ParseDate(GetProperty(root, "earliest_refresh_at")));
    }

    /// <summary>True for <c>subscription_sharing_*</c> and <c>chatpass_*</c> error codes defined by OpenAI.</summary>
    public static bool IsPlanErrorCode(string? code) =>
        code is not null && (code.StartsWith("subscription_sharing_", StringComparison.Ordinal) || code.StartsWith("chatpass_", StringComparison.Ordinal));

    /// <summary>True for temporary lookup errors where waiting and retrying can succeed.</summary>
    public static bool IsTransientPlanError(string? codeOrBody)
    {
        var code = IsPlanErrorCode(codeOrBody) ? codeOrBody : ExtractPlanErrorCode(codeOrBody);
        return code is "subscription_sharing_usage_unavailable" or "subscription_sharing_user_unavailable";
    }

    public static string? ExtractPlanErrorCode(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var match = PlanCodePattern().Match(text);
        return match.Success ? match.Value : null;
    }

    public static ChatGPTAuthException MapError(int status, string? codeOrBody, string? reason = null)
    {
        string? planCode = ExtractPlanErrorCode(codeOrBody);
        string? code = planCode ?? CleanCode(codeOrBody);

        return code switch
        {
            "subscription_sharing_usage_limit_exceeded"
                or "subscription_sharing_workplace_individual_usage_limit_exceeded" =>
                new ChatGPTAuthException(ChatGPTAuthProblem.LimitReached, code: code, status: status, reason: reason),
            "subscription_sharing_user_not_eligible"
                or "chatpass_v2_scope_not_authorized"
                or "chatpass_v2_invalid_authorization_context" =>
                new ChatGPTAuthException(ChatGPTAuthProblem.NotAllowed, code: code, status: status, reason: reason),
            "subscription_sharing_invalid_user" =>
                new ChatGPTAuthException(ChatGPTAuthProblem.SignInNeeded, code: code, status: status, reason: reason),
            "subscription_sharing_usage_unavailable"
                or "subscription_sharing_user_unavailable" =>
                new ChatGPTAuthException(
                    ChatGPTAuthProblem.Failed,
                    T("ChatGPT plan durumu şu an kontrol edilemedi. Biraz sonra yeniden dene.",
                      "ChatGPT could not check your plan right now. Try again shortly."),
                    code: code, status: status, reason: reason),
            _ when IsPlanErrorCode(code) =>
                new ChatGPTAuthException(
                    ChatGPTAuthProblem.Failed,
                    T($"ChatGPT plan hatası ({code}).", $"ChatGPT plan error ({code})."),
                    code: code, status: status, reason: reason),
            _ when status == 401 =>
                new ChatGPTAuthException(ChatGPTAuthProblem.SignInNeeded, code: code, status: status, reason: reason),
            _ when status == 403 =>
                new ChatGPTAuthException(ChatGPTAuthProblem.NotAllowed, code: code, status: status, reason: reason),
            _ when status == 429 =>
                new ChatGPTAuthException(ChatGPTAuthProblem.LimitReached, code: code, status: status, reason: reason),
            _ =>
                new ChatGPTAuthException(ChatGPTAuthProblem.Failed, code: code, status: status, reason: reason)
        };
    }

    // ---------------- Lightweight JWT payload reader & JWKS verification ----------------

    public static JwtClaims? ReadJwtClaims(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return null;
        string[] parts = jwt.Split('.');
        if (parts.Length != 3) return null;
        byte[]? payloadBytes = FromBase64Url(parts[1]);
        if (payloadBytes is null) return null;
        var claims = ParseObject(Encoding.UTF8.GetString(payloadBytes));
        if (claims is null) return null;

        var authClaim = GetObject(claims, "https://api.openai.com/auth");
        var audiences = new List<string>();
        if (GetProperty(claims, "aud") is { } aud)
        {
            if (aud.ValueKind == JsonValueKind.String && aud.GetString() is { } single)
                audiences.Add(single);
            else if (aud.ValueKind == JsonValueKind.Array)
                foreach (var entry in aud.EnumerateArray())
                    if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { } item)
                        audiences.Add(item);
        }

        return new JwtClaims(
            Subject: NonEmptyString(claims, "sub"),
            Email: NonEmptyString(claims, "email"),
            AccountId: NonEmptyString(authClaim, "chatgpt_account_id") ?? NonEmptyString(claims, "account_id"),
            PlanType: NonEmptyString(authClaim, "chatgpt_plan_type"),
            ExpiresAt: ParseDate(GetProperty(claims, "exp")),
            Issuer: NonEmptyString(claims, "iss"),
            Nonce: NonEmptyString(claims, "nonce"),
            Audiences: audiences,
            AuthorizedParty: NonEmptyString(claims, "azp"));
    }

    public static IReadOnlyList<SigningKey> ParseSigningKeys(string jwksJson)
    {
        var root = ParseObject(jwksJson);
        if (GetProperty(root, "keys") is not { ValueKind: JsonValueKind.Array } keys) return [];
        var result = new List<SigningKey>();
        foreach (var key in keys.EnumerateArray())
        {
            if (key.ValueKind != JsonValueKind.Object) continue;
            if (GetString(key, "kty") != "RSA") continue;
            if (GetString(key, "kid") is not { Length: > 0 } kid) continue;
            if (FromBase64Url(GetString(key, "n")) is not { } n || FromBase64Url(GetString(key, "e")) is not { } e) continue;
            result.Add(new SigningKey(kid, n, e));
        }
        return result;
    }

    public static JwtClaims VerifyIdToken(
        string idToken, string clientId, string nonce, IReadOnlyList<SigningKey> keys, DateTimeOffset? now = null)
    {
        string[] parts = idToken.Split('.');
        if (parts.Length != 3
            || FromBase64Url(parts[0]) is not { } headerBytes
            || ParseObject(Encoding.UTF8.GetString(headerBytes)) is not { } header
            || GetString(header, "alg") != "RS256"
            || GetString(header, "kid") is not { } kid
            || keys.FirstOrDefault(k => k.Id == kid) is not { } signer
            || FromBase64Url(parts[2]) is not { } signature
            || !signer.VerifySignature(Encoding.UTF8.GetBytes($"{parts[0]}.{parts[1]}"), signature)
            || ReadJwtClaims(idToken) is not { } claims)
        {
            throw new ChatGPTAuthException(
                ChatGPTAuthProblem.Failed,
                T("ChatGPT yanıtı doğrulanamadı. Yeniden dene.", "Could not verify the reply from ChatGPT. Try again."));
        }

        var currentTime = now ?? DateTimeOffset.UtcNow;
        if (claims.Issuer != Issuer
            || !claims.Audiences.Contains(clientId)
            || (claims.Audiences.Count != 1 && claims.AuthorizedParty != clientId)
            || claims.ExpiresAt is not { } expiry
            || expiry <= currentTime.AddSeconds(-ClockToleranceSeconds)
            || claims.Nonce != nonce
            || string.IsNullOrWhiteSpace(claims.Subject))
        {
            throw new ChatGPTAuthException(
                ChatGPTAuthProblem.Failed,
                T("ChatGPT yanıtı doğrulanamadı. Yeniden dene.", "Could not verify the reply from ChatGPT. Try again."));
        }

        return claims;
    }

    // ---------------- Full sign-in flow ----------------

    private sealed class RefusedCodeException(ChatGPTAuthException error, ChatGPTRegistration? retryWith) : Exception
    {
        public ChatGPTAuthException Error { get; } = error;
        public ChatGPTRegistration? RetryWith { get; } = retryWith;
    }

    /// <summary>
    /// Runs the full browser OAuth + PKCE sign-in flow. OpenAI can reject the first authorization code immediately after
    /// dynamic registration with <c>invalid_grant</c>; matching OpenAI's reference and Benson, this retries once with the
    /// newly issued client ID.
    /// </summary>
    public static async Task<ChatGPTTokens> SignInAsync(
        HttpClient http,
        ChatGPTRegistration? registration = null,
        string? hostId = null,
        Func<Uri, Task<bool>>? openBrowser = null,
        TimeSpan? timeout = null,
        Func<DateTimeOffset>? clock = null,
        CancellationToken ct = default)
    {
        string effectiveHostId = string.IsNullOrWhiteSpace(hostId) ? Guid.NewGuid().ToString("N") : hostId;
        Func<Uri, Task<bool>> launcher = openBrowser ?? (url => Task.FromResult(OpenInDefaultBrowser(url)));
        TimeSpan waitLimit = timeout ?? DefaultTimeout;
        Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);

        Task<ChatGPTTokens> Attempt(ChatGPTRegistration? reg) =>
            SignInOnceAsync(http, reg, effectiveHostId, launcher, waitLimit, now, ct);

        try
        {
            RefusedCodeException refused;
            try { return await Attempt(registration).ConfigureAwait(false); }
            catch (RefusedCodeException ex) when (ex.Error.Code == "invalid_grant") { refused = ex; }

            ct.ThrowIfCancellationRequested();
            return await Attempt(refused.RetryWith).ConfigureAwait(false);
        }
        catch (RefusedCodeException ex)
        {
            throw ex.Error;
        }
    }

    private static async Task<ChatGPTTokens> SignInOnceAsync(
        HttpClient http,
        ChatGPTRegistration? registration,
        string hostId,
        Func<Uri, Task<bool>> openBrowser,
        TimeSpan timeout,
        Func<DateTimeOffset> clock,
        CancellationToken ct)
    {
        var attempt = SignInAttempt.Create();
        var (grant, callbackUrl) = await AuthorizeViaBrowserAsync(attempt, registration, hostId, openBrowser, timeout, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        if (registration is not null && grant.ClientId is { } returned && returned != registration.ClientId)
        {
            throw new ChatGPTAuthException(
                ChatGPTAuthProblem.NotAllowed,
                T("Başka bir ChatGPT hesabı seçildi.", "A different ChatGPT account was selected."));
        }

        string clientId = registration?.ClientId ?? grant.ClientId ?? throw new ChatGPTAuthException(
            ChatGPTAuthProblem.Failed,
            T("ChatGPT istemci kimliği döndürmedi. Yeniden dene.", "ChatGPT did not return a client ID. Try again."));

        TokenReply reply;
        try
        {
            reply = await ExchangeCodeAsync(grant, clientId, attempt.Pkce.Verifier, callbackUrl, http, ct).ConfigureAwait(false);
        }
        catch (ChatGPTAuthException ex)
        {
            ChatGPTRegistration? next = registration is null
                ? (ex.Code == "invalid_client" ? null : new ChatGPTRegistration(clientId))
                : (registration.Subject is null ? null : registration);
            throw new RefusedCodeException(ex, next);
        }

        try
        {
            if (reply.IdToken is null)
                throw new ChatGPTAuthException(
                    ChatGPTAuthProblem.Failed,
                    T("ChatGPT kimlik belirteci döndürmedi. Yeniden dene.", "ChatGPT did not return an ID token. Try again."));

            using var jwksResponse = await http.GetAsync(SigningKeysUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            string jwksJson = await ReadBoundedAsync(jwksResponse.Content, MaxReplyBytes, ct).ConfigureAwait(false);
            var identity = VerifyIdToken(reply.IdToken, clientId, attempt.Nonce, ParseSigningKeys(jwksJson), clock());

            if (registration?.Subject is { } expectedSubject && expectedSubject != identity.Subject)
            {
                throw new ChatGPTAuthException(
                    ChatGPTAuthProblem.NotAllowed,
                    T("Başka bir ChatGPT hesabı seçildi.", "A different ChatGPT account was selected."));
            }
            if (reply.Scopes?.Contains(PlanScope) != true)
                throw new ChatGPTAuthException(ChatGPTAuthProblem.NotAllowed);
            if (reply.RefreshToken is null)
            {
                throw new ChatGPTAuthException(
                    ChatGPTAuthProblem.Failed,
                    T("ChatGPT yenileme belirteci döndürmedi. Yeniden dene.", "ChatGPT did not return a refresh token. Try again."));
            }

            var accessClaims = ReadJwtClaims(reply.AccessToken);
            return new ChatGPTTokens(
                ClientId: clientId,
                Subject: identity.Subject!,
                AccessToken: reply.AccessToken,
                RefreshToken: reply.RefreshToken,
                ExpiresAt: clock() + reply.ExpiresIn,
                Email: identity.Email ?? accessClaims?.Email,
                AccountId: accessClaims?.AccountId ?? identity.AccountId,
                EarliestRefreshAt: reply.EarliestRefreshAt,
                HostId: hostId);
        }
        catch
        {
            await RevokeAsync(reply.RefreshToken ?? reply.AccessToken, clientId, http).ConfigureAwait(false);
            throw;
        }
    }

    // ---------------- JSON helpers ----------------

    private static bool IsIssuedClientId(string id) => id != NewRegistrationClientId && ClientIdPattern().IsMatch(id);

    private static string? CleanCode(string? text) =>
        text is not null && CodePattern().IsMatch(text) ? text : null;

    private static async Task<string> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                throw new ChatGPTAuthException(
                    ChatGPTAuthProblem.Failed,
                    T("ChatGPT yanıtı beklenenden büyük.", "ChatGPT reply exceeded the maximum allowed size."));
            }
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static JsonElement? ParseObject(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? GetProperty(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(name, out var value) ? value : null;

    private static JsonElement? GetObject(JsonElement? parent, string name) =>
        GetProperty(parent, name) is { ValueKind: JsonValueKind.Object } obj ? obj : null;

    private static string? GetString(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    private static string? GetString(JsonElement? parent, string name) => GetString(GetProperty(parent, name));

    private static string? NonEmptyString(JsonElement? parent, string name) =>
        GetString(parent, name) is { Length: > 0 } s ? s : null;

    private static double? GetNumber(JsonElement? parent, string name) =>
        GetProperty(parent, name) is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;

    private static DateTimeOffset? ParseDate(JsonElement? value)
    {
        static DateTimeOffset? FromSeconds(double seconds) =>
            seconds is > -62_000_000_000 and < 253_000_000_000 ? DateTimeOffset.UnixEpoch.AddSeconds(seconds) : null;

        if (value is { ValueKind: JsonValueKind.Number } num && num.TryGetDouble(out double secs) && double.IsFinite(secs))
            return FromSeconds(secs);
        if (GetString(value) is not { Length: > 0 } text) return null;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedSeconds))
            return FromSeconds(parsedSeconds);
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,200}\z")]
    private static partial Regex ClientIdPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_.-]{1,80}\z")]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"(?:subscription_sharing|chatpass)_[a-z0-9_]+")]
    private static partial Regex PlanCodePattern();
}

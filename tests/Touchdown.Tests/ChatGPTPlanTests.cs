using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Touchdown.ChatGPT;

namespace Touchdown.Tests;

[TestFixture]
public sealed class ChatGPTPlanTests
{
    private string _originalLanguage = Texts.English;
    private string _tempDir = "";

    [SetUp]
    public void SetUp()
    {
        _originalLanguage = Texts.Language;
        Texts.Language = Texts.English;
        _tempDir = Path.Combine(Path.GetTempPath(), "touchdown-chatgpt-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        Texts.Language = _originalLanguage;
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
    }

    // ---------------- PKCE & Authorize URL ----------------

    [Test]
    public void PkceChallengeMatchesRfc7636Vector()
    {
        // RFC 7636 Appendix B test vector
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        const string expected = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
        Assert.That(ChatGPTOAuth.CodeChallenge(verifier), Is.EqualTo(expected));

        var generated = ChatGPTOAuth.MakePkce();
        Assert.That(generated.Verifier, Has.Length.GreaterThanOrEqualTo(43));
        Assert.That(generated.Challenge, Is.EqualTo(ChatGPTOAuth.CodeChallenge(generated.Verifier)));
        Assert.That(generated.State, Is.Not.Empty);
        Assert.That(generated.Challenge, Does.Not.Contain("=").And.Not.Contain("+").And.Not.Contain("/"));
    }

    [Test]
    public void AuthorizationUrlMatchesOpenAiOpenSourceSpec()
    {
        var attempt = new ChatGPTOAuth.SignInAttempt(
            new PkceParameters("ver-1", "chal-1", "state-1"),
            "nonce-1");

        var uri = ChatGPTOAuth.AuthorizationUrl("http://127.0.0.1:54321/auth/callback", attempt, registration: null, hostId: "host-abc");
        Assert.That(uri.GetLeftPart(UriPartial.Path), Is.EqualTo("https://auth.openai.com/api/accounts/authorize"));

        var query = ParseQuery(uri);
        Assert.That(query["client_id"], Is.EqualTo("dynamic_agent_client"));
        Assert.That(query["response_type"], Is.EqualTo("code"));
        Assert.That(query["redirect_uri"], Is.EqualTo("http://127.0.0.1:54321/auth/callback"));
        Assert.That(query["scope"], Is.EqualTo("openid profile email offline_access resource.invoke chatgpt.tokens.use.direct"));
        Assert.That(query["resource"], Is.EqualTo("https://api.openai.com/v1"));
        Assert.That(query["state"], Is.EqualTo("state-1"));
        Assert.That(query["nonce"], Is.EqualTo("nonce-1"));
        Assert.That(query["code_challenge"], Is.EqualTo("chal-1"));
        Assert.That(query["code_challenge_method"], Is.EqualTo("S256"));
        Assert.That(query["ext_agent_host_id"], Is.EqualTo("host-abc"));
        Assert.That(query["agent_name_hint"], Is.EqualTo("Touchdown"));
        Assert.That(query.ContainsKey("login_hint"), Is.False);

        var registeredUri = ChatGPTOAuth.AuthorizationUrl(
            "http://127.0.0.1:54321/auth/callback",
            attempt,
            new ChatGPTRegistration("client_real_123", "sub-1", "user@example.com"),
            "host-abc");
        var regQuery = ParseQuery(registeredUri);
        Assert.That(regQuery["client_id"], Is.EqualTo("client_real_123"));
        Assert.That(regQuery["login_hint"], Is.EqualTo("user@example.com"));
        Assert.That(regQuery.ContainsKey("agent_name_hint"), Is.False);
    }

    [Test]
    public void ReadCallbackHandlesCodeForeignDeniedAndMissing()
    {
        var (kind, grant) = ChatGPTOAuth.ReadCallback(
            "/auth/callback?code=abc123&state=ok&client_id=app_xyz&iss=https%3A%2F%2Fauth.openai.com",
            "ok");
        Assert.That(kind, Is.EqualTo(ChatGPTOAuth.CallbackKind.Code));
        Assert.That(grant!.Code, Is.EqualTo("abc123"));
        Assert.That(grant.ClientId, Is.EqualTo("app_xyz"));

        Assert.That(ChatGPTOAuth.ReadCallback("/auth/callback?code=abc&state=wrong", "ok").Kind,
            Is.EqualTo(ChatGPTOAuth.CallbackKind.Foreign));
        Assert.That(ChatGPTOAuth.ReadCallback("/auth/callback?code=abc&state=ok&iss=https://evil.example", "ok").Kind,
            Is.EqualTo(ChatGPTOAuth.CallbackKind.Foreign));
        Assert.That(ChatGPTOAuth.ReadCallback("/auth/callback?error=access_denied&state=ok", "ok").Kind,
            Is.EqualTo(ChatGPTOAuth.CallbackKind.Denied));
        Assert.That(ChatGPTOAuth.ReadCallback("/favicon.ico", "ok").Kind,
            Is.EqualTo(ChatGPTOAuth.CallbackKind.NotFound));

        var html = ChatGPTOAuth.CallbackHtml(ChatGPTOAuth.CallbackKind.Code);
        Assert.That(html, Does.Contain("Touchdown'a dönebilirsin"));
        Assert.That(html, Does.Contain("You can return to Touchdown"));
    }

    // ---------------- DPAPI Token Store ----------------

    [Test]
    public void TokenStoreRoundTripsViaDpapiAndDoesNotWritePlaintext()
    {
        var path = Path.Combine(_tempDir, "chatgpt_auth.bin");
        var store = new ChatGPTTokenStore(path);
        var tokens = new ChatGPTTokens(
            ClientId: "app_test_client",
            Subject: "auth0|user-42",
            AccessToken: "secret-access-token-value-12345",
            RefreshToken: "secret-refresh-token-value-67890",
            ExpiresAt: new DateTimeOffset(2026, 12, 30, 15, 0, 0, TimeSpan.Zero),
            Email: "halil@example.com",
            AccountId: "acct-999");

        store.Save(tokens);
        Assert.That(File.Exists(path), Is.True);

        var rawText = Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Assert.That(rawText, Does.Not.Contain("secret-access-token-value-12345"));
        Assert.That(rawText, Does.Not.Contain("secret-refresh-token-value-67890"));
        Assert.That(rawText, Does.Not.Contain("halil@example.com"));

        var loaded = store.Load();
        Assert.That(loaded, Is.Not.Null);
        Assert.That(loaded!.AccessToken, Is.EqualTo(tokens.AccessToken));
        Assert.That(loaded.RefreshToken, Is.EqualTo(tokens.RefreshToken));
        Assert.That(loaded.AccountLabel, Is.EqualTo("halil@example.com"));
        Assert.That(loaded.AccountId, Is.EqualTo("acct-999"));
        Assert.That(loaded.ToString(), Does.Not.Contain("secret-access"));

        store.Delete();
        Assert.That(File.Exists(path), Is.False);
        Assert.That(store.Load(), Is.Null);
        Assert.DoesNotThrow(store.Delete);
    }

    // ---------------- JWT Claims ----------------

    [Test]
    public void ReadJwtClaimsExtractsEmailSubjectAccountIdAndExpiry()
    {
        var exp = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["sub"] = "user-sub-7",
            ["email"] = "dev@example.com",
            ["exp"] = exp.ToUnixTimeSeconds(),
            ["iss"] = ChatGPTOAuth.Issuer,
            ["aud"] = "app_client",
            ["nonce"] = "nonce-42",
            ["https://api.openai.com/auth"] = new Dictionary<string, object>
            {
                ["chatgpt_account_id"] = "acct-77",
                ["chatgpt_plan_type"] = "plus"
            }
        });
        var jwt = $"{ChatGPTOAuth.Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\"}"))}." +
                  $"{ChatGPTOAuth.Base64Url(Encoding.UTF8.GetBytes(payloadJson))}." +
                  "sig";

        var claims = ChatGPTOAuth.ReadJwtClaims(jwt);
        Assert.That(claims, Is.Not.Null);
        Assert.That(claims!.Subject, Is.EqualTo("user-sub-7"));
        Assert.That(claims.Email, Is.EqualTo("dev@example.com"));
        Assert.That(claims.AccountId, Is.EqualTo("acct-77"));
        Assert.That(claims.PlanType, Is.EqualTo("plus"));
        Assert.That(claims.ExpiresAt, Is.EqualTo(exp));
        Assert.That(claims.AccountLabel, Is.EqualTo("dev@example.com"));
        Assert.That(ChatGPTOAuth.ReadJwtClaims("not-a-jwt"), Is.Null);
    }

    // ---------------- Session Auto-Refresh ----------------

    [Test]
    public async Task SessionAutoRefreshesWithinTwoMinutesOfExpiry()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var store = new ChatGPTTokenStore(Path.Combine(_tempDir, "session.bin"));
        store.Save(new ChatGPTTokens(
            "app_c1", "sub-1", "old-access", "old-refresh", now.AddMinutes(5), "user@example.com"));

        int refreshCalls = 0;
        var handler = new FakeHandler(async req =>
        {
            Assert.That(req.RequestUri!.AbsoluteUri, Is.EqualTo(ChatGPTOAuth.TokenUrl));
            var form = await req.Content!.ReadAsStringAsync();
            Assert.That(form, Does.Contain("grant_type=refresh_token"));
            Assert.That(form, Does.Contain("refresh_token=old-refresh"));
            Assert.That(form, Does.Contain("client_id=app_c1"));
            refreshCalls++;
            return JsonResponse("""{"access_token":"new-access","refresh_token":"new-refresh","token_type":"Bearer","expires_in":3600}""");
        });

        int changedCount = 0;
        var session = new ChatGPTSession(store, new HttpClient(handler), () => now);
        session.Changed += () => changedCount++;

        Assert.That(session.IsSignedIn, Is.True);
        Assert.That(await session.GetValidAccessTokenAsync(), Is.EqualTo("old-access"));
        Assert.That(refreshCalls, Is.EqualTo(0));

        // Move clock to 90 seconds before expiry (inside 2-minute margin)
        now = now.AddMinutes(3.5);
        Assert.That(await session.GetValidAccessTokenAsync(), Is.EqualTo("new-access"));
        Assert.That(refreshCalls, Is.EqualTo(1));
        Assert.That(changedCount, Is.EqualTo(1));
        Assert.That(store.Load()!.RefreshToken, Is.EqualTo("new-refresh"));

        session.SignOut();
        Assert.That(session.IsSignedIn, Is.False);
        Assert.That(store.Load(), Is.Null);
        Assert.That(changedCount, Is.EqualTo(2));
    }

    [Test]
    public void SessionClearsSignInOnInvalidGrantRefreshFailure()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var store = new ChatGPTTokenStore(Path.Combine(_tempDir, "expired.bin"));
        store.Save(new ChatGPTTokens("app_c1", "sub-1", "old-access", "old-refresh", now.AddSeconds(30)));

        var handler = new FakeHandler(_ => Task.FromResult(
            JsonResponse("""{"error":"invalid_grant","error_description":"revoked"}""", HttpStatusCode.BadRequest)));

        var session = new ChatGPTSession(store, new HttpClient(handler), () => now);
        var ex = Assert.ThrowsAsync<ChatGPTAuthException>(() => session.GetValidAccessTokenAsync());
        Assert.That(ex!.Problem, Is.EqualTo(ChatGPTAuthProblem.SignInNeeded));
        Assert.That(session.IsSignedIn, Is.False);
        Assert.That(store.Load(), Is.Null);
    }

    // ---------------- Responses API & SSE Parsing ----------------

    [Test]
    public async Task DecideAsyncSendsPlanRouteShapeStreamsMessageAndReturnsZeroCost()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var store = new ChatGPTTokenStore(Path.Combine(_tempDir, "plan.bin"));
        store.Save(new ChatGPTTokens("app_c1", "sub-1", "tok-live", "ref-live", now.AddHours(1)));

        string? capturedBody = null;
        string? capturedSessionHeader = null;
        var handler = new FakeHandler(async req =>
        {
            Assert.That(req.RequestUri!.AbsoluteUri, Is.EqualTo(ChatGPTPlanModel.ResponsesEndpoint));
            Assert.That(req.Headers.Authorization!.Scheme, Is.EqualTo("Bearer"));
            Assert.That(req.Headers.Authorization.Parameter, Is.EqualTo("tok-live"));
            capturedSessionHeader = req.Headers.GetValues(ChatGPTPlanModel.SessionHeader).Single();
            capturedBody = await req.Content!.ReadAsStringAsync();

            var sse = BuildSse(
                SseDelta("call_1", "{\"observation\":\"Desktop visible\",\"status\":\"finished\",\"message\":\"He"),
                SseDelta("call_1", "llo wo"),
                SseDelta("call_1", "rld\",\"actions\":[]}"),
                """{"type":"response.completed","response":{"output":[],"usage":{"output_tokens":42}}}""");
            return SseResponse(sse);
        });

        var session = new ChatGPTSession(store, new HttpClient(handler), () => now);
        var model = new ChatGPTPlanModel(session, new HttpClient(handler));
        Assert.That(model.ModelId, Is.EqualTo("gpt-6-luna"));

        var streamed = new List<string>();
        var view = new ScreenView([1, 2, 3], 1280, 720, "Notepad", []);
        var reply = await model.DecideAsync("Say hi", "", view, "low", streamed.Add, CancellationToken.None);

        Assert.That(capturedSessionHeader, Is.Not.Null.And.Not.Empty);
        using (var doc = JsonDocument.Parse(capturedBody!))
        {
            var root = doc.RootElement;
            Assert.That(root.GetProperty("model").GetString(), Is.EqualTo("gpt-6-luna"));
            Assert.That(root.GetProperty("store").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("stream").GetBoolean(), Is.True);
            Assert.That(root.TryGetProperty("max_output_tokens", out _), Is.False);
            Assert.That(root.GetProperty("tool_choice").GetString(), Is.EqualTo("required"));
            Assert.That(root.GetProperty("tools")[0].GetProperty("type").GetString(), Is.EqualTo("namespace"));
            Assert.That(root.GetProperty("tools")[0].GetProperty("tools")[0].GetProperty("name").GetString(), Is.EqualTo("act"));
        }

        Assert.That(reply.Value.Status, Is.EqualTo("finished"));
        Assert.That(reply.Value.Message, Is.EqualTo("Hello world"));
        Assert.That(reply.Cost, Is.EqualTo(0));
        Assert.That(reply.OutputTokens, Is.EqualTo(42));
        Assert.That(streamed, Is.EqualTo(new[] { "He", "Hello wo", "Hello world" }));
    }

    [Test]
    public async Task VerifyReviewAndAskJsonParseResponsesSse()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var store = new ChatGPTTokenStore(Path.Combine(_tempDir, "vr.bin"));
        store.Save(new ChatGPTTokens("app_c1", "sub-1", "tok-live", "ref-live", now.AddHours(1)));

        var queue = new Queue<HttpResponseMessage>([
            SseResponse(BuildSse(
                """{"type":"response.function_call_arguments.done","item_id":"v1","arguments":"{\"complete\":true,\"missing\":\"\"}"}""",
                """{"type":"response.completed","response":{"output":[],"usage":{"output_tokens":11}}}""")),
            SseResponse(BuildSse(
                """{"type":"response.completed","response":{"output":[{"type":"function_call","arguments":"{\"strategy\":\"Focus on menu\",\"controls\":[{\"control\":\"gear\",\"does\":\"settings\"}]}"}],"usage":{"output_tokens":20}}}""")),
            SseResponse(BuildSse(
                """{"type":"response.output_text.delta","delta":"{\"ok\":"}""",
                """{"type":"response.output_text.delta","delta":"true}"}""",
                """{"type":"response.completed","response":{"output":[],"usage":{"output_tokens":5}}}"""))
        ]);

        var http = new HttpClient(new FakeHandler(_ => Task.FromResult(queue.Dequeue())));
        var session = new ChatGPTSession(store, http, () => now);
        var model = new ChatGPTPlanModel(session, http);
        var view = new ScreenView([1], 800, 600, "App", []);

        var verdict = await model.VerifyAsync("goal", "hist", "done", view, "low", CancellationToken.None);
        Assert.That(verdict.Value.Complete, Is.True);
        Assert.That(verdict.Cost, Is.EqualTo(0));

        var strategy = await model.ReviewAsync("goal", "hist", view, CancellationToken.None);
        Assert.That(strategy.Value.Text, Is.EqualTo("Focus on menu"));
        Assert.That(strategy.Value.Controls, Has.Count.EqualTo(1));
        Assert.That(strategy.Cost, Is.EqualTo(0));

        var (jsonText, cost) = await model.AskJsonAsync("sys", "usr", CancellationToken.None);
        Assert.That(jsonText, Is.EqualTo("""{"ok":true}"""));
        Assert.That(cost, Is.EqualTo(0));
    }

    [Test]
    public async Task ModelRefreshesOnceOnHttp401AndRetries()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var store = new ChatGPTTokenStore(Path.Combine(_tempDir, "retry401.bin"));
        store.Save(new ChatGPTTokens("app_c1", "sub-1", "stale-tok", "ref-1", now.AddHours(1)));

        var calls = new List<string>();
        var handler = new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri == ChatGPTOAuth.TokenUrl)
            {
                calls.Add("refresh");
                return Task.FromResult(JsonResponse("""{"access_token":"fresh-tok","refresh_token":"ref-2","token_type":"Bearer","expires_in":3600}"""));
            }

            var bearer = req.Headers.Authorization!.Parameter!;
            calls.Add("responses:" + bearer);
            if (bearer == "stale-tok")
                return Task.FromResult(JsonResponse("""{"error":{"code":"unauthorized"}}""", HttpStatusCode.Unauthorized));

            return Task.FromResult(SseResponse(BuildSse(
                """{"type":"response.function_call_arguments.done","item_id":"c1","arguments":"{\"observation\":\"ok\",\"status\":\"finished\",\"message\":\"done\",\"actions\":[]}"}""",
                """{"type":"response.completed","response":{"output":[],"usage":{"output_tokens":9}}}""")));
        });

        var http = new HttpClient(handler);
        var session = new ChatGPTSession(store, http, () => now);
        var model = new ChatGPTPlanModel(session, http);
        var view = new ScreenView([1], 800, 600, "App", []);

        var reply = await model.DecideAsync("goal", "", view, "low", CancellationToken.None);
        Assert.That(reply.Value.Status, Is.EqualTo("finished"));
        Assert.That(calls, Is.EqualTo(new[] { "responses:stale-tok", "refresh", "responses:fresh-tok" }));
    }

    // ---------------- Plan Error Codes (TR & EN) ----------------

    [TestCase("subscription_sharing_usage_limit_exceeded", ChatGPTAuthProblem.LimitReached)]
    [TestCase("subscription_sharing_workplace_individual_usage_limit_exceeded", ChatGPTAuthProblem.LimitReached)]
    [TestCase("subscription_sharing_user_not_eligible", ChatGPTAuthProblem.NotAllowed)]
    [TestCase("chatpass_v2_scope_not_authorized", ChatGPTAuthProblem.NotAllowed)]
    [TestCase("chatpass_v2_invalid_authorization_context", ChatGPTAuthProblem.NotAllowed)]
    [TestCase("subscription_sharing_invalid_user", ChatGPTAuthProblem.SignInNeeded)]
    public void PlanErrorCodesMapClearlyInBothTurkishAndEnglish(string code, ChatGPTAuthProblem expectedProblem)
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var store = new ChatGPTTokenStore(Path.Combine(_tempDir, $"err-{code}.bin"));
        store.Save(new ChatGPTTokens("app_c1", "sub-1", "tok-live", "ref-live", now.AddHours(1)));

        foreach (var lang in new[] { Texts.Turkish, Texts.English })
        {
            Texts.Language = lang;
            var errorPayload = JsonSerializer.Serialize(new { error = new { code } });
            var mapped = ChatGPTOAuth.MapError(400, errorPayload);
            Assert.That(mapped.Problem, Is.EqualTo(expectedProblem));
            Assert.That(mapped.Code, Is.EqualTo(code));

            if (expectedProblem == ChatGPTAuthProblem.LimitReached)
                Assert.That(mapped.Message, Does.Contain(lang == Texts.Turkish ? "sınır" : "limit"));
            else if (expectedProblem == ChatGPTAuthProblem.NotAllowed)
                Assert.That(mapped.Message, Does.Contain(lang == Texts.Turkish ? "izin vermiyor" : "does not allow"));
            else if (expectedProblem == ChatGPTAuthProblem.SignInNeeded)
                Assert.That(mapped.Message, Does.Contain(lang == Texts.Turkish ? "oturum" : "sign-in"));

            var sseError = BuildSse(JsonSerializer.Serialize(new
            {
                type = "response.failed",
                response = new { error = new { code, message = "detail" } }
            }));
            var http = new HttpClient(new FakeHandler(_ => Task.FromResult(SseResponse(sseError))));
            var session = new ChatGPTSession(store, http, () => now);
            var model = new ChatGPTPlanModel(session, http);
            var ex = Assert.ThrowsAsync<ModelException>(() => model.AskJsonAsync("s", "u", CancellationToken.None));
            Assert.That(ex!.Message, Is.EqualTo(mapped.Message));
        }
    }

    // ---------------- Helpers ----------------

    private static Dictionary<string, string> ParseQuery(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage SseResponse(string sse) =>
        new(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };

    private static string BuildSse(params string[] events) =>
        string.Concat(events.Select(static e => $"data: {e}\n\n"));

    private static string SseDelta(string itemId, string delta) =>
        JsonSerializer.Serialize(new { type = "response.function_call_arguments.delta", item_id = itemId, delta });

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }
}

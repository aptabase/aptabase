using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Aptabase.IntegrationTests.Clients;
using Aptabase.Features.QueryApi;
using Aptabase.Features.Stats;
using AwesomeAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Aptabase.IntegrationTests;

[Collection("Integration Tests")]
public class McpTests
{
    private readonly IntegrationTestsFixture _fixture;
    private readonly OAuthTestClient _oauth;
    private readonly HttpClient _http;

    public McpTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
        _http = fixture.CreateClient();
        _oauth = new OAuthTestClient(fixture.CreateClient());
    }

    private async Task<HttpResponseMessage> Rpc(string token, string method, object? parameters = null, int id = 1, HttpClient? http = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters ?? new { } }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        return await (http ?? _http).SendAsync(request);
    }

    // The transport may answer as plain JSON or as a one-message event stream
    private static async Task<JsonElement> ReadResult(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);

        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            var data = text.Split('\n').Last(line => line.StartsWith("data:"));
            text = data["data:".Length..];
        }

        var message = JsonDocument.Parse(text).RootElement;
        message.TryGetProperty("error", out var error).Should().BeFalse(error.ToString());
        return message.GetProperty("result");
    }

    private async Task<JsonElement> CallTool(string token, string name, object arguments)
    {
        var result = await ReadResult(await Rpc(token, "tools/call", new { name, arguments }));
        return result;
    }

    private static JsonElement ToolJson(JsonElement result)
        => JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;

    private static object Initialize => new
    {
        protocolVersion = "2025-06-18",
        capabilities = new { },
        clientInfo = new { name = "integration-tests", version = "1.0" },
    };

    // A grant that used up its minute of queries must still be able to connect: an agent
    // that cannot even list the tools reports the server as broken instead of rate limited.
    [Fact]
    public async Task A_rate_limited_grant_can_still_connect()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var tokens = await _oauth.ClientCredentials(clientId, secret);

        // Stay inside one clock minute, the limiter's window
        if (DateTime.UtcNow.Second > 50)
            await Task.Delay(TimeSpan.FromSeconds(61 - DateTime.UtcNow.Second));

        for (var i = 0; i < Aptabase.Features.QueryApi.QueryApiLimits.RequestsPerMinute; i++)
            (await _oauth.Get("/api/v1/apps", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _oauth.Get("/api/v1/apps", tokens.AccessToken)).StatusCode.Should().Be((HttpStatusCode)429);
        (await Rpc(tokens.AccessToken, "tools/call", new { name = "list_apps", arguments = new { } })).StatusCode.Should().Be((HttpStatusCode)429);

        var init = await ReadResult(await Rpc(tokens.AccessToken, "initialize", Initialize));
        init.GetProperty("serverInfo").GetProperty("name").GetString().Should().Be("aptabase");
        (await Rpc(tokens.AccessToken, "tools/list")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // What an agent does: eight tool calls at once
    [Fact]
    public async Task A_burst_of_tool_calls_is_answered_two_at_a_time()
    {
        var backend = new SlowQueryClient { Delay = TimeSpan.FromMilliseconds(200) };
        using var factory = new CustomWebApplicationFactory<Program>();
        using var slow = WithBackend(factory, backend);
        var (token, appId) = await ServiceToken();

        var results = await Burst(slow.CreateClient(), token, appId, ["24h", "48h", "today", "yesterday", "7d", "14d", "30d", "month"]);

        results.Should().OnlyContain(r => !r.Failed);
        backend.Peak.Should().Be(QueryApiSlots.PerGrant);
    }

    [Fact]
    public async Task Tool_calls_that_wait_too_long_say_how_to_retry_and_the_retry_works()
    {
        var backend = new SlowQueryClient { Delay = QueryApiSlots.MaxWait + TimeSpan.FromSeconds(2) };
        using var factory = new CustomWebApplicationFactory<Program>();
        using var slow = WithBackend(factory, backend);
        var http = slow.CreateClient();
        var (token, appId) = await ServiceToken();

        var results = await Burst(http, token, appId, ["24h", "48h", "today", "yesterday", "7d", "14d", "30d", "month"]);

        results.Count(r => !r.Failed).Should().Be(QueryApiSlots.PerGrant);
        var refused = results.Where(r => r.Failed).ToArray();
        refused.Should().OnlyContain(r => r.Json.GetProperty("error").GetString() == "busy");
        refused.Should().OnlyContain(r => r.Json.GetProperty("message").GetString()!.Contains("Wait 5 seconds, then retry only the queries that failed, 2 at a time."));
        backend.Started.Should().Be(QueryApiSlots.PerGrant, "a refused call never reaches the analytics backend");

        backend.Delay = TimeSpan.Zero;
        (await Burst(http, token, appId, refused.Select(r => r.Period).ToArray())).Should().OnlyContain(r => !r.Failed);
        backend.Peak.Should().Be(QueryApiSlots.PerGrant);
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithBackend(CustomWebApplicationFactory<Program> factory, IQueryClient backend)
        => factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IQueryClient>();
            s.AddSingleton(backend);
        }));

    private async Task<(string Token, string AppId)> ServiceToken()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        return ((await _oauth.ClientCredentials(clientId, secret)).AccessToken, app.Id);
    }

    private async Task<(string Period, bool Failed, JsonElement Json)[]> Burst(HttpClient http, string token, string appId, string[] periods)
        => await Task.WhenAll(periods.Select(async period =>
        {
            var result = await ReadResult(await Rpc(token, "tools/call", new { name = "get_metrics", arguments = new { appId, period } }, http: http));
            return (period, result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), ToolJson(result));
        }));

    private class SlowQueryClient : IQueryClient
    {
        private readonly object _lock = new();
        private int _running;

        public TimeSpan Delay { get; set; }
        public int Started { get; private set; }
        public int Peak { get; private set; }

        public async Task<QueryResponse<T>> QueryApiAsync<T>(string name, IReadOnlyDictionary<string, string?> args, CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                Started++;
                Peak = Math.Max(Peak, ++_running);
            }
            await Task.Delay(Delay, cancellationToken);
            lock (_lock)
                _running--;
            return new QueryResponse<T>([], null);
        }

        public Task<IEnumerable<T>> NamedQueryAsync<T>(string name, object args, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<T> NamedQuerySingleAsync<T>(string name, object args, CancellationToken cancellationToken) where T : new() => throw new NotSupportedException();
        public Task<Stream> StreamResponseAsync(string query, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Initialize_And_List_The_Eight_Tools()
    {
        var tokens = await _oauth.Connect(_fixture.UserA);

        var init = await ReadResult(await Rpc(tokens.AccessToken, "initialize", Initialize));
        init.GetProperty("serverInfo").GetProperty("name").GetString().Should().Be("aptabase");
        init.GetProperty("instructions").GetString().Should().Contain("send at most 2 tool calls in parallel");

        var tools = await ReadResult(await Rpc(tokens.AccessToken, "tools/list"));
        var names = tools.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToArray();
        names.Should().BeEquivalentTo(["list_apps", "get_metrics", "get_timeseries", "get_breakdown", "get_event_props", "list_sessions", "get_session", "get_usage"]);

        var metrics = tools.GetProperty("tools").EnumerateArray().First(t => t.GetProperty("name").GetString() == "get_metrics");
        metrics.GetProperty("inputSchema").GetProperty("required").EnumerateArray().Select(x => x.GetString()).Should().Equal("appId");
        metrics.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("period", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Tools_Go_Through_The_Same_Access_Checks_As_Rest()
    {
        var mine = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var foreign = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var tokens = await _oauth.Connect(_fixture.UserA);

        var apps = ToolJson(await CallTool(tokens.AccessToken, "list_apps", new { }));
        var ids = apps.GetProperty("data").EnumerateArray().Select(a => a.GetProperty("id").GetString()).ToArray();
        ids.Should().Contain(mine.Id);
        ids.Should().NotContain(foreign.Id);

        var ok = await CallTool(tokens.AccessToken, "get_metrics", new { appId = mine.Id, period = "7d" });
        (ok.TryGetProperty("isError", out var isError) && isError.GetBoolean()).Should().BeFalse();
        ToolJson(ok).GetProperty("data").GetProperty("sessions").GetInt32().Should().Be(0);

        var denied = await CallTool(tokens.AccessToken, "get_metrics", new { appId = foreign.Id });
        denied.GetProperty("isError").GetBoolean().Should().BeTrue();
        ToolJson(denied).GetProperty("error").GetString().Should().Be("forbidden");

        var invalid = await CallTool(tokens.AccessToken, "get_breakdown", new { appId = mine.Id, dimension = "user_id" });
        invalid.GetProperty("isError").GetBoolean().Should().BeTrue();

        var breakdown = await CallTool(tokens.AccessToken, "get_breakdown", new { appId = mine.Id, dimension = "country", period = "30d" });
        ToolJson(breakdown).GetProperty("data").GetArrayLength().Should().Be(0);

        var usage = ToolJson(await CallTool(tokens.AccessToken, "get_usage", new { appId = mine.Id }));
        usage.GetProperty("data").GetProperty("api").GetProperty("allowance").GetInt64().Should().Be(1_000);
    }

    // Agents often send "" for an argument they do not use
    [Fact]
    public async Task Empty_Session_Filters_Are_No_Filters()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        await new IngestionClient(_fixture.CreateClient(), app.AppKey).TrackEvent(DateTime.UtcNow, "app_started", null);
        await _fixture.GetHostedService<Aptabase.Features.Ingestion.Buffer.EventBackgroundWritter>().FlushEvents();
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id, "stats:read sessions:read");
        var tokens = await _oauth.ClientCredentials(clientId, secret);

        var sessions = await CallTool(tokens.AccessToken, "list_sessions", new
        {
            appId = app.Id,
            startDate = DateTime.UtcNow.AddDays(-1).ToString("o"),
            endDate = DateTime.UtcNow.AddDays(1).ToString("o"),
            countryCode = "", osName = "", eventName = "", appVersion = "",
        });

        ToolJson(sessions).GetProperty("data").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Session_Tools_Ask_For_Step_Up_Then_Work_After_Reconsent()
    {
        var app = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var tokens = await _oauth.Connect(_fixture.UserB);

        var response = await Rpc(tokens.AccessToken, "tools/call", new { name = "list_sessions", arguments = new { appId = app.Id, live = true } });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var challenge = response.Headers.WwwAuthenticate.ToString();
        challenge.Should().Contain("error=\"insufficient_scope\"");
        challenge.Should().Contain("scope=\"sessions:read\"");

        // The client re-authorizes asking for the missing scope. The consent page offers
        // what the grant already had plus what is asked now.
        var upgraded = await _oauth.Connect(_fixture.UserB, scope: "stats:read sessions:read");
        upgraded.Scope.Should().Be("stats:read sessions:read");

        var sessions = await CallTool(upgraded.AccessToken, "list_sessions", new { appId = app.Id, live = true });
        ToolJson(sessions).GetProperty("data").GetArrayLength().Should().Be(0);

        // Same grant row, so the token issued before the step-up has the scope now too
        var older = await CallTool(tokens.AccessToken, "list_sessions", new { appId = app.Id, live = true });
        older.GetProperty("content").GetArrayLength().Should().Be(1);

        // Put the grant back so other tests see a stats-only connection
        await _oauth.Connect(_fixture.UserB);
    }

    // ChatGPT does not read the HTTP challenge of the test above. It wants the permission
    // declared on the tool and the challenge inside the tool error.
    [Fact]
    public async Task ChatGpt_Connects_And_Is_Asked_For_Step_Up_In_The_Tool_Error()
    {
        var app = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var token = await ConnectChatGpt("stats:read");

        var tools = (await ReadResult(await Rpc(token, "tools/list"))).GetProperty("tools").EnumerateArray().ToArray();
        foreach (var tool in tools)
        {
            var scheme = tool.GetProperty("_meta").GetProperty("securitySchemes")[0];
            scheme.GetProperty("type").GetString().Should().Be("oauth2");
            scheme.GetProperty("scopes")[0].GetString().Should().Be(McpTools.RequiredScopes[tool.GetProperty("name").GetString()!]);
        }

        (await CallTool(token, "get_metrics", new { appId = app.Id })).TryGetProperty("_meta", out _).Should().BeFalse();

        var refused = await CallTool(token, "list_sessions", new { appId = app.Id, live = true });
        refused.GetProperty("isError").GetBoolean().Should().BeTrue();
        ToolJson(refused).TryGetProperty("data", out _).Should().BeFalse();
        var challenge = refused.GetProperty("_meta").GetProperty("mcp/www_authenticate")[0].GetString();
        challenge.Should().StartWith($"Bearer resource_metadata=\"{OAuthTestClient.Origin}/.well-known/oauth-protected-resource\"");
        challenge.Should().Contain("scope=\"sessions:read\"").And.Contain("error=\"insufficient_scope\"").And.Contain("error_description=\"");

        var upgraded = await ConnectChatGpt("stats:read sessions:read");
        ToolJson(await CallTool(upgraded, "list_sessions", new { appId = app.Id, live = true })).GetProperty("data").GetArrayLength().Should().Be(0);
    }

    private async Task<string> ConnectChatGpt(string scope)
    {
        var (verifier, challenge) = OAuthTestClient.NewPkce();
        const string redirectUri = FakeClientMetadataFetcher.ChatGptRedirectUri;
        const string clientId = Aptabase.Features.OAuth.OAuthClients.ChatGptClientId;
        var code = await OAuthTestClient.Authorize(_fixture.UserB, challenge, scope, resource: OAuthTestClient.Origin, redirectUri: redirectUri, clientId: clientId);

        var response = await _oauth.ExchangeCodeRaw(code, verifier, clientId, redirectUri, OAuthTestClient.Origin);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString()!;
    }

    [Fact]
    public async Task Preflight_From_A_Browser_Client_Is_Allowed_And_The_Challenge_Is_Readable()
    {
        var preflight = new HttpRequestMessage(HttpMethod.Options, "/mcp");
        preflight.Headers.Add("Origin", "https://inspector.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization,content-type,mcp-protocol-version");
        var allowed = await _http.SendAsync(preflight);

        allowed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        allowed.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");

        var unauthenticated = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        unauthenticated.Headers.Add("Origin", "https://inspector.example");
        var challenged = await _http.SendAsync(unauthenticated);

        challenged.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        challenged.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        var exposed = string.Join(",", challenged.Headers.GetValues("Access-Control-Expose-Headers"));
        exposed.Should().Contain("WWW-Authenticate");
        exposed.Should().Contain("Retry-After", "a browser client has to read how long to wait");

        // The cookie-authenticated consent endpoint is on no permissive policy
        var consent = new HttpRequestMessage(HttpMethod.Get, "/api/_oauth/consent");
        consent.Headers.Add("Origin", "https://inspector.example");
        (await _http.SendAsync(consent)).Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }
}

using System.Net;
using System.Text.Json;
using Aptabase.Data;
using Aptabase.Features.Stats;
using Aptabase.IntegrationTests.Clients;
using AwesomeAssertions;
using Dapper;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Aptabase.IntegrationTests;

[Collection("Integration Tests")]
public class QueryApiTests
{
    private readonly IntegrationTestsFixture _fixture;
    private readonly OAuthTestClient _oauth;

    public QueryApiTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
        _oauth = new OAuthTestClient(fixture.CreateClient());
    }

    [Theory]
    [InlineData("/api/v1/apps")]
    [InlineData("/mcp")]
    public async Task Missing_Token_Is_Challenged_With_The_Resource_Metadata_Url(string path)
    {
        var response = await _oauth.Get(path, null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var challenge = response.Headers.WwwAuthenticate.ToString();
        challenge.Should().Contain($"resource_metadata=\"{OAuthTestClient.Origin}/.well-known/oauth-protected-resource\"");
        challenge.Should().Contain("scope=\"stats:read\"");
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("eyJhbGciOiJub25lIiwidHlwIjoiYXQrand0In0.eyJncmFudF9pZCI6IngifQ.")]
    public async Task Invalid_Tokens_Are_401(string token)
    {
        (await _oauth.Get("/api/v1/apps", token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Session_Cookies_Do_Not_Authenticate_The_Query_Api()
    {
        (await _fixture.UserA.Http.GetAsync("/api/v1/apps")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Magic_Link_Tokens_Are_Not_Access_Tokens()
    {
        var manager = _fixture.GetService<Aptabase.Features.Authentication.IAuthTokenManager>();
        var token = manager.CreateAuthToken(Aptabase.Features.Authentication.AuthTokenType.SignIn, "x", _fixture.UserA.Email);

        (await _oauth.Get("/api/v1/apps", token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Service_Client_Reads_Its_App_And_Nothing_Else()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var other = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var foreign = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var tokens = await _oauth.ClientCredentials(clientId, secret);

        tokens.RefreshToken.Should().BeNull();

        var metrics = await _oauth.GetJson($"/api/v1/apps/{app.Id}/metrics?period=7d", tokens.AccessToken);
        metrics.GetProperty("data").GetProperty("sessions").GetInt32().Should().Be(0);
        metrics.GetProperty("window").GetProperty("granularity").GetString().Should().Be("day");

        // Same owner, different app: the client covers exactly one
        var sameOwner = await _oauth.Get($"/api/v1/apps/{other.Id}/metrics", tokens.AccessToken);
        var differentOwner = await _oauth.Get($"/api/v1/apps/{foreign.Id}/metrics", tokens.AccessToken);
        var missing = await _oauth.Get("/api/v1/apps/doesNotExist0000000000/metrics", tokens.AccessToken);

        sameOwner.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        differentOwner.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        missing.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // One answer for all three, so ids cannot be told apart
        var body = await sameOwner.Content.ReadAsStringAsync();
        (await differentOwner.Content.ReadAsStringAsync()).Should().Be(body);
        (await missing.Content.ReadAsStringAsync()).Should().Be(body);

        var apps = await _oauth.GetJson("/api/v1/apps", tokens.AccessToken);
        apps.GetProperty("data").EnumerateArray().Select(a => a.GetProperty("id").GetString()).Should().Equal(app.Id);
    }

    [Fact]
    public async Task Revoked_Service_Client_Stops_Working()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var tokens = await _oauth.ClientCredentials(clientId, secret);
        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _fixture.UserA.Http.DeleteAsync($"/api/_apps/{app.Id}/clients/{clientId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _oauth.ClientCredentialsRaw(clientId, secret)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Deleting_An_App_Revokes_Its_Service_Clients()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var tokens = await _oauth.ClientCredentials(clientId, secret);
        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        await _fixture.UserA.DeleteApp(app.Id);

        // Not a 403 that a forgotten job would keep collecting: the credential is gone
        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _oauth.ClientCredentialsRaw(clientId, secret)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var cn = _fixture.GetService<IDbContext>().Connection;
        var reason = await cn.QueryFirstOrDefaultAsync<string>("SELECT revoked_reason FROM oauth_grants WHERE id = @clientId", new { clientId });
        reason.Should().Be("app_deleted");
    }

    [Fact]
    public async Task A_Service_Clients_Denials_Stay_With_That_Service_Client()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var other = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var service = await _oauth.ClientCredentials(clientId, secret);
        var owner = await _oauth.Connect(_fixture.UserA);

        // More than the revoke threshold, all for an app the service client does not cover.
        // It is slowed down after the first twenty and keeps going regardless.
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 105; i++)
            statuses.Add((await _oauth.Get($"/api/v1/apps/{other.Id}/metrics", service.AccessToken)).StatusCode);

        statuses.Take(20).Should().OnlyContain(s => s == HttpStatusCode.Forbidden);
        statuses.Skip(20).Should().OnlyContain(s => s == HttpStatusCode.TooManyRequests);

        // The service client is slowed on its own app too, and is never revoked by a machine
        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics", service.AccessToken)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        // The owner's own connection is neither slowed nor revoked, on either app
        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics", owner.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _oauth.Get($"/api/v1/apps/{other.Id}/metrics", owner.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        using var cn = _fixture.GetService<IDbContext>().Connection;
        var revoked = await cn.QueryAsync<string>(
            @"SELECT g.id FROM oauth_grants g INNER JOIN oauth_grants s ON s.subject_id = g.subject_id
              WHERE s.id = @clientId AND g.revoked_reason = 'access_failures'", new { clientId });
        revoked.Should().BeEmpty();
    }

    [Fact]
    public async Task Only_Allowed_Accounts_Can_Use_The_Query_Api()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var service = await _oauth.ClientCredentials(clientId, secret);
        var connected = await _oauth.Connect(_fixture.UserA);
        var allowed = await _oauth.Connect(_fixture.UserB);

        var env = _fixture.GetService<Aptabase.Features.EnvSettings>();
        var list = typeof(Aptabase.Features.EnvSettings).GetProperty(nameof(env.QueryApiAllowedEmails))!;
        var everyone = env.QueryApiAllowedEmails;
        list.SetValue(env, Aptabase.Features.EnvSettings.ParseEmailList(_fixture.UserB.Email.ToUpperInvariant()));
        try
        {
            // Not listed: the dashboard sections are gone, nothing new can be granted...
            foreach (var path in new[] { "/api/_oauth/grants", "/api/_oauth/consent", "/api/_billing/api-usage", $"/api/_apps/{app.Id}/api-usage", $"/api/_apps/{app.Id}/clients" })
                (await _fixture.UserA.Http.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NotFound, path);
            (await _fixture.UserA.Http.PostAsJsonAsync($"/api/_apps/{app.Id}/clients", new { name = "CI job", scopes = new[] { "stats:read" } })).StatusCode.Should().Be(HttpStatusCode.NotFound);

            // ...and what was granted before stops working, a freshly issued token included
            var fresh = await _oauth.ClientCredentials(clientId, secret);
            foreach (var token in new[] { service.AccessToken, connected.AccessToken, fresh.AccessToken })
                foreach (var path in new[] { "/api/v1/apps", "/mcp" })
                    (await _oauth.Get(path, token)).StatusCode.Should().Be(HttpStatusCode.Forbidden, path);

            // Listed, whatever the case of the address
            (await _oauth.Get("/api/v1/apps", allowed.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await _fixture.UserB.Http.GetAsync("/api/_oauth/grants")).StatusCode.Should().Be(HttpStatusCode.OK);
            await _oauth.Connect(_fixture.UserB);

            // Signed out is still a 401, which is what sends the consent page to the sign-in
            (await _fixture.CreateClient().GetAsync("/api/_oauth/consent")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
        finally
        {
            list.SetValue(env, everyone);
        }

        (await _oauth.Get("/api/v1/apps", service.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // A client that was fixed, but polls on without waiting, has to get out of the slow-down
    [Fact]
    public async Task Requests_For_A_Readable_App_Do_Not_Prolong_A_Slow_Down()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var other = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var tokens = await _oauth.ClientCredentials(clientId, secret);

        for (var i = 0; i < 20; i++)
            await _oauth.Get($"/api/v1/apps/{other.Id}/metrics", tokens.AccessToken);

        var first = await _oauth.Get($"/api/v1/apps/{app.Id}/metrics", tokens.AccessToken);
        first.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        await Task.Delay(1100);

        // Also when the gate loads the grant again, with the denials on it
        _fixture.GetService<IMemoryCache>().Remove(Aptabase.Features.QueryApi.QueryApiGate.GrantCacheKey(clientId));
        HttpResponseMessage last = first;
        for (var i = 0; i < 25; i++)
            last = await _oauth.Get($"/api/v1/apps/{app.Id}/metrics", tokens.AccessToken);

        last.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        last.Headers.RetryAfter!.Delta.Should().BeLessThan(first.Headers.RetryAfter!.Delta!.Value);

        using var cn = _fixture.GetService<IDbContext>().Connection;
        (await cn.ExecuteScalarAsync<int>("SELECT denied_count FROM oauth_grants WHERE id = @clientId", new { clientId })).Should().Be(20);
    }

    [Fact]
    public async Task A_Backend_Failure_Is_A_503_And_Costs_Nothing()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var tokens = await _oauth.ClientCredentials(clientId, secret);

        var backend = new FailingQueryClient();
        using var factory = new CustomWebApplicationFactory<Program>();
        using var broken = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IQueryClient>();
            s.AddSingleton<IQueryClient>(backend);
        }));
        var client = new OAuthTestClient(broken.CreateClient());

        foreach (var failure in new Exception[]
        {
            new HttpRequestException("bad token", null, HttpStatusCode.Unauthorized),
            new HttpRequestException("no access", null, HttpStatusCode.Forbidden),
            new HttpRequestException("rate limited", null, HttpStatusCode.TooManyRequests),
            new TaskCanceledException("timeout"),
        })
        {
            backend.Failure = failure;
            var response = await client.Get($"/api/v1/apps/{app.Id}/metrics", tokens.AccessToken);

            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, failure.Message);
            response.Headers.RetryAfter.Should().NotBeNull();
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString().Should().Be("unavailable");
        }

        using var cn = _fixture.GetService<IDbContext>().Connection;
        (await cn.ExecuteScalarAsync<long>("SELECT SUM(requests) FROM query_api_usage WHERE app_id = @appId", new { appId = app.Id })).Should().Be(0);
    }

    private class FailingQueryClient : IQueryClient
    {
        public Exception Failure { get; set; } = new HttpRequestException();

        public Task<IEnumerable<T>> NamedQueryAsync<T>(string name, object args, CancellationToken cancellationToken) => Task.FromException<IEnumerable<T>>(Failure);
        public Task<T> NamedQuerySingleAsync<T>(string name, object args, CancellationToken cancellationToken) where T : new() => Task.FromException<T>(Failure);
        public Task<Stream> StreamResponseAsync(string query, CancellationToken cancellationToken) => Task.FromException<Stream>(Failure);
        public Task<QueryResponse<T>> QueryApiAsync<T>(string name, IReadOnlyDictionary<string, string?> args, CancellationToken cancellationToken) => Task.FromException<QueryResponse<T>>(Failure);
    }

    [Fact]
    public async Task Token_For_The_Mcp_Resource_Is_Not_Valid_On_The_Rest_Api()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);

        var mcpOnly = await _oauth.ClientCredentials(clientId, secret, OAuthTestClient.Origin + "/mcp");
        var origin = await _oauth.ClientCredentials(clientId, secret, OAuthTestClient.Origin + "/");

        (await _oauth.Get("/api/v1/apps", mcpOnly.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _oauth.Get("/api/v1/apps", origin.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _oauth.ClientCredentialsRaw(clientId, secret, "https://elsewhere.example")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task User_Grant_Follows_Live_Sharing_Not_The_Stored_List()
    {
        var owned = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var shared = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        await _fixture.UserA.ShareApp(shared.Id, _fixture.UserB.Email);

        // B picks both apps explicitly, so the shared one is stored in the grant
        var tokens = await _oauth.Connect(_fixture.UserB, appIds: [owned.Id, shared.Id]);

        var before = await _oauth.GetJson("/api/v1/apps", tokens.AccessToken);
        before.GetProperty("data").EnumerateArray().Select(a => a.GetProperty("id").GetString()).Should().BeEquivalentTo([owned.Id, shared.Id]);

        (await _fixture.UserA.Http.DeleteAsync($"/api/_apps/{shared.Id}/shares/{Uri.EscapeDataString(_fixture.UserB.Email)}")).StatusCode.Should().Be(HttpStatusCode.OK);

        // The grant still lists the app. It must be invisible, not merely unqueryable.
        var after = await _oauth.GetJson("/api/v1/apps", tokens.AccessToken);
        after.GetProperty("data").EnumerateArray().Select(a => a.GetProperty("id").GetString()).Should().Equal(owned.Id);
        (await _oauth.Get($"/api/v1/apps/{shared.Id}/metrics", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var grants = await _fixture.UserB.Http.GetFromJsonAsync<JsonElement>("/api/_oauth/grants");
        grants.ToString().Should().NotContain(shared.Name);
    }

    [Fact]
    public async Task Deleted_App_Is_Forbidden()
    {
        var app = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var tokens = await _oauth.Connect(_fixture.UserB);

        await _fixture.UserB.DeleteApp(app.Id);

        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Sessions_Need_The_Sessions_Scope()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (statsId, statsSecret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var stats = await _oauth.ClientCredentials(statsId, statsSecret);

        var response = await _oauth.Get($"/api/v1/apps/{app.Id}/sessions?live=true", stats.AccessToken);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var challenge = response.Headers.WwwAuthenticate.ToString();
        challenge.Should().Contain("error=\"insufficient_scope\"");
        challenge.Should().Contain("scope=\"sessions:read\"");
    }

    [Theory]
    [InlineData("metrics?period=nope")]
    [InlineData("metrics?from=2026-01-01")]
    [InlineData("metrics?from=2026-02-01&to=2026-01-01")]
    [InlineData("metrics?period=7d&from=2026-01-01&to=2026-01-02")]
    [InlineData("metrics?period=30d&granularity=hour")]
    [InlineData("metrics?build_mode=staging")]
    [InlineData("metrics?country_code=US,DE")]
    [InlineData("metrics?period=90d")]
    [InlineData("metrics?period=all")]
    [InlineData("breakdown?dimension=user_id")]
    [InlineData("breakdown")]
    [InlineData("breakdown?dimension=country&metric=revenue")]
    [InlineData("breakdown?dimension=country&limit=1000")]
    [InlineData("breakdown?dimension=app_build_number&period=30d")]
    [InlineData("event-props")]
    public async Task Invalid_Requests_Are_400_Before_Any_Query(string query)
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var tokens = await _oauth.ClientCredentials(clientId, secret);

        var response = await _oauth.Get($"/api/v1/apps/{app.Id}/{query}", tokens.AccessToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Every_Endpoint_Answers_For_An_Authorized_App()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id, "stats:read sessions:read");
        var tokens = await _oauth.ClientCredentials(clientId, secret);

        foreach (var path in new[]
        {
            "metrics", "metrics?build_mode=debug", "metrics?from=2026-11-01T00:00:00Z&to=2026-11-02T00:00:00Z",
            "timeseries?period=7d", "timeseries?period=24h",
            "breakdown?dimension=country", "breakdown?dimension=event&metric=events&limit=5", "breakdown?dimension=app_build_number&period=24h",
            "event-props?event_name=app_started",
            "sessions?live=true", "sessions?period=7d", "sessions/00000000-0000-0000-0000-000000000000",
            "usage",
        })
        {
            var response = await _oauth.Get($"/api/v1/apps/{app.Id}/{path}", tokens.AccessToken);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"{path}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    [Fact]
    public async Task Session_Listing_Describes_Its_Window_Without_A_Granularity()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id, "stats:read sessions:read");
        var tokens = await _oauth.ClientCredentials(clientId, secret);

        var sessions = await _oauth.GetJson($"/api/v1/apps/{app.Id}/sessions?period=24h", tokens.AccessToken);

        sessions.GetProperty("window").TryGetProperty("from", out _).Should().BeTrue();
        sessions.GetProperty("window").TryGetProperty("granularity", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Injection_Attempts_In_Filters_Stay_Inside_String_Literals()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var tokens = await _oauth.ClientCredentials(clientId, secret);
        var payload = Uri.EscapeDataString("x' OR app_id != '");

        var response = await _oauth.Get($"/api/v1/apps/{app.Id}/metrics?event_name={payload}", tokens.AccessToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("events").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Monthly_Allowance_Is_Exact_And_Cache_Hits_Are_Free()
    {
        var app = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserB, app.Id);
        var tokens = await _oauth.ClientCredentials(clientId, secret);
        var ownerId = await OwnerOf(app.Id);

        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics?period=7d", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Put the owner one request short of the Free allowance of 1,000
        using (var cn = _fixture.GetService<IDbContext>().Connection)
            await cn.ExecuteAsync(
                "UPDATE query_api_usage SET requests = 999 - (SELECT COALESCE(SUM(requests), 0) FROM query_api_usage WHERE owner_id = @ownerId AND grant_id <> @clientId) WHERE grant_id = @clientId",
                new { ownerId, clientId });

        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics?period=14d", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        var refused = await _oauth.Get($"/api/v1/apps/{app.Id}/metrics?period=30d", tokens.AccessToken);
        refused.StatusCode.Should().Be((HttpStatusCode)429);
        refused.Headers.RetryAfter.Should().NotBeNull();
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("error").GetString().Should().Be("quota_exceeded");
        body.GetProperty("allowance").GetInt64().Should().Be(1_000);
        body.GetProperty("remaining").GetInt64().Should().Be(0);

        // A question somebody asked in the last few minutes is still answered, and not counted
        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics?period=7d", tokens.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        using (var cn = _fixture.GetService<IDbContext>().Connection)
        {
            var total = await cn.ExecuteScalarAsync<long>("SELECT SUM(requests) FROM query_api_usage WHERE owner_id = @ownerId", new { ownerId });
            var rejected = await cn.ExecuteScalarAsync<long>("SELECT SUM(rejected) FROM query_api_usage WHERE owner_id = @ownerId", new { ownerId });
            total.Should().Be(1_000);
            rejected.Should().Be(1);
            await cn.ExecuteAsync("UPDATE query_api_usage SET requests = 0 WHERE owner_id = @ownerId", new { ownerId });
        }
    }

    [Fact]
    public async Task Usage_Is_Visible_To_Readers_Without_Collaborator_Emails()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        await _fixture.UserA.ShareApp(app.Id, _fixture.UserB.Email);
        var (clientId, secret) = await OAuthTestClient.CreateServiceClient(_fixture.UserA, app.Id);
        var service = await _oauth.ClientCredentials(clientId, secret);
        var userGrant = await _oauth.Connect(_fixture.UserA, appIds: [app.Id]);

        (await _oauth.Get($"/api/v1/apps/{app.Id}/metrics?period=7d", service.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _oauth.Get($"/api/v1/apps/{app.Id}/timeseries?period=7d", userGrant.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

        var asOwner = await _fixture.UserA.Http.GetFromJsonAsync<JsonElement>($"/api/_apps/{app.Id}/api-usage");
        asOwner.GetProperty("isOwner").GetBoolean().Should().BeTrue();
        asOwner.GetProperty("clients").GetArrayLength().Should().Be(2);
        asOwner.GetProperty("allowance").GetInt64().Should().Be(1_000);

        var asShared = await _fixture.UserB.Http.GetAsync($"/api/_apps/{app.Id}/api-usage");
        asShared.StatusCode.Should().Be(HttpStatusCode.OK);
        var sharedBody = await asShared.Content.ReadAsStringAsync();
        sharedBody.Should().NotContain(_fixture.UserA.Email);
        sharedBody.Should().Contain("Jon Snow");
        sharedBody.Should().NotContain("Free");

        // The tool reports the same numbers the page does
        var usage = await _oauth.GetJson($"/api/v1/apps/{app.Id}/usage", service.AccessToken);
        usage.GetProperty("data").GetProperty("api").GetProperty("allowance").GetInt64().Should().Be(1_000);
        usage.GetProperty("data").GetProperty("api").GetProperty("app_requests_this_month").GetInt64().Should().BeGreaterThanOrEqualTo(2);

        var stranger = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        (await _fixture.UserA.Http.GetAsync($"/api/_apps/{stranger.Id}/api-usage")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task OpenApi_Document_Is_Public_And_Lists_Only_V1()
    {
        var doc = await _fixture.CreateClient().GetFromJsonAsync<JsonElement>("/api/v1/openapi.json");

        var paths = doc.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToArray();
        paths.Should().Contain("/api/v1/apps/{appId}/metrics");
        paths.Should().OnlyContain(p => p.StartsWith("/api/v1/"));
        doc.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("oauth2", out _).Should().BeTrue();

        // Each operation names the scope it really checks
        string[] ScopesOf(JsonElement security) => security[0].GetProperty("oauth2").EnumerateArray().Select(s => s.GetString()!).ToArray();
        ScopesOf(doc.GetProperty("security")).Should().Equal("stats:read");
        foreach (var path in paths)
        {
            var get = doc.GetProperty("paths").GetProperty(path).GetProperty("get");
            if (path.Contains("/sessions"))
                ScopesOf(get.GetProperty("security")).Should().Equal(["sessions:read"], path);
            else
                get.TryGetProperty("security", out _).Should().BeFalse(path);
        }
    }

    private async Task<string> OwnerOf(string appId)
    {
        using var cn = _fixture.GetService<IDbContext>().Connection;
        return (await cn.ExecuteScalarAsync<string>("SELECT owner_id FROM apps WHERE id = @appId", new { appId }))!;
    }
}

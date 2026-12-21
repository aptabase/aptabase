using System.Text.Json;
using Aptabase.Features.Ingestion;
using Aptabase.Features.Ingestion.Buffer;
using Aptabase.Features.OAuth;
using Aptabase.Features.QueryApi;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aptabase.UnitTests.Features.QueryApi;

public class QueryApiUsageTests
{
    private static readonly QueryApiUsageOptions On = new("A-DEV-0000000000", true);
    private static readonly QueryApiUsageOptions Off = new(null, false);

    private static QueryApiPrincipal Principal(string clientId, string kind = OAuthGrant.KindUser, string transport = QueryApiPrincipal.TransportMcp, string clientName = "")
        => new(new OAuthGrant { Id = "grant", Kind = kind, ClientId = clientId, ClientName = clientName, SubjectId = "user" }) { Transport = transport };

    private static readonly QueryApiPrincipal Claude = Principal("https://claude.ai/oauth/mcp-oauth-client-metadata");

    private class FakeApps : IIngestionCache
    {
        public CachedApplication App { get; set; } = CachedApplication.Empty;
        public bool Fail { get; set; }

        public Task<CachedApplication> FindByAppKey(string appKey, CancellationToken cancellationToken)
            => Fail ? throw new InvalidOperationException("database down") : Task.FromResult(App);
    }

    private static CachedApplication App(string id)
        => new(new Aptabase.Features.Apps.Application { Id = id });

    private static QueryApiUsageReporter Reporter(QueryApiUsageTracker tracker, QueryApiUsageOptions options, IEventBuffer buffer, IIngestionCache apps)
        => new(tracker, options, buffer, apps, NullLogger<QueryApiUsageReporter>.Instance);

    [Fact]
    public void Requests_of_the_same_kind_become_one_count()
    {
        var tracker = new QueryApiUsageTracker(On);

        for (var i = 0; i < 500; i++)
            tracker.Record(Claude, "metrics", "ok", QueryApiTier.Growth);
        tracker.Record(Claude, "metrics", "cached", QueryApiTier.Growth);
        tracker.Record(Claude, "apps", "ok", null);

        var counts = tracker.Drain();

        counts.Should().HaveCount(3);
        counts[new QueryApiUsageKey("Claude", "user", "mcp", "metrics", "ok", "Growth")].Should().Be(500);
        counts[new QueryApiUsageKey("Claude", "user", "mcp", "metrics", "cached", "Growth")].Should().Be(1);
        counts[new QueryApiUsageKey("Claude", "user", "mcp", "apps", "ok", QueryApiUsageTracker.NoTier)].Should().Be(1);
    }

    [Fact]
    public void Draining_starts_again_from_zero()
    {
        var tracker = new QueryApiUsageTracker(On);
        tracker.Record(Claude, "metrics", "ok", QueryApiTier.Free);

        tracker.Drain().Should().HaveCount(1);
        tracker.Drain().Should().BeEmpty();
    }

    [Fact]
    public void Nothing_is_counted_without_an_app_key()
    {
        var tracker = new QueryApiUsageTracker(Off);
        tracker.Record(Claude, "metrics", "ok", QueryApiTier.Free);

        tracker.Drain().Should().BeEmpty();
    }

    [Fact]
    public void Concurrent_requests_are_all_counted()
    {
        var tracker = new QueryApiUsageTracker(On);

        Parallel.For(0, 10_000, _ => tracker.Record(Claude, "metrics", "ok", QueryApiTier.Free));

        tracker.Drain().Values.Sum().Should().Be(10_000);
    }

    [Theory]
    [InlineData("cursor", "Cursor")]
    [InlineData("https://claude.ai/oauth/claude-code-client-metadata", "Claude Code")]
    [InlineData("https://claude.ai/oauth/mcp-oauth-client-metadata", "Claude")]
    [InlineData("https://chatgpt.com/oauth/client.json", "ChatGPT")]
    [InlineData("https://chatgpt.com/oauth/codex/client.json", "Codex")]
    public void Clients_we_know_are_named(string clientId, string expected)
        => QueryApiUsageTracker.ClientLabel(Principal(clientId).Grant).Should().Be(expected);

    [Fact]
    public void A_client_we_do_not_know_is_never_named_after_itself()
    {
        var grant = Principal("https://example.com/client.json", clientName: "Claude").Grant;

        QueryApiUsageTracker.ClientLabel(grant).Should().Be(QueryApiUsageTracker.OtherClient);
    }

    [Fact]
    public void A_service_client_is_never_named_after_what_its_owner_called_it()
    {
        var tracker = new QueryApiUsageTracker(On);
        tracker.Record(Principal("grant", OAuthGrant.KindService, QueryApiPrincipal.TransportRest, "Jane's Grafana"), "timeseries", "ok", QueryApiTier.Scale);

        tracker.Drain().Keys.Single().Should().Be(new QueryApiUsageKey("service", "service", "rest", "timeseries", "ok", "Scale"));
    }

    [Fact]
    public async Task A_flush_puts_one_event_per_kind_of_request_into_the_buffer()
    {
        var tracker = new QueryApiUsageTracker(On);
        var buffer = new InMemoryEventBuffer();
        var reporter = Reporter(tracker, On, buffer, new FakeApps { App = App("self") });

        for (var i = 0; i < 42; i++)
            tracker.Record(Claude, "breakdown", "ok", QueryApiTier.Starter);
        tracker.Record(Claude, "breakdown", "quota_exceeded", QueryApiTier.Starter);

        (await reporter.FlushAsync(CancellationToken.None)).Should().Be(2);

        var events = buffer.TakeAll();
        events.Should().HaveCount(2);
        events.Should().OnlyContain(e => e.AppId == "self" && e.EventName == "query_api_request" && e.IsDebug && e.ClientIpAddress == "");
        events.Select(e => e.SessionId).Distinct().Should().HaveCount(1);

        var ok = events.Single(e => e.StringProps.Contains("\"ok\""));
        var props = JsonSerializer.Deserialize<Dictionary<string, string>>(ok.StringProps)!;
        props.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["client"] = "Claude",
            ["endpoint"] = "breakdown",
            ["kind"] = "user",
            ["outcome"] = "ok",
            ["tier"] = "Starter",
            ["transport"] = "mcp",
        });
        JsonSerializer.Deserialize<Dictionary<string, long>>(ok.NumericProps)!["count"].Should().Be(42);

        // Nothing is left to send twice
        (await reporter.FlushAsync(CancellationToken.None)).Should().Be(0);
        buffer.TakeAll().Should().BeEmpty();
    }

    [Fact]
    public async Task Counts_survive_a_failed_lookup_of_our_own_app()
    {
        var tracker = new QueryApiUsageTracker(On);
        var buffer = new InMemoryEventBuffer();
        var apps = new FakeApps { App = App("self"), Fail = true };
        var reporter = Reporter(tracker, On, buffer, apps);

        tracker.Record(Claude, "metrics", "ok", QueryApiTier.Free);

        (await reporter.FlushAsync(CancellationToken.None)).Should().Be(0);
        buffer.TakeAll().Should().BeEmpty();

        apps.Fail = false;
        (await reporter.FlushAsync(CancellationToken.None)).Should().Be(1);
    }

    [Fact]
    public async Task Nothing_is_sent_when_our_own_app_does_not_exist()
    {
        var tracker = new QueryApiUsageTracker(On);
        var buffer = new InMemoryEventBuffer();
        var reporter = Reporter(tracker, On, buffer, new FakeApps());

        tracker.Record(Claude, "metrics", "ok", QueryApiTier.Free);

        (await reporter.FlushAsync(CancellationToken.None)).Should().Be(0);
        buffer.TakeAll().Should().BeEmpty();
    }

    [Theory]
    [InlineData("A-EU-0000000001", "EU", false, true)]
    [InlineData("A-DEV-0000000000", "DEV", true, true)]
    [InlineData("A-SH-0000000001", "SH", false, true)]
    [InlineData("", "EU", false, false)]
    [InlineData("", "US", false, false)]
    [InlineData("", "DEV", true, false)]
    public void Usage_is_reported_only_when_an_app_key_is_configured(string appKey, string region, bool isDevelopment, bool enabled)
    {
        var env = (Aptabase.Features.EnvSettings)Activator.CreateInstance(typeof(Aptabase.Features.EnvSettings), nonPublic: true)!;
        typeof(Aptabase.Features.EnvSettings).GetProperty(nameof(Aptabase.Features.EnvSettings.QueryApiUsageAppKey))!.SetValue(env, appKey);
        typeof(Aptabase.Features.EnvSettings).GetProperty(nameof(Aptabase.Features.EnvSettings.Region))!.SetValue(env, region);
        typeof(Aptabase.Features.EnvSettings).GetProperty(nameof(Aptabase.Features.EnvSettings.IsDevelopment))!.SetValue(env, isDevelopment);

        var options = QueryApiUsageOptions.From(env);

        options.Enabled.Should().Be(enabled);
        options.AppKey.Should().Be(enabled ? appKey : null);
        options.IsDebug.Should().Be(isDevelopment, "development builds report as debug");
    }
}

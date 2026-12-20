using Aptabase.Features;
using Aptabase.Features.QueryApi;
using Aptabase.Features.Billing;
using Aptabase.Features.Stats;
using AwesomeAssertions;
using Xunit;

namespace Aptabase.UnitTests.Features.QueryApi;

public class QueryApiRulesTests
{
    private static readonly DateTime Now = new(2026, 11, 14, 10, 7, 33, DateTimeKind.Utc);

    // Development variant ids from Subscription.cs: 85183 = 200k, 85187 = 5M, 85192 = 30M
    [Theory]
    [InlineData(85183L, "Starter")]
    [InlineData(85185L, "Starter")]
    [InlineData(85187L, "Growth")]
    [InlineData(85190L, "Growth")]
    [InlineData(85192L, "Scale")]
    [InlineData(103481L, "Scale")]
    public void Tier_follows_the_plan_billing_resolved(long variantId, string expected)
    {
        QueryApiTier.FromPlan(SubscriptionPlan.GetByVariantId(variantId)).Name.Should().Be(expected);
    }

    [Fact]
    public void Free_plan_and_free_trial_are_the_free_tier()
    {
        var freePlan = SubscriptionPlan.GetFreeVariant(new FreeSubscription { FreeQuota = 20_000 });
        var trial = SubscriptionPlan.GetFreeVariant(new FreeSubscription { FreeTrialEndsAt = Now.AddDays(10) });

        QueryApiTier.FromPlan(trial).Should().Be(QueryApiTier.Free);

        var tier = QueryApiTier.FromPlan(freePlan);
        tier.Should().Be(QueryApiTier.Free);
        tier.MonthlyRequests.Should().Be(1_000);
        tier.MaxWindowDays.Should().Be(30);
        tier.MaxServiceClients.Should().Be(1);
    }

    private static (QueryApiWindow? Window, QueryApiError? Error) Resolve(StatsRequest request, int? maxDays = null)
        => QueryApiValidation.ResolveWindow(request, Now, maxDays);

    [Fact]
    public void Default_period_is_the_last_24_hours_anchored_to_five_minutes()
    {
        var (window, error) = Resolve(new StatsRequest());

        error.Should().BeNull();
        window!.To.Should().Be(new DateTime(2026, 11, 14, 10, 5, 0, DateTimeKind.Utc));
        window.From.Should().Be(new DateTime(2026, 11, 13, 10, 5, 0, DateTimeKind.Utc));
        window.Granularity.Should().Be(GranularityEnum.Hour);
    }

    [Theory]
    [InlineData("7d", GranularityEnum.Day)]
    [InlineData("30d", GranularityEnum.Day)]
    [InlineData("month", GranularityEnum.Day)]
    [InlineData("last-month", GranularityEnum.Day)]
    [InlineData("180d", GranularityEnum.Month)]
    [InlineData("all", GranularityEnum.Month)]
    [InlineData("yesterday", GranularityEnum.Hour)]
    public void Presets_carry_the_dashboard_granularity(string period, GranularityEnum expected)
    {
        Resolve(new StatsRequest { Period = period }).Window!.Granularity.Should().Be(expected);
    }

    // The daily pipes treat a start in the middle of a day differently: some count that whole
    // day, some leave it out. A start at midnight is the only one they all read the same way.
    [Theory]
    [InlineData("7d", 7)]
    [InlineData("14d", 14)]
    [InlineData("30d", 30)]
    [InlineData("90d", 90)]
    [InlineData("180d", 180)]
    [InlineData("365d", 365)]
    public void A_preset_in_days_is_that_many_whole_days_ending_today(string period, int days)
    {
        var window = Resolve(new StatsRequest { Period = period }).Window!;

        window.To.Should().Be(new DateTime(2026, 11, 14, 23, 59, 59, DateTimeKind.Utc));
        window.From.Should().Be(new DateTime(2026, 11, 14, 0, 0, 0, DateTimeKind.Utc).AddDays(-(days - 1)));
        window.From!.Value.TimeOfDay.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void Last_month_is_the_previous_calendar_month()
    {
        var window = Resolve(new StatsRequest { Period = "last-month" }).Window!;

        window.From.Should().Be(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
        window.To.Should().Be(new DateTime(2026, 10, 31, 23, 59, 59, DateTimeKind.Utc));
    }

    [Fact]
    public void Explicit_range_derives_granularity_from_its_length()
    {
        Resolve(new StatsRequest { From = "2026-11-01T00:00:00Z", To = "2026-11-02T00:00:00Z" }).Window!.Granularity.Should().Be(GranularityEnum.Hour);
        Resolve(new StatsRequest { From = "2026-11-01", To = "2026-11-10" }).Window!.Granularity.Should().Be(GranularityEnum.Day);
        Resolve(new StatsRequest { From = "2026-01-01", To = "2026-11-10" }).Window!.Granularity.Should().Be(GranularityEnum.Month);
    }

    [Fact]
    public void Explicit_range_is_read_as_utc_and_offsets_are_converted()
    {
        var window = Resolve(new StatsRequest { From = "2026-11-01T02:00:00+02:00", To = "2026-11-01T12:00:00" }).Window!;

        window.FromArg.Should().Be("2026-11-01 00:00:00");
        window.ToArg.Should().Be("2026-11-01 12:00:00");
    }

    [Theory]
    [InlineData("7d", "hour", true)]
    [InlineData("14d", "hour", false)]
    [InlineData("24h", "day", true)]
    [InlineData("30d", "month", true)]
    [InlineData("30d", "minute", false)]
    [InlineData("30d", "7", false)]
    public void Hourly_buckets_are_only_for_short_windows(string period, string granularity, bool allowed)
    {
        var (window, error) = Resolve(new StatsRequest { Period = period, Granularity = granularity });

        (window is not null).Should().Be(allowed);
        (error is null).Should().Be(allowed);
    }

    [Theory]
    [InlineData("30d", 30, true)]
    [InlineData("month", 30, true)]        // a 31-day month still fits a 30-day cap
    [InlineData("last-month", 30, true)]
    [InlineData("90d", 30, false)]
    [InlineData("90d", 90, true)]
    [InlineData("365d", 365, true)]
    [InlineData("all", 365, false)]
    public void Window_is_capped_by_the_owners_plan(string period, int maxDays, bool allowed)
    {
        (Resolve(new StatsRequest { Period = period }, maxDays).Error is null).Should().Be(allowed);
    }

    [Fact]
    public void Unlimited_plan_may_query_everything()
    {
        var window = Resolve(new StatsRequest { Period = "all" }, null).Window!;

        window.From.Should().BeNull();
        window.FromArg.Should().BeNull();
    }

    [Theory]
    [InlineData("nope", null, null)]
    [InlineData(null, "2026-11-01", null)]
    [InlineData(null, "2026-11-02", "2026-11-01")]
    [InlineData("7d", "2026-11-01", "2026-11-02")]
    [InlineData(null, "yesterday-ish", "2026-11-02")]
    public void Malformed_windows_are_refused(string? period, string? from, string? to)
    {
        var (window, error) = Resolve(new StatsRequest { Period = period, From = from, To = to });

        window.Should().BeNull();
        error!.Status.Should().Be(400);
    }

    [Fact]
    public void Filters_refuse_commas_and_long_values()
    {
        QueryApiValidation.ValidateFilters(new StatsRequest { CountryCode = "US", EventName = "it's fine" }).Should().BeNull();
        QueryApiValidation.ValidateFilters(new StatsRequest { CountryCode = "US,DE" }).Should().NotBeNull();
        QueryApiValidation.ValidateFilters(new StatsRequest { EventName = new string('x', 201) }).Should().NotBeNull();
    }

    [Theory]
    [InlineData("from and to must both be ISO 8601 date-times.", "startDate and endDate must both be ISO 8601 date-times.")]
    [InlineData("Use either period or from and to, not both.", "Use either period or startDate and endDate, not both.")]
    [InlineData("to must be later than from.", "endDate must be later than startDate.")]
    [InlineData("country_code must be a single value, commas are not supported.", "countryCode must be a single value, commas are not supported.")]
    [InlineData("build_mode must be release or debug.", "buildMode must be release or debug.")]
    [InlineData("event_name is required.", "eventName is required.")]
    [InlineData("app_version is too long.", "appVersion is too long.")]
    [InlineData("The app_build_number dimension needs hourly granularity.", "The app_build_number dimension needs hourly granularity.")]
    [InlineData("dimension must be one of: country, region, os, os_version, device, app_version, app_build_number, event.", "dimension must be one of: country, region, os, os_version, device, app_version, app_build_number, event.")]
    public void Mcp_errors_name_the_tool_arguments_not_the_rest_parameters(string rest, string expected)
    {
        McpTools.UseToolArgumentNames(rest).Should().Be(expected);
    }

    [Fact]
    public void Dimensions_map_to_a_fixed_set_of_columns()
    {
        QueryApiValidation.Dimensions.Values.Should().BeEquivalentTo(
            ["country_code", "region_name", "os_name", "os_version", "device_model", "app_version", "app_build_number", "event_name"]);
        QueryApiValidation.Dimensions.ContainsKey("user_id").Should().BeFalse();
        QueryApiValidation.Dimensions.ContainsKey("Country").Should().BeFalse();
    }

    [Fact]
    public void Billing_pipes_are_not_reachable_from_the_query_api()
    {
        QueryApiService.AllowedPipes.Should().NotContain(p => p.Contains("billing"));
        QueryApiService.AllowedPipes.Should().NotContain("live_geo__v1");
        QueryApiService.AllowedPipes.Should().HaveCount(8);
    }

    [Fact]
    public void Cache_key_keeps_a_filter_value_from_posing_as_another_filter()
    {
        // The value of one filter spells out a second one...
        var forged = QueryApiService.CacheKey("app1", "metrics", new Dictionary<string, string?>
        {
            ["app_id"] = "app1",
            ["device_model"] = "X&event_name=Foo",
            ["event_name"] = null,
            ["os_name"] = "iOS",
        });

        // ...which must not be the entry of the query that really has both
        var honest = QueryApiService.CacheKey("app1", "metrics", new Dictionary<string, string?>
        {
            ["app_id"] = "app1",
            ["device_model"] = "X",
            ["event_name"] = "Foo",
            ["os_name"] = "iOS",
        });

        forged.Should().NotBe(honest);
        honest.Should().Be("query-api:app1:metrics:app_id=app1&device_model=X&event_name=Foo&os_name=iOS");
    }

    [Fact]
    public void Cache_key_does_not_depend_on_argument_order_and_skips_unset_filters()
    {
        var a = QueryApiService.CacheKey("app1", "metrics", new Dictionary<string, string?> { ["os_name"] = "iOS", ["country_code"] = "DE", ["event_name"] = null });
        var b = QueryApiService.CacheKey("app1", "metrics", new Dictionary<string, string?> { ["country_code"] = "DE", ["os_name"] = "iOS" });

        a.Should().Be(b);
        QueryApiService.CacheKey("app1", "timeseries", new Dictionary<string, string?> { ["country_code"] = "DE", ["os_name"] = "iOS" }).Should().NotBe(a);
        QueryApiService.CacheKey("app1_DEBUG", "metrics", new Dictionary<string, string?> { ["country_code"] = "DE", ["os_name"] = "iOS" }).Should().NotBe(a);
    }

    [Fact]
    public void Rate_limit_is_per_grant_and_per_minute()
    {
        var limits = new QueryApiLimits();

        Enumerable.Range(0, QueryApiLimits.RequestsPerMinute).All(_ => limits.TryCountRequest("grant-a", out var _)).Should().BeTrue();
        limits.TryCountRequest("grant-a", out var retryAfter).Should().BeFalse();
        retryAfter.Should().BeInRange(1, 60);
        limits.TryCountRequest("grant-b", out _).Should().BeTrue("limits are per grant");
    }

    [Fact]
    public void Protocol_messages_do_not_use_up_the_query_rate_limit()
    {
        var limits = new QueryApiLimits();

        Enumerable.Range(0, QueryApiLimits.RequestsPerMinute).All(_ => limits.TryCountRequest("g", out var _)).Should().BeTrue();
        limits.TryCountRequest("g", out _).Should().BeFalse();

        // A grant that used up its minute can still connect
        Enumerable.Range(0, QueryApiLimits.ProtocolRequestsPerMinute).All(_ => limits.TryCountProtocolRequest("g", out var _)).Should().BeTrue();
        limits.TryCountProtocolRequest("g", out _).Should().BeFalse("a reconnect loop is still stopped");
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""", true, null)]
    [InlineData("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", true, null)]
    [InlineData("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", true, null)]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_metrics","arguments":{}}}""", false, "get_metrics")]
    [InlineData("""{"jsonrpc":"2.0","id":3,"method":"tools/call"}""", false, null)]
    [InlineData("""[{"jsonrpc":"2.0","id":1,"method":"initialize"}]""", false, null)]
    public void Only_a_single_non_tool_message_is_a_protocol_message(string json, bool isProtocol, string? tool)
    {
        var message = QueryApiGate.ClassifyMcpMessage(System.Text.Json.JsonDocument.Parse(json).RootElement);

        message.IsProtocol.Should().Be(isProtocol);
        message.Tool.Should().Be(tool);
    }

    [Fact]
    public void Next_reset_is_the_first_of_next_month_utc()
    {
        QueryApiMetering.NextReset(new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc)).Should().Be(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        QueryApiMetering.NextReset(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)).Should().Be(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Signing_key_is_derived_per_purpose_when_not_configured()
    {
        var authSecret = "qjrp73j3lm3ypZgR07sC9XfviHFP9CensnwEJouYEZw="u8.ToArray();

        var signing = EnvSettings.ResolveOAuthSigningKey("", authSecret);
        var consent = EnvSettings.DeriveKey(authSecret, "aptabase-oauth-consent-v1");

        signing.Should().HaveCount(32);
        signing.Should().NotEqual(authSecret);
        signing.Should().NotEqual(consent);
        signing.Should().Equal(EnvSettings.ResolveOAuthSigningKey("  ", authSecret));
    }

    [Fact]
    public void Configured_signing_secret_is_used_and_must_be_long_enough()
    {
        var authSecret = "qjrp73j3lm3ypZgR07sC9XfviHFP9CensnwEJouYEZw="u8.ToArray();
        const string configured = "9b0e6f0c2d0b4b0f8f3f5d7a6c1e2b3a4d5e6f70";

        EnvSettings.ResolveOAuthSigningKey(configured, authSecret).Should().Equal(System.Text.Encoding.ASCII.GetBytes(configured));

        var act = () => EnvSettings.ResolveOAuthSigningKey("too-short", authSecret);
        act.Should().Throw<Exception>().WithMessage("*OAUTH_SIGNING_SECRET*");
    }
}

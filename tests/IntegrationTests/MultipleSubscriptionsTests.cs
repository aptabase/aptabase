using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aptabase.Data;
using Aptabase.Features.Authentication;
using Aptabase.Features.Billing;
using AwesomeAssertions;
using Dapper;
using Xunit;

namespace Aptabase.IntegrationTests;

// An account that holds two subscriptions at once. The newest row used to decide everything.
[Collection("Integration Tests")]
public class MultipleSubscriptionsTests
{
    private readonly IntegrationTestsFixture _fixture;

    // Development variants from SubscriptionPlan.DevelopmentPlans
    private const int Plan200k = 85183;
    private const int Plan2M = 85185;

    public MultipleSubscriptionsTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task The_subscription_in_effect_decides_the_plan_and_both_are_listed()
    {
        var user = await CurrentUser();
        var activeId = Random.Shared.NextInt64(1_000_000, 9_000_000);
        var cancelledId = activeId + 1;

        try
        {
            await InsertSubscription(activeId, user.Id, Plan200k, "active", daysAgo: 30);
            // Cancelled, and already past the end of its paid period
            await InsertSubscription(cancelledId, user.Id, Plan2M, "cancelled", daysAgo: 1, endsInDays: -1);

            var response = await _fixture.UserB.Get("/api/_billing");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var billing = await response.Content.ReadFromJsonAsync<JsonElement>();

            billing.GetProperty("plan").GetProperty("monthlyEvents").GetInt32().Should().Be(200_000);
            billing.GetProperty("subscription").GetProperty("status").GetString().Should().Be("active");

            var listed = billing.GetProperty("subscriptions").EnumerateArray()
                .ToDictionary(s => long.Parse(s.GetProperty("id").GetString()!), s => s);
            listed.Keys.Should().BeEquivalentTo([activeId, cancelledId]);
            listed[activeId].GetProperty("current").GetBoolean().Should().BeTrue();
            listed[cancelledId].GetProperty("current").GetBoolean().Should().BeFalse();
            listed[cancelledId].GetProperty("monthlyEvents").GetInt32().Should().Be(2_000_000);

            // Someone else's subscription is not reachable through the portal
            var portal = await _fixture.UserA.Post($"/api/_billing/portal?subscriptionId={activeId}", new { });
            portal.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            await DeleteSubscriptions(activeId, cancelledId);
        }
    }

    [Theory]
    // Two active subscriptions: the larger allowance counts
    [InlineData("active", "active", null, Plan2M)]
    // The larger one is cancelled but paid until a later date: it still counts
    [InlineData("active", "cancelled", 10, Plan2M)]
    // The larger one is cancelled and past its end date: the active one counts
    [InlineData("active", "cancelled", -1, Plan200k)]
    // The larger one is not being paid: the active one counts
    [InlineData("active", "past_due", null, Plan200k)]
    // The larger one expired: only the other counts
    [InlineData("active", "expired", -1, Plan200k)]
    public async Task The_overuse_job_sees_the_account_once_with_the_right_plan(string smallStatus, string largeStatus, int? largeEndsInDays, int expectedVariant)
    {
        var user = await CurrentUser();
        var app = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var smallId = Random.Shared.NextInt64(1_000_000, 9_000_000);
        var largeId = smallId + 1;

        try
        {
            await InsertSubscription(smallId, user.Id, Plan200k, smallStatus, daysAgo: 30);
            await InsertSubscription(largeId, user.Id, Plan2M, largeStatus, daysAgo: 1, endsInDays: largeEndsInDays);

            var quotas = await _fixture.GetService<IBillingQueries>().GetUserQuotaForApps([app.Id]);

            var mine = quotas.Where(q => q.Id == user.Id).ToArray();
            mine.Should().HaveCount(1);
            mine[0].VariantID.Should().Be(expectedVariant);
            mine[0].GetQuota().Should().Be(SubscriptionPlan.GetByVariantId(expectedVariant).MonthlyEvents);
        }
        finally
        {
            await DeleteSubscriptions(smallId, largeId);
            await _fixture.UserB.DeleteApp(app.Id);
        }
    }

    private async Task<UserAccount> CurrentUser()
    {
        var me = await _fixture.UserB.Get("/api/_auth/me");
        return (await me.Content.ReadFromJsonAsync<UserAccount>())!;
    }

    private async Task InsertSubscription(long id, string ownerId, int variantId, string status, int daysAgo, int? endsInDays = null)
    {
        using var cn = _fixture.GetService<IDbContext>().Connection;
        await cn.ExecuteAsync(
            @"INSERT INTO subscriptions (id, owner_id, customer_id, product_id, variant_id, status, ends_at, created_at)
              VALUES (@id, @ownerId, '1234', 42, @variantId, @status, now() + make_interval(days => @endsInDays), now() - make_interval(days => @daysAgo))",
            new { id = id.ToString(), ownerId, variantId, status, endsInDays, daysAgo });
    }

    private async Task DeleteSubscriptions(params long[] ids)
    {
        using var cn = _fixture.GetService<IDbContext>().Connection;
        await cn.ExecuteAsync("DELETE FROM subscriptions WHERE id = ANY(@ids)", new { ids = ids.Select(id => id.ToString()).ToArray() });
    }
}

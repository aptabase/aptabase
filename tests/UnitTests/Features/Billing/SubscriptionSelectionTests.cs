using Aptabase.Features.Billing;
using AwesomeAssertions;
using Xunit;

namespace Aptabase.UnitTests.Features.Billing;

public class SubscriptionSelectionTests
{
    // Development variants from SubscriptionPlan.DevelopmentPlans
    private const long Plan200k = 85183;
    private const long Plan2M = 85185;

    private static readonly DateTime Earlier = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Now = new(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Subscription Sub(long id, string status, long variantId, DateTime createdAt, DateTime? endsAt = null) =>
        new() { Id = id.ToString(), Status = status, VariantId = variantId, CreatedAt = createdAt, EndsAt = endsAt };

    private static Subscription? Pick(params Subscription[] subscriptions) =>
        Subscription.PickEffective(subscriptions, Now);

    [Fact]
    public void No_subscriptions_gives_none()
    {
        Pick().Should().BeNull();
    }

    [Fact]
    public void Expired_subscriptions_never_count()
    {
        Pick(Sub(1, "expired", Plan2M, Later)).Should().BeNull();
    }

    [Theory]
    [InlineData("past_due")]
    [InlineData("unpaid")]
    [InlineData("paused")]
    public void A_subscription_in_effect_wins_over_a_larger_one_that_is_not(string otherStatus)
    {
        Pick(Sub(1, "active", Plan200k, Earlier), Sub(2, otherStatus, Plan2M, Later))!.Id.Should().Be("1");
    }

    [Fact]
    public void A_trial_counts_as_in_effect()
    {
        Pick(Sub(1, "past_due", Plan2M, Later), Sub(2, "on_trial", Plan200k, Earlier))!.Id.Should().Be("2");
    }

    // Cancelled but paid until a later date: it still grants its plan, on equal terms with an active one
    [Fact]
    public void A_cancelled_subscription_still_running_competes_like_an_active_one()
    {
        Pick(Sub(1, "active", Plan200k, Earlier), Sub(2, "cancelled", Plan2M, Later, Now.AddDays(10)))!.Id.Should().Be("2");
        Pick(Sub(1, "active", Plan2M, Earlier), Sub(2, "cancelled", Plan200k, Later, Now.AddDays(10)))!.Id.Should().Be("1");
    }

    [Fact]
    public void A_cancelled_subscription_without_an_end_date_is_still_running()
    {
        Pick(Sub(1, "active", Plan200k, Earlier), Sub(2, "cancelled", Plan2M, Later))!.Id.Should().Be("2");
    }

    [Fact]
    public void A_cancelled_subscription_past_its_end_date_loses_to_one_in_effect()
    {
        Pick(Sub(1, "active", Plan200k, Earlier), Sub(2, "cancelled", Plan2M, Later, Now.AddDays(-1)))!.Id.Should().Be("1");
    }

    // As before: an account's only subscription decides its plan whatever its status, short of expired
    [Theory]
    [InlineData("cancelled")]
    [InlineData("past_due")]
    [InlineData("unpaid")]
    [InlineData("paused")]
    public void A_lone_subscription_still_counts(string status)
    {
        Pick(Sub(1, status, Plan200k, Earlier, Now.AddDays(-1)))!.Id.Should().Be("1");
    }

    [Theory]
    [InlineData("active")]
    [InlineData("past_due")]
    public void Between_equals_the_larger_plan_wins(string status)
    {
        Pick(Sub(1, status, Plan2M, Earlier), Sub(2, status, Plan200k, Later))!.Id.Should().Be("1");
    }

    [Fact]
    public void Same_status_and_plan_falls_back_to_the_most_recent()
    {
        Pick(Sub(1, "active", Plan200k, Earlier), Sub(2, "active", Plan200k, Later))!.Id.Should().Be("2");
    }

    [Fact]
    public void An_unknown_variant_ranks_below_a_known_plan()
    {
        Pick(Sub(1, "active", 999, Later), Sub(2, "active", Plan200k, Earlier))!.Id.Should().Be("2");
    }
}

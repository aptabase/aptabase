using System.Text.Json;
using Aptabase.Features.Billing.Stripe;
using AwesomeAssertions;
using Xunit;

namespace Aptabase.UnitTests.Features.Billing;

public class StripeSubscriptionTests
{
    private const long PeriodEnd = 1798761600; // 2027-01-01 00:00:00 UTC

    private static StripeSubscription Parse(string status, string extra = "", string metadata = "{\"user_id\":\"user-1\",\"region\":\"EU\"}")
    {
        var json = $$"""
        {
          "id": "sub_123",
          "object": "subscription",
          "customer": "cus_456",
          "status": "{{status}}",
          "cancel_at_period_end": false,
          "cancel_at": null,
          {{extra}}
          "metadata": {{metadata}},
          "items": { "data": [ {
            "current_period_end": {{PeriodEnd}},
            "price": { "id": "price_789", "metadata": {}, "product": { "id": "prod_1", "metadata": { "ls_variant_id": "103474", "ls_product_id": "95868" } } }
          } ] }
        }
        """;

        // A later property of the same name wins, which lets a test override the defaults above
        var merged = new Dictionary<string, JsonElement>();
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        foreach (var property in doc.RootElement.EnumerateObject())
            merged[property.Name] = property.Value.Clone();

        return StripeSubscription.Parse(JsonSerializer.SerializeToElement(merged));
    }

    [Fact]
    public void Reads_the_ids_the_plan_and_the_owner()
    {
        var sub = Parse("active");

        sub.Id.Should().Be("sub_123");
        sub.CustomerId.Should().Be("cus_456");
        sub.PriceId.Should().Be("price_789");
        sub.VariantId.Should().Be(103474);
        sub.ProductId.Should().Be(95868);
        sub.UserId.Should().Be("user-1");
        sub.Region.Should().Be("EU");
        sub.Status.Should().Be("active");
        sub.EndsAt.Should().BeNull();
    }

    [Theory]
    [InlineData("active", "active")]
    [InlineData("trialing", "on_trial")]
    [InlineData("past_due", "past_due")]
    [InlineData("unpaid", "unpaid")]
    [InlineData("paused", "paused")]
    [InlineData("incomplete", "incomplete")]
    [InlineData("incomplete_expired", "expired")]
    [InlineData("canceled", "expired")]
    public void Translates_the_status(string stripe, string stored)
    {
        Parse(stripe).Status.Should().Be(stored);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("trialing")]
    public void A_cancellation_at_the_end_of_the_period_is_cancelled_until_then(string status)
    {
        var sub = Parse(status, "\"cancel_at_period_end\": true,");

        sub.Status.Should().Be("cancelled");
        sub.EndsAt.Should().Be(DateTimeOffset.FromUnixTimeSeconds(PeriodEnd).UtcDateTime);
    }

    [Fact]
    public void A_cancellation_at_a_date_ends_on_that_date()
    {
        var sub = Parse("active", "\"cancel_at\": 1800000000,");

        sub.Status.Should().Be("cancelled");
        sub.EndsAt.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1800000000).UtcDateTime);
    }

    [Fact]
    public void A_scheduled_cancellation_does_not_revive_a_subscription_that_is_not_paid()
    {
        Parse("past_due", "\"cancel_at_period_end\": true,").Status.Should().Be("past_due");
    }

    [Fact]
    public void A_subscription_whose_payments_are_paused_is_paused()
    {
        Parse("active", "\"pause_collection\": { \"behavior\": \"void\" },").Status.Should().Be("paused");
        Parse("active", "\"pause_collection\": null,").Status.Should().Be("active");
    }

    [Fact]
    public void A_subscription_moved_from_lemonsqueezy_has_no_owner_metadata()
    {
        var sub = Parse("active", metadata: "{}");

        sub.UserId.Should().BeNull();
        sub.Region.Should().BeNull();
    }

    [Fact]
    public void The_plan_comes_from_the_product_whatever_the_price_says()
    {
        // A price added later for a price change carries no metadata, or stale metadata
        using var doc = JsonDocument.Parse("""
        { "id": "sub_1", "status": "active", "customer": "cus_9", "items": { "data": [ { "price": {
            "id": "price_new", "metadata": { "ls_variant_id": "1" },
            "product": { "id": "prod_1", "metadata": { "ls_variant_id": "103475", "ls_product_id": "95868" } } } } ] } }
        """);

        StripeSubscription.Parse(doc.RootElement).VariantId.Should().Be(103475);
    }

    [Fact]
    public void The_price_metadata_is_used_when_the_product_is_not_expanded()
    {
        using var doc = JsonDocument.Parse("""
        { "id": "sub_1", "status": "active", "customer": "cus_9", "items": { "data": [ { "price": {
            "id": "price_1", "product": "prod_1", "metadata": { "ls_variant_id": "103474" } } } ] } }
        """);

        StripeSubscription.Parse(doc.RootElement).VariantId.Should().Be(103474);
    }

    [Fact]
    public void An_expanded_customer_and_a_missing_price_are_tolerated()
    {
        using var doc = JsonDocument.Parse("""{ "id": "sub_1", "status": "active", "customer": { "id": "cus_9" }, "items": { "data": [] } }""");
        var sub = StripeSubscription.Parse(doc.RootElement);

        sub.CustomerId.Should().Be("cus_9");
        sub.VariantId.Should().BeNull();
    }
}

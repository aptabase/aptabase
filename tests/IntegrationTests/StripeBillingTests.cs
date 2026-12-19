using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aptabase.Data;
using Aptabase.Features.Authentication;
using Aptabase.Features.Billing;
using Aptabase.Features.Billing.Stripe;
using AwesomeAssertions;
using Dapper;
using Xunit;

namespace Aptabase.IntegrationTests;

// Subscriptions sold through Stripe: the webhook that stores them, and the checkout and portal
// links. These use the shared user B, and always put it back.
[Collection("Integration Tests")]
public class StripeBillingTests
{
    private readonly IntegrationTestsFixture _fixture;
    private readonly FakeStripeClient _stripe;

    public StripeBillingTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
        _stripe = (FakeStripeClient)_fixture.GetService<IStripeClient>();
    }

    [Fact]
    public async Task A_request_without_a_valid_signature_is_refused()
    {
        var subId = NewSubscriptionId();
        var body = EventBody("customer.subscription.created", subId);

        (await PostEvent(body, signature: null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await PostEvent(body, Sign(body, "whsec_some_other_secret"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // A captured request cannot be replayed later
        var old = DateTimeOffset.UtcNow.AddMinutes(-10);
        (await PostEvent(body, Sign(body, FakeStripeClient.WebhookSecret, old))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // A valid signature of another body does not cover this one
        var signedOther = Sign(EventBody("customer.subscription.created", "sub_other"), FakeStripeClient.WebhookSecret);
        (await PostEvent(body, signedOther)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_subscription_is_stored_updated_and_removed_as_stripe_reports_it()
    {
        var user = await CurrentUser();
        var subId = NewSubscriptionId();

        try
        {
            await SetLock(user.Id, 'O', 'H');
            Stripe(subId, "active", FakeStripeClient.Plan200k, user.Id);
            (await Notify("customer.subscription.created", subId)).StatusCode.Should().Be(HttpStatusCode.OK);

            var stored = await Stored(subId);
            stored!.Provider.Should().Be(BillingProvider.Stripe);
            stored.OwnerId.Should().Be(user.Id);
            stored.CustomerId.Should().Be("cus_test");
            stored.VariantId.Should().Be(FakeStripeClient.Plan200k);
            (await IsLocked(user.Id)).Should().BeFalse();

            var billing = await Billing();
            billing.GetProperty("plan").GetProperty("monthlyEvents").GetInt32().Should().Be(200_000);
            billing.GetProperty("subscriptions")[0].GetProperty("id").GetString().Should().Be(subId);
            billing.GetProperty("planPicker").GetBoolean().Should().BeTrue();

            // The query API sizes its allowance from the same plan. The tier is kept for a minute.
            _fixture.GetService<Microsoft.Extensions.Caching.Memory.IMemoryCache>().Remove($"query-api-tier:{user.Id}");
            var api = await _fixture.UserB.GetJson<JsonElement>("/api/_billing/api-usage");
            api.GetProperty("tier").GetString().Should().Be("Starter");
            api.GetProperty("allowance").GetInt64().Should().Be(5_000);
            _fixture.GetService<Microsoft.Extensions.Caching.Memory.IMemoryCache>().Remove($"query-api-tier:{user.Id}");

            // The event only points at the subscription: what Stripe has now is what is stored,
            // here a switch of plan with a cancellation scheduled
            var endsAt = DateTime.UtcNow.AddDays(20);
            await SetLock(user.Id, 'O', 'H');
            Stripe(subId, "cancelled", FakeStripeClient.Plan2M, user.Id, endsAt);
            (await Notify("customer.subscription.updated", subId)).StatusCode.Should().Be(HttpStatusCode.OK);

            // Cancelling is not a way out of an overuse lock
            (await IsLocked(user.Id)).Should().BeTrue();

            stored = await Stored(subId);
            stored!.Status.Should().Be("cancelled");
            stored.VariantId.Should().Be(FakeStripeClient.Plan2M);
            stored.EndsAt.Should().BeCloseTo(endsAt, TimeSpan.FromSeconds(1));
            (await Billing()).GetProperty("plan").GetProperty("monthlyEvents").GetInt32().Should().Be(2_000_000);

            // It is managed in the Stripe portal of its customer
            var portal = await _fixture.UserB.Post($"/api/_billing/portal?subscriptionId={subId}", new { });
            (await portal.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString().Should().Be("https://portal.stripe.test/cus_test");
            (await _fixture.UserA.Post($"/api/_billing/portal?subscriptionId={subId}", new { })).StatusCode.Should().Be(HttpStatusCode.NotFound);

            // Ended: the row goes, and that does not lift a lock
            await SetLock(user.Id, 'O', 'S');
            Stripe(subId, StripeSubscription.Ended, FakeStripeClient.Plan2M, user.Id);
            (await Notify("customer.subscription.deleted", subId)).StatusCode.Should().Be(HttpStatusCode.OK);

            (await Stored(subId)).Should().BeNull();
            (await IsLocked(user.Id)).Should().BeTrue();
        }
        finally
        {
            await Cleanup(user.Id, subId);
        }
    }

    [Fact]
    public async Task Subscriptions_that_grant_nothing_here_are_not_stored()
    {
        var user = await CurrentUser();
        var subId = NewSubscriptionId();

        try
        {
            await SetLock(user.Id, 'O', 'S');

            // The first payment is still pending
            Stripe(subId, StripeSubscription.Incomplete, FakeStripeClient.Plan200k, user.Id);
            (await Notify("customer.subscription.created", subId)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await Stored(subId)).Should().BeNull();

            // Bought in another region
            Stripe(subId, "active", FakeStripeClient.Plan200k, user.Id, region: "EU");
            (await Notify("customer.subscription.created", subId)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await Stored(subId)).Should().BeNull();

            // Not from our checkout, and not a subscription we know
            Stripe(subId, "active", FakeStripeClient.Plan200k, userId: null, region: null);
            (await Notify("customer.subscription.created", subId)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await Stored(subId)).Should().BeNull();

            // Names a user that does not exist
            Stripe(subId, "active", FakeStripeClient.Plan200k, "no-such-user");
            (await Notify("customer.subscription.created", subId)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await Stored(subId)).Should().BeNull();

            // A price that maps to no plan is an error, so that Stripe sends it again
            Stripe(subId, "active", 999, user.Id);
            (await Notify("customer.subscription.created", subId)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            (await Stored(subId)).Should().BeNull();

            // Past due is stored, and grants nothing
            Stripe(subId, "past_due", FakeStripeClient.Plan200k, user.Id);
            (await Notify("customer.subscription.updated", subId)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await Stored(subId))!.Status.Should().Be("past_due");

            // Events about anything else are acknowledged and ignored
            (await Notify("invoice.paid", subId)).StatusCode.Should().Be(HttpStatusCode.OK);

            (await IsLocked(user.Id)).Should().BeTrue();
        }
        finally
        {
            await Cleanup(user.Id, subId);
        }
    }

    [Fact]
    public async Task The_checkout_opens_for_the_stripe_price_of_the_picked_plan()
    {
        var user = await CurrentUser();
        var subId = NewSubscriptionId();

        try
        {
            var plans = await (await _fixture.UserB.Get("/api/_billing/plans")).Content.ReadFromJsonAsync<JsonElement>();
            plans.EnumerateArray().Select(p => p.GetProperty("variantId").GetInt64())
                .Should().Equal(FakeStripeClient.Plan200k, FakeStripeClient.Plan2M);

            var checkout = await _fixture.UserB.Post($"/api/_billing/checkout?variantId={FakeStripeClient.Plan2M}", new { });
            checkout.StatusCode.Should().Be(HttpStatusCode.OK);
            (await checkout.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString().Should().Be("https://checkout.stripe.test/price_2m");
            _stripe.Checkouts.Should().Contain((user.Id, "price_2m", null));

            // No plan, a plan that does not exist, and a Stripe price that is not a plan
            (await _fixture.UserB.Post("/api/_billing/checkout", new { })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await _fixture.UserB.Post("/api/_billing/checkout?variantId=12345", new { })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await _fixture.UserB.Post("/api/_billing/checkout?variantId=999", new { })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // Once the account has a Stripe subscription, the next checkout reuses its customer
            Stripe(subId, "active", FakeStripeClient.Plan200k, user.Id);
            await Notify("customer.subscription.created", subId);
            await _fixture.UserB.Post($"/api/_billing/checkout?variantId={FakeStripeClient.Plan200k}", new { });
            _stripe.Checkouts.Should().Contain((user.Id, "price_200k", "cus_test"));
        }
        finally
        {
            await Cleanup(user.Id, subId);
        }
    }

    [Theory]
    [InlineData("active", FakeStripeClient.Plan200k, "active", FakeStripeClient.Plan200k, 'O', true)]     // renewal, card update
    [InlineData("cancelled", FakeStripeClient.Plan200k, "active", FakeStripeClient.Plan200k, 'O', true)]  // cancelled, then resumed
    [InlineData("active", FakeStripeClient.Plan200k, "active", FakeStripeClient.Plan2M, 'O', false)]      // upgrade
    [InlineData("active", FakeStripeClient.Plan2M, "active", FakeStripeClient.Plan200k, 'O', true)]       // downgrade
    [InlineData("active", FakeStripeClient.Plan2M, "active", FakeStripeClient.Plan200k, 'T', false)]
    [InlineData("past_due", FakeStripeClient.Plan2M, "active", FakeStripeClient.Plan2M, 'O', false)]      // failed payment went through
    [InlineData("cancelled", FakeStripeClient.Plan200k, "active", FakeStripeClient.Plan200k, 'T', false)] // a trial lock always goes
    public async Task An_overuse_lock_needs_more_than_an_active_subscription(string before, long planBefore, string after, long planAfter, char lockReason, bool staysLocked)
    {
        var user = await CurrentUser();
        var subId = NewSubscriptionId();

        try
        {
            Stripe(subId, before, planBefore, user.Id, before == "cancelled" ? DateTime.UtcNow.AddDays(20) : null);
            (await Notify("customer.subscription.updated", subId)).StatusCode.Should().Be(HttpStatusCode.OK);
            await SetLock(user.Id, lockReason, 'H');
            using var cn = _fixture.GetService<IDbContext>().Connection;
            await cn.ExecuteAsync("UPDATE users SET last_overuse_at = now() WHERE id = @id", new { id = user.Id });

            Stripe(subId, after, planAfter, user.Id);
            (await Notify("customer.subscription.updated", subId)).StatusCode.Should().Be(HttpStatusCode.OK);

            (await IsLocked(user.Id)).Should().Be(staysLocked);
            (await Stored(subId))!.VariantId.Should().Be(planAfter);

            // Only a larger plan wipes the overuse history
            (await cn.QuerySingleAsync<bool>("SELECT last_overuse_at IS NULL FROM users WHERE id = @id", new { id = user.Id })).Should().Be(planAfter > planBefore);
        }
        finally
        {
            await Cleanup(user.Id, subId);
        }
    }

    private static string NewSubscriptionId() => $"sub_test_{Guid.NewGuid():N}";

    // What the fake Stripe returns for the subscription from now on
    private void Stripe(string subId, string status, long variantId, string? userId, DateTime? endsAt = null, string? region = "DEV")
    {
        _stripe.Subscriptions[subId] = new StripeSubscription
        {
            Id = subId,
            CustomerId = "cus_test",
            PriceId = "price_test",
            Status = status,
            EndsAt = endsAt,
            VariantId = variantId,
            ProductId = 42,
            UserId = userId,
            Region = region,
        };
    }

    private Task<HttpResponseMessage> Notify(string eventType, string subId)
    {
        var body = EventBody(eventType, subId);
        return PostEvent(body, Sign(body, FakeStripeClient.WebhookSecret));
    }

    private static string EventBody(string eventType, string subId)
        => "{\"id\":\"evt_test\",\"object\":\"event\",\"type\":\"" + eventType + "\",\"data\":{\"object\":{\"id\":\"" + subId + "\",\"object\":\"subscription\"}}}";

    private static string Sign(string body, string secret, DateTimeOffset? at = null)
    {
        var timestamp = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{timestamp}.{body}"))).ToLowerInvariant();
        return $"t={timestamp},v1={signature}";
    }

    private async Task<HttpResponseMessage> PostEvent(string body, string? signature)
    {
        var content = new StringContent(body, Encoding.UTF8, "application/json");
        if (signature is not null)
            content.Headers.Add("Stripe-Signature", signature);
        return await _fixture.CreateClient().PostAsync("/webhook/stripe", content);
    }

    private async Task<JsonElement> Billing()
    {
        var response = await _fixture.UserB.Get("/api/_billing");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<Subscription?> Stored(string subId)
    {
        using var cn = _fixture.GetService<IDbContext>().Connection;
        return await cn.QueryFirstOrDefaultAsync<Subscription>("SELECT * FROM subscriptions WHERE id = @subId", new { subId });
    }

    private async Task<bool> IsLocked(string userId)
    {
        using var cn = _fixture.GetService<IDbContext>().Connection;
        return await cn.QuerySingleAsync<bool>("SELECT lock_reason IS NOT NULL FROM users WHERE id = @userId", new { userId });
    }

    private async Task SetLock(string userId, char? reason, char? level)
    {
        using var cn = _fixture.GetService<IDbContext>().Connection;
        await cn.ExecuteAsync(
            @"UPDATE users
              SET lock_reason = @reason, lock_level = @level, locked_at = CASE WHEN @reason IS NULL THEN NULL ELSE now() END
              WHERE id = @userId",
            new { userId, reason = reason?.ToString(), level = level?.ToString() });
    }

    private async Task Cleanup(string userId, string subId)
    {
        _stripe.Subscriptions.TryRemove(subId, out _);
        using var cn = _fixture.GetService<IDbContext>().Connection;
        await cn.ExecuteAsync("DELETE FROM subscriptions WHERE id = @subId", new { subId });
        await cn.ExecuteAsync("UPDATE users SET lock_reason = NULL, lock_level = NULL, locked_at = NULL, last_overuse_at = NULL WHERE id = @userId", new { userId });
    }

    private async Task<UserAccount> CurrentUser()
    {
        var me = await _fixture.UserB.Get("/api/_auth/me");
        return (await me.Content.ReadFromJsonAsync<UserAccount>())!;
    }
}

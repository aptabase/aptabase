using System.Collections.Concurrent;
using Aptabase.Features.Authentication;
using Aptabase.Features.Billing.Stripe;

namespace Aptabase.IntegrationTests;

// Stands in for the Stripe API. Tests put the subscriptions "Stripe has" in Subscriptions.
public class FakeStripeClient : IStripeClient
{
    public const string WebhookSecret = "whsec_integration_tests";

    // Development variants from SubscriptionPlan.DevelopmentPlans
    public const long Plan200k = 85183;
    public const long Plan2M = 85185;

    public ConcurrentDictionary<string, StripeSubscription> Subscriptions { get; } = new();
    public ConcurrentQueue<(string UserId, string PriceId, string? CustomerId)> Checkouts { get; } = new();
    // The subscriptions asked to be cancelled, and those "Stripe" fails to cancel
    public ConcurrentQueue<string> Cancelled { get; } = new();
    public ConcurrentDictionary<string, bool> FailingCancels { get; } = new();

    public Task<StripePlan[]> GetPlans(CancellationToken cancellationToken)
    {
        return Task.FromResult(new[]
        {
            new StripePlan("prod_2m", "price_2m", Plan2M, 40),
            new StripePlan("prod_200k", "price_200k", Plan200k, 10),
            // Not a plan Aptabase knows, so never on sale
            new StripePlan("prod_unknown", "price_unknown", 999, 5),
        });
    }

    public Task<string> CreateCheckout(UserIdentity user, string priceId, string? customerId, CancellationToken cancellationToken)
    {
        Checkouts.Enqueue((user.Id, priceId, customerId));
        return Task.FromResult($"https://checkout.stripe.test/{priceId}");
    }

    public Task<string> CreatePortalSession(string customerId, CancellationToken cancellationToken)
    {
        return Task.FromResult($"https://portal.stripe.test/{customerId}");
    }

    public Task<StripeSubscription?> GetSubscription(string subscriptionId, CancellationToken cancellationToken)
    {
        return Task.FromResult(Subscriptions.TryGetValue(subscriptionId, out var sub) ? sub : null);
    }

    public Task CancelSubscription(string subscriptionId, CancellationToken cancellationToken)
    {
        if (FailingCancels.ContainsKey(subscriptionId))
            throw new HttpRequestException("Stripe request failed with status 500");

        Cancelled.Enqueue(subscriptionId);
        return Task.CompletedTask;
    }
}

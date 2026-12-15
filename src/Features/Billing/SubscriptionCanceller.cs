using Aptabase.Features.Authentication;
using Aptabase.Features.Billing.LemonSqueezy;
using Aptabase.Features.Billing.Stripe;

namespace Aptabase.Features.Billing;

public interface ISubscriptionCanceller
{
    // Cancels every subscription the account holds, each at the provider that bills it.
    // True when none of them will be charged again. False when at least one could not be
    // cancelled, in which case the account must be kept: it is the only way left for its
    // owner to reach the billing portal.
    Task<bool> TryCancelAll(UserIdentity user, CancellationToken cancellationToken);
}

public class SubscriptionCanceller : ISubscriptionCanceller
{
    private readonly IBillingQueries _billingQueries;
    private readonly LemonSqueezyClient _lsClient;
    private readonly IStripeClient _stripe;
    private readonly ILogger _logger;

    public SubscriptionCanceller(IBillingQueries billingQueries, LemonSqueezyClient lsClient, IStripeClient stripe, ILogger<SubscriptionCanceller> logger)
    {
        _billingQueries = billingQueries ?? throw new ArgumentNullException(nameof(billingQueries));
        _lsClient = lsClient ?? throw new ArgumentNullException(nameof(lsClient));
        _stripe = stripe ?? throw new ArgumentNullException(nameof(stripe));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<bool> TryCancelAll(UserIdentity user, CancellationToken cancellationToken)
    {
        // Expired ones are left out: nothing is charged for them. Every other one is sent to
        // its provider whatever status is stored here, since the stored status can be behind.
        var subs = await _billingQueries.GetUserSubscriptions(user);
        var cancelledAll = true;

        // Every subscription is tried even after one fails, so as few as possible stay active
        foreach (var sub in subs)
        {
            try
            {
                if (sub.Provider == BillingProvider.Stripe)
                    await _stripe.CancelSubscription(sub.Id, cancellationToken);
                else
                    await _lsClient.CancelSubscription(sub.Id, cancellationToken);

                _logger.LogInformation("Cancelled {Provider} subscription {SubscriptionId} of user {UserId}", sub.Provider, sub.Id, user.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not cancel {Provider} subscription {SubscriptionId} of user {UserId}", sub.Provider, sub.Id, user.Id);
                cancelledAll = false;
            }
        }

        return cancelledAll;
    }
}

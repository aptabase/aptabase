using Aptabase.Data;
using Aptabase.Features.Authentication;
using Aptabase.Features.Billing.LemonSqueezy;
using Aptabase.Features.Billing.Stripe;
using Aptabase.Features.ErrorReporting;
using Aptabase.Features.Stats;
using Microsoft.AspNetCore.Mvc;

namespace Aptabase.Features.Billing;

[ApiController, IsAuthenticated]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class BillingController : Controller
{
    private readonly IQueryClient _queryClient;
    private readonly IBillingQueries _billingQueries;
    private readonly LemonSqueezyClient _lsClient;
    private readonly IStripeClient _stripe;
    private readonly EnvSettings _env;
    private readonly IDbContext _db;

    public BillingController(IBillingQueries billingQueries, LemonSqueezyClient lsClient, IStripeClient stripe, EnvSettings env, IQueryClient queryClient, IDbContext db)
    {
        _stripe = stripe ?? throw new ArgumentNullException(nameof(stripe));
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _billingQueries = billingQueries ?? throw new ArgumentNullException(nameof(billingQueries));
        _lsClient = lsClient ?? throw new ArgumentNullException(nameof(lsClient));
        _queryClient = queryClient ?? throw new ArgumentNullException(nameof(queryClient));
    }

    [HttpGet("/api/_billing")]
    public async Task<IActionResult> BillingState(CancellationToken cancellationToken)
    {
        var user = this.GetCurrentUserIdentity();
        var appIds = await _billingQueries.GetOwnedAppIds(user);

        var usage = await _queryClient.NamedQuerySingleAsync<BillingUsage>("get_billing_usage__v1", new {
            app_ids = appIds,
        }, cancellationToken);

        var subs = await _billingQueries.GetUserSubscriptions(user);
        var sub = Subscription.PickEffective(subs);
        var plan = sub is null
            ? SubscriptionPlan.GetFreeVariant(await _billingQueries.GetUserFreeTierOrTrial(user))
            : SubscriptionPlan.GetByVariantId(sub.VariantId);

        var state = (usage?.Count ?? 0) < plan.MonthlyEvents ? "OK" : "OVERUSE";
        
        return Ok(new
        {
            State = state,
            Usage = usage?.Count ?? 0,
            DateTime.UtcNow.Month,
            DateTime.UtcNow.Year,
            Subscription = sub != null ? new
            {
                sub.Status,
                sub.EndsAt,
            } : null,
            // Every subscription the account holds; Current marks the one the plan comes from
            Subscriptions = subs.Select(s =>
            {
                var subPlan = SubscriptionPlan.FindByVariantId(s.VariantId);
                return new
                {
                    s.Id,
                    s.Status,
                    s.EndsAt,
                    PlanName = subPlan?.Name ?? "Unknown plan",
                    MonthlyEvents = subPlan?.MonthlyEvents ?? 0,
                    MonthlyPrice = subPlan?.MonthlyPrice ?? 0,
                    Current = s.Id == sub?.Id,
                };
            }),
            Plan = plan,
            // Whether a plan is picked in the app before going to the checkout (Stripe), or
            // inside the checkout itself (LemonSqueezy)
            PlanPicker = _env.IsStripeEnabledFor(user.Email),
            // The account's monthly error allowance
            Errors = new
            {
                Usage = await _db.GetErrorUsage(user.Id, cancellationToken),
                Quota = ErrorReportingQueries.MonthlyErrorsPerAccount,
            }
        });
    }

    [HttpGet("/api/_billing/historical")]
    public async Task<IActionResult> HistoricalUsage(CancellationToken cancellationToken)
    {
        var user = this.GetCurrentUserIdentity();
        var appIds = await _billingQueries.GetOwnedAppIds(user);

        var rows = await _queryClient.NamedQueryAsync<BillingHistoricUsage>("billing_historical_usage__v1", new
        {
            app_ids = appIds,
        }, cancellationToken);

        return Ok(rows);
    }

    // The plans a new subscription can be started on, smallest first
    [HttpGet("/api/_billing/plans")]
    public async Task<IActionResult> Plans(CancellationToken cancellationToken)
    {
        if (!_env.IsStripeEnabledFor(this.GetCurrentUserIdentity().Email))
        {
            return Ok(Array.Empty<object>());
        }

        var plans = await GetPlansOnSale(cancellationToken);

        return Ok(plans.Select(p => new
        {
            p.Plan.VariantId,
            p.Plan.Name,
            p.Plan.MonthlyEvents,
            // What Stripe will charge, which is what the customer has to see
            p.Stripe.MonthlyPrice,
        }));
    }

    [HttpPost("/api/_billing/checkout")]
    public async Task<IActionResult> GenerateCheckoutUrl([FromQuery] long? variantId, CancellationToken cancellationToken)
    {
        var user = this.GetCurrentUserIdentity();

        if (!_env.IsStripeEnabledFor(user.Email))
        {
            // The plan is picked inside the LemonSqueezy checkout
            return Ok(new { url = await _lsClient.CreateCheckout(user, cancellationToken) });
        }

        // The plan comes from the app as a variant id, and is bought as the Stripe product
        // that carries the same variant id, at that product's current price. Anything else is
        // refused: the price is never taken from the request.
        var plans = await GetPlansOnSale(cancellationToken);
        var picked = plans.FirstOrDefault(p => p.Plan.VariantId == variantId);
        if (variantId is null || picked.Plan is null)
        {
            return BadRequest(new { message = "Unknown plan" });
        }

        // An account that already bought through Stripe keeps its Stripe customer
        var subs = await _billingQueries.GetUserSubscriptions(user);
        var customerId = subs.FirstOrDefault(s => s.Provider == BillingProvider.Stripe)?.CustomerId;

        var url = await _stripe.CreateCheckout(user, picked.Stripe.PriceId, customerId, cancellationToken);

        return Ok(new { url });
    }

    [HttpPost("/api/_billing/portal")]
    public async Task<IActionResult> GeneratePortalUrl([FromQuery] string? subscriptionId, CancellationToken cancellationToken)
    {
        var user = this.GetCurrentUserIdentity();
        var subs = await _billingQueries.GetUserSubscriptions(user);

        // A specific subscription when the account holds several, otherwise the one in effect.
        // Only the account's own subscriptions are looked at.
        var sub = !string.IsNullOrEmpty(subscriptionId)
            ? subs.FirstOrDefault(s => s.Id == subscriptionId)
            : Subscription.PickEffective(subs);

        if (sub is null)
        {
            return NotFound();
        }

        // Each subscription is managed where it is billed
        var url = sub.Provider == BillingProvider.Stripe
            ? await _stripe.CreatePortalSession(sub.CustomerId, cancellationToken)
            : await _lsClient.GetBillingPortalUrl(sub.Id, cancellationToken);

        return Ok(new { url });
    }

    // Stripe products paired with the plan each one stands for. A product whose variant id is
    // not a plan we know is left out.
    private async Task<(SubscriptionPlan Plan, StripePlan Stripe)[]> GetPlansOnSale(CancellationToken cancellationToken)
    {
        var products = await _stripe.GetPlans(cancellationToken);

        return products
            .Select(product => (Plan: SubscriptionPlan.FindByVariantId(product.VariantId), Stripe: product))
            .Where(p => p.Plan is not null)
            .Select(p => (Plan: p.Plan!, p.Stripe))
            .GroupBy(p => p.Plan.VariantId)
            .Select(g => g.First())
            .OrderBy(p => p.Plan.MonthlyEvents)
            .ToArray();
    }
}

using Aptabase.Data;
using Aptabase.Features.Authentication;
using Aptabase.Features.Billing.LemonSqueezy;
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
    private readonly IDbContext _db;

    public BillingController(IBillingQueries billingQueries, LemonSqueezyClient lsClient, IQueryClient queryClient, IDbContext db)
    {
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

    [HttpPost("/api/_billing/checkout")]
    public async Task<IActionResult> GenerateCheckoutUrl(CancellationToken cancellationToken)
    {
        var user = this.GetCurrentUserIdentity();
        var url = await _lsClient.CreateCheckout(user, cancellationToken);

        return Ok(new { url });
    }

    [HttpPost("/api/_billing/portal")]
    public async Task<IActionResult> GeneratePortalUrl([FromQuery] long? subscriptionId, CancellationToken cancellationToken)
    {
        var user = this.GetCurrentUserIdentity();
        var subs = await _billingQueries.GetUserSubscriptions(user);

        // A specific subscription when the account holds several, otherwise the one in effect
        var sub = subscriptionId.HasValue
            ? subs.FirstOrDefault(s => s.Id == subscriptionId.Value)
            : Subscription.PickEffective(subs);

        if (sub is null)
        {
            return NotFound();
        }

        var url = await _lsClient.GetBillingPortalUrl(sub.Id, cancellationToken);

        return Ok(new { url });
    }
}

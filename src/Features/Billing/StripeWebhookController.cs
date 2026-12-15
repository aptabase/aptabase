using Aptabase.Data;
using Aptabase.Features.Billing.Stripe;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace Aptabase.Features.Billing;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class StripeWebhookController : Controller
{
    private readonly IDbContext _db;
    private readonly IStripeClient _stripe;
    private readonly ILogger _logger;

    private readonly string _region;
    private readonly string _webhookSecret;

    public StripeWebhookController(EnvSettings env, IDbContext db, IStripeClient stripe, ILogger<StripeWebhookController> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _stripe = stripe ?? throw new ArgumentNullException(nameof(stripe));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _region = env.Region;
        _webhookSecret = env.StripeWebhookSecret;
    }

    [HttpPost("/webhook/stripe")]
    public async Task<IActionResult> Post(CancellationToken cancellationToken)
    {
        // The signature covers the exact bytes Stripe sent, so the body is read as is
        using var reader = new StreamReader(Request.Body);
        var body = await reader.ReadToEndAsync(cancellationToken);

        if (!StripeSignature.IsValid(body, Request.Headers["Stripe-Signature"].ToString(), _webhookSecret, DateTimeOffset.UtcNow))
        {
            _logger.LogWarning("Invalid Stripe signature");

            return Unauthorized(new { message = "Invalid Stripe signature" });
        }

        string? eventType;
        string? subscriptionId;
        try
        {
            using var ev = JsonDocument.Parse(body);
            eventType = ev.RootElement.GetProperty("type").GetString();
            subscriptionId = ev.RootElement.GetProperty("data").GetProperty("object").GetProperty("id").GetString();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            _logger.LogWarning("Invalid Stripe event body");

            return BadRequest(new { message = "Invalid JSON Body" });
        }

        // Stripe sends every event type the endpoint is subscribed to. Anything that is not
        // about a subscription is acknowledged, so that it is not sent again.
        if (eventType is null || !eventType.StartsWith("customer.subscription.") || string.IsNullOrEmpty(subscriptionId))
        {
            return Ok(new { message = "Ignoring event" });
        }

        // Events can arrive late, twice or out of order. The event only says which subscription
        // changed: what is stored is the subscription as Stripe has it now.
        var sub = await _stripe.GetSubscription(subscriptionId, cancellationToken);
        if (sub is null)
        {
            _logger.LogWarning("Stripe subscription {SubscriptionId} not found", subscriptionId);

            return Ok(new { message = "Ignoring unknown subscription" });
        }

        return await StoreSubscription(sub);
    }

    private async Task<IActionResult> StoreSubscription(StripeSubscription sub)
    {
        // One Stripe account sells for every region, and each region gets every event
        if (sub.Region is not null && sub.Region != _region)
        {
            return Ok(new { message = "Ignoring event from different region" });
        }

        var stored = await _db.Connection.QueryFirstOrDefaultAsync<Subscription>(
            @"SELECT * FROM subscriptions WHERE id = @id",
            new { id = sub.Id });

        // A subscription that is already stored keeps its owner. A new one names its owner in
        // the metadata our checkout put on it.
        var ownerId = stored?.OwnerId ?? (sub.Region == _region ? sub.UserId : null);
        if (string.IsNullOrEmpty(ownerId))
        {
            _logger.LogWarning("Stripe subscription {SubscriptionId} has no known owner in this region", sub.Id);

            return Ok(new { message = "Ignoring subscription without a known owner" });
        }

        if (sub.Status == StripeSubscription.Ended)
        {
            await _db.Connection.ExecuteAsync(@"DELETE FROM subscriptions WHERE id = @id", new { id = sub.Id });

            return Ok(new { });
        }

        // The first payment has not gone through yet. It grants nothing until it does.
        if (sub.Status == StripeSubscription.Incomplete)
        {
            return Ok(new { message = "Ignoring incomplete subscription" });
        }

        if (sub.VariantId is null || SubscriptionPlan.FindByVariantId(sub.VariantId.Value) is null)
        {
            // Answered with an error so that Stripe keeps retrying while the product gets fixed
            _logger.LogError("Stripe subscription {SubscriptionId} is for a product that maps to no plan (price {PriceId}, ls_variant_id {VariantId})", sub.Id, sub.PriceId, sub.VariantId);

            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Unknown plan" });
        }

        var ownerExists = await _db.Connection.ExecuteScalarAsync<bool>(
            @"SELECT EXISTS (SELECT 1 FROM users WHERE id = @ownerId)",
            new { ownerId });
        if (!ownerExists)
        {
            _logger.LogError("Stripe subscription {SubscriptionId} names a user that does not exist", sub.Id);

            return Ok(new { message = "Ignoring subscription of an unknown user" });
        }

        // A new subscription or a switch of plan wipes the overuse history, so the next time
        // the account goes over its limit it starts with a soft lock again. A renewal or any
        // other update of the same plan keeps it.
        if (stored?.VariantId != sub.VariantId)
        {
            await _db.Connection.ExecuteAsync(
                @"UPDATE users SET last_overuse_at = null WHERE id = @ownerId",
                new { ownerId });
        }

        await _db.Connection.ExecuteAsync(
            @"INSERT INTO subscriptions
                (id, provider, owner_id, customer_id, product_id, variant_id, status, ends_at)
            VALUES
                (@id, @provider, @ownerId, @customerId, @productId, @variantId, @status, @endsAt)
            ON CONFLICT (id)
            DO UPDATE SET customer_id = @customerId,
                        product_id = @productId,
                        variant_id = @variantId,
                        status = @status,
                        ends_at = @endsAt,
                        modified_at = now()",
            new
            {
                id = sub.Id,
                provider = BillingProvider.Stripe,
                ownerId,
                customerId = sub.CustomerId,
                productId = sub.ProductId,
                variantId = sub.VariantId.Value,
                status = sub.Status,
                endsAt = sub.EndsAt,
            });

        // Only a subscription that is being paid for lifts a lock, as for LemonSqueezy. A cancelled
        // one keeps its plan until the end date, but cancelling must not let an account that is
        // over its limit resume.
        if (sub.Status is "active" or "on_trial")
        {
            await _db.Connection.ExecuteAsync(
                @"UPDATE users SET lock_reason = null, lock_level = null, locked_at = null WHERE id = @ownerId",
                new { ownerId });
        }

        return Ok(new { });
    }
}

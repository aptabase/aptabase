using System.Text.Json;

namespace Aptabase.Features.Billing.Stripe;

// The parts of a Stripe subscription that Aptabase stores, with the status translated into the
// vocabulary the rest of the billing code already uses (the LemonSqueezy one).
public class StripeSubscription
{
    // Status values that are not stored as a row
    public const string Ended = "expired";
    public const string Incomplete = "incomplete";

    public string Id { get; init; } = "";
    public string CustomerId { get; init; } = "";
    public string PriceId { get; init; } = "";
    public string Status { get; init; } = "";
    public DateTime? EndsAt { get; init; }

    // The LemonSqueezy numbers of the plan, which every Stripe product carries in its metadata.
    // They are how a Stripe subscription finds its SubscriptionPlan. They are read from the
    // product, so a new price on the same product (a price change) needs nothing done.
    public long? VariantId { get; init; }
    public long ProductId { get; init; }

    // Set by our own checkout. A subscription moved over from LemonSqueezy has neither.
    public string? UserId { get; init; }
    public string? Region { get; init; }

    public static StripeSubscription Parse(JsonElement sub)
    {
        var item = FirstItem(sub);
        var price = item is { } i && i.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.Object ? p : (JsonElement?)null;
        // The plan is a property of the product. The price's own metadata is only a fallback
        // for a response in which the product was not expanded.
        var product = price is { } pr ? Object(pr, "product") : null;
        var planMetadata = (product is { } prod ? Object(prod, "metadata") : null) is { } productMetadata
            && productMetadata.TryGetProperty("ls_variant_id", out _)
                ? productMetadata
                : (price is { } pr2 ? Object(pr2, "metadata") : null);
        var metadata = Object(sub, "metadata");

        var stripeStatus = String(sub, "status") ?? "";
        var cancelAt = UnixTime(sub, "cancel_at");
        var cancelsAtPeriodEnd = sub.TryGetProperty("cancel_at_period_end", out var flag) && flag.ValueKind == JsonValueKind.True;

        // The end of the paid period sits on the item in current API versions, and on the
        // subscription in older ones
        var periodEnd = (item is { } it ? UnixTime(it, "current_period_end") : null) ?? UnixTime(sub, "current_period_end");

        var status = stripeStatus switch
        {
            "trialing" => "on_trial",
            "canceled" or "incomplete_expired" => Ended,
            _ => stripeStatus,
        };

        // Payment collection switched off: Stripe keeps calling it active while nothing is paid
        if (status == "active" && Object(sub, "pause_collection") is not null)
            status = "paused";

        DateTime? endsAt = null;
        if (status is "active" or "on_trial" && (cancelAt.HasValue || cancelsAtPeriodEnd))
        {
            // Cancelled by the customer, and still paid for until the end date
            status = "cancelled";
            endsAt = cancelAt ?? periodEnd;
        }

        return new StripeSubscription
        {
            Id = String(sub, "id") ?? "",
            CustomerId = IdOf(sub, "customer") ?? "",
            PriceId = price is { } pp ? String(pp, "id") ?? "" : "",
            Status = status,
            EndsAt = endsAt,
            VariantId = Long(planMetadata, "ls_variant_id"),
            ProductId = Long(planMetadata, "ls_product_id") ?? 0,
            UserId = metadata is { } m ? String(m, "user_id") : null,
            Region = metadata is { } m2 ? String(m2, "region") : null,
        };
    }

    private static JsonElement? FirstItem(JsonElement sub)
    {
        if (Object(sub, "items") is { } items
            && items.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Array
            && data.GetArrayLength() > 0)
        {
            return data[0];
        }

        return null;
    }

    private static JsonElement? Object(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static string? String(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // A reference that Stripe sends either as an id or as the expanded object
    private static string? IdOf(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
            return null;

        return value.ValueKind == JsonValueKind.Object ? String(value, "id") : value.GetString();
    }

    private static long? Long(JsonElement? parent, string name)
        => parent is { } p && long.TryParse(String(p, name), out var number) ? number : null;

    private static DateTime? UnixTime(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? DateTimeOffset.FromUnixTimeSeconds(value.GetInt64()).UtcDateTime
            : null;
}

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Aptabase.Features.Authentication;
using Microsoft.Extensions.Caching.Memory;

namespace Aptabase.Features.Billing.Stripe;

// A plan that can be bought through Stripe: the Stripe product, the LemonSqueezy variant it
// stands for, and the price it sells at now
public record StripePlan(string ProductId, string PriceId, long VariantId, int MonthlyPrice);

public interface IStripeClient
{
    // The plans on sale: every active Stripe product that carries a LemonSqueezy variant id,
    // at its default price
    Task<StripePlan[]> GetPlans(CancellationToken cancellationToken);
    Task<string> CreateCheckout(UserIdentity user, string priceId, string? customerId, CancellationToken cancellationToken);
    Task<string> CreatePortalSession(string customerId, CancellationToken cancellationToken);
    // The subscription as Stripe has it right now, or null when it does not exist
    Task<StripeSubscription?> GetSubscription(string subscriptionId, CancellationToken cancellationToken);
    // Ends the subscription now, so it is never charged again. Returns normally when it
    // will not be charged again, whether this call cancelled it or it had ended before.
    // Throws in every other case.
    Task CancelSubscription(string subscriptionId, CancellationToken cancellationToken);
}

public class StripeClient : IStripeClient
{
    // The version every request is made with, so a change of the account's default version
    // cannot change the shape of what comes back
    public const string ApiVersion = "2026-11-18.endive";

    private const string PlansCacheKey = "STRIPE-PLANS";

    private readonly HttpClient _httpClient;
    private readonly EnvSettings _env;
    private readonly IMemoryCache _cache;
    private readonly ILogger _logger;

    public StripeClient(IHttpClientFactory factory, EnvSettings env, IMemoryCache cache, ILogger<StripeClient> logger)
    {
        _httpClient = factory.CreateClient("Stripe");
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<StripePlan[]> GetPlans(CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(PlansCacheKey, out StripePlan[]? cached) && cached is not null)
            return cached;

        using var doc = await Send(HttpMethod.Get, "/v1/products?active=true&limit=100&expand[]=data.default_price", null, cancellationToken);

        var plans = new Dictionary<long, StripePlan>();
        foreach (var product in doc!.RootElement.GetProperty("data").EnumerateArray())
        {
            // The product says which plan it is
            if (!product.TryGetProperty("metadata", out var metadata)
                || !metadata.TryGetProperty("ls_variant_id", out var variant)
                || !long.TryParse(variant.GetString(), out var variantId))
                continue;

            // ...and its default price is what it sells at. A price change is a new default
            // price on the same product.
            if (!product.TryGetProperty("default_price", out var price) || price.ValueKind != JsonValueKind.Object)
                continue;

            if (price.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.False)
                continue;

            if (!price.TryGetProperty("recurring", out var recurring)
                || recurring.ValueKind != JsonValueKind.Object
                || recurring.GetProperty("interval").GetString() != "month")
                continue;

            var amount = price.TryGetProperty("unit_amount", out var cents) && cents.ValueKind == JsonValueKind.Number ? cents.GetInt64() : 0;
            plans.TryAdd(variantId, new StripePlan(product.GetProperty("id").GetString()!, price.GetProperty("id").GetString()!, variantId, (int)(amount / 100)));
        }

        var result = plans.Values.ToArray();
        _cache.Set(PlansCacheKey, result, TimeSpan.FromMinutes(10));
        return result;
    }

    public async Task<string> CreateCheckout(UserIdentity user, string priceId, string? customerId, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["mode"] = "subscription",
            ["line_items[0][price]"] = priceId,
            ["line_items[0][quantity]"] = "1",
            ["success_url"] = $"{_env.SelfBaseUrl}/billing",
            ["cancel_url"] = $"{_env.SelfBaseUrl}/billing",
            // Stripe is the merchant of record: it collects and remits the tax
            ["managed_payments[enabled]"] = "true",
            // Shows the field for a discount code on the checkout page
            ["allow_promotion_codes"] = "true",
            ["client_reference_id"] = user.Id,
            ["metadata[user_id]"] = user.Id,
            ["metadata[region]"] = _env.Region,
            // The webhook reads these two from the subscription to find the account
            ["subscription_data[metadata][user_id]"] = user.Id,
            ["subscription_data[metadata][region]"] = _env.Region,
        };

        // An account that has bought before keeps its Stripe customer
        if (!string.IsNullOrEmpty(customerId))
            form["customer"] = customerId;
        else
            form["customer_email"] = user.Email;

        using var doc = await Send(HttpMethod.Post, "/v1/checkout/sessions", form, cancellationToken);
        return doc!.RootElement.GetProperty("url").GetString() ?? "";
    }

    public async Task<string> CreatePortalSession(string customerId, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["customer"] = customerId,
            ["return_url"] = $"{_env.SelfBaseUrl}/billing",
        };

        using var doc = await Send(HttpMethod.Post, "/v1/billing_portal/sessions", form, cancellationToken);
        return doc!.RootElement.GetProperty("url").GetString() ?? "";
    }

    public async Task<StripeSubscription?> GetSubscription(string subscriptionId, CancellationToken cancellationToken)
    {
        using var doc = await Send(HttpMethod.Get, $"/v1/subscriptions/{Uri.EscapeDataString(subscriptionId)}?expand[]=items.data.price.product", null, cancellationToken, allowNotFound: true);
        return doc is null ? null : StripeSubscription.Parse(doc.RootElement);
    }

    public async Task CancelSubscription(string subscriptionId, CancellationToken cancellationToken)
    {
        var path = $"/v1/subscriptions/{Uri.EscapeDataString(subscriptionId)}";

        using var request = new HttpRequestMessage(HttpMethod.Delete, path);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            return;

        // Refused: that is fine only if the subscription has already ended, which is asked
        // for rather than read out of the error message
        var refusal = await response.Content.ReadAsStringAsync(cancellationToken);

        var current = await GetSubscription(subscriptionId, cancellationToken);
        if (current is null || current.Status == StripeSubscription.Ended)
        {
            _logger.LogInformation("Stripe subscription {SubscriptionId} had already ended", subscriptionId);
            return;
        }

        _logger.LogError("Stripe refused to cancel subscription {SubscriptionId} ({Status}) with {StatusCode}: {Body}", subscriptionId, current.Status, (int)response.StatusCode, refusal);
        throw new HttpRequestException($"Stripe refused to cancel the subscription with status {(int)response.StatusCode}");
    }

    private async Task<JsonDocument?> Send(HttpMethod method, string path, Dictionary<string, string>? form, CancellationToken cancellationToken, bool allowNotFound = false)
    {
        using var request = new HttpRequestMessage(method, path);
        if (form is not null)
            request.Content = new FormUrlEncodedContent(form);

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
            return null;

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError("Stripe {Method} {Path} failed with {StatusCode}: {Body}", method, path.Split('?')[0], (int)response.StatusCode, body);
            throw new HttpRequestException($"Stripe request failed with status {(int)response.StatusCode}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }
}

public static class StripeExtensions
{
    public static void AddStripe(this IServiceCollection services, EnvSettings env)
    {
        services.AddSingleton<IStripeClient, StripeClient>();
        services.AddHttpClient("Stripe", client =>
        {
            client.BaseAddress = new Uri("https://api.stripe.com");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", env.StripeSecretKey);
            client.DefaultRequestHeaders.Add("Stripe-Version", StripeClient.ApiVersion);
        });
    }
}

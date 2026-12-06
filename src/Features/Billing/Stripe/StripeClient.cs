using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Aptabase.Features.Authentication;
using Microsoft.Extensions.Caching.Memory;

namespace Aptabase.Features.Billing.Stripe;

// A plan that can be bought through Stripe: the Stripe price, and the plan it stands for
public record StripePlanPrice(string PriceId, long VariantId, int MonthlyPrice);

public interface IStripeClient
{
    // The plans on sale: for each Stripe product that carries a LemonSqueezy variant id, the
    // price it is sold at now
    Task<StripePlanPrice[]> GetPlanPrices(CancellationToken cancellationToken);
    Task<string> CreateCheckout(UserIdentity user, string priceId, string? customerId, CancellationToken cancellationToken);
    Task<string> CreatePortalSession(string customerId, CancellationToken cancellationToken);
    // The subscription as Stripe has it right now, or null when it does not exist
    Task<StripeSubscription?> GetSubscription(string subscriptionId, CancellationToken cancellationToken);
}

public class StripeClient : IStripeClient
{
    // The version every request is made with, so a change of the account's default version
    // cannot change the shape of what comes back
    public const string ApiVersion = "2026-11-18.endive";

    private const string PlanPricesCacheKey = "STRIPE-PLAN-PRICES";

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

    public async Task<StripePlanPrice[]> GetPlanPrices(CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(PlanPricesCacheKey, out StripePlanPrice[]? cached) && cached is not null)
            return cached;

        using var doc = await Send(HttpMethod.Get, "/v1/prices?active=true&type=recurring&limit=100&expand[]=data.product", null, cancellationToken);

        // The plan is identified by the product, never by the price: a price change is a new
        // price on the same product. When a product has several active monthly prices, the
        // one marked as its default in Stripe is the one on sale.
        var prices = new Dictionary<long, (StripePlanPrice Price, bool IsDefault)>();
        foreach (var price in doc!.RootElement.GetProperty("data").EnumerateArray())
        {
            if (!price.TryGetProperty("product", out var product) || product.ValueKind != JsonValueKind.Object)
                continue;

            // A price of an archived product is no longer on sale
            if (product.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.False)
                continue;

            if (!product.TryGetProperty("metadata", out var metadata)
                || !metadata.TryGetProperty("ls_variant_id", out var variant)
                || !long.TryParse(variant.GetString(), out var variantId))
                continue;

            if (price.GetProperty("recurring").GetProperty("interval").GetString() != "month")
                continue;

            var priceId = price.GetProperty("id").GetString()!;
            var isDefault = product.TryGetProperty("default_price", out var defaultPrice)
                && defaultPrice.ValueKind == JsonValueKind.String
                && defaultPrice.GetString() == priceId;

            if (prices.TryGetValue(variantId, out var existing) && (existing.IsDefault || !isDefault))
                continue;

            var amount = price.TryGetProperty("unit_amount", out var cents) && cents.ValueKind == JsonValueKind.Number ? cents.GetInt64() : 0;
            prices[variantId] = (new StripePlanPrice(priceId, variantId, (int)(amount / 100)), isDefault);
        }

        var result = prices.Values.Select(p => p.Price).ToArray();
        _cache.Set(PlanPricesCacheKey, result, TimeSpan.FromMinutes(10));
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

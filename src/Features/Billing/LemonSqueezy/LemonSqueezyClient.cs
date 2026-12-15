using System.Net;
using System.Text.Json;
using Aptabase.Features.Authentication;
using Yoh.Text.Json.NamingPolicies;

namespace Aptabase.Features.Billing.LemonSqueezy;

public class LemonSqueezyClient
{
    private HttpClient _httpClient;
    private EnvSettings _env;
    private ILogger _logger;

    public static readonly JsonSerializerOptions JsonSettings = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicies.SnakeCaseLower
    };

    public LemonSqueezyClient(IHttpClientFactory factory, EnvSettings env, ILogger<LemonSqueezyClient> logger)
    {
        _httpClient = factory.CreateClient("LemonSqueezy");
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<string?> CreateCheckout(UserIdentity user, CancellationToken cancellationToken)
    {
        var body = new {
            data = new {
                type = "checkouts",
                attributes = new {
                    checkout_data = new {
                        email = user.Email,
                        custom = new {
                            user_id = user.Id,
                            region = _env.Region
                        }
                    },
                    product_options = new {
                        redirect_url = $"{_env.SelfBaseUrl}/billing",
                    },
                    checkout_options = new {
                        embed = false,
                        dark = false
                    }
                },
                relationships = new {
                    store = new {
                        data = new {
                            type = "stores",
                            id = "30508"
                        }
                    },
                    variant = new {
                        data = new {
                            type = "variants",
                            id = _env.IsProduction ? "103474" : "85183"
                        }
                    }
                }
            }
        };

        var response = await _httpClient.PostAsJsonAsync("/v1/checkouts", body, JsonSettings, cancellationToken);

        await response.EnsureSuccessWithLog(_logger);
        var result = await response.Content.ReadFromJsonAsync<GetResponse<Resource<CheckoutAttributes>>>(JsonSettings);
        return result?.Data.Attributes.Url ?? "";
    }

    public async Task<string> GetBillingPortalUrl(string subscriptionId, CancellationToken cancellationToken)
    {
        var response = await _httpClient.GetAsync($"/v1/subscriptions/{Uri.EscapeDataString(subscriptionId)}", cancellationToken);

        await response.EnsureSuccessWithLog(_logger);
        var result = await response.Content.ReadFromJsonAsync<GetResponse<Resource<SubscriptionAttributes>>>(JsonSettings);
        var urls = result?.Data.Attributes.Urls;
        if (urls is null)
            return "";

        var updateUrl = urls.CustomerPortalUpdateSubscription ?? urls.UpdateCustomerPortal;
        _logger.LogInformation("Subscription {SubscriptionId} portal plan-change link available: {HasUpdateUrl}", subscriptionId, !string.IsNullOrEmpty(updateUrl));

        return string.IsNullOrEmpty(updateUrl) ? urls.CustomerPortal : updateUrl;
    }

    // Stops the subscription from being charged again. LemonSqueezy keeps it as "cancelled"
    // until the end of the period already paid for, and then expires it.
    // Returns normally when the subscription will not be charged again, whether this call
    // cancelled it or it had ended before. Throws in every other case.
    public async Task CancelSubscription(string subscriptionId, CancellationToken cancellationToken)
    {
        var path = $"/v1/subscriptions/{Uri.EscapeDataString(subscriptionId)}";

        using var response = await _httpClient.DeleteAsync(path, cancellationToken);
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            return;

        // Refused: that is fine only if the subscription is already cancelled or expired,
        // which is asked for rather than read out of the error message
        var refusal = await response.Content.ReadAsStringAsync(cancellationToken);

        using var current = await _httpClient.GetAsync(path, cancellationToken);
        if (current.StatusCode == HttpStatusCode.NotFound)
            return;

        await current.EnsureSuccessWithLog(_logger);
        var result = await current.Content.ReadFromJsonAsync<GetResponse<Resource<SubscriptionAttributes>>>(JsonSettings, cancellationToken);
        var status = result?.Data.Attributes.Status ?? "";
        if (status is "cancelled" or "expired")
        {
            _logger.LogInformation("LemonSqueezy subscription {SubscriptionId} was already {Status}", subscriptionId, status);
            return;
        }

        _logger.LogError("LemonSqueezy refused to cancel subscription {SubscriptionId} ({Status}) with {StatusCode}: {Body}", subscriptionId, status, (int)response.StatusCode, refusal);
        throw new HttpRequestException($"LemonSqueezy refused to cancel the subscription with status {(int)response.StatusCode}");
    }
}

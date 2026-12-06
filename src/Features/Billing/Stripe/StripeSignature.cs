using System.Security.Cryptography;
using System.Text;

namespace Aptabase.Features.Billing.Stripe;

// Checks the Stripe-Signature header of a webhook request.
// The header looks like "t=1700000000,v1=<hex>,v1=<hex>": the signature is the HMAC-SHA256 of
// "<t>.<raw body>" keyed with the endpoint's signing secret (whsec_...).
public static class StripeSignature
{
    // How far the timestamp may be from now, which limits the replay of a captured request
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public static bool IsValid(string body, string? header, string secret, DateTimeOffset now)
    {
        // Without a secret nothing can be verified, so nothing is accepted
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(header))
            return false;

        string? timestamp = null;
        var signatures = new List<string>();
        foreach (var part in header.Split(','))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2)
                continue;

            var key = pair[0].Trim();
            if (key == "t")
                timestamp = pair[1].Trim();
            else if (key == "v1")
                signatures.Add(pair[1].Trim());
        }

        if (timestamp is null || signatures.Count == 0 || !long.TryParse(timestamp, out var seconds))
            return false;

        var age = now - DateTimeOffset.FromUnixTimeSeconds(seconds);
        if (age.Duration() > Tolerance)
            return false;

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{timestamp}.{body}"));
        var expected = Encoding.UTF8.GetBytes(Convert.ToHexString(hash).ToLowerInvariant());

        // Every candidate is compared, so the time taken does not depend on which one matches
        var valid = false;
        foreach (var signature in signatures)
            valid |= CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(signature));

        return valid;
    }
}

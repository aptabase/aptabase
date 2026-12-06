using System.Security.Cryptography;
using System.Text;
using Aptabase.Features.Billing.Stripe;
using AwesomeAssertions;
using Xunit;

namespace Aptabase.UnitTests.Features.Billing;

public class StripeSignatureTests
{
    private const string Secret = "whsec_test_secret";
    private const string Body = "{\"id\":\"evt_1\",\"type\":\"customer.subscription.updated\"}";
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    private static string V1(string body, string secret, DateTimeOffset at)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{at.ToUnixTimeSeconds()}.{body}"))).ToLowerInvariant();
    }

    private static string Header(string body, string secret, DateTimeOffset at)
        => $"t={at.ToUnixTimeSeconds()},v1={V1(body, secret, at)}";

    [Fact]
    public void A_signature_made_with_the_secret_is_valid()
    {
        StripeSignature.IsValid(Body, Header(Body, Secret, Now), Secret, Now).Should().BeTrue();
    }

    [Fact]
    public void Any_of_several_signatures_may_match()
    {
        // Stripe sends one per active secret while a secret is being rolled
        var header = $"t={Now.ToUnixTimeSeconds()},v1={V1(Body, "whsec_old", Now)},v1={V1(Body, Secret, Now)},v0=ignored";
        StripeSignature.IsValid(Body, header, Secret, Now).Should().BeTrue();
    }

    [Fact]
    public void Another_secret_or_another_body_is_refused()
    {
        StripeSignature.IsValid(Body, Header(Body, "whsec_other", Now), Secret, Now).Should().BeFalse();
        StripeSignature.IsValid(Body + " ", Header(Body, Secret, Now), Secret, Now).Should().BeFalse();
    }

    [Theory]
    [InlineData(-6)]
    [InlineData(6)]
    public void A_timestamp_far_from_now_is_refused(int minutes)
    {
        var at = Now.AddMinutes(minutes);
        StripeSignature.IsValid(Body, Header(Body, Secret, at), Secret, Now).Should().BeFalse();
    }

    [Fact]
    public void The_timestamp_is_part_of_what_is_signed()
    {
        var header = $"t={Now.AddMinutes(1).ToUnixTimeSeconds()},v1={V1(Body, Secret, Now)}";
        StripeSignature.IsValid(Body, header, Secret, Now).Should().BeFalse();
    }

    [Fact]
    public void Nothing_is_valid_without_a_secret()
    {
        // An endpoint that was never given its secret must not accept a signature made with an empty key
        StripeSignature.IsValid(Body, Header(Body, "", Now), "", Now).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("t=abc,v1=00")]
    [InlineData("v1=00")]
    [InlineData("t=1765015200")]
    public void A_malformed_header_is_refused(string? header)
    {
        StripeSignature.IsValid(Body, header, Secret, Now).Should().BeFalse();
    }
}

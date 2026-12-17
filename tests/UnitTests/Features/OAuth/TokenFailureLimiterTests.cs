using Aptabase.Features.OAuth;
using AwesomeAssertions;
using Xunit;

namespace Aptabase.UnitTests.Features.OAuth;

public class TokenFailureLimiterTests
{
    private const string Attacker = "203.0.113.7";
    private const string Bystander = "198.51.100.20";

    [Fact]
    public void Failures_for_a_client_id_block_only_the_address_they_came_from()
    {
        var limiter = new TokenFailureLimiter();

        for (var i = 0; i < TokenFailureLimiter.PerClientPerMinute; i++)
            limiter.RecordFailure(Attacker, "cursor");

        limiter.IsBlocked(Attacker, "cursor").Should().BeTrue();
        limiter.IsBlocked(Bystander, "cursor").Should().BeFalse("a client id is public, anyone can fail with it");
    }

    [Fact]
    public void A_flood_of_failures_does_not_block_other_addresses()
    {
        var limiter = new TokenFailureLimiter();

        // Far more than any bucket holds, each with a client id of its own
        for (var i = 0; i < 1000; i++)
            limiter.RecordFailure(Attacker, $"junk{i}");

        limiter.IsBlocked(Attacker, "anything").Should().BeTrue("the address itself is over its budget");
        limiter.IsBlocked(Bystander, "cursor").Should().BeFalse();
        limiter.IsBlocked(Bystander, "junk1").Should().BeFalse();
    }

    [Fact]
    public void An_address_is_blocked_across_client_ids_once_over_its_budget()
    {
        var limiter = new TokenFailureLimiter();

        for (var i = 0; i < TokenFailureLimiter.PerAddressPerMinute - 1; i++)
            limiter.RecordFailure(Attacker, $"junk{i}");

        limiter.IsBlocked(Attacker, "fresh").Should().BeFalse();

        limiter.RecordFailure(Attacker, "one-more");
        limiter.IsBlocked(Attacker, "fresh").Should().BeTrue();
    }

    [Fact]
    public void One_failing_client_does_not_block_the_others_behind_the_same_address()
    {
        var limiter = new TokenFailureLimiter();

        for (var i = 0; i < TokenFailureLimiter.PerClientPerMinute; i++)
            limiter.RecordFailure(Attacker, "broken-job");

        limiter.IsBlocked(Attacker, "broken-job").Should().BeTrue();
        limiter.IsBlocked(Attacker, "healthy-job").Should().BeFalse();
    }

    [Fact]
    public void Long_values_are_still_told_apart()
    {
        var limiter = new TokenFailureLimiter();
        var longId = "https://client.example/" + new string('a', 200);

        for (var i = 0; i < TokenFailureLimiter.PerClientPerMinute; i++)
            limiter.RecordFailure(Attacker, longId);

        limiter.IsBlocked(Attacker, longId).Should().BeTrue();
        limiter.IsBlocked(Attacker, longId + "b").Should().BeFalse();
    }

    [Fact]
    public void An_ipv6_network_shares_one_budget()
    {
        var limiter = new TokenFailureLimiter();

        for (var i = 0; i < TokenFailureLimiter.PerClientPerMinute; i++)
            limiter.RecordFailure($"2001:db8:1:2::{i + 1:x}", "cursor");

        limiter.IsBlocked("2001:db8:1:2:ffff::9", "cursor").Should().BeTrue("the same /64 is the same caller");
        limiter.IsBlocked("2001:db8:1:3::1", "cursor").Should().BeFalse();
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    [InlineData("203.0.113.7, 10.0.0.1", "203.0.113.7, 10.0.0.1")]
    [InlineData("", "")]
    public void Addresses_are_normalized(string address, string expected)
    {
        TokenFailureLimiter.NormalizeAddress(address).Should().Be(expected);
    }

    [Fact]
    public void The_table_is_bounded_however_many_keys_a_flood_brings()
    {
        var limiter = new TokenFailureLimiter();

        for (var i = 0; i < TokenFailureLimiter.MaxTrackedKeys; i++)
            limiter.RecordFailure($"198.18.{i / 256 % 256}.{i % 256}", $"junk{i}");

        limiter.TrackedKeys.Should().BeLessThanOrEqualTo(TokenFailureLimiter.MaxTrackedKeys);
        limiter.IsBlocked(Bystander, "cursor").Should().BeFalse();
    }
}

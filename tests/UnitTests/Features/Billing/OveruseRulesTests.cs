using Aptabase.Features.Billing;
using AwesomeAssertions;
using Xunit;

namespace Aptabase.UnitTests.Features.Billing;

public class OveruseRulesTests
{
    private const long Quota = 200_000;
    private static readonly DateTime Now = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime LastMonth = new(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime TwoMonthsAgo = new(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ThisMonth = new(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, OveruseAction.None)]
    [InlineData(159_999, OveruseAction.None)]
    [InlineData(160_000, OveruseAction.Warn80)]
    [InlineData(180_000, OveruseAction.Warn90)]
    [InlineData(199_999, OveruseAction.Warn90)]
    [InlineData(200_000, OveruseAction.SoftLock)]
    // Far over the limit, but not soft locked yet: the soft lock comes first
    [InlineData(5_000_000, OveruseAction.SoftLock)]
    public void An_unlocked_account_is_warned_then_soft_locked(long usage, OveruseAction expected)
    {
        OveruseRules.Decide(usage, Quota, null, null, Now).Should().Be(expected);
    }

    [Fact]
    public void Over_the_limit_two_months_in_a_row_is_a_hard_lock()
    {
        OveruseRules.Decide(Quota, Quota, null, LastMonth, Now).Should().Be(OveruseAction.HardLock);
    }

    [Fact]
    public void A_month_under_the_limit_in_between_starts_over_with_a_soft_lock()
    {
        OveruseRules.Decide(Quota, Quota, null, TwoMonthsAgo, Now).Should().Be(OveruseAction.SoftLock);
    }

    // Soft locked earlier this month, then released by an upgrade, and now over the new limit
    [Fact]
    public void Over_the_limit_again_in_the_same_month_is_a_soft_lock()
    {
        OveruseRules.Decide(Quota, Quota, null, ThisMonth, Now).Should().Be(OveruseAction.SoftLock);
    }

    [Fact]
    public void January_looks_back_at_december()
    {
        var january = new DateTime(2027, 1, 3, 0, 0, 0, DateTimeKind.Utc);
        var december = new DateTime(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc);

        OveruseRules.Decide(Quota, Quota, null, december, january).Should().Be(OveruseAction.HardLock);
    }

    [Theory]
    [InlineData(200_000, OveruseAction.None)]
    [InlineData(239_999, OveruseAction.None)]
    [InlineData(240_000, OveruseAction.HardLock)]
    [InlineData(5_000_000, OveruseAction.HardLock)]
    public void A_soft_locked_account_is_hard_locked_at_20_percent_over_its_plan(long usage, OveruseAction expected)
    {
        OveruseRules.Decide(usage, Quota, LockLevel.Soft, ThisMonth, Now).Should().Be(expected);
    }

    [Fact]
    public void A_hard_locked_account_is_left_alone()
    {
        OveruseRules.Decide(5_000_000, Quota, LockLevel.Hard, ThisMonth, Now).Should().Be(OveruseAction.None);
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData('O', 'S', false)]
    // A lock without a level never drops events
    [InlineData('O', null, false)]
    [InlineData('O', 'H', true)]
    [InlineData('T', 'H', true)]
    [InlineData(null, 'H', false)]
    public void Only_a_hard_lock_drops_events(char? reason, char? level, bool expected)
    {
        LockLevel.IsHard(reason, level).Should().Be(expected);
    }
}

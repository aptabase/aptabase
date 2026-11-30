namespace Aptabase.Features.Billing;

// An account lock has a reason (users.lock_reason) and a level (users.lock_level)
public static class LockLevel
{
    // The dashboard is hidden, events are still stored
    public const char Soft = 'S';

    // The dashboard is hidden and incoming events are dropped
    public const char Hard = 'H';

    // A lock without a level is a soft one: dropping events always has to be explicit
    public static bool IsHard(char? lockReason, char? lockLevel) => lockReason.HasValue && lockLevel == Hard;
}

public enum OveruseAction
{
    None,
    Warn80,
    Warn90,
    SoftLock,
    HardLock,
}

public static class OveruseRules
{
    // A soft-locked account that goes this far over its plan (20%) is hard locked at once
    public const double HardLockThreshold = 1.2;

    // What the overuse job does with an account, given this month's usage.
    // lockLevel is null for an account that is not locked and Soft for one soft locked for overuse.
    // lastOveruseAt is the last time the account was locked for overuse, kept after the monthly reset.
    public static OveruseAction Decide(long usage, long quota, char? lockLevel, DateTime? lastOveruseAt, DateTime now)
    {
        if (lockLevel == LockLevel.Soft)
            return usage >= quota * HardLockThreshold ? OveruseAction.HardLock : OveruseAction.None;

        if (lockLevel is not null)
            return OveruseAction.None;

        if (usage >= quota)
        {
            // Over the limit two months in a row: no second month of grace
            return WasPreviousMonth(lastOveruseAt, now) ? OveruseAction.HardLock : OveruseAction.SoftLock;
        }

        if (usage >= quota * 0.9)
            return OveruseAction.Warn90;

        if (usage >= quota * 0.8)
            return OveruseAction.Warn80;

        return OveruseAction.None;
    }

    private static bool WasPreviousMonth(DateTime? at, DateTime now)
    {
        if (at is null)
            return false;

        var previous = new DateTime(now.Year, now.Month, 1).AddMonths(-1);
        return at.Value.Year == previous.Year && at.Value.Month == previous.Month;
    }
}

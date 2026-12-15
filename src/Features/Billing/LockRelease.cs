using System.Data.Common;
using Dapper;

namespace Aptabase.Features.Billing;

// What a subscription event does to the lock of its owner, the same for every provider
public static class LockRelease
{
    // A trial lock goes as soon as a subscription is being paid for. An overuse lock needs more:
    // the same plan has no more room than before, so a renewal, or a cancellation that is taken
    // back, must not let an account that is over its limit resume. It goes when the subscription
    // is new, when its plan changed, or when a payment that had failed went through, since the
    // plan may have changed while it was failing. An account that is still over its limit is
    // locked again by the next overuse run.
    public static bool LiftsOveruseLock(string? storedStatus, long? storedVariantId, string status, long variantId)
        => IsPaidFor(status)
            && (storedVariantId != variantId || storedStatus is "past_due" or "unpaid");

    private static bool IsPaidFor(string status) => status is "active" or "on_trial";

    // Call before storing the new state of the subscription, in the transaction that stores it.
    // The comparison is with the stored row, so if the two could be saved apart, a retried event
    // would no longer see the change and would leave a paying customer locked.
    public static async Task Apply(DbConnection cn, DbTransaction tx, string ownerId, string subscriptionId, string status, long variantId)
    {
        var stored = await cn.QueryFirstOrDefaultAsync<Subscription>(
            @"SELECT * FROM subscriptions WHERE id = @subscriptionId FOR UPDATE",
            new { subscriptionId }, tx);

        // A new subscription or a switch of plan wipes the overuse history, so the next time
        // the account goes over its limit it starts with a soft lock again. A renewal or any
        // other update of the same plan keeps it.
        if (stored?.VariantId != variantId)
        {
            await cn.ExecuteAsync(
                @"UPDATE users SET last_overuse_at = null WHERE id = @ownerId",
                new { ownerId }, tx);
        }

        if (IsPaidFor(status))
        {
            await cn.ExecuteAsync(
                @"UPDATE users SET lock_reason = null, lock_level = null, locked_at = null
                  WHERE id = @ownerId AND (lock_reason <> 'O' OR @liftsOveruse)",
                new { ownerId, liftsOveruse = LiftsOveruseLock(stored?.Status, stored?.VariantId, status, variantId) }, tx);
        }
    }
}

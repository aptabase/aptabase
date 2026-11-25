using Aptabase.Data;
using Aptabase.Features.Authentication;
using Aptabase.Features.Stats;
using Dapper;

namespace Aptabase.Features.Billing;

public interface IBillingQueries
{
    Task<UserIdentity[]> GetTrialsDueSoon();
    Task<Subscription[]> GetUserSubscriptions(UserIdentity user);
    Task<Subscription?> GetUserSubscription(UserIdentity user);
    Task<FreeSubscription> GetUserFreeTierOrTrial(UserIdentity user);
    Task<SubscriptionPlan> ResolvePlan(UserIdentity user, Subscription? sub);
    Task<string[]> GetOwnedAppIds(UserIdentity user);
    Task<int> LockUsersWithExpiredTrials();
    Task<int> HardLockUsersWithLongExpiredTrials();
    Task<int> LockForOveruse(string userId, char level);
    Task<int> UnlockOveruseAccounts();
    Task<IEnumerable<BillingUsageByApp>> GetBillingUsageByApp(int year, int month);
    Task<IEnumerable<UserQuota>> GetUserQuotaForApps(string[] appIds);
}

public class BillingQueries : IBillingQueries
{
    private readonly IDbContext _db;
    private readonly IQueryClient _queryClient;

    public BillingQueries(IDbContext db, IQueryClient queryClient)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _queryClient = queryClient ?? throw new ArgumentNullException(nameof(queryClient));
    }

    // Every subscription the account holds, expired ones excluded, newest first
    public async Task<Subscription[]> GetUserSubscriptions(UserIdentity user)
    {
        var rows = await _db.Connection.QueryAsync<Subscription>(
            @"SELECT * FROM subscriptions
              WHERE owner_id = @userId
              AND status != 'expired'
              ORDER BY created_at DESC, id DESC",
            new { userId = user.Id });
        return rows.ToArray();
    }

    // The subscription that decides the account's plan, see Subscription.PickEffective
    public async Task<Subscription?> GetUserSubscription(UserIdentity user)
    {
        return Subscription.PickEffective(await GetUserSubscriptions(user));
    }

    public async Task<FreeSubscription> GetUserFreeTierOrTrial(UserIdentity user)
    {
        return await _db.Connection.QueryFirstAsync<FreeSubscription>(
            @"SELECT free_quota, free_trial_ends_at FROM users WHERE id = @userId",
            new { userId = user.Id });
    }

    // The one place that decides which plan an account is on. The billing page and the
    // query API tiers both read it from here.
    public async Task<SubscriptionPlan> ResolvePlan(UserIdentity user, Subscription? sub)
    {
        return sub is null || sub.Status == "expired"
            ? SubscriptionPlan.GetFreeVariant(await GetUserFreeTierOrTrial(user))
            : SubscriptionPlan.GetByVariantId(sub.VariantId);
    }

    public async Task<string[]> GetOwnedAppIds(UserIdentity user)
    {
        var releaseAppIds = await _db.Connection.QueryAsync<string>(@"SELECT id FROM apps WHERE owner_id = @userId", new { userId = user.Id });
        var debugAppIds = releaseAppIds.Select(id => $"{id}_DEBUG");
        return releaseAppIds.Concat(debugAppIds).ToArray();
    }

    public async Task<IEnumerable<BillingUsageByApp>> GetBillingUsageByApp(int year, int month)
    {
        var period = $"{year}-{month.ToString().PadLeft(2, '0')}-01";
        return await _queryClient.NamedQueryAsync<BillingUsageByApp>("billing_usage_per_app__v1", new { period }, default);
    }

    // The accounts the overuse job acts on: those not locked, and those soft locked for overuse,
    // which can still be hard locked.
    // One row per account, whatever number of subscriptions it holds. Joining the subscriptions
    // here used to return an account once per plan, and the smaller plan could lock an account
    // that was paying for the larger one.
    public async Task<IEnumerable<UserQuota>> GetUserQuotaForApps(string[] appIds)
    {
        var users = (await _db.Connection.QueryAsync<UserQuota>(
            @"SELECT u.id AS id,
                     u.email AS email,
                     u.name AS name,
                     ARRAY_AGG(a.id) as app_ids,
                     u.free_quota,
                     CASE WHEN u.lock_reason IS NULL THEN NULL ELSE 'S' END AS lock_level,
                     u.last_overuse_at
              FROM users u
              INNER JOIN apps a
              ON a.owner_id = u.id
              AND a.id = ANY(@appIds)
              WHERE u.lock_reason IS NULL
              OR (u.lock_reason = 'O' AND COALESCE(u.lock_level, 'S') = 'S')
              GROUP BY u.id, u.email, u.name, u.free_quota, u.lock_reason, u.last_overuse_at", new { appIds })).ToArray();

        var subscriptions = await _db.Connection.QueryAsync<Subscription>(
            @"SELECT * FROM subscriptions
              WHERE owner_id = ANY(@ownerIds)
              AND status != 'expired'", new { ownerIds = users.Select(u => u.Id).ToArray() });

        var effective = subscriptions
            .GroupBy(s => s.OwnerId)
            .ToDictionary(g => g.Key, g => Subscription.PickEffective(g));

        foreach (var user in users)
        {
            if (effective.TryGetValue(user.Id, out var sub) && sub is not null)
                user.VariantID = sub.VariantId;
        }

        return users;
    }

    public async Task<UserIdentity[]> GetTrialsDueSoon()
    {
        var start = DateTime.UtcNow.AddDays(5).Date;
        var end = start.AddDays(1).Date;

        var users = await _db.Connection.QueryAsync<UserIdentity>(
            @"SELECT DISTINCT u.id, u.name, u.email
              FROM users u
              LEFT JOIN subscriptions s
              ON s.owner_id = u.id
              INNER JOIN apps a
              ON a.owner_id = u.id
              AND a.has_events = true
              WHERE u.free_trial_ends_at BETWEEN @start AND @end
              AND s.id IS NULL", new { start, end });
        return users.ToArray();
    }

    // An expired trial starts as a soft lock
    public async Task<int> LockUsersWithExpiredTrials()
    {
        var count = await _db.Connection.ExecuteAsync(
            @"UPDATE users u
              SET lock_reason = 'T', lock_level = 'S', locked_at = now()
              WHERE u.free_quota IS NULL
              AND u.free_trial_ends_at <= now()
              AND u.lock_reason IS NULL
              AND NOT EXISTS (SELECT 1 FROM subscriptions s WHERE s.owner_id = u.id)");
        return count;
    }

    // ...and turns hard once it has been in place for a month without a subscription
    public async Task<int> HardLockUsersWithLongExpiredTrials()
    {
        return await _db.Connection.ExecuteAsync(
            @"UPDATE users u
              SET lock_level = 'H'
              WHERE u.lock_reason = 'T'
              AND COALESCE(u.lock_level, 'S') = 'S'
              AND u.locked_at <= now() - interval '1 month'
              AND NOT EXISTS (SELECT 1 FROM subscriptions s WHERE s.owner_id = u.id)");
    }

    // Applies only to an account that is not locked, or is locked for overuse already, so a
    // trial lock is never overwritten
    public async Task<int> LockForOveruse(string userId, char level)
    {
        return await _db.Connection.ExecuteAsync(
            @"UPDATE users
              SET lock_reason = 'O',
                  lock_level = @level,
                  locked_at = CASE WHEN lock_reason = 'O' AND lock_level = @level THEN locked_at ELSE now() END,
                  last_overuse_at = now()
              WHERE id = @userId
              AND (lock_reason IS NULL OR lock_reason = 'O')",
            new { userId, level = level.ToString() });
    }

    // Start of the month: both soft and hard overuse locks are lifted. last_overuse_at stays,
    // it is what tells the overuse job that an account was over its limit the month before.
    public async Task<int> UnlockOveruseAccounts()
    {
        return await _db.Connection.ExecuteAsync(
            @"UPDATE users SET lock_reason = NULL, lock_level = NULL, locked_at = NULL WHERE lock_reason = 'O'");
    }
}

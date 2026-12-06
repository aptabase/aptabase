using System.Net;
using System.Net.Http.Json;
using Aptabase.Data;
using Aptabase.Features.Authentication;
using Aptabase.Features.Billing;
using Aptabase.Features.Ingestion.Buffer;
using Aptabase.IntegrationTests.Clients;
using AwesomeAssertions;
using Dapper;
using Xunit;

namespace Aptabase.IntegrationTests;

// A soft lock hides the dashboard and keeps storing events; a hard lock also drops them.
// These lock the shared user B, and always put it back.
[Collection("Integration Tests")]
public class AccountLockTests
{
    private readonly IntegrationTestsFixture _fixture;
    private readonly IBillingQueries _billing;

    public AccountLockTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
        _billing = _fixture.GetService<IBillingQueries>();
    }

    [Fact]
    public async Task A_soft_lock_hides_the_dashboard_and_keeps_the_events()
    {
        var user = await CurrentUser();
        var app = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());

        try
        {
            await SetLock(user.Id, 'O', 'S');

            var client = new IngestionClient(_fixture.CreateClient(), app.AppKey);
            (await client.TrackEvent(DateTime.UtcNow, "Button Clicked", null)).Should().Be(HttpStatusCode.OK);
            await _fixture.GetHostedService<EventBackgroundWritter>().FlushEvents();

            (await _fixture.UserB.GetKeyMetrics(app.Id, "24h")).IsSuccessStatusCode.Should().BeFalse();

            // The API reports the lock, and not its level
            var listed = await _fixture.UserB.Get("/api/_apps");
            var body = await listed.Content.ReadAsStringAsync();
            body.Should().Contain("\"lockReason\":\"O\"");
            body.Should().NotContain("lockLevel");

            // The event was stored all along
            await SetLock(user.Id, null, null);
            (await _fixture.UserB.CountEvents(app.Id, "24h")).Should().Be(1);
        }
        finally
        {
            await SetLock(user.Id, null, null);
            await _fixture.UserB.DeleteApp(app.Id);
        }
    }

    [Fact]
    public async Task The_overuse_job_still_sees_a_soft_locked_account_but_not_a_hard_locked_one()
    {
        var user = await CurrentUser();
        var app = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());

        try
        {
            var unlocked = await Quota(user.Id, app.Id);
            unlocked!.LockLevel.Should().BeNull();
            unlocked.LastOveruseAt.Should().BeNull();

            (await _billing.LockForOveruse(user.Id, LockLevel.Soft)).Should().Be(1);
            var soft = await Quota(user.Id, app.Id);
            soft!.LockLevel.Should().Be(LockLevel.Soft);
            soft.LastOveruseAt.Should().NotBeNull();

            (await _billing.LockForOveruse(user.Id, LockLevel.Hard)).Should().Be(1);
            (await Quota(user.Id, app.Id)).Should().BeNull();
            (await GetLock(user.Id)).Should().Be(('O', 'H'));

            // The monthly reset lifts the lock and remembers that the account was over its limit
            await _billing.UnlockOveruseAccounts();
            (await GetLock(user.Id)).Should().Be(((char?)null, (char?)null));
            var afterReset = await Quota(user.Id, app.Id);
            afterReset!.LockLevel.Should().BeNull();
            afterReset.LastOveruseAt.Should().NotBeNull();
        }
        finally
        {
            await SetLock(user.Id, null, null);
            await Execute("UPDATE users SET last_overuse_at = NULL WHERE id = @id", new { id = user.Id });
            await _fixture.UserB.DeleteApp(app.Id);
        }
    }

    [Fact]
    public async Task An_overuse_lock_does_not_replace_a_trial_lock()
    {
        var user = await CurrentUser();

        try
        {
            await SetLock(user.Id, 'T', 'S');

            (await _billing.LockForOveruse(user.Id, LockLevel.Hard)).Should().Be(0);
            (await GetLock(user.Id)).Should().Be(('T', 'S'));
        }
        finally
        {
            await SetLock(user.Id, null, null);
        }
    }

    [Theory]
    [InlineData(10, 'S')]
    [InlineData(40, 'H')]
    public async Task An_expired_trial_turns_into_a_hard_lock_after_a_month(int lockedDaysAgo, char expectedLevel)
    {
        var user = await CurrentUser();

        try
        {
            await SetLock(user.Id, 'T', 'S', lockedDaysAgo);

            await _billing.HardLockUsersWithLongExpiredTrials();

            (await GetLock(user.Id)).Should().Be(('T', expectedLevel));
        }
        finally
        {
            await SetLock(user.Id, null, null);
        }
    }

    // Development variants from SubscriptionPlan.DevelopmentPlans
    private const int Plan200k = 85183;
    private const int Plan2M = 85185;

    [Fact]
    public async Task A_new_subscription_or_a_plan_switch_clears_the_overuse_history_and_a_renewal_does_not()
    {
        var user = await CurrentUser();
        var subId = Random.Shared.NextInt64(1_000_000, 9_000_000);

        try
        {
            await SetLastOveruse(user.Id);
            (await PostSubscriptionEvent("subscription_created", subId, Plan200k, user.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await HasOveruseHistory(user.Id)).Should().BeFalse();

            // The same plan again, as a renewal sends it
            await SetLastOveruse(user.Id);
            (await PostSubscriptionEvent("subscription_updated", subId, Plan200k, user.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await HasOveruseHistory(user.Id)).Should().BeTrue();

            (await PostSubscriptionEvent("subscription_updated", subId, Plan2M, user.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await HasOveruseHistory(user.Id)).Should().BeFalse();
        }
        finally
        {
            await Execute("DELETE FROM subscriptions WHERE id = @subId", new { subId = subId.ToString() });
            await Execute("UPDATE users SET last_overuse_at = NULL WHERE id = @id", new { id = user.Id });
            await SetLock(user.Id, null, null);
        }
    }

    private Task SetLastOveruse(string userId)
        => Execute("UPDATE users SET last_overuse_at = now() - interval '1 month' WHERE id = @userId", new { userId });

    private async Task<bool> HasOveruseHistory(string userId)
    {
        using var cn = _fixture.GetService<IDbContext>().Connection;
        return await cn.QuerySingleAsync<bool>("SELECT last_overuse_at IS NOT NULL FROM users WHERE id = @userId", new { userId });
    }

    // Signed with the (empty) development signing secret
    private async Task<HttpResponseMessage> PostSubscriptionEvent(string eventName, long subId, int variantId, string userId)
    {
        var body = "{\"meta\":{\"event_name\":\"" + eventName + "\",\"test_mode\":true,\"custom_data\":{\"user_id\":\"" + userId + "\",\"region\":\"DEV\"}},"
            + "\"data\":{\"id\":\"" + subId + "\",\"type\":\"subscriptions\",\"attributes\":{\"store_id\":30508,\"customer_id\":1234,\"product_id\":42,\"variant_id\":" + variantId
            + ",\"status\":\"active\",\"ends_at\":null,\"urls\":{\"customer_portal\":\"https://example.test/portal\"}}}}";

        using var hmac = new System.Security.Cryptography.HMACSHA256(Array.Empty<byte>());
        var signature = Convert.ToHexString(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

        var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        content.Headers.Add("X-Signature", signature);
        content.Headers.Add("X-Event-Name", eventName);
        return await _fixture.CreateClient().PostAsync("/webhook/lemonsqueezy", content);
    }

    private async Task<UserQuota?> Quota(string userId, string appId)
    {
        var quotas = await _billing.GetUserQuotaForApps([appId]);
        return quotas.SingleOrDefault(q => q.Id == userId);
    }

    private async Task<UserAccount> CurrentUser()
    {
        var me = await _fixture.UserB.Get("/api/_auth/me");
        return (await me.Content.ReadFromJsonAsync<UserAccount>())!;
    }

    private Task SetLock(string userId, char? reason, char? level, int lockedDaysAgo = 0)
    {
        return Execute(
            @"UPDATE users
              SET lock_reason = @reason,
                  lock_level = @level,
                  locked_at = CASE WHEN @reason IS NULL THEN NULL ELSE now() - make_interval(days => @lockedDaysAgo) END
              WHERE id = @userId",
            new { userId, reason = reason?.ToString(), level = level?.ToString(), lockedDaysAgo });
    }

    private async Task<(char?, char?)> GetLock(string userId)
    {
        using var cn = _fixture.GetService<IDbContext>().Connection;
        return await cn.QuerySingleAsync<(char?, char?)>("SELECT lock_reason, lock_level FROM users WHERE id = @userId", new { userId });
    }

    private async Task Execute(string sql, object args)
    {
        using var cn = _fixture.GetService<IDbContext>().Connection;
        await cn.ExecuteAsync(sql, args);
    }
}

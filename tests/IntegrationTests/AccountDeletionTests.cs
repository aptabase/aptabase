using System.Net;
using Xunit;
using AwesomeAssertions;
using Aptabase.Features.Apps;
using Aptabase.IntegrationTests.Clients;

namespace Aptabase.IntegrationTests;

[Collection("Integration Tests")]
public class AccountDeletionTests
{
    private readonly IntegrationTestsFixture _fixture;

    public AccountDeletionTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Deleting_An_Account_Removes_Its_Apps_And_Shares()
    {
        var leaver = new AccountClient(_fixture.CreateClient());
        await leaver.CreateAccount("Robb Stark", $"robb.stark.{Guid.NewGuid()}@got.com");

        var leaverApp = await leaver.CreateApp(Guid.NewGuid().ToString());
        await leaver.ShareApp(leaverApp.Id, _fixture.UserA.Email);

        var appA = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        await _fixture.UserA.ShareApp(appA.Id, leaver.Email);

        var transfer = await _fixture.UserA.Post($"/api/_apps/{appA.Id}/requests", new { targetUserEmail = leaver.Email, purpose = AppRequestPurpose.AppOwnership });
        transfer.StatusCode.Should().Be(HttpStatusCode.OK);

        await Deletion_Waits_For_Every_Subscription_To_Be_Cancelled(leaver);

        var deleted = await leaver.DeleteAccount();
        deleted.StatusCode.Should().Be(HttpStatusCode.OK);
        await _afterDeletion();

        var response = await _fixture.UserA.Get($"/api/_stats/metrics?buildMode=release&appId={leaverApp.Id}&startDate=2026-01-01&endDate=2026-02-01");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var shares = await _fixture.UserA.GetJson<ShareRow[]>($"/api/_apps/{appA.Id}/shares");
        shares.Should().NotContain(s => s.Email == leaver.Email);

        var pending = await _fixture.UserA.Get($"/api/_apps/{appA.Id}/requests?purpose=AppOwnership");
        var pendingBody = await pending.Content.ReadAsStringAsync();
        pendingBody.Should().BeOneOf("", "null");

        var signIn = await leaver.Post("/api/_auth/signin", new { email = leaver.Email });
        signIn.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // Runs on the same account as the rest, because every registration counts against the
    // sign up rate limit. Leaves the account with subscriptions that can all be cancelled.
    private async Task Deletion_Waits_For_Every_Subscription_To_Be_Cancelled(AccountClient leaver)
    {
        var stripe = (FakeStripeClient)_fixture.GetService<Aptabase.Features.Billing.Stripe.IStripeClient>();
        var lemonSqueezy = _fixture.GetService<FakeLemonSqueezyApi>();
        var user = await leaver.GetJson<Aptabase.Features.Authentication.UserAccount>("/api/_auth/me");

        // One subscription at each provider, one LemonSqueezy already cancelled there, and
        // one that expired long ago and is nobody's business any more
        var suffix = Random.Shared.NextInt64(1_000_000, 9_000_000);
        var stripeSub = $"sub_{suffix}";
        var lsSub = suffix.ToString();
        var lsEndedSub = (suffix + 1).ToString();
        var lsExpiredSub = (suffix + 2).ToString();
        await InsertSubscription(stripeSub, "stripe", user.Id, "active");
        await InsertSubscription(lsSub, "lemonsqueezy", user.Id, "active");
        await InsertSubscription(lsEndedSub, "lemonsqueezy", user.Id, "active");
        await InsertSubscription(lsExpiredSub, "lemonsqueezy", user.Id, "expired");
        lemonSqueezy.Subscriptions[lsSub] = "active";
        // LemonSqueezy refuses to cancel what is cancelled already. That is not a failure.
        lemonSqueezy.Subscriptions[lsEndedSub] = "cancelled";
        lemonSqueezy.FailingCancels[lsEndedSub] = HttpStatusCode.UnprocessableEntity;

        // LemonSqueezy is down: the account stays, with its subscriptions, so its owner can
        // still reach the billing portal
        lemonSqueezy.FailingCancels[lsSub] = HttpStatusCode.InternalServerError;
        var refused = await leaver.DeleteAccount();
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("subscription_not_cancelled");
        (await leaver.Get("/api/_auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await CountSubscriptions(user.Id)).Should().Be(4);
        (await leaver.Post($"/api/_billing/portal?subscriptionId={lsSub}", new { })).StatusCode.Should().Be(HttpStatusCode.OK);
        lemonSqueezy.FailingCancels.TryRemove(lsSub, out _);

        // Same when it is Stripe that fails
        stripe.FailingCancels[stripeSub] = true;
        (await leaver.DeleteAccount()).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await leaver.Get("/api/_auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        stripe.FailingCancels.TryRemove(stripeSub, out _);

        // The caller deletes the account next, and that must cancel both at their provider
        _afterDeletion = async () =>
        {
            stripe.Cancelled.Should().Contain(stripeSub);
            lemonSqueezy.Cancelled.Should().Contain(lsSub);
            lemonSqueezy.Cancelled.Should().NotContain(lsExpiredSub);
            (await CountSubscriptions(user.Id)).Should().Be(0);
        };
    }

    private Func<Task> _afterDeletion = () => Task.CompletedTask;

    private async Task InsertSubscription(string id, string provider, string ownerId, string status)
    {
        using var cn = _fixture.GetService<Aptabase.Data.IDbContext>().Connection;
        await Dapper.SqlMapper.ExecuteAsync(cn,
            @"INSERT INTO subscriptions (id, provider, owner_id, customer_id, product_id, variant_id, status, created_at)
              VALUES (@id, @provider, @ownerId, 'cus_1234', 42, 85183, @status, now())",
            new { id, provider, ownerId, status });
    }

    private async Task<long> CountSubscriptions(string ownerId)
    {
        using var cn = _fixture.GetService<Aptabase.Data.IDbContext>().Connection;
        return await Dapper.SqlMapper.ExecuteScalarAsync<long>(cn, "SELECT COUNT(*) FROM subscriptions WHERE owner_id = @ownerId", new { ownerId });
    }

    private record ShareRow(string Email);
}

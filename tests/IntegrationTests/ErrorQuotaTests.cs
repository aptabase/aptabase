using System.Net.Http.Json;
using System.Text.Json;
using Aptabase.Data;
using Aptabase.Features.Authentication;
using Aptabase.Features.ErrorReporting;
using AwesomeAssertions;
using Dapper;
using Xunit;

namespace Aptabase.IntegrationTests;

// The error quota belongs to the account: every app of an owner draws from the same allowance.
[Collection("Integration Tests")]
public class ErrorQuotaTests
{
    private readonly IntegrationTestsFixture _fixture;
    private readonly IDbContext _db;

    public ErrorQuotaTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
        _db = _fixture.GetService<IDbContext>();
    }

    [Fact]
    public async Task All_apps_of_an_account_share_one_error_quota()
    {
        var user = await CurrentUser();
        var first = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var second = await _fixture.UserB.CreateApp(Guid.NewGuid().ToString());
        var deleted = false;

        try
        {
            var before = await _db.GetErrorUsage(user.Id, default);
            var quota = (int)before + 3;

            (await _db.TryConsumeErrorQuota(first.Id, quota, default)).Should().BeTrue();
            (await _db.TryConsumeErrorQuota(first.Id, quota, default)).Should().BeTrue();
            (await _db.TryConsumeErrorQuota(second.Id, quota, default)).Should().BeTrue();

            // The allowance is used up, for either app
            (await _db.TryConsumeErrorQuota(first.Id, quota, default)).Should().BeFalse();
            (await _db.TryConsumeErrorQuota(second.Id, quota, default)).Should().BeFalse();
            (await _db.GetErrorUsage(user.Id, default)).Should().Be(before + 3);

            // Deleting an app does not hand its errors back
            await _fixture.UserB.DeleteApp(first.Id);
            deleted = true;
            (await _db.GetErrorUsage(user.Id, default)).Should().Be(before + 3);
            (await _db.TryConsumeErrorQuota(second.Id, quota, default)).Should().BeFalse();

            // Another account is not affected
            var other = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
            try
            {
                (await _db.TryConsumeErrorQuota(other.Id, ErrorReportingQueries.MonthlyErrorsPerAccount, default)).Should().BeTrue();
            }
            finally
            {
                await ResetCount(other.Id);
                await _fixture.UserA.DeleteApp(other.Id);
            }

            var billing = await (await _fixture.UserB.Get("/api/_billing")).Content.ReadFromJsonAsync<JsonElement>();
            billing.GetProperty("errors").GetProperty("usage").GetInt64().Should().Be(before + 3);
            billing.GetProperty("errors").GetProperty("quota").GetInt32().Should().Be(ErrorReportingQueries.MonthlyErrorsPerAccount);
        }
        finally
        {
            await ResetCount(first.Id);
            await ResetCount(second.Id);
            if (!deleted)
                await _fixture.UserB.DeleteApp(first.Id);
            await _fixture.UserB.DeleteApp(second.Id);
        }
    }

    private async Task<UserAccount> CurrentUser()
    {
        var me = await _fixture.UserB.Get("/api/_auth/me");
        return (await me.Content.ReadFromJsonAsync<UserAccount>())!;
    }

    private async Task ResetCount(string appId)
    {
        using var cn = _db.Connection;
        await cn.ExecuteAsync("UPDATE apps SET error_count = 0 WHERE id = @appId", new { appId });
    }
}

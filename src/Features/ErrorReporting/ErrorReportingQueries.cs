using Dapper;
using Aptabase.Data;

namespace Aptabase.Features.ErrorReporting;

public static class ErrorReportingQueries
{
    // How many errors an account can report per month, across all of its apps
    public const int MonthlyErrorsPerAccount = 10_000;

    /// <summary>
    /// Consumes one unit of the owner's error quota. Each app keeps its own counter, and the
    /// account's usage is their sum, deleted apps included, so that deleting an app does not hand
    /// its errors back. Returns true if the account was under its quota (and the app's count was
    /// incremented), false if the quota is exhausted.
    /// </summary>
    public static async Task<bool> TryConsumeErrorQuota(this IDbContext db, string appId, int quota, CancellationToken cancellationToken)
    {
        var cmd = new CommandDefinition(
            @"UPDATE apps a
              SET error_count = a.error_count + 1
              WHERE a.id = @appId
              AND (SELECT COALESCE(SUM(o.error_count), 0) FROM apps o WHERE o.owner_id = a.owner_id) < @quota
              RETURNING a.id",
            new { appId, quota },
            cancellationToken: cancellationToken
        );

        var id = await db.Connection.ExecuteScalarAsync<string>(cmd);
        return id is not null;
    }

    /// <summary>
    /// The errors an account has reported this month, across all of its apps.
    /// </summary>
    public static async Task<long> GetErrorUsage(this IDbContext db, string ownerId, CancellationToken cancellationToken)
    {
        var cmd = new CommandDefinition(
            "SELECT COALESCE(SUM(error_count), 0) FROM apps WHERE owner_id = @ownerId",
            new { ownerId },
            cancellationToken: cancellationToken
        );

        return await db.Connection.ExecuteScalarAsync<long>(cmd);
    }

    /// <summary>
    /// Resets the per-app error counter for every app. Intended to run on a monthly schedule.
    /// </summary>
    public static async Task<int> ResetAllErrorCounts(this IDbContext db, CancellationToken cancellationToken)
    {
        var cmd = new CommandDefinition(
            "UPDATE apps SET error_count = 0 WHERE error_count > 0",
            cancellationToken: cancellationToken
        );

        return await db.Connection.ExecuteAsync(cmd);
    }
}

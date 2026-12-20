using System.Globalization;
using Aptabase.Features.Stats;
using Microsoft.AspNetCore.Mvc;

namespace Aptabase.Features.QueryApi;

public class QueryApiError
{
    public int Status { get; init; }
    public string Code { get; init; } = "";
    public string Message { get; init; } = "";
    public int? RetryAfterSeconds { get; init; }
    public string? RequiredScope { get; init; }
    public QuotaDecision? Quota { get; init; }

    public static QueryApiError BadRequest(string message) => new() { Status = 400, Code = "invalid_request", Message = message };

    // One answer for a missing app, a foreign app and an app that dropped out of the
    // grant, so app ids cannot be probed
    public static QueryApiError Forbidden() => new() { Status = 403, Code = "forbidden", Message = "This token cannot access the requested app." };

    public static QueryApiError InsufficientScope(string scope) => new()
    {
        Status = 403,
        Code = "insufficient_scope",
        Message = $"This token does not have the {scope} permission.",
        RequiredScope = scope,
    };

    // Written for an agent as much as for a developer: many MCP clients show the model
    // nothing but this text, so it has to say what to do next
    public static QueryApiError Busy()
    {
        var seconds = (int)QueryApiSlots.MaxWait.TotalSeconds;
        return new()
        {
            Status = 429,
            Code = "busy",
            Message = $"This query did not run and was not counted: no query slot came free. A connection can run {QueryApiSlots.PerGrant} queries at the same time. "
                + $"Wait {seconds} seconds, then retry only the queries that failed, {QueryApiSlots.PerGrant} at a time.",
            RetryAfterSeconds = seconds,
        };
    }

    public static QueryApiError SlowedDown(int retryAfterSeconds) => new()
    {
        Status = 429,
        Code = "rate_limited",
        Message = "Too many requests for apps this account cannot access. Try again later.",
        RetryAfterSeconds = retryAfterSeconds,
    };

    // The analytics backend failed, not the caller. Its own status is never passed on: a 401
    // or 403 from there would read as a problem with the caller's token.
    public static QueryApiError Unavailable() => new()
    {
        Status = 503,
        Code = "unavailable",
        Message = "The analytics backend did not answer this query. The request was not counted, try again shortly.",
        RetryAfterSeconds = 5,
    };

    public static QueryApiError NotFound(string message) => new() { Status = 404, Code = "not_found", Message = message };
}

public class QueryApiResult
{
    public object? Data { get; init; }
    public QueryApiError? Error { get; init; }

    public static QueryApiResult Ok(object data) => new() { Data = data };
    public static implicit operator QueryApiResult(QueryApiError error) => new() { Error = error };
}

/// <summary>
/// The filters every stats request shares. The same class binds REST query strings and
/// carries MCP tool arguments, so both surfaces go through one validation.
/// </summary>
public class StatsRequest
{
    [FromQuery(Name = "build_mode")] public string? BuildMode { get; set; }
    [FromQuery(Name = "period")] public string? Period { get; set; }
    [FromQuery(Name = "from")] public string? From { get; set; }
    [FromQuery(Name = "to")] public string? To { get; set; }
    [FromQuery(Name = "granularity")] public string? Granularity { get; set; }
    [FromQuery(Name = "country_code")] public string? CountryCode { get; set; }
    [FromQuery(Name = "os_name")] public string? OsName { get; set; }
    [FromQuery(Name = "device_model")] public string? DeviceModel { get; set; }
    [FromQuery(Name = "event_name")] public string? EventName { get; set; }
    [FromQuery(Name = "app_version")] public string? AppVersion { get; set; }
}

public class BreakdownRequest : StatsRequest
{
    [FromQuery(Name = "dimension")] public string? Dimension { get; set; }
    [FromQuery(Name = "metric")] public string? Metric { get; set; }
    [FromQuery(Name = "limit")] public int? Limit { get; set; }
}

public class SessionsRequest : StatsRequest
{
    [FromQuery(Name = "live")] public bool Live { get; set; }
    [FromQuery(Name = "cursor")] public string? Cursor { get; set; }
}

public record QueryApiWindow(DateTime? From, DateTime? To, GranularityEnum Granularity)
{
    public const string DateFormat = "yyyy-MM-dd HH:mm:ss";

    public string? FromArg => From?.ToString(DateFormat, CultureInfo.InvariantCulture);
    public string? ToArg => To?.ToString(DateFormat, CultureInfo.InvariantCulture);

    // For listings that have a window but no buckets
    public object DescribeRange() => new
    {
        From = From.HasValue ? DateTime.SpecifyKind(From.Value, DateTimeKind.Utc) : (DateTime?)null,
        To = To.HasValue ? DateTime.SpecifyKind(To.Value, DateTimeKind.Utc) : (DateTime?)null,
    };

    public object Describe() => new
    {
        From = From.HasValue ? DateTime.SpecifyKind(From.Value, DateTimeKind.Utc) : (DateTime?)null,
        To = To.HasValue ? DateTime.SpecifyKind(To.Value, DateTimeKind.Utc) : (DateTime?)null,
        Granularity = Granularity.ToString().ToLowerInvariant(),
    };
}

public static class QueryApiValidation
{
    public const int MaxHourlyWindowDays = 7;
    public const int MaxFilterLength = 200;

    public static readonly string[] Periods =
        ["24h", "48h", "today", "yesterday", "7d", "14d", "30d", "month", "last-month", "90d", "180d", "365d", "all"];

    // The only way a column name reaches a query: from this table, never from the caller
    public static readonly IReadOnlyDictionary<string, string> Dimensions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["country"] = "country_code",
        ["region"] = "region_name",
        ["os"] = "os_name",
        ["os_version"] = "os_version",
        ["device"] = "device_model",
        ["app_version"] = "app_version",
        ["app_build_number"] = "app_build_number",
        ["event"] = "event_name",
    };

    public static bool IsValidId(string? value)
        => value is { Length: > 0 and <= 22 } && value.All(char.IsAsciiLetterOrDigit);

    public static bool TryParseBuildMode(string? value, out string buildMode)
    {
        buildMode = string.IsNullOrEmpty(value) ? "release" : value.ToLowerInvariant();
        return buildMode is "release" or "debug";
    }

    /// <summary>
    /// Filters are passed on as plain strings. Commas are refused because the pipes would
    /// read them as a list, and there is no array parameter in the public shape yet.
    /// </summary>
    public static QueryApiError? ValidateFilters(StatsRequest request)
    {
        foreach (var (name, value) in new[]
        {
            ("country_code", request.CountryCode), ("os_name", request.OsName), ("device_model", request.DeviceModel),
            ("event_name", request.EventName), ("app_version", request.AppVersion),
        })
        {
            if (value is null) continue;
            if (value.Length > MaxFilterLength) return QueryApiError.BadRequest($"{name} is too long.");
            if (value.Contains(',')) return QueryApiError.BadRequest($"{name} must be a single value, commas are not supported.");
        }

        return null;
    }

    /// <summary>
    /// Resolves a period preset or an explicit range to a window, and enforces the two
    /// caps that keep a query cheap: hourly buckets only for short windows, and the
    /// longest window the app owner's plan allows.
    /// </summary>
    public static (QueryApiWindow? Window, QueryApiError? Error) ResolveWindow(StatsRequest request, DateTime utcNow, int? maxWindowDays)
    {
        DateTime? from, to;
        GranularityEnum granularity;

        var hasRange = !string.IsNullOrEmpty(request.From) || !string.IsNullOrEmpty(request.To);
        if (hasRange)
        {
            if (!string.IsNullOrEmpty(request.Period))
                return (null, QueryApiError.BadRequest("Use either period or from and to, not both."));

            if (!TryParseDate(request.From, out var parsedFrom) || !TryParseDate(request.To, out var parsedTo))
                return (null, QueryApiError.BadRequest("from and to must both be ISO 8601 date-times."));

            if (parsedTo <= parsedFrom)
                return (null, QueryApiError.BadRequest("to must be later than from."));

            from = parsedFrom;
            to = parsedTo;
            var span = parsedTo - parsedFrom;
            granularity = span.TotalHours < 72 ? GranularityEnum.Hour : span.TotalDays > 90 ? GranularityEnum.Month : GranularityEnum.Day;
        }
        else
        {
            var period = string.IsNullOrEmpty(request.Period) ? "24h" : request.Period;
            if (!Periods.Contains(period))
                return (null, QueryApiError.BadRequest($"period must be one of: {string.Join(", ", Periods)}."));

            (from, to, granularity) = ResolvePeriod(period, utcNow);
        }

        if (!string.IsNullOrEmpty(request.Granularity))
        {
            if (!Enum.TryParse(request.Granularity, ignoreCase: true, out granularity) || !Enum.IsDefined(granularity))
                return (null, QueryApiError.BadRequest("granularity must be hour, day or month."));
        }

        var days = from.HasValue && to.HasValue ? (to.Value - from.Value).TotalDays : double.PositiveInfinity;

        // The hourly branch of every pipe scans raw events
        if (granularity == GranularityEnum.Hour && days > MaxHourlyWindowDays)
            return (null, QueryApiError.BadRequest($"Hourly granularity is available for windows of up to {MaxHourlyWindowDays} days."));

        // A day of slack, so that a calendar month fits a 30-day cap
        if (maxWindowDays.HasValue && days > maxWindowDays.Value + 1)
            return (null, QueryApiError.BadRequest($"The plan of this app's owner allows queries over at most {maxWindowDays} days at a time."));

        return (new QueryApiWindow(from, to, granularity), null);
    }

    private static bool TryParseDate(string? value, out DateTime result)
    {
        result = default;
        if (string.IsNullOrEmpty(value) || value.Length > 40)
            return false;

        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            return false;

        result = parsed.UtcDateTime;
        return true;
    }

    // The dashboard's presets, in UTC. Rolling presets are anchored to the last five-minute
    // mark, so the same question asked twice in a row is the same query and can be
    // answered from the cache.
    //
    // A preset counted in days is that many whole days, today included: it starts at midnight.
    // The daily pipes do not agree on a start in the middle of a day, some count that whole
    // day and some leave it out, so only a start at midnight gives every tool the same days.
    public static (DateTime? From, DateTime? To, GranularityEnum Granularity) ResolvePeriod(string period, DateTime utcNow)
    {
        var now = new DateTime(utcNow.Year, utcNow.Month, utcNow.Day, utcNow.Hour, utcNow.Minute / 5 * 5, 0, DateTimeKind.Utc);
        var startOfDay = now.Date;
        var endOfDay = startOfDay.AddDays(1).AddSeconds(-1);
        var startOfMonth = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        return period switch
        {
            "24h" => (now.AddHours(-24), now, GranularityEnum.Hour),
            "48h" => (now.AddHours(-48), now, GranularityEnum.Hour),
            "today" => (startOfDay, now, GranularityEnum.Hour),
            "yesterday" => (startOfDay.AddDays(-1), startOfDay.AddSeconds(-1), GranularityEnum.Hour),
            "7d" => (startOfDay.AddDays(-6), endOfDay, GranularityEnum.Day),
            "14d" => (startOfDay.AddDays(-13), endOfDay, GranularityEnum.Day),
            "30d" => (startOfDay.AddDays(-29), endOfDay, GranularityEnum.Day),
            "month" => (startOfMonth, endOfDay, GranularityEnum.Day),
            "last-month" => (startOfMonth.AddMonths(-1), startOfMonth.AddSeconds(-1), GranularityEnum.Day),
            "90d" => (startOfDay.AddDays(-89), endOfDay, GranularityEnum.Day),
            "180d" => (startOfDay.AddDays(-179), endOfDay, GranularityEnum.Month),
            "365d" => (startOfDay.AddDays(-364), endOfDay, GranularityEnum.Month),
            _ => (null, null, GranularityEnum.Month),
        };
    }
}

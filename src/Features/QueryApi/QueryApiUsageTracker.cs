using Aptabase.Features.OAuth;

namespace Aptabase.Features.QueryApi;

/// <summary>Without an app key (QUERY_API_USAGE_APP_KEY) nothing is counted or sent.</summary>
public record QueryApiUsageOptions(string? AppKey, bool IsDebug)
{
    public bool Enabled => !string.IsNullOrEmpty(AppKey);

    public static QueryApiUsageOptions From(EnvSettings env)
        => new(env.QueryApiUsageAppKey.Length > 0 ? env.QueryApiUsageAppKey : null, env.IsDevelopment);
}

public readonly record struct QueryApiUsageKey(string Client, string Kind, string Transport, string Endpoint, string Outcome, string Tier);

/// <summary>
/// Counts query API requests in memory by kind of request, so a client in a loop costs one
/// event per interval and not one per request.
///
/// Nothing here identifies an account, a person or an app. A client is named only when it
/// is one we know, never by a name it or its owner chose.
/// </summary>
public class QueryApiUsageTracker
{
    public const string OtherClient = "other";
    public const string ServiceClient = "service";
    public const string NoTier = "none";

    // Guards against a future caller passing free text as an endpoint or an outcome
    public const int MaxKeys = 2_000;

    private readonly bool _enabled;
    private readonly object _lock = new();
    private Dictionary<QueryApiUsageKey, long> _counts = new();

    public QueryApiUsageTracker(QueryApiUsageOptions options)
    {
        _enabled = (options ?? throw new ArgumentNullException(nameof(options))).Enabled;
    }

    public void Record(QueryApiPrincipal principal, string endpoint, string outcome, QueryApiTier? tier)
    {
        if (!_enabled)
            return;

        var grant = principal.Grant;
        var key = new QueryApiUsageKey(
            ClientLabel(grant),
            grant.IsService ? OAuthGrant.KindService : OAuthGrant.KindUser,
            principal.Transport,
            endpoint,
            outcome,
            tier?.Name ?? NoTier);

        lock (_lock)
        {
            if (_counts.TryGetValue(key, out var count))
                _counts[key] = count + 1;
            else if (_counts.Count < MaxKeys)
                _counts[key] = 1;
        }
    }

    public IReadOnlyDictionary<QueryApiUsageKey, long> Drain()
    {
        lock (_lock)
        {
            var drained = _counts;
            _counts = new Dictionary<QueryApiUsageKey, long>();
            return drained;
        }
    }

    public static string ClientLabel(OAuthGrant grant)
    {
        if (grant.IsService)
            return ServiceClient;

        return OAuthClients.KnownName(grant.ClientId) ?? OtherClient;
    }
}

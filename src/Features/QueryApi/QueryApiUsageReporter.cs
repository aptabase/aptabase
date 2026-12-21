using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Aptabase.Features.Ingestion;
using Aptabase.Features.Ingestion.Buffer;

namespace Aptabase.Features.QueryApi;

/// <summary>
/// Sends what <see cref="QueryApiUsageTracker"/> counted to our own Aptabase app: one event
/// per kind of request seen in the interval, with how many there were in "count".
/// </summary>
public class QueryApiUsageReporter : BackgroundService
{
    public const string EventName = "query_api_request";
    public const string SdkVersion = "aptabase-server@1.0.0";

    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private readonly QueryApiUsageTracker _tracker;
    private readonly QueryApiUsageOptions _options;
    private readonly IEventBuffer _buffer;
    private readonly IIngestionCache _apps;
    private readonly ILogger _logger;

    // One session per instance and UTC day, not one for every interval
    private string _sessionId = "";
    private DateOnly _sessionDay;

    public QueryApiUsageReporter(
        QueryApiUsageTracker tracker,
        QueryApiUsageOptions options,
        IEventBuffer buffer,
        IIngestionCache apps,
        ILogger<QueryApiUsageReporter> logger)
    {
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
        _apps = apps ?? throw new ArgumentNullException(nameof(apps));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
            return;

        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await FlushAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }

        using var timeout = new CancellationTokenSource(ShutdownTimeout);
        await FlushAsync(timeout.Token);
    }

    public async Task<int> FlushAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
            return 0;

        try
        {
            // Resolved before the counts are taken: if the lookup fails they stay where
            // they are and go out with the next interval
            var app = await _apps.FindByAppKey(_options.AppKey!, cancellationToken);

            var counts = _tracker.Drain();
            if (counts.Count == 0 || string.IsNullOrEmpty(app.Id) || app.IsLocked)
                return 0;

            var now = DateTime.UtcNow;
            var events = BuildEvents(counts, app.Id, SessionFor(now), now, _options.IsDebug);
            _buffer.AddRange(ref events);
            return events.Length;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not report query API usage, the counts are kept for the next interval");
            return 0;
        }
    }

    public static TrackingEvent[] BuildEvents(IReadOnlyDictionary<QueryApiUsageKey, long> counts, string appId, string sessionId, DateTime timestamp, bool isDebug)
    {
        return counts.Select(c => new TrackingEvent
        {
            // No address and one fixed agent: the daily user hash is the same for every
            // instance, so the server counts as one user and no request can be told apart
            ClientIpAddress = "",
            UserAgent = "aptabase-server",

            AppId = appId,
            EventName = EventName,
            Timestamp = timestamp,
            SessionId = sessionId,
            OSName = "",
            OSVersion = "",
            DeviceModel = "",
            Locale = "",
            AppVersion = "",
            AppBuildNumber = "",
            EngineName = "",
            EngineVersion = "",
            SdkVersion = SdkVersion,
            CountryCode = "",
            RegionName = "",
            StringProps = new JsonObject
            {
                ["client"] = c.Key.Client,
                ["endpoint"] = c.Key.Endpoint,
                ["kind"] = c.Key.Kind,
                ["outcome"] = c.Key.Outcome,
                ["tier"] = c.Key.Tier,
                ["transport"] = c.Key.Transport,
            }.ToJsonString(),
            NumericProps = new JsonObject { ["count"] = c.Value }.ToJsonString(),
            IsDebug = isDebug,
        }).ToArray();
    }

    private string SessionFor(DateTime now)
    {
        var day = DateOnly.FromDateTime(now);
        if (_sessionId.Length == 0 || day != _sessionDay)
        {
            _sessionDay = day;
            _sessionId = NewSessionId(now);
        }

        return _sessionId;
    }

    // The shape the SDKs use: seconds since the epoch followed by eight random digits
    public static string NewSessionId(DateTime now)
    {
        var seconds = new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc)).ToUnixTimeSeconds();
        return (seconds * 100_000_000L + RandomNumberGenerator.GetInt32(0, 100_000_000)).ToString();
    }
}

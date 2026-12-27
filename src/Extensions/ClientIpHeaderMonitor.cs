namespace Microsoft.AspNetCore.Http;

/// <summary>
/// Reports requests on which TRUSTED_CLIENT_IP_HEADER is missing or is not an IP address.
/// Those fall back to the connection address, which many clients share behind a proxy, so
/// this has to be noticed: it is an error to put an alarm on. Logged at most once a minute,
/// because it can happen on every request and a caller that skips the proxy can cause it.
/// The value itself is never logged, it can be somebody's address.
/// </summary>
public class ClientIpHeaderMonitor
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private DateTimeOffset _nextLogAt = DateTimeOffset.MinValue;
    private long _count;

    public ClientIpHeaderMonitor(ILogger<ClientIpHeaderMonitor> logger, TimeProvider? time = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    public void Report(string header, string problem)
    {
        long count;
        lock (_lock)
        {
            _count++;
            var now = _time.GetUtcNow();
            if (now < _nextLogAt)
                return;

            count = _count;
            _count = 0;
            _nextLogAt = now + Interval;
        }

        _logger.LogError("Trusted client IP header {Header} is {Problem}, using the connection address instead. {Count} lookups affected since the last report.", header, problem, count);
    }
}

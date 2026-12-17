namespace Aptabase.Features.QueryApi;

/// <summary>
/// How many query API queries may run at the same time: per grant, and in total on this
/// instance. A query that finds no free slot waits for one, first come first served, so a
/// client that sends a burst is slowed down instead of refused. The number that runs at
/// once stays the same, and that is what the analytics backend feels.
/// </summary>
public class QueryApiSlots
{
    public const int PerGrant = 2;

    // A waiting request holds a connection that ingestion could need, so a grant cannot
    // park an unlimited number of them
    public const int MaxWaitingPerGrant = 20;

    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _all;
    private readonly Dictionary<string, GrantSlots> _grants = new(StringComparer.Ordinal);

    public QueryApiSlots(int total) => _all = new SemaphoreSlim(total, total);

    /// <summary>
    /// Waits up to <paramref name="maxWait"/> for a slot. Dispose the result to free it.
    /// Null when none came free in time, or when the grant has too many queries waiting.
    /// </summary>
    public async Task<IDisposable?> EnterAsync(string grantId, TimeSpan maxWait, CancellationToken cancellationToken)
    {
        var grant = Join(grantId);
        if (grant is null)
            return null;

        var started = TimeProvider.System.GetTimestamp();
        var hasGrantSlot = false;
        var entered = false;
        try
        {
            // The grant's own slot first: its waiting queries must not hold up other grants
            hasGrantSlot = await grant.Slots.WaitAsync(maxWait, cancellationToken);
            if (!hasGrantSlot)
                return null;

            var left = maxWait - TimeProvider.System.GetElapsedTime(started);
            entered = await _all.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, cancellationToken);
            return entered ? new Slot(this, grantId, grant) : null;
        }
        finally
        {
            if (!entered)
                Leave(grantId, grant, hasGrantSlot);
        }
    }

    private GrantSlots? Join(string grantId)
    {
        lock (_grants)
        {
            if (!_grants.TryGetValue(grantId, out var grant))
                _grants[grantId] = grant = new GrantSlots();

            if (grant.Queries >= PerGrant + MaxWaitingPerGrant)
                return null;

            grant.Queries++;
            return grant;
        }
    }

    private void Leave(string grantId, GrantSlots grant, bool hasGrantSlot)
    {
        lock (_grants)
        {
            if (hasGrantSlot)
                grant.Slots.Release();

            if (--grant.Queries == 0)
                _grants.Remove(grantId);
        }
    }

    private sealed class GrantSlots
    {
        public SemaphoreSlim Slots { get; } = new(PerGrant, PerGrant);

        // Running and waiting. The entry is dropped when the last one leaves.
        public int Queries { get; set; }
    }

    private sealed class Slot(QueryApiSlots owner, string grantId, GrantSlots grant) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            owner._all.Release();
            owner.Leave(grantId, grant, hasGrantSlot: true);
        }
    }
}

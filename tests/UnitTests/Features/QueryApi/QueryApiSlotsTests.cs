using Aptabase.Features.QueryApi;
using AwesomeAssertions;
using Xunit;

namespace Aptabase.UnitTests.Features.QueryApi;

public class QueryApiSlotsTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private static Task<IDisposable?> Enter(QueryApiSlots slots, string grant, TimeSpan? wait = null, CancellationToken token = default)
        => slots.EnterAsync(grant, wait ?? Short, token);

    [Fact]
    public async Task A_grant_runs_two_at_a_time_and_the_next_gets_the_freed_slot()
    {
        var slots = new QueryApiSlots(16);
        var first = await Enter(slots, "g");
        (await Enter(slots, "g")).Should().NotBeNull();

        var third = Enter(slots, "g", Long);
        await Task.Delay(Short);
        third.IsCompleted.Should().BeFalse("both slots are taken");
        (await Enter(slots, "other")).Should().NotBeNull("the limit is per grant");

        first!.Dispose();
        (await third).Should().NotBeNull();
    }

    [Fact]
    public async Task A_query_that_waits_too_long_is_refused_and_leaves_nothing_behind()
    {
        var slots = new QueryApiSlots(16);
        var first = await Enter(slots, "g");
        var second = await Enter(slots, "g");

        (await Enter(slots, "g")).Should().BeNull();

        first!.Dispose();
        first.Dispose(); // a second dispose must not free another slot
        second!.Dispose();

        (await Enter(slots, "g")).Should().NotBeNull();
        (await Enter(slots, "g")).Should().NotBeNull();
        (await Enter(slots, "g")).Should().BeNull();
    }

    [Fact]
    public async Task A_client_that_gives_up_while_waiting_does_not_keep_a_slot()
    {
        var slots = new QueryApiSlots(16);
        var first = await Enter(slots, "g");
        var second = await Enter(slots, "g");

        using var cancel = new CancellationTokenSource();
        var waiting = Enter(slots, "g", Long, cancel.Token);
        await cancel.CancelAsync();
        await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<OperationCanceledException>();

        first!.Dispose();
        second!.Dispose();
        (await Enter(slots, "g")).Should().NotBeNull();
        (await Enter(slots, "g")).Should().NotBeNull();
    }

    [Fact]
    public async Task All_grants_together_stay_within_the_total()
    {
        var slots = new QueryApiSlots(3);
        var first = await Enter(slots, "a");
        await Enter(slots, "a");
        await Enter(slots, "b");

        (await Enter(slots, "c")).Should().BeNull("the instance is full");

        // The refusal gave c its own slots back
        var waiting = Enter(slots, "c", Long);
        first!.Dispose();
        (await waiting).Should().NotBeNull();
        (await Enter(slots, "c")).Should().BeNull();
    }

    [Fact]
    public async Task Only_so_many_queries_of_a_grant_may_wait()
    {
        var slots = new QueryApiSlots(16);
        var running = new[] { await Enter(slots, "g"), await Enter(slots, "g") };
        var waiting = Enumerable.Range(0, QueryApiSlots.MaxWaitingPerGrant).Select(_ => Enter(slots, "g", Long)).ToArray();

        var refused = Enter(slots, "g", Long);
        refused.IsCompleted.Should().BeTrue("it is refused at once");
        (await refused).Should().BeNull();

        foreach (var slot in running)
            slot!.Dispose();
        foreach (var task in waiting)
            (await task)!.Dispose();

        (await Enter(slots, "g")).Should().NotBeNull();
    }
}

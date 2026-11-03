using Loum.Core;

namespace Loum.Tests.Core;

/// <summary>
/// The sim's events (decision 162): a reader sees each event once, in publishing order, whether it
/// reads in the publisher's tick or the next; older ones are gone.
/// </summary>
public sealed class EventsTests
{
    private static (SimEvents All, Events<int> Ints) New()
    {
        var all = new SimEvents();
        return (all, all.Add<int>());
    }

    [Fact]
    public void A_reader_sees_what_was_published_since_it_last_read_in_order()
    {
        var (_, ints) = New();
        var reader = ints.Reader();
        ints.Publish(1);
        ints.Publish(2);

        Assert.Equal([1, 2], reader.Read().ToArray());
        ints.Publish(3);
        Assert.Equal([3], reader.Read().ToArray());
        Assert.Empty(reader.Read().ToArray());
    }

    [Fact]
    public void A_reader_running_before_the_publisher_sees_the_last_ticks_events_next_tick()
    {
        var (all, ints) = New();
        var early = ints.Reader(); // reads before the publisher each tick
        var late = ints.Reader(); // reads after it

        all.NextTick();
        Assert.Empty(early.Read().ToArray());
        ints.Publish(7);
        Assert.Equal([7], late.Read().ToArray());
        all.NextTick();
        Assert.Equal([7], early.Read().ToArray()); // a tick later, still there
        Assert.Empty(late.Read().ToArray()); // never twice
    }

    [Fact]
    public void Events_older_than_the_last_tick_are_gone()
    {
        var (all, ints) = New();
        var reader = ints.Reader();
        ints.Publish(1);
        all.NextTick();
        ints.Publish(2);
        all.NextTick();
        ints.Publish(3);

        Assert.Equal([2, 3], reader.Read().ToArray());
    }

    [Fact]
    public void A_reader_made_later_sees_only_what_comes_after()
    {
        var (_, ints) = New();
        ints.Publish(1);
        var reader = ints.Reader();
        ints.Publish(2);

        Assert.Equal([2], reader.Read().ToArray());
    }

    [Fact]
    public void A_tick_with_many_events_keeps_them_all()
    {
        var (all, ints) = New();
        var reader = ints.Reader();
        for (var i = 0; i < 1_000; i++)
            ints.Publish(i);
        all.NextTick();

        Assert.Equal(ValueEnumerable.Range(0, 1_000).ToArray(), reader.Read().ToArray());
    }

    [Fact]
    public void A_kind_is_found_by_its_type()
    {
        var (all, ints) = New();

        Assert.Same(ints, all.Of<int>());
    }

    [Fact]
    public void A_kind_is_added_once()
    {
        var (all, _) = New();

        var error = Assert.Throws<InvalidOperationException>(() => all.Add<int>());

        Assert.Equal("The sim has events of Int32 already: each kind is added once.", error.Message);
    }

    [Fact]
    public void A_split_pass_events_come_out_in_worker_order_worker_0s_at_once()
    {
        var all = new SimEvents(workers: 3);
        var ints = all.Add<int>();
        var reader = ints.Reader();

        ints.Publish(worker: 2, 5);
        ints.Publish(worker: 0, 1);
        ints.Publish(worker: 1, 3);
        ints.Publish(worker: 2, 6);
        ints.Publish(worker: 1, 4);
        ints.Publish(worker: 0, 2);
        Assert.Equal([1, 2], reader.Read().ToArray()); // the others wait for the merge

        ints.Merge();
        Assert.Equal([3, 4, 5, 6], reader.Read().ToArray());
        ints.Merge(); // nothing left
        Assert.Empty(reader.Read().ToArray());
    }

    [Fact]
    public void A_merge_grows_the_stream_and_the_workers_buffers()
    {
        var ints = new SimEvents(workers: 2).Add<int>();
        var reader = ints.Reader();

        for (var i = 0; i < 100; i++)
            ints.Publish(worker: 1, i);
        ints.Merge();

        Assert.Equal(ValueEnumerable.Range(0, 100).ToArray(), reader.Read().ToArray());
    }

    [Fact]
    public void A_stream_needs_a_worker() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimEvents(workers: 0).Add<int>());

    [Fact]
    public void A_zones_pass_refuses_events_for_fewer_workers_than_its_pool()
    {
        using var world = new Loum.Ecs.World();
        using var workers = new Workers(3);
        var events = new SimEvents(workers: 2).Add<ZoneChanged>();

        var error = Assert.Throws<ArgumentException>(() =>
            new ThresholdsSystem(world, [], events, new StatMarks(), workers)
        );

        Assert.StartsWith("The events take 2 worker(s), the pool has 3", error.Message);
    }
}

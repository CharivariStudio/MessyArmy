using Loum.Authoring;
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

    private readonly struct ByValue : IEventKey<long>
    {
        public ulong Of(in long value) => (ulong)value;
    }

    // Counts what the sort reads, so a test sees it did no more than a scan. Static, a key being a
    // struct the sort makes itself; a class's tests don't run at once.
    private readonly struct CountingKey : IEventKey<long>
    {
        public static int Reads { get; set; }

        public ulong Of(in long value)
        {
            Reads++;
            return (ulong)value;
        }
    }

    // Sorts by the tens, so two events tie and their units show which came first.
    private readonly struct ByTens : IEventKey<long>
    {
        public ulong Of(in long value) => (ulong)(value / 10);
    }

    [Fact]
    public void A_sort_reaches_only_what_came_since()
    {
        var all = new SimEvents();
        var values = all.AddSorted<long, ByValue>();
        values.Publish(200); // gone by the sort, so its numbers don't start at 0
        all.NextTick();
        values.Publish(100); // the last tick's
        all.NextTick();
        values.Publish(50); // this tick's, an earlier pass's
        var published = values.End;
        foreach (var value in (long[])[3, 1, 2])
            values.Publish(value);
        Assert.Equal(1, values.First);

        values.EndPass(published);
        values.SortPasses();

        Assert.Equal([100L, 50, 1, 2, 3], values.From(0).ToArray());
    }

    [Fact]
    public void A_sort_of_what_is_in_order_only_scans_it()
    {
        var values = new SimEvents().AddSorted<long, CountingKey>();
        var reader = values.Reader();
        foreach (var value in (long[])[1, 2, 2, 3])
            values.Publish(value);
        values.EndPass(0);
        CountingKey.Reads = 0;

        values.SortPasses();

        Assert.Equal(5, CountingKey.Reads); // the first, then each of them in the scan
        Assert.Equal([1L, 2, 2, 3], reader.Read().ToArray());
    }

    [Fact]
    public void A_sort_of_nothing_or_of_one_reads_nothing()
    {
        var values = new SimEvents().AddSorted<long, CountingKey>();
        CountingKey.Reads = 0;

        values.EndPass(values.End);
        values.SortPasses();
        values.Publish(1);
        values.EndPass(0);
        values.SortPasses();

        Assert.Equal(0, CountingKey.Reads);
    }

    [Fact]
    public void A_sort_after_a_merge_orders_every_workers_events_as_one()
    {
        var values = new SimEvents(workers: 3).AddSorted<long, ByValue>();
        var reader = values.Reader();
        var published = values.End;

        values.Publish(worker: 2, 5);
        values.Publish(worker: 0, 4);
        values.Publish(worker: 1, 1);
        values.Publish(worker: 2, 2);
        values.Merge();
        values.EndPass(published);

        Assert.Equal([1L, 2, 4, 5], reader.Read().ToArray());
    }

    [Theory]
    [InlineData(1L)] // one byte differing: the sorted events end in the buffer, and come back
    [InlineData(300L)] // two: they end where they began
    [InlineData(70_000L)] // three: in the buffer again
    [InlineData(1L << 40)] // one, with the bytes below it all alike
    [InlineData((1L << 40) + 1)] // two, with bytes between them all alike
    public void A_sort_orders_keys_that_differ_in_any_of_their_bytes(long step)
    {
        var values = new SimEvents().AddSorted<long, ByValue>();
        var reader = values.Reader();
        long[] shuffled = [.. ValueEnumerable.Range(0, 200).Select(i => (i + 1) * step)];
        new Random(1).Shuffle(shuffled);
        foreach (var value in shuffled)
            values.Publish(value);

        values.EndPass(0);

        Assert.Equal(ValueEnumerable.Range(0, 200).Select(i => (i + 1) * step).ToArray(), reader.Read().ToArray());
    }

    [Fact]
    public void A_sort_keeps_a_ties_events_in_the_order_they_were_published()
    {
        var values = new SimEvents().AddSorted<long, ByTens>();
        var reader = values.Reader();
        foreach (var value in (long[])[21, 12, 25, 11, 2, 19])
            values.Publish(value);

        values.EndPass(0);

        Assert.Equal([2L, 12, 11, 19, 21, 25], reader.Read().ToArray());
    }

    [Fact]
    public void A_sort_grows_its_buffer_to_what_it_sorts()
    {
        var values = new SimEvents().AddSorted<long, ByValue>();
        var reader = values.Reader();
        values.Publish(2);
        values.Publish(1);
        values.EndPass(0);
        values.SortPasses(); // two events: its buffer holds two
        var published = values.End;
        for (var value = 1_000L; value > 0; value--)
            values.Publish(value);

        values.EndPass(published);

        Assert.Equal(
            [1L, 2, .. ValueEnumerable.Range(1, 1_000).Select(static i => (long)i).ToArray()],
            reader.Read().ToArray()
        );
    }

    // ---------- decision 405: when the sort runs

    private static void Reversed(Events<long> values, long from)
    {
        foreach (var value in (long[])[3, 2, 1])
            values.Publish(value);
        values.EndPass(from);
    }

    [Fact]
    public void A_stream_nobody_reads_sorts_nothing()
    {
        var all = new SimEvents();
        var values = all.AddSorted<long, ByValue>();
        Reversed(values, 0);

        all.NextTick();
        all.NextTick();

        Assert.Equal(0, all.Sorts.Scans);
    }

    [Fact]
    public void A_pass_stays_as_published_until_a_read()
    {
        var all = new SimEvents();
        var values = all.AddSorted<long, ByValue>();
        Reversed(values, 0);

        Assert.Equal([3L, 2, 1], values.From(0).ToArray());
    }

    [Fact]
    public void The_first_read_sorts_once_and_a_second_reader_gets_the_same_order()
    {
        var all = new SimEvents();
        var values = all.AddSorted<long, ByValue>();
        var first = values.Reader();
        var second = values.Reader();
        Reversed(values, 0);

        Assert.Equal([1L, 2, 3], first.Read().ToArray());
        Assert.Equal((1L, 1L), (all.Sorts.Scans, all.Sorts.Sorts));
        Assert.Equal([1L, 2, 3], second.Read().ToArray());
        Assert.Empty(first.Read().ToArray());
        Assert.Equal((1L, 1L), (all.Sorts.Scans, all.Sorts.Sorts));
    }

    [Fact]
    public void A_read_sorts_each_pass_on_its_own_passes_in_the_order_they_ran()
    {
        var values = new SimEvents().AddSorted<long, ByValue>();
        var reader = values.Reader();
        Reversed(values, 0);
        var second = values.End;
        foreach (var value in (long[])[9, 0])
            values.Publish(value);
        values.EndPass(second);

        Assert.Equal([1L, 2, 3, 0, 9], reader.Read().ToArray());
    }

    [Fact]
    public void A_reader_of_last_ticks_pass_then_this_ticks_gets_each_sorted()
    {
        var all = new SimEvents();
        var values = all.AddSorted<long, ByValue>();
        var reader = values.Reader();
        Reversed(values, 0);
        Assert.Equal([1L, 2, 3], reader.Read().ToArray());

        all.NextTick();
        var second = values.End;
        foreach (var value in (long[])[9, 0])
            values.Publish(value);
        values.EndPass(second);

        Assert.Equal([0L, 9], reader.Read().ToArray());
    }

    [Fact]
    public void A_pass_gone_with_its_tick_is_forgotten_and_the_next_still_sorts()
    {
        var all = new SimEvents();
        var values = all.AddSorted<long, ByValue>();
        Reversed(values, 0); // never read
        all.NextTick();
        var second = values.End;
        foreach (var value in (long[])[6, 5])
            values.Publish(value);
        values.EndPass(second);
        all.NextTick(); // the first pass goes, the second is the last tick's
        var reader = values.Reader();
        Assert.Equal([1L], [values.PassesFrom(0).Length]);
        Assert.Empty(reader.Read().ToArray());

        Assert.Equal([5L, 6], values.From(0).ToArray()); // sorted by that read, though it read none of them
    }

    [Fact]
    public void A_stream_with_no_order_stays_as_published_when_read()
    {
        var all = new SimEvents();
        var values = all.Add<long>();
        var reader = values.Reader();
        Reversed(values, 0);

        Assert.Equal([3L, 2, 1], reader.Read().ToArray());
        Assert.Equal(0, all.Sorts.Scans);
    }

    [Fact]
    public void A_saves_rows_are_sorted_and_leave_the_stream_as_it_was()
    {
        var values = new SimEvents().AddSorted<long, ByValue>();
        Reversed(values, 0);

        var rows = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, long>(values.Rows);

        Assert.Equal([1L, 2, 3], rows.ToArray());
        Assert.Equal([3L, 2, 1], values.From(0).ToArray());
    }

    [Fact]
    public void A_saves_rows_read_twice_read_alike_and_count_no_sort()
    {
        var all = new SimEvents();
        var values = all.AddSorted<long, ByValue>();
        Reversed(values, 0);

        var once = values.Rows.ToArray();
        var twice = values.Rows.ToArray();

        Assert.Equal(once, twice);
        Assert.Equal(0, all.Sorts.Scans); // a save's copy is no sort of the stream's
    }

    [Fact]
    public void A_saves_rows_of_a_stream_read_already_are_its_own()
    {
        var values = new SimEvents().AddSorted<long, ByValue>();
        var reader = values.Reader();
        Reversed(values, 0);
        reader.Read();

        var rows = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, long>(values.Rows);

        Assert.Equal([1L, 2, 3], rows.ToArray());
    }

    // ---------- #88: a reader of passes meets every event

    private static ZoneChanged Change(long unit) =>
        new(default, new SimId(unit), new GaugeRef(0), new ZoneRef(0), new ZoneRef(1));

    [Theory]
    [InlineData(0)] // before the passes
    [InlineData(1)] // between two
    [InlineData(2)] // after them
    public void A_zone_change_published_outside_a_pass_is_refused_by_a_reader_of_passes(int stray)
    {
        var changes = new SimEvents().AddSorted<ZoneChanged, ZoneChangedBySimId>();
        var reader = changes.PassesReader();
        for (var pass = 0; pass < 2; pass++)
        {
            if (stray == pass)
                changes.Publish(Change(9)); // no EndPass: event number `stray`
            var published = changes.End;
            changes.Publish(Change(pass + 1));
            changes.EndPass(published);
        }
        if (stray == 2)
            changes.Publish(Change(9));

        var error = Assert.Throws<InvalidOperationException>(() => reader.ReadPasses().Length);

        Assert.StartsWith($"Events of ZoneChanged {stray} to {stray} were published outside a pass", error.Message);
    }

    [Fact]
    public void A_reader_of_passes_gets_every_pass_since_it_last_read()
    {
        var all = new SimEvents();
        var values = all.AddSorted<long, ByValue>();
        var reader = values.PassesReader();
        Reversed(values, 0);
        Assert.Equal([new EventPass(0, 3)], reader.ReadPasses().ToArray());
        all.NextTick();
        var second = values.End;
        Reversed(values, second);
        var third = values.End;
        Reversed(values, third);

        Assert.Equal([new EventPass(3, 6), new EventPass(6, 9)], reader.ReadPasses().ToArray());
        Assert.Empty(reader.ReadPasses().ToArray());
    }

    [Fact]
    public void A_reader_of_passes_left_behind_reads_what_the_two_ticks_kept()
    {
        var all = new SimEvents();
        var values = all.AddSorted<long, ByValue>();
        var reader = values.PassesReader();
        Reversed(values, 0); // gone with its tick, unread
        all.NextTick();
        all.NextTick();
        var kept = values.End;
        Reversed(values, kept);

        Assert.Equal([new EventPass(3, 6)], reader.ReadPasses().ToArray());
    }

    [Fact]
    public void A_reader_not_made_for_passes_is_refused_by_ReadPasses()
    {
        var values = new SimEvents().AddSorted<long, ByValue>();
        var reader = values.Reader();

        var error = Assert.Throws<InvalidOperationException>(() => reader.ReadPasses().Length);

        Assert.StartsWith("This reader of Int64 wasn't made to read passes", error.Message);
    }

    [Fact]
    public void A_reader_of_passes_is_put_back_only_at_its_streams_end()
    {
        // A restored stream notes no pass, so behind its end it would meet events outside every pass.
        var values = new SimEvents().AddSorted<long, ByValue>();
        IReaderPlace passes = values.PassesReader();
        Reversed(values, 0);

        Assert.False(passes.Restore(2));
        Assert.Equal(0, passes.Seen); // nothing moved
        Assert.True(passes.Restore(3));
    }

    [Fact]
    public void A_reader_of_events_is_put_back_behind_its_streams_end()
    {
        // It reads the events as they are, passes or none.
        var values = new SimEvents().AddSorted<long, ByValue>();
        IReaderPlace events = values.Reader();
        Reversed(values, 0);

        Assert.True(events.Restore(2));
        Assert.Equal(2, events.Seen);
    }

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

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
}

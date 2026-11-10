using Loum.Presentation;

namespace Loum.Tests.Presentation;

/// <summary>
/// A presenter's fixed-step clock and the sim's time in presenter units (#104): ticks taken from real time at the
/// data's rate, what's left as the interpolation factor, a slow frame capped; <see cref="SimTime"/> compared by time.
/// </summary>
public sealed class TickClockTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(50);

    [Fact]
    public void A_frame_runs_the_ticks_its_time_holds_and_keeps_the_rest_as_alpha()
    {
        var clock = new TickClock(Tick);

        Assert.Equal(0, clock.Advance(TimeSpan.FromMilliseconds(16)));
        Assert.Equal(0, clock.Advance(TimeSpan.FromMilliseconds(16)));
        Assert.Equal(0.64f, clock.Alpha, 3);
        Assert.Equal(1, clock.Advance(TimeSpan.FromMilliseconds(20)));
        Assert.Equal(0.04f, clock.Alpha, 3);
        Assert.Equal(2, clock.Advance(TimeSpan.FromMilliseconds(100)));
        Assert.Equal(0.04f, clock.Alpha, 3);
    }

    [Fact]
    public void A_frame_slower_than_its_most_ticks_drops_the_rest()
    {
        var clock = new TickClock(Tick, most: 3);

        Assert.Equal(3, clock.Advance(TimeSpan.FromSeconds(1)));
        Assert.Equal(0, clock.Alpha);
        Assert.Equal(1, clock.Advance(Tick));
    }

    [Fact]
    public void A_clock_refuses_what_has_no_meaning()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TickClock(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TickClock(Tick, most: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TickClock(Tick).Advance(TimeSpan.FromTicks(-1)));
    }

    [Fact]
    public void A_sim_time_is_its_ticks_over_its_rate()
    {
        var at20 = new SimTime(30, 20);

        Assert.Equal(TimeSpan.FromSeconds(1.5), at20.Elapsed);
        Assert.Equal(1.5, at20.Seconds);
        Assert.Equal(30, at20.Ticks);
        Assert.Equal("00:00:01.5000000", at20.ToString());
    }

    [Fact]
    public void Sim_times_compare_by_their_time_whatever_their_tick_rate()
    {
        var at20 = new SimTime(30, 20);
        var at60 = new SimTime(90, 60);
        var later = new SimTime(31, 20);

        Assert.True(at20 == at60);
        Assert.Equal(at20.GetHashCode(), at60.GetHashCode());
        Assert.True(at20.Equals((object)at60));
        Assert.False(at20.Equals("1.5 s"));
        Assert.True(at20 != later);
        Assert.True(at20 < later && later > at60 && at20 <= at60 && at60 >= at20);
    }

    [Fact]
    public void The_default_sim_time_is_tick_zero()
    {
        Assert.Equal(TimeSpan.Zero, default(SimTime).Elapsed);
        Assert.Equal(0, default(SimTime).Seconds);
    }

    [Fact]
    public void A_sim_time_refuses_negative_ticks_and_no_rate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimTime(-1, 20));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimTime(1, 0));
    }
}

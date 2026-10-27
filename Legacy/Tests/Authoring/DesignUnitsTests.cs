using Messy.Authoring;

namespace Messy.Tests.Authoring;

public class DesignUnitsTests
{
    [Theory]
    [InlineData("500ms", 10)]
    [InlineData("30s", 600)]
    [InlineData("5m", 6000)]
    [InlineData("0.5s", 10)]
    public void Durations_convert_to_ticks(string text, long ticks)
    {
        Assert.True(DesignUnits.TryParseDuration(text, out var seconds));
        Assert.True(DesignUnits.TryToTicks(seconds, 20, out var result));
        Assert.Equal(ticks, result);
    }

    [Fact]
    public void A_duration_that_is_not_whole_ticks_is_rejected()
    {
        Assert.True(DesignUnits.TryParseDuration("0.33s", out var seconds));
        Assert.False(DesignUnits.TryToTicks(seconds, 20, out _));
    }

    [Theory]
    [InlineData("5")]
    [InlineData("5 s")]
    [InlineData("1h")]
    [InlineData("")]
    public void Malformed_durations_are_rejected(string text) =>
        Assert.False(DesignUnits.TryParseDuration(text, out _));

    [Theory]
    [InlineData(10, UnitKind.Integer, 10)]
    [InlineData(0.5, UnitKind.NeedPercent, 50)]
    [InlineData(2.5, UnitKind.TilesPerSecond, 125)]
    [InlineData(1.5, UnitKind.Tiles, 1500)]
    public void Values_convert_to_sim_units(double value, UnitKind kind, long expected)
    {
        Assert.True(DesignUnits.TryConvert((decimal)value, kind, 20, out var sim));
        Assert.Equal(expected, sim);
    }

    [Theory]
    [InlineData(0.5, UnitKind.Integer)]
    [InlineData(0.005, UnitKind.NeedPercent)]
    [InlineData(0.01, UnitKind.TilesPerSecond)]
    public void Values_that_are_not_whole_sim_units_are_rejected(double value, UnitKind kind) =>
        Assert.False(DesignUnits.TryConvert((decimal)value, kind, 20, out _));
}

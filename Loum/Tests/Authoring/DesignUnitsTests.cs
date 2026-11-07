using Loum.Authoring;

namespace Loum.Tests.Authoring;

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
    [InlineData("\uFF13\uFF10s")] // full-width digits
    [InlineData("99999999999999999999999999999s")] // past what a decimal holds
    [InlineData("9999999999999999999999999999m")] // in seconds, past what a decimal holds
    public void Malformed_durations_are_rejected(string text) =>
        Assert.False(DesignUnits.TryParseDuration(text, out _));

    [Fact]
    public void A_duration_past_what_a_long_holds_in_ticks_is_rejected()
    {
        Assert.False(DesignUnits.TryToTicks(1_000_000_000_000_000_000m, 20, out _));
        Assert.False(DesignUnits.FitsInTicks(1_000_000_000_000_000_000m, 20));
        Assert.True(DesignUnits.FitsInTicks(0.33m, 20)); // fits, but isn't whole ticks
    }

    [Theory]
    [InlineData(10, UnitKind.Integer, 10)]
    [InlineData(0.5, UnitKind.Percent, 50)]
    [InlineData(-12.25, UnitKind.Decimal, -1225)] // a stat's number (decision 284)
    [InlineData(2.5, UnitKind.TilesPerSecond, 125)]
    [InlineData(1.5, UnitKind.Tiles, 1500)]
    public void Values_convert_to_sim_units(double value, UnitKind kind, long expected)
    {
        Assert.True(DesignUnits.TryConvert((decimal)value, kind, 20, out var sim));
        Assert.Equal(expected, sim);
    }

    [Theory]
    [InlineData(0.5, UnitKind.Integer)]
    [InlineData(0.005, UnitKind.Percent)]
    [InlineData(0.125, UnitKind.Decimal)] // at most two decimals
    [InlineData(0.01, UnitKind.TilesPerSecond)]
    public void Values_that_are_not_whole_sim_units_are_rejected(double value, UnitKind kind)
    {
        Assert.False(DesignUnits.TryConvert((decimal)value, kind, 20, out _));
        Assert.True(DesignUnits.Fits((decimal)value, kind, 20));
    }

    [Theory]
    [InlineData("100000000000000000", UnitKind.Percent)] // 1e19 basis points
    [InlineData("10000000000000000000", UnitKind.Integer)]
    [InlineData("-10000000000000000000", UnitKind.Integer)]
    [InlineData("79228162514264337593543950335", UnitKind.Tiles)] // decimal.MaxValue: x 1000 overflows decimal itself
    [InlineData("79228162514264337593543950335", UnitKind.TilesPerSecond)]
    public void Values_past_what_a_long_holds_are_rejected(string value, UnitKind kind)
    {
        var design = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

        Assert.False(DesignUnits.TryConvert(design, kind, 20, out _));
        Assert.False(DesignUnits.Fits(design, kind, 20));
    }

    [Fact]
    public void The_largest_long_converts() =>
        Assert.True(DesignUnits.TryConvert(long.MaxValue, UnitKind.Integer, 20, out var sim) && sim == long.MaxValue);

    [Theory]
    [InlineData(9000, UnitKind.Percent, "90 %")]
    [InlineData(50, UnitKind.Percent, "0.5 %")]
    [InlineData(-500, UnitKind.Percent, "-5 %")]
    [InlineData(-1250, UnitKind.Decimal, "-12.5")]
    [InlineData(1500, UnitKind.Tiles, "1.5 tiles")]
    [InlineData(125, UnitKind.TilesPerSecond, "2.5 tiles/s")]
    [InlineData(10, UnitKind.Integer, "10")]
    public void Values_print_back_in_their_design_unit(long simValue, UnitKind kind, string expected) =>
        Assert.Equal(expected, DesignUnits.Format(simValue, kind, 20));

    [Fact]
    public void A_stat_prints_with_no_unit() => Assert.Equal("-12.5", DesignUnits.Stat(-1250)); // decision 284

    [Theory]
    [InlineData(6000, "5 m")] // whole minutes
    [InlineData(1200, "1 m")]
    [InlineData(200, "10 s")]
    [InlineData(1800, "90 s")] // not whole minutes: seconds
    [InlineData(10, "0.5 s")]
    [InlineData(0, "0 s")]
    public void Durations_print_in_the_largest_exact_unit(long ticks, string expected) =>
        Assert.Equal(expected, DesignUnits.Duration(ticks, 20));

    [Theory]
    [InlineData("0.1", "0.1")]
    [InlineData("0.05", "0.05")]
    [InlineData("0.0333333", "0.033")] // two significant digits
    [InlineData("0.00166666", "0.0017")] // a slow rate never reads 0 (decision 236)
    [InlineData("12.345", "12.35")] // at least two decimals
    [InlineData("3", "3")]
    [InlineData("-0.0333333", "-0.033")]
    [InlineData("0", "0")]
    [InlineData("0.00000000000000123456", "0.0000000000000012")] // past 12 decimals: still not 0
    [InlineData("0.0000000000000000000000000001", "0.0000000000000000000000000001")] // decimal's smallest: 28 places, no throw
    public void A_per_second_figure_keeps_two_significant_digits(string value, string expected) =>
        Assert.Equal(
            expected,
            DesignUnits.PerSecond(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture))
        );

    [Theory]
    [InlineData(50, 100, UnitKind.Percent, "0.5 % every 5 s (0.1 %/s)")]
    [InlineData(100, 600, UnitKind.Percent, "1 % every 30 s (0.033 %/s)")]
    [InlineData(3, 1200, UnitKind.Integer, "3 every 1 m (0.05/s)")]
    [InlineData(0, 1, UnitKind.Percent, "0 % every 0.05 s (0 %/s)")] // never
    public void A_rate_prints_as_written_then_per_second(long amount, long every, UnitKind kind, string expected) =>
        Assert.Equal(expected, DesignUnits.Rate(new Loum.Values.Rate(amount, every), kind, 20));

    [Fact]
    public void A_rate_with_no_time_prints_as_written_alone() =>
        Assert.Equal("1 % every 0 s", DesignUnits.Rate(new Loum.Values.Rate(100, 0), UnitKind.Percent, 20));
}

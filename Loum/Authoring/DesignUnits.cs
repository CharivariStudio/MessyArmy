using System.Globalization;
using System.Text.RegularExpressions;

namespace Loum.Authoring;

/// <summary>
/// The kinds of number a designer writes, and how each converts to integer sim units.
/// A value that doesn't convert to a whole number is rejected, never rounded.
/// </summary>
public enum UnitKind
{
    /// <summary>Counts and plain numbers (health, points, modifier percents): x 1.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1720",
        Justification = "The designer guide's name for a plain number, not a type."
    )]
    Integer,

    /// <summary>A value in % (0-100), such as a need: basis points, x 100.</summary>
    Percent,

    /// <summary>A distance in tiles: milli-tiles, x 1000.</summary>
    Tiles,

    /// <summary>A speed in tiles per second: milli-tiles per tick, x 1000 / ticks_per_second.</summary>
    TilesPerSecond,
}

/// <summary>What the data's units mean, in words for messages and the designer guide.</summary>
public static partial class DesignUnits
{
    /// <summary>What a value of <paramref name="kind"/> is written as: "a % with at most two decimals".</summary>
    public static string Describe(UnitKind kind) =>
        kind switch
        {
            UnitKind.Integer => "a whole number",
            UnitKind.Percent => "a % with at most two decimals",
            UnitKind.Tiles => "tiles with at most three decimals",
            UnitKind.TilesPerSecond => "tiles per second that converts to whole milli-tiles per tick",
            _ => kind.ToString(),
        };

    /// <summary>Converts a design value to sim units; false if it isn't a whole number of them.</summary>
    public static bool TryConvert(decimal value, UnitKind kind, int ticksPerSecond, out long simValue)
    {
        var scaled = kind switch
        {
            UnitKind.Integer => value,
            UnitKind.Percent => value * 100m,
            UnitKind.Tiles => value * 1000m,
            UnitKind.TilesPerSecond => value * 1000m / ticksPerSecond,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        simValue = 0;
        if (scaled != decimal.Truncate(scaled))
            return false;
        simValue = (long)scaled;
        return true;
    }

    /// <summary>Parses `500ms`, `30s` or `5m` into seconds.</summary>
    public static bool TryParseDuration(string? text, out decimal seconds)
    {
        seconds = 0;
        if (text is null)
            return false;
        var match = DurationPattern().Match(text);
        if (!match.Success)
            return false;
        var number = decimal.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        seconds = match.Groups[2].Value switch
        {
            "ms" => number / 1000m,
            "s" => number,
            "m" => number * 60m,
            _ => 0,
        };
        return true;
    }

    /// <summary>Converts seconds to ticks; false if it isn't a whole number of ticks.</summary>
    public static bool TryToTicks(decimal seconds, int ticksPerSecond, out long ticks)
    {
        var scaled = seconds * ticksPerSecond;
        ticks = 0;
        if (scaled != decimal.Truncate(scaled))
            return false;
        ticks = (long)scaled;
        return true;
    }

    [GeneratedRegex(@"^(\d+(?:\.\d+)?)(ms|s|m)$")]
    private static partial Regex DurationPattern();
}

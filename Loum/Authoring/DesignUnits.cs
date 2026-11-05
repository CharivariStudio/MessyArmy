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

    /// <summary>A value in % (0-100), such as a chance: basis points, x 100.</summary>
    Percent,

    /// <summary>A distance in tiles: milli-tiles, x 1000.</summary>
    Tiles,

    /// <summary>A speed in tiles per second: milli-tiles per tick, x 1000 / ticks_per_second.</summary>
    TilesPerSecond,

    /// <summary>
    /// A number with at most two decimals, shown as a plain number: a stat's (decision 284), its
    /// values, bounds and zones. x 100.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1720",
        Justification = "The designer guide's name for a number with decimals, not a type."
    )]
    Decimal,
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
            UnitKind.Decimal => "a number with at most two decimals",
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
            UnitKind.Decimal => value * 100m,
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

    /// <summary>
    /// A value in sim units as the designer writes it, with its unit (decision 226): <c>90 %</c>,
    /// <c>2.5 tiles</c>, <c>2.5 tiles/s</c>, a plain number as is. Exact: every sim unit converts
    /// back to a design value with a few decimals.
    /// </summary>
    internal static string Format(long simValue, UnitKind kind, int ticksPerSecond) =>
        Written(Design(simValue, kind, ticksPerSecond)) + Suffix(kind);

    /// <summary>A stat's number as the designer writes it, <c>90</c>, <c>2.5</c> (decision 284): no unit.</summary>
    internal static string Stat(long simValue) => Written(simValue / 100m);

    /// <summary>
    /// A duration in ticks as time (decision 235): in minutes when it's a whole number of them,
    /// else in seconds, <c>5 m</c>, <c>10 s</c>, <c>90 s</c>, <c>0.5 s</c>.
    /// </summary>
    internal static string Duration(long ticks, int ticksPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerSecond);
        var seconds = (decimal)ticks / ticksPerSecond;
        return seconds != 0 && seconds % 60 == 0 ? $"{Written(seconds / 60)} m" : $"{Written(seconds)} s";
    }

    /// <summary>
    /// A rate as written, then per second (decisions 227, 235 and 236): <c>0.5 % every 5 s (0.1 %/s)</c>.
    /// </summary>
    internal static string Rate(Values.Rate rate, UnitKind kind, int ticksPerSecond)
    {
        var written = $"{Format(rate.Amount, kind, ticksPerSecond)} every {Duration(rate.Every, ticksPerSecond)}";
        if (rate.Every <= 0)
            return written; // no time to divide by: as written alone
        var perSecond = Design(rate.Amount, kind, ticksPerSecond) * ticksPerSecond / rate.Every;
        return $"{written} ({PerSecond(perSecond)}{Suffix(kind)}/s)";
    }

    /// <summary>
    /// A per-second figure (decision 236): two significant digits, at least two decimals, trailing
    /// zeros dropped, so a slow rate never reads 0: <c>0.1</c>, <c>0.033</c>, <c>0.0017</c>, <c>12.35</c>.
    /// </summary>
    internal static string PerSecond(decimal value)
    {
        if (value == 0)
            return "0";
        // The decimals two significant digits need: one more than the zeros after the point.
        var size = Math.Abs(value);
        var decimals = 1;
        while (size < 1)
        {
            size *= 10;
            decimals++;
        }
        // decimal holds 28 places: a figure smaller still (no rate of the data's bounds is) keeps them all.
        return Math.Round(value, Math.Min(28, Math.Max(2, decimals)), MidpointRounding.AwayFromZero)
            .ToString("0.############################", CultureInfo.InvariantCulture);
    }

    // A sim value in its design unit, exact.
    private static decimal Design(long simValue, UnitKind kind, int ticksPerSecond) =>
        kind switch
        {
            UnitKind.Integer => simValue,
            UnitKind.Percent => simValue / 100m,
            UnitKind.Tiles => simValue / 1000m,
            UnitKind.TilesPerSecond => simValue * (decimal)ticksPerSecond / 1000m,
            UnitKind.Decimal => simValue / 100m,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

    // What follows a value of the kind: ` %`, ` tiles`; nothing after a plain number.
    private static string Suffix(UnitKind kind) =>
        kind switch
        {
            UnitKind.Percent => " %",
            UnitKind.Tiles => " tiles",
            UnitKind.TilesPerSecond => " tiles/s",
            _ => "",
        };

    // A decimal without trailing zeros, the same on every machine.
    private static string Written(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(\d+(?:\.\d+)?)(ms|s|m)$")]
    private static partial Regex DurationPattern();
}

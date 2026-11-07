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

    /// <summary>
    /// Converts a design value to sim units; false if it isn't a whole number of them, or if it's past
    /// what a <see cref="long"/> holds (<see cref="Fits"/> tells the two apart).
    /// </summary>
    public static bool TryConvert(decimal value, UnitKind kind, int ticksPerSecond, out long simValue) =>
        TryWhole(Scaled(value, kind, ticksPerSecond), out simValue);

    /// <summary>True when a design value, in sim units, is within what a <see cref="long"/> holds, whole or not.</summary>
    internal static bool Fits(decimal value, UnitKind kind, int ticksPerSecond) =>
        Scaled(value, kind, ticksPerSecond) is { } scaled && InLong(scaled);

    /// <summary>
    /// Parses `500ms`, `30s` or `5m` into seconds; false if it isn't one, or if it's past what a
    /// <see cref="decimal"/> holds.
    /// </summary>
    public static bool TryParseDuration(string? text, out decimal seconds)
    {
        seconds = 0;
        if (text is null)
            return false;
        var match = DurationPattern().Match(text);
        if (
            !match.Success
            || !decimal.TryParse(
                match.Groups[1].Value,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var number
            )
        )
        {
            return false;
        }
        var inSeconds = match.Groups[2].Value switch
        {
            "ms" => Scale(number, 1m, 1000),
            "s" => number,
            "m" => Scale(number, 60m, 1),
            _ => null,
        };
        if (inSeconds is not { } exact)
            return false;
        seconds = exact;
        return true;
    }

    /// <summary>
    /// Converts seconds to ticks; false if it isn't a whole number of ticks, or if it's past what a
    /// <see cref="long"/> holds (<see cref="FitsInTicks"/> tells the two apart).
    /// </summary>
    public static bool TryToTicks(decimal seconds, int ticksPerSecond, out long ticks) =>
        TryWhole(Scale(seconds, ticksPerSecond, 1), out ticks);

    /// <summary>True when a duration, in ticks, is within what a <see cref="long"/> holds, whole or not.</summary>
    internal static bool FitsInTicks(decimal seconds, int ticksPerSecond) =>
        Scale(seconds, ticksPerSecond, 1) is { } ticks && InLong(ticks);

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

    // A design value in sim units, unrounded; null past what a decimal holds.
    private static decimal? Scaled(decimal value, UnitKind kind, int ticksPerSecond) =>
        kind switch
        {
            UnitKind.Integer => Scale(value, 1m, 1),
            UnitKind.Percent => Scale(value, 100m, 1),
            UnitKind.Tiles => Scale(value, 1000m, 1),
            UnitKind.TilesPerSecond => Scale(value, 1000m, ticksPerSecond),
            UnitKind.Decimal => Scale(value, 100m, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

    // value × factor ÷ divisor, exact, in that order (a speed's ÷ ticks per second last, so it stays
    // exact); null past what a decimal holds: a Try never throws on data.
    private static decimal? Scale(decimal value, decimal factor, int divisor)
    {
        try
        {
            return value * factor / divisor;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static bool InLong(decimal value) => value >= long.MinValue && value <= long.MaxValue;

    // A scaled value as a long; false when there's none, it's past a long or it isn't whole: never rounded.
    private static bool TryWhole(decimal? scaled, out long whole)
    {
        whole = 0;
        if (scaled is not { } exact || !InLong(exact) || exact != decimal.Truncate(exact))
            return false;
        whole = (long)exact;
        return true;
    }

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

    // [0-9], not \d: \d matches every script's digits, which decimal.TryParse refuses.
    [GeneratedRegex(@"^([0-9]+(?:\.[0-9]+)?)(ms|s|m)$")]
    private static partial Regex DurationPattern();
}

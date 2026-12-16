using System.Diagnostics;

namespace MessyArmy;

/// <summary>A Markdown table of measures, printed once its rows are in.</summary>
internal sealed class CostTable(string title, params string[] columns)
{
    private readonly List<string[]> _rows = [];

    /// <summary>Adds a row, a cell a column.</summary>
    public void Row(params string[] cells) => _rows.Add(cells);

    /// <summary>Prints the title, then the table.</summary>
    public void Print()
    {
        BenchReport.Line("");
        BenchReport.Line($"### {title}");
        BenchReport.Line("");
        BenchReport.Line($"| {string.Join(" | ", columns)} |");
        BenchReport.Line($"|{string.Join("|", Array.ConvertAll(columns, static _ => "---"))}|");
        foreach (var row in _rows)
            BenchReport.Line($"| {string.Join(" | ", row)} |");
    }

    /// <summary>Milliseconds, from <see cref="Stopwatch"/> ticks.</summary>
    public static string Ms(double ticks) => $"{ticks * 1000 / Stopwatch.Frequency:F3}";

    /// <summary>Nanoseconds, from <see cref="Stopwatch"/> ticks spread over <paramref name="count"/>.</summary>
    public static string Ns(double ticks, long count) => $"{ticks * 1e9 / Stopwatch.Frequency / count:F1}";

    /// <summary>Bytes, spread over <paramref name="count"/>.</summary>
    public static string Bytes(long bytes, long count) => count == 1 ? $"{bytes}" : $"{(double)bytes / count:F1}";

    /// <summary>
    /// Collects the garbage, finalizers included, so that what earlier measures left (a Godot object's wrapper is
    /// finalizable) isn't collected inside the next timing.
    /// </summary>
    public static void Settle()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    /// <summary>The median of <paramref name="values"/>, which it sorts.</summary>
    public static double Median(long[] values)
    {
        if (values.Length == 0)
            return 0;
        Array.Sort(values);
        var middle = values.Length / 2;
        return values.Length % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2.0;
    }
}

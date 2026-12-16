using System.Globalization;

namespace MessyArmy;

/// <summary>What the bench's command line asks for, after Godot's <c>--</c>.</summary>
/// <param name="Sizes">
/// How many nodes following the sim and the crowd take, in turn: 1,000 and 10,000 unless said. The signals' fan-out
/// and input take 100, 1,000 and 10,000, the plan's sizes for them, whatever is said.
/// </param>
/// <param name="Frames">How many frames a timing's median is taken over, after its warm-up.</param>
/// <param name="Only">The measures to run, by name; null for all of them.</param>
/// <param name="Spine">
/// The <c>res://</c> folder holding spine-godot's example skeleton (<c>spineboy-pro.skel</c>, <c>spineboy.atlas</c>),
/// for the Spine check; null to skip what needs a skeleton.
/// </param>
internal sealed record BenchOptions(int[] Sizes, int Frames, string[]? Only, string? Spine)
{
    /// <summary>Frames run before a timing starts: the JIT's tiers and Godot's first frames, out of it.</summary>
    public const int Warmup = 30;

    private const string Usage =
        "the bench's arguments: --sizes 1000,10000, --frames 300, "
        + "--only follow,signals,orders,input,construction,crowd,spine, --spine <res:// folder>";

    private static readonly string[] Measures =
    [
        "follow",
        "signals",
        "orders",
        "input",
        "construction",
        "crowd",
        "spine",
    ];

    /// <summary>Whether the measure named <paramref name="name"/> runs.</summary>
    public bool Runs(string name) => Only is null || Array.IndexOf(Only, name) >= 0;

    /// <summary>The options in <paramref name="args"/>, defaults for what they don't say.</summary>
    /// <exception cref="ArgumentException">An argument the bench doesn't know, or a value it can't read.</exception>
    public static BenchOptions Parse(string[] args)
    {
        int[] sizes = [1_000, 10_000];
        var frames = 300;
        string[]? only = null;
        string? spine = null;
        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--sizes" when value is not null:
                    sizes = Array.ConvertAll(value.Split(','), Count);
                    i++;
                    break;
                case "--frames" when value is not null:
                    frames = Count(value);
                    i++;
                    break;
                case "--only" when value is not null:
                    only = value.Split(',');
                    foreach (var name in only)
                    {
                        if (Array.IndexOf(Measures, name) < 0)
                            throw new ArgumentException($"'{name}' isn't a measure: {Usage}");
                    }
                    i++;
                    break;
                case "--spine" when value is not null:
                    spine = value.TrimEnd('/');
                    i++;
                    break;
                case "--sizes" or "--frames" or "--only" or "--spine":
                    throw new ArgumentException($"{args[i]} wants a value after it: {Usage}");
                default:
                    throw new ArgumentException($"'{args[i]}' isn't one of {Usage}");
            }
        }
        return new BenchOptions(sizes, frames, only, spine);
    }

    private static int Count(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0
            ? count
            : throw new ArgumentException($"'{text}' isn't a count: give a whole number above 0.");
}

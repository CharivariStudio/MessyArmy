// Gives each decision of Docs/Architecture.md an anchor, `<a id="decision-N"></a>`, where it's decided, so a link can
// go to it: the presenter's reference links each "decision N" of its remarks there (#338). Forgejo keeps the id,
// prefixed: `Architecture.md#user-content-decision-N`. Run from anywhere:
//
//   dotnet run --file Loum/Tools/DecisionAnchors/DecisionAnchors.cs               writes the anchors in place
//   dotnet run --file Loum/Tools/DecisionAnchors/DecisionAnchors.cs -- --check    changes nothing, fails if an
//                                                                                 anchor is missing or stale (CI)
//
// A decision is defined by a parenthesis that dates it and numbers it: `(decided 2026-12-08, decision 506; #302)`,
// `(decided ..., amended 2026-11-25, decision 483;`, `(decided ..., decisions 33 and 34)` or `decisions 182 to 189`.
// The first such parenthesis in the first three lines of a bullet or a paragraph opening on a bold title (there
// "decided" may be left out) anchors at the title: `- <a id="decision-506"></a>**Title** (decided ...`. Any other one,
// "decided" written, anchors right before itself, mid-paragraph. Every other "decision N" is a mention. The tool
// removes every anchor of its own and writes them again, so a moved decision follows; only the anchors change, never a
// word. It lists the numbers the file mentions that nothing defines (gaps, or decisions kept elsewhere), and fails on
// a number defined twice, which one id can't tell apart.

using System.Globalization;
using System.Text.RegularExpressions;

var root = FindRoot();
var check = args.Contains("--check");
var path = Path.Combine(root, "Docs", "Architecture.md");
var text = File.ReadAllText(path);
var source = Anchors.Own().Replace(text, "");
var lines = source.Split('\n');
var starts = new int[lines.Length];
for (var i = 1; i < lines.Length; i++)
    starts[i] = starts[i - 1] + lines[i - 1].Length + 1;

var defined = new SortedDictionary<int, int>();
var twice = new List<string>();

// By offset, the last first: inserting one leaves the offsets before it as they were.
var anchors = new SortedDictionary<int, string>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
var titled = new HashSet<int>();
foreach (Match definition in Anchors.Definition().Matches(source))
{
    var line = Array.BinarySearch(starts, definition.Index);
    line = line >= 0 ? line : ~line - 1;
    var title = TitleOf(lines, starts, line);
    int at;
    if (title >= 0 && titled.Add(title))
        at = title;
    else if (definition.Groups["decided"].Success)
        at = definition.Index;
    else
        continue;
    foreach (var number in Numbers(definition.Groups["list"].Value, ranges: true))
    {
        if (defined.TryAdd(number, line))
            anchors[at] = anchors.GetValueOrDefault(at, "") + $"<a id=\"decision-{number}\"></a>";
        else
            twice.Add($"decision {number}: line {defined[number] + 1}, again line {line + 1}");
    }
}

var result = source;
foreach (var (at, anchor) in anchors)
    result = result.Insert(at, anchor);

// A range's ends only: "decisions 182 to 189" doesn't say a decision stands at each number between.
var mentioned = new SortedSet<int>();
foreach (Match mention in Anchors.Mention().Matches(source))
    mentioned.UnionWith(Numbers(mention.Groups["list"].Value, ranges: false));
mentioned.ExceptWith(defined.Keys);

Console.WriteLine($"{defined.Count} decisions anchored.");
if (mentioned.Count > 0)
    Console.WriteLine($"Mentioned, defined nowhere in the file: {mentioned.AsValueEnumerable().JoinToString(", ")}.");
foreach (var line in twice)
    Console.Error.WriteLine($"Defined twice: {line}: give one of them its own number.");
if (twice.Count > 0)
    return 1;

if (result == text)
{
    Console.WriteLine("Docs/Architecture.md's decision anchors are up to date.");
    return 0;
}
if (check)
{
    Console.Error.WriteLine(
        "Docs/Architecture.md's decision anchors aren't up to date: run "
            + "`dotnet run --file Loum/Tools/DecisionAnchors/DecisionAnchors.cs` and commit the file."
    );
    return 1;
}
File.WriteAllText(path, result);
Console.WriteLine("Wrote Docs/Architecture.md's decision anchors.");
return 0;

// Where the anchor of a definition on that line goes when it opens a titled bullet or paragraph, within its first
// three lines: right before the title's "**". -1 otherwise.
static int TitleOf(string[] lines, int[] starts, int line)
{
    for (var i = line; i >= 0 && i > line - 3; i--)
    {
        var title = Anchors.Title().Match(lines[i]);
        if (title.Success)
            return starts[i] + title.Length - 2;
        if (lines[i].Trim().Length == 0 || Anchors.Item().IsMatch(lines[i]) || lines[i] is ['#', ..])
            return -1;
    }
    return -1;
}

// A list's numbers, with each number between a range's ends when asked.
static List<int> Numbers(string list, bool ranges)
{
    var numbers = new List<int>();
    foreach (Match item in Anchors.ListItem().Matches(list))
    {
        var number = int.Parse(item.Groups["number"].Value, CultureInfo.InvariantCulture);
        var from = ranges && item.Groups["to"].Success && numbers.Count > 0 ? numbers[^1] + 1 : number;
        for (var n = from; n <= number; n++)
            numbers.Add(n);
    }
    return numbers;
}

static string FindRoot()
{
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "Messy.slnx")))
            return dir.FullName;
    }

    throw new InvalidOperationException("Run from inside the Messy repo (no Messy.slnx found above).");
}

internal static partial class Anchors
{
    /// <summary>A list of decisions, across a line's end too: "N", "N and M", "N, M and K", "N to M".</summary>
    private const string NumberList =
        @"(?<list>\d+(?:\s+to\s+\d+)?(?:(?:,\s+\d+(?:\s+to\s+\d+)?)*,?\s+and\s+\d+(?:\s+to\s+\d+)?)?)";

    /// <summary>An anchor this tool wrote.</summary>
    [GeneratedRegex("""<a id="decision-\d+"></a>""")]
    internal static partial Regex Own();

    /// <summary>A bullet or a paragraph opening on a bold title, matched up to its "**".</summary>
    [GeneratedRegex(@"^\s*(?:(?:[-*]|\d+\.) )?\*\*")]
    internal static partial Regex Title();

    /// <summary>Any list item, where a bullet's continuation lines stop.</summary>
    [GeneratedRegex(@"^\s*(?:[-*]|\d+\.) ")]
    internal static partial Regex Item();

    /// <summary>The parenthesis that defines: its dates, then its numbers.</summary>
    [GeneratedRegex(
        @"\((?<decided>decided\s+)?\d{4}-\d{2}-\d{2}(?:,\s+[a-z]+\s+\d{4}-\d{2}-\d{2})*,\s+decisions?\s+" + NumberList
    )]
    internal static partial Regex Definition();

    /// <summary>Any "decision N" or "decisions N and M" of the file, defining or not.</summary>
    [GeneratedRegex(@"\bdecisions?\s+" + NumberList)]
    internal static partial Regex Mention();

    /// <summary>A number of a list, "to" when it ends a range.</summary>
    [GeneratedRegex(@"(?<to>\s+to\s+)?(?<number>\d+)")]
    internal static partial Regex ListItem();
}

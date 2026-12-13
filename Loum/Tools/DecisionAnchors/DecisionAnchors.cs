// Gives each decision of Docs/Architecture.md an anchor, `<a id="decision-N"></a>` at the start of the bullet that
// decides it, so a link can go to it: the presenter's reference links each "decision N" of its remarks there (#338).
// Forgejo keeps the id, prefixed: `Architecture.md#user-content-decision-N`. Run from anywhere:
//
//   dotnet run --file Loum/Tools/DecisionAnchors/DecisionAnchors.cs               writes the anchors in place
//   dotnet run --file Loum/Tools/DecisionAnchors/DecisionAnchors.cs -- --check    changes nothing, fails if an
//                                                                                 anchor is missing or stale (CI)
//
// A decision is defined by a bullet or a paragraph opening on a bold title, whose first three lines hold a parenthesis
// that dates it and numbers it: `- **Title** (decided 2026-12-08, decision 506; #302)`, `(decided ..., amended
// 2026-11-25, decision 483;`, `(decided ..., decisions 33 and 34)` or `decisions 182 to 189`. Every other "decision
// N" is a mention. The tool removes every anchor of its own and writes them again, so a moved decision follows; only
// the anchors change, never a word. It lists the numbers the file mentions that nothing defines (gaps, or decisions
// kept elsewhere), and fails on a number defined twice, which one id can't tell apart.

using System.Globalization;
using System.Text.RegularExpressions;

var root = FindRoot();
var check = args.Contains("--check");
var path = Path.Combine(root, "Docs", "Architecture.md");
var text = File.ReadAllText(path);
var lines = Anchors.Own().Replace(text, "").Split('\n');

var defined = new SortedDictionary<int, int>();
var twice = new List<string>();
for (var i = 0; i < lines.Length; i++)
{
    var title = Anchors.Title().Match(lines[i]);
    if (!title.Success)
        continue;
    var definition = Anchors.Definition().Match(Opening(lines, i));
    if (!definition.Success)
        continue;
    var anchors = "";
    foreach (var number in Numbers(definition.Groups["list"].Value))
    {
        if (defined.TryAdd(number, i))
            anchors += $"<a id=\"decision-{number}\"></a>";
        else
            twice.Add($"decision {number}: line {defined[number] + 1}, again line {i + 1}");
    }
    lines[i] = lines[i].Insert(title.Length - 2, anchors);
}

var result = string.Join('\n', lines);
var mentioned = new SortedSet<int>();
foreach (Match mention in Anchors.Mention().Matches(result))
    mentioned.UnionWith(Numbers(mention.Groups["list"].Value));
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

// A titled bullet's first three lines, joined: its title and the parenthesis after it, past a "(superseded by ...)"
// before it, never its body's mentions further on.
static string Opening(string[] lines, int first)
{
    var joined = lines[first].Trim();
    for (var i = first + 1; i < lines.Length && i < first + 3; i++)
    {
        var line = lines[i];
        if (line.Trim().Length == 0 || Anchors.Item().IsMatch(line) || line is ['#', ..])
            break;
        joined += " " + line.Trim();
    }
    return joined;
}

// A list's numbers, "N to M" each one between.
static List<int> Numbers(string list)
{
    var numbers = new List<int>();
    foreach (Match item in Anchors.ListItem().Matches(list))
    {
        var number = int.Parse(item.Groups["number"].Value, CultureInfo.InvariantCulture);
        var from = item.Groups["to"].Success && numbers.Count > 0 ? numbers[^1] + 1 : number;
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
    /// <summary>A list of decisions: "N", "N and M", "N, M and K", "N to M".</summary>
    private const string NumberList = @"(?<list>\d+(?: to \d+)?(?:(?:, \d+(?: to \d+)?)*,? and \d+(?: to \d+)?)?)";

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
    [GeneratedRegex(@"\((?:decided )?\d{4}-\d{2}-\d{2}(?:, [a-z]+ \d{4}-\d{2}-\d{2})*, decisions? " + NumberList)]
    internal static partial Regex Definition();

    /// <summary>Any "decision N" or "decisions N and M" of the file, defining or not.</summary>
    [GeneratedRegex(@"\bdecisions? " + NumberList)]
    internal static partial Regex Mention();

    /// <summary>A number of a list, "to" when it ends a range.</summary>
    [GeneratedRegex(@"(?<to> to )?(?<number>\d+)")]
    internal static partial Regex ListItem();
}

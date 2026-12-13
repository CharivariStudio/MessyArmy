// Gives each decision of Docs/Architecture.md an anchor, `<a id="decision-N"></a>` at the start of the bullet that
// decides it, so a link can go to it: the presenter's reference links each "decision N" of its remarks there (#338).
// Forgejo keeps the id, prefixed: `Architecture.md#user-content-decision-N`. Run from anywhere:
//
//   dotnet run --file Loum/Tools/DecisionAnchors/DecisionAnchors.cs               writes the anchors in place
//   dotnet run --file Loum/Tools/DecisionAnchors/DecisionAnchors.cs -- --check    changes nothing, fails if an
//                                                                                 anchor is missing or stale (CI)
//
// A decision is defined by a bullet (or a paragraph) opening on a bold title, whose first lines hold a parenthesis
// that dates it and numbers it: `- **Title** (decided 2026-12-08, decision 506; #302)`, `(decided ..., amended
// 2026-11-25, decision 483;`, `(decided ..., decisions 33 and 34)` or `decisions 182 to 189`. Every other "decision
// N" is a mention. The tool removes every anchor of its own and writes them again, so a moved decision follows; only
// the anchors change, never a word. It lists the numbers the file mentions that nothing defines, and a number defined
// twice, anchored the first time.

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
    foreach (var number in List(definition.Groups["list"].Value))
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
    mentioned.UnionWith(List(mention.Groups["list"].Value));
mentioned.ExceptWith(defined.Keys);

Console.WriteLine($"{defined.Count} decisions anchored.");
if (mentioned.Count > 0)
    Console.WriteLine($"Mentioned, defined nowhere in the file: {string.Join(", ", mentioned)}.");
foreach (var line in twice)
    Console.WriteLine($"Defined twice, anchored the first time: {line}.");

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
static List<int> List(string list)
{
    var numbers = new List<int>();
    foreach (Match item in Anchors.ListItem().Matches(list))
    {
        var number = int.Parse(item.Groups["number"].Value, System.Globalization.CultureInfo.InvariantCulture);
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
    // A list of decisions: "N", "N and M", "N, M and K", "N to M".
    private const string List = @"(?<list>\d+(?: to \d+)?(?:(?:, \d+(?: to \d+)?)*,? and \d+(?: to \d+)?)?)";

    // An anchor this tool wrote.
    [GeneratedRegex("""<a id="decision-\d+"></a>""")]
    public static partial Regex Own();

    // A bullet or a paragraph opening on a bold title, matched up to its "**".
    [GeneratedRegex(@"^\s*(?:(?:[-*]|\d+\.) )?\*\*")]
    public static partial Regex Title();

    // Any list item, where a bullet's continuation lines stop.
    [GeneratedRegex(@"^\s*(?:[-*]|\d+\.) ")]
    public static partial Regex Item();

    // The parenthesis that defines: its dates, then its numbers.
    [GeneratedRegex(@"\((?:decided )?\d{4}-\d{2}-\d{2}(?:, [a-z]+ \d{4}-\d{2}-\d{2})*, decisions? " + List)]
    public static partial Regex Definition();

    [GeneratedRegex(@"\bdecisions? " + List)]
    public static partial Regex Mention();

    // A number of a list, "to" when it ends a range.
    [GeneratedRegex(@"(?<to> to )?(?<number>\d+)")]
    public static partial Regex ListItem();
}

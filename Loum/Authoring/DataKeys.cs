using System.Text;
using System.Text.RegularExpressions;

namespace Loum.Authoring;

/// <summary>
/// The form of every key the data names things by (decision 131): a section's, an entry's, a
/// keyed word's. snake_case only, so each key has one handle name (<see cref="Pascal"/>) and no two
/// keys share it.
/// </summary>
internal static partial class DataKeys
{
    // What every class has from `object` and a static member would hide (CS0108): no handle takes these names.
    private static readonly string[] ObjectMembers =
    [
        "Equals",
        "GetHashCode",
        "GetType",
        "MemberwiseClone",
        "ReferenceEquals",
        "ToString",
    ];

    /// <summary>True for lowercase letters, digits and single <c>_</c>, starting with a letter: <c>wheat_seed</c>, <c>wave_2</c>.</summary>
    public static bool IsSnakeCase(string key) => SnakeCase().IsMatch(key);

    /// <summary>
    /// True for an entry's key: snake_case, or for a grouped section (decision 174) a word's key
    /// and its own joined by a dot, <c>needs.hunger</c>, each snake_case.
    /// </summary>
    public static bool IsEntryKey(string key, bool grouped) =>
        grouped ? key.Split('.') is [var word, var own] && IsSnakeCase(word) && IsSnakeCase(own) : IsSnakeCase(key);

    /// <summary>Why <paramref name="key"/> isn't an entry's key (<see cref="IsEntryKey"/>).</summary>
    public static string EntryKeyRefusal(string key, bool grouped) =>
        grouped
            ? $"`{key}` isn't a grouped entry's key: write the word's key and the entry's, `needs.hunger`, each snake_case (lowercase letters, digits and single `_`, starting with a letter)."
            : Refusal(key);

    /// <summary>
    /// An entry's handle as code names it: <c>Factions.Goblin</c>, or nested for a grouped
    /// section's, <c>Gauges.Needs.Hunger</c> (decision 174). The keys are snake_case, a grouped
    /// entry's each part.
    /// </summary>
    public static string Handle(string section, string key) =>
        $"{Pascal(section)}.{key.Split('.').AsValueEnumerable().Select(Pascal).JoinToString('.')}";

    /// <summary>Reports <paramref name="key"/> unless it's snake_case.</summary>
    public static void Check(DataValue key, Diagnostics diagnostics)
    {
        if (!IsSnakeCase(key.Text))
            diagnostics.Error(key.Range, Refusal(key.Text));
    }

    /// <summary>Why <paramref name="key"/> is refused, with the key to write instead when there's an obvious one.</summary>
    public static string Refusal(string key) =>
        $"`{key}` isn't snake_case: {(Suggested(key) is { } fixedKey ? $"write `{fixedKey}` " : "write it ")}(lowercase letters, digits and single `_`, starting with a letter).";

    /// <summary>
    /// A snake_case key's handle name: each part capitalized, <c>wheat_seed</c> → <c>WheatSeed</c>.
    /// A part starting with a digit keeps its <c>_</c> (<c>wave_2</c> → <c>Wave_2</c>), so
    /// <c>a_2b</c> and <c>a2b</c> stay apart: no two keys make the same name.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="key"/> isn't snake_case.</exception>
    public static string Pascal(string key)
    {
        if (!IsSnakeCase(key))
            throw new ArgumentException(Refusal(key), nameof(key));
        var name = new StringBuilder(key.Length);
        foreach (var part in key.Split('_'))
        {
            if (char.IsAsciiDigit(part[0]))
                name.Append('_').Append(part);
            else
                name.Append(char.ToUpperInvariant(part[0])).Append(part, 1, part.Length - 1);
        }
        return name.ToString();
    }

    /// <summary>
    /// Why the entry <paramref name="key"/> of <paramref name="section"/> can't have a handle, or
    /// null when it can (decision 131): one named as its own class (<c>units.units</c>, CS0542) or
    /// as a member every class has (<c>Equals</c>). A grouped entry's handle is nested
    /// (<c>Gauges.Needs.Hunger</c>, decision 174), so each part is checked against the class it's
    /// in. The keys are entry keys (<see cref="IsEntryKey"/>).
    /// </summary>
    public static string? HandleRefusal(string section, string key)
    {
        var enclosing = Pascal(section);
        var path = enclosing;
        foreach (var part in key.Split('.'))
        {
            var name = Pascal(part);
            path = $"{path}.{name}";
            var why =
                name == enclosing ? "its own class's name"
                : ObjectMembers.Contains(name) ? $"the name of `object.{name}`, which every class has"
                : null;
            if (why is not null)
                return $"`{section}.{key}` can't have a handle: it would be named `{path}`, {why}. Rename the entry.";
            enclosing = name;
        }
        return null;
    }

    /// <summary><paramref name="key"/> if it's snake_case, else the fix its refusal suggests, else itself.</summary>
    public static string Fixed(string key) => IsSnakeCase(key) ? key : Suggested(key) ?? key;

    // `Berry-Bush` → `berry_bush`, `BerryBush` → `berry_bush`; null when no plain fix makes it snake_case (`2nd`, `épée`).
    private static string? Suggested(string key)
    {
        var text = new StringBuilder(key.Length + 4);
        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            if (char.IsAsciiLetterUpper(c) && i > 0 && char.IsAsciiLetterLower(key[i - 1]))
                text.Append('_');
            text.Append(char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_');
        }
        var suggested = string.Join('_', text.ToString().Split('_', StringSplitOptions.RemoveEmptyEntries));
        return IsSnakeCase(suggested) && key.AsValueEnumerable().All(char.IsAscii) ? suggested : null;
    }

    [GeneratedRegex(@"\A[a-z][a-z0-9]*(_[a-z0-9]+)*\z")]
    private static partial Regex SnakeCase();
}

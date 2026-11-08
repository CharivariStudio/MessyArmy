using System.ComponentModel;
using System.Globalization;
using System.Text;

namespace Loum.Ecs;

/// <summary>
/// One line of a save's table of keys (decision 399): what the data calls something the renames log can
/// rename. Each name reads through these, so a rename changes one line, however many names use it.
/// </summary>
/// <param name="Text">The key, <c>traits</c>; a key of another's, its own part: <c>scarred</c> of <c>traits</c>, <c>value</c> of <c>traits.calm</c>.</param>
/// <param name="Owner">The line of the key it's a part of, so a rename of that one carries it (decision 379: a trait's carries its stats); -1 for none.</param>
internal readonly record struct SavedKey(string Text, int Owner = -1)
{
    /// <summary>Line <paramref name="line"/> of <paramref name="table"/>, as it reads with what owns it: <c>traits.calm.value</c>.</summary>
    public static string Whole(IReadOnlyList<SavedKey> table, int line) =>
        table[line].Owner < 0 ? table[line].Text : $"{Whole(table, table[line].Owner)}.{table[line].Text}";
}

/// <summary>A table of keys being made: each key has one line, the first to ask for it making it.</summary>
internal sealed class SavedKeyTable
{
    private readonly List<SavedKey> _keys = [];
    private readonly Dictionary<SavedKey, int> _lines = []; // looked up only (D2)

    /// <summary>The lines so far, by number.</summary>
    public IReadOnlyList<SavedKey> Keys => _keys;

    /// <summary>The line of <paramref name="key"/>, made if it's new; a part of another's key names its <paramref name="owner"/>.</summary>
    public int Of(string key, int owner = -1)
    {
        var line = new SavedKey(key, owner);
        if (_lines.TryGetValue(line, out var number))
            return number;
        number = _keys.Count;
        _keys.Add(line);
        _lines.Add(line, number);
        return number;
    }
}

/// <summary>
/// A saved name (decision 399): its literal text with holes for its keys, each hole a line of the save's
/// table of keys, so nothing ever parses saved text to rename a key (rule D7). A list of keys is marked as
/// one, because it reads sorted, so what a rename reorders sorts again. <c>when { has: #7 }</c>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SavedText
{
    internal SavedText(IReadOnlyList<SavedTextPart> parts, int twin = 0)
    {
        Parts = parts;
        Twin = twin;
    }

    /// <summary>What it's made of, in order.</summary>
    internal IReadOnlyList<SavedTextPart> Parts { get; }

    /// <summary>Its number among what reads alike, what order alone tells apart: 0 for the first, whose name has none.</summary>
    internal int Twin { get; }

    /// <summary>A name with no key in it.</summary>
    internal static SavedText Of(string literal) => new([new SavedTextPart(literal, null, false)]);

    /// <summary>A name that is one key.</summary>
    internal static SavedText OfKey(int line) => new([new SavedTextPart(null, [line], false)]);

    /// <summary>The same name, numbered among what reads alike.</summary>
    internal SavedText WithTwin(int twin) => new(Parts, twin);

    /// <summary>The same name after <paramref name="literal"/>, its number kept.</summary>
    internal SavedText After(string literal) => new([new SavedTextPart(literal, null, false), .. Parts], Twin);

    /// <summary>The name as it reads through <paramref name="table"/>: what a dump shows, and all a load compares.</summary>
    internal string Whole(IReadOnlyList<SavedKey> table) =>
        Twin == 0 ? Alike(table) : $"{Alike(table)}#{Twin.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The name without its number: what its twins share.</summary>
    internal string Alike(IReadOnlyList<SavedKey> table)
    {
        var text = new StringBuilder();
        foreach (var part in Parts)
        {
            if (part.Keys is null)
            {
                text.Append(part.Literal);
                continue;
            }
            var keys = part.Keys.AsValueEnumerable().Select(line => SavedKey.Whole(table, line));
            if (part.IsList)
                text.Append('[').AppendJoin(", ", keys.Distinct().Order(StringComparer.Ordinal).ToArray()).Append(']');
            else
                text.Append(keys.Single());
        }
        return text.ToString();
    }

    /// <summary>The name with every key's hole written as <paramref name="hole"/>: what the code wrote, no key of the data in it.</summary>
    internal string Shape(string hole)
    {
        var text = new StringBuilder();
        foreach (var part in Parts)
            text.Append(part.Keys is null ? part.Literal : hole);
        return text.ToString();
    }
}

/// <summary>A piece of a <see cref="SavedText"/>: some literal text, or a hole for a key, or for a list of them.</summary>
/// <param name="Literal">The text; null for a hole.</param>
/// <param name="Keys">The lines of the keys; null for text.</param>
/// <param name="IsList">True for a list of keys, however many it holds: it reads sorted, each key once.</param>
internal readonly record struct SavedTextPart(string? Literal, int[]? Keys, bool IsList);

/// <summary>Writes a <see cref="SavedText"/> a piece at a time: what the printers of names call.</summary>
internal sealed class SavedTextBuilder
{
    private readonly List<SavedTextPart> _parts = [];

    /// <summary>Some literal text.</summary>
    public SavedTextBuilder Text(string literal)
    {
        _parts.Add(new SavedTextPart(literal, null, false));
        return this;
    }

    /// <summary>A hole for the key on line <paramref name="line"/>.</summary>
    public SavedTextBuilder Key(int line)
    {
        _parts.Add(new SavedTextPart(null, [line], false));
        return this;
    }

    /// <summary>A hole for a list of keys, marked as a list.</summary>
    public SavedTextBuilder List(int[] lines)
    {
        _parts.Add(new SavedTextPart(null, lines, true));
        return this;
    }

    /// <summary>Another name's pieces, without its number.</summary>
    public SavedTextBuilder Add(SavedText text)
    {
        _parts.AddRange(text.Parts);
        return this;
    }

    /// <summary>The name written so far.</summary>
    public SavedText Build() => new([.. _parts]);
}

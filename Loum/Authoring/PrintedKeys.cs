using Loum.Ecs;

namespace Loum.Authoring;

/// <summary>
/// How a printer's keys come out (decision 399), so one printer serves what's shown and what's saved: its
/// text holds numbers into <see cref="Table"/>, and only the table differs. For a save a key goes by what a
/// rename names (decision 379): a section by its own line, an entry as a part of its section's,
/// <c>#1 = #0.scarred</c>, a stat as a part of its trait's, so renaming either carries the rest in one line.
/// For people a key reads as the data writes it, <c>scarred</c> and <c>hunger.value</c>.
/// </summary>
internal sealed class PrintedKeys
{
    private readonly GameData _data;
    private readonly bool _saved;

    /// <param name="data">The data the keys are of.</param>
    /// <param name="saved">True for a save's keys, false for the keys as the data writes them.</param>
    public PrintedKeys(GameData data, bool saved)
    {
        _data = data;
        _saved = saved;
    }

    /// <summary>The lines the keys asked for so far.</summary>
    public SavedKeyTable Table { get; } = new();

    /// <summary>The named trait at <paramref name="index"/>.</summary>
    public int Trait(int index) => Trait(_data.KeyAt(typeof(TraitEntry), index));

    /// <summary>The named trait keyed <paramref name="key"/>.</summary>
    public int Trait(string key) => _saved ? Table.Of(key, Section(typeof(TraitEntry))) : Table.Of(key);

    /// <summary>A section's own key.</summary>
    public int Section(Type section) => Table.Of(_data.Shape(section).Key);

    /// <summary>The entry at <paramref name="index"/> of <paramref name="section"/>, named with its section either way.</summary>
    public int Entry(Type section, int index) => Table.Of(_data.KeyAt(section, index), Section(section));

    /// <summary>A declared event's word, as its hook writes it, so no section's key can be its line: <c>on_hatch</c>.</summary>
    public int Event(string word) => Table.Of($"{Hook.Prefix}{word}");

    /// <summary>A stat a value or a condition names.</summary>
    public int Stat(Stat stat) => _saved ? Key(stat.Shape!, stat.Index) : Table.Of(stat.ToString()); // !: saved of a sim's data, every stat resolved

    /// <summary>The key at <paramref name="index"/> of a keyed trait: a stat as a part of its named trait's key, another of its trait's.</summary>
    public int Key(TraitShape shape, int index)
    {
        var key = _data.KeyNames(shape)[index];
        if (shape != StatData.Trait)
            return Table.Of(key, Table.Of(shape.Key));
        var trait = GameData.TraitOfStat(key);
        return trait.Length == key.Length ? Trait(key) : Table.Of(key[(trait.Length + 1)..], Trait(trait));
    }
}

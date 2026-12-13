using Loum.Authoring;

namespace Messy.Game.Tables;

/// <summary>
/// The entries of one section numbered as the sim's tables index them: in the order of the data's ids, its keys in ordinal order
/// (decision 70), not the files' order, the same on every run, so a number read in one run means the same entry in the
/// next. A table derived from the data
/// (<see cref="BuildingIndices"/>) holds its values in arrays by these numbers, and turns what a command or a save names
/// (a <see cref="Ref{T}"/>) or what a presenter names (a key, a handle) into one. Read-only once made.
/// </summary>
/// <typeparam name="TEntry">The section's entry, <c>BuildingEntry</c>.</typeparam>
internal sealed class EntryIndex<TEntry>
    where TEntry : struct, ISectionData<TEntry>
{
    private readonly string[] _keys;
    private readonly Ref<TEntry>[] _refs; // each entry as a command or a save names it; none in a test's own index
    private readonly Id<TEntry>[] _ids; // each entry as the data names it, what a spawn takes; none in a test's own index

    private EntryIndex(string[] keys, Ref<TEntry>[] refs, Id<TEntry>[] ids)
    {
        _keys = keys;
        _refs = refs;
        _ids = ids;
    }

    /// <summary>Every entry of <paramref name="data"/>'s section, numbered in its order.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
    public static EntryIndex<TEntry> Of(GameData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var ids = data.Ids<TEntry>();
        var keys = new string[ids.Length];
        var refs = new Ref<TEntry>[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            keys[i] = data.Key(ids[i]);
            refs[i] = ids[i].AsRef;
        }
        return new EntryIndex<TEntry>(keys, refs, ids.ToArray());
    }

    /// <summary>A test's own index: <paramref name="keys"/> numbered in their order, with no entry of the data, so no <see cref="Ref{T}"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> or one of them is null.</exception>
    /// <exception cref="ArgumentException">A key is given twice: a section's keys are unique.</exception>
    public static EntryIndex<TEntry> Own(params string[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        for (var i = 0; i < keys.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(keys[i], nameof(keys));
            if (Array.IndexOf(keys, keys[i]) != i)
                throw new ArgumentException($"`{keys[i]}` is given twice: a section's keys are unique.", nameof(keys));
        }
        return new EntryIndex<TEntry>([.. keys], new Ref<TEntry>[keys.Length], []);
    }

    /// <summary>How many entries there are.</summary>
    public int Count => _keys.Length;

    /// <summary>Each entry's key, by its number.</summary>
    public IReadOnlyList<string> Keys => _keys;

    /// <summary>True when the entries are the data's, each a <see cref="Ref{T}"/> a command or a save can name, or there are none: not a test's own index.</summary>
    public bool FromData => _refs.Length == 0 || !_refs[0].IsNone;

    /// <summary>The number of the entry keyed <paramref name="key"/>; -1 when there's none.</summary>
    public int NumberOf(string key) => Array.IndexOf(_keys, key);

    /// <summary>
    /// The number of an entry named by its handle (decision 117), <c>index.NumberOf(Buildings.Warehouse)</c>; -1 when the data
    /// has it no more.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    public int NumberOf(EntryKey<TEntry> entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return NumberOf(entry.Key);
    }

    /// <summary>The number of the entry a value points at; -1 when it points at none, or the index is a test's own.</summary>
    public int NumberOf(Ref<TEntry> entry) => entry.IsNone ? -1 : Array.IndexOf(_refs, entry);

    /// <summary>The entry numbered <paramref name="number"/> as a command or a save names it: none in a test's own index.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="number"/> is no entry's.</exception>
    public Ref<TEntry> RefOf(int number) =>
        (uint)number < (uint)_refs.Length
            ? _refs[number]
            : throw new ArgumentOutOfRangeException(
                nameof(number),
                number,
                $"An entry's number is 0 to {_refs.Length - 1}: take it from NumberOf, which gives -1 for none."
            );

    /// <summary>
    /// The entry numbered <paramref name="number"/> as the data's id: what <c>SpawnSystem.Spawn</c> takes (decision
    /// 507), <c>ConstructionSystem</c> spawning a building's entity from its number.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="number"/> is no entry's.</exception>
    /// <exception cref="InvalidOperationException">The index is a test's own: it names no entry of the data.</exception>
    public Id<TEntry> IdOf(int number)
    {
        if ((uint)number >= (uint)_keys.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(number),
                number,
                $"An entry's number is 0 to {_keys.Length - 1}: take it from NumberOf, which gives -1 for none."
            );
        }
        if (!FromData)
        {
            throw new InvalidOperationException(
                "A test's own index names no entry of the data, so no id: index the data with EntryIndex.Of to spawn."
            );
        }
        return _ids[number];
    }
}

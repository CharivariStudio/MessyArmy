using Loum.Authoring;

namespace Loum.Core;

/// <summary>
/// What a sim starts with, at tick 0 (decisions 73 and 77): "this many of that entry", by typed ids
/// (decision 105), and only of a section that spawns (decision 109). Plain data, beside the seed and
/// the data: the same three give the same game, and a save records it. A game builds it from its
/// own rules (<c>MessyStart.Of(data, picks)</c>); after tick 0, units come from systems.
/// </summary>
/// <example><code>var start = SimStart.Empty.Spawn(goblin, 5).Spawn(orc, 3);</code></example>
public sealed class SimStart
{
    private readonly StartSpawn[] _spawns;

    private SimStart(StartSpawn[] spawns) => _spawns = spawns;

    /// <summary>A start that spawns nothing.</summary>
    public static SimStart Empty { get; } = new([]);

    /// <summary>The spawns, in the order they were added: the order the sim spawns them in.</summary>
    internal ReadOnlySpan<StartSpawn> Spawns => _spawns;

    /// <summary>This start, then <paramref name="count"/> instances of <paramref name="entry"/>'s prefab.</summary>
    /// <param name="entry">An entry of a section that spawns, from the data the sim is made with.</param>
    /// <param name="count">At least 1, at most <see cref="int.MaxValue"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is below 1 or above <see cref="int.MaxValue"/>.</exception>
    public SimStart Spawn<T>(Id<T> entry, long count)
        where T : struct, ISpawnData<T>
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (count is < 1 or > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(count),
                count,
                $"A start spawns 1 to {int.MaxValue} of a `{T.Shape.Key}` entry."
            );
        }

        return new SimStart([.. _spawns, new StartSpawn(typeof(T), T.Shape.Key, entry.Index, entry, (int)count)]);
    }

    /// <summary>
    /// The start as a save records it (decision 77, #304): each spawn by its section's key and its entry's, in order, so
    /// a replay makes the same sim from <paramref name="data"/>, the data it was made from.
    /// </summary>
    internal SaveStartEntry[] Saved(GameData data)
    {
        var saved = new SaveStartEntry[_spawns.Length];
        for (var i = 0; i < saved.Length; i++)
        {
            var spawn = _spawns[i];
            saved[i] = new SaveStartEntry(spawn.SectionKey, data.KeyAt(spawn.Section, spawn.Index), spawn.Count);
        }
        return saved;
    }

    /// <summary>
    /// The start a save recorded (decision 77, #304), each spawn this data's entry by its keys: what a replay makes its
    /// sim from. Null when the data has no such entry, or its section doesn't spawn.
    /// </summary>
    internal static SimStart? Of(GameData data, IReadOnlyList<SaveStartEntry> saved)
    {
        var spawns = new StartSpawn[saved.Count];
        for (var i = 0; i < spawns.Length; i++)
        {
            var (section, entry, count) = saved[i];
            if (
                !data.TryEntry(section, entry, out var type, out var index, out var id)
                || !GameData.Spawns(type)
                || count is < 1 or > int.MaxValue
            )
            {
                return null;
            }
            spawns[i] = new StartSpawn(type, section, index, id, (int)count);
        }
        return new SimStart(spawns);
    }
}

/// <summary>One spawn of a start: the entry by its section and index, the id object to check it's this load's, and how many.</summary>
internal readonly record struct StartSpawn(Type Section, string SectionKey, int Index, object Id, int Count);

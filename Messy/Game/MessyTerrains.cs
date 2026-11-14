using Loum.Authoring;
using Loum.Core;

namespace Messy.Game;

/// <summary>
/// The data's terrains and kinds of movement (decision 425), as the map and the walk read them: each terrain by its
/// place, the order of the data's keys, each kind of movement by its place among those the terrains list, in ordinal
/// order, and what crossing each terrain costs each kind. A presenter draws a tile by its terrain's key
/// (<see cref="Keys"/>). Read-only once made.
/// </summary>
public sealed class MessyTerrains
{
    /// <summary>The most terrains a map tells apart: a tile holds its terrain's place in a byte.</summary>
    public const int MaxCount = 256;

    /// <summary>The kind of movement of a <c>mobile</c> unit that doesn't say how it moves.</summary>
    public const string Walk = "walk";

    private readonly string[] _keys;
    private readonly string[] _moves;
    private readonly byte[] _costs; // a kind's row after another's: kind × Count + terrain; 0 where it can't cross
    private readonly bool[] _used;
    private readonly Ref<TerrainEntry>[] _refs; // each terrain as a command names it; none for a test's own

    /// <summary>
    /// Terrains with what each costs to cross, by kind of movement, and the kinds units move by: a test's exact
    /// table, no word of the data, and what <see cref="Of"/> makes from the data.
    /// </summary>
    /// <exception cref="ArgumentException">A cost isn't 1 to <see cref="Map.MaxCost"/>: the data's <c>check</c> refuses it first.</exception>
    internal MessyTerrains((string Key, (string Moves, long Cost)[] Costs)[] terrains, string[] used)
    {
        _keys = [.. terrains.AsValueEnumerable().Select(static terrain => terrain.Key)];
        // D5: every kind once, in ordinal order, whatever order the terrains list them in.
        var moves = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (_, costs) in terrains)
        {
            foreach (var (kind, _) in costs)
                moves.Add(kind);
        }
        _moves = [.. moves];
        _costs = new byte[_moves.Length * _keys.Length];
        for (var terrain = 0; terrain < terrains.Length; terrain++)
        {
            foreach (var (kind, cost) in terrains[terrain].Costs)
            {
                if (cost is < 1 or > Map.MaxCost)
                {
                    throw new ArgumentException(
                        $"`{terrains[terrain].Key}` costs `{kind}` {cost} to cross: a cost is 1 to {Map.MaxCost}, and a kind that can't cross isn't listed.",
                        nameof(terrains)
                    );
                }
                _costs[(Kind(kind) * _keys.Length) + terrain] = (byte)cost;
            }
        }
        _used = [.. _moves.AsValueEnumerable().Select(kind => Array.IndexOf(used, kind) >= 0)];
        _refs = new Ref<TerrainEntry>[_keys.Length];
    }

    /// <summary>
    /// The place of the kind of movement named <paramref name="moves"/> among those the terrains of
    /// <paramref name="data"/> list, in ordinal order, as <see cref="Kind"/> gives it; -1 when none lists it. What a
    /// unit's check and its bake ask, each unit once, without the whole table made for each.
    /// </summary>
    internal static int KindIn(GameData data, string moves)
    {
        // D5: every kind once, in ordinal order.
        var kinds = new SortedSet<string>(StringComparer.Ordinal);
        foreach (ref readonly var terrain in data.Entries<TerrainEntry>())
        {
            foreach (var (kind, _) in terrain.Cost)
                kinds.Add(kind);
        }
        var place = 0;
        foreach (var kind in kinds)
        {
            if (kind == moves)
                return place;
            place++;
        }
        return -1;
    }

    /// <summary>
    /// The terrains of <paramref name="data"/>, and the kinds of movement its <c>mobile</c> units move by,
    /// <see cref="Walk"/> for one that doesn't say.
    /// </summary>
    internal static MessyTerrains Of(GameData data)
    {
        var ids = data.Ids<TerrainEntry>();
        var terrains = new (string, (string, long)[])[ids.Length];
        for (var i = 0; i < ids.Length; i++)
            terrains[i] = (data.Key(ids[i]), data.Entry(ids[i]).Cost.Items.ToArray());
        var used = new List<string>();
        foreach (ref readonly var unit in data.Entries<UnitEntry>())
        {
            if (unit.Traits.TryGet<MobileData>(out var mobile))
                used.Add(mobile.Moves ?? Walk);
        }
        var made = new MessyTerrains(terrains, [.. used]);
        for (var i = 0; i < ids.Length; i++)
            made._refs[i] = ids[i].AsRef;
        return made;
    }

    /// <summary>How many terrains there are.</summary>
    public int Count => _keys.Length;

    /// <summary>Each terrain's key, by its place: what a tile of the map holds is a place here.</summary>
    public IReadOnlyList<string> Keys => _keys;

    /// <summary>Each kind of movement the terrains list, by its place, in ordinal order.</summary>
    public IReadOnlyList<string> Moves => _moves;

    /// <summary>The place of the terrain keyed <paramref name="key"/>; -1 when there's none.</summary>
    public int Place(string key) => Array.IndexOf(_keys, key);

    /// <summary>
    /// The place of a terrain named by its handle (decision 117), <c>terrains.Place(Terrains.Water)</c>: how a
    /// presenter names one, so a terrain renamed in the data stops its build; -1 when the data has it no more.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="terrain"/> is null.</exception>
    public int Place(EntryKey<TerrainEntry> terrain)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        return Place(terrain.Key);
    }

    /// <summary>
    /// The place of the terrain a value points at (decision 394), as a command names one (<see cref="SetTerrain"/>);
    /// -1 when it points at nothing, at an entry of other data, or the terrains are a test's own table.
    /// </summary>
    internal int Place(Ref<TerrainEntry> terrain) => terrain.IsNone ? -1 : Array.IndexOf(_refs, terrain);

    /// <summary>The terrain at place <paramref name="terrain"/> as a value points at it (decision 394): what a save writes a tile as (decision 449).</summary>
    internal Ref<TerrainEntry> RefOf(int terrain) => _refs[terrain];

    /// <summary>True when the terrains are the data's, each a <c>Ref</c> a save can write: not a test's own table.</summary>
    internal bool FromData => _refs.Length > 0 && !_refs[0].IsNone;

    /// <summary>The place of the kind of movement named <paramref name="moves"/>; -1 when no terrain lists it.</summary>
    public int Kind(string moves) => Array.IndexOf(_moves, moves);

    /// <summary>
    /// What crossing the terrain at place <paramref name="terrain"/> costs the kind of movement at place
    /// <paramref name="moves"/>, 1 to 255; 0 when it can't cross it, and for a kind or a terrain that isn't one.
    /// </summary>
    public int Cost(int moves, int terrain) =>
        (uint)moves < (uint)_moves.Length && (uint)terrain < (uint)_keys.Length
            ? _costs[(moves * _keys.Length) + terrain]
            : 0;

    /// <summary>True when some unit of the data moves by the kind at place <paramref name="moves"/>: the walk's map of routes holds its costs.</summary>
    public bool Used(int moves) => (uint)moves < (uint)_used.Length && _used[moves];
}

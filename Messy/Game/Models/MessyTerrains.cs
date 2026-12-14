using System.Globalization;
using Loum.Authoring;
using Loum.Core;
using Messy.Game.Traits;

namespace Messy.Game;

/// <summary>
/// The data's terrains, kinds of movement and route kinds (decisions 425 and 474), as the map and the walk read them:
/// each terrain by its place, the order of the data's keys; each kind of movement by its place among those the terrains
/// list, in ordinal order, with what crossing each terrain costs it; and each route kind by its place, one for each
/// pair of a kind of movement and a body (<c>bodies:</c>) the data's <c>mobile</c> units use, a unit with no body a
/// point of radius 0, ordered by the kind of movement's place, the point first, then the bodies by key in ordinal
/// order. A route kind is what the map's routes hold a set of tables for (decision 429), its costs its kind of
/// movement's and its radius its body's. A presenter draws a tile by its terrain's key (<see cref="Keys"/>).
/// Read-only once made.
/// </summary>
public sealed class MessyTerrains
{
    /// <summary>The most terrains a map tells apart: a tile holds its terrain's place in a byte.</summary>
    public const int MaxCount = 256;

    /// <summary>The kind of movement of a <c>mobile</c> unit that doesn't say how it moves.</summary>
    public const string Walk = "walk";

    private readonly string[] _keys;
    private readonly string[] _moves;
    private readonly byte[] _costs; // a kind of movement's row after another's: moves × Count + terrain; 0 where it can't cross
    private readonly RouteKind[] _kinds;
    private readonly Ref<TerrainEntry>[] _refs; // each terrain as a command names it; none for a test's own
    private readonly bool[] _buildable; // by place: true where a building may stand (decision 497); none in a table not from the data

    /// <summary>
    /// Terrains with what each costs to cross, by kind of movement, and the kinds units move by, each a point: a test's
    /// exact table, no word of the data.
    /// </summary>
    /// <exception cref="ArgumentException">A cost isn't 1 to <see cref="Map.MaxCost"/>: the data's <c>check</c> refuses it first.</exception>
    internal MessyTerrains((string Key, (string Moves, long Cost)[] Costs)[] terrains, string[] used)
        : this(terrains, [.. used.AsValueEnumerable().Select(static moves => (moves, (string?)null, 0))]) { }

    /// <summary>
    /// Terrains with what each costs to cross, by kind of movement, and the pairs of a kind of movement and a body,
    /// with its radius in milli-tiles, that units use (decision 474), none for a point: a test's exact table, no word of
    /// the data, and what <see cref="Of"/> makes from the data. A pair whose kind of movement no terrain lists makes no
    /// route kind, as no unit of it could cross anything; a pair given twice makes one.
    /// </summary>
    /// <exception cref="ArgumentException">A cost isn't 1 to <see cref="Map.MaxCost"/>, or a pair is given twice with two radii: the data's <c>check</c> refuses it first.</exception>
    internal MessyTerrains(
        (string Key, (string Moves, long Cost)[] Costs)[] terrains,
        (string Moves, string? Body, int Radius)[] used
    )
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
                _costs[(Array.IndexOf(_moves, kind) * _keys.Length) + terrain] = (byte)cost;
            }
        }
        _kinds = KindsOf(_moves, used);
        _refs = new Ref<TerrainEntry>[_keys.Length];
        _buildable = new bool[_keys.Length];
    }

    // A table made whole: what `OfCosts` makes, no terrain a command or a save can name.
    private MessyTerrains(string[] keys, string[] moves, byte[] costs, RouteKind[] kinds)
    {
        _keys = keys;
        _moves = moves;
        _costs = costs;
        _kinds = kinds;
        _refs = new Ref<TerrainEntry>[keys.Length];
        _buildable = new bool[keys.Length];
    }

    /// <summary>
    /// The terrains of a map read from a file (decisions 487 and 488): <paramref name="costs"/> holds what crossing each
    /// of <paramref name="tiles"/> tiles costs each kind of movement, a movement's tiles after another's, the first
    /// <see cref="Moves"/>' count of them this table's kinds of movement in their order. These terrains come first, at
    /// their places, so a terrain is numbered as the data's order numbers it whatever the map (#383); each distinct set
    /// of costs a tile has that none of them has exactly, in the order the tiles first show it, is a terrain after
    /// them, keyed <c>cost_3</c>, its costs joined by <c>_</c>, which no command can name. The kinds of movement and
    /// the route kinds are these, the units' own. <paramref name="places"/> gives each tile its terrain's place: the
    /// first of these terrains with exactly its costs, else its made-up terrain's. Null when these terrains and the
    /// made-up ones are more than <see cref="MaxCount"/>.
    /// </summary>
    internal MessyTerrains? OfCosts(ReadOnlySpan<byte> costs, int tiles, out byte[] places)
    {
        var moves = _moves.Length;
        places = new byte[tiles];
        var found = new Dictionary<UInt128, int>(); // looked up only (D2): each set by its costs, packed a byte each
        var madeUp = new List<byte[]>(); // the sets none of these terrains has, after them
        var set = new byte[moves];
        for (var tile = 0; tile < tiles; tile++)
        {
            UInt128 packed = 0;
            for (var move = 0; move < moves; move++)
            {
                set[move] = costs[(move * tiles) + tile];
                packed = (packed << 8) | set[move];
            }
            if (!found.TryGetValue(packed, out var place))
            {
                place = PlaceOf(set);
                if (place < 0)
                {
                    place = _keys.Length + madeUp.Count;
                    if (place == MaxCount)
                        return null;
                    madeUp.Add([.. set]);
                }
                found.Add(packed, place);
            }
            places[tile] = (byte)place;
        }
        var count = _keys.Length + madeUp.Count;
        var keys = new string[count];
        var table = new byte[moves * count];
        for (var place = 0; place < count; place++)
        {
            for (var move = 0; move < moves; move++)
            {
                table[(move * count) + place] =
                    place < _keys.Length ? _costs[(move * _keys.Length) + place] : madeUp[place - _keys.Length][move];
            }
            keys[place] =
                place < _keys.Length
                    ? _keys[place]
                    // D7: a key made once as the map is read, before any tick, the same whatever the culture.
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"cost_{madeUp[place - _keys.Length].AsValueEnumerable().JoinToString("_")}"
                    );
        }
        return new MessyTerrains(keys, _moves, table, _kinds);
    }

    // The place of the first of these terrains whose costs are `set`, by kind of movement; -1 for none (decision 487).
    private int PlaceOf(byte[] set)
    {
        for (var terrain = 0; terrain < _keys.Length; terrain++)
        {
            var same = true;
            for (var move = 0; move < set.Length && same; move++)
                same = _costs[(move * _keys.Length) + terrain] == set[move];
            if (same)
                return terrain;
        }
        return -1;
    }

    // The route kinds of `used`, those whose kind of movement is one of `moves`, each once, by its kind of movement's
    // place, the point first, then by body in ordinal order (D5).
    private static RouteKind[] KindsOf(string[] moves, (string Moves, string? Body, int Radius)[] used)
    {
        var kinds = new List<RouteKind>();
        foreach (var (name, body, radius) in used)
        {
            var place = Array.IndexOf(moves, name);
            if (place < 0)
                continue;
            var kind = new RouteKind(place, body, body is null ? 0 : radius);
            var same = kinds.FindIndex(other => other.Moves == place && other.Body == body);
            if (same < 0)
            {
                kinds.Add(kind);
                continue;
            }
            if (kinds[same].Radius != kind.Radius)
            {
                throw new ArgumentException(
                    $"`{name}` with `{body}` is given radii {kinds[same].Radius} and {kind.Radius}: a body has one.",
                    nameof(used)
                );
            }
        }
        kinds.Sort(Order);
        return [.. kinds];
    }

    // D5: by kind of movement's place, the point first, then by body in ordinal order.
    private static int Order(RouteKind a, RouteKind b) =>
        a.Moves != b.Moves ? a.Moves.CompareTo(b.Moves)
        : a.Body is null ? (b.Body is null ? 0 : -1)
        : b.Body is null ? 1
        : string.CompareOrdinal(a.Body, b.Body);

    /// <summary>
    /// The place of the route kind of <paramref name="moves"/> and <paramref name="body"/>, none for a point, among
    /// those the units of <paramref name="data"/> use (decision 474), as <see cref="Kind(string, string?)"/> gives it;
    /// -1 when no terrain lists the kind of movement. What a unit's bake asks, each unit once, without the whole table
    /// made for each.
    /// </summary>
    internal static int KindIn(GameData data, string moves, string? body = null)
    {
        var listed = Listed(data);
        if (Array.IndexOf(listed, moves) < 0)
            return -1;
        var kinds = KindsOf(listed, Used(data, radii: false));
        for (var place = 0; place < kinds.Length; place++)
        {
            if (listed[kinds[place].Moves] == moves && kinds[place].Body == body)
                return place;
        }
        return -1;
    }

    // Every kind of movement the terrains of `data` list, once, in ordinal order (D5).
    private static string[] Listed(GameData data)
    {
        var kinds = new SortedSet<string>(StringComparer.Ordinal);
        foreach (ref readonly var terrain in data.Entries<TerrainEntry>())
        {
            foreach (var (kind, _) in terrain.Cost)
                kinds.Add(kind);
        }
        return [.. kinds];
    }

    // The pairs of a kind of movement and a body the `mobile` units of `data` use, with the body's radius in
    // milli-tiles when `radii` says so, 0 otherwise; a body that isn't one of the data's, which `check` refuses, is
    // left out.
    private static (string Moves, string? Body, int Radius)[] Used(GameData data, bool radii)
    {
        var used = new List<(string, string?, int)>();
        foreach (ref readonly var unit in data.Entries<UnitEntry>())
        {
            if (!unit.Traits.TryGet<MobileData>(out var mobile))
                continue;
            var moves = mobile.Moves ?? Walk;
            if (mobile.Body is not { } body)
            {
                used.Add((moves, null, 0));
                continue;
            }
            var radius = radii ? (int)data.Entry(body).Radius : 0; // 0 to BodyEntry.MaxRadius, or `check` refused the data
            used.Add((moves, data.Key(body), radius));
        }
        return [.. used];
    }

    /// <summary>
    /// The terrains of <paramref name="data"/>, its kinds of movement, and the route kinds its <c>mobile</c> units use:
    /// <see cref="Walk"/> for one that doesn't say how it moves, a point for one with no body.
    /// </summary>
    internal static MessyTerrains Of(GameData data)
    {
        var ids = data.Ids<TerrainEntry>();
        var terrains = new (string, (string, long)[])[ids.Length];
        for (var i = 0; i < ids.Length; i++)
            terrains[i] = (data.Key(ids[i]), data.Entry(ids[i]).Cost.Items.ToArray());
        var made = new MessyTerrains(terrains, Used(data, radii: true));
        var buildable = BuildableOf(data);
        for (var i = 0; i < ids.Length; i++)
        {
            made._refs[i] = ids[i].AsRef;
            made._buildable[i] = buildable[i];
        }
        return made;
    }

    /// <summary>
    /// Whether a building may stand on each terrain of <paramref name="data"/> (decision 497), by its place: its
    /// <c>buildable: true</c>. The one reading of it, the sim's table's and a presenter's rules' (<see cref="PlacementRules"/>).
    /// </summary>
    internal static bool[] BuildableOf(GameData data)
    {
        var ids = data.Ids<TerrainEntry>();
        var buildable = new bool[ids.Length];
        for (var i = 0; i < ids.Length; i++)
            buildable[i] = data.Entry(ids[i]).Buildable == true;
        return buildable;
    }

    /// <summary>
    /// True when a building may stand on the terrain at <paramref name="place"/> (decision 497): its <c>buildable: true</c>.
    /// False for a place that's no terrain's, and in a table not made from the data: a test's own, or a map read from a
    /// file, which takes no edit and so no building (decision 490).
    /// </summary>
    internal bool Buildable(int place) => (uint)place < (uint)_buildable.Length && _buildable[place];

    /// <summary>How many terrains there are.</summary>
    public int Count => _keys.Length;

    /// <summary>Each terrain's key, by its place: what a tile of the map holds is a place here.</summary>
    public IReadOnlyList<string> Keys => _keys;

    /// <summary>Each kind of movement the terrains list, by its place, in ordinal order.</summary>
    public IReadOnlyList<string> Moves => _moves;

    /// <summary>
    /// How many route kinds there are (decision 474): one for each pair of a kind of movement and a body the units use,
    /// a route kind named by its place from 0, as the map's routes name their kinds.
    /// </summary>
    internal int Kinds => _kinds.Length;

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

    /// <summary>
    /// The place of the route kind of a unit moving by the kind of movement named <paramref name="moves"/> with no
    /// body, a point; -1 when no unit does, or no terrain lists it.
    /// </summary>
    public int Kind(string moves) => Kind(moves, null);

    /// <summary>
    /// The place of the route kind of a unit moving by the kind of movement named <paramref name="moves"/> with the body
    /// keyed <paramref name="body"/>, none for a point (decision 474); -1 when no unit does, or no terrain lists it.
    /// </summary>
    internal int Kind(string moves, string? body)
    {
        var place = Array.IndexOf(_moves, moves);
        for (var kind = 0; kind < _kinds.Length; kind++)
        {
            if (_kinds[kind].Moves == place && _kinds[kind].Body == body)
                return kind;
        }
        return -1;
    }

    /// <summary>
    /// What crossing the terrain at place <paramref name="terrain"/> costs the route kind at place
    /// <paramref name="kind"/>, its kind of movement's cost, 1 to 255; 0 when it can't cross it, and for a kind or a
    /// terrain that isn't one.
    /// </summary>
    public int Cost(int kind, int terrain) =>
        (uint)kind < (uint)_kinds.Length && (uint)terrain < (uint)_keys.Length
            ? _costs[(_kinds[kind].Moves * _keys.Length) + terrain]
            : 0;

    /// <summary>True when <paramref name="kind"/> is the place of a route kind: some unit of the data moves by it, and the map's routes hold its tables.</summary>
    public bool Used(int kind) => (uint)kind < (uint)_kinds.Length;

    /// <summary>True when some unit moves by the kind of movement named <paramref name="moves"/>, with a body or none.</summary>
    internal bool Uses(string moves)
    {
        var place = Array.IndexOf(_moves, moves);
        foreach (var kind in _kinds)
        {
            if (kind.Moves == place)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The radius of the route kind at place <paramref name="kind"/>, in milli-tiles (decision 474): its body's, 0 for a
    /// point, and for a place that's no kind's.
    /// </summary>
    public int Radius(int kind) => (uint)kind < (uint)_kinds.Length ? _kinds[kind].Radius : 0;

    /// <summary>
    /// The kind of movement of the route kind at place <paramref name="kind"/>, by its place in <see cref="Moves"/>, the
    /// data's (decision 495), as a map file's movements are read (decision 488); -1 for a place that's no kind's.
    /// </summary>
    internal int Movement(int kind) => (uint)kind < (uint)_kinds.Length ? _kinds[kind].Moves : -1;

    /// <summary>The radius of every route kind, by its place, in milli-tiles: what the map's routes grow obstacles by.</summary>
    internal int[] Radii() => [.. _kinds.AsValueEnumerable().Select(static kind => kind.Radius)];

    /// <summary>
    /// The kinds of movement the route kinds move by, as the map's routes take them (#228): each route kind's kind of
    /// movement by its place among those some route kind moves by, in <see cref="Moves"/>' order; and for each of
    /// those, the first route kind moving by it, whose costs are its.
    /// </summary>
    internal (int[] Movements, int[] Firsts) RouteMovements()
    {
        var movements = new int[_kinds.Length];
        var firsts = new List<int>();
        for (var kind = 0; kind < _kinds.Length; kind++)
        {
            // The route kinds are ordered by their kind of movement's place (D5): one moving by another begins it.
            if (kind == 0 || _kinds[kind].Moves != _kinds[kind - 1].Moves)
                firsts.Add(kind);
            movements[kind] = firsts.Count - 1;
        }
        return (movements, [.. firsts]);
    }

    /// <summary>
    /// The route kind at place <paramref name="kind"/> as the designer reads it (decision 474): its kind of movement,
    /// <c>walk</c> for a point, <c>walk with large</c> for one with a body; empty for a place that's no kind's.
    /// </summary>
    public string Name(int kind)
    {
        if ((uint)kind >= (uint)_kinds.Length)
            return "";
        var (moves, body, _) = _kinds[kind];
        return body is null ? _moves[moves] : $"{_moves[moves]} with {body}";
    }

    /// <summary>
    /// <paramref name="milliTiles"/>, 0 or more, as the designer writes tiles: <c>0.4</c>, <c>0.25</c>, <c>1</c>. Whole
    /// numbers only (D1), the same on every machine.
    /// </summary>
    internal static string Tiles(long milliTiles)
    {
        var whole = milliTiles / 1000;
        var part = (int)(milliTiles % 1000);
        if (part == 0)
            return $"{whole}";
        var digits = 3;
        while (part % 10 == 0)
        {
            part /= 10;
            digits--;
        }
        return $"{whole}.{new string('0', digits - Digits(part))}{part}";
    }

    // How many digits `value`, 1 to 999, has.
    private static int Digits(int value) =>
        value switch
        {
            < 10 => 1,
            < 100 => 2,
            _ => 3,
        };

    /// <summary>The key of the body of the route kind at place <paramref name="kind"/>; null for a point, and for a place that's no kind's.</summary>
    internal string? Body(int kind) => (uint)kind < (uint)_kinds.Length ? _kinds[kind].Body : null;

    // A route kind: its kind of movement's place, its body's key, none for a point, and its radius in milli-tiles.
    private readonly record struct RouteKind(int Moves, string? Body, int Radius);
}

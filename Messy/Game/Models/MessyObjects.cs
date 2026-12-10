using Loum.Authoring;
using Loum.Values;
using Messy.Game.Tables;

namespace Messy.Game;

/// <summary>
/// The data's map objects as the map reads them (decisions 437, 444 and 445): each by its place, the order of the data's
/// keys, with its shapes when it has a footprint, and the sub-tiles a side the data's map cuts a tile into. A presenter
/// never reads it: its map is told each kind's key and shapes (decision 506). Read-only once made.
/// </summary>
public sealed class MessyObjects
{
    /// <summary>Messy's sub-tiles a side (decision 445, <c>map: { sub_tiles: 5 }</c>): what a map with no map object says.</summary>
    internal const int MessySubTiles = 5;

    private readonly string[] _keys;
    private readonly Shapes?[] _shapes;
    private readonly Footprint?[] _rest; // each one's footprint standing at a tile's centre
    private readonly Ref<MapObjectEntry>[] _refs; // each one as a save names it (decision 449); none for a test's own

    /// <summary>
    /// Map objects with their shapes, by place, a tile cut into <paramref name="subTiles"/> a side, then a kind for each
    /// of <paramref name="buildings"/>, by its number, its shapes its footprint's outline (decision 498): a test's exact
    /// table, and what <see cref="Of"/> makes from the data. A building is placed on the map as a map object is, so its
    /// masks, the routes and the walkers take it with no code of their own (#280).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="subTiles"/> isn't one of <see cref="TileMasks.Sides"/>.</exception>
    internal MessyObjects(int subTiles, (string Key, Shapes? Shapes)[] objects, BuildingIndices? buildings = null)
    {
        TileMasks.ThrowIfNoSide(subTiles);
        ArgumentNullException.ThrowIfNull(objects);
        SubTiles = subTiles;
        Buildings = buildings ?? BuildingIndices.Own();
        MapObjects = objects.Length;
        var count = objects.Length + Buildings.Index.Count;
        _keys = new string[count];
        _shapes = new Shapes?[count];
        for (var i = 0; i < objects.Length; i++)
            (_keys[i], _shapes[i]) = objects[i];
        for (var number = 0; number < Buildings.Index.Count; number++)
        {
            _keys[MapObjects + number] = $"{BuildingSection}.{Buildings.Index.Keys[number]}";
            _shapes[MapObjects + number] = Buildings.Shapes(number);
        }
        _refs = new Ref<MapObjectEntry>[MapObjects]; // a building's kind is no map object's: a save names it apart
        _rest = new Footprint?[count];
        for (var i = 0; i < count; i++)
            _rest[i] = _shapes[i] is { } shapes ? Footprints.Of(subTiles, shapes, Footprints.TileCentre) : null;
    }

    // The data's section of buildings, as a building's kind's key starts: never a map object's key.
    private const string BuildingSection = "buildings";

    /// <summary>No map object: a map that has none, at Messy's sub-tiles.</summary>
    internal static MessyObjects None { get; } = new(MessySubTiles, []);

    /// <summary>How many of the kinds are map objects, the first places; the buildings' come after them.</summary>
    internal int MapObjects { get; }

    /// <summary>The buildings whose kinds follow the map objects', by their numbers.</summary>
    internal BuildingIndices Buildings { get; }

    /// <summary>
    /// The place of the kind of the building numbered <paramref name="number"/> in <see cref="Buildings"/>: what a
    /// placed building's <see cref="PlacedObject.Entry"/> is.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="number"/> is no building's.</exception>
    internal int BuildingKind(int number)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(number);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(number, Buildings.Index.Count);
        return MapObjects + number;
    }

    /// <summary>True when the kind at <paramref name="place"/> is a building's, not a map object's.</summary>
    internal bool IsBuilding(int place) => place >= MapObjects && place < Count;

    /// <summary>
    /// The number in <see cref="Buildings"/> of the building whose kind is at <paramref name="place"/>: what
    /// <see cref="BuildingKind"/> gave, the other way.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The kind at <paramref name="place"/> is no building's.</exception>
    internal int BuildingNumber(int place) =>
        IsBuilding(place)
            ? place - MapObjects
            : throw new ArgumentOutOfRangeException(
                nameof(place),
                place,
                $"A building's kind is {MapObjects} to {Count - 1}: a map object's, or no kind, has no building number."
            );

    /// <summary>
    /// The map objects of <paramref name="data"/>, each with its shapes, from <c>footprints:</c> (decisions 441 and
    /// 444), a tile cut into the map's <c>sub_tiles</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The data's map sets no sub-tiles a tile is cut into: its <c>check</c> says so first.</exception>
    internal static MessyObjects Of(GameData data)
    {
        var subTiles = SubTilesOf(data);
        var ids = data.Ids<MapObjectEntry>();
        var objects = new (string, Shapes?)[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            var shapes =
                data.TryFind<FootprintEntry>(data.Key(ids[i]), out var at) && data.Entry(at) is var written
                    ? written.Shapes
                    : null;
            objects[i] = (data.Key(ids[i]), shapes);
        }
        var made = new MessyObjects((int)subTiles, objects, BuildingIndices.Of(data));
        for (var i = 0; i < ids.Length; i++)
            made._refs[i] = ids[i].AsRef;
        return made;
    }

    /// <summary>The sub-tiles a side a tile is cut into where a footprint stands (decision 445).</summary>
    public int SubTiles { get; }

    /// <summary>The map object at place <paramref name="place"/> as a value points at it: what a save writes a placed one by (decision 449).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="place"/> is no map object's: a building's kind is saved with its building.</exception>
    internal Ref<MapObjectEntry> RefOf(int place) =>
        (uint)place < (uint)_refs.Length
            ? _refs[place]
            : throw new ArgumentOutOfRangeException(
                nameof(place),
                place,
                $"A map object's place is 0 to {_refs.Length - 1}: a building's kind is saved with its building, not as a map object."
            );

    /// <summary>The place of the map object a value points at; -1 when it points at nothing, or the objects are a test's own.</summary>
    internal int Place(Ref<MapObjectEntry> mapObject) => mapObject.IsNone ? -1 : Array.IndexOf(_refs, mapObject);

    /// <summary>True when the map objects are the data's, each a <c>Ref</c> a save can write, or there are none: not a test's own table.</summary>
    internal bool FromData => _refs.Length == 0 || !_refs[0].IsNone;

    /// <summary>
    /// The sub-tiles a side <paramref name="data"/>'s map cuts a tile into (decision 445): what an engine's editor draws
    /// a scene's footprint at (#149), the data read as the map reads it.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="Of"/>.</exception>
    internal static int SubTilesOf(GameData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var subTiles = data.Settings<MapSettings>().SubTiles;
        if (!TileMasks.IsSide(subTiles))
        {
            throw new InvalidOperationException(
                $"The data's map cuts a tile into {subTiles} sub-tiles a side: write `map: {{ sub_tiles: 5 }}`, or {TileMasks.SidesSaid} (decision 445)."
            );
        }
        return (int)subTiles;
    }

    /// <summary>How many kinds there are: the map objects, then the buildings.</summary>
    public int Count => _keys.Length;

    /// <summary>Each kind's key, by its place: a map object's own, a building's <c>buildings.warehouse</c>.</summary>
    public IReadOnlyList<string> Keys => _keys;

    /// <summary>The place of the map object keyed <paramref name="key"/>; -1 when there's none.</summary>
    public int Place(string key) => Array.IndexOf(_keys, key);

    /// <summary>
    /// The place of a map object named by its handle (decision 117), <c>objects.Place(MapObjects.Tree)</c>: how a
    /// presenter names one, so one renamed in the data stops its build; -1 when the data has it no more.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="mapObject"/> is null.</exception>
    public int Place(EntryKey<MapObjectEntry> mapObject)
    {
        ArgumentNullException.ThrowIfNull(mapObject);
        return Place(mapObject.Key);
    }

    /// <summary>The shapes of the map object at <paramref name="place"/>; null when it has no footprint, or isn't one.</summary>
    public Shapes? Shapes(int place) => (uint)place < (uint)_shapes.Length ? _shapes[place] : null;

    /// <summary>
    /// What the map object at <paramref name="place"/> blocks standing at a tile's centre (decision 444), its
    /// <see cref="Footprint.From"/> from that tile: the rows the data keeps beside its shapes. Null when it cuts no
    /// tile there, or isn't one; its masks all 0 when it cuts its tile by the tile's centre alone (decision 465).
    /// </summary>
    public Footprint? Footprint(int place) => (uint)place < (uint)_rest.Length ? _rest[place] : null;

    /// <summary>
    /// What the map object at <paramref name="place"/> blocks standing at <paramref name="at"/>, in milli-tiles
    /// (decision 444): its shapes moved there, its <see cref="Footprint.From"/> a tile of the map, and the tiles it cuts
    /// by their centre alone (decision 465, <see cref="Footprint.Cuts"/>). Null when it cuts no tile there, or isn't one.
    /// </summary>
    public Footprint? Footprint(int place, Position at) =>
        Shapes(place) is { } shapes ? Footprints.Of(SubTiles, shapes, (at.X, at.Y)) : null;
}

/// <summary>
/// A map object placed on the map (decisions 437 and 444): where it stands, in milli-tiles, and its place among
/// <see cref="MessyMap.Objects"/>.
/// </summary>
/// <param name="At">Where it stands, its origin, in milli-tiles: what its shapes are moved to, and where its art is drawn.</param>
/// <param name="Entry">Its place among the map's <see cref="MessyObjects"/>.</param>
public readonly record struct PlacedObject(Position At, int Entry);

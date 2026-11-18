using Loum.Authoring;
using Loum.Values;

namespace Messy.Game;

/// <summary>
/// The data's map objects as the map reads them (decisions 437, 444 and 445): each by its place, the order of the data's
/// keys, with its shapes when it has a footprint, and the sub-tiles a side the data's map cuts a tile into. A presenter
/// draws a placed object by its key (<see cref="Keys"/>). Read-only once made.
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
    /// Map objects with their shapes, by place, a tile cut into <paramref name="subTiles"/> a side: a test's exact
    /// table, and what <see cref="Of"/> makes from the data.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="subTiles"/> isn't one of <see cref="TileMasks.Sides"/>.</exception>
    internal MessyObjects(int subTiles, (string Key, Shapes? Shapes)[] objects)
    {
        TileMasks.ThrowIfNoSide(subTiles);
        SubTiles = subTiles;
        _keys = [.. objects.AsValueEnumerable().Select(static o => o.Key)];
        _shapes = [.. objects.AsValueEnumerable().Select(static o => o.Shapes)];
        _refs = new Ref<MapObjectEntry>[_keys.Length];
        _rest = new Footprint?[_shapes.Length];
        for (var i = 0; i < _shapes.Length; i++)
            _rest[i] = _shapes[i] is { } shapes ? Footprints.Of(subTiles, shapes, Footprints.TileCentre) : null;
    }

    /// <summary>No map object: a map that has none, at Messy's sub-tiles.</summary>
    internal static MessyObjects None { get; } = new(MessySubTiles, []);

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
        var made = new MessyObjects((int)subTiles, objects);
        for (var i = 0; i < ids.Length; i++)
            made._refs[i] = ids[i].AsRef;
        return made;
    }

    /// <summary>The sub-tiles a side a tile is cut into where a footprint stands (decision 445).</summary>
    public int SubTiles { get; }

    /// <summary>The map object at place <paramref name="place"/> as a value points at it: what a save writes a placed one by (decision 449).</summary>
    internal Ref<MapObjectEntry> RefOf(int place) => _refs[place];

    /// <summary>The place of the map object a value points at; -1 when it points at nothing, or the objects are a test's own.</summary>
    internal int Place(Ref<MapObjectEntry> mapObject) => mapObject.IsNone ? -1 : Array.IndexOf(_refs, mapObject);

    /// <summary>True when the map objects are the data's, each a <c>Ref</c> a save can write, or there are none: not a test's own table.</summary>
    internal bool FromData => _refs.Length == 0 || !_refs[0].IsNone;

    /// <summary>
    /// Whether the map's generator places the map object named <paramref name="element"/> (<c>map_objects.tree</c>, as
    /// <see cref="Element"/> names it): the data's <c>check</c> then refuses it without a footprint (decision 437), so an
    /// engine's editor says so when one goes (#149).
    /// </summary>
    public static bool Placed(string element)
    {
        ArgumentNullException.ThrowIfNull(element);
        foreach (var (placed, _) in MessyMap.Placing)
        {
            if (string.Equals(element, $"{Section}.{placed}", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    // The data's section of map objects, as an element's name starts.
    private const string Section = "map_objects";

    /// <summary>
    /// The sub-tiles a side <paramref name="data"/>'s map cuts a tile into (decision 445): what an engine's editor draws
    /// a scene's footprint at (#149), the data read as the map reads it.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="Of"/>.</exception>
    public static int SubTilesOf(GameData data)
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

    /// <summary>How many map objects there are.</summary>
    public int Count => _keys.Length;

    /// <summary>Each map object's key, by its place.</summary>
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

    /// <summary>
    /// How the data names a map object, <c>map_objects.tree</c>, from its handle: the name an editor tool writes its
    /// footprint under (#143), which a presenter can't read off the handle itself.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="mapObject"/> is null.</exception>
    public static string Element(EntryKey<MapObjectEntry> mapObject)
    {
        ArgumentNullException.ThrowIfNull(mapObject);
        return mapObject.ToString();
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

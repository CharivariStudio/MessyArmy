using System.Collections.ObjectModel;
using Loum.Authoring;
using Loum.Core;
using Loum.Values;

namespace Loum.Presentation;

/// <summary>
/// What can't change about the game's map while a session runs: its size, how finely a tile is cut where an object
/// stands, whether it takes edits, the names of its terrains and kinds of object with each kind's shapes, and the route
/// kinds units move by. Read once as the session starts, like <see cref="SimSession.Looks"/>: take it from the
/// session's <see cref="SimSession.Map"/>. What changes in play is never here, but asked: each tile's terrain with
/// <see cref="TilesOf"/>, the objects standing on the map with <see cref="PlacedOf"/>, again whenever the snapshot's
/// <see cref="Snapshot.Map"/> says the map changed. Name a terrain or a kind by the bake's handle with
/// <see cref="TerrainOf{T}"/> and <see cref="KindOf{T}"/>. Empty, 0 tiles a side, while the game shows no map.
/// </summary>
/// <remarks>
/// Decision 517, amended (#383): an answer is a list of one plain type, so the map's names, its kinds' shapes and its
/// route kinds are read once instead, from the facts the game's map pushes as the session opens its door. A session
/// made on a loaded or reloaded sim reads them again. Never changed once made: nothing in it can be written.
/// </remarks>
/// <example>
/// A tile's terrain asked for, named by the bake's handle:
/// <code source="Docs/Presenter/Snippets/Map.cs" region="Terrain" lang="csharp"/>
/// </example>
public sealed class MapFacts
{
    private readonly string[] _terrains;
    private readonly string[] _kinds;
    private readonly Shapes?[] _shapes;
    private readonly MapRouteKind[] _routeKinds;

    /// <summary>The facts of no map: what a session has while the game shows none.</summary>
    internal static MapFacts None { get; } = new(null);

    /// <summary>The facts a game's map pushed into a session's door; none for a game that shows no map.</summary>
    internal MapFacts(DoorFacts? facts)
    {
        if (facts is null)
        {
            (_terrains, _kinds, _shapes, _routeKinds) = ([], [], [], []);
            Terrains = Kinds = ReadOnlyCollection<string>.Empty;
            RouteKinds = ReadOnlyCollection<MapRouteKind>.Empty;
            Walker = -1;
            return;
        }
        (Width, Height, SubTiles, Walker, ReadOnly) = (
            facts.Width,
            facts.Height,
            facts.SubTiles,
            facts.Walker,
            facts.ReadOnly
        );
        _terrains = [.. facts.Terrains];
        _kinds = [.. facts.Kinds];
        _shapes = [.. facts.Shapes];
        _routeKinds = new MapRouteKind[facts.RouteKinds.Length];
        for (var kind = 0; kind < _routeKinds.Length; kind++)
            _routeKinds[kind] = new MapRouteKind(facts.RouteKinds[kind].Name, facts.RouteKinds[kind].Radius);
        Terrains = Array.AsReadOnly(_terrains);
        Kinds = Array.AsReadOnly(_kinds);
        RouteKinds = Array.AsReadOnly(_routeKinds);
    }

    /// <summary>The map's tiles along x: 0 while the game shows no map.</summary>
    public int Width { get; }

    /// <summary>The map's tiles along y: 0 while the game shows no map.</summary>
    public int Height { get; }

    /// <summary>
    /// How many sub-tiles a side a tile is cut into where an object's footprint stands, so that an object can block
    /// part of a tile: the side of the grid a footprint's masks cover (<see cref="Footprint"/>).
    /// </summary>
    /// <remarks>Decision 445.</remarks>
    public int SubTiles { get; }

    /// <summary>
    /// Each terrain's name, by its place, as the data names it (<c>terrains.grass</c>): the number a tile holds in
    /// <see cref="TilesOf"/>'s answer, and in a game's own queries of the map, as the game's map numbers them.
    /// </summary>
    /// <remarks>
    /// In Messy, the data's terrains come first, in the data's order; a map read from a file in a dev build (decision
    /// 487) may hold terrains the data hasn't, after them.
    /// </remarks>
    public IReadOnlyList<string> Terrains { get; }

    /// <summary>
    /// Each kind of object's name, by its place, as the data names it (<c>map_objects.tree</c>,
    /// <c>buildings.warehouse</c>): the number a <see cref="MapPlacement"/> holds, as the game's map numbers them.
    /// </summary>
    /// <remarks>In Messy, the map objects come first, in the data's order, then the buildings, in theirs.</remarks>
    public IReadOnlyList<string> Kinds { get; }

    /// <summary>
    /// Each route kind the map's routes are searched for, a kind of movement and a body's size, by its place: a unit's
    /// <c>Mobile</c> names its own by that place.
    /// </summary>
    /// <remarks>Decision 474.</remarks>
    public IReadOnlyList<MapRouteKind> RouteKinds { get; }

    /// <summary>
    /// The place of the route kind a walker with no body takes: what a view shows with no unit picked; -1 when no unit
    /// walks so.
    /// </summary>
    public int Walker { get; }

    /// <summary>
    /// True when the game refuses every edit of its map: a map read from a file, in a dev build. False while the game
    /// shows no map.
    /// </summary>
    /// <remarks><c>run --map</c>, decision 490.</remarks>
    public bool ReadOnly { get; }

    /// <summary>The collision shapes of a kind of object: what its footprint is cut from.</summary>
    /// <param name="kind">The kind, by its place in <see cref="Kinds"/>.</param>
    /// <returns>Null when the kind has no footprint, or no kind has that place.</returns>
    public Shapes? Shapes(int kind) => (uint)kind < (uint)_shapes.Length ? _shapes[kind] : null;

    /// <summary>
    /// What an object standing on the map blocks where it stands: its kind's shapes moved to its point, as the masks of
    /// the tiles they cut from <see cref="Loum.Values.Footprint.From"/>, a tile of the map. Worked out here, by the
    /// sim's own rule, so it's what the sim blocks. Allocates the footprint it returns.
    /// </summary>
    /// <remarks>Decision 444; <see cref="Footprints.Of(int, Loum.Values.Shapes, ValueTuple{int, int})"/>.</remarks>
    /// <param name="placed">The object, one of <see cref="PlacedOf"/>'s answer or of a change's.</param>
    /// <returns>Null when it cuts no tile, or its kind has no footprint.</returns>
    public Footprint? Footprint(MapPlacement placed) =>
        Shapes(placed.Kind) is { } shapes ? Footprints.Of(SubTiles, shapes, (placed.X, placed.Y)) : null;

    /// <summary>
    /// The place in <see cref="Terrains"/> of the terrain a bake's handle names: <c>map.TerrainOf(Terrains.Grass)</c>,
    /// what a tile of that terrain holds in <see cref="TilesOf"/>'s answer. Name a terrain this way, never by its key,
    /// so that one renamed in the data stops the presenter's build.
    /// </summary>
    /// <remarks>Decision 117.</remarks>
    /// <typeparam name="T">The section the handle is of.</typeparam>
    /// <param name="terrain">The terrain's handle.</param>
    /// <returns>The terrain's place; -1 when the map hasn't that terrain, or there's no map.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="terrain"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The handle is of a section no terrain is of: no terrain's handle.
    /// </exception>
    public int TerrainOf<T>(EntryKey<T> terrain)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(terrain);
        return PlaceOf(_terrains, terrain.ToString(), "terrain", nameof(terrain));
    }

    /// <summary>
    /// The place in <see cref="Kinds"/> of the kind of object a bake's handle names:
    /// <c>map.KindOf(MapObjects.Tree)</c>, what a <see cref="MapPlacement"/> of that kind holds. Name a kind this way,
    /// never by its key, so that one renamed in the data stops the presenter's build.
    /// </summary>
    /// <remarks>Decision 117.</remarks>
    /// <typeparam name="T">The section the handle is of.</typeparam>
    /// <param name="kind">The kind's handle.</param>
    /// <returns>The kind's place; -1 when the map hasn't that kind, or there's no map.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="kind"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The handle is of a section no kind of object is of: no object's handle.
    /// </exception>
    public int KindOf<T>(EntryKey<T> kind)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(kind);
        return PlaceOf(_kinds, kind.ToString(), "kind of object", nameof(kind));
    }

    // The place of the entry named `name`, `section.key`, among `names`; -1 for none. A name of a section none of them is
    // of is a handle of another section's, which the presenter can't have meant: refused, not -1.
    private static int PlaceOf(string[] names, string name, string what, string parameter)
    {
        var place = Array.IndexOf(names, name);
        if (place >= 0 || names.Length == 0)
            return place;
        var section = name.AsSpan(0, name.IndexOf('.', StringComparison.Ordinal) + 1); // its section and the dot
        foreach (var each in names)
        {
            if (each.AsSpan().StartsWith(section, StringComparison.Ordinal))
                return -1;
        }
        throw new ArgumentException($"`{name}` is no {what}'s handle: name one of its section's.", parameter);
    }

    /// <summary>The radius of a route kind's body, in milli-tiles: 0 for a point, and for no route kind.</summary>
    /// <param name="routeKind">The route kind, by its place in <see cref="RouteKinds"/>.</param>
    public int Radius(int routeKind) => (uint)routeKind < (uint)_routeKinds.Length ? _routeKinds[routeKind].Radius : 0;

    /// <summary>
    /// A route kind's name as a designer reads it, <c>walk with large</c>, say; empty for no route kind.
    /// </summary>
    /// <param name="routeKind">The route kind, by its place in <see cref="RouteKinds"/>.</param>
    public string RouteName(int routeKind) =>
        (uint)routeKind < (uint)_routeKinds.Length ? _routeKinds[routeKind].Name : "";
}

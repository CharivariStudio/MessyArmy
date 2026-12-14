using Loum.Core;
using Messy.Game.Commands;
using Messy.Game.Queries;

namespace Messy.Game.Systems;

/// <summary>
/// The map's system (decisions 412 and 507): made with the sim, it generates the map from its own stream, then places
/// the start's mobile units on it, in <see cref="SimId"/> order, from the same stream (Messy's rule). It owns the map and
/// its routes: the routes of each kind of movement, made from the map at setup under the search the sim is run with
/// (decision 433), and every edit of the map, which changes the map, then its routes, in one place
/// (<see cref="Edited"/>), and is listed among the rectangles the tick's edits changed, for the walk to read. It handles
/// <see cref="SetTerrain"/> (decision 432). It saves the map's grid, the map objects placed on it and the buildings
/// standing on it as three tables (decision 449, #280, <see cref="MessyMapSave"/>), so a load makes the map the save
/// holds, read before the system is made, edits in play among it, with no unit yet to place, builds its routes from that
/// map, then writes the save over the rest; a save holding no grid, one of format 4, gets the generator's map from its
/// seed. It answers <see cref="At"/> (#382, decision 517), what stands on a tile, read-only: to find a tile's building it
/// reads, among the entities without <c>mobile</c>'s <see cref="Mobile"/>, their <c>placed</c> <see cref="Position"/>
/// and <c>constructible</c>'s <see cref="Construction"/>. It does nothing in a tick.
/// </summary>
internal sealed class MapSystem : ISystem, ICommandHandler<SetTerrain>, IQueryHandler<At, OnTile>
{
    /// <summary>
    /// About the most bytes of costs an edit hands the routes at once: a rectangle of more goes row band by row
    /// band, each as many whole storage tiles' rows as this holds, one storage tile's at the least, so the scratch
    /// it's written to stays small whatever the rectangle.
    /// </summary>
    internal const int PatchBytes = 1 << 20;

    private readonly CommandRejections _rejections;
    private readonly SpawnSystem _spawning; // which building an entity is, for At
    private readonly StandingSiteQuery _standing; // the buildings standing, for At
    private readonly int _patchBytes; // about what an edit hands the routes at once: `PatchBytes`, but in a test

    [NotSimState(
        "derived from the map, and worked out again when an edit changes it: the tiles a unit spawned in play is placed among"
    )]
    private Position[] _spawnPlaces;

    [NotSimState("derived from the map, as above: whether any kind of movement in use crosses any tile of the map")]
    private bool _walkable;

    [NotSimState("derived from the map, as above: by kind of movement, whether it crosses some tile of the map")]
    private readonly bool[] _crossable;

    [NotSimState(
        "scratch: by kind of movement, whether the edits of tick `_editedOn` opened tiles to it where it crossed none, read on that tick alone"
    )]
    private readonly bool[] _opened;

    [NotSimState("scratch: an edit's costs, read by nothing once it's made")]
    private byte[] _patch = [];

    [NotSimState("scratch: an edit's masks, read by nothing once it's made")]
    private ulong[] _patchMasks = [];

    [NotSimState("scratch: the map objects standing in an edit's band, read by nothing once it's made")]
    private MapObject[] _patchObjects = [];

    [NotSimState(
        "scratch: the rectangles the edits of tick `_editedOn` changed, whose units the walk moves off a tile closed to them, read on that tick alone"
    )]
    private (int X, int Y, int Width, int Height)[] _edited = new (int, int, int, int)[4];

    [NotSimState("scratch: how many rectangles the edits of tick `_editedOn` changed")]
    private int _editedCount;

    [NotSimState("scratch: the tick `_edited` and `_opened` are of, 0 for none: read on that tick alone")]
    private long _editedOn;

    internal MapSystem(
        SystemSetup setup,
        MessyMap map,
        bool saved,
        Search search = Search.Mosaic,
        int patch = PatchBytes
    )
    {
        // Decision 474: a body's radius is grown by the Mosaic alone; JPSW is frozen (decision 433) and keeps none.
        if (search == Search.Jpsw && map.Terrains.Radii().AsValueEnumerable().Any(static each => each > 0))
            throw new InvalidOperationException(JpswRefusal(map.Terrains));
        Map = map;
        _patchBytes = patch;
        setup.ShowMap(map); // decision 506: a presenter's session sees it through its door, never as this object
        if (saved)
            MessyMapSave.Declare(setup, map);
        PlaceStarts(setup, map);
        _rejections = setup.Rejections();
        Searches = setup.PathSearches();
        _spawnPlaces = map.SpawnPlaces();
        // Decisions 425 and 429: one map of routes, a copy of what the map costs each kind of movement; a kind no
        // unit moves by crosses nothing there. With what stands on it (m5b, decision 457): under the Mosaic a tile a
        // footprint stands on is its sub-tiles, under JPSW it's blocked whole (decision 433); the map judges points
        // as its routes do from then on (decision 460), so once the start's units stand on it.
        var kinds = map.Terrains.Kinds;
        if (kinds > 0)
        {
            // #228: each kind of movement's costs once, each route kind naming its own.
            var (movements, firsts) = map.Terrains.RouteMovements();
            Routes = setup.Map(
                map.Size,
                map.Size,
                firsts.Length,
                map.Costs(firsts),
                movements,
                map.Ground(),
                map.Masks(),
                map.MapObjects(),
                search
            );
            map.Route(Routes);
        }
        _walkable = WalkableNow();
        _crossable = new bool[kinds];
        for (var kind = 0; kind < kinds; kind++)
            _crossable[kind] = map.Crossable(kind);
        _opened = new bool[kinds];
        _spawning = setup.SpawnSystem();
        _standing = StandingSiteQuery.Build(setup.World);
        setup.Handle<SetTerrain>(this);
        setup.Answer<At, OnTile>(this);
    }

    /// <summary>The map, which a presenter's session sees through its door (decision 506).</summary>
    [NotSimState(
        "the map, which a save holds through the tables this system declares (decision 449): a load makes it from them before the system is made"
    )]
    internal MessyMap Map { get; }

    /// <summary>
    /// The routes of each kind of movement (decisions 425, 429 and 433), a copy of what the map costs each, edited with
    /// it: what the walk searches and asks its line tests of. None when the data has no kind of movement.
    /// </summary>
    [NotSimState(
        "the routes of each kind of movement, derived from the map: made from it at setup and edited with it (Edited), a load building them again from the map it has; none when the data has no kind"
    )]
    internal Map? Routes { get; }

    /// <summary>
    /// The sim's path searches (decision 415), among which an edit of the routes takes its turn (decision 450): the
    /// walk asks its ways on of them, and takes the answers.
    /// </summary>
    internal PathSearches Searches { get; }

    /// <summary>Whether any kind of movement in use crosses any tile of the map, as it now is.</summary>
    internal bool Walkable => _walkable;

    /// <summary>Where a mobile unit spawned in play is placed among (#108, <see cref="MessyMap.SpawnPlaces"/>), as the map now is.</summary>
    internal ReadOnlySpan<Position> SpawnPlaces => _spawnPlaces;

    // The start's mobile units placed on the map, in `SimId` order, from the system's stream (decision 412): none on a
    // load, whose units come from the save.
    private static void PlaceStarts(SystemSetup setup, MessyMap map)
    {
        using var walkers = WalkerQuery.Build(setup.World);
        var count = 0;
        foreach (var chunk in walkers.Chunks)
            count += chunk.Count;
        if (count == 0)
            return; // a load's: its units come from the save
        var ids = new long[count];
        var at = 0;
        foreach (var chunk in walkers.Chunks)
        {
            foreach (var id in chunk.SimId)
                ids[at++] = id.Value;
        }
        Array.Sort(ids);
        var starts = map.Starts(count, setup.Random); // drawn once, outside any loop over rows
        foreach (var chunk in walkers.Chunks)
        {
            var units = chunk.SimId;
            var positions = chunk.Position;
            var walks = chunk.Walk;
            for (var row = 0; row < units.Length; row++)
            {
                var start = starts[Array.BinarySearch(ids, units[row].Value)];
                positions[row] = start;
                walks[row] = MovementSystem.Standing(start);
            }
        }
    }

    /// <summary>
    /// Why a sim whose units have bodies with a radius can't be walked under <c>--search jpsw</c> (decision 474): the
    /// route kinds with one, by name and radius in tiles.
    /// </summary>
    internal static string JpswRefusal(MessyTerrains terrains)
    {
        var bodies = new List<string>();
        for (var kind = 0; kind < terrains.Kinds; kind++)
        {
            if (terrains.Radius(kind) > 0)
                bodies.Add($"`{terrains.Name(kind)}` ({MessyTerrains.Tiles(terrains.Radius(kind))} tile)");
        }
        return $"Units move with bodies under `--search jpsw`: {bodies.AsValueEnumerable().JoinToString(", ")}. JPSW is frozen (decision 433) and keeps no body's radius (decision 474): run under the Mosaic, `--search mosaic`, or give these units no body.";
    }

    // Whether any route kind crosses any tile of the map, as it now is.
    private bool WalkableNow()
    {
        var walkable = false;
        for (var kind = 0; kind < Map.Terrains.Kinds; kind++)
            walkable |= Map.Crossable(kind);
        return walkable;
    }

    /// <summary>
    /// The rectangles, in tiles, that the edits of <paramref name="tick"/> changed, in the order they ran: none when
    /// none changed the map on that tick. Read on that tick alone.
    /// </summary>
    internal ReadOnlySpan<(int X, int Y, int Width, int Height)> EditedOn(in Tick tick) =>
        _editedOn == tick.Number ? _edited.AsSpan(0, _editedCount) : [];

    /// <summary>
    /// By kind of movement, whether the edits of <paramref name="tick"/> gave it tiles to cross where it crossed none
    /// (#150): none when no edit changed the map on that tick. Read on that tick alone.
    /// </summary>
    internal ReadOnlySpan<bool> OpenedOn(in Tick tick) => _editedOn == tick.Number ? _opened : [];

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<SetTerrain> command)
    {
        var edit = command.Value;
        if (Map.ReadOnly)
        {
            _rejections.Reject(command.Stamp, (int)TerrainRefusal.ReadOnlyMap); // decision 490
            return;
        }
        if (!Map.Holds(edit.X, edit.Y, edit.Width, edit.Height))
        {
            _rejections.Reject(command.Stamp, (int)TerrainRefusal.OffMap);
            return;
        }
        var terrain = Map.Terrains.Place(edit.Terrain);
        if (terrain < 0)
        {
            _rejections.Reject(command.Stamp, (int)TerrainRefusal.NoSuchTerrain);
            return;
        }
        if (Map.Set(edit.X, edit.Y, edit.Width, edit.Height, (byte)terrain))
            Edited(tick, edit.X, edit.Y, edit.Width, edit.Height); // else the terrain its tiles have already
    }

    /// <summary>
    /// What follows every edit of the map (decision 507), made on <paramref name="tick"/> by a command's handler: the
    /// map's tiles, or what stands on them, in the rectangle from (<paramref name="left"/>, <paramref name="top"/>),
    /// whole on the map, just changed. The routes are edited over it as the map now is (decision 432), in their turn
    /// among the searches (decision 450); the rectangle is listed among the tick's for the walk, which moves the units
    /// on it off a tile closed to them and has the walkers it cuts ask their way again (decisions 440 and 442); and
    /// which kinds of movement cross the map, and the spawn places, are worked out again. A terrain's edit
    /// (<see cref="SetTerrain"/>) calls it; <see cref="ConstructionSystem"/> does, after adding an object to the map, and later
    /// removing one, over its bounds (decisions 498 and 507).
    /// </summary>
    /// <remarks>
    /// Called from a command's handler, which runs before every system: the walk reads the tick's rectangles in its
    /// pass, on that tick alone, so an edit made after the walk ran would never be seen by it.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The rectangle isn't whole on the map.</exception>
    [ChangesSim]
    internal void Edited(in Tick tick, int left, int top, int width, int height)
    {
        if (!Map.Holds(left, top, width, height))
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "An edit of the map takes a rectangle whole on it: clip an object's bounds to the map first."
            );
        }
        if (Routes is { } routes)
            Edit(routes, left, top, width, height);
        if (_editedOn != tick.Number)
        {
            // The tick's first edit: an earlier tick's rectangles and opened kinds, read on their own tick, let go.
            _editedOn = tick.Number;
            _editedCount = 0;
            Array.Clear(_opened);
        }
        // Decision 442: its units looked at in the walk's pass, once every command of the tick ran.
        if (_editedCount == _edited.Length)
            Array.Resize(ref _edited, _edited.Length * 2); // grown once, as a tick's orders are
        _edited[_editedCount++] = (left, top, width, height);
        _walkable = WalkableNow();
        // #150: a kind that crossed no tile and now crosses some has its stranded units looked at, wherever they stand.
        for (var kind = 0; kind < _crossable.Length; kind++)
        {
            var crossable = Map.Crossable(kind);
            _opened[kind] |= crossable && !_crossable[kind];
            _crossable[kind] = crossable;
        }
        // `_spawnPlaces` are still those from before the edit: only this changes them.
        if (Map.SpawnPlacesChanged(_spawnPlaces, left, top, width, height))
            _spawnPlaces = Map.SpawnPlaces();
    }

    // The routes edited as the map's tiles were (decision 432): what crossing each tile of the rectangle now costs
    // each kind, a kind's rectangle after another's, its terrain's whatever its mask, 0 for a kind no unit moves by,
    // as `MessyMap.Costs` gives the whole map's, with each band's masks and objects as they stand, which a terrain
    // edit leaves as they were (decision 457: the routes take a band's whole, or they'd lose them); handed over row
    // band by row band, each about `PatchBytes`. A band ends on a row where storage tiles do
    // (`Map.StorageSide`), so each storage tile the rectangle covers is rebuilt once, never once for every band
    // crossing it; each band is still an edit of its own, a whole pass under the Mosaic and a grid made anew under
    // JPSW, which a rectangle of a few million tiles pays a few times. In its turn among the searches, all the bands
    // one edit (PathSearches.Editing): no search runs from before the first band to after the last, so none sees the
    // rectangle half edited, and what was asked before it is asked again once, of the map as edited (decision 450).
    private void Edit(Map routes, int left, int first, int width, int height)
    {
        const long Side = Loum.Core.Map.StorageSide;
        var row = (long)width * routes.Kinds; // bytes a row: 524,288 at the most, a map's side by its kinds
        var band = Math.Max(Side, _patchBytes / row / Side * Side);
        var most = Math.Min(band, height) * row;
        if (_patch.Length < most)
            _patch = new byte[most]; // grown once to the largest band, as a tick's orders are
        long bottom = (long)first + height;
        using var editing = Searches.Editing(routes);
        for (long top = first; top < bottom; )
        {
            var end = Math.Min(bottom, (top / Side * Side) + band);
            var tiles = (end - top) * width;
            var patch = _patch.AsSpan(0, (int)(tiles * routes.Kinds));
            patch.Clear();
            for (var kind = 0; kind < routes.Kinds; kind++)
            {
                var costs = patch.Slice((int)(kind * tiles), (int)tiles);
                Map.CostsInto(kind, left, (int)top, width, (int)(end - top), costs);
            }
            var rows = (int)(end - top);
            if (_patchMasks.Length < tiles)
                _patchMasks = new ulong[tiles]; // grown once to the largest band, as the costs' scratch is
            var masks = Map.MasksInto(left, (int)top, width, rows, _patchMasks.AsSpan(0, (int)tiles))
                ? _patchMasks.AsSpan(0, (int)tiles)
                : [];
            var objects = Map.ObjectsIn(left, (int)top, width, rows, ref _patchObjects);
            editing.Edit(left, (int)top, width, rows, patch, masks, _patchObjects.AsSpan(0, objects));
            top = end;
        }
    }

    /// <summary>
    /// What stands on the tile <paramref name="query"/> names (#382, decision 517), from the map as the last tick left
    /// it: its terrain, the first tree or boulder in the map's order whose shapes cut it, and the building whose
    /// footprint cuts it, found among the standing entities at its point and of its key, as
    /// <see cref="ConstructionSystem"/> finds the one a removal names, a site when it holds its construction. Nothing for
    /// a tile off the map.
    /// </summary>
    public void Answer(in At query, Answer<OnTile> answer)
    {
        var (x, y) = (query.X, query.Y);
        if (!Map.Holds(x, y, 1, 1))
            return;
        var (kind, standsAt) = Map.Covering(x, y, building: false) is { } placed
            ? (placed.Entry, placed.At)
            : (-1, default(Position));
        var (building, site) = (default(SimId), false);
        if (Map.Covering(x, y, building: true) is { } covering)
        {
            var number = Map.Objects.BuildingNumber(covering.Entry);
            foreach (var standing in _standing)
            {
                // Two buildings may share a point, one on the other's free centre tile (decision 500), never of one key.
                if (standing.Position == covering.At && NumberOf(standing.SimId) == number)
                {
                    (building, site) = (standing.SimId, standing.HasConstruction);
                    break;
                }
            }
        }
        answer.Add(new OnTile(Map.At(x, y), kind, standsAt, building, site));
    }

    // The number of the building the entity `id` was spawned from; -1 when it's no building's.
    private int NumberOf(SimId id) =>
        _spawning.EntryOf<BuildingEntry>(id) is { } entry ? Map.Objects.Buildings.Index.NumberOf(entry.AsRef) : -1;

    /// <inheritdoc/>
    public void Run(in Tick tick) { }
}

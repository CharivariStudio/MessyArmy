using Godot;
using Loum;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Content;

namespace Messy.Presenter;

/// <summary>
/// Messy's map (#104, #116): an isometric <c>TileMapLayer</c> whose cell <c>(x, y)</c> is the sim's tile <c>(x, y)</c>,
/// each its terrain's tile, drawn from the answer to <c>TilesOf</c> (decision 517, amended), asked as it starts and
/// again when the snapshot's map changes say an edit changed the map (decision 432), each cell whose terrain isn't the
/// one drawn drawn again; until an answer comes, what was drawn stays. Its <see cref="TileSet"/>
/// (<c>Art/Tiles/Terrain.tres</c>) sets the tile size, the one place it's set, and the map's <see cref="Projection"/>
/// takes it: the one conversion between the sim and the screen, which every view uses. Terrain visuals belong to that
/// resource, never to the game data (decision 425). A restart's new game (#403) brings new facts: its cells laid
/// anew.
/// </summary>
public sealed partial class MapView : TileMapLayer
{
    // The TileSet's atlas sources, as Terrain.tres numbers them.
    private const int GrassSheet = 0; // Art/Tiles/GrassTileset.webp: the user's grass, 6 × 9 tiles for autotiling
    private const int DirtSheet = 1; // Art/Tiles/DirtTileset.webp: the same at twice the size, imported at half
    private const int FlatTiles = 2; // Art/Tiles/FlatTiles.png: flat diamonds standing in for art not made yet

    private MessySimHost? _host;
    private Isometric? _projection;
    private (int Source, Vector2I Tile)[] _tiles = []; // each terrain's tile, by its place
    private byte[] _drawn = []; // each cell's terrain as drawn, row by row
    private bool _laid; // whether every cell was drawn once
    private long _edits = -1; // the map's changes when the tiles were last asked: -1 asks at once
    private QueryHandle<byte> _asked; // the last ask, while its answer is still to be taken: default for none
    private MapFacts? _facts; // the facts its tiles were read from: a restart's new game has others (#403)

    /// <summary>The host whose map it draws.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The 2:1 isometric projection of the map's tiles, as wide as its tile set's: from <c>_Ready</c> on.</summary>
    public Isometric Projection =>
        _projection
        ?? throw new InvalidOperationException("The projection comes with the map's tile set: read it from _Ready on.");

    /// <summary>
    /// The map's tiles a side, Messy's map being square; 0 while there's none to draw: its sim or its tile set failed,
    /// saying so.
    /// </summary>
    public int Size => _projection is not null && _host is { Running: true } ? _host.Map.Width : 0;

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        if (Laid(TileSet) is { } error)
        {
            GD.PushError(error);
            GetTree().Quit(1);
            return;
        }
        _projection = new Isometric(TileSet.TileSize.X);
        if (!_host.Running)
            return; // it failed to start, and says so
        // Godot's diamond layout puts cell (0, 0)'s centre half a tile right of the projection's: moved onto it, every
        // cell is on its tile, the smoke run checking a few.
        Position = _projection.TileCentre(0, 0).ToVector2() - MapToLocal(Vector2I.Zero);
        TextureFilter = TextureFilterEnum.LinearWithMipmaps; // the whole map in view draws its tiles a tenth of their size
        Read(_host.Map);
        _Process(0); // the tiles asked at once, drawn now when the answer comes in the same frame
    }

    // The map's facts read: each terrain's tile, and every cell to draw again from the next answer. A restart's new map
    // (#403) has its own, its cells laid anew, those past it cleared.
    private void Read(MapFacts map)
    {
        if (_facts is not null)
            Clear();
        _facts = map;
        _tiles = TerrainTiles(map);
        _drawn = new byte[map.Width * map.Height];
        (_laid, _edits, _asked) = (false, -1, default);
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        using var zone = FrameProfile.Zone(this);
        if (_projection is null || _host is not { Running: true })
            return;
        // Decisions 432 and 517: the answer the step gave first, then asked again when the frame's ticks changed the
        // map, changes it didn't see (a step run at once) moving the count as much; then the answer given at once. A
        // restart's new game (#403) has new facts: its tiles read and every cell asked again.
        if (!ReferenceEquals(_host.Map, _facts))
            Read(_host.Map);
        Take();
        if (AskAgain(_host.Session.Snapshot.Map, ref _edits, objects: false))
            _asked = _host.Session.TilesOf();
        Take();
    }

    /// <summary>
    /// Whether a view of the map that last asked when the map had taken <paramref name="asked"/> changes asks again:
    /// when the frame's changes hold one of the kind it draws, a terrain's or an object's, or when it can't tell, at
    /// first (-1) or after changes it never saw (a step run outside the frame). <paramref name="asked"/> becomes the
    /// map's count. Allocates nothing: a building placed doesn't have the whole grid copied, nor a terrain painted
    /// every object.
    /// </summary>
    internal static bool AskAgain(SnapshotMap map, ref long asked, bool objects)
    {
        if (map.Edits == asked)
            return false;
        var again = asked < 0 || map.Edits != asked + map.Changes.Length;
        foreach (var change in map.Changes)
            again |= (change.Kind != MapChangeKind.Terrain) == objects;
        asked = map.Edits;
        return again;
    }

    // The tiles kept once their answer has come, each cell whose terrain isn't the one drawn drawn again; asked again
    // when a step outside the frame let the ask go unread.
    private void Take()
    {
        if (_asked == default || _asked.Waiting)
            return;
        if (!_asked.Ready)
        {
            _asked = _host!.Session.TilesOf(); // !: asked once running
            if (!_asked.Ready)
                return;
        }
        _ = _asked.TryGet(out var tiles); // ready: it has its answer
        _asked = default;
        if (tiles.Length != _drawn.Length)
            return; // no map: nothing to draw
        Lay(tiles.Items, all: !_laid);
        _laid = true;
    }

    /// <summary>True while it waits for the answer to its ask: what the smoke run waits on.</summary>
    internal bool Asking => _asked != default;

    /// <summary>
    /// The first cell whose tile isn't its terrain's in <paramref name="tiles"/>, a <c>TilesOf</c> answer; null when
    /// every cell shows its own: for the smoke run, which sees no screen.
    /// </summary>
    internal (int X, int Y)? Unlike(ReadOnlySpan<byte> tiles)
    {
        var width = Size;
        if (width == 0 || tiles.Length != width * width)
            return (0, 0);
        for (var at = 0; at < tiles.Length; at++)
        {
            if (!Shows(at % width, at / width, tiles[at]))
                return (at % width, at / width);
        }
        return null;
    }

    /// <summary>
    /// True when cell <c>(x, y)</c> shows the tile of the terrain at place <paramref name="terrain"/>: for the smoke run,
    /// which sees no screen, and compares it with the sim's own map.
    /// </summary>
    internal bool Shows(int x, int y, int terrain)
    {
        if (x < 0 || y < 0 || x >= Size || y >= Size || (uint)terrain >= _tiles.Length)
            return false; // off the map, or none drawn: its sim or its tile set failed
        var (source, tile) = _tiles[terrain];
        var cell = new Vector2I(x, y);
        return GetCellSourceId(cell) == source && GetCellAtlasCoords(cell) == tile;
    }

    // The map's cells given their terrain's tile, `terrains` row by row: every one, or those whose terrain isn't the one
    // drawn. A terrain the facts don't name, which no map gives, is left as drawn.
    private void Lay(ReadOnlySpan<byte> terrains, bool all)
    {
        var width = _host!.Map.Width; // !: laid once running
        for (var at = 0; at < terrains.Length; at++)
        {
            var terrain = terrains[at];
            if ((!all && _drawn[at] == terrain) || terrain >= _tiles.Length)
                continue;
            var (source, tile) = _tiles[terrain];
            SetCell(new Vector2I(at % width, at / width), source, tile);
            _drawn[at] = terrain;
        }
    }

    // Whether the tile set is laid out as the projection: isometric, its cells diamonds matching the sim's grid one for
    // one (Godot's "stacked" layouts shift every other row), 2:1 with a whole half-height. Null when it is.
    private static string? Laid(TileSet? tileSet) =>
        tileSet switch
        {
            null => "The Map node has no TileSet: give it Messy/Presenter/Art/Tiles/Terrain.tres.",
            {
                TileShape: TileSet.TileShapeEnum.Isometric,
                TileLayout: TileSet.TileLayoutEnum.DiamondDown,
                TileSize: { X: > 0 } size
            } when size.X % 2 == 0 && size.Y * 2 == size.X => null,
            _ => $"The map's TileSet is {tileSet.TileShape}, {tileSet.TileLayout}, {tileSet.TileSize}: make it "
                + "Isometric, Diamond Down, its tiles twice as wide as tall, their width even.",
        };

    // Each terrain's tile, by its place on the map: the one table from a terrain's key to its look, an atlas source of
    // the TileSet and the tile's atlas coordinates in it. Grass and dirt take their sheet's first tile, the plain one;
    // the edges and corners around it are for autotiling, later, placed by measure (the sheets aren't an exact grid).
    // Water and rock are flat blue and grey until their art comes; a terrain the table doesn't know yet is magenta, so
    // it shows. Each terrain is named by its handle, so one renamed in the data stops this build.
    private static (int Source, Vector2I Tile)[] TerrainTiles(MapFacts map)
    {
        var tiles = new (int Source, Vector2I Tile)[map.Terrains.Count];
        Array.Fill(tiles, (FlatTiles, new Vector2I(2, 0)));
        void Put(int place, int source, Vector2I tile)
        {
            if (place >= 0)
                tiles[place] = (source, tile);
        }
        Put(map.TerrainOf(Terrains.Grass), GrassSheet, new Vector2I(0, 0));
        Put(map.TerrainOf(Terrains.Dirt), DirtSheet, new Vector2I(0, 0));
        Put(map.TerrainOf(Terrains.Water), FlatTiles, new Vector2I(0, 0));
        Put(map.TerrainOf(Terrains.Rock), FlatTiles, new Vector2I(1, 0));
        return tiles;
    }
}

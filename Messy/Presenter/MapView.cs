using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Content;

namespace Messy.Presenter;

/// <summary>
/// Messy's map (#104, #116): an isometric <c>TileMapLayer</c> whose cell <c>(x, y)</c> is the sim's tile <c>(x, y)</c>,
/// each its terrain's tile, drawn from the session's copy of the map (decision 506), and again where an edit changed it
/// (decision 432): each rectangle a snapshot's changes give a terrain, after the frame's steps; every cell whose terrain
/// isn't the one drawn when the map took changes the frame didn't see (two snapshots built before it, a step run at
/// once). Its <see cref="TileSet"/> (<c>Art/Tiles/Terrain.tres</c>) sets the tile size, the one place it's set, and the
/// map's <see cref="Projection"/> takes it: the one conversion between the sim and the screen, which every view uses.
/// Terrain visuals belong to that resource, never to the game data (decision 425).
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
    private long _edits; // the map's edits when it was last drawn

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
        var map = _host.Map;
        _tiles = TerrainTiles(map);
        _drawn = new byte[map.Tiles.Length];
        Lay(map, 0, 0, map.Width, map.Height, all: true);
        _edits = map.Edits;
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (_projection is null || _host is not { Running: true } || _host.Map.Edits == _edits)
            return; // a look at one number while nothing changed
        // Decision 432: the rectangles edited in the frame's ticks, drawn again. Changes it didn't see, a snapshot's
        // before the frame's, leave its count short of the map's: every cell is looked at.
        var map = _host.Map;
        var changes = _host.Session.Snapshot.Map.Changes;
        if (_edits + changes.Length != map.Edits)
        {
            Lay(map, 0, 0, map.Width, map.Height, all: false);
        }
        else
        {
            foreach (var change in changes)
            {
                if (change.Kind == MapChangeKind.Terrain)
                    Lay(map, change.X, change.Y, change.Width, change.Height, all: false);
            }
        }
        _edits = map.Edits;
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

    // The cells of a rectangle of the map given their terrain's tile: every one, or those whose terrain isn't the one
    // drawn.
    private void Lay(ClientMap map, int left, int top, int width, int height, bool all)
    {
        var terrains = map.Tiles;
        for (var y = top; y < top + height; y++)
        {
            for (var x = left; x < left + width; x++)
            {
                var terrain = terrains[(y * map.Width) + x];
                if (!all && _drawn[(y * map.Width) + x] == terrain)
                    continue;
                var (source, tile) = _tiles[terrain];
                SetCell(new Vector2I(x, y), source, tile);
                _drawn[(y * map.Width) + x] = terrain;
            }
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
    private static (int Source, Vector2I Tile)[] TerrainTiles(ClientMap map)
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

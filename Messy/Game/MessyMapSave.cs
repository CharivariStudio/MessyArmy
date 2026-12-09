using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>A tile of the map as a save holds it (decision 449): its terrain, by key.</summary>
/// <param name="Terrain">Its terrain.</param>
[SavedTable]
internal record struct TerrainTile(Ref<TerrainEntry> Terrain);

/// <summary>A map object placed on the map as a save holds it (decisions 444 and 449): where it stands, and which, by key.</summary>
/// <param name="At">Where it stands, in milli-tiles.</param>
/// <param name="Object">The map object.</param>
[SavedTable]
internal record struct PlacedTile(Position At, Ref<MapObjectEntry> Object);

/// <summary>
/// Why the map's system refuses a save (decision 449, <see cref="SystemSetup.RefuseLoad"/>): a load's
/// <see cref="SimLoad.Field"/> says it by name, for a presenter to translate.
/// </summary>
public enum MapRefusal
{
    /// <summary>The grid isn't a square of its side, or its side is more than <see cref="MessyMap.MaxDataSize"/>.</summary>
    GridShape = 1,

    /// <summary>A map object stands off the map.</summary>
    ObjectOffMap,
}

/// <summary>
/// The map as a save holds it (decision 449): the grid, each tile's terrain by key, a line a row, and the map objects
/// placed on it, each where it stands and which by key; what a footprint blocks is no state, its masks made again from
/// the loaded data's shapes. Declared by the map's system, read back before it's made.
/// </summary>
internal static class MessyMapSave
{
    /// <summary>The grid's row as a save names it: what a load's note of a terrain gone names its table by.</summary>
    internal const string GridRow = "Messy::Game::TerrainTile";

    /// <summary>The placed map objects' row as a save names it.</summary>
    internal const string PlacedRow = "Messy::Game::PlacedTile";

    /// <summary>
    /// Declares <paramref name="map"/>'s tables, so a save holds its grid and its map objects: the data's map's, its
    /// terrains and objects the data's, a test's own table having no key to save them by.
    /// </summary>
    public static void Declare(SystemSetup setup, MessyMap map)
    {
        if (!map.Terrains.FromData || !map.Objects.FromData)
            return;
        setup.Table(new Grid(map));
        setup.Table(new Placed(map));
    }

    /// <summary>
    /// The map the save being loaded holds (decision 449): its grid and its map objects, the masks made from
    /// <paramref name="objects"/>' shapes, as the data has them now. Null when the sim isn't being loaded, or the save
    /// holds no grid (one from before decision 449, format 4), the map then coming from the seed as a new sim's. A tile
    /// whose terrain is gone from the data, which a dev load alone gives, is the terrain at place 0, the first by key
    /// (decision 70); a map object gone is dropped. A grid that isn't a square, or wider than the data's map may be, or an object off the map,
    /// refuses the save (<see cref="MapRefusal"/>).
    /// </summary>
    public static MessyMap? Loaded(SystemSetup setup, MessyTerrains terrains, MessyObjects objects)
    {
        if (setup.Loaded<TerrainTile>() is not { } grid)
            return null;
        var size = grid.Width;
        var rows = grid.Rows;
        if (size > MessyMap.MaxDataSize || rows.Length != (long)size * size)
            setup.RefuseLoad(nameof(MapRefusal.GridShape));
        var tiles = new byte[rows.Length];
        for (var i = 0; i < tiles.Length; i++)
            tiles[i] = (byte)Math.Max(0, terrains.Place(rows[i].Terrain)); // none: place 0, the first by key (decision 449)
        var placed = new List<PlacedObject>();
        if (setup.Loaded<PlacedTile>() is { } held)
        {
            foreach (var row in held.Rows)
            {
                var entry = objects.Place(row.Object);
                if (entry < 0)
                    continue; // gone from the data, a dev load's: dropped (decision 449)
                var (x, y) = (row.At.X, row.At.Y);
                if (x < 0 || y < 0 || x >= size * MessyMap.TileSize || y >= size * MessyMap.TileSize)
                    setup.RefuseLoad(nameof(MapRefusal.ObjectOffMap));
                placed.Add(new PlacedObject(row.At, entry));
            }
        }
        return new MessyMap(terrains, size, tiles, objects, [.. placed]);
    }

    // The grid, row by row: tile (x, y) at y × side + x, its terrain by key.
    private sealed class Grid(MessyMap map) : ISavedTable<TerrainTile>
    {
        public int Width => map.Size;

        public int Count => map.Tiles.Length;

        public void Write(Span<TerrainTile> rows)
        {
            var tiles = map.Tiles;
            for (var i = 0; i < tiles.Length; i++)
                rows[i] = new TerrainTile(map.Terrains.RefOf(tiles[i]));
        }
    }

    // The map objects in the map's order, row by row of milli-tiles, then by object. A building placed in play (#280)
    // is no map object: it's left out, its map object to be saved with its building by #280's save, to come. Its entity
    // is saved already, by its template's table, as a unit is. Until then a strict load of a save taken after a
    // placement is refused, the routes' tables (decision 428) built from the map without its object; and a dev load or a
    // hot reload (decision 422) keeps the building's entity, standing at its point, but not its object on the map:
    // nothing blocks its tiles, the tables' mismatch a warning.
    private sealed class Placed(MessyMap map) : ISavedTable<PlacedTile>
    {
        public int Width => 1;

        public int Count
        {
            get
            {
                var count = 0;
                foreach (var each in map.Placed)
                {
                    if (!map.Objects.IsBuilding(each.Entry))
                        count++;
                }
                return count;
            }
        }

        public void Write(Span<PlacedTile> rows)
        {
            var row = 0;
            foreach (var each in map.Placed)
            {
                if (!map.Objects.IsBuilding(each.Entry))
                    rows[row++] = new PlacedTile(each.At, map.Objects.RefOf(each.Entry));
            }
        }
    }
}

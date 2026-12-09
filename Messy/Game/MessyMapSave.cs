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

/// <summary>A building placed on the map as a save holds it (#280): where it stands, and which, by key.</summary>
/// <param name="At">Where it stands, its centre tile's centre, in milli-tiles.</param>
/// <param name="Building">The building.</param>
[SavedTable]
internal record struct BuildingTile(Position At, Ref<BuildingEntry> Building);

/// <summary>
/// Why the map's system refuses a save (decision 449, <see cref="SystemSetup.RefuseLoad"/>): a load's
/// <see cref="SimLoad.Field"/> says it by name, for a presenter to translate.
/// </summary>
public enum MapRefusal
{
    /// <summary>The grid isn't a square of its side, or its side is more than <see cref="MessyMap.MaxDataSize"/>.</summary>
    GridShape = 1,

    /// <summary>A map object, or a building placed in play (#280), stands off the map.</summary>
    ObjectOffMap,
}

/// <summary>
/// The map as a save holds it (decision 449): the grid, each tile's terrain by key, a line a row, the map objects
/// placed on it and the buildings placed in play (#280), each where it stands and which by key; what a footprint blocks
/// is no state, its masks made again from the loaded data's shapes. Declared by the map's system, read back before
/// it's made.
/// </summary>
internal static class MessyMapSave
{
    /// <summary>The grid's row as a save names it: what a load's note of a terrain gone names its table by.</summary>
    internal const string GridRow = "Messy::Game::TerrainTile";

    /// <summary>The placed map objects' row as a save names it.</summary>
    internal const string PlacedRow = "Messy::Game::PlacedTile";

    /// <summary>The placed buildings' row as a save names it (#280).</summary>
    internal const string BuildingRow = "Messy::Game::BuildingTile";

    /// <summary>
    /// Declares <paramref name="map"/>'s tables, so a save holds its grid, its map objects and its buildings: the data's
    /// map's, its terrains, objects and buildings the data's, a test's own table having no key to save them by.
    /// </summary>
    public static void Declare(SystemSetup setup, MessyMap map)
    {
        if (!map.Terrains.FromData || !map.Objects.FromData || !map.Objects.Buildings.Index.FromData)
            return;
        setup.Table(new Grid(map));
        setup.Table(new Placed(map));
        setup.Table(new PlacedBuildings(map));
    }

    /// <summary>
    /// The map the save being loaded holds (decision 449): its grid, its map objects and its buildings (#280), the
    /// masks made from <paramref name="objects"/>' shapes, as the data has them now. Null when the sim isn't being
    /// loaded, or the save holds no grid (one from before decision 449, format 4), the map then coming from the seed as a
    /// new sim's. A tile whose terrain is gone from the data, which a dev load alone gives, is the terrain at place 0,
    /// the first by key (decision 70); a map object or a building gone is dropped, a building's entity with its
    /// template. A grid that isn't a square, or wider than the data's map may be, or an object or a building off the
    /// map, refuses the save (<see cref="MapRefusal"/>).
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
                if (OffMap(row.At, size))
                    setup.RefuseLoad(nameof(MapRefusal.ObjectOffMap));
                placed.Add(new PlacedObject(row.At, entry));
            }
        }
        // The buildings placed in play (#280), among the placed, so the map's masks and the routes made from it hold
        // them as the saved map's did: its tables' hash (decision 428) checked against it. None in a save from before.
        if (setup.Loaded<BuildingTile>() is { } built)
        {
            foreach (var row in built.Rows)
            {
                var number = objects.Buildings.Index.NumberOf(row.Building);
                if (number < 0)
                    continue; // gone from the data, a dev load's: dropped, as its entity is with its template
                if (OffMap(row.At, size))
                    setup.RefuseLoad(nameof(MapRefusal.ObjectOffMap));
                placed.Add(new PlacedObject(row.At, objects.BuildingKind(number)));
            }
        }
        return new MessyMap(terrains, size, tiles, objects, [.. placed]);
    }

    // True when `at`, in milli-tiles, lies off a map of `size` tiles a side.
    private static bool OffMap(Position at, int size) =>
        at.X < 0 || at.Y < 0 || at.X >= size * MessyMap.TileSize || at.Y >= size * MessyMap.TileSize;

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
    // is no map object: it's in its own table, `PlacedBuildings`.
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

    // The buildings placed in play (#280), in the map's order, each where it stands and which by key: its map object,
    // which a load puts back on the map before its routes are made. Its entity is saved by its template's table, as a
    // unit is.
    private sealed class PlacedBuildings(MessyMap map) : ISavedTable<BuildingTile>
    {
        public int Width => 1;

        public int Count
        {
            get
            {
                var count = 0;
                foreach (var each in map.Placed)
                {
                    if (map.Objects.IsBuilding(each.Entry))
                        count++;
                }
                return count;
            }
        }

        public void Write(Span<BuildingTile> rows)
        {
            var row = 0;
            var index = map.Objects.Buildings.Index;
            foreach (var each in map.Placed)
            {
                if (map.Objects.IsBuilding(each.Entry))
                    rows[row++] = new BuildingTile(each.At, index.RefOf(map.Objects.BuildingNumber(each.Entry)));
            }
        }
    }
}

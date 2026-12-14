using Loum.Authoring;
using Loum.Core;
using Loum.Values;

namespace Messy.Game;

/// <summary>
/// A map read from a file in the Mosaic library's test format (decisions 487 to 490; #135, m5e), what
/// <c>mosaic-maps</c> writes and the lab's maps are converted to, played in place of the seed's generator, read-only:
/// so the lab's maps are measured in the game. Its terrains are the file's costs (decision 487), its kinds of movement
/// and route kinds the data's (decision 488), its objects the data's map objects by place with the file's shapes, and
/// its masks Messy's own from those shapes, the file's having to match them (decision 489).
/// </summary>
public static class MessyMapFile
{
    /// <summary>
    /// The map the file at <paramref name="path"/> holds, for the units of <paramref name="data"/> to walk: as
    /// <see cref="Of"/> makes it from what <see cref="MosaicMapFile.Read"/> reads.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="MapFileException">The file isn't a map of the format, or not one this data can play: its line and why.</exception>
    /// <exception cref="IOException">The file can't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file can't be read.</exception>
    /// <exception cref="InvalidOperationException">The data has no terrain, or its map cuts tiles into sub-tiles it can't: its <c>check</c> says so first.</exception>
    public static MessyMap Read(GameData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(path);
        using var reader = new StreamReader(path);
        return Of(data, MosaicMapFile.Read(reader));
    }

    /// <summary>
    /// The map <paramref name="file"/> holds, for the units of <paramref name="data"/> to walk (decisions 487 to 490): a
    /// square of at most <see cref="MessyMap.MaxDataSize"/> tiles a side; the file's movement <c>m</c> the data's kind
    /// of movement at place <c>m</c>, the file having at least as many, its others and its bodies unused; each set of
    /// costs the data's terrain of those costs, else one made up after the data's (<see cref="MessyTerrains.OfCosts"/>);
    /// object kind <c>k</c> the data's map object at place
    /// <c>k</c>, with the file's shapes and none past them; each placed object where the file says; and every tile's mask
    /// what those shapes give there, as <see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/> makes it, which
    /// the file's masks must be. <see cref="MessyMap.ReadOnly"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="MapFileException">The map isn't one this data can play: its line and why.</exception>
    /// <exception cref="InvalidOperationException">As <see cref="Read"/>.</exception>
    public static MessyMap Of(GameData data, MosaicMapText file)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(file);
        var lines = file.Lines;
        if (file.Width != file.Height)
        {
            throw new MapFileException(
                lines.Size,
                $"a map of {file.Width} by {file.Height} tiles: Messy's map is square (decision 490)"
            );
        }
        var size = file.Width;
        if (size > MessyMap.MaxDataSize)
        {
            throw new MapFileException(
                lines.Size,
                $"a map of {size} tiles a side: Messy plays at most {MessyMap.MaxDataSize} (decision 490)"
            );
        }
        var own = MessyTerrains.Of(data);
        if (file.Movements < own.Moves.Count)
        {
            throw new MapFileException(
                lines.Movements,
                $"{file.Movements} movements, where the data's units move by {own.Moves.Count}: {own.Moves.AsValueEnumerable().JoinToString(", ")} (decision 488)"
            );
        }
        var tiles = size * size; // at most 2,048 squared: an int
        var terrains =
            own.OfCosts(file.Costs, tiles, out var places)
            ?? throw new MapFileException(
                lines.Movements,
                $"more than {MessyTerrains.MaxCount} sets of costs: a map tells at most {MessyTerrains.MaxCount} terrains apart (decision 487)"
            );

        var dataObjects = MessyObjects.Of(data);
        if (file.Kinds.Count > dataObjects.MapObjects)
        {
            throw new MapFileException(
                lines.ObjectKinds,
                $"{file.Kinds.Count} object kinds, where the data has {dataObjects.MapObjects} map objects: kind k is the data's at place k (decision 489)"
            );
        }
        var kinds = new (string Key, Shapes? Shapes)[dataObjects.MapObjects]; // its map objects alone: a read-only map takes no building (decision 490)
        for (var kind = 0; kind < kinds.Length; kind++)
            kinds[kind] = (dataObjects.Keys[kind], kind < file.Kinds.Count ? file.Kinds[kind] : null);
        var objects = new MessyObjects(file.SubTiles, kinds);
        var placed = new PlacedObject[file.Objects.Length];
        for (var i = 0; i < placed.Length; i++)
        {
            var (at, kind) = file.Objects[i];
            placed[i] = new PlacedObject(new Position(at.X, at.Y), kind);
        }

        var map = new MessyMap(terrains, size, places, objects, placed) { ReadOnly = true };
        CheckMasks(map, file);
        return map;
    }

    // Decision 489: every tile's mask in the file is the one the file's shapes give where its objects stand, refused at
    // the first that isn't, at its line, or at the `masks` line for a tile the file lists none for.
    private static void CheckMasks(MessyMap map, MosaicMapText file)
    {
        var made = map.Masks();
        var held = file.Masks;
        var tiles = map.Size * map.Size;
        for (var tile = 0; tile < tiles; tile++)
        {
            var mine = made.Length == 0 ? 0 : made[tile];
            var theirs = held.Length == 0 ? 0 : held[tile];
            if (mine == theirs)
                continue;
            var line = file.Lines.MasksHead;
            foreach (var (listed, at) in file.Lines.Masks)
            {
                if (listed == tile)
                    line = at;
            }
            throw new MapFileException(
                line,
                $"tile ({tile % map.Size}, {tile / map.Size}) has mask {theirs} in the file, where the file's shapes standing where its objects do give {mine} (decision 489)"
            );
        }
    }
}

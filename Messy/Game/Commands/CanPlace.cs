using Loum.Authoring;
using Loum.Core;

namespace Messy.Game.Commands;

/// <summary>
/// Whether <paramref name="Building"/> may stand on tile (<paramref name="X"/>, <paramref name="Y"/>), as a
/// <see cref="PlaceBuilding"/> sent now would be answered on its tick were nothing to change before: what a building's
/// ghost shows the player, each tile coloured by its own status. Ask it with <c>session.CanPlace(building, x, y)</c>
/// each frame the ghost moves; its answer is a <see cref="PlaceTile"/> per tile the building would cover, each free or
/// why not, and <see cref="RefusalOf"/> reads the answer's refusal, the worst of its tiles'. None when the building may
/// stand nowhere: the data has no such constructible building, or the map takes no edit.
/// </summary>
/// <remarks>
/// Decision 517, amended (#383): the sim runs the one rule over its own map, read-only, <c>Placement.Check</c>, the
/// very check <see cref="PlaceBuilding"/> runs on its tick, so no second copy of the rule or of the map exists
/// (decision 506). The answer is the map as the last tick left it: with an input delay, the command runs some ticks
/// later, on the map as it is then, and its rejection wins. A point it stands on off the map, its centre tile one the
/// footprint leaves free (decision 500), is a tile of its own in the answer, off the map. This summary and the
/// parameters are the console's help for <c>can_place</c>.
/// </remarks>
/// <param name="Building">
/// The building, an entry of the data's <c>buildings:</c>: <c>data.Id(Buildings.Warehouse).AsRef</c>, or
/// <see cref="Of"/>; typed by its key in the console (<c>warehouse</c>).
/// </param>
/// <param name="X">The column of the tile its footprint's centre tile would stand on.</param>
/// <param name="Y">The row of that tile.</param>
/// <example>
/// A ghost's tiles asked for where the pointer is, and its refusal read:
/// <code source="Docs/Presenter/Snippets/Queries/CanPlace.cs" region="Ask" lang="csharp"/>
/// </example>
public readonly record struct CanPlace(Ref<BuildingEntry> Building, int X, int Y) : IQuery<PlaceTile>
{
    /// <summary>
    /// The question for a building named by its handle: <c>CanPlace.Of(data, Buildings.Warehouse, 30, 30)</c> asks
    /// whether a warehouse may stand on tile (30, 30).
    /// </summary>
    /// <remarks>Decision 117: code names an entry by its handle, never by a string.</remarks>
    /// <param name="data">The game's data: <c>BakedContent.Data</c>.</param>
    /// <param name="building">The building, by its handle: <c>Buildings.Warehouse</c>.</param>
    /// <param name="x">The column of the tile it would stand on.</param>
    /// <param name="y">The row of that tile.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no such building.</exception>
    public static CanPlace Of(GameData data, EntryKey<BuildingEntry> building, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new CanPlace(data.Id(building).AsRef, x, y);
    }

    /// <summary>
    /// Why the building may not stand there, read from an answer to <see cref="CanPlace"/>: the worst of its tiles'
    /// statuses as a <see cref="PlaceRefusal"/> of the same number (off the map, then not buildable, then blocked); for
    /// an answer with no tile, <see cref="PlaceRefusal.ReadOnlyMap"/> on a map that takes no edit, else
    /// <see cref="PlaceRefusal.NoSuchBuilding"/>. Null when every tile is free: the building may stand there.
    /// </summary>
    /// <remarks>Decision 497: each refusal but the last two is the tile status of its number.</remarks>
    /// <param name="tiles">The answer's tiles: its <c>Items</c>.</param>
    /// <param name="readOnlyMap">True when the map takes no edit: the session's <c>Map.ReadOnly</c>.</param>
    public static PlaceRefusal? RefusalOf(ReadOnlySpan<PlaceTile> tiles, bool readOnlyMap)
    {
        if (tiles.IsEmpty)
            return readOnlyMap ? PlaceRefusal.ReadOnlyMap : PlaceRefusal.NoSuchBuilding;
        var worst = TileStatus.Free;
        foreach (var tile in tiles)
        {
            if (tile.Status != TileStatus.Free && (worst == TileStatus.Free || tile.Status < worst))
                worst = tile.Status;
        }
        return worst == TileStatus.Free ? null : (PlaceRefusal)worst;
    }
}

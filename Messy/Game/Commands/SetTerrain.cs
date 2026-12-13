using Loum.Authoring;
using Loum.Core;

namespace Messy.Game;

/// <summary>
/// Turns a rectangle of the map's tiles to a terrain: rock walled up, a ford filled in, an editor's brush. It runs at
/// the start of the next tick, before any unit takes that tick's orders, so where those lead is the edited map's. Units
/// on a tile they can no longer cross are moved to the nearest place they can, and walkers whose way is cut go round
/// or stop. A tile under a tree or a building keeps what it blocks, whatever its terrain. A rectangle not whole on the
/// map, or a terrain the data hasn't, comes back as a rejection whose reason is a <see cref="TerrainRefusal"/>, and
/// changes nothing; tiles that have that terrain already change nothing either, and are no refusal.
/// </summary>
/// <remarks>
/// <para>
/// Sent through the session: <c>session.Send(SetTerrain.Of(data, Terrains.Rock, x, y, width, height))</c>.
/// Decision 432. It runs among the tick's commands in their order, before any unit takes an order: where an order of
/// the same tick leads and whether a route answers it are the edited map's, whichever was sent first; only what an
/// order is rejected for as it runs, a point off the map or a map nobody walks, is the map's as the commands before it
/// left it. The map's routes are edited with its tiles, in their turn among the searches, so a way on asked before it
/// is the old map's and one asked after the new one's.
/// </para>
/// <para>
/// A unit walking keeps the step it's on and asks its way on as it would have, of the map as it now is; where the line
/// to its waypoint is cut, it stands at the end of the last step it could take and asks from there, and stays there
/// when no route is left. A unit on a tile of the rectangle its kind can no longer cross is moved, on the tick the edit
/// runs, to the nearest place it can, by the rule a load's repair and an order's point are moved by
/// (<c>MessyMap.Reachable</c>, decision 442): a walker keeps its goal and asks its way on from there, a unit standing
/// stands there; where its kind crosses no tile of the map any more, it stands where it is, its orders refused, until
/// an edit gives its kind tiles to cross again, which moves it so wherever it stands. A walker whose goal is on a tile
/// of the rectangle its kind can no longer cross has its goal moved where an order onto it would go (decision 440),
/// and walks on there, as if so ordered on that tick. A tile under a footprint keeps its mask whatever terrain it's
/// given (decision 437). A save holds the map as edited (decision 449), so a load gives the edits back.
/// </para>
/// <para>This summary and the parameters are the console's help for <c>set_terrain</c>.</para>
/// </remarks>
/// <param name="X">The rectangle's first column, in tiles.</param>
/// <param name="Y">Its first row.</param>
/// <param name="Width">How many columns, 1 at least.</param>
/// <param name="Height">How many rows, 1 at least.</param>
/// <param name="Terrain">
/// The terrain, an entry of the data's <c>terrains:</c>: <c>data.Id(Terrains.Rock).AsRef</c>; typed by its key in the
/// console (<c>rock</c>).
/// </param>
[Refusals(typeof(TerrainRefusal))]
public readonly record struct SetTerrain(int X, int Y, int Width, int Height, Ref<TerrainEntry> Terrain)
{
    /// <summary>
    /// The command for a terrain named by its handle: <c>SetTerrain.Of(data, Terrains.Rock, 10, 12, 1, 20)</c> turns
    /// one column of 20 tiles, from tile (10, 12), to rock.
    /// </summary>
    /// <remarks>Decision 117: code names an entry by its handle, never by a string.</remarks>
    /// <param name="data">The game's data: <c>BakedContent.Data</c>.</param>
    /// <param name="terrain">The terrain, by its handle: <c>Terrains.Rock</c>.</param>
    /// <param name="x">The rectangle's first column, in tiles.</param>
    /// <param name="y">Its first row.</param>
    /// <param name="width">How many columns, 1 at least.</param>
    /// <param name="height">How many rows, 1 at least.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no such terrain: a hot reload removed it.</exception>
    public static SetTerrain Of(GameData data, EntryKey<TerrainEntry> terrain, int x, int y, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new SetTerrain(x, y, width, height, data.Id(terrain).AsRef);
    }
}

/// <summary>
/// Why the sim refused a <see cref="SetTerrain"/>: its rejection's <see cref="CommandRejected.Reason"/>, as an int.
/// When several apply, the first of <see cref="ReadOnlyMap"/>, <see cref="OffMap"/> and <see cref="NoSuchTerrain"/> is
/// told.
/// </summary>
/// <remarks><see cref="ReadOnlyMap"/> is decision 490's: a map read from a file, <c>run --map</c>.</remarks>
public enum TerrainRefusal
{
    /// <summary>
    /// The rectangle isn't whole on the map: part of it, or all, is off the map, or it has no tile (a width or a
    /// height below 1).
    /// </summary>
    OffMap = 1,

    /// <summary>The terrain is none of the data's: a hot reload removed it, or the value names no terrain.</summary>
    NoSuchTerrain = 2,

    /// <summary>The map can't be edited: it was read from a file, as a dev build's <c>--map</c> plays.</summary>
    ReadOnlyMap = 3,
}

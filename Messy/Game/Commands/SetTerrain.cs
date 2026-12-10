using Loum.Authoring;
using Loum.Core;

namespace Messy.Game;

/// <summary>
/// Messy's command that edits the map (decision 432): the tiles of the rectangle <paramref name="Width"/> by
/// <paramref name="Height"/> whose first tile is (<paramref name="X"/>, <paramref name="Y"/>), in tiles, become
/// <paramref name="Terrain"/>. Sent with <c>sim.Send(player, new SetTerrain(...))</c>, it runs first in the next
/// tick, among that tick's commands in their order, before any unit takes an order: where an order of the same tick
/// leads and whether a route answers it are the edited map's, whichever was sent first; only what an order is
/// rejected for as it runs, a point off the map or a map nobody walks, is the map's as the commands before it left
/// it. The map's routes are edited with its tiles, in their turn among the searches, so a way on asked before it is
/// the old map's and one asked after the new one's. A rectangle that
/// isn't whole on the map, or a terrain that isn't one of the data's, is a <see cref="CommandRejected"/> with a
/// <see cref="TerrainRefusal"/>, and changes nothing; the terrain the tiles have already changes nothing either,
/// and is no refusal.
/// </summary>
/// <remarks>
/// A unit walking keeps the step it's on and asks its way on as it would have, of the map as it now is; where the
/// line to its waypoint is cut, it stands at the end of the last step it could take and asks from there, and stays
/// there when no route is left. A unit on a tile of the rectangle its kind can no longer cross is moved, on the
/// tick the edit runs, to the nearest place it can, by the rule a load's repair and an order's point are moved by
/// (<see cref="MessyMap.Reachable"/>, decision 442): a walker keeps its goal and asks its way on from there, a unit
/// standing stands there; where its kind crosses no tile of the map any more, it stands where it is, its orders
/// refused, until an edit gives its kind tiles to cross again, which moves it so wherever it stands. A walker whose
/// goal is on a tile of the rectangle its kind can no longer cross has its goal moved where an order onto it would go
/// (decision 440), and walks on there, as if so ordered on that tick. A tile under a footprint keeps its mask, and
/// stays crossed by nothing whatever terrain it's given (decision 437). No save holds the map yet (decision 438, its
/// own step): a load makes it again from the seed, without the edits (<see cref="MessyMap"/> says what each load then does).
/// </remarks>
/// <param name="X">The rectangle's first column, in tiles.</param>
/// <param name="Y">Its first row.</param>
/// <param name="Width">How many columns, 1 at least.</param>
/// <param name="Height">How many rows, 1 at least.</param>
/// <param name="Terrain">The terrain, an entry of the data's <c>terrains:</c>: <c>data.Id(Terrains.Rock).AsRef</c>.</param>
[Refusals(typeof(TerrainRefusal))]
public readonly record struct SetTerrain(int X, int Y, int Width, int Height, Ref<TerrainEntry> Terrain)
{
    /// <summary>The command for a terrain named by its handle (decision 117), <c>SetTerrain.Of(data, Terrains.Rock, 10, 12, 1, 20)</c>.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no such terrain: a hot reload removed it.</exception>
    public static SetTerrain Of(GameData data, EntryKey<TerrainEntry> terrain, int x, int y, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new SetTerrain(x, y, width, height, data.Id(terrain).AsRef);
    }
}

/// <summary>Why a <see cref="SetTerrain"/> was rejected: a <see cref="CommandRejected.Reason"/>, as an int.</summary>
public enum TerrainRefusal
{
    /// <summary>The rectangle has no tile, or isn't whole on the map.</summary>
    OffMap = 1,

    /// <summary>The terrain is none of the data's.</summary>
    NoSuchTerrain = 2,

    /// <summary>The map was read from a file (<c>run --map</c>, decision 490): it takes no edit.</summary>
    ReadOnlyMap = 3,
}

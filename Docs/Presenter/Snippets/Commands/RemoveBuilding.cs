using Loum.Presentation;
using Messy.Game;
using Messy.Game.Commands;

namespace Messy.Snippets;

/// <summary>
/// A building taken off the map: the building found under a click, the order made, sent, and its answer read.
/// </summary>
internal sealed class RemoveBuildingSnippets(SimSession session)
{
    #region Make
    // Asked once, the session made: the same channels every frame after.
    private readonly Channel<Position> _positions = session.Snapshot.Component<Position>();
    private readonly Channel<Mobile> _mobiles = session.Snapshot.Component<Mobile>();

    // The building whose footprint covers tile (x, y): its slot, or -1. A building stands on the map's objects at its
    // point, and its entity at that same point, the centre of its centre tile; a tree or a boulder has no slot, and a
    // unit walks. Two buildings share a point only when one stands on the other's free centre tile, which none of
    // Messy's buildings has: the first found is taken.
    public int BuildingAt(int x, int y)
    {
        foreach (var placed in session.Map.Placed)
        {
            if (session.Map.Footprint(placed) is not { } footprint || !footprint.Cuts(x, y))
                continue;
            var point = new Position(placed.X, placed.Y);
            for (var slot = 0; slot < session.Snapshot.Count; slot++)
            {
                if (_positions.Has(slot) && _positions.Current(slot) == point && !_mobiles.Has(slot))
                    return slot;
            }
        }
        return -1;
    }

    // The order, the building by its id.
    public RemoveBuilding Remove(int slot) => new(session.Snapshot.IdOf(slot));
    #endregion

    #region Answer
    private long _order; // the removal sent, as Send returned it: 0 for none
    private long _runsOn; // the tick it runs on

    public void Send(RemoveBuilding order)
    {
        _order = session.Send(order);
        _runsOn = session.Tick + 1;
    }

    // Once a frame, after the session's step: once its tick has run, it was refused in this frame, or it ran.
    public void Frame()
    {
        if (_order == 0 || session.Tick < _runsOn)
            return;
        if (session.Snapshot.Rejected(_order, out RemoveRefusal why))
            Say(why); // the building stands as it was
        // Otherwise it's gone: off the session's map, its slot holding no value any more.
        _order = 0;
    }
    #endregion

    private static void Say(RemoveRefusal why) => _ = why;
}

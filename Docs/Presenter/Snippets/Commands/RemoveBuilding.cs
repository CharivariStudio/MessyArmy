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
    private QueryHandle<OnTile> _clicked; // what stands on the clicked tile, asked: kept while its answer waits

    // A click on tile (x, y): what stands there asked of the sim, answered at once or by the next frame.
    public void Click(int x, int y) => _clicked = session.At(x, y);

    // In the frame the answer is ready, read once: the order for the building on the tile, its id the answer's. Null
    // while the answer waits, and for a tile with no building, a tree's or a bare one.
    public RemoveBuilding? Remove()
    {
        if (!_clicked.Ready || !_clicked.TryGet(out var answer))
            return null; // not yet: the next frame has it
        _clicked = default;
        return !answer.IsEmpty && answer[0].HasBuilding ? new RemoveBuilding(answer[0].Building) : null;
    }
    #endregion

    #region Answer
    private long _order; // the removal sent, as Send returned it: 0 for none

    public void Send(RemoveBuilding order) => _order = session.Send(order);

    // Once a frame, after the session's step: the frame its tick runs, it's in the snapshot's Ran, and its rejection,
    // when the sim refused it, in the same snapshot.
    public void Frame()
    {
        if (session.Snapshot.Restarted)
            _order = 0; // a new game: the order went with the game before, its number another order's now
        if (_order == 0 || !session.Snapshot.Ran.Contains(_order))
            return; // nothing sent, or its tick hasn't run yet
        if (session.Snapshot.Rejected(_order, out RemoveRefusal why))
            Say(why); // the building stands as it was
        // Otherwise it's gone: off the session's map, its slot holding no value any more.
        _order = 0;
    }
    #endregion

    private static void Say(RemoveRefusal why) => _ = why;
}

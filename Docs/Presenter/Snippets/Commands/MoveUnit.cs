using Loum.Presentation;
using Messy.Game;

namespace Messy.Snippets;

/// <summary>A unit sent to a point: the order made, sent, and its answer read.</summary>
internal sealed class MoveUnitSnippets(SimSession session, Isometric projection)
{
    #region Make
    // The unit by its slot in the snapshot, its id asked as the order is made. The point in milli-tiles, a thousand to
    // a tile: a click's, in the map's pixels, floored once by the projection...
    public MoveUnit ToClick(int slot, double pixelX, double pixelY)
    {
        var (x, y) = projection.ScreenToMilliTiles(pixelX, pixelY);
        return new MoveUnit(session.Snapshot.IdOf(slot), new Position(x, y));
    }

    // ...or a point in tiles: 40.5 tiles is 40,500 milli-tiles.
    public MoveUnit ToTiles(int slot, double x, double y) =>
        new(session.Snapshot.IdOf(slot), new Position(Space.MilliTiles(x), Space.MilliTiles(y)));
    #endregion

    #region Answer
    private long _order; // the last move sent, as Send returned it: 0 for none
    private long _runsOn; // the tick it runs on: the one after the session's tick when it was sent

    public void Send(MoveUnit order)
    {
        _order = session.Send(order);
        _runsOn = session.Tick + 1;
    }

    // Once a frame, after the session's step. Messy answers every order on its own tick: once that tick has run, the
    // order was refused in this frame, or it ran.
    public void Frame()
    {
        if (_order == 0 || session.Tick < _runsOn)
            return; // nothing sent, or its tick hasn't run yet
        if (session.Snapshot.Rejected(_order, out MoveRefusal why))
            Say(why); // refused: the unit goes on as it was
        // Otherwise it ran: the unit sets off a few ticks later, once its route is found.
        _order = 0;
    }
    #endregion

    private static void Say(MoveRefusal why) => _ = why;
}

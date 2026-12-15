using Loum.Presentation;
using Messy.Game;

namespace Messy.Snippets;

/// <summary>A unit sent to a point: the order made, sent, its answer read, and its flag drawn until it runs.</summary>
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

    public void Send(MoveUnit order) => _order = session.Send(order);

    // Once a frame, after the session's step. The frame its tick runs, the order is in the snapshot's Ran, and Messy,
    // which answers every order on its own tick, has its rejection in the same snapshot when it refused it.
    public void Frame()
    {
        var snapshot = session.Snapshot;
        if (snapshot.Restarted)
            _order = 0; // a new game: the order went with the game before, its number another order's now
        if (_order == 0 || !snapshot.Ran.Contains(_order))
            return; // nothing sent, or its tick hasn't run yet
        if (snapshot.Rejected(_order, out MoveRefusal why))
            Say(why); // refused: the unit goes on as it was
        // Otherwise it ran: the unit sets off a few ticks later, once its route is found.
        _order = 0;
    }
    #endregion

    #region Pending
    // Once a frame, after the session's step: a flag where each move still to run goes, drawn from the frame it was
    // sent, though the sim runs it a tick or more later. It's gone the frame its tick runs, refused or not: the unit's
    // own position, and its route, then say what the sim made of it.
    public void DrawFlags()
    {
        foreach (var order in session.Pending<MoveUnit>())
        {
            var to = order.Command.To;
            DrawFlag(projection.TilesToScreen(Space.Tiles(to.X), Space.Tiles(to.Y)));
        }
    }
    #endregion

    private static void Say(MoveRefusal why) => _ = why;

    private static void DrawFlag(ScreenPoint at) => _ = at;
}

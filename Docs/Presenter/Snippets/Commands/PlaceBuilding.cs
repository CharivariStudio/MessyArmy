using Loum.Presentation;
using Messy.Content;
using Messy.Game.Commands;

namespace Messy.Snippets;

/// <summary>A building placed where the player clicked: the order made, sent, and its answer read.</summary>
internal sealed class PlaceBuildingSnippets(SimSession session, Isometric projection)
{
    #region Make
    // The building by the bake's handle; the tile its footprint's centre stands on, the one under the pointer: the
    // projection gives the point in tiles, floored to the tile that holds it.
    public PlaceBuilding Under(double pixelX, double pixelY)
    {
        var (x, y) = projection.ScreenToTiles(pixelX, pixelY);
        return PlaceBuilding.Of(BakedContent.Data, Buildings.Warehouse, (int)Math.Floor(x), (int)Math.Floor(y));
    }
    #endregion

    #region Answer
    private long _order; // the placement sent, as Send returned it: 0 for none

    // The building shown at once where the player put it, before the sim has answered.
    public void Place(PlaceBuilding order)
    {
        _order = session.Send(order);
        ShowPlaced(order.X, order.Y);
    }

    // Once a frame, after the session's step: the frame its tick runs, it's in the snapshot's Ran, and its rejection,
    // when the sim refused it, in the same snapshot.
    public void Frame()
    {
        if (session.Snapshot.Restarted && _order != 0)
        {
            TakeBack(); // a new game: the order went with the game before, its number another order's now
            _order = 0;
        }
        if (_order == 0 || !session.Snapshot.Ran.Contains(_order))
            return; // nothing sent, or its tick hasn't run yet
        if (session.Snapshot.Rejected(_order, out PlaceRefusal why))
        {
            TakeBack(); // the sim's answer wins over what was shown
            Say(why);
        }
        // Otherwise it stands: the session's map has it among its objects, and the snapshot a slot for it.
        _order = 0;
    }
    #endregion

    #region Callback
    // The same with a callback, nothing kept between frames: the session calls it at the end of the step whose
    // snapshot shows what became of the order. The view is its state and the lambda static, so sending allocates
    // nothing.
    public void PlaceWithCallback(PlaceBuilding order)
    {
        ShowPlaced(order.X, order.Y);
        session.Send(order, this, static (view, outcome) => view.Answered(outcome));
    }

    private void Answered(CommandOutcome outcome)
    {
        TakeBack(); // ran: the map's views draw it now; refused, or dropped with the game before a restart: gone
        if (outcome.Is(out PlaceRefusal why))
            Say(why);
    }
    #endregion

    private static void ShowPlaced(int x, int y) => _ = (x, y);

    private void TakeBack() => _ = projection; // the outline drawn through the projection, taken down

    private static void Say(PlaceRefusal why) => _ = why;
}

#if LOUM_NAMES
using Loum;
using Loum.Presentation;

namespace Messy.Snippets;

/// <summary>A unit's route in a debug view, dev builds only: asked when it moved, the last drawn meanwhile.</summary>
internal sealed class RouteOfSnippets(SimSession session)
{
    #region Ask
    private readonly List<RoutePoint> _route = []; // the last answer, kept: an answer lasts until the next step
    private QueryHandle<RoutePoint> _asked; // the last ask
    private bool _pending; // whether its answer is still to be taken
    private int _askedFor = Snapshot.NoSlot; // the unit it asked about

    // Once a frame, after the session's step: the route of the unit in slot `unit`, `moved` when its position changed.
    public void ShowRoute(int unit, bool moved)
    {
        Take(); // the answer the step gave first: a unit moving every tick would otherwise never get one
        // Each waypoint is a search: asked again only for another unit, one that moved, or an ask a step let go unread.
        if (unit != _askedFor || moved || (_pending && !_asked.Waiting && !_asked.Ready))
        {
            _asked = session.RouteOf(session.Snapshot.IdOf(unit));
            (_askedFor, _pending) = (unit, true);
        }
        Take(); // ready at once, or by the next frame: until then, the route last answered is drawn
        DrawLine(unit, _route);
    }

    // The answer kept once it's ready.
    private void Take()
    {
        if (!_pending || !_asked.Ready || !_asked.TryGet(out var route))
            return;
        _route.Clear();
        foreach (var waypoint in route)
            _route.Add(waypoint); // in milli-tiles, the next waypoint first and the goal last
        _pending = false;
    }
    #endregion

    private static void DrawLine(int unit, List<RoutePoint> route) => _ = (unit, route);
}
#endif

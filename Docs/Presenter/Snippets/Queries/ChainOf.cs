#if LOUM_NAMES
using Loum;
using Loum.Presentation;

namespace Messy.Snippets;

/// <summary>A unit's chain over the pieces, dev builds only: its three queries asked together when it moved.</summary>
internal sealed class ChainOfSnippets(SimSession session)
{
    #region Ask
    private readonly MapChain _chain = new(); // the last answers, kept: an answer lasts until the next step
    private QueryHandle<ChainPoint> _points; // the last asks, made in one frame so they're answered together
    private QueryHandle<bool> _reached;
    private QueryHandle<MapBox> _box;
    private bool _pending; // whether their answers are still to be taken

    // Once a frame, after the session's step: the chain of the unit in slot `unit`, `moved` when it moved or another
    // unit was picked.
    public void ShowChain(int unit, bool moved)
    {
        Take(); // the answers the step gave first: a unit moving every tick would otherwise never get them
        if (moved || (_pending && !_points.Waiting && !_points.Ready))
        {
            var id = session.Snapshot.IdOf(unit);
            (_points, _reached, _box) = (session.ChainOf(id), session.ReachOf(id), session.BoxOf(id));
            _pending = true;
        }
        Take(); // ready at once, or by the next frame: until then, the chain last answered is drawn
        var walkedNow = _chain.Crossings.Count > 0 ? _chain.Crossings[0] : _chain.Points.Count;
        DrawLine(_chain.Points, walkedNow); // the points before the first portal crossed: the leg it walks now
        if (_chain.Box is { } searched)
            Outline(searched); // its route from the next waypoint was searched in that box, not through portals
    }

    // The three answers kept once all are ready.
    private void Take()
    {
        if (!_pending || !_points.Ready || !_reached.Ready || !_box.Ready)
            return;
        if (_points.TryGet(out var points) && _reached.TryGet(out var reached) && _box.TryGet(out var box))
            _chain.Read(points, reached, box);
        _pending = false;
    }
    #endregion

    private static void DrawLine(List<(int X, int Y)> points, int walkedNow) => _ = (points, walkedNow);

    private static void Outline(MapBox box) => _ = box;
}
#endif

#if LOUM_NAMES
using Loum;
using Loum.Presentation;

namespace Messy.Snippets;

/// <summary>The costs' overlay, dev builds only: asked when the map or the kind changed, kept to draw.</summary>
internal sealed class CostsOfSnippets(SimSession session)
{
    #region Ask
    private readonly MapCosts _costs = new(); // the last answer, kept: an answer lasts until the next step
    private QueryHandle<TileCost> _asked; // the last ask
    private bool _pending; // whether its answer is still to be taken
    private long _edits = -1; // the map's changes when it asked: -1 asks in the first frame
    private int _kind = -1; // the route kind it asked about

    // Once a frame, after the session's step: what each tile costs route kind `kind`.
    public void ShowCosts(int kind)
    {
        var map = session.Map;
        Take(map); // the answer the step gave first, before an edit asks again
        // A tile each: asked again only when an edit changed them, for another kind, or when a step let it go unread.
        if (session.Snapshot.Map.Edits != _edits || kind != _kind || (_pending && !_asked.Waiting && !_asked.Ready))
        {
            _asked = session.CostsOf(kind);
            (_edits, _kind, _pending) = (session.Snapshot.Map.Edits, kind, true);
        }
        Take(map); // ready at once, or by the next frame: until then, the costs last answered are drawn
        for (var y = 0; y < _costs.Height; y++)
        {
            for (var x = 0; x < _costs.Width; x++)
                Shade(x, y, _costs.Cost(x, y), _costs.Dearest); // 0: a tile the kind can't cross
        }
    }

    // The answer kept once it's ready.
    private void Take(MapFacts map)
    {
        if (!_pending || !_asked.Ready || !_asked.TryGet(out var tiles))
            return;
        _costs.Read(map.Width, map.Height, tiles);
        _pending = false;
    }
    #endregion

    private static void Shade(int x, int y, int cost, int dearest) => _ = (x, y, cost, dearest);
}
#endif

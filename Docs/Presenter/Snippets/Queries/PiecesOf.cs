#if LOUM_NAMES
using Loum;
using Loum.Presentation;

namespace Messy.Snippets;

/// <summary>The route searches' structure, dev builds only: two queries asked together, kept to draw.</summary>
internal sealed class PiecesOfSnippets(SimSession session)
{
    #region Ask
    private readonly MapStructure _structure = new(); // the last answers, kept: an answer lasts until the next step
    private QueryHandle<MapLeaf> _pieces; // the last asks, made in one frame so they're answered together
    private QueryHandle<MapPortal> _portals;
    private bool _pending; // whether their answers are still to be taken
    private long _edits = -1; // the map's changes when it asked: -1 asks in the first frame
    private int _kind = -1; // the route kind it asked about

    // Once a frame, after the session's step: how route kind `kind`'s searches cut the map.
    public void ShowStructure(int kind)
    {
        var map = session.Map;
        Take(map); // the answers the step gave first, before an edit asks again
        if (session.Snapshot.Map.Edits != _edits || kind != _kind || (_pending && !_pieces.Waiting && !_pieces.Ready))
        {
            (_pieces, _portals) = (session.PiecesOf(kind), session.PortalsOf(kind));
            (_edits, _kind, _pending) = (session.Snapshot.Map.Edits, kind, true);
        }
        Take(map); // ready at once, or by the next frame: until then, the structure last answered is drawn
        if (!_structure.Pieced)
            return; // the JPSW search, or no answer yet: the tile grid alone
        for (var y = 0; y < _structure.Height; y++)
        {
            for (var x = 0; x < _structure.Width; x++)
                Tint(x, y, _structure.Piece(x, y), _structure.Cost(x, y)); // a cut tile: LeafPiece for each sub-tile
        }
        for (var i = 0; i < _structure.Portals.Count; i++)
            Bar(_structure.Portals[i]);
    }

    // Both answers kept once both are ready.
    private void Take(MapFacts map)
    {
        if (!_pending || !_pieces.Ready || !_portals.Ready)
            return;
        if (_pieces.TryGet(out var leaves) && _portals.TryGet(out var steps))
            _structure.Read(map.Width, map.Height, map.SubTiles, leaves, steps);
        _pending = false;
    }
    #endregion

    private static void Tint(int x, int y, int piece, int cost) => _ = (x, y, piece, cost);

    private static void Bar(MapPortal portal) => _ = portal;
}
#endif

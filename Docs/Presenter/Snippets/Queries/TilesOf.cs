using Loum;
using Loum.Presentation;

namespace Messy.Snippets;

/// <summary>A map view's tiles: asked as it starts and again whenever a frame's ticks changed the map.</summary>
internal sealed class TilesOfSnippets(SimSession session)
{
    #region Ask
    private long _edits = -1; // the map's changes when the tiles were last asked: -1 asks in the first frame
    private QueryHandle<byte> _tiles; // the last ask, while its answer is still to be taken

    // Once a frame, after the session's step: the tiles asked again when the map changed, drawn once answered.
    public void Frame()
    {
        Take(); // the answer the step gave first, before a change asks again
        var edits = session.Snapshot.Map.Edits; // every change since the session started, a step's outside a frame too
        if (edits != _edits)
            (_tiles, _edits) = (session.TilesOf(), edits);
        Take(); // ready at once, or by the next frame: until then, what's drawn stays
    }

    private void Take()
    {
        if (_tiles == default || _tiles.Waiting)
            return;
        if (!_tiles.Ready) // let go by a step before it was read: asked again
            _tiles = session.TilesOf();
        if (!_tiles.TryGet(out var tiles))
            return;
        DrawTiles(session.Map.Width, tiles.Items); // a byte a tile, row by row: each its terrain's place
        _tiles = default;
    }
    #endregion

    private static void DrawTiles(int width, ReadOnlySpan<byte> tiles) => _ = (width, tiles.Length);
}

using Loum.Presentation;
using Messy.Content;
using Messy.Game.Commands;

namespace Messy.Snippets;

/// <summary>A building's ghost: asked every frame where the pointer is, the last answer kept to draw.</summary>
internal sealed class CanPlaceSnippets(SimSession session)
{
    #region Ask
    private QueryHandle<PlaceTile> _asked; // this frame's ask, until its answer is taken
    private readonly List<PlaceTile> _ghost = []; // the last answer's tiles, kept: an answer lasts until the next step
    private PlaceRefusal? _refusal; // why it may not stand there; null where it may

    // Once a frame, after the session's step: a warehouse on tile (x, y), the tile under the pointer.
    public void Ghost(int x, int y)
    {
        Take(); // the answer the step gave first, where answers come a frame late
        // The building by the bake's handle, its value made from the data: session.CanPlace(building, x, y) with one.
        _asked = session.Ask<CanPlace, PlaceTile>(CanPlace.Of(BakedContent.Data, Buildings.Warehouse, x, y));
        Take(); // ready at once, or by the next frame: until then, the last ghost is drawn
        foreach (var tile in _ghost)
            Draw(tile.X, tile.Y, tile.Status == TileStatus.Free); // each tile green, or red with its own reason
    }

    private void Take()
    {
        if (!_asked.Ready || !_asked.TryGet(out var tiles))
            return;
        _ghost.Clear();
        foreach (var tile in tiles)
            _ghost.Add(tile);
        // The worst of the tiles' statuses; with none, the map takes no edit or the building can't be built.
        _refusal = CanPlace.RefusalOf(tiles.Items, session.Map.ReadOnly);
        _asked = default;
    }
    #endregion

    public bool May => _refusal is null; // a click sends PlaceBuilding only when the ghost may stand

    private static void Draw(int x, int y, bool free) => _ = (x, y, free);
}

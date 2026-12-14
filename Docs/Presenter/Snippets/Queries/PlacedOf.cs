using Loum;
using Loum.Presentation;
using Loum.Values;

namespace Messy.Snippets;

/// <summary>A view of the map's objects: asked as it starts and again whenever a frame's ticks changed the map.</summary>
internal sealed class PlacedOfSnippets(SimSession session)
{
    #region Ask
    private long _edits = -1; // the map's changes when the objects were last asked: -1 asks in the first frame
    private QueryHandle<MapPlacement> _placed; // the last ask, while its answer is still to be taken

    // Once a frame, after the session's step: the objects asked again when the map changed, drawn once answered.
    public void Frame()
    {
        var edits = session.Snapshot.Map.Edits;
        if (edits != _edits || (_placed != default && !_placed.Waiting && !_placed.Ready)) // changed, or let go unread
            (_placed, _edits) = (session.PlacedOf(), edits);
        if (_placed == default || !_placed.TryGet(out var placed))
            return; // waiting: what's drawn stays
        foreach (var each in placed) // trees, boulders and buildings, told apart by their kind
            Draw(session.Map.Kinds[each.Kind], each, session.Map.Footprint(each)); // what it blocks, from its shapes
        _placed = default;
    }
    #endregion

    private static void Draw(string kind, MapPlacement at, Footprint? blocks) => _ = (kind, at, blocks);
}

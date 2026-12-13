using Loum.Presentation;
using Messy.Content;

namespace Messy.Snippets;

/// <summary>A map view drawn from the session's copy of the map, then again where a frame's ticks edited it.</summary>
internal sealed class MapSnippets(SimSession session)
{
    #region Terrain
    // A terrain named by the bake's handle, its place among the map's terrains looked up once: -1 if it has none.
    private readonly int _water = session.Map.TerrainOf(Terrains.Water);

    // A tile's terrain: its place among the map's terrains.
    public bool IsWater(int x, int y) => session.Map.At(x, y) == _water;
    #endregion

    #region Changes
    private long _edits = -1; // the map's edits when last drawn: none drawn yet

    // Once a frame, after the session's step: nothing to do while the map took no edit.
    public void Frame()
    {
        var map = session.Map;
        if (map.Edits == _edits)
            return;
        var changes = session.Snapshot.Map.Changes; // the frame's edits, in the order the ticks made them
        if (_edits + changes.Length != map.Edits) // the first frame, or edits made outside a frame: all of it
        {
            DrawTiles(map, 0, 0, map.Width, map.Height);
        }
        else
        {
            foreach (var change in changes)
            {
                if (change.Kind == MapChangeKind.Terrain)
                    DrawTiles(map, change.X, change.Y, change.Width, change.Height);
            }
        }

        _edits = map.Edits;
    }
    #endregion

    private static void DrawTiles(ClientMap map, int left, int top, int width, int height) { }
}

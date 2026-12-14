using Loum.Presentation;
using Messy.Content;
using Messy.Game;

namespace Messy.Snippets;

/// <summary>A rectangle of tiles turned to a terrain: the edit made, sent, and its answers read.</summary>
internal sealed class SetTerrainSnippets(SimSession session)
{
    #region Make
    // A terrain by the bake's handle, the rectangle in tiles: its first column and row, then its width and height.
    // One column of 20 tiles turned to rock, from tile (10, 12):
    public static SetTerrain Wall() => SetTerrain.Of(BakedContent.Data, Terrains.Rock, 10, 12, 1, 20);

    // The rectangle a drag spans, from the tile it started on to the one it ends on, whichever way it went.
    public static SetTerrain Dragged(int fromX, int fromY, int toX, int toY) =>
        SetTerrain.Of(
            BakedContent.Data,
            Terrains.Grass,
            Math.Min(fromX, toX),
            Math.Min(fromY, toY),
            Math.Abs(toX - fromX) + 1,
            Math.Abs(toY - fromY) + 1
        );
    #endregion

    #region Answer
    // A brush sends many edits: their refusals are read in one loop, once a frame after the session's step. Is() is
    // true for a SetTerrain's rejection alone, so the other commands' are left to their own readers.
    public void Frame()
    {
        foreach (var rejection in session.Snapshot.Rejections)
        {
            if (rejection.Is(out TerrainRefusal why))
                Say(why); // that edit changed nothing
        }
    }
    #endregion

    private static void Say(TerrainRefusal why) => _ = why;
}

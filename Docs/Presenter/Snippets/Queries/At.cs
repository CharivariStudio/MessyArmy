using Loum.Presentation;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;

namespace Messy.Snippets;

/// <summary>What a click is on: asked once, its answer ready in that frame or by the next one.</summary>
internal sealed class AtSnippets(SimSession session)
{
    #region Ask
    private QueryHandle<OnTile> _clicked; // the click's ask: kept while its answer waits

    // A click on tile (x, y), the projection's tile under the pointer: asked now.
    public void Click(int x, int y)
    {
        _clicked = session.At(x, y);
        Show(); // answered at once where the sim can, else by the next frame
    }

    // Once a frame, after the session's step: the click's answer, if it came with the step.
    public void Show()
    {
        if (!_clicked.Ready || !_clicked.TryGet(out var answer))
            return; // nothing asked, or not yet
        _clicked = default; // read once: the step lets it go anyway
        if (answer.IsEmpty)
            return; // off the map
        var on = answer[0];
        if (on.HasBuilding)
            SelectBuilding(on); // on.Building, its id, for RemoveBuilding or AssignBuilder; on.Site, still to build
        else if (on.HasMapObject && on.MapObject == session.Map.KindOf(MapObjects.Tree))
            Say("a tree"); // the kind's place, as the session's map numbers them
        else if (on.Terrain == session.Map.TerrainOf(Terrains.Water))
            Say("water");
    }
    #endregion

    private static void SelectBuilding(OnTile on) => _ = on;

    private static void Say(string what) => _ = what;
}

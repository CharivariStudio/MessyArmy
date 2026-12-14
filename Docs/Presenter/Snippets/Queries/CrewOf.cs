using Loum;
using Loum.Presentation;

namespace Messy.Snippets;

/// <summary>A site's crew in a view: asked each frame, its answer ready in that frame or by the next one.</summary>
internal sealed class CrewOfSnippets(SimSession session)
{
    #region Ask
    private QueryHandle<CrewMember> _crew; // the last ask: kept while its answer waits
    private int _asked = Snapshot.NoSlot; // the site it asked about

    // Once a frame, after the session's step: the crew of the site in slot `site`.
    public void ShowCrew(int site)
    {
        // Asked again for another site, or once the last answer is gone; kept while it waits, as it may for a frame.
        if (site != _asked || (!_crew.Waiting && !_crew.Ready))
        {
            _crew = session.CrewOf(session.Snapshot.IdOf(site));
            _asked = site;
        }

        if (!_crew.TryGet(out var crew))
            return; // not yet: the view keeps what it shows, and the next frame has it

        var working = 0;
        foreach (var member in crew)
        {
            if (member.Active)
                working++; // the others have paused it for a need, and come back to it
            var unit = session.Snapshot.SlotOf(member.Unit); // NoSlot for a unit made since the snapshot
            if (unit != Snapshot.NoSlot)
                Highlight(unit, member.Active);
        }
        ShowCount(working, crew.Length);
    }
    #endregion

    private static void Highlight(int unit, bool working) => _ = (unit, working);

    private static void ShowCount(int working, int crew) => _ = (working, crew);
}

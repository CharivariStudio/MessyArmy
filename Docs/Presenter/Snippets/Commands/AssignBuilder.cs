using Loum.Presentation;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;

namespace Messy.Snippets;

/// <summary>A builder set to build a site: the order made, sent, its answer read, and the work followed.</summary>
internal sealed class AssignBuilderSnippets(SimSession session)
{
    #region Make
    // Asked once, the session made. A unit may build when it holds the trait `builder`; a site is a building that
    // holds a Construction, from its placement until it's built.
    private readonly int _builder = session.Snapshot.Traits.Of(Traits.Builder);
    private readonly Channel<Construction> _sites = session.Snapshot.Component<Construction>();

    // Both by their slots in the snapshot, their ids asked as the order is made; null when it's sure to be refused.
    public AssignBuilder? Build(int unit, int site)
    {
        var snapshot = session.Snapshot;
        if (!snapshot.Traits.Has(unit, _builder) || !_sites.Has(site))
            return null; // not a builder, or no site still to build
        return new AssignBuilder(snapshot.IdOf(unit), snapshot.IdOf(site));
    }
    #endregion

    #region Answer
    private long _order; // the order sent, as Send returned it: 0 for none

    public void Send(AssignBuilder order) => _order = session.Send(order);

    // Once a frame, after the session's step: the frame its tick runs, it's in the snapshot's Ran, and its rejection,
    // when the sim refused it, in the same snapshot.
    public void Frame()
    {
        if (session.Snapshot.Restarted)
            _order = 0; // a new game: the order went with the game before, its number another order's now
        if (_order == 0 || !session.Snapshot.Ran.Contains(_order))
            return; // nothing sent, or its tick hasn't run yet
        if (session.Snapshot.Rejected(_order, out BuilderRefusal why))
            Say(why);
        // Otherwise the unit holds its build job: it walks to the site, then works there.
        _order = 0;
    }
    #endregion

    #region Progress
    // Looked up once: the build job's kind.
    private readonly int _build = session.Looks.JobKind(Jobs.Build);

    // Once a frame: each site's progress, and the moments its builders start and stop.
    public void ShowWork()
    {
        var snapshot = session.Snapshot;
        foreach (var site in _sites.Changed)
        {
            if (!_sites.Has(site))
            {
                HideBar(site); // built, its Construction taken off, or removed
                continue;
            }
            var construction = _sites.Current(site);
            DrawBar(site, construction.Progress, construction.Points); // in points, as the data counts them
        }

        foreach (var started in snapshot.JobsStarted)
        {
            // Taken, not yet under way: an order refused Unreachable starts its job and ends it Cancelled on one tick.
            if (started.Kind == _build)
                Say($"unit in slot {started.Unit} took the build of the site in slot {started.Target}");
        }

        foreach (var ended in snapshot.JobsEnded)
        {
            if (ended.Kind == _build && ended.How == JobHow.Completed)
                Say($"unit in slot {ended.Unit} has built the site in slot {ended.Target}"); // each of its builders
        }
    }
    #endregion

    private static void Say(BuilderRefusal why) => _ = why;

    private static void Say(string line) => _ = line;

    private static void DrawBar(int site, long progress, long points) => _ = (site, progress, points);

    private static void HideBar(int site) => _ = site;
}

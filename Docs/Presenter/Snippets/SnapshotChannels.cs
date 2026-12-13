using Loum.Presentation;
using Messy.Content;
using Messy.Game;

namespace Messy.Snippets;

/// <summary>What a frame reads of a unit in the snapshot: its position, its job and its traits.</summary>
internal static class SnapshotChannelsSnippets
{
    #region Positions
    // Asked once, after the session is made: the same channel every frame after.
    public static void DrawUnits(SimSession session, Channel<Position> positions, float alpha)
    {
        for (var slot = 0; slot < session.Snapshot.Count; slot++)
        {
            if (!positions.Has(slot))
                continue; // no position: an entity that isn't on the map, or one gone
            var (before, now) = (positions.Previous(slot), positions.Current(slot));
            // Between the last two ticks, alpha of the way (TickClock.Alpha): smooth at any frame rate.
            var x = Space.Tiles(before.X, now.X, alpha);
            var y = Space.Tiles(before.Y, now.Y, alpha);
            DrawUnit(slot, x, y);
        }
    }

    public static Channel<Position> Positions(SimSession session) => session.Snapshot.Component<Position>();
    #endregion

    #region Jobs
    // Which units went to see to a need in the frame's ticks: a sound, a line in the log.
    public static void ShowJobs(SimSession session)
    {
        var seeingToNeed = session.Looks.JobKind(Jobs.ImproveNeed); // once: a kind is a number
        foreach (var started in session.Snapshot.JobsStarted)
        {
            if (started.Kind == seeingToNeed)
                Say($"unit in slot {started.Unit} sees to a need");
        }

        // A unit's active job now: the top layer it holds one on, -1 for none.
        var snapshot = session.Snapshot;
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            var layer = snapshot.ActiveLayer(slot);
            if (layer < 0)
                continue; // available
            var job = snapshot.Jobs(layer).Current(slot); // its target by its slot, Snapshot.NoSlot for none
            ShowJob(slot, session.Looks.JobLook(job.Kind), job.Target);
        }
    }
    #endregion

    #region Traits
    // The hungry units that have nothing to do: a filter of the UI.
    public static void ListHungryAndIdle(SimSession session, List<int> into)
    {
        var snapshot = session.Snapshot;
        var hungry = snapshot.Traits.Of(Traits.Hungry); // once: -1 when the data has no such trait
        into.Clear();
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            if (snapshot.Traits.Has(slot, hungry) && snapshot.ActiveLayer(slot) < 0)
                into.Add(slot);
        }
    }
    #endregion

    private static void DrawUnit(int slot, double x, double y) { }

    private static void Say(string line) { }

    private static void ShowJob(int slot, Loum.Presentation.Looks.LookId look, int target) { }
}

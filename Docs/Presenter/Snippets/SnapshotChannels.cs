using Loum.Presentation;
using Loum.Presentation.Looks;
using Messy.Content;
using Messy.Game;

namespace Messy.Snippets;

/// <summary>What a frame reads of a unit in the snapshot: its position, its job and its traits.</summary>
internal sealed class SnapshotChannelsSnippets(SimSession session)
{
    #region Positions
    // Asked once, the session made: the same channel every frame after.
    private readonly Channel<Position> _positions = session.Snapshot.Component<Position>();

    // Once a frame, after the session's step: each unit between the last two ticks, alpha of the way
    // (TickClock.Alpha), smooth at any frame rate.
    public void DrawUnits(float alpha)
    {
        for (var slot = 0; slot < session.Snapshot.Count; slot++)
        {
            if (!_positions.Has(slot))
                continue; // no position: an entity that isn't on the map, or one gone
            var (before, now) = (_positions.Previous(slot), _positions.Current(slot));
            DrawUnit(slot, Space.Tiles(before.X, now.X, alpha), Space.Tiles(before.Y, now.Y, alpha));
        }
    }
    #endregion

    #region Jobs
    // Looked up once: a job's kind is a number.
    private readonly int _seeingToNeed = session.Looks.JobKind(Jobs.ImproveNeed);

    // Which units went to see to a need in the frame's ticks (a sound, a line in the log), and each unit's job now.
    public void ShowJobs()
    {
        var snapshot = session.Snapshot;
        foreach (var started in snapshot.JobsStarted)
        {
            if (started.Kind == _seeingToNeed)
                Say($"unit in slot {started.Unit} sees to a need");
        }

        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            var layer = snapshot.ActiveLayer(slot); // the top layer it holds a job on, -1 for none
            if (layer < 0)
                continue; // available
            var job = snapshot.Jobs(layer).Current(slot); // its target by its slot, Snapshot.NoSlot for none
            ShowJob(slot, session.Looks.JobLook(job.Kind), job.Target);
        }
    }
    #endregion

    #region Traits
    // Looked up once: -1 when the data has no such trait.
    private readonly int _hungry = session.Snapshot.Traits.Of(Traits.Hungry);

    // The hungry units that have nothing to do: a filter of the UI.
    public void ListHungryAndIdle(List<int> into)
    {
        var snapshot = session.Snapshot;
        into.Clear();
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            if (snapshot.Traits.Has(slot, _hungry) && snapshot.ActiveLayer(slot) < 0)
                into.Add(slot);
        }
    }
    #endregion

    private static void DrawUnit(int slot, double x, double y) { }

    private static void Say(string line) { }

    private static void ShowJob(int slot, LookId look, int target) { }
}

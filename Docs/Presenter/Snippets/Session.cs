using Loum.Presentation;
using Messy.Content;
using Messy.Game;

namespace Messy.Snippets;

/// <summary>A session started, stepped once a frame and its snapshot read: an engine's game loop.</summary>
internal sealed class SessionSnippets : IDisposable
{
    #region StartAndStep
    private readonly SimSession _session;
    private readonly TickClock _clock;

    public SessionSnippets(ulong seed)
    {
        // A new game from the baked data and a seed, its factions picked by their handles.
        var game = MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);
        _session = new SimSession(game.Sim); // the session owns the sim from here
        _clock = new TickClock(_session.TickLength); // the data's tick rate
    }

    // Once a frame, whatever the frame's length: the ticks its time holds, 0 or more, then one snapshot.
    public void Frame(TimeSpan delta)
    {
        _session.Step(_clock.Advance(delta));
        var snapshot = _session.Snapshot;
        Draw(snapshot.Time, snapshot.Count, _clock.Alpha);
    }

    public void Dispose() => _session.Dispose(); // the snapshot, then the sim
    #endregion

    private static void Draw(SimTime time, int entities, float alpha) { }
}

/// <summary>A session whose sim runs on a thread of its own: each frame takes what it published, never waiting.</summary>
internal sealed class WorkerSessionSnippets : IDisposable
{
    #region Worker
    private readonly SimSession _session;

    public WorkerSessionSnippets(ulong seed)
    {
        var game = MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);
        _session = new SimSession(game.Sim, thread: SimThread.Worker); // the sim leaves this thread at the first step
    }

    // Once a frame: the newest snapshot the sim's clock published, drawn by the session's alpha.
    public void Frame()
    {
        _session.Step(0);
        var snapshot = _session.Snapshot;
        Draw(snapshot.Time, snapshot.Count, _session.Alpha);
    }

    // A paused game's step: one tick asked of the sim, whose snapshot a later frame takes.
    public void StepOnce()
    {
        _session.Paused = true;
        _session.Step(1);
    }

    public void Dispose() => _session.Dispose(); // the worker stopped, then the snapshot and the sim
    #endregion

    private static void Draw(SimTime time, int entities, float alpha) { }
}

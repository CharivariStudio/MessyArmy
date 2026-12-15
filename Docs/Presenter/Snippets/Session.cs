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

    #region CallbackFailed
    // The same frame, a command's callback that threw logged and the game run on: a view's bug, the step whole. Any
    // other exception is the sim's, and goes on: the game can't run on a sim that failed.
    public void FrameLoggingCallbacks(TimeSpan delta)
    {
        try
        {
            _session.Step(_clock.Advance(delta));
        }
        catch (CommandCallbackException failed)
        {
            Log($"{failed.Message}\n{failed.InnerException}"); // its command's number in the message
        }
        Draw(_session.Snapshot.Time, _session.Snapshot.Count, _clock.Alpha);
    }
    #endregion

    private static void Draw(SimTime time, int entities, float alpha) { }

    private static void Log(string line) => _ = line;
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

    #region StepAnswered
    private long _stepping = -1; // the number of the step whose ticks are still to run; -1 for none

    // Once a frame, a paused game's step asking `ticks`, 0 on most frames: its number kept while a step waits.
    public void PausedFrame(int ticks)
    {
        _session.Paused = true;
        long number;
        try
        {
            number = _session.Step(ticks);
        }
        catch (CommandCallbackException failed) // a view's bug, the step whole: its ticks asked all the same
        {
            Say(failed.Message);
            number = _session.LastStep;
        }
        if (ticks > 0)
            _stepping = number;
        if (_stepping >= 0 && _session.HasRun(_stepping)) // its own ticks run, whatever the clock ran before the pause
        {
            _stepping = -1;
            Say($"tick {_session.Tick}");
        }
    }
    #endregion

    private static void Draw(SimTime time, int entities, float alpha) { }

    private static void Say(string line) => _ = line;
}

/// <summary>A new game ordered in the running one's place, and a view telling the new game's first frame.</summary>
internal sealed class RestartSnippets(SimSession session)
{
    #region Restart
    private int _selected = -1; // a view's selection: a slot of the game it was made in
    private bool _restarting; // whether it ordered a restart whose outcome it hasn't read yet

    // A new game from `seed` in this one's place: carried out by the next step, the frames meanwhile drawing this game.
    public void NewGame(ulong seed)
    {
        session.Restart(_ => MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc).Sim);
        _restarting = true;
    }

    // Once a frame, after the step: what the view kept of the game before dropped on its first frame of the new one.
    public void Frame()
    {
        if (session.Restarting)
        {
            ShowLoading(); // an order sent now would go with the game before
        }
        else if (_restarting)
        {
            _restarting = false;
            if (session.LastRestart is { } refusal)
                Say(refusal); // refused: the game before runs on
        }
        if (session.Snapshot.Restarted)
            _selected = -1; // the channels need nothing: the game before's units are in their change lists, gone
    }
    #endregion

    internal int Selected => _selected;

    private static void ShowLoading() { }

    private static void Say(string refusal) { }
}

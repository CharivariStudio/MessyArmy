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

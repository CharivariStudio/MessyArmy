using Loum.Presentation;
using Loum.Presentation.Console;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;

namespace Messy.Snippets;

/// <summary>A command sent to the sim, and how its rejection is read.</summary>
internal static class CommandsSnippets
{
    #region Send
    // A right click's order: the unit by its id, the point in milli-tiles (Isometric.ScreenToMilliTiles). It runs
    // first in the next tick, where the sim checks it again: a unit gone or a point no route reaches is rejected then.
    public static long MoveTo(SimSession session, int slot, Position to) =>
        session.Send(new MoveUnit(session.Snapshot.IdOf(slot), to));
    #endregion
}

#region Rejection
/// <summary>
/// The player's orders the sim refused, read once a frame after the session's step: every one said in one loop, a
/// move's own reaction in it, and a building's ghost taken back when its order is refused.
/// </summary>
internal sealed class OrderFeedback(SimSession session)
{
    private long _placing; // the ghost's order, as Send returned it; 0 for none

    // A building shown at once where the player put it, before the sim has answered.
    public void Place(int x, int y)
    {
        _placing = session.Send(PlaceBuilding.Of(BakedContent.Data, Buildings.Warehouse, x, y));
        ShowGhost(x, y);
    }

    // Once a frame, after the session's step.
    public void Frame()
    {
        var snapshot = session.Snapshot;

        // Any rejection, said by its name ("Unreachable") or a message keyed by its refusal: no code per command.
        foreach (var rejection in snapshot.Rejections)
        {
            Log($"order {rejection.Sequence} refused: {rejection.Name}");
            if (rejection.Is(out MoveRefusal why) && why == MoveRefusal.Unreachable)
                Flash("no way there"); // a move's own reaction: false for any other command's rejection
        }

        if (snapshot.Restarted && _placing != 0)
        {
            HideGhost(); // a new game: the order went with the game before, its number another order's now
            _placing = 0;
        }

        // The answer to one order, by the number Send returned, in the frame it ran: Ran lists it, refused or not.
        if (_placing != 0 && snapshot.Ran.Contains(_placing))
        {
            HideGhost(); // the sim's answer wins: the building drawn by the map's views now, or none
            if (snapshot.Rejected(_placing, out PlaceRefusal refusal))
                Log($"can't build there: {refusal}");
            _placing = 0;
        }
    }

    private static void ShowGhost(int x, int y) => _ = (x, y);

    private static void HideGhost() { }

    private static void Log(string line) => _ = line;

    private static void Flash(string message) => _ = message;
}
#endregion

#region Console
/// <summary>
/// The sim's commands in the console, for as long as a session runs: each typed by its name and its fields, answered
/// once its tick has run, "ran", or "rejected: " and its reason by its command's refusals (MoveRefusal.NoSuchUnit).
/// </summary>
internal sealed class ConsoleSession : IDisposable
{
    private readonly SimSession _session;
    private readonly IConsole _console;
    private readonly SimCommands _commands;

    // Once a session: the parsers of the game's own types first, then the commands that read them.
    public ConsoleSession(SimSession session, IConsole console)
    {
        (_session, _console) = (session, console);
        console.Context.Parsers.Add(new TilesParser()); // move_unit's Position
        // Loum's own beside the game's: crew_of, entry_of and unassign too.
        _commands = new SimCommands([Loum.LoumCommands.Catalogue, LoumCommands.Catalogue], session, console);
        console.Add(_commands);
    }

    // Once a frame: the ticks, then the answers to the lines whose tick has run, read in the step's snapshot. Answer
    // after every step: the next step's snapshot holds only its own rejections.
    public void Frame(int ticks)
    {
        _session.Step(ticks);
        _commands.Answer();
    }

    // A line typed: pending until its tick has run; its answer, the log's last line once it's failed.
    public async Task<string?> Run(string line) =>
        await _console.Submit(line) == ConsoleStatus.Failed ? _console.Log.Last?.Text : null; // "rejected: NoSuchUnit"

    // The session going: what still waits fails, saying why, and the commands leave the console.
    public void Dispose()
    {
        _commands.Abandon("the game ended");
        _console.Remove(_commands);
    }
}
#endregion

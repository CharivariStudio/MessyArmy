using Loum.Presentation;
using Loum.Presentation.Console;
using Messy.Game;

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
        _commands = new SimCommands(LoumCommands.Catalogue, session, console); // one per session
        console.Add(_commands);
    }

    // Once a frame: the ticks, then the answers to the lines whose tick has run.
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

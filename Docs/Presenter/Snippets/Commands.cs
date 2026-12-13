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

    #region Rejection
    // The sim's commands in the console: each typed by its name and its fields, answered once its tick has run,
    // "ran", or "rejected: " and its reason by its command's refusals (MoveRefusal.NoSuchUnit).
    public static async Task<string?> MoveFromConsole(SimSession session, IConsole console)
    {
        console.Context.Parsers.Add(new TilesParser()); // move_unit's Position, before the commands that read it
        var commands = new SimCommands(LoumCommands.Catalogue, session, console); // one per session
        console.Add(commands);

        var answer = console.Submit("move_unit 999999 3,4.5"); // pending until its tick has run
        session.Step(1);
        commands.Answer(); // after every step: what the ticks ran or rejected
        return await answer == ConsoleStatus.Failed ? console.Log.Last?.Text : null; // "rejected: NoSuchUnit"
    }
    #endregion
}

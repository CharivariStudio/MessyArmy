namespace Loum.Authoring;

/// <summary>
/// The artist's to-do of a game's looks (decisions 101 and 505): each look's asset slots set neither in the data nor in
/// the engine, as the game's program reads them from its engine's files, and what it couldn't read there. <c>check</c>
/// says it as a group of its own, never an error or a warning; Loum.Authoring reads no engine's file (decision 97), so
/// the game's program gives it (<see cref="DataCommands.Run(string[], GameDefinition, string, Func{string, ArtistToDo?}?, string[])"/>).
/// </summary>
/// <param name="Lines">One per look with an unset slot, <c>buildings.warehouse: icon, prefab</c>, in the data's order.</param>
/// <param name="Notes">What couldn't be read for it (a file the engine's reader refuses), each said once.</param>
public sealed record ArtistToDo(IReadOnlyList<string> Lines, IReadOnlyList<string> Notes);

namespace Loum.Presentation.Console;

/// <summary>
/// The console's own commands' names (#225, #226): what <c>CommandConsole</c> answers itself, and what both
/// generators refuse as a command's name. One file, linked into Loum.Generators and Loum.Presentation.Generators, so
/// a new one is refused everywhere at once.
/// </summary>
internal static class ConsoleOwnNames
{
    /// <summary>Lists the commands, or says how one is typed.</summary>
    public const string Help = "help";

    /// <summary>Lists the commands' names.</summary>
    public const string Commands = "commands";

    /// <summary>Clears the log.</summary>
    public const string Clear = "clear";

    /// <summary>Whether <paramref name="name"/> is one of them.</summary>
    public static bool Contains(string name) => name is Help or Commands or Clear;
}

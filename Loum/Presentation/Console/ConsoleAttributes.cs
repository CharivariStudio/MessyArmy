namespace Loum.Presentation.Console;

/// <summary>
/// A method the console runs by name (#225). Its class is partial: Loum.Presentation.Generators makes it an
/// <see cref="IConsoleCommands"/>, describing each such method from its signature and its doc comment (the
/// <c>&lt;summary&gt;</c> its help, each <c>&lt;param&gt;</c> its parameter's), and whoever holds the class adds it to
/// the console, <c>console.Add(this)</c>. Its parameters are read by the console's parsers (a type no parser reads
/// fails the build); it returns <c>void</c>, <c>string</c>, <see cref="ConsoleResult"/>, or a <c>ValueTask</c> or
/// <c>Task</c> of nothing, a string or a result, for one that answers later.
/// </summary>
/// <param name="name">What's typed: lowercase words of letters, digits and <c>_</c>, joined by <c>.</c>
/// (<c>camera.goto</c>).</param>
/// <example>
/// A command over the session's map, added while its owner holds it:
/// <code source="Docs/Presenter/Snippets/ConsoleCommands.cs" region="Command" lang="csharp"/>
/// </example>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ConsoleCommandAttribute(string name) : Attribute
{
    /// <summary>What's typed.</summary>
    public string Name { get; } = name;

    /// <summary>Dev builds only: a cheat, compiled out of a release build.</summary>
    public bool DevOnly { get; init; }
}

/// <summary>
/// A parser of the game's own, for the console's commands' parameters of <see cref="Type"/> (#225): the class
/// implements <see cref="IConsoleParser{T}"/> of that type. The generator reads the mark, so a command taking the type
/// builds; the parser is added to the console at run time, <c>console.Context.Parsers.Add(new PositionParser())</c>.
/// </summary>
/// <param name="type">The type it reads.</param>
/// <example>
/// A point typed in tiles, read as the sim's milli-tiles:
/// <code source="Docs/Presenter/Snippets/ConsoleCommands.cs" region="Parser" lang="csharp"/>
/// </example>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ConsoleParserAttribute(Type type) : Attribute
{
    /// <summary>The type it reads.</summary>
    public Type Type { get; } = type;
}

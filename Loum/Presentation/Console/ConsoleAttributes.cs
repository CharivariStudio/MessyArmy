namespace Loum.Presentation.Console;

/// <summary>
/// Makes a method a command of the in-game console, run by the name typed: <c>[ConsoleCommand("camera.goto")]</c>.
/// Mark the method, make its class <c>partial</c>, and add an object of the class to the console while it's there,
/// <c>console.Add(this)</c>, removing it when it goes, <c>console.Remove(this)</c>: a command lives as long as its
/// owner. The method's <c>&lt;summary&gt;</c> is the command's help, each <c>&lt;param&gt;</c> its parameter's.
/// </summary>
/// <remarks>
/// <para>
/// #225. Loum.Presentation.Generators writes the rest at build time, with no registration and no reflection: it makes
/// the class an <see cref="IConsoleCommands"/>, describing each marked method from its signature and its doc comment.
/// </para>
/// <para>
/// A parameter is read from what's typed by the console's parsers: <c>int</c>, <c>long</c>, <c>float</c>,
/// <c>double</c>, <c>bool</c>, <c>string</c>, a unit's <c>SimId</c>, an enum's member by name, a data entry's
/// <c>Ref&lt;T&gt;</c> by key; another type needs a parser of the game's (<see cref="ConsoleParserAttribute"/>). A
/// default value makes a parameter optional. The method returns <c>void</c>, <c>string</c>,
/// <see cref="ConsoleResult"/>, or a <c>ValueTask</c> or <c>Task</c> of nothing, a string or a result, for an answer
/// that comes later; what it throws is its failure, said in the log. A mistake is a build error at its place,
/// LOUM1501 to LOUM1512: a class not partial, a parameter no parser reads, a return the console can't read.
/// </para>
/// </remarks>
/// <param name="name">
/// What's typed: lowercase words of letters, digits and <c>_</c>, joined by <c>.</c> (<c>camera.goto</c>). The
/// console's own, <c>help</c>, <c>commands</c> and <c>clear</c>, are taken.
/// </param>
/// <example>
/// A command over the session's map, added while its owner holds it:
/// <code source="Docs/Presenter/Snippets/ConsoleCommands.cs" region="Command" lang="csharp"/>
/// </example>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ConsoleCommandAttribute(string name) : Attribute
{
    /// <summary>The command's name: what's typed to run it.</summary>
    public string Name { get; } = name;

    /// <summary>
    /// True for a command of dev builds only, such as a cheat: a release build leaves it out. False unless set,
    /// <c>[ConsoleCommand("gold.add", DevOnly = true)]</c>.
    /// </summary>
    /// <remarks>
    /// The generated code puts the command under <c>#if LOUM_NAMES</c>, which a release build doesn't define.
    /// </remarks>
    public bool DevOnly { get; init; }
}

/// <summary>
/// Marks a parser of the game's own, so the console's commands can take parameters of <see cref="Type"/>, a type the
/// console doesn't read by itself (a point typed in tiles, say): <c>[ConsoleParser(typeof(Position))]</c> on a class
/// implementing <see cref="IConsoleParser{T}"/> of that type. Add an instance to the console before the commands that
/// use it, <c>console.Context.Parsers.Add(new PositionParser())</c>.
/// </summary>
/// <remarks>
/// #225. The generator reads the mark at build time, so a command taking the type builds; the parser itself is added at
/// run time. A class whose mark names a type it doesn't read is a build error, LOUM1510.
/// </remarks>
/// <param name="type">The type the parser reads.</param>
/// <example>
/// A point typed in tiles, read as the sim's milli-tiles:
/// <code source="Docs/Presenter/Snippets/ConsoleCommands.cs" region="Parser" lang="csharp"/>
/// </example>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ConsoleParserAttribute(Type type) : Attribute
{
    /// <summary>The type the parser reads.</summary>
    public Type Type { get; } = type;
}

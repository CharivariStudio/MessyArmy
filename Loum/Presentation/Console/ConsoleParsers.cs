using System.Globalization;
using Loum.Authoring;
using Loum.Core;

namespace Loum.Presentation.Console;

/// <summary>
/// A console parser, whatever type it reads: its type's name, as the console's help and hints show it. Implement
/// <see cref="IConsoleParser{T}"/>, which adds the reading.
/// </summary>
public interface IConsoleParser
{
    /// <summary>
    /// The type's name as help and hints show it, short and in the player's words: <c>float</c> in
    /// <c>&lt;zoom: float&gt;</c>, <c>tiles x,y</c> for a point typed in tiles.
    /// </summary>
    string TypeName { get; }
}

/// <summary>
/// Reads a console command's argument of type <typeparamref name="T"/> from what's typed, and offers what it may be
/// for Tab's completion. Write one for a parameter type the console doesn't read by itself: mark the class
/// <see cref="ConsoleParserAttribute"/> with the type, and add an instance before the commands that use it,
/// <c>console.Context.Parsers.Add(new PositionParser())</c>.
/// </summary>
/// <typeparam name="T">The type it reads.</typeparam>
/// <remarks>
/// #225. Loum's own, for <c>int</c>, <c>long</c>, <c>float</c>, <c>double</c>, <c>bool</c>, <c>string</c> and
/// <see cref="SimId"/>, are in every console; an enum's and a data entry's come with the parameter. What a parser
/// throws while reading is the line's failure, said in the log; while completing, it offers nothing.
/// </remarks>
/// <example>
/// A point typed in tiles, read as the sim's milli-tiles:
/// <code source="Docs/Presenter/Snippets/ConsoleCommands.cs" region="Parser" lang="csharp"/>
/// </example>
public interface IConsoleParser<T> : IConsoleParser
{
    /// <summary>
    /// Reads the value an argument says, or says why it says none: the console checks every argument this way before
    /// the command runs, and refuses the line on the first that isn't read.
    /// </summary>
    /// <param name="text">The argument, its quotes removed.</param>
    /// <param name="context">What the console knows: the game's data, for a parser that reads entries.</param>
    /// <param name="value">The value read; <c>default</c> when it isn't.</param>
    /// <param name="problem">
    /// Why it isn't, for the log, which names the parameter before it (<c>'x' isn't a whole number</c>); null when it
    /// is.
    /// </param>
    /// <returns>True when <paramref name="text"/> is a value of <typeparamref name="T"/>.</returns>
    bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out T value, out string? problem);

    /// <summary>
    /// Adds what an argument starting with <paramref name="start"/> may be, for Tab: each whole, in the order shown.
    /// Add nothing when there's nothing to offer, a number.
    /// </summary>
    /// <param name="start">
    /// What's typed of the argument so far, its quotes removed: offer only what starts with it.
    /// </param>
    /// <param name="context">What the console knows: the game's data, for a parser that reads entries.</param>
    /// <param name="into">Where to add them; the console quotes those with a space.</param>
    void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into);
}

/// <summary>
/// What a console reads its commands' arguments with: its parsers, to which a game adds its own, and the game's data,
/// from which a parameter naming an entry (a <see cref="Ref{T}"/>) reads and completes its keys. The game sets
/// <see cref="Data"/> once its data is loaded.
/// </summary>
public sealed class ConsoleContext
{
    /// <summary>
    /// An empty context, with Loum's parsers and no data. A console makes its own, <see cref="IConsole.Context"/>, the
    /// one its commands are read with.
    /// </summary>
    public ConsoleContext() { }

    /// <summary>The console's parsers, Loum's own among them: add a game's own here.</summary>
    public ConsoleParsers Parsers { get; } = new();

    /// <summary>
    /// The game's data, from which a parameter naming an entry reads its keys; null until the game sets it, and an
    /// entry can't be typed meanwhile.
    /// </summary>
    public GameData? Data { get; set; }
}

/// <summary>
/// The parsers a console reads its commands' arguments with, one per type: <c>int</c>, <c>long</c>, <c>float</c>,
/// <c>double</c>, <c>bool</c>, <c>string</c> and <see cref="SimId"/> from the start. Add a game's own with
/// <see cref="Add{T}"/>, before the commands that use it, or replace one of Loum's the same way (a
/// <see cref="SimIdParser"/> that knows the player's selection).
/// </summary>
/// <remarks>#225. An enum's and a data entry's parsers are the parameter's own, never listed here.</remarks>
public sealed class ConsoleParsers
{
    private readonly Dictionary<Type, IConsoleParser> _parsers = [];

    /// <summary>Loum's parsers, for a new console.</summary>
    internal ConsoleParsers()
    {
        Add(new IntParser());
        Add(new LongParser());
        Add(new FloatParser());
        Add(new DoubleParser());
        Add(new BoolParser());
        Add(new StringParser());
        Add(new SimIdParser());
    }

    /// <summary>
    /// Reads <typeparamref name="T"/> with <paramref name="parser"/> from now on, in place of any other: add it before
    /// the commands that take a <typeparamref name="T"/>, which the console refuses until then.
    /// </summary>
    /// <typeparam name="T">The type it reads.</typeparam>
    /// <param name="parser">The parser.</param>
    /// <exception cref="ArgumentNullException"><paramref name="parser"/> is null.</exception>
    public void Add<T>(IConsoleParser<T> parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parsers[typeof(T)] = parser;
    }

    /// <summary>Whether a parser reads <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The type.</typeparam>
    public bool Has<T>() => _parsers.ContainsKey(typeof(T));

    /// <summary>The parser of <typeparamref name="T"/>.</summary>
    /// <exception cref="InvalidOperationException">None reads it.</exception>
    internal IConsoleParser<T> Get<T>() =>
        _parsers.TryGetValue(typeof(T), out var parser)
            ? (IConsoleParser<T>)parser
            : throw new InvalidOperationException(
                $"No console parser reads {typeof(T).Name}: add one, console.Context.Parsers.Add(new ...Parser())"
            );
}

/// <summary>A whole number, as C# writes it, in the invariant culture.</summary>
internal sealed class IntParser : IConsoleParser<int>
{
    /// <inheritdoc/>
    public string TypeName => "int";

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out int value, out string? problem)
    {
        var read = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        problem = read ? null : $"'{text}' isn't a whole number";
        return read;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
}

/// <summary>A whole number, up to a long's.</summary>
internal sealed class LongParser : IConsoleParser<long>
{
    /// <inheritdoc/>
    public string TypeName => "long";

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out long value, out string? problem)
    {
        var read = long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        problem = read ? null : $"'{text}' isn't a whole number";
        return read;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
}

/// <summary>A finite number, a point for decimals whatever the culture.</summary>
internal sealed class FloatParser : IConsoleParser<float>
{
    /// <inheritdoc/>
    public string TypeName => "float";

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out float value, out string? problem)
    {
        var read =
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
        problem = read ? null : $"'{text}' isn't a number (a point for decimals: 2.5)";
        return read;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
}

/// <summary>A finite number, a point for decimals whatever the culture.</summary>
internal sealed class DoubleParser : IConsoleParser<double>
{
    /// <inheritdoc/>
    public string TypeName => "double";

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out double value, out string? problem)
    {
        var read =
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
        problem = read ? null : $"'{text}' isn't a number (a point for decimals: 2.5)";
        return read;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
}

/// <summary><c>true</c> or <c>false</c>, <c>on</c> or <c>off</c>, any case.</summary>
internal sealed class BoolParser : IConsoleParser<bool>
{
    /// <inheritdoc/>
    public string TypeName => "bool";

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out bool value, out string? problem)
    {
        value =
            text.Equals("true", StringComparison.OrdinalIgnoreCase)
            || text.Equals("on", StringComparison.OrdinalIgnoreCase);
        var read =
            value
            || text.Equals("false", StringComparison.OrdinalIgnoreCase)
            || text.Equals("off", StringComparison.OrdinalIgnoreCase);
        problem = read ? null : $"'{text}' isn't true or false";
        return read;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into)
    {
        Completions.AddStarting(into, start, "true");
        Completions.AddStarting(into, start, "false");
    }
}

/// <summary>The text as typed; quotes keep spaces in it.</summary>
internal sealed class StringParser : IConsoleParser<string>
{
    /// <inheritdoc/>
    public string TypeName => "text";

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out string value, out string? problem)
    {
        value = text.ToString();
        problem = null;
        return true;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
}

/// <summary>
/// Reads a unit typed in the console: its <see cref="SimId"/>, the number the sim gave it (from 1), or, when the parser
/// is made knowing the player's selection, <c>selected</c> for the unit selected. Every console reads a unit by its
/// number from the start; to have it take <c>selected</c> too, replace the console's with one made knowing the
/// selection, <c>console.Context.Parsers.Add(new SimIdParser(() =&gt; _selected))</c>.
/// </summary>
/// <param name="selected">
/// Gives the unit selected now, or none when nothing is; null, the default, for a presenter with no selection, which
/// doesn't offer <c>selected</c>.
/// </param>
public sealed class SimIdParser(Func<SimId?>? selected = null) : IConsoleParser<SimId>
{
    private const string Selected = "selected";

    /// <inheritdoc/>
    public string TypeName => "unit";

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out SimId value, out string? problem)
    {
        value = default;
        if (selected is not null && text.Equals(Selected, StringComparison.OrdinalIgnoreCase))
        {
            if (selected() is { } unit)
            {
                value = unit;
                problem = null;
                return true;
            }

            problem = "no unit is selected";
            return false;
        }

        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            value = new SimId(id);
            problem = null;
            return true;
        }

        problem = selected is null
            ? $"'{text}' isn't a unit's id (from 1)"
            : $"'{text}' isn't a unit's id (from 1) or selected";
        return false;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        if (selected is not null)
            Completions.AddStarting(into, start, Selected);
    }
}

/// <summary>An enum's member by its name, any case; completed with the names, as declared.</summary>
/// <typeparam name="T">The enum.</typeparam>
internal sealed class EnumParser<T> : IConsoleParser<T>
    where T : struct, Enum
{
    // Read once: Enum.GetNames builds a new array each call.
    private static readonly string[] Names = Enum.GetNames<T>();

    /// <inheritdoc/>
    public string TypeName => typeof(T).Name;

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out T value, out string? problem)
    {
        foreach (var name in Names)
        {
            if (text.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = Enum.Parse<T>(name);
                problem = null;
                return true;
            }
        }

        value = default;
        problem = $"'{text}' isn't one of {string.Join(", ", Names)}";
        return false;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into)
    {
        foreach (var name in Names)
            Completions.AddStarting(into, start, name);
    }
}

/// <summary>An entry of the data's section <typeparamref name="T"/> by its key, completed with the section's keys.</summary>
/// <typeparam name="T">The section's entry type.</typeparam>
internal sealed class EntryParser<T> : IConsoleParser<Ref<T>>
    where T : struct, ISectionData<T>
{
    /// <inheritdoc/>
    public string TypeName => typeof(T).Name;

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out Ref<T> value, out string? problem)
    {
        value = default;
        if (context.Data is not { } data)
        {
            problem = "the game's data isn't loaded yet";
            return false;
        }

        if (data.TryFind<T>(text.ToString(), out var id))
        {
            value = id.AsRef;
            problem = null;
            return true;
        }

        problem = $"no {typeof(T).Name} is keyed '{text}'";
        return false;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into)
    {
        if (context.Data is not { } data)
            return;
        foreach (var id in data.Ids<T>())
            Completions.AddStarting(into, start, data.Key(id));
    }
}

/// <summary>The completions' one rule: a candidate is offered when it starts with what's typed, any case.</summary>
internal static class Completions
{
    /// <summary>Adds <paramref name="candidate"/> when it starts with <paramref name="start"/>, any case.</summary>
    public static void AddStarting(List<string> into, ReadOnlySpan<char> start, string candidate)
    {
        if (candidate.AsSpan().StartsWith(start, StringComparison.OrdinalIgnoreCase))
            into.Add(candidate);
    }
}

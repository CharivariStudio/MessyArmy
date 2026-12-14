using System.ComponentModel;
using Loum.Authoring;

namespace Loum.Presentation.Console;

/// <summary>
/// An object whose commands the console runs: what <see cref="IConsole.Add"/> takes. A game doesn't implement it:
/// marking a partial class's methods <see cref="ConsoleCommandAttribute"/> makes the class one. Whoever holds the
/// object adds it to the console and removes it when it's gone, so its commands live as long as it does.
/// </summary>
/// <remarks>
/// #225. Written by Loum.Presentation.Generators for a partial class with <see cref="ConsoleCommandAttribute"/>
/// methods; Loum's <see cref="SimCommands"/> is one too, for the sim's commands.
/// </remarks>
public interface IConsoleCommands
{
    /// <summary>
    /// Its commands, described, the dev-only ones last: a generated class's is a static array of its class.
    /// </summary>
    ReadOnlySpan<ConsoleCommandInfo> Commands { get; }

    /// <summary>Runs one of its commands, with its arguments: the console calls it once they're checked.</summary>
    /// <param name="command">The command's place in <see cref="Commands"/>.</param>
    /// <param name="arguments">Its arguments, checked: valid only until this returns.</param>
    /// <returns>The command's answer, done or to come.</returns>
    ValueTask<ConsoleResult> Run(int command, ConsoleArguments arguments);
}

/// <summary>
/// A command as the console knows it: its name, its help and its parameters, in order. What <see cref="ConsoleHint"/>
/// gives a view, to show how the command is typed.
/// </summary>
/// <remarks>
/// Built by generated code, once per class; for the sim's commands, by <see cref="SimCommands"/> from their catalogue.
/// </remarks>
public sealed class ConsoleCommandInfo
{
    private readonly ConsoleParameter[] _parameters;

    /// <summary>A command, for generated code.</summary>
    /// <param name="name">What's typed.</param>
    /// <param name="summary">Its help, from its doc comment; empty when it has none.</param>
    /// <param name="parameters">Its parameters, in order, the optional ones last.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ConsoleCommandInfo(string name, string summary, ConsoleParameter[] parameters)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(parameters);
        Name = name;
        Summary = summary;
        _parameters = parameters;
        foreach (var parameter in parameters)
        {
            if (!parameter.Optional)
                Required++;
        }
    }

    /// <summary>Its name: what's typed to run it.</summary>
    public string Name { get; }

    /// <summary>
    /// Its help, from its doc comment, a method's or a sim command's record's; empty when it has none.
    /// </summary>
    public string Summary { get; }

    /// <summary>Its parameters, in order, the optional ones last.</summary>
    public ReadOnlySpan<ConsoleParameter> Parameters => _parameters;

    /// <summary>How many arguments it needs at least: its parameters but the optional ones.</summary>
    public int Required { get; }

    /// <summary>
    /// How it's typed, its parameters by name and type, an optional one in brackets:
    /// <c>camera.zoom &lt;zoom: float&gt; [smooth: bool]</c>.
    /// </summary>
    /// <param name="context">The console's context, whose parsers name the parameters' types.</param>
    /// <exception cref="InvalidOperationException">
    /// A parameter's type has no parser in <paramref name="context"/>.
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    public string Signature(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var text = new System.Text.StringBuilder(Name);
        foreach (var parameter in _parameters)
        {
            var (open, close) = parameter.Optional ? ('[', ']') : ('<', '>');
            text.Append(' ').Append(open).Append(parameter.Name).Append(": ");
            text.Append(parameter.TypeName(context)).Append(close);
        }

        return text.ToString();
    }
}

/// <summary>
/// A parameter of a console command, whatever its type: its name, its help, and how its argument is read. What a view
/// reads from <see cref="ConsoleCommandInfo.Parameters"/> to show it.
/// </summary>
/// <remarks>
/// Made by generated code, through <see cref="Of{T}"/>, <see cref="Enum{T}"/> and <see cref="Entry{T}"/>.
/// </remarks>
public abstract class ConsoleParameter
{
    private protected ConsoleParameter(string name, string summary, bool optional)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(summary);
        Name = name;
        Summary = summary;
        Optional = optional;
    }

    /// <summary>Its name, as the method declares it.</summary>
    public string Name { get; }

    /// <summary>
    /// Its help, from its method's <c>&lt;param&gt;</c>, or a sim command's field's doc comment; empty when it has
    /// none.
    /// </summary>
    public string Summary { get; }

    /// <summary>Whether it may be left out: the method gives it a default value.</summary>
    public bool Optional { get; }

    /// <summary>A parameter read by the console's parser of <typeparamref name="T"/>, for generated code.</summary>
    /// <typeparam name="T">Its type.</typeparam>
    /// <param name="name">Its name, as the method declares it.</param>
    /// <param name="summary">Its help; empty when it has none.</param>
    /// <param name="optional">Whether it may be left out.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="name"/> or <paramref name="summary"/> is null.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ConsoleParameter<T> Of<T>(string name, string summary, bool optional = false) =>
        new(name, summary, optional, null);

    /// <summary>A parameter naming a member of the enum <typeparamref name="T"/>, for generated code.</summary>
    /// <typeparam name="T">The enum.</typeparam>
    /// <param name="name">Its name, as the method declares it.</param>
    /// <param name="summary">Its help; empty when it has none.</param>
    /// <param name="optional">Whether it may be left out.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="name"/> or <paramref name="summary"/> is null.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ConsoleParameter<T> Enum<T>(string name, string summary, bool optional = false)
        where T : struct, System.Enum => new(name, summary, optional, new EnumParser<T>());

    /// <summary>
    /// A parameter naming an entry of the section <typeparamref name="T"/> by its key, for generated code.
    /// </summary>
    /// <typeparam name="T">The section.</typeparam>
    /// <param name="name">Its name, as the method declares it.</param>
    /// <param name="summary">Its help; empty when it has none.</param>
    /// <param name="optional">Whether it may be left out.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="name"/> or <paramref name="summary"/> is null.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ConsoleParameter<Ref<T>> Entry<T>(string name, string summary, bool optional = false)
        where T : struct, ISectionData<T> => new(name, summary, optional, new EntryParser<T>());

    /// <summary>
    /// Its type's name in a hint and in help, <c>float</c>: its parser's <see cref="IConsoleParser.TypeName"/>.
    /// </summary>
    /// <param name="context">The console's context, whose parsers read it.</param>
    public abstract string TypeName(ConsoleContext context);

    /// <summary>Whether the context has a parser for it.</summary>
    internal abstract bool HasParser(ConsoleContext context);

    /// <summary>Why <paramref name="text"/> isn't a value of it; null when it is.</summary>
    internal abstract string? Check(ReadOnlySpan<char> text, ConsoleContext context);

    /// <summary>Adds what its argument starting <paramref name="start"/> may be.</summary>
    internal abstract void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into);
}

/// <summary>
/// A console command's parameter of type <typeparamref name="T"/>: read by its own parser (an enum's, an entry's), or
/// else by the console's parser of its type.
/// </summary>
/// <typeparam name="T">Its type.</typeparam>
public sealed class ConsoleParameter<T> : ConsoleParameter
{
    private readonly IConsoleParser<T>? _own;

    /// <summary>A parameter read by <paramref name="own"/>, or by the console's parser of its type when null.</summary>
    internal ConsoleParameter(string name, string summary, bool optional, IConsoleParser<T>? own)
        : base(name, summary, optional) => _own = own;

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The console has no parser of <typeparamref name="T"/>.</exception>
    public override string TypeName(ConsoleContext context) => Parser(context).TypeName;

    /// <inheritdoc/>
    internal override bool HasParser(ConsoleContext context) => _own is not null || context.Parsers.Has<T>();

    /// <inheritdoc/>
    internal override string? Check(ReadOnlySpan<char> text, ConsoleContext context) =>
        Parser(context).TryParse(text, context, out _, out var error) ? null : error ?? "it can't be read";

    /// <inheritdoc/>
    internal override void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) =>
        Parser(context).Complete(start, context, into);

    /// <summary>The value of <paramref name="text"/>, already checked.</summary>
    internal T Read(ReadOnlySpan<char> text, ConsoleContext context) =>
        Parser(context).TryParse(text, context, out var value, out var error)
            ? value
            : throw new InvalidOperationException($"{Name}: {error}");

    private IConsoleParser<T> Parser(ConsoleContext context) => _own ?? context.Parsers.Get<T>();
}

/// <summary>
/// A command's arguments as typed, checked against its parameters before it runs: what the console hands
/// <see cref="IConsoleCommands.Run"/>, and the generated code reads into the method's parameters. A game's code doesn't
/// read them itself.
/// </summary>
/// <remarks>
/// #225. Each is read again by its parameter's parser when the generated code asks for it, so no value is boxed. Valid
/// only until <see cref="IConsoleCommands.Run"/> returns: a command that waits reads its arguments first, as a call's
/// arguments are.
/// </remarks>
public readonly struct ConsoleArguments
{
    private readonly string _line;
    private readonly IReadOnlyList<Range> _tokens; // the command's name first
    private readonly ConsoleCommandInfo _command;
    private readonly ConsoleContext _context;

    /// <summary>A line's arguments for <paramref name="command"/>, its words' ranges in <paramref name="tokens"/>, the name first.</summary>
    internal ConsoleArguments(
        string line,
        IReadOnlyList<Range> tokens,
        ConsoleCommandInfo command,
        ConsoleContext context
    )
    {
        _line = line;
        _tokens = tokens;
        _command = command;
        _context = context;
    }

    /// <summary>The line typed, its command's name first; empty for arguments the console never made.</summary>
    internal string Line => _line ?? "";

    /// <summary>How many arguments were typed: 0 for arguments the console never made (<c>default</c>).</summary>
    public int Count => _tokens is null ? 0 : _tokens.Count - 1;

    /// <summary>The argument at <paramref name="index"/>, read as its parameter's type, for generated code.</summary>
    /// <typeparam name="T">The parameter's type.</typeparam>
    /// <param name="index">The parameter's place, from 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// No argument was typed at <paramref name="index"/>: it is <see cref="Count"/> or more, or negative.
    /// </exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't the parameter's type.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public T Get<T>(int index) => Read<T>(index);

    /// <summary>The argument at <paramref name="index"/>: what <see cref="Get{T}(int)"/>, the door, reads with.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No argument was typed there.</exception>
    /// <exception cref="InvalidOperationException">The type isn't the parameter's.</exception>
    internal T Read<T>(int index)
    {
        if (index < 0 || index >= Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                index,
                $"Only {Count} typed: read an argument below that, or an optional one with its fallback"
            );
        }
        if (_command.Parameters[index] is not ConsoleParameter<T> parameter)
        {
            throw new InvalidOperationException(
                $"{_command.Name}'s parameter {index} isn't a {typeof(T).Name}: the generated code is out of date"
            );
        }

        return parameter.Read(_line.AsSpan()[_tokens[index + 1]], _context);
    }

    /// <summary>
    /// The argument at <paramref name="index"/>, or <paramref name="fallback"/> when it wasn't typed, for generated
    /// code: an optional parameter's. Arguments the console never made (<c>default</c>) give the fallback.
    /// </summary>
    /// <typeparam name="T">The parameter's type.</typeparam>
    /// <param name="index">The parameter's place, from 0.</param>
    /// <param name="fallback">The parameter's default value.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="T"/> isn't the parameter's type.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public T Get<T>(int index, T fallback) => index < Count ? Get<T>(index) : fallback;
}

/// <summary>
/// For generated code: turns what a console command returns into the console's one answer, a
/// <see cref="ValueTask{TResult}"/> of a <see cref="ConsoleResult"/>. A game's code doesn't call it.
/// </summary>
/// <remarks>#225. An answer already done allocates nothing.</remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ConsoleReturns
{
    /// <summary>The answer of a command that returns nothing: done.</summary>
    public static ValueTask<ConsoleResult> Done() => new(ConsoleResult.Done());

    /// <summary>The answer of a command that returns its text: a success saying it.</summary>
    /// <param name="text">What it returned.</param>
    public static ValueTask<ConsoleResult> Of(string? text) => new(ConsoleResult.Done(text));

    /// <summary>The answer of a command that returns its result.</summary>
    /// <param name="result">What it returned.</param>
    public static ValueTask<ConsoleResult> Of(ConsoleResult result) => new(result);

    /// <summary>The answer of a command that returns a wait for nothing: done when it is.</summary>
    /// <param name="wait">What it returned.</param>
    public static ValueTask<ConsoleResult> Of(ValueTask wait) =>
        wait.IsCompletedSuccessfully ? new(ConsoleResult.Done()) : Waited(wait);

    /// <summary>The answer of a command that returns a wait for its text: a success saying it.</summary>
    /// <param name="wait">What it returned.</param>
    public static ValueTask<ConsoleResult> Of(ValueTask<string?> wait) =>
        wait.IsCompletedSuccessfully ? new(ConsoleResult.Done(wait.Result)) : Waited(wait);

    /// <summary>The answer of a command that returns a wait for its result.</summary>
    /// <param name="wait">What it returned.</param>
    public static ValueTask<ConsoleResult> Of(ValueTask<ConsoleResult> wait) => wait;

    /// <summary>The answer of a command that returns a task of nothing: done when it is.</summary>
    /// <param name="task">What it returned.</param>
    public static ValueTask<ConsoleResult> Of(Task task) => Of(new ValueTask(task));

    /// <summary>The answer of a command that returns a task of its text: a success saying it.</summary>
    /// <param name="task">What it returned.</param>
    public static ValueTask<ConsoleResult> Of(Task<string?> task) => Of(new ValueTask<string?>(task));

    /// <summary>The answer of a command that returns a task of its result.</summary>
    /// <param name="task">What it returned.</param>
    public static ValueTask<ConsoleResult> Of(Task<ConsoleResult> task) => new(task);

    private static async ValueTask<ConsoleResult> Waited(ValueTask wait)
    {
        await wait.ConfigureAwait(true); // the presenter's thread, where the command began
        return ConsoleResult.Done();
    }

    private static async ValueTask<ConsoleResult> Waited(ValueTask<string?> wait) =>
        ConsoleResult.Done(await wait.ConfigureAwait(true));
}

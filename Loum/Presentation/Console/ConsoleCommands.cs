using System.ComponentModel;
using Loum.Authoring;

namespace Loum.Presentation.Console;

/// <summary>
/// An object whose commands the console runs (#225): written by Loum.Presentation.Generators for a partial class with
/// <see cref="ConsoleCommandAttribute"/> methods, never by hand. Whoever holds it adds it to the console and removes it
/// when it's gone, so its commands live as long as it does.
/// </summary>
public interface IConsoleCommands
{
    /// <summary>Its commands, described: a static array of its class, the dev-only ones last.</summary>
    ReadOnlySpan<ConsoleCommandInfo> Commands { get; }

    /// <summary>Runs its command at <paramref name="command"/> in <see cref="Commands"/>, with its arguments.</summary>
    /// <param name="command">The command's place in <see cref="Commands"/>.</param>
    /// <param name="arguments">Its arguments, checked: valid only until this returns.</param>
    ValueTask<ConsoleResult> Run(int command, ConsoleArguments arguments);
}

/// <summary>A command as the console knows it: its name, its help and its parameters, in order.</summary>
/// <remarks>Built by generated code, once per class.</remarks>
public sealed class ConsoleCommandInfo
{
    private readonly ConsoleParameter[] _parameters;

    /// <summary>A command, for generated code.</summary>
    /// <param name="name">What's typed.</param>
    /// <param name="summary">Its help, from its doc comment; empty when it has none.</param>
    /// <param name="parameters">Its parameters, in order, the optional ones last.</param>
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

    /// <summary>What's typed.</summary>
    public string Name { get; }

    /// <summary>Its help, from its doc comment; empty when it has none.</summary>
    public string Summary { get; }

    /// <summary>Its parameters, in order, the optional ones last.</summary>
    public ReadOnlySpan<ConsoleParameter> Parameters => _parameters;

    /// <summary>How many arguments it needs at least.</summary>
    public int Required { get; }

    /// <summary>
    /// The way it's typed, its parameters by name and type, an optional one in brackets:
    /// <c>camera.zoom &lt;zoom: float&gt; [smooth: bool]</c>.
    /// </summary>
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

/// <summary>A command's parameter, whatever its type: its name, its help, and how its argument is read.</summary>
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

    /// <summary>Its help, from the method's doc comment; empty when it has none.</summary>
    public string Summary { get; }

    /// <summary>Whether it may be left out, for its default value.</summary>
    public bool Optional { get; }

    /// <summary>A parameter read by the console's parser of <typeparamref name="T"/>, for generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ConsoleParameter<T> Of<T>(string name, string summary, bool optional = false) =>
        new(name, summary, optional, null);

    /// <summary>A parameter naming a member of the enum <typeparamref name="T"/>, for generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ConsoleParameter<T> Enum<T>(string name, string summary, bool optional = false)
        where T : struct, System.Enum => new(name, summary, optional, new EnumParser<T>());

    /// <summary>A parameter naming an entry of the section <typeparamref name="T"/> by its key, for generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ConsoleParameter<Ref<T>> Entry<T>(string name, string summary, bool optional = false)
        where T : struct, ISectionData<T> => new(name, summary, optional, new EntryParser<T>());

    /// <summary>Its type's name in a hint: its parser's.</summary>
    public abstract string TypeName(ConsoleContext context);

    /// <summary>Whether the context has a parser for it.</summary>
    internal abstract bool HasParser(ConsoleContext context);

    /// <summary>Why <paramref name="text"/> isn't a value of it; null when it is.</summary>
    internal abstract string? Check(ReadOnlySpan<char> text, ConsoleContext context);

    /// <summary>Adds what its argument starting <paramref name="start"/> may be.</summary>
    internal abstract void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into);
}

/// <summary>A parameter of type <typeparamref name="T"/>: read by its own parser, or else the console's.</summary>
/// <typeparam name="T">Its type.</typeparam>
public sealed class ConsoleParameter<T> : ConsoleParameter
{
    private readonly IConsoleParser<T>? _own;

    /// <summary>A parameter read by <paramref name="own"/>, or by the console's parser of its type when null.</summary>
    internal ConsoleParameter(string name, string summary, bool optional, IConsoleParser<T>? own)
        : base(name, summary, optional) => _own = own;

    /// <inheritdoc/>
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
/// A command's arguments, checked against its parameters before it runs (#225), each read again by its parameter's
/// parser when the generated code asks for it, so no value is boxed. Valid only until <see cref="IConsoleCommands.Run"/>
/// returns: a command that waits reads its arguments first, as a call's arguments are.
/// </summary>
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

    /// <summary>How many arguments were typed.</summary>
    public int Count => _tokens.Count - 1;

    /// <summary>The argument at <paramref name="index"/>, for generated code.</summary>
    /// <exception cref="InvalidOperationException">The arguments are gone, or the type isn't the parameter's.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public T Get<T>(int index) => Read<T>(index);

    /// <summary>The argument at <paramref name="index"/>: what <see cref="Get{T}(int)"/>, the door, reads with.</summary>
    /// <exception cref="InvalidOperationException">The arguments are gone, or the type isn't the parameter's.</exception>
    internal T Read<T>(int index)
    {
        if (_command is null)
            throw new InvalidOperationException("These arguments are the console's to make: it passes them to Run");
        if (_command.Parameters[index] is not ConsoleParameter<T> parameter)
        {
            throw new InvalidOperationException(
                $"{_command.Name}'s parameter {index} isn't a {typeof(T).Name}: the generated code is out of date"
            );
        }

        return parameter.Read(_line.AsSpan()[_tokens[index + 1]], _context);
    }

    /// <summary>The argument at <paramref name="index"/>, or <paramref name="fallback"/> when it wasn't typed.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public T Get<T>(int index, T fallback) => index < Count ? Get<T>(index) : fallback;
}

/// <summary>
/// What generated code turns a command's return into (#225): each kind it may return, as the console's one
/// <see cref="ValueTask{TResult}"/> of a <see cref="ConsoleResult"/>. One already done allocates nothing.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ConsoleReturns
{
    /// <summary>A command that returns nothing: done.</summary>
    public static ValueTask<ConsoleResult> Done() => new(ConsoleResult.Done());

    /// <summary>A command's text: a success saying it.</summary>
    public static ValueTask<ConsoleResult> Of(string? text) => new(ConsoleResult.Done(text));

    /// <summary>A command's result.</summary>
    public static ValueTask<ConsoleResult> Of(ConsoleResult result) => new(result);

    /// <summary>A command's wait for nothing: done when it is.</summary>
    public static ValueTask<ConsoleResult> Of(ValueTask wait) =>
        wait.IsCompletedSuccessfully ? new(ConsoleResult.Done()) : Waited(wait);

    /// <summary>A command's wait for its text.</summary>
    public static ValueTask<ConsoleResult> Of(ValueTask<string?> wait) =>
        wait.IsCompletedSuccessfully ? new(ConsoleResult.Done(wait.Result)) : Waited(wait);

    /// <summary>A command's wait for its result.</summary>
    public static ValueTask<ConsoleResult> Of(ValueTask<ConsoleResult> wait) => wait;

    /// <summary>A command's task of nothing.</summary>
    public static ValueTask<ConsoleResult> Of(Task task) => Of(new ValueTask(task));

    /// <summary>A command's task of its text.</summary>
    public static ValueTask<ConsoleResult> Of(Task<string?> task) => Of(new ValueTask<string?>(task));

    /// <summary>A command's task of its result.</summary>
    public static ValueTask<ConsoleResult> Of(Task<ConsoleResult> task) => new(task);

    private static async ValueTask<ConsoleResult> Waited(ValueTask wait)
    {
        await wait.ConfigureAwait(true); // the presenter's thread, where the command began
        return ConsoleResult.Done();
    }

    private static async ValueTask<ConsoleResult> Waited(ValueTask<string?> wait) =>
        ConsoleResult.Done(await wait.ConfigureAwait(true));
}

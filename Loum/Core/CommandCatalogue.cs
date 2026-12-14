using System.ComponentModel;
using Loum.Authoring;

namespace Loum.Core;

/// <summary>
/// A command left out of the game's command catalogue (#226): no console or command line shows it. A command that
/// isn't a positional record must say so, since the catalogue builds a command from its fields in order.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class ConsoleHiddenAttribute : Attribute;

/// <summary>
/// A command or a query for dev builds only (#226): a cheat, or a debug view's question (#381), left out of a release
/// build's catalogue.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class DevOnlyAttribute : Attribute;

/// <summary>
/// The name a console types a command by (#226), in place of its type's in snake_case (<c>MoveUnit</c>,
/// <c>move_unit</c>): lowercase words of letters, digits and <c>_</c>, joined by dots.
/// </summary>
/// <param name="name">What's typed.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class ConsoleNameAttribute(string name) : Attribute
{
    /// <summary>What's typed.</summary>
    public string Name { get; } = name;
}

/// <summary>
/// The enum a command's <see cref="CommandRejected.Reason"/> codes are (#226), <c>[Refusals(typeof(MoveRefusal))]</c>:
/// a console says a rejection by the member's name.
/// </summary>
/// <param name="reasons">The enum: its members' values are the handler's codes.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class RefusalsAttribute(Type reasons) : Attribute
{
    /// <summary>The enum of the codes.</summary>
    public Type Reasons { get; } = reasons;
}

/// <summary>Where a command from the catalogue is sent: a presenter's session, a test's sim.</summary>
public interface ICommandSink
{
    /// <summary>Sends <paramref name="command"/> for the next tick: its sequence number for its player.</summary>
    long Send<T>(in T command)
        where T : unmanaged;
}

/// <summary>A command's field values, in its fields' order, as a console or a command line read them.</summary>
public interface ICommandValues
{
    /// <summary>The value of the field at <paramref name="index"/>.</summary>
    T Read<T>(int index);
}

/// <summary>Makes a command from its values and sends it: generated, one per command kind.</summary>
/// <returns>Its sequence number for its player.</returns>
public delegate long CommandSend(ICommandSink sink, ICommandValues values);

/// <summary>Where a query from the catalogue is asked (decision 517): a console's asker, over a presenter's session.</summary>
public interface IQuerySink
{
    /// <summary>Asks <paramref name="query"/>, its answer the sink's to wait for and show.</summary>
    void Ask<TQuery, TAnswer>(in TQuery query)
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged;
}

/// <summary>Makes a query from its values and asks it: generated, one per query kind.</summary>
public delegate void QueryAsk(IQuerySink sink, ICommandValues values);

/// <summary>
/// A game's commands and queries, as Loum.Generators writes them from its command and query handlers into the game's
/// assembly (#226, decision 517): <c>LoumCommands.Catalogue</c>. A console or a command line shows, sends and asks them
/// without knowing the game's types.
/// </summary>
public sealed class CommandCatalogue
{
    private readonly CommandInfo[] _commands;
    private readonly QueryInfo[] _queries;

    /// <summary>The catalogue of an assembly with commands only, for generated code.</summary>
    /// <param name="commands">Its commands, by name.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CommandCatalogue(CommandInfo[] commands)
        : this(commands, []) { }

    /// <summary>The catalogue, for generated code.</summary>
    /// <param name="commands">Its commands, by name.</param>
    /// <param name="queries">Its queries, by name.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CommandCatalogue(CommandInfo[] commands, QueryInfo[] queries)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(queries);
        _commands = commands;
        _queries = queries;
    }

    /// <summary>Its commands, by name; a release build's without the dev-only ones.</summary>
    public ReadOnlySpan<CommandInfo> Commands => _commands;

    /// <summary>Its queries, by name; a release build's without the dev-only ones.</summary>
    public ReadOnlySpan<QueryInfo> Queries => _queries;

    /// <summary>
    /// Several assemblies' commands and queries in one catalogue, by name as each is: a game's console with Loum's own,
    /// <c>CommandCatalogue.Combine(Loum.LoumCommands.Catalogue, LoumCommands.Catalogue)</c>, its <c>unassign</c> once a
    /// system registers a job (decision 512), its <c>crew_of</c> (decision 517).
    /// </summary>
    /// <exception cref="ArgumentException">Two commands or queries share a name: each is typed by its own.</exception>
    public static CommandCatalogue Combine(params CommandCatalogue[] parts) => Combine(parts, nameof(parts));

    /// <summary>
    /// As <see cref="Combine(CommandCatalogue[])"/>, a refusal naming <paramref name="parameter"/>: the argument its caller
    /// was given them as (#382, <c>SimCommands</c>).
    /// </summary>
    internal static CommandCatalogue Combine(CommandCatalogue[] parts, string parameter)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var commands = new List<CommandInfo>();
        var queries = new List<QueryInfo>();
        var names = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        foreach (var part in parts)
        {
            ArgumentNullException.ThrowIfNull(part, parameter);
            foreach (var command in part.Commands)
            {
                if (!names.Add(command.Name))
                {
                    throw new ArgumentException(
                        $"Two catalogues have a command `{command.Name}`: a console types each by its own name.",
                        parameter
                    );
                }
                commands.Add(command);
            }
            foreach (var query in part.Queries)
            {
                if (!names.Add(query.Name))
                {
                    throw new ArgumentException(
                        $"Two catalogues have a query or a command `{query.Name}`: a console types each by its own name.",
                        parameter
                    );
                }
                queries.Add(query);
            }
        }
        commands.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name)); // D5: a name is one command's
        queries.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return new CommandCatalogue([.. commands], [.. queries]);
    }
}

/// <summary>A query kind as a console shows it (decision 517): its name, help, fields, and how it's asked.</summary>
public sealed class QueryInfo
{
    private readonly CommandField[] _fields;
    private readonly QueryAsk _ask;

    /// <summary>A query kind, for generated code.</summary>
    /// <param name="name">What's typed.</param>
    /// <param name="summary">Its help, from its doc comment; empty when it has none.</param>
    /// <param name="fields">Its fields, in its constructor's order.</param>
    /// <param name="ask">Makes it from its values and asks it.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public QueryInfo(string name, string summary, CommandField[] fields, QueryAsk ask)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(ask);
        Name = name;
        Summary = summary;
        _fields = fields;
        _ask = ask;
    }

    /// <summary>What's typed.</summary>
    public string Name { get; }

    /// <summary>Its help, from its doc comment; empty when it has none.</summary>
    public string Summary { get; }

    /// <summary>Its fields, in its constructor's order.</summary>
    public ReadOnlySpan<CommandField> Fields => _fields;

    /// <summary>Makes the query from <paramref name="values"/> and asks it of <paramref name="sink"/>.</summary>
    public void Ask(IQuerySink sink, ICommandValues values)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(values);
        _ask(sink, values);
    }
}

/// <summary>A command kind as a console shows it: its name, help, fields, rejection reasons, and how it's sent.</summary>
public sealed class CommandInfo
{
    private readonly CommandField[] _fields;
    private readonly (int Code, string Name)[] _reasons;
    private readonly CommandSend _send;

    /// <summary>A command kind, for generated code.</summary>
    /// <param name="name">What's typed.</param>
    /// <param name="summary">Its help, from its doc comment; empty when it has none.</param>
    /// <param name="fields">Its fields, in its constructor's order.</param>
    /// <param name="reasons">Its <see cref="RefusalsAttribute"/> enum's members, by code; empty when it has none.</param>
    /// <param name="send">Makes it from its values and sends it.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CommandInfo(
        string name,
        string summary,
        CommandField[] fields,
        (int Code, string Name)[] reasons,
        CommandSend send
    )
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(reasons);
        ArgumentNullException.ThrowIfNull(send);
        Name = name;
        Summary = summary;
        _fields = fields;
        _reasons = reasons;
        _send = send;
    }

    /// <summary>What's typed.</summary>
    public string Name { get; }

    /// <summary>Its help, from its doc comment; empty when it has none.</summary>
    public string Summary { get; }

    /// <summary>Its fields, in its constructor's order.</summary>
    public ReadOnlySpan<CommandField> Fields => _fields;

    /// <summary>A rejection's reason by its name; null when the code has none.</summary>
    public string? Reason(int code)
    {
        foreach (var (value, name) in _reasons)
        {
            if (value == code)
                return name;
        }

        return null;
    }

    /// <summary>Makes the command from <paramref name="values"/> and sends it to <paramref name="sink"/>.</summary>
    /// <returns>Its sequence number for its player.</returns>
    public long Send(ICommandSink sink, ICommandValues values)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(values);
        return _send(sink, values);
    }
}

/// <summary>
/// What a field's type is to a console (#226): read by a parser of its type, an enum's members, or a section's entries
/// by key. A console learns the type through <see cref="ICommandFieldVisitor{TResult}"/>, with no reflection.
/// </summary>
public interface ICommandFieldVisitor<out TResult>
{
    /// <summary>A field read as a value of its type.</summary>
    TResult Value<T>(CommandField field);

    /// <summary>A field naming a member of the enum <typeparamref name="T"/>.</summary>
    TResult Member<T>(CommandField field)
        where T : struct, System.Enum;

    /// <summary>A field naming an entry of the section <typeparamref name="T"/>, a <see cref="Ref{T}"/>.</summary>
    TResult Entry<T>(CommandField field)
        where T : struct, ISectionData<T>;
}

/// <summary>A command's field: its name and help, and its type through a visitor.</summary>
public abstract class CommandField
{
    private protected CommandField(string name, string summary)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(summary);
        Name = name;
        Summary = summary;
    }

    /// <summary>Its name in snake_case, as a console shows it.</summary>
    public string Name { get; }

    /// <summary>Its help, from the command's doc comment; empty when it has none.</summary>
    public string Summary { get; }

    /// <summary>A field read as a value of <typeparamref name="T"/>, for generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static CommandField Value<T>(string name, string summary) => new ValueField<T>(name, summary);

    /// <summary>A field naming a member of the enum <typeparamref name="T"/>, for generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static CommandField Enum<T>(string name, string summary)
        where T : struct, System.Enum => new EnumField<T>(name, summary);

    /// <summary>A field naming an entry of the section <typeparamref name="T"/>, for generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static CommandField Entry<T>(string name, string summary)
        where T : struct, ISectionData<T> => new EntryField<T>(name, summary);

    /// <summary>What <paramref name="visitor"/> makes of its type.</summary>
    public abstract TResult Accept<TResult>(ICommandFieldVisitor<TResult> visitor);

    private sealed class ValueField<T>(string name, string summary) : CommandField(name, summary)
    {
        public override TResult Accept<TResult>(ICommandFieldVisitor<TResult> visitor) =>
            (visitor ?? throw new ArgumentNullException(nameof(visitor))).Value<T>(this);
    }

    private sealed class EnumField<T>(string name, string summary) : CommandField(name, summary)
        where T : struct, System.Enum
    {
        public override TResult Accept<TResult>(ICommandFieldVisitor<TResult> visitor) =>
            (visitor ?? throw new ArgumentNullException(nameof(visitor))).Member<T>(this);
    }

    private sealed class EntryField<T>(string name, string summary) : CommandField(name, summary)
        where T : struct, ISectionData<T>
    {
        public override TResult Accept<TResult>(ICommandFieldVisitor<TResult> visitor) =>
            (visitor ?? throw new ArgumentNullException(nameof(visitor))).Entry<T>(this);
    }
}

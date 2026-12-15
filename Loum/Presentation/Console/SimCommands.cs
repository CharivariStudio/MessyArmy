using System.Globalization;
using System.Text;
using Loum.Core;

namespace Loum.Presentation.Console;

/// <summary>
/// The game's own commands in a console, the orders a player gives (<c>move_unit</c>), each typed as its name and its
/// fields and sent through the game's session as its player. Make it once the session has started, with the game's
/// command list and Loum's, add it to the console, call <see cref="Answer"/> after every step of the session, and
/// <see cref="Abandon"/> it when the session ends. A typed command's line stays pending until the tick it runs on has
/// ended, then says <c>ran</c>, or <c>rejected: Unreachable</c>, the reason by its name in the command's refusal enum.
/// A rejection a game gives after the command's tick is a line of its own naming the line typed; Messy refuses its
/// commands on their tick. A command sent another way, by a click, is no line's: nothing is said of it. The game's
/// queries are in it too (<c>crew_of 42</c>): a typed query's line says its answer, an item a line, as soon as the
/// session has it, at once or after a later step. In Godot, the kit's <c>SimHost</c> does all this for the game's
/// <c>Commands</c>.
/// </summary>
/// <remarks>
/// #226. It reads the rejections in the session's snapshot, <see cref="Snapshot.Rejections"/>, as any presenter does
/// (decision 515), keeping those of the commands it sent: several on one session each answer their own lines. A late
/// rejection is said for the last <see cref="Remembered"/> commands that ran. A command has run once the snapshot's last
/// command taken reaches its number (#402): with the sim on a worker the tick it runs on is set as the worker takes it,
/// so no tick worked out at sending could say.
/// </remarks>
/// <example>
/// The game's commands in a console for as long as a session runs, answered after every step:
/// <code source="Docs/Presenter/Snippets/Commands.cs" region="Console" lang="csharp"/>
/// </example>
public sealed class SimCommands : IConsoleCommands
{
    /// <summary>
    /// How many of the last commands that ran it still names when the sim refuses one after its tick: an older one's
    /// late rejection is said nowhere.
    /// </summary>
    public const int Remembered = 64;

    // What a command or a query still waiting says when the session restarts the game (#403): no tick of the game it
    // was typed for will answer it.
    private const string GameRestarted = "the game restarted";

    private readonly CommandCatalogue _catalogue;
    private readonly SimSession _session;
    private readonly IConsole _console;
    private readonly ConsoleCommandInfo[] _infos;
    private readonly Values _values = new();

    // The commands sent and waiting for their tick, in the order sent; those that ran, the oldest dropped first.
    private readonly List<Sent> _waiting = [];
    private readonly Queue<Sent> _ran = new();

    // Decision 517: the queries asked and waiting for their answer, in the order asked; what asks them.
    private readonly List<AskedLine> _asking = [];
    private readonly Asker _asker;

    // The answers due, given once the lists are settled: an answer may run a command's continuation, which may send,
    // step and answer again.
    private readonly List<(TaskCompletionSource<ConsoleResult> Answer, ConsoleResult Result)> _due = [];

    // The snapshot's frame whose rejections were read last: a second answer for one step reads none again.
    private long _answered = -1;

    // The game whose commands it waits for: another once a step took a restart's new game (#403).
    private RunningGame? _game;

    /// <summary>
    /// The commands and queries of several catalogues for <paramref name="console"/>, in one list, sent and asked
    /// through <paramref name="session"/>: Loum's own beside the game's,
    /// <c>[Loum.LoumCommands.Catalogue, LoumCommands.Catalogue]</c>, so its console has <c>crew_of</c> and
    /// <c>unassign</c> too. Add it to the console next. Make one per session; another on the same session answers its
    /// own lines.
    /// </summary>
    /// <remarks>#382: what <c>CommandCatalogue.Combine</c> does, for a presenter, which can't call it.</remarks>
    /// <param name="catalogues">The catalogues, Loum's and the game's: each <c>LoumCommands.Catalogue</c> of its assembly.</param>
    /// <param name="session">The game's session, which sends the commands as its player and asks the queries.</param>
    /// <param name="console">The console they're typed in, where a late rejection is written.</param>
    /// <exception cref="ArgumentNullException">A catalogue, the session or the console is null.</exception>
    /// <exception cref="ArgumentException">Two catalogues name the same command or query.</exception>
    public SimCommands(ReadOnlySpan<CommandCatalogue> catalogues, SimSession session, IConsole console)
        : this(CommandCatalogue.Combine(catalogues.ToArray(), nameof(catalogues)), session, console) { }

    /// <summary>
    /// The game's commands for <paramref name="console"/>, sent through <paramref name="session"/>: add it to the
    /// console next. Make one per session; another on the same session answers its own lines.
    /// </summary>
    /// <param name="catalogue">The game's command list, <c>LoumCommands.Catalogue</c> of its assembly.</param>
    /// <param name="session">The game's session, which sends them as its player.</param>
    /// <param name="console">The console they're typed in, where a late rejection is written.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public SimCommands(CommandCatalogue catalogue, SimSession session, IConsole console)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(console);
        _catalogue = catalogue;
        _session = session;
        _console = console;
        var commands = catalogue.Commands;
        var queries = catalogue.Queries;
        _infos = new ConsoleCommandInfo[commands.Length + queries.Length];
        var parameters = new Parameters();
        for (var i = 0; i < commands.Length; i++)
            _infos[i] = new ConsoleCommandInfo(commands[i].Name, commands[i].Summary, Described(commands[i].Fields));
        for (var i = 0; i < queries.Length; i++)
        {
            _infos[commands.Length + i] = new ConsoleCommandInfo(
                queries[i].Name,
                queries[i].Summary,
                Described(queries[i].Fields)
            );
        }
        _asker = new Asker(this);
        _game = session.Snapshot.Game;

        ConsoleParameter[] Described(ReadOnlySpan<CommandField> fields)
        {
            var described = new ConsoleParameter[fields.Length];
            for (var f = 0; f < fields.Length; f++)
                described[f] = fields[f].Accept(parameters);
            return described;
        }
    }

    /// <inheritdoc/>
    public ReadOnlySpan<ConsoleCommandInfo> Commands => _infos;

    /// <inheritdoc/>
    public ValueTask<ConsoleResult> Run(int command, ConsoleArguments arguments)
    {
        var commands = _catalogue.Commands.Length;
        if (command >= commands)
            return Ask(command - commands, arguments);
        long sequence;
        _values.Arguments = arguments;
        try
        {
            sequence = _catalogue.Commands[command].Send(_session, _values);
        }
        finally
        {
            _values.Arguments = default;
        }

        var answer = new TaskCompletionSource<ConsoleResult>();
        _waiting.Add(new Sent(sequence, arguments.Line, answer));
        return new ValueTask<ConsoleResult>(answer.Task);
    }

    /// <summary>
    /// Answers the console's commands whose tick has run: each one the sim refused says why, each other one that it
    /// ran; a later rejection of one that ran before is a line of its own. Call it after every step of the session,
    /// 0 ticks included: it reads the rejections of the snapshot the last step built, so a step it didn't follow
    /// leaves its rejections unread, and their commands said to have run. Calling it twice after one step answers
    /// once. It also answers the typed queries whose answer the step brought; one whose answer a later step let go
    /// unread fails. Once a step has taken a restarted game's first snapshot (<see cref="Snapshot.Restarted"/>), every
    /// command and query still waiting fails, saying <c>the game restarted</c>.
    /// </summary>
    /// <remarks>
    /// Decision 515: the snapshot's list is rebuilt by each step, as every change list is. #403: what was typed for the
    /// game before a restart goes with it.
    /// </remarks>
    public void Answer()
    {
        var snapshot = _session.Snapshot;
        if (!ReferenceEquals(snapshot.Game, _game)) // #403: a new game, whichever step took it
        {
            _game = snapshot.Game;
            Restarted();
        }
        if (snapshot.Frame != _answered)
        {
            _answered = snapshot.Frame;
            foreach (var rejected in snapshot.Rejections)
                Refused(rejected);
        }

        var taken = snapshot.Sequence; // the last command the sim had taken at the tick the frame reads (#402)
        var kept = 0;
        for (var i = 0; i < _waiting.Count; i++)
        {
            var sent = _waiting[i];
            if (sent.Sequence > taken)
            {
                _waiting[kept++] = sent;
                continue;
            }

            if (_ran.Count == Remembered)
                _ran.Dequeue();
            _ran.Enqueue(sent);
            _due.Add((sent.Answer, ConsoleResult.Done("ran")));
        }

        _waiting.RemoveRange(kept, _waiting.Count - kept);

        var waiting = 0;
        for (var i = 0; i < _asking.Count; i++)
        {
            var asked = _asking[i];
            if (asked.TryAnswer(out var result))
                _due.Add((asked.Answer, result));
            else
                _asking[waiting++] = asked;
        }

        _asking.RemoveRange(waiting, _asking.Count - waiting);
        Give();
    }

    // A query typed: asked through the session, its line answered at once when its answer is ready, else after a step.
    private ValueTask<ConsoleResult> Ask(int query, ConsoleArguments arguments)
    {
        _values.Arguments = arguments;
        try
        {
            _catalogue.Queries[query].Ask(_asker, _values);
        }
        finally
        {
            _values.Arguments = default;
        }

        var asked = _asker.Taken!; // !: the catalogue's ask calls the asker once, or throws
        _asker.Taken = null;
        if (asked.TryAnswer(out var result))
            return new ValueTask<ConsoleResult>(result);
        _asking.Add(asked);
        return new ValueTask<ConsoleResult>(asked.Answer.Task);
    }

    /// <summary>
    /// Fails every command still waiting for its tick, and every query for its answer, its line saying
    /// <paramref name="why"/>: call it when the session ends, disposed or replaced by a reload, since no tick will
    /// answer them, then take this out of the console.
    /// </summary>
    /// <param name="why">What the waiting lines say, "the game ended".</param>
    /// <exception cref="ArgumentNullException"><paramref name="why"/> is null.</exception>
    public void Abandon(string why)
    {
        ArgumentNullException.ThrowIfNull(why);
        foreach (var sent in _waiting)
            _due.Add((sent.Answer, ConsoleResult.Failed(why)));
        _waiting.Clear();
        foreach (var asked in _asking)
            _due.Add((asked.Answer, ConsoleResult.Failed(why)));
        _asking.Clear();
        Give();
    }

    // A restart (#403): every command and query waiting was of the game before, so none will be answered; and the new
    // game's commands are numbered on from its own, so those that ran before name none of them.
    private void Restarted()
    {
        foreach (var sent in _waiting)
            _due.Add((sent.Answer, ConsoleResult.Failed(GameRestarted)));
        _waiting.Clear();
        foreach (var asked in _asking)
            _due.Add((asked.Answer, ConsoleResult.Failed(GameRestarted)));
        _asking.Clear();
        _ran.Clear();
    }

    // Gives the answers due, from a copy: a continuation run by one may answer again, onto the emptied list.
    private void Give()
    {
        if (_due.Count == 0)
            return;
        var due = _due.ToArray();
        _due.Clear();
        foreach (var (answer, result) in due)
            answer.TrySetResult(result);
    }

    // A rejection: the answer of the line waiting for it, or a line of its own for one that ran; nothing for a command
    // another sent.
    private void Refused(in Rejection rejected)
    {
        var waiting = IndexOf(_waiting, rejected.Sequence);
        if (waiting >= 0)
        {
            var sent = _waiting[waiting];
            _waiting.RemoveAt(waiting);
            _due.Add((sent.Answer, ConsoleResult.Failed($"rejected: {rejected.Refusal}")));
            return;
        }

        foreach (var ran in _ran)
        {
            if (ran.Sequence == rejected.Sequence)
            {
                _console.Write($"{ran.Line}: rejected: {rejected.Refusal}", ConsoleStatus.Failed);
                return;
            }
        }
    }

    private static int IndexOf(List<Sent> sent, long sequence)
    {
        for (var i = 0; i < sent.Count; i++)
        {
            if (sent[i].Sequence == sequence)
                return i;
        }

        return -1;
    }

    // A command the console sent: its sequence, the line typed, and where its answer goes.
    private sealed record Sent(long Sequence, string Line, TaskCompletionSource<ConsoleResult> Answer);

    // A query the console asked: its handle, and where its line's answer goes.
    private abstract class AskedLine
    {
        public TaskCompletionSource<ConsoleResult> Answer { get; } = new();

        // Its line's answer once its handle is ready, or a failure once it can't be: false while it waits.
        public abstract bool TryAnswer(out ConsoleResult result);
    }

    private sealed class AskedLine<T>(QueryHandle<T> handle) : AskedLine
        where T : unmanaged
    {
        public override bool TryAnswer(out ConsoleResult result)
        {
            if (handle.Waiting)
            {
                result = default;
                return false;
            }
            // Not waiting: ready, or let go by a step before the console read it, or its handler threw as a step
            // answered it, which the handle refuses saying why.
            try
            {
                _ = handle.TryGet(out var answer);
                result = ConsoleResult.Done(Text(answer));
            }
            catch (InvalidOperationException e)
            {
                result = ConsoleResult.Failed(e.Message);
            }
            return true;
        }

        // "none, at tick 12", or the items a line each under "2 at tick 12:".
        private static string Text(QueryAnswer<T> answer)
        {
            var tick = answer.Tick.ToString(CultureInfo.InvariantCulture);
            if (answer.IsEmpty)
                return $"none, at tick {tick}";
            var text = new StringBuilder();
            text.Append(answer.Length.ToString(CultureInfo.InvariantCulture))
                .Append(" at tick ")
                .Append(tick)
                .Append(':');
            foreach (var item in answer)
                text.Append('\n').Append(item.ToString());
            return text.ToString();
        }
    }

    // Asks a query the catalogue made, through the session, keeping what it asked for the console's line.
    private sealed class Asker(SimCommands commands) : IQuerySink
    {
        public AskedLine? Taken { get; set; }

        public void Ask<TQuery, TAnswer>(in TQuery query)
            where TQuery : unmanaged, IQuery<TAnswer>
            where TAnswer : unmanaged => Taken = new AskedLine<TAnswer>(commands._session.Ask<TQuery, TAnswer>(query));
    }

    // A command's values, read from the console's arguments while it's made.
    private sealed class Values : ICommandValues
    {
        public ConsoleArguments Arguments { get; set; }

        public T Read<T>(int index) => Arguments.Read<T>(index);
    }

    // Each field's console parameter, by its kind: its type's parser, an enum's members, a section's keys.
    private sealed class Parameters : ICommandFieldVisitor<ConsoleParameter>
    {
        public ConsoleParameter Value<T>(CommandField field) =>
            new ConsoleParameter<T>(field.Name, field.Summary, optional: false, own: null);

        public ConsoleParameter Member<T>(CommandField field)
            where T : struct, Enum =>
            new ConsoleParameter<T>(field.Name, field.Summary, optional: false, own: new EnumParser<T>());

        public ConsoleParameter Entry<T>(CommandField field)
            where T : struct, Authoring.ISectionData<T> =>
            new ConsoleParameter<Authoring.Ref<T>>(
                field.Name,
                field.Summary,
                optional: false,
                own: new EntryParser<T>()
            );
    }
}

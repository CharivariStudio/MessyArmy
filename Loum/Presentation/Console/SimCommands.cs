using Loum.Core;

namespace Loum.Presentation.Console;

/// <summary>
/// The game's own commands in a console, the orders a player gives (<c>move_unit</c>), each typed as its name and its
/// fields and sent through the game's session as its player. Make it once the session has started, with the game's
/// command list, add it to the console, call <see cref="Answer"/> after every step of the session, and
/// <see cref="Abandon"/> it when the session ends. A typed command's line stays pending until the tick it runs on has
/// ended, then says <c>ran</c>, or <c>rejected: Unreachable</c>, the reason by its name in the command's refusal enum.
/// A rejection a game gives after the command's tick is a line of its own naming the line typed; Messy refuses its
/// commands on their tick. A command sent another way, by a click, is no line's: nothing is said of it. In Godot,
/// the kit's <c>SimHost</c> does all this for the game's <c>Commands</c>.
/// </summary>
/// <remarks>
/// #226. It reads the rejections in the session's snapshot, <see cref="Snapshot.Rejections"/>, as any presenter does
/// (decision 515), keeping those of the commands it sent: several on one session each answer their own lines. A late
/// rejection is said for the last <see cref="Remembered"/> commands that ran.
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

    private readonly CommandCatalogue _catalogue;
    private readonly SimSession _session;
    private readonly IConsole _console;
    private readonly ConsoleCommandInfo[] _infos;
    private readonly Values _values = new();

    // The commands sent and waiting for their tick, in the order sent; those that ran, the oldest dropped first.
    private readonly List<Sent> _waiting = [];
    private readonly Queue<Sent> _ran = new();

    // The answers due, given once the lists are settled: an answer may run a command's continuation, which may send,
    // step and answer again.
    private readonly List<(TaskCompletionSource<ConsoleResult> Answer, ConsoleResult Result)> _due = [];

    // The snapshot's frame whose rejections were read last: a second answer for one step reads none again.
    private long _answered = -1;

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
        _infos = new ConsoleCommandInfo[commands.Length];
        var parameters = new Parameters();
        for (var i = 0; i < commands.Length; i++)
        {
            var fields = commands[i].Fields;
            var described = new ConsoleParameter[fields.Length];
            for (var f = 0; f < fields.Length; f++)
                described[f] = fields[f].Accept(parameters);
            _infos[i] = new ConsoleCommandInfo(commands[i].Name, commands[i].Summary, described);
        }
    }

    /// <inheritdoc/>
    public ReadOnlySpan<ConsoleCommandInfo> Commands => _infos;

    /// <inheritdoc/>
    public ValueTask<ConsoleResult> Run(int command, ConsoleArguments arguments)
    {
        var runsOn = _session.Tick + 1;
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
        _waiting.Add(new Sent(sequence, runsOn, arguments.Line, answer));
        return new ValueTask<ConsoleResult>(answer.Task);
    }

    /// <summary>
    /// Answers the console's commands whose tick has run: each one the sim refused says why, each other one that it
    /// ran; a later rejection of one that ran before is a line of its own. Call it after every step of the session,
    /// 0 ticks included: it reads the rejections of the snapshot the last step built, so a step it didn't follow
    /// leaves its rejections unread, and their commands said to have run. Calling it twice after one step answers
    /// once.
    /// </summary>
    /// <remarks>Decision 515: the snapshot's list is rebuilt by each step, as every change list is.</remarks>
    public void Answer()
    {
        var snapshot = _session.Snapshot;
        if (snapshot.Frame != _answered)
        {
            _answered = snapshot.Frame;
            foreach (var rejected in snapshot.Rejections)
                Refused(rejected);
        }

        var tick = _session.Tick;
        var kept = 0;
        for (var i = 0; i < _waiting.Count; i++)
        {
            var sent = _waiting[i];
            if (sent.RunsOn > tick)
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
        Give();
    }

    /// <summary>
    /// Fails every command still waiting for its tick, its line saying <paramref name="why"/>: call it when the session
    /// ends, disposed or replaced by a reload, since no tick will answer them, then take this out of the console.
    /// </summary>
    /// <param name="why">What the waiting lines say, "the game ended".</param>
    /// <exception cref="ArgumentNullException"><paramref name="why"/> is null.</exception>
    public void Abandon(string why)
    {
        ArgumentNullException.ThrowIfNull(why);
        foreach (var sent in _waiting)
            _due.Add((sent.Answer, ConsoleResult.Failed(why)));
        _waiting.Clear();
        Give();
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

    // A command the console sent: its sequence, the tick it runs on, the line typed, and where its answer goes.
    private sealed record Sent(long Sequence, long RunsOn, string Line, TaskCompletionSource<ConsoleResult> Answer);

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

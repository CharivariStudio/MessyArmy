using System.Globalization;
using Loum.Core;

namespace Loum.Presentation.Console;

/// <summary>
/// The game's commands in the console (#226), from its catalogue (<c>LoumCommands.Catalogue</c>, which Loum.Generators
/// writes into the game's assembly): each typed as its name and its fields, sent through the session. A command's line
/// stays pending until the tick it runs on has ended, then says <c>rejected: Unreachable</c>, the reason by its
/// <c>[Refusals]</c> name, or <c>ran</c>: the console knows no more than that it ran. A rejection that comes later, a
/// move whose route search finds no way, is logged on its own line, naming the line typed, for the last
/// <see cref="Remembered"/> commands that ran. A command sent another way, by a click, is no line's: nothing is said.
/// The presenter calls <see cref="Answer"/> after each step of the session. One per session at a time: a second is
/// refused until the first is abandoned.
/// </summary>
public sealed class SimCommands : IConsoleCommands
{
    /// <summary>How many commands that ran are kept, for a rejection that comes after their tick.</summary>
    public const int Remembered = 64;

    private readonly CommandCatalogue _catalogue;
    private readonly SimSession _session;
    private readonly IConsole _console;
    private readonly ConsoleCommandInfo[] _infos;
    private readonly Values _values = new();

    // The commands sent and waiting for their tick, in the order sent; those that ran, the oldest dropped first.
    private readonly List<Sent> _waiting = [];
    private readonly Queue<Sent> _ran = new();

    // The rejections taken from the session, and the answers due, given once the lists are settled: an answer may run
    // a command's continuation, which may send, step and answer again.
    private readonly List<CommandRejected> _rejected = [];
    private readonly List<(TaskCompletionSource<ConsoleResult> Answer, ConsoleResult Result)> _due = [];

    /// <summary>The catalogue's commands, sent through <paramref name="session"/>, their late rejections logged in <paramref name="console"/>.</summary>
    /// <param name="catalogue">The game's commands: <c>LoumCommands.Catalogue</c> of its assembly.</param>
    /// <param name="session">The session they're sent through, as its player.</param>
    /// <param name="console">The console they're added to, where a late rejection is written.</param>
    public SimCommands(CommandCatalogue catalogue, SimSession session, IConsole console)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(console);
        session.TakeRejectionsAs(this); // one per session: a second would take this one's rejections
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
        _waiting.Add(new Sent(sequence, runsOn, command, arguments.Line, answer));
        return new ValueTask<ConsoleResult>(answer.Task);
    }

    /// <summary>
    /// Answers the console's commands whose tick has run, after the session's steps (one or several since the last
    /// call): each one the sim refused says why, each other one that it ran; a rejection of one that ran before is a
    /// line of its own.
    /// </summary>
    public void Answer()
    {
        _session.TakeRejections(_rejected);
        foreach (var rejected in _rejected)
        {
            var waiting = IndexOf(_waiting, rejected.Sequence);
            if (waiting >= 0)
            {
                var sent = _waiting[waiting];
                _waiting.RemoveAt(waiting);
                _due.Add((sent.Answer, ConsoleResult.Failed($"rejected: {Reason(sent, rejected.Reason)}")));
                continue;
            }

            foreach (var ran in _ran)
            {
                if (ran.Sequence == rejected.Sequence)
                {
                    _console.Write($"{ran.Line}: rejected: {Reason(ran, rejected.Reason)}", ConsoleStatus.Failed);
                    break;
                }
            }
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
        _rejected.Clear();
        Give();
    }

    /// <summary>
    /// Fails every command still waiting for its tick, saying <paramref name="why"/>: the session is going, disposed or
    /// replaced by a reload, so no tick will answer them; or the console's commands are made again. The session's
    /// rejections are then free for other <see cref="SimCommands"/>.
    /// </summary>
    public void Abandon(string why)
    {
        ArgumentNullException.ThrowIfNull(why);
        _session.TakeRejectionsAs(null);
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

    private static int IndexOf(List<Sent> sent, long sequence)
    {
        for (var i = 0; i < sent.Count; i++)
        {
            if (sent[i].Sequence == sequence)
                return i;
        }

        return -1;
    }

    // A rejection's reason by its [Refusals] name, or its code when it has none.
    private string Reason(Sent sent, int code) =>
        _catalogue.Commands[sent.Command].Reason(code) ?? code.ToString(CultureInfo.InvariantCulture);

    // A command the console sent: its sequence, the tick it runs on, its place in the catalogue, the line typed, and
    // where its answer goes.
    private sealed record Sent(
        long Sequence,
        long RunsOn,
        int Command,
        string Line,
        TaskCompletionSource<ConsoleResult> Answer
    );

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

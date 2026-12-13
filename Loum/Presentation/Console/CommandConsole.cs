using System.Text;

namespace Loum.Presentation.Console;

/// <summary>
/// The in-game console: the commands typed into it, run by name, and its log of what was typed and answered. Add an
/// object's commands (<see cref="ConsoleCommandAttribute"/>) while it's there with <see cref="Add"/>, remove them when
/// it goes with <see cref="Remove"/>; log a line of your own with <see cref="Write"/>. A view shows it, types into it
/// with <see cref="Submit"/>, and reads <see cref="Log"/>. In Godot, a node takes the kit's by <c>[Inject]</c>, and
/// the kit's console view shows it. Use it from the engine's main thread, but for <see cref="Write"/>.
/// </summary>
/// <remarks>#225: engine-agnostic. The kit binds Loum's <see cref="CommandConsole"/>.</remarks>
public interface IConsole
{
    /// <summary>
    /// What the commands' arguments are read with: the parsers, to which a game adds its own before the commands that
    /// use them, and the game's data.
    /// </summary>
    ConsoleContext Context { get; }

    /// <summary>
    /// The console's log: the lines typed, the answers, and the lines logged. Safe to read from any thread.
    /// </summary>
    ConsoleLog Log { get; }

    /// <summary>The lines typed, for a view's up and down keys.</summary>
    ConsoleHistory History { get; }

    /// <summary>
    /// Adds an object's commands, until it's removed: call it when the object is there, <c>console.Add(this)</c>, and
    /// <see cref="Remove"/> when it goes. Every check is made before any command is added, so a refused object adds
    /// none.
    /// </summary>
    /// <param name="commands">
    /// The object: a class with <see cref="ConsoleCommandAttribute"/> methods, which the generator makes one, or the
    /// sim's commands.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="commands"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// A command's name is the console's own or taken already (the object itself added already among them), or a
    /// parameter's type has no parser in <see cref="Context"/>.
    /// </exception>
    void Add(IConsoleCommands commands);

    /// <summary>Removes an object's commands; does nothing for those it hasn't added.</summary>
    /// <param name="commands">The object <see cref="Add"/> was given.</param>
    /// <exception cref="ArgumentNullException"><paramref name="commands"/> is null.</exception>
    void Remove(IConsoleCommands commands);

    /// <summary>
    /// Runs a line typed, as a view does when Enter is pressed: logs it and keeps it in <see cref="History"/>, runs its
    /// command, then logs the answer. An answer that comes later shows as a pending line until it comes. A blank line
    /// does nothing.
    /// </summary>
    /// <param name="line">
    /// The line: the command's name, then its arguments, split at spaces, a word in double quotes keeping its spaces.
    /// </param>
    /// <returns>
    /// How it went, once its command has answered: <see cref="ConsoleStatus.Failed"/> for an unknown command, arguments
    /// that don't fit, or a command that threw.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is null.</exception>
    ValueTask<ConsoleStatus> Submit(string line);

    /// <summary>
    /// Logs a line that's no command's answer: Godot's output, the sim's news. Safe to call from any thread.
    /// </summary>
    /// <param name="text">What it says, lines split by <c>\n</c>.</param>
    /// <param name="status">What it's coloured by: <see cref="ConsoleStatus.Done"/> unless said.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    void Write(string text, ConsoleStatus status = ConsoleStatus.Done);

    /// <summary>
    /// What the word at the caret may be completed to, as a view's Tab key asks: a command's name, or an argument its
    /// parameter's parser offers.
    /// </summary>
    /// <param name="line">The line typed so far.</param>
    /// <param name="caret">Where the caret is in it, from 0 to its length.</param>
    /// <returns>The word's place in the line and what may replace it; no item when there's nothing to offer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="caret"/> is outside the line.</exception>
    ConsoleCompletions Complete(string line, int caret);

    /// <summary>
    /// The command being typed and the parameter at the caret, for a view's hint under the line: how the command is
    /// typed, its parameter there picked out.
    /// </summary>
    /// <param name="line">The line typed so far.</param>
    /// <param name="caret">Where the caret is in it, from 0 to its length.</param>
    /// <returns>
    /// The hint; null when the line names none of the commands added (the console's own among them), or its
    /// parameters' types can't be named.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="caret"/> is outside the line.</exception>
    ConsoleHint? Hint(string line, int caret);
}

/// <summary>
/// What the word at the caret may be completed to, from <see cref="IConsole.Complete"/>: the word's place in the line,
/// its quotes included, to replace by one of <see cref="Items"/>.
/// </summary>
/// <param name="Start">Where the word starts in the line.</param>
/// <param name="Length">Its length; 0 at a new word.</param>
/// <param name="Items">
/// What it may be, names in order, an argument's in its parser's order, quoted when it holds a space: valid until the
/// next completion, so copy it to keep it.
/// </param>
public readonly record struct ConsoleCompletions(int Start, int Length, IReadOnlyList<string> Items);

/// <summary>
/// The command being typed, and which of its parameters the caret is on, from <see cref="IConsole.Hint"/>: what a view
/// shows under the line.
/// </summary>
/// <param name="Command">The command.</param>
/// <param name="Parameter">
/// The parameter's place, from 0; -1 on the command's name; the count of its parameters or more past the last.
/// </param>
/// <param name="Signature">How the command is typed: <c>camera.zoom &lt;zoom: float&gt;</c>.</param>
public readonly record struct ConsoleHint(ConsoleCommandInfo Command, int Parameter, string Signature);

/// <summary>
/// Loum's console, the <see cref="IConsole"/> a game uses: the kit binds one for the whole game. Its own commands are
/// <c>help</c>, <c>help &lt;command&gt;</c>, <c>commands</c> and <c>clear</c>.
/// </summary>
/// <remarks>
/// #225. A line splits into words at spaces, a quoted word keeping its spaces (<c>say "hello there"</c>); the first
/// names the command, the rest are its arguments, each checked by its parameter's parser before the command runs. An
/// unknown name a typo away from a command's is answered "did you mean" it. Single-threaded but for
/// <see cref="Write"/> and its log: a command answering later answers on the thread that awaited, the presenter's. What
/// a command throws is its failure: in a dev build, said with each exception of the chain and where it was thrown; in
/// a release build, its message alone.
/// </remarks>
public sealed class CommandConsole : IConsole
{
    private const string Help = ConsoleOwnNames.Help;
    private const string CommandsName = ConsoleOwnNames.Commands;
    private const string Clear = ConsoleOwnNames.Clear;
    private static readonly string[] Own = [Clear, CommandsName, Help];

    // Each command by name, and the names in order, Loum's own among them.
    private readonly Dictionary<string, Registered> _commands = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Registered>.AlternateLookup<ReadOnlySpan<char>> _byName;
    private readonly List<string> _names = [.. Own];

    // Reused from line to line.
    private readonly List<Range> _words = [];
    private readonly List<Range> _whole = [];
    private readonly List<string> _completions = [];

    /// <summary>A console with Loum's parsers and its own commands, none of a game's yet.</summary>
    public CommandConsole() => _byName = _commands.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <inheritdoc/>
    public ConsoleContext Context { get; } = new();

    /// <inheritdoc/>
    public ConsoleLog Log { get; } = new();

    /// <inheritdoc/>
    public ConsoleHistory History { get; } = new();

    /// <inheritdoc/>
    public void Add(IConsoleCommands commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var infos = commands.Commands;

        // Every refusal before any change, so a refused class adds nothing.
        for (var i = 0; i < infos.Length; i++)
        {
            var info = infos[i];
            if (Array.IndexOf(Own, info.Name) >= 0)
            {
                throw new InvalidOperationException(
                    $"{commands.GetType().Name}'s command {info.Name} is the console's own: rename it"
                );
            }

            if (_commands.TryGetValue(info.Name, out var taken))
            {
                throw new InvalidOperationException(
                    ReferenceEquals(taken.Owner, commands)
                        ? $"{commands.GetType().Name} is already in the console: add it once, remove it when it's gone"
                        : $"{commands.GetType().Name}'s command {info.Name} is {taken.Owner.GetType().Name}'s already: "
                            + "rename one, or remove the other first"
                );
            }

            foreach (var parameter in info.Parameters)
            {
                if (!parameter.HasParser(Context))
                {
                    throw new InvalidOperationException(
                        $"{info.Name}'s parameter {parameter.Name} has no parser in this console: add the game's, "
                            + "console.Context.Parsers.Add(new ...Parser())"
                    );
                }
            }
        }

        for (var i = 0; i < infos.Length; i++)
        {
            _commands.Add(infos[i].Name, new Registered(commands, i, infos[i]));
            var at = _names.BinarySearch(infos[i].Name, StringComparer.Ordinal);
            _names.Insert(~at, infos[i].Name);
        }
    }

    /// <inheritdoc/>
    public void Remove(IConsoleCommands commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        foreach (var info in commands.Commands)
        {
            if (_commands.TryGetValue(info.Name, out var registered) && ReferenceEquals(registered.Owner, commands))
            {
                _commands.Remove(info.Name);
                _names.RemoveAt(_names.BinarySearch(info.Name, StringComparer.Ordinal));
            }
        }
    }

    /// <inheritdoc/>
    public void Write(string text, ConsoleStatus status = ConsoleStatus.Done)
    {
        ArgumentNullException.ThrowIfNull(text);
        Log.Add(ConsoleEntryKind.Output, status, text);
    }

    /// <inheritdoc/>
    public ValueTask<ConsoleStatus> Submit(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        History.Add(line);
        Split(line, _words);
        if (_words.Count == 0)
            return new(ConsoleStatus.Done);
        Log.Add(ConsoleEntryKind.Input, ConsoleStatus.Done, line);

        var name = line.AsSpan()[_words[0]];
        if (name.SequenceEqual(Help))
            return new(Answer(HelpText(line)));
        if (name.SequenceEqual(CommandsName))
            return new(Answer(ConsoleResult.Done(string.Join(", ", _names))));
        if (name.SequenceEqual(Clear))
        {
            Log.Clear();
            return new(ConsoleStatus.Done);
        }

        if (!_byName.TryGetValue(name, out var registered))
            return new(Answer(ConsoleResult.Failed(Unknown(name))));

        ValueTask<ConsoleResult> run;
        try
        {
            if (Refusal(line, registered.Info) is { } refusal)
                return new(Answer(ConsoleResult.Failed(refusal)));
            run = registered.Owner.Run(registered.Index, new ConsoleArguments(line, _words, registered.Info, Context));
        }
        // CA1031: whatever a command or a game's parser throws is the line's failure, said in the log.
#pragma warning disable CA1031
        catch (Exception exception)
        {
            return new(Answer(Thrown(exception)));
        }
#pragma warning restore CA1031

        if (run.IsCompletedSuccessfully)
            return new(Answer(run.Result));
        return Waited(run, Log.Add(ConsoleEntryKind.Output, ConsoleStatus.Done, "…", pending: true));
    }

    // Why the line's arguments don't fit the command, its parsers asked; null when they do.
    private string? Refusal(string line, ConsoleCommandInfo info)
    {
        var count = _words.Count - 1;
        if (count < info.Required || count > info.Parameters.Length)
            return $"{info.Name} takes {info.Signature(Context)}";
        for (var i = 0; i < count; i++)
        {
            var parameter = info.Parameters[i];
            if (parameter.Check(line.AsSpan()[_words[i + 1]], Context) is { } problem)
                return $"{parameter.Name}: {problem}";
        }

        return null;
    }

    /// <inheritdoc/>
    public ConsoleCompletions Complete(string line, int caret)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentOutOfRangeException.ThrowIfNegative(caret);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caret, line.Length);
        _completions.Clear();
        var (word, start, length, typedRange) = WordAt(line, caret);
        var typed = line.AsSpan()[typedRange];
        if (word == 0)
        {
            foreach (var name in _names)
                Completions.AddStarting(_completions, typed, name);
            return new(start, length, _completions);
        }

        var first = line.AsSpan()[_words[0]];
        if (first.SequenceEqual(Help) && word == 1)
        {
            foreach (var name in _names)
                Completions.AddStarting(_completions, typed, name);
        }
        else if (_byName.TryGetValue(first, out var registered) && word - 1 < registered.Info.Parameters.Length)
        {
            var parameter = registered.Info.Parameters[word - 1];
            try
            {
                if (parameter.HasParser(Context))
                    parameter.Complete(typed, Context, _completions);
                // A completion with a space is one word only quoted.
                for (var i = 0; i < _completions.Count; i++)
                {
                    if (_completions[i].AsSpan().ContainsAny(' ', '\t'))
                        _completions[i] = $"\"{_completions[i]}\"";
                }
            }
            // CA1031: a game's parser that throws while completing offers nothing; Submit says what it throws.
#pragma warning disable CA1031
            catch (Exception)
            {
                _completions.Clear();
            }
#pragma warning restore CA1031
        }

        return new(start, length, _completions);
    }

    /// <inheritdoc/>
    public ConsoleHint? Hint(string line, int caret)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentOutOfRangeException.ThrowIfNegative(caret);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caret, line.Length);
        var (word, _, _, _) = WordAt(line, caret);
        if (_words.Count == 0 || !_byName.TryGetValue(line.AsSpan()[_words[0]], out var registered))
            return null;
        try
        {
            return new ConsoleHint(registered.Info, word - 1, registered.Info.Signature(Context));
        }
        // CA1031: a game's parser whose type name throws gives no hint; Submit says what it throws.
#pragma warning disable CA1031
        catch (Exception)
        {
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Splits <paramref name="line"/> into its words, at spaces and tabs; a word in double quotes keeps its spaces,
    /// its quotes left out, and a quote left open runs to the line's end.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <param name="into">Each word, its quotes left out.</param>
    /// <param name="whole">Each word with its quotes, where the caret may stand; none when null.</param>
    internal static void Split(string line, List<Range> into, List<Range>? whole = null)
    {
        into.Clear();
        whole?.Clear();
        var i = 0;
        while (i < line.Length)
        {
            if (char.IsWhiteSpace(line[i]))
            {
                i++;
                continue;
            }

            if (line[i] == '"')
            {
                var close = line.AsSpan(i + 1).IndexOf('"');
                var end = close < 0 ? line.Length : i + 1 + close;
                into.Add(new Range(i + 1, end));
                whole?.Add(new Range(i, Math.Min(end + 1, line.Length)));
                i = end + 1;
                continue;
            }

            var start = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]))
                i++;
            into.Add(new Range(start, i));
            whole?.Add(new Range(start, i));
        }
    }

    // The word the caret is in or just after, by its place among the line's words: where it stands, its quotes
    // included, which a completion replaces, and what's typed of it before the caret, inside its quotes; at a space, a
    // new word there. Leaves the line's words in _words.
    private (int Word, int Start, int Length, Range Typed) WordAt(string line, int caret)
    {
        Split(line, _words, _whole);
        for (var i = 0; i < _whole.Count; i++)
        {
            var (start, length) = _whole[i].GetOffsetAndLength(line.Length);
            if (caret >= start && caret <= start + length)
            {
                var (from, count) = _words[i].GetOffsetAndLength(line.Length);
                var to = Math.Clamp(caret, from, from + count);
                return (i, start, length, new Range(from, to));
            }

            if (caret < start)
                return (i, caret, 0, new Range(caret, caret));
        }

        return (_words.Count, caret, 0, new Range(caret, caret));
    }

    private string HelpText(string line)
    {
        if (_words.Count > 1)
        {
            var asked = line.AsSpan()[_words[1]];
            if (_byName.TryGetValue(asked, out var registered))
                return Describe(registered.Info);
            if (asked.SequenceEqual(Help) || asked.SequenceEqual(CommandsName) || asked.SequenceEqual(Clear))
                return OwnHelp(asked.ToString());
            return Unknown(asked);
        }

        var text = new StringBuilder("Type a command and its arguments; Tab completes, help <command> says more.");
        foreach (var name in _names)
        {
            text.Append('\n').Append(name);
            var summary = _commands.TryGetValue(name, out var registered) ? registered.Info.Summary : OwnHelp(name);
            if (summary.Length > 0)
                text.Append(" — ").Append(Short(summary));
        }

        return text.ToString();
    }

    /// <summary>How long a summary the list of commands shows: help on one command shows it whole.</summary>
    internal const int ListedSummary = 80;

    // A summary for the list: cut at a space before its limit, with an ellipsis, when it's longer.
    private static string Short(string summary)
    {
        if (summary.Length <= ListedSummary)
            return summary;
        var cut = summary.AsSpan(0, ListedSummary + 1).LastIndexOf(' ');
        return string.Concat(summary.AsSpan(0, cut > 0 ? cut : ListedSummary), "…");
    }

    private static string OwnHelp(string name) =>
        name switch
        {
            Help => "Lists the commands, or says how one is typed: help <command>.",
            CommandsName => "Lists the commands' names.",
            _ => "Clears the log.",
        };

    private string Describe(ConsoleCommandInfo info)
    {
        var text = new StringBuilder(info.Signature(Context));
        if (info.Summary.Length > 0)
            text.Append("\n  ").Append(info.Summary);
        foreach (var parameter in info.Parameters)
        {
            if (parameter.Summary.Length > 0)
                text.Append("\n  ").Append(parameter.Name).Append(": ").Append(parameter.Summary);
        }

        return text.ToString();
    }

    // An unknown name, with the nearest one when it's a typo away.
    private string Unknown(ReadOnlySpan<char> name)
    {
        string? nearest = null;
        var best = 3; // 3 edits or more isn't a typo
        foreach (var candidate in _names)
        {
            var distance = Distance(name, candidate);
            if (distance < best)
            {
                best = distance;
                nearest = candidate;
            }
        }

        return nearest is null
            ? $"unknown command {name}: help lists them"
            : $"unknown command {name}, did you mean {nearest}?";
    }

    // Levenshtein's distance, on two rows.
    private static int Distance(ReadOnlySpan<char> a, string b)
    {
        Span<int> previous = stackalloc int[b.Length + 1];
        Span<int> current = stackalloc int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
            previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            current.CopyTo(previous);
        }

        return previous[b.Length];
    }

    private static ConsoleResult Thrown(Exception exception)
    {
#if LOUM_NAMES
        // Dev builds: each exception of the chain, the outer first, with where it was thrown, by method, without file
        // and line: reading them from the PDBs leaves the process allocating where it didn't (an allocation guard run
        // after it failed by 32 bytes, #226).
        var text = new StringBuilder();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (text.Length > 0)
                text.Append("\n---> ");
            text.Append(current.GetType().Name).Append(": ").Append(current.Message).Append('\n');
            text.Append(new System.Diagnostics.StackTrace(current, fNeedFileInfo: false).ToString().TrimEnd());
        }

        return ConsoleResult.Failed(text.ToString());
#else
        return ConsoleResult.Failed(exception.Message);
#endif
    }

    private ConsoleStatus Answer(ConsoleResult result)
    {
        Log.Add(ConsoleEntryKind.Output, result.Status, result.Text ?? Said(result.Status));
        return result.Status;
    }

    // What an answer with no text says.
    private static string Said(ConsoleStatus status) =>
        status switch
        {
            ConsoleStatus.Done => "done",
            ConsoleStatus.Warning => "done, with a warning",
            _ => "failed",
        };

    private async ValueTask<ConsoleStatus> Waited(ValueTask<ConsoleResult> run, ConsoleEntry entry)
    {
        ConsoleResult result;
        try
        {
            result = await run.ConfigureAwait(true); // the presenter's thread, where the command began
        }
        catch (Exception exception) // CA1031: whatever a command throws is its failure, said in the log
#pragma warning disable CA1031
        {
            result = Thrown(exception);
        }
#pragma warning restore CA1031

        Log.Answer(entry, result.Status, result.Text ?? Said(result.Status));
        return result.Status;
    }

    private readonly record struct Registered(IConsoleCommands Owner, int Index, ConsoleCommandInfo Info);
}

namespace Loum.Presentation.Console;

/// <summary>What a log line is: a line typed, or what came of one or of anything else (Godot's output, the sim).</summary>
public enum ConsoleEntryKind
{
    /// <summary>A line typed, as it was.</summary>
    Input,

    /// <summary>An answer, or a line logged.</summary>
    Output,
}

/// <summary>
/// A line of the console's log, never changed once made, so it reads whole from any thread. An answer that comes later
/// is a pending line showing "…" until its command answers, when a new line takes its place, the log's
/// <see cref="ConsoleLog.Version"/> moving on.
/// </summary>
public sealed class ConsoleEntry
{
    /// <summary>A line, as the log makes it.</summary>
    internal ConsoleEntry(ConsoleEntryKind kind, ConsoleStatus status, string text, bool pending)
    {
        Kind = kind;
        Status = status;
        Text = text;
        Pending = pending;
    }

    /// <summary>A line typed, or an answer.</summary>
    public ConsoleEntryKind Kind { get; }

    /// <summary>How it went: what it's coloured by.</summary>
    public ConsoleStatus Status { get; }

    /// <summary>What it says, lines split by <c>\n</c>.</summary>
    public string Text { get; }

    /// <summary>Whether its command hasn't answered yet.</summary>
    public bool Pending { get; }
}

/// <summary>
/// The console's log, the last <see cref="Capacity"/> lines, the oldest dropped first (#225). Written from any thread
/// (Godot's output may come from another), read by the presenter, which redraws when <see cref="Version"/> moves.
/// </summary>
public sealed class ConsoleLog
{
    /// <summary>How many lines it keeps.</summary>
    public const int Capacity = 500;

    private readonly Lock _lock = new();
    private readonly List<ConsoleEntry> _entries = [];
    private int _version;

    /// <summary>Moves on with each change: a line added, answered or cleared.</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>How many lines it holds.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
                return _entries.Count;
        }
    }

    /// <summary>Its lines, oldest first, into <paramref name="into"/>, cleared first; the version they're of.</summary>
    public int CopyTo(List<ConsoleEntry> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        lock (_lock)
        {
            into.Clear();
            into.AddRange(_entries);
            return _version;
        }
    }

    /// <summary>The last line; null when there's none.</summary>
    public ConsoleEntry? Last
    {
        get
        {
            lock (_lock)
                return _entries.Count == 0 ? null : _entries[^1];
        }
    }

    /// <summary>Adds a line, dropping the oldest when full; the line, for a pending one's answer.</summary>
    internal ConsoleEntry Add(ConsoleEntryKind kind, ConsoleStatus status, string text, bool pending = false)
    {
        var entry = new ConsoleEntry(kind, status, text, pending);
        lock (_lock)
        {
            if (_entries.Count == Capacity)
                _entries.RemoveAt(0);
            _entries.Add(entry);
            _version++;
        }

        return entry;
    }

    /// <summary>Puts a pending line's answer in its place; nothing when it's gone, cleared or dropped.</summary>
    internal void Answer(ConsoleEntry pending, ConsoleStatus status, string text)
    {
        lock (_lock)
        {
            // From the end: the pending line is a recent one.
            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(_entries[i], pending))
                {
                    _entries[i] = new ConsoleEntry(pending.Kind, status, text, pending: false);
                    _version++;
                    return;
                }
            }
        }
    }

    /// <summary>Empties the log.</summary>
    internal void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _version++;
        }
    }
}

/// <summary>
/// The lines typed, the last <see cref="Capacity"/>, for the up and down keys (#225): a line typed twice in a row is
/// kept once. Browsing starts after the newest, and starts there again once a line is typed.
/// </summary>
public sealed class ConsoleHistory
{
    /// <summary>How many lines it keeps.</summary>
    public const int Capacity = 64;

    private readonly List<string> _lines = [];
    private int _at; // the line browsed, from 0 the oldest; Count when after the newest

    /// <summary>How many lines it holds.</summary>
    public int Count => _lines.Count;

    /// <summary>The line before the one browsed; null at the oldest.</summary>
    public string? Previous()
    {
        if (_at == 0)
            return null;
        _at--;
        return _lines[_at];
    }

    /// <summary>The line after the one browsed; empty once past the newest, where a new line is typed.</summary>
    public string? Next()
    {
        if (_at >= _lines.Count)
            return null;
        _at++;
        return _at == _lines.Count ? "" : _lines[_at];
    }

    /// <summary>Keeps a line typed, unless blank or the newest again; browsing starts after the newest.</summary>
    internal void Add(string line)
    {
        if (line.AsSpan().Trim().IsEmpty)
        {
            _at = _lines.Count;
            return;
        }

        if (_lines.Count == 0 || !string.Equals(_lines[^1], line, StringComparison.Ordinal))
        {
            if (_lines.Count == Capacity)
                _lines.RemoveAt(0);
            _lines.Add(line);
        }

        _at = _lines.Count;
    }
}

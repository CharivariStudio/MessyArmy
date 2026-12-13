namespace Loum.Presentation.Console;

/// <summary>
/// What a line of the console's log is: a line typed, or what came of one or of anything else (Godot's output, the
/// sim's answers).
/// </summary>
public enum ConsoleEntryKind
{
    /// <summary>A line typed, as it was.</summary>
    Input,

    /// <summary>An answer, or a line logged.</summary>
    Output,
}

/// <summary>
/// A line of the console's log, as a view draws it: what it says, whether it was typed or answered, and how it went.
/// An answer that comes later is a pending line, showing "…" until its command answers: a new line then takes its
/// place, and the log's <see cref="ConsoleLog.Version"/> moves on.
/// </summary>
/// <remarks>Never changed once made, so it reads whole from any thread.</remarks>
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

    /// <summary>Whether it's a line typed or an answer.</summary>
    public ConsoleEntryKind Kind { get; }

    /// <summary>How it went: what a view colours it by.</summary>
    public ConsoleStatus Status { get; }

    /// <summary>What it says, lines split by <c>\n</c>.</summary>
    public string Text { get; }

    /// <summary>Whether its command hasn't answered yet: a view shows "…" meanwhile.</summary>
    public bool Pending { get; }
}

/// <summary>
/// The console's log: the lines typed and the answers, the last <see cref="Capacity"/> of them, the oldest dropped
/// first. A view reads it from <see cref="IConsole.Log"/>, and draws it again only when <see cref="Version"/> has
/// moved, copying its lines with <see cref="CopyTo"/>. Safe to read from any thread.
/// </summary>
/// <remarks>
/// #225. Written from any thread (Godot's output may come from another), read by the presenter. The console writes it;
/// a line from elsewhere goes through <see cref="IConsole.Write"/>.
/// </remarks>
public sealed class ConsoleLog
{
    /// <summary>How many lines it keeps.</summary>
    public const int Capacity = 500;

    private readonly Lock _lock = new();
    private readonly List<ConsoleEntry> _entries = [];
    private int _version;

    /// <summary>
    /// An empty log. A console makes its own, <see cref="IConsole.Log"/>, the one to read: a log made apart stays
    /// empty, since only the console writes to one.
    /// </summary>
    public ConsoleLog() { }

    /// <summary>
    /// A number that moves on with each change, a line added, answered or cleared: a view compares it with the one its
    /// last copy was of, to draw again only when it differs.
    /// </summary>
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

    /// <summary>Copies its lines, oldest first, into <paramref name="into"/>, cleared first.</summary>
    /// <param name="into">
    /// The list to fill, kept by the view so that a copy allocates nothing once it has grown.
    /// </param>
    /// <returns>The <see cref="Version"/> the lines copied are of.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="into"/> is null.</exception>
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
/// The lines typed, the last <see cref="Capacity"/> of them, for a view's up and down keys: up calls
/// <see cref="Previous"/>, down <see cref="Next"/>, each giving the line to show in the field. A line typed twice in a
/// row is kept once. Browsing starts after the newest line, and starts there again once a line is typed.
/// </summary>
/// <remarks>#225. The console keeps each line submitted. Single-threaded, as the console but for its log.</remarks>
public sealed class ConsoleHistory
{
    /// <summary>How many lines it keeps.</summary>
    public const int Capacity = 64;

    private readonly List<string> _lines = [];
    private int _at; // the line browsed, from 0 the oldest; Count when after the newest

    /// <summary>
    /// An empty history. A console makes its own, <see cref="IConsole.History"/>, the one to browse: a history made
    /// apart stays empty, since only the console adds to one.
    /// </summary>
    public ConsoleHistory() { }

    /// <summary>How many lines it holds.</summary>
    public int Count => _lines.Count;

    /// <summary>Browses back a line: what the up key shows.</summary>
    /// <returns>The line before the one browsed; null when the oldest is browsed already, or none was typed.</returns>
    public string? Previous()
    {
        if (_at == 0)
            return null;
        _at--;
        return _lines[_at];
    }

    /// <summary>Browses on a line: what the down key shows.</summary>
    /// <returns>
    /// The line after the one browsed; empty on moving past the newest, where a new line is typed; null when past it
    /// already.
    /// </returns>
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

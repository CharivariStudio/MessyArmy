using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// One command as the log holds it (decision 414): its stamp, and its kind's place among the log's kinds. 24 bytes, no
/// padding, as a save writes it.
/// </summary>
/// <param name="Tick">The tick it ran on, or runs on.</param>
/// <param name="Sequence">Its player's sequence number for it.</param>
/// <param name="Player">Who sent it.</param>
/// <param name="Kind">Its kind's place among the log's kinds.</param>
internal readonly record struct LoggedCommand(long Tick, long Sequence, int Player, int Kind)
{
    /// <summary>Its bytes in a save: the tick, the sequence number, the player and the kind, little-endian.</summary>
    public const int Size = (2 * sizeof(long)) + (2 * sizeof(int));
}

/// <summary>
/// A command kind as the log holds it (decision 414, #304): its name, the field list generated code noted for it, and
/// the values of its commands that ran, each a row of its layout with what its fields don't cover zeroed, so the same
/// commands write the same bytes.
/// </summary>
internal sealed class LogKind
{
    private readonly (int Offset, int Length)[] _gaps; // what no field covers: zeroed in every row
    private byte[] _rows = [];

    /// <summary>A kind the log knows from now, holding no command yet.</summary>
    /// <param name="place">Its place among the log's kinds.</param>
    /// <param name="name">Its name: the catalogue's, or its type's in a save when generated code noted none.</param>
    /// <param name="layout">Its field list; null when generated code noted none.</param>
    /// <param name="size">Its bytes a row.</param>
    public LogKind(int place, string name, SavedLayout? layout, int size)
    {
        Place = place;
        Name = name;
        Layout = layout;
        Size = size;
        _gaps = layout is null ? [] : GapsOf(layout);
    }

    /// <summary>Its place among the log's kinds.</summary>
    public int Place { get; }

    /// <summary>Its name, by which a save writes it.</summary>
    public string Name { get; }

    /// <summary>Its field list; null when generated code noted none, so no save can hold it.</summary>
    public SavedLayout? Layout { get; }

    /// <summary>Its bytes a row.</summary>
    public int Size { get; }

    /// <summary>How many of its commands the log holds.</summary>
    public int Count { get; private set; }

    /// <summary>Its commands' values, in the order they ran.</summary>
    public ReadOnlySpan<byte> Rows => _rows.AsSpan(0, Count * Size);

    /// <summary>Writes <paramref name="value"/> into <paramref name="row"/>, which holds <see cref="Size"/> bytes, its gaps zeroed.</summary>
    public void Write<T>(in T value, Span<byte> row)
        where T : unmanaged
    {
        MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)).CopyTo(row);
        foreach (var (offset, length) in _gaps)
            row.Slice(offset, length).Clear();
    }

    /// <summary>Adds <paramref name="value"/>'s row, growing the rows by doubling: what allocates is the growth alone.</summary>
    public void Add<T>(in T value)
        where T : unmanaged
    {
        Reserve(Count + 1);
        Write(value, _rows.AsSpan(Count * Size, Size));
        Count++;
    }

    /// <summary>Adds rows a load read, in this build's layout.</summary>
    public void Add(ReadOnlySpan<byte> rows)
    {
        var count = rows.Length / Size;
        Reserve(Count + count);
        rows.CopyTo(_rows.AsSpan(Count * Size));
        Count += count;
    }

    /// <summary>Makes room for <paramref name="count"/> rows in all.</summary>
    public void Reserve(int count)
    {
        if (count * Size <= _rows.Length)
            return;
        var rows = Math.Max(count, Math.Max(16, 2 * (_rows.Length / Size)));
        Array.Resize(ref _rows, rows * Size);
    }

    // Each run of bytes no field covers, in order.
    private static (int Offset, int Length)[] GapsOf(SavedLayout layout)
    {
        var covered = new bool[layout.Size];
        foreach (var field in layout.Fields)
            covered.AsSpan(field.Offset, field.Width).Fill(true);
        var gaps = new List<(int, int)>();
        for (var at = 0; at < covered.Length; )
        {
            var gap = covered.AsSpan(at).IndexOf(false);
            if (gap < 0)
                break;
            var start = at + gap;
            var end = covered.AsSpan(start).IndexOf(true);
            var length = end < 0 ? covered.Length - start : end;
            gaps.Add((start, length));
            at = start + length;
        }
        return [.. gaps];
    }
}

/// <summary>
/// The command log (decision 414, #304): every command that ran since the sim's history began, rejected ones among them,
/// each with its stamp and its value, in the order they ran, which is (tick, player, sequence) order. With the start
/// the sim was made from, it's what a replay needs: the seed, the start and the log, on the same build and data, end on
/// the save's checksum. Not state: two sims alike can hold different logs, so the checksum skips it (decision 402). A
/// tick with no command touches nothing; logging one allocates only when the log grows, by doubling.
/// </summary>
internal sealed class CommandLog
{
    private readonly List<LogKind> _kinds = [];
    private readonly Dictionary<string, LogKind> _byName = new(StringComparer.Ordinal); // looked up only (D2)
    private LoggedCommand[] _commands = [];

    /// <summary>
    /// The tick its history starts after: 0 for a sim made from its start, a load's tick for a sim loaded from a save
    /// that held no log (format 5 and before) or across another build or other data (decision 414's amendment), whose
    /// earlier commands are lost.
    /// </summary>
    public long From { get; set; }

    /// <summary>
    /// What the sim was made from (decision 77), by keys; empty when its history starts at a load, as <see cref="From"/>
    /// says.
    /// </summary>
    public IReadOnlyList<SaveStartEntry> Start { get; set; } = [];

    /// <summary>How many commands it holds.</summary>
    public int Count { get; private set; }

    /// <summary>Its commands, in the order they ran.</summary>
    public ReadOnlySpan<LoggedCommand> Commands => _commands.AsSpan(0, Count);

    /// <summary>Every kind it knows, by place: each kind a system handles or handled.</summary>
    public IReadOnlyList<LogKind> Kinds => _kinds;

    /// <summary>The kind named <paramref name="name"/>, made when it's new: a handler's kind, the same again for a handler made again after a failed factory.</summary>
    public LogKind KindNamed(string name, SavedLayout? layout, int size)
    {
        if (_byName.TryGetValue(name, out var kind))
            return kind; // its type's, so its field list the same
        kind = new LogKind(_kinds.Count, name, layout, size);
        _kinds.Add(kind);
        _byName.Add(name, kind);
        return kind;
    }

    /// <summary>Logs <paramref name="value"/>, of <paramref name="kind"/>, sent as <paramref name="stamp"/>, as it runs.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add<T>(LogKind kind, in CommandStamp stamp, in T value)
        where T : unmanaged
    {
        if (Count == _commands.Length)
            Array.Resize(ref _commands, Math.Max(16, 2 * _commands.Length));
        _commands[Count++] = new LoggedCommand(stamp.Tick, stamp.Sequence, stamp.Player, kind.Place);
        kind.Add(value);
    }

    /// <summary>Adds a command a load read, its kind's row added by the caller.</summary>
    public void Add(in LoggedCommand command)
    {
        if (Count == _commands.Length)
            Array.Resize(ref _commands, Math.Max(16, 2 * _commands.Length));
        _commands[Count++] = command;
    }

    /// <summary>Makes room for <paramref name="count"/> more commands, each kind's among them: a test's, so the ticks it measures log without growing.</summary>
    public void Reserve(int count)
    {
        if (_commands.Length < Count + count)
            Array.Resize(ref _commands, Count + count);
        foreach (var kind in _kinds)
            kind.Reserve(kind.Count + count);
    }
}

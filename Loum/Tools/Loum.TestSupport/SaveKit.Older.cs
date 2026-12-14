using System.Buffers.Binary;
using Loum.Core;
using Loum.Ecs;

namespace Loum.TestSupport;

public static partial class SaveKit
{
    /// <summary>
    /// The save at <paramref name="from"/> as an earlier build would have written it in format 4, before a save held
    /// tables (decision 449, #142): its tables and their blocks left out, each assembly of its build at another version,
    /// written to <paramref name="to"/>. So a game's test loads what a save from before the bump holds, whatever build
    /// runs it, its sim's systems making their tables as a new sim does.
    /// </summary>
    /// <exception cref="ArgumentNullException">A path is null.</exception>
    /// <exception cref="InvalidOperationException">The file isn't a save this build reads.</exception>
    public static void Older(string from, string to) => Earlier(from, to, 4);

    /// <summary>
    /// The save at <paramref name="from"/> as an earlier build would have written it in format 5, before a save held its
    /// command log (decision 414, #304): the log, its start and their blocks left out, each assembly of its build at
    /// another version, written to <paramref name="to"/>. So a game's test loads what a save from before the bump holds,
    /// its history starting at that load.
    /// </summary>
    /// <exception cref="ArgumentNullException">A path is null.</exception>
    /// <exception cref="InvalidOperationException">The file isn't a save this build reads.</exception>
    public static void BeforeCommandLog(string from, string to) => Earlier(from, to, 5);

    // The save at `from` written to `to` in `format`, 4 or 5: what that format can't hold left out, the blocks of which
    // are the file's last (the tables', then the command log's).
    private static void Earlier(string from, string to, int format)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (SaveFile.ReadHead(from, out var read) is { } refusal)
            throw new InvalidOperationException($"{from} isn't a save this build reads: {refusal}.");
        var header = read!; // !: no refusal, a header
        var bytes = File.ReadAllBytes(from);
        var dropped = LogSize(header);
        if (format < 5)
        {
            dropped += header
                .Tables.AsValueEnumerable()
                .Sum(static t => t.Blocks.AsValueEnumerable().Sum(static b => b.Size));
        }
        var all = RowsStart(header, bytes.Length);
        var kept = bytes.AsSpan((int)all, (int)(bytes.Length - SaveFormat.HashSize - all - dropped)).ToArray(); // the dropped are last
        var older = header with
        {
            Format = format,
            Tables = format < 5 ? [] : header.Tables,
            Log = SaveLogEntry.None,
            Builds =
            [
                .. header.Builds.AsValueEnumerable().Select(static b => b with { Version = b.Version + "-older" }),
            ],
        };
        var length = SaveFormat.Head(older).Length + kept.Length + SaveFormat.HashSize; // every number is fixed width
        older = older with { FileLength = length };
        var head = SaveFormat.Head(older);
        var chain = new ChainHash();
        chain.Add(head);
        chain.Add(kept);
        var end = new byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        File.WriteAllBytes(to, [.. head, .. kept, .. end]);
    }

    /// <summary>
    /// The save at <paramref name="from"/> as an earlier build would have written it before its game declared the table
    /// of <paramref name="row"/> rows, by the row's name in a save: that table and its blocks left out, each assembly of
    /// its build at another version, written to <paramref name="to"/>. So a game's test loads what a save from before a
    /// new table holds, its system making that table's part as a new sim does (decision 449).
    /// </summary>
    /// <exception cref="ArgumentNullException">A path or the row is null.</exception>
    /// <exception cref="InvalidOperationException">The file isn't a save this build reads, or holds no such table.</exception>
    public static void TableDropped(string from, string to, string row)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(row);
        if (SaveFile.ReadHead(from, out var read) is { } refusal)
            throw new InvalidOperationException($"{from} isn't a save this build reads: {refusal}.");
        var header = read!; // !: no refusal, a header
        var table =
            header.Tables.AsValueEnumerable().FirstOrDefault(t => t.Layout.Name == row)
            ?? throw new InvalidOperationException($"{from} holds no table of {row}.");
        var bytes = File.ReadAllBytes(from);
        var start = RowsStart(header, bytes.Length);
        var blocks = bytes.AsSpan((int)start, (int)(bytes.Length - SaveFormat.HashSize - start)).ToArray();
        // A table's blocks are written one after the other, and the tables' after every other block but the command
        // log's: only a later table's blocks and the log's move, back by the dropped ones' size.
        long first = blocks.Length,
            end = 0;
        foreach (var block in table.Blocks)
        {
            first = Math.Min(first, block.Offset);
            end = Math.Max(end, block.Offset + block.Size);
        }
        var removed = Math.Max(0, end - first);
        byte[] kept = table.Blocks.Count == 0 ? blocks : [.. blocks.AsSpan(0, (int)first), .. blocks.AsSpan((int)end)];
        var dropped = header with
        {
            Tables =
            [
                .. header
                    .Tables.AsValueEnumerable()
                    .Where(t => t.Layout.Name != row)
                    .Select(t =>
                        t with
                        {
                            Blocks =
                            [
                                .. t
                                    .Blocks.AsValueEnumerable()
                                    .Select(b => b.Offset >= end ? b with { Offset = b.Offset - removed } : b),
                            ],
                        }
                    ),
            ],
            Log = Moved(header, end, -removed),
            Builds =
            [
                .. header.Builds.AsValueEnumerable().Select(static b => b with { Version = b.Version + "-older" }),
            ],
        };
        dropped = dropped with { FileLength = SaveFormat.Head(dropped).Length + kept.Length + SaveFormat.HashSize };
        var head = SaveFormat.Head(dropped);
        var chain = new ChainHash();
        chain.Add(head);
        chain.Add(kept);
        var hash = new byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(hash, chain.Finish());
        File.WriteAllBytes(to, [.. head, .. kept, .. hash]);
    }

    /// <summary>
    /// The save at <paramref name="from"/> with its table of <paramref name="row"/> rows, by the row's name in a save,
    /// said to be <paramref name="width"/> rows a line, written to <paramref name="to"/>: a forged file whose blocks
    /// are whole, for a game's test of what its system refuses (decision 449, <see cref="SystemSetup.RefuseLoad"/>).
    /// </summary>
    /// <exception cref="ArgumentNullException">A path or the row is null.</exception>
    /// <exception cref="InvalidOperationException">The file isn't a save this build reads, or holds no such table.</exception>
    public static void TableLaidOut(string from, string to, string row, int width)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(row);
        if (SaveFile.ReadHead(from, out var read) is { } refusal)
            throw new InvalidOperationException($"{from} isn't a save this build reads: {refusal}.");
        var header = read!; // !: no refusal, a header
        if (!header.Tables.AsValueEnumerable().Any(t => t.Layout.Name == row))
            throw new InvalidOperationException($"{from} holds no table of {row}.");
        var bytes = File.ReadAllBytes(from);
        var start = RowsStart(header, bytes.Length);
        var blocks = bytes.AsSpan((int)start, (int)(bytes.Length - SaveFormat.HashSize - start)).ToArray();
        var forged = header with
        {
            Tables =
            [
                .. header.Tables.AsValueEnumerable().Select(t => t.Layout.Name == row ? t with { Width = width } : t),
            ],
        };
        var head = SaveFormat.Head(forged); // as long as the file's: every number is fixed width
        var chain = new ChainHash();
        chain.Add(head);
        chain.Add(blocks);
        var end = new byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        File.WriteAllBytes(to, [.. head, .. blocks, .. end]);
    }

    /// <summary>
    /// The save at <paramref name="from"/> with the rows of its table of <paramref name="row"/>, by the row's name in a
    /// save, changed by <paramref name="edit"/> on their bytes, written to <paramref name="to"/>, the table's hash said
    /// anew, or left as it was with <paramref name="keepHash"/>: a forged file whose blocks are whole, for a test of what
    /// a load reads in a table (decision 449). The table must be the file's last; its rows are written anew as one block.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The file isn't a save this build reads, or its last table isn't one of <paramref name="row"/>.</exception>
    public static void TableRewritten(string from, string to, string row, Action<byte[]> edit, bool keepHash = false)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(edit);
        if (SaveFile.Open(from, out var opened) is { } refusal)
            throw new InvalidOperationException($"{from} isn't a save this build reads: {refusal}.");
        using var file = opened!; // !: no refusal, a file
        var header = file.Header;
        if (header.Tables.Count == 0 || header.Tables[^1].Layout.Name != row)
            throw new InvalidOperationException($"{from}'s last table isn't one of {row}.");
        var table = header.Tables[^1];
        var rows = new byte[table.Rows * table.Layout.Size];
        if (file.ReadRows(table.Blocks, rows) is { } unread)
            throw new InvalidOperationException($"{from}'s table can't be read: {unread}.");
        edit(rows);
        using var raw = new SaveBuffer(rows.Length);
        raw.Write(0, rows);
        using var room = new SaveBuffer(SaveBlock.CompressBound(rows.Length));
        var size = raw.Compress(0, rows.Length, SaveFormat.ChunkWidth(table.Layout.Size), room, 0);
        var block = new byte[size];
        room.Read(0, block);
        var bytes = File.ReadAllBytes(from);
        var start = RowsStart(header, bytes.Length);
        var before = table.Blocks[0].Offset; // the table's blocks are the file's last but the command log's
        var after = table.Blocks[^1].Offset + table.Blocks[^1].Size;
        var kept = bytes.AsSpan((int)start, (int)before).ToArray();
        var log = bytes.AsSpan((int)(start + after), (int)LogSize(header)).ToArray();
        var forged = header with
        {
            Tables =
            [
                .. header.Tables.AsValueEnumerable().Take(header.Tables.Count - 1),
                table with
                {
                    Hash = keepHash ? table.Hash : SaveBlock.Hash(rows, 0),
                    Blocks = [new SaveBlockEntry(before, size, rows.Length)],
                },
            ],
            Log = Moved(header, after, before + size - after),
        };
        forged = forged with
        {
            FileLength = SaveFormat.Head(forged).Length + kept.Length + size + log.Length + SaveFormat.HashSize,
        };
        var head = SaveFormat.Head(forged);
        var chain = new ChainHash();
        chain.Add(head);
        chain.Add(kept);
        chain.Add(block);
        chain.Add(log);
        var end = new byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        File.WriteAllBytes(to, [.. head, .. kept, .. block, .. log, .. end]);
    }

    /// <summary>What <see cref="CommandsRewritten"/> takes for the log's stamps: 24 bytes a command, its tick, sequence number, player and kind, little-endian.</summary>
    public const string Stamps = "(stamps)";

    /// <summary>
    /// The save at <paramref name="from"/> with the rows of its command log's kind <paramref name="kind"/>, by its name in
    /// the log (<c>move_unit</c>), or its stamps (<see cref="Stamps"/>), changed by <paramref name="edit"/> on their bytes, written to <paramref name="to"/>: a
    /// file whose log isn't what its game ran, whole and readable, for a test of what a replay of it says (decision 414).
    /// Its log's blocks are written anew, one a kind, after every other block, as a capture places them.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The file isn't a save this build reads, or its log holds no command of <paramref name="kind"/>.</exception>
    public static void CommandsRewritten(string from, string to, string kind, Action<byte[]> edit)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(edit);
        if (SaveFile.Open(from, out var opened) is { } refusal)
            throw new InvalidOperationException($"{from} isn't a save this build reads: {refusal}.");
        using var file = opened!; // !: no refusal, a file
        var header = file.Header;
        if (kind != Stamps && !header.Log.Kinds.AsValueEnumerable().Any(k => k.Layout.Name == kind))
            throw new InvalidOperationException($"{from}'s command log holds no {kind}.");
        var bytes = File.ReadAllBytes(from);
        var start = RowsStart(header, bytes.Length);
        var logAt = bytes.Length - SaveFormat.HashSize - start - LogSize(header); // the log's blocks are the file's last
        var kept = bytes.AsSpan((int)start, (int)logAt).ToArray();
        var blocks = new List<byte[]>();
        var at = logAt;
        SaveBlockEntry[] Block(IReadOnlyList<SaveBlockEntry> read, long size, int width, Action<byte[]>? change)
        {
            var rows = new byte[size];
            if (file.ReadRows(read, rows) is { } unread)
                throw new InvalidOperationException($"{from}'s command log can't be read: {unread}.");
            change?.Invoke(rows);
            if (rows.Length == 0)
                return [];
            var room = new byte[SaveBlock.CompressBound(rows.Length)];
            var written = (int)SaveBlock.Compress(rows, SaveFormat.ChunkWidth(width), room);
            blocks.Add(room.AsSpan(0, written).ToArray());
            var entry = new SaveBlockEntry(at, written, rows.Length);
            at += written;
            return [entry];
        }
        var log = header.Log;
        var stamps = Block(
            log.Stamps,
            log.Commands * LoggedCommand.Size,
            LoggedCommand.Size,
            kind == Stamps ? edit : null
        );
        SaveCommandKindEntry[] kinds =
        [
            .. log
                .Kinds.AsValueEnumerable()
                .Select(k =>
                    k with
                    {
                        Blocks = Block(
                            k.Blocks,
                            k.Rows * k.Layout.Size,
                            k.Layout.Size,
                            k.Layout.Name == kind ? edit : null
                        ),
                    }
                ),
        ];
        var rewritten = new byte[at - logAt];
        var into = 0;
        foreach (var block in blocks)
        {
            block.CopyTo(rewritten, into);
            into += block.Length;
        }
        var forged = header with { Log = log with { Stamps = stamps, Kinds = kinds } };
        forged = forged with
        {
            FileLength = SaveFormat.Head(forged).Length + kept.Length + rewritten.Length + SaveFormat.HashSize,
        };
        var head = SaveFormat.Head(forged);
        var chain = new ChainHash();
        chain.Add(head);
        chain.Add(kept);
        chain.Add(rewritten);
        var end = new byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        File.WriteAllBytes(to, [.. head, .. kept, .. rewritten, .. end]);
    }

    /// <summary>
    /// The save at <paramref name="from"/> with its command log's kind <paramref name="kind"/> named
    /// <paramref name="name"/>, written to <paramref name="to"/>: what a save holds of a command its build has since
    /// renamed or removed, for a test of what a load does with it (decision 414's amendment).
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The file isn't a save this build reads, or its log holds no command of <paramref name="kind"/>.</exception>
    public static void CommandRenamed(string from, string to, string kind, string name)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(name);
        if (SaveFile.ReadHead(from, out var read) is { } refusal)
            throw new InvalidOperationException($"{from} isn't a save this build reads: {refusal}.");
        var header = read!; // !: no refusal, a header
        if (!header.Log.Kinds.AsValueEnumerable().Any(k => k.Layout.Name == kind))
            throw new InvalidOperationException($"{from}'s command log holds no {kind}.");
        var bytes = File.ReadAllBytes(from);
        var start = RowsStart(header, bytes.Length);
        var blocks = bytes.AsSpan((int)start, (int)(bytes.Length - SaveFormat.HashSize - start)).ToArray();
        SaveCommandKindEntry[] kinds =
        [
            .. header
                .Log.Kinds.AsValueEnumerable()
                .Select(k =>
                    k.Layout.Name != kind
                        ? k
                        : k with
                        {
                            Layout = new SavedLayout(name, null, k.Layout.Version, k.Layout.Size, k.Layout.Fields),
                        }
                ),
        ];
        var renamed = header with { Log = header.Log with { Kinds = kinds } };
        renamed = renamed with { FileLength = SaveFormat.Head(renamed).Length + blocks.Length + SaveFormat.HashSize };
        var head = SaveFormat.Head(renamed);
        var chain = new ChainHash();
        chain.Add(head);
        chain.Add(blocks);
        var end = new byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        File.WriteAllBytes(to, [.. head, .. blocks, .. end]);
    }

    // The bytes of a save's command log's blocks (decision 414), the file's last.
    private static long LogSize(SaveHeader header) =>
        header.Log.Stamps.AsValueEnumerable().Sum(static b => b.Size)
        + header.Log.Kinds.AsValueEnumerable().Sum(static k => k.Blocks.AsValueEnumerable().Sum(static b => b.Size));

    // The save's command log, its blocks from `from` on moved `by` bytes.
    private static SaveLogEntry Moved(SaveHeader header, long from, long by)
    {
        if (header.Format < SaveFormat.FirstWithLog)
            return header.Log;
        SaveBlockEntry[] Move(IReadOnlyList<SaveBlockEntry> blocks) =>
            [.. blocks.AsValueEnumerable().Select(b => b.Offset >= from ? b with { Offset = b.Offset + by } : b)];
        return header.Log with
        {
            Stamps = Move(header.Log.Stamps),
            Kinds = [.. header.Log.Kinds.AsValueEnumerable().Select(k => k with { Blocks = Move(k.Blocks) })],
        };
    }

    // Where a file's blocks start: its length less its end hash and every block.
    private static long RowsStart(SaveHeader header, long length)
    {
        var blocks = 0L;
        foreach (var column in header.Columns)
        {
            blocks += column.Targets.AsValueEnumerable().Sum(static b => b.Size);
            blocks += column.Blocks.AsValueEnumerable().Sum(static b => b.Size);
            blocks += column.Values.AsValueEnumerable().Sum(static b => b.Size);
        }
        foreach (var kind in header.Events)
            blocks += kind.Blocks.AsValueEnumerable().Sum(static b => b.Size);
        foreach (var table in header.Tables)
            blocks += table.Blocks.AsValueEnumerable().Sum(static b => b.Size);
        return length - SaveFormat.HashSize - blocks - LogSize(header);
    }
}

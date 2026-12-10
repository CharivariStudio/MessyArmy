using System.Buffers.Binary;
using Loum.Core;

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
    public static void Older(string from, string to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (SaveFile.ReadHead(from, out var read) is { } refusal)
            throw new InvalidOperationException($"{from} isn't a save this build reads: {refusal}.");
        var header = read!; // !: no refusal, a header
        var bytes = File.ReadAllBytes(from);
        var tables = header
            .Tables.AsValueEnumerable()
            .Sum(static t => t.Blocks.AsValueEnumerable().Sum(static b => b.Size));
        var all = RowsStart(header, bytes.Length);
        var kept = bytes.AsSpan((int)all, (int)(bytes.Length - SaveFormat.HashSize - all - tables)).ToArray(); // the tables' are last
        var older = header with
        {
            Format = 4,
            Tables = [],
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
        // A table's blocks are written one after the other, and the tables' after every other block: only a later
        // table's blocks move, back by the dropped ones' size.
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
        var before = table.Blocks[0].Offset; // the table's blocks are the file's last
        var kept = bytes.AsSpan((int)start, (int)before).ToArray();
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
        };
        forged = forged with { FileLength = SaveFormat.Head(forged).Length + kept.Length + size + SaveFormat.HashSize };
        var head = SaveFormat.Head(forged);
        var chain = new ChainHash();
        chain.Add(head);
        chain.Add(kept);
        chain.Add(block);
        var end = new byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        File.WriteAllBytes(to, [.. head, .. kept, .. block, .. end]);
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
        return length - SaveFormat.HashSize - blocks;
    }
}

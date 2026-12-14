using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.TestSupport;

/// <summary>
/// A save written again so that its load builds every table the other way round (decisions 402 and 405): each group of
/// units split into groups of one row, last first, so each table's rows come in descending <see cref="SimId"/>, and the
/// groups last first, so their tables are made in the other order. A load spawns each group in the table it ends in
/// (#94), its rows in the file's order, so that's all most need. A group whose pairs or columns name a unit is spawned
/// into its template's table and moved once every unit is made, and Flecs fills the hole a unit moving out leaves with
/// the table's last row: so the groups whose units stay in their template's table come first, and those that differ
/// from it after them, whose holes are then filled only by each other. A group's rows stay in <see cref="SimId"/>
/// order, as a load asks (decision 392), and nothing it holds changes: the same sim, its checksum the file's, in other
/// rows.
/// </summary>
internal static class SaveReversal
{
    /// <summary>
    /// Writes <paramref name="to"/>: the save at <paramref name="from"/>, reversed. Which groups stay in their template's
    /// table is asked of a load of it, on <paramref name="data"/> with <paramref name="addSystems"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The save at <paramref name="from"/> can't be read, or loaded.</exception>
    public static void Write(string from, string to, GameData data, Action<Sim> addSystems)
    {
        if (SaveFile.Open(from, out var opened) is { } refusal)
            throw new InvalidOperationException($"{from} can't be read: {refusal}.");
        using var file = opened!; // !: no refusal, a file
        var header = file.Header;
        var stays = Stays(file, from, data, addSystems);
        var groups = new List<SaveGroupEntry>();
        var sources = new List<(int Group, int Row)>(); // each new group's rows: one row of a group, or -1 for all, reversed
        for (var g = header.Groups.Count - 1; g >= 0; g--)
        {
            var group = header.Groups[g];
            if (group.RowCells.Count > 0)
            {
                groups.Add(group with { RowCells = [.. group.RowCells.AsValueEnumerable().Reverse()] });
                sources.Add((g, -1));
            }
        }
        foreach (var staying in (ReadOnlySpan<bool>)[true, false])
        {
            for (var g = header.Groups.Count - 1; g >= 0; g--)
            {
                var group = header.Groups[g];
                if (group.RowCells.Count > 0 || stays[g] != staying)
                    continue;
                if (group.Rows == 0)
                {
                    groups.Add(group); // no row to split: kept as it is, its columns checked all the same
                    sources.Add((g, -1));
                    continue;
                }
                for (var r = (int)group.Rows - 1; r >= 0; r--)
                {
                    groups.Add(group with { Rows = 1 });
                    sources.Add((g, r));
                }
            }
        }
        var compressed = Compressed(from, header);
        var blocks = new List<byte[]>();
        var columns = new List<SaveColumnEntry>();
        var next = 0; // the file's next block, in the order it holds them
        for (var c = 0; c < header.Columns.Count; c++)
        {
            var column = header.Columns[c];
            var count = column.Targets.Count + column.Blocks.Count + column.Values.Count;
            if (column.Sparse || column.Rows == 0)
            {
                blocks.AddRange(compressed[next..(next + count)]); // in no group's order
                columns.Add(column);
            }
            else
            {
                var reversed = Rows(file, header, c, sources);
                var size = header.Components[column.Component].Size;
                columns.Add(column with { Blocks = Blocks(reversed, size, blocks) });
            }
            next += count;
        }
        blocks.AddRange(compressed[next..]); // the events', the tables' (decision 449), then the log's (decision 414), in no group's order
        Put(to, header with { Groups = groups, Columns = columns }, blocks);
    }

    // Each group whose rows stay in the table a load first puts them in: a load of the file asked, each group's first row's
    // type compared with a unit just spawned from its template, SimId aside, or for a plain entity, with its SimId alone.
    private static bool[] Stays(SaveFile file, string path, GameData data, Action<Sim> addSystems)
    {
        var header = file.Header;
        var stays = new bool[header.Groups.Count];
        var load = Sim.Load(path, data, SaveCheck.Strict, addSystems, threads: 1);
        if (load.Sim is not { } sim)
            throw new InvalidOperationException($"{path} can't be loaded: {load.Refusal}.");
        using (sim)
        {
            var world = sim.World;
            var simId = world.Id<SimId>();
            var units = new Dictionary<long, Entity>(); // looked up only (D2): by SimId
            using (var query = world.Query().With<SimId>(Access.Read, Source.Self).BuildTransient())
            {
                foreach (var chunk in query)
                {
                    var held = chunk.Field<SimId>(0);
                    for (var i = 0; i < held.Length; i++)
                        units.Add(held[i].Value, chunk.Entities[i]);
                }
            }
            var save = sim.DescribeSave();
            var prefabs = new Dictionary<string, Entity>(StringComparer.Ordinal); // looked up only (D2)
            foreach (var (entity, name) in save.Entities)
                prefabs[name.Whole(save.KeyTable)] = entity;
            var ids = Ids(file);
            var at = 0;
            for (var g = 0; g < stays.Length; g++)
            {
                var group = header.Groups[g];
                if (group.RowCells.Count > 0)
                    continue;
                var first = at;
                at += (int)group.Rows;
                if (group.Rows == 0)
                    continue;
                var type = world.TypeOf(units[ids[first]]);
                if (group.Kind != SaveGroupKind.Unit)
                {
                    stays[g] = type.Length == 1 && type[0].First == simId; // made, then given its SimId
                    continue;
                }
                var prefab = prefabs[header.Entities[(int)(-group.Template - 1)].Whole(header.Keys)];
                stays[g] = type.AsValueEnumerable()
                    .Where(t => t.First != simId)
                    .SequenceEqual(world.TypeOf(world.Spawn(prefab)));
            }
        }
        return stays;
    }

    // The SimId column, whole: each group of units' rows, group by group.
    private static long[] Ids(SaveFile file)
    {
        var name = SavedLayout.NameOf(typeof(SimId));
        foreach (var column in file.Header.Columns)
        {
            if (file.Header.Components[column.Component].Name != name)
                continue;
            var ids = new long[column.Rows];
            if (file.ReadRows(column.Blocks, MemoryMarshal.AsBytes(ids.AsSpan())) is { } refusal)
                throw new InvalidOperationException($"The SimId column can't be read: {refusal}.");
            return ids;
        }
        return [];
    }

    // Every block of the file, compressed, in the order it holds them.
    private static byte[][] Compressed(string path, SaveHeader header)
    {
        var all = new List<SaveBlockEntry>();
        foreach (var column in header.Columns)
        {
            all.AddRange(column.Targets);
            all.AddRange(column.Blocks);
            all.AddRange(column.Values);
        }
        foreach (var kind in header.Events)
            all.AddRange(kind.Blocks);
        foreach (var table in header.Tables)
            all.AddRange(table.Blocks);
        all.AddRange(header.Log.Stamps);
        foreach (var kind in header.Log.Kinds)
            all.AddRange(kind.Blocks);
        var bytes = File.ReadAllBytes(path);
        var start = bytes.Length - SaveFormat.HashSize - all.AsValueEnumerable().Sum(static b => b.Size);
        return [.. all.AsValueEnumerable().Select(b => bytes.AsSpan((int)(start + b.Offset), (int)b.Size).ToArray())];
    }

    // A column's rows in the new groups' order.
    private static byte[] Rows(SaveFile file, SaveHeader header, int place, List<(int Group, int Row)> sources)
    {
        var column = header.Columns[place];
        var size = header.Components[column.Component].Size;
        var rows = new byte[column.Rows * size];
        if (file.ReadRows(column.Blocks, rows) is { } refusal)
            throw new InvalidOperationException($"A column can't be read: {refusal}.");
        var start = new long[header.Groups.Count]; // each group's first row in the column, -1 for one not holding it
        var at = 0L;
        for (var g = 0; g < start.Length; g++)
        {
            var holds = header.Groups[g].Columns.AsValueEnumerable().Contains(place);
            start[g] = holds ? at : -1;
            at += holds ? header.Groups[g].Rows : 0;
        }
        var reversed = new byte[rows.Length];
        var into = 0;
        foreach (var (g, row) in sources)
        {
            if (start[g] < 0)
                continue;
            var count = header.Groups[g].Rows;
            for (var r = row < 0 ? count - 1 : row; r >= (row < 0 ? 0 : row); r--)
            {
                rows.AsSpan((int)((start[g] + r) * size), size).CopyTo(reversed.AsSpan(into));
                into += size;
            }
        }
        return reversed;
    }

    // The rows compressed as a capture does, in blocks of whole rows no larger than a block may be.
    private static SaveBlockEntry[] Blocks(byte[] rows, int size, List<byte[]> blocks)
    {
        var entries = new List<SaveBlockEntry>();
        var most = (int)(SaveBlock.MaxSize / size * size);
        for (var at = 0; at < rows.Length; at += most)
        {
            var raw = rows.AsSpan(at, Math.Min(most, rows.Length - at));
            var room = new byte[SaveBlock.CompressBound(raw.Length)];
            var written = (int)SaveBlock.Compress(raw, SaveFormat.ChunkWidth(size), room);
            blocks.Add(room.AsSpan(0, written).ToArray());
            entries.Add(new SaveBlockEntry(0, written, raw.Length));
        }
        return [.. entries];
    }

    // The file: its head with every block placed, the blocks, and its end hash.
    private static void Put(string path, SaveHeader header, List<byte[]> blocks)
    {
        var at = 0L;
        var next = 0;
        SaveBlockEntry[] Move(IReadOnlyList<SaveBlockEntry> list)
        {
            var moved = new SaveBlockEntry[list.Count];
            for (var i = 0; i < moved.Length; i++)
            {
                moved[i] = list[i] with { Offset = at, Size = blocks[next].Length };
                at += blocks[next++].Length;
            }
            return moved;
        }
        SaveColumnEntry[] columns =
        [
            .. header
                .Columns.AsValueEnumerable()
                .Select(c => c with { Targets = Move(c.Targets), Blocks = Move(c.Blocks), Values = Move(c.Values) }),
        ];
        SaveEventEntry[] events =
        [
            .. header.Events.AsValueEnumerable().Select(e => e with { Blocks = Move(e.Blocks) }),
        ];
        SaveTableEntry[] tables =
        [
            .. header.Tables.AsValueEnumerable().Select(t => t with { Blocks = Move(t.Blocks) }),
        ];
        var stamps = Move(header.Log.Stamps); // decision 414: the command log's blocks last, the stamps then each kind's
        SaveCommandKindEntry[] kinds =
        [
            .. header.Log.Kinds.AsValueEnumerable().Select(k => k with { Blocks = Move(k.Blocks) }),
        ];
        var log =
            header.Format < SaveFormat.FirstWithLog ? header.Log : header.Log with { Stamps = stamps, Kinds = kinds };
        var placed = header with { Columns = columns, Events = events, Tables = tables, Log = log };
        placed = placed with { FileLength = SaveFormat.Head(placed).Length + at + SaveFormat.HashSize };
        using var file = File.Create(path);
        var chain = new ChainHash();
        void Add(ReadOnlySpan<byte> bytes)
        {
            file.Write(bytes);
            chain.Add(bytes);
        }
        Add(SaveFormat.Head(placed));
        foreach (var block in blocks)
            Add(block);
        Span<byte> end = stackalloc byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        file.Write(end);
    }
}

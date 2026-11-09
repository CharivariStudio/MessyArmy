using System.Buffers.Binary;
using System.Globalization;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A save as text (decision 377), needing nothing but the file: on a save from any version, since the file
/// names its own fields. Each name reads whole, through the file's table of keys (decision 399).
/// </summary>
// D7: text for a person, by a tool, never the sim: every number in the invariant culture.
internal static class SaveDump
{
    /// <summary>Writes the save at <paramref name="path"/> to <paramref name="output"/>; a broken one writes what's before the break.</summary>
    /// <returns>Null, or why it can't be read, its end checksum compared first.</returns>
    public static SaveRefusal? Write(string path, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(output);
        var refusal = SaveFile.Open(path, out var opened);
        if (refusal is not null)
            return refusal;
        using var file = opened!; // !: no refusal, a file
        return file.VerifyChecksum() ?? new Printer(file, output).Print();
    }

    private sealed class Printer
    {
        private readonly SaveFile _file;
        private readonly TextWriter _out;
        private readonly SaveHeader _h;
        private readonly Dictionary<long, int> _gaugeOfCell = []; // looked up only (D2)
        private readonly List<int>[] _holding; // by column: the groups holding it, in order
        private readonly long[] _idAt; // by group: its first row in the SimId column
        private SaveCells? _ids; // the SimId column
        private SaveRefusal? _broken; // why a column's labels stopped

        public Printer(SaveFile file, TextWriter output)
        {
            _file = file;
            _out = output;
            _h = file.Header;
            var gauges = new Dictionary<string, int>(StringComparer.Ordinal); // looked up only (D2)
            for (var g = 0; g < _h.Gauges.Count; g++)
                gauges[$"gauge {Whole(_h.Gauges[g].Stat)}"] = g;
            for (var e = 0; e < _h.Entities.Count; e++)
            {
                if (gauges.TryGetValue(Whole(_h.Entities[e]), out var gauge))
                    _gaugeOfCell[-(e + 1L)] = gauge;
            }
            _holding = new List<int>[_h.Columns.Count];
            for (var c = 0; c < _holding.Length; c++)
                _holding[c] = [];
            for (var g = 0; g < _h.Groups.Count; g++)
            {
                foreach (var column in _h.Groups[g].Columns)
                    _holding[column].Add(g);
            }
            _idAt = new long[_h.Groups.Count];
            var next = 0L;
            for (var g = 0; g < _idAt.Length; g++)
            {
                _idAt[g] = next;
                next += _h.Groups[g].RowCells.Count > 0 ? 0 : _h.Groups[g].Rows;
            }
        }

        private string Whole(SavedText text) => text.Whole(_h.Keys);

        private void Line(FormattableString line) => _out.WriteLine(FormattableString.Invariant(line));

        public SaveRefusal? Print()
        {
            Stamp();
            Names();
            Lists();
            var refusal = FindIds();
            if (refusal is not null)
                return refusal;
            Groups();
            return Columns() ?? Events();
        }

        private void Stamp()
        {
            Line($"save format {_h.Format}");
            foreach (var build in _h.Builds)
                Line($"build {build.Assembly}@{build.Version}");
            Line($"content hash {_h.ContentHash:x16}");
            Line($"data version {_h.DataVersion}");
            Line($"mods {(_h.Mods.Count == 0 ? "none" : string.Join(", ", _h.Mods))}");
            Line($"compression {_h.Compression}");
            Line($"seed {_h.Seed}");
            Line($"tick {_h.Tick}");
            Line($"checksum {_h.ValuesChecksum:x16}");
            Line($"length {_h.FileLength}");
            Line($"dead references {_h.DeadCount}");
        }

        private void Names()
        {
            Line($"keys {_h.Keys.Count}");
            for (var line = 0; line < _h.Keys.Count; line++)
                Line($"  #{line} = {SavedKey.Whole(_h.Keys, line)}");
            Line($"names {_h.Entities.Count}");
            foreach (var name in _h.Entities)
                Line($"  {Whole(name)}");
            Line($"tags {_h.Tags.Count}");
            foreach (var tag in _h.Tags)
                Line($"  {tag}");
            Line($"relationships {_h.Relationships.Count}");
            foreach (var relationship in _h.Relationships)
                Line($"  {relationship}");
            Line($"gauges {_h.Gauges.Count}");
            foreach (var gauge in _h.Gauges)
            {
                Line($"  {Whole(gauge.Stat)}: {gauge.Zones.AsValueEnumerable().Select(Whole).JoinToString(", ")}");
            }
            Line($"effects {_h.Effects.Count}");
            foreach (var effect in _h.Effects)
                Line($"  {Whole(effect)}");
            foreach (var keys in _h.RefKeys)
            {
                Line($"keys of {keys.Target}: {keys.Keys.AsValueEnumerable().Select(Whole).JoinToString(", ")}");
            }
            Line($"invented {_h.Invented.Count}");
            foreach (var invented in _h.Invented)
                Line($"  {invented}");
        }

        private void Lists()
        {
            foreach (var layout in _h.Components)
                Layout("component", layout);
            foreach (var layout in _h.EventKinds)
                Layout("event kind", layout);
            Line($"streams {_h.Streams.Count}");
            foreach (var stream in _h.Streams)
                Line($"  {stream.System}: block {stream.Block}, word {stream.Word}");
            Line($"readers {_h.Readers.Count}");
            foreach (var reader in _h.Readers)
                Line($"  {reader.System} of {reader.Kind}: seen {reader.Seen}");
        }

        private void Layout(string what, SavedLayout layout)
        {
            Line(
                $"{what} {layout.Name} v{layout.Version}{(layout.Kind is { } kind ? $" {kind}" : "")}, {layout.Size} bytes"
            );
            foreach (var field in layout.Fields)
            {
                var target = field.Target is { } named ? $" of {named}" : "";
                Line($"  {field.Name}: {field.Kind}{target} at {field.Offset} for {field.Width}");
            }
        }

        // The SimId column, which says each row of a group with no row cells, read as they're asked for.
        private SaveRefusal? FindIds()
        {
            var name = SavedLayout.NameOf(typeof(SimId));
            var rows = 0L;
            foreach (var column in _h.Columns)
            {
                var layout = _h.Components[column.Component];
                if (layout.Name != name)
                    continue;
                if (_ids is not null || layout.Size != sizeof(long) || column.Sparse || column.Target != 0)
                    return SaveRefusal.HeaderCorrupt;
                _ids = new SaveCells(_file, column.Blocks);
                rows = column.Rows;
            }
            var needed = _h.Groups.AsValueEnumerable().Where(static g => g.RowCells.Count == 0).Sum(static g => g.Rows);
            return needed == rows ? null : SaveRefusal.HeaderCorrupt; // rows nothing can say
        }

        private void Groups()
        {
            Line($"groups {_h.Groups.Count}");
            foreach (var group in _h.Groups)
            {
                var template = group.Template == 0 ? "" : $" of {CellText(group.Template)}";
                Line($"  {group.Kind.ToString().ToLowerInvariant()}{template}: {group.Rows} rows");
                foreach (var tag in group.Tags)
                    Line($"    tag {_h.Tags[tag]}");
                foreach (var (relationship, target) in group.Relationships)
                    Line($"    {_h.Relationships[relationship]} of {CellText(target)}");
            }
        }

        private SaveRefusal? Columns()
        {
            for (var c = 0; c < _h.Columns.Count; c++)
            {
                var column = _h.Columns[c];
                var layout = _h.Components[column.Component];
                var target = column.Target == 0 ? "" : $" of {CellText(column.Target)}";
                Line($"column {layout.Name}{target}: {column.Rows} rows");
                var refusal = column.Sparse
                    ? Sparse(column, layout)
                    : Blocks(column.Blocks, layout, column.Target, RowsOf(c).GetEnumerator());
                if (refusal is not null)
                    return refusal;
            }
            return null;
        }

        private SaveRefusal? Sparse(SaveColumnEntry column, SavedLayout layout) =>
            Blocks(column.Values, layout, column.Target, HoldersOf(column).GetEnumerator());

        private IEnumerable<string> HoldersOf(SaveColumnEntry column)
        {
            var holders = new SaveCells(_file, column.Blocks);
            for (var row = 0L; row < column.Rows; row++)
            {
                if (!holders.TryNextHolder(out var holder))
                {
                    _broken = holders.Refusal;
                    yield break;
                }
                yield return CellText(holder);
            }
        }

        // Each row holding the column, in the column's order, by what says it: its group's row cells, or
        // its place in the SimId column.
        private IEnumerable<string> RowsOf(int column)
        {
            foreach (var g in _holding[column])
            {
                var cells = _h.Groups[g].RowCells;
                for (var r = 0; r < _h.Groups[g].Rows; r++)
                {
                    if (cells.Count > 0)
                    {
                        yield return CellText(cells[r]);
                        continue;
                    }
                    if (_ids?.TryGet(_idAt[g] + r, out var id) != true)
                    {
                        _broken = _ids?.Refusal;
                        yield break;
                    }
                    if (id <= 0) // a unit's, always above 0
                    {
                        _broken = SaveRefusal.BlockCorrupt;
                        yield break;
                    }
                    yield return CellText(id);
                }
            }
        }

        private SaveRefusal? Events()
        {
            foreach (var kind in _h.Events)
            {
                var layout = _h.EventKinds[kind.Kind];
                Line($"events {layout.Name}: {kind.Rows} rows, first {kind.First}, this tick's from {kind.ThisTick}");
                var refusal = Blocks(kind.Blocks, layout, 0, Numbers(kind.First, kind.Rows).GetEnumerator());
                if (refusal is not null)
                    return refusal;
            }
            return null;
        }

        private static IEnumerable<string> Numbers(long first, long count)
        {
            for (var i = 0L; i < count; i++)
                yield return (first + i).ToString(CultureInfo.InvariantCulture);
        }

        // A block at a time: a column can be far longer than an array holds.
        private SaveRefusal? Blocks(
            IReadOnlyList<SaveBlockEntry> blocks,
            SavedLayout layout,
            long target,
            IEnumerator<string> labels
        )
        {
            using (labels)
            {
                foreach (var block in blocks)
                {
                    if (_file.ReadBlock(block, out var rows) is { } refusal)
                        return refusal;
                    for (var at = 0; at < rows.Length && _broken is null && labels.MoveNext(); at += layout.Size)
                        Row(labels.Current, layout, rows.AsSpan(at, layout.Size), target);
                    if (_broken is not null)
                        return _broken;
                }
            }
            return null;
        }

        // As it comes, not built whole first: fields can overlap and all name one long name, so a row can read
        // longer than a string holds.
        private void Row(string label, SavedLayout layout, ReadOnlySpan<byte> row, long target)
        {
            _out.Write("  ");
            _out.Write(label);
            _out.Write(':');
            foreach (var field in layout.Fields)
            {
                _out.Write(' ');
                _out.Write(field.Text is { } holes ? Whole(holes) : field.Name);
                _out.Write('=');
                if (field.Kind == SavedKind.Bits)
                    WriteBits(field, row.Slice(field.Offset, field.Width));
                else
                    _out.Write(Value(layout, field, row, target));
            }
            _out.WriteLine();
        }

        private string Value(SavedLayout layout, SavedField field, ReadOnlySpan<byte> row, long target)
        {
            var at = row.Slice(field.Offset, field.Width);
            var culture = CultureInfo.InvariantCulture;
            return field.Kind switch
            {
                SavedKind.Bool => at[0] == 0 ? "false" : "true",
                SavedKind.I8 => ((sbyte)at[0]).ToString(culture),
                SavedKind.U8 => at[0].ToString(culture),
                SavedKind.I16 => BinaryPrimitives.ReadInt16LittleEndian(at).ToString(culture),
                SavedKind.U16 => BinaryPrimitives.ReadUInt16LittleEndian(at).ToString(culture),
                SavedKind.I32 => BinaryPrimitives.ReadInt32LittleEndian(at).ToString(culture),
                SavedKind.U32 => BinaryPrimitives.ReadUInt32LittleEndian(at).ToString(culture),
                SavedKind.I64 => BinaryPrimitives.ReadInt64LittleEndian(at).ToString(culture),
                SavedKind.U64 => BinaryPrimitives.ReadUInt64LittleEndian(at).ToString(culture),
                SavedKind.F32 => BinaryPrimitives.ReadSingleLittleEndian(at).ToString("R", culture), // D1: what a value holds, printed, nothing computed
                SavedKind.F64 => BinaryPrimitives.ReadDoubleLittleEndian(at).ToString("R", culture), // D1: as above
                SavedKind.Entity => CellText(BinaryPrimitives.ReadInt64LittleEndian(at)),
                SavedKind.Ref => RefText(field, BinaryPrimitives.ReadInt32LittleEndian(at)),
                SavedKind.Gauge => GaugeText(BinaryPrimitives.ReadInt32LittleEndian(at)),
                SavedKind.Zone => ZoneText(layout, row, target, BinaryPrimitives.ReadInt32LittleEndian(at)),
                _ => EffectText(BinaryPrimitives.ReadInt32LittleEndian(at)), // bits are written as they come
            };
        }

        // An entity's cell, as a person reads it (decisions 392 and 400).
        private string CellText(long cell)
        {
            if (cell == 0)
                return "none";
            if (cell > 0)
                return $"unit {cell.ToString(CultureInfo.InvariantCulture)}";
            var place = -cell - 1;
            if (place < _h.Entities.Count)
                return Whole(_h.Entities[(int)place]);
            if (place - _h.Entities.Count < _h.DeadCount)
                return $"dead {(place - _h.Entities.Count + 1).ToString(CultureInfo.InvariantCulture)}";
            _broken = SaveRefusal.BlockCorrupt; // past what the header says there is
            return "";
        }

        private static string Place(int place) => (place - 1).ToString(CultureInfo.InvariantCulture);

        private string RefText(SavedField field, int place)
        {
            if (place == 0)
                return "none";
            foreach (var keys in _h.RefKeys)
            {
                if (keys.Target == field.Target && place > 0 && place <= keys.Keys.Count)
                    return Whole(keys.Keys[place - 1]);
            }
            return $"#{Place(place)}";
        }

        private string GaugeText(int place) =>
            place == 0 ? "none"
            : place > 0 && place <= _h.Gauges.Count ? Whole(_h.Gauges[place - 1].Stat)
            : $"#{Place(place)}";

        private string EffectText(int place) =>
            place == 0 ? "none"
            : place > 0 && place <= _h.Effects.Count ? Whole(_h.Effects[place - 1])
            : $"#{Place(place)}";

        // A zone's gauge is its struct's own field, or else its pair's target (decision 398).
        private string ZoneText(SavedLayout layout, ReadOnlySpan<byte> row, long target, int place)
        {
            if (place == 0)
                return "none";
            var gauge = -1;
            foreach (var field in layout.Fields)
            {
                if (field.Kind == SavedKind.Gauge)
                    gauge = BinaryPrimitives.ReadInt32LittleEndian(row[field.Offset..]) - 1;
            }
            if (gauge < 0 && _gaugeOfCell.TryGetValue(target, out var paired))
                gauge = paired;
            return gauge >= 0 && gauge < _h.Gauges.Count && place > 0 && place <= _h.Gauges[gauge].Zones.Count
                ? Whole(_h.Gauges[gauge].Zones[place - 1])
                : $"#{Place(place)}";
        }

        // The names of the bits set, in order, as they come.
        private void WriteBits(SavedField field, ReadOnlySpan<byte> at)
        {
            var bits = field.Bits ?? [];
            var first = true;
            _out.Write('[');
            for (var bit = 0L; bit < at.Length * 8L; bit++)
            {
                if ((at[(int)(bit / 8)] & (1 << (int)(bit % 8))) == 0)
                    continue;
                if (!first)
                    _out.Write(", ");
                first = false;
                _out.Write(bit < bits.Count ? Whole(bits[(int)bit]) : $"#{bit.ToString(CultureInfo.InvariantCulture)}");
            }
            _out.Write(']');
        }
    }
}

/// <summary>The commands that read a save, needing nothing but the file (decisions 377 and 383).</summary>
public static class SaveCommand
{
    /// <summary>The command, as a usage line shows it.</summary>
    public const string Command = "save info <file> | save dump <file>";

    private const string Usage = "usage: " + Command;

    /// <summary>Runs <c>save info</c> or <c>save dump</c> with <paramref name="args"/>, the words after <c>save</c>.</summary>
    /// <returns>The exit code: 0 when the save was read.</returns>
    public static int Run(IReadOnlyList<string> args, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        switch (args)
        {
            case ["info", var file]:
                return Info(file, output);
            case ["dump", var file]:
                if (SaveDump.Write(file, output) is { } refusal)
                {
                    output.WriteLine($"Refused: {refusal}");
                    return 1;
                }
                return 0;
            default:
                output.WriteLine(Usage);
                return 1;
        }
    }

    private static int Info(string file, TextWriter output)
    {
        var info = SaveInfo.Read(file);
        if (info.Refusal is { } refusal)
        {
            output.WriteLine($"Refused: {refusal}");
            return 1;
        }
        foreach (var build in info.Builds)
            output.WriteLine($"build {build.Assembly}@{build.Version}");
        output.WriteLine(FormattableString.Invariant($"content hash {info.ContentHash:x16}"));
        output.WriteLine(FormattableString.Invariant($"data version {info.DataVersion}"));
        output.WriteLine($"mods {(info.Mods.Count == 0 ? "none" : string.Join(", ", info.Mods))}");
        output.WriteLine(FormattableString.Invariant($"seed {info.Seed}"));
        output.WriteLine(FormattableString.Invariant($"tick {info.Tick}"));
        output.WriteLine(FormattableString.Invariant($"checksum {info.Checksum:x16}"));
        output.WriteLine(FormattableString.Invariant($"length {info.Length}"));
        return 0;
    }
}

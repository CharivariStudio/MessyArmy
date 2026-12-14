using System.Buffers.Binary;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>A save's command log, read (decision 414, #304).</summary>
internal sealed partial class SaveLoader
{
    /// <summary>
    /// Reads the file's command log (decision 414, #304) as this build lays out each kind and this data numbers its
    /// entries, a kind by its name: one this build notes no field list for refuses the save
    /// (<see cref="SaveRefusal.UnknownCommand"/>). A matching load matches each kind's fields by name and its <c>Ref</c>s
    /// by key, as it does a table's (decision 449), a key gone refusing the save but on a <c>SaveCheck.Dev</c> load,
    /// which makes it none. A file of format 5 or before holds none: its history starts at its tick, its start unknown.
    /// What the stamps say is checked against the header: a forged file is refused. Null, or why not; what it read in
    /// <see cref="Log"/>.
    /// </summary>
    public SaveRefusal? ReadLog()
    {
        Log = new LoadedLog(_header.Tick, [], [], 0, []);
        if (_header.Format < SaveFormat.FirstWithLog)
            return null;
        var entry = _header.Log;
        var kinds = new (SavedLayout, byte[])[entry.Kinds.Count];
        for (var k = 0; k < kinds.Length; k++)
        {
            if (Kind(entry.Kinds[k], out kinds[k]) is { } refusal)
                return refusal;
        }
        if (entry.Commands * LoggedCommand.Size > Array.MaxLength)
            return SaveRefusal.TooLarge; // more than an array holds, whatever the machine
        var raw = new byte[entry.Commands * LoggedCommand.Size];
        if (_file.ReadRows(entry.Stamps, raw) is { } unread)
            return unread;
        var commands = new LoggedCommand[entry.Commands];
        for (var c = 0; c < commands.Length; c++)
            commands[c] = CommandQueue.Stamp(raw.AsSpan(c * LoggedCommand.Size, LoggedCommand.Size));
        if (!Ordered(commands, entry))
            return SaveRefusal.BlockCorrupt;
        Log = new LoadedLog(entry.From, entry.Start, commands, (int)entry.Pending, kinds);
        return null;
    }

    /// <summary>The command log <see cref="ReadLog"/> read; none before it reads.</summary>
    public LoadedLog Log { get; private set; } = new(0, [], [], 0, []);

    // A kind's rows, read and written as this build's: null, or why not.
    private SaveRefusal? Kind(SaveCommandKindEntry entry, out (SavedLayout Layout, byte[] Rows) kind)
    {
        kind = default;
        var file = entry.Layout;
        if (_world.SavedCommandNamed(file.Name) is not { } here)
            return Refused(SaveRefusal.UnknownCommand, new SaveRefusalDetail(file.Name));
        RowMap? map = null;
        if (Matching)
        {
            if (Changed(file, here) is { } changed)
                return changed;
            map = MapOf(file, here);
            if (_twice)
                return SaveRefusal.HeaderCorrupt;
        }
        else if (!Alike(file, here))
        {
            return SaveRefusal.HeaderCorrupt;
        }
        if (entry.Rows * Math.Max(file.Size, here.Size) > Array.MaxLength)
            return SaveRefusal.TooLarge;
        var raw = new byte[entry.Rows * file.Size];
        if (_file.ReadRows(entry.Blocks, raw) is { } unread)
            return unread;
        var rows = map is null ? raw : new byte[entry.Rows * here.Size];
        if ((map is null ? RefsInRange(file, raw) : Commands(map, file, raw, rows, entry.Rows)) is { } refusal)
            return refusal;
        kind = (here, rows);
        return null;
    }

    // A load of the same: each Ref of a command none, or a place the file's keys have; else the file is forged. A command
    // may name none, as a player's may: its handler rejects it, and the log keeps it as it ran.
    private SaveRefusal? RefsInRange(SavedLayout layout, byte[] rows)
    {
        foreach (var field in layout.Fields)
        {
            if (field.Kind != SavedKind.Ref)
                continue;
            var keys =
                _header.RefKeys.AsValueEnumerable().FirstOrDefault(k => k.Target == field.Target)?.Keys.Count ?? 0;
            for (var at = field.Offset; at < rows.Length; at += layout.Size)
            {
                var place = BinaryPrimitives.ReadInt32LittleEndian(rows.AsSpan(at));
                if (place < 0 || place > keys)
                    return SaveRefusal.BlockCorrupt;
            }
        }
        return null;
    }

    // A matching load's: each of the file's commands written as this build's, field by field (decision 376), a Ref by its
    // key, none staying none. A key gone refuses the save but on a Dev load, which makes it none, noted with how many
    // commands, as a table's rows are (decision 449).
    private SaveRefusal? Commands(RowMap map, SavedLayout file, byte[] from, byte[] to, long count)
    {
        var gone = new Dictionary<(int Field, int Value), long>(); // looked up only (D2): commands by the field and place gone
        for (var row = 0L; row < count; row++)
        {
            var source = from.AsSpan((int)(row * file.Size), file.Size);
            var target = to.AsSpan((int)(row * map.BuildSize), map.BuildSize);
            foreach (var (at, into, width) in map.Copies)
                source.Slice(at, width).CopyTo(target.Slice(into, width));
            for (var p = 0; p < map.Positions.Length; p++)
            {
                var position = map.Positions[p];
                var value = BinaryPrimitives.ReadInt32LittleEndian(source[position.From..]);
                if (Mapped(position, value, source, -1, out var mapped) is { } refusal)
                    return refusal;
                if (value != 0 && mapped == 0)
                    gone[(p, value)] = gone.GetValueOrDefault((p, value)) + 1;
                BinaryPrimitives.WriteInt32LittleEndian(target[position.To..], mapped);
            }
        }
        foreach (var name in map.DroppedFields)
            Note(LoadChange.Dropped, LoadItem.Field, name, file.Name, count);
        // D5: by field, then by the file's place, whatever order the commands met them in.
        foreach (var ((field, value), commands) in gone.AsValueEnumerable().OrderBy(static g => g.Key))
        {
            var (_, key, _) = GoneName(map.Positions[field], value, [], -1);
            if (!DropsTemplates)
                return Refused(SaveRefusal.KeyRemoved, new SaveRefusalDetail(key, file.Name));
            Note(LoadChange.Dropped, LoadItem.CommandRows, key, file.Name, commands);
        }
        return null;
    }

    // Whether the stamps are what the header says: each of a kind it lists, each player's sequence number one it took and
    // above its last, in (tick, player, sequence) order, those that ran between its history's start and its tick, then
    // those waiting, for the tick after it, each kind's count its own.
    private bool Ordered(LoggedCommand[] commands, SaveLogEntry entry)
    {
        var next = new Dictionary<int, long>(); // looked up only (D2): each player's next sequence number
        foreach (var (player, sequence) in _header.Sequences)
            next[player] = sequence;
        // Each send takes its player's next number, so a player's numbers rise along the log: none twice, (player,
        // sequence) one command's, as a presenter pairs a rejection with its order.
        var last = new Dictionary<int, long>(); // looked up only (D2)
        var counts = new long[entry.Kinds.Count];
        var ran = commands.Length - entry.Pending;
        for (var c = 0; c < commands.Length; c++)
        {
            var command = commands[c];
            if (
                command.Kind < 0
                || command.Kind >= counts.Length
                || !next.TryGetValue(command.Player, out var taken)
                || command.Sequence < 1
                || command.Sequence >= taken
                || (last.TryGetValue(command.Player, out var before) && command.Sequence <= before)
            )
            {
                return false;
            }
            var tick =
                c < ran ? command.Tick > entry.From && command.Tick <= _header.Tick : command.Tick == _header.Tick + 1;
            if (!tick || (c > 0 && !After(command, commands[c - 1])))
                return false;
            last[command.Player] = command.Sequence;
            counts[command.Kind]++;
        }
        if (ran > 0 && (commands[0].Tick != entry.FirstTick || commands[ran - 1].Tick != entry.LastTick))
            return false;
        for (var k = 0; k < counts.Length; k++)
        {
            if (counts[k] != entry.Kinds[k].Rows)
                return false;
        }
        return true;
    }

    // Whether `command` comes after `before` in (tick, player, sequence) order.
    private static bool After(in LoggedCommand command, in LoggedCommand before) =>
        command.Tick != before.Tick ? command.Tick > before.Tick
        : command.Player != before.Player ? command.Player > before.Player
        : command.Sequence > before.Sequence;
}

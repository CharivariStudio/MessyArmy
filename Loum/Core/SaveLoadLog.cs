using System.Buffers.Binary;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>A save's command log, read (decision 414, #304).</summary>
internal sealed partial class SaveLoader
{
    /// <summary>
    /// Reads the file's command log (decision 414, #304) as this build lays out each kind and this data numbers its
    /// entries, a kind by its name, what the stamps say checked against the header (a forged file is refused). A load of
    /// the same reads all of it, keeping the history: a kind this build notes no field list for refuses the save
    /// (<see cref="SaveRefusal.UnknownCommand"/>), as no build of the same writes one. A matching load starts the history
    /// again at its tick (decision 414's amendment), so it reads no command that ran, only those waiting: each kind's
    /// fields by name and its <c>Ref</c>s by key, as it does a table's (decision 449), a key gone refusing the save but on
    /// a <c>SaveCheck.Dev</c> load, which makes it none; a kind this build has no field list for has its waiting commands
    /// dropped, noted (<see cref="LoadItem.Command"/>). A file of format 5 or before holds none: its history starts at
    /// its tick, its start unknown. Null, or why not; what it read in <see cref="Log"/>.
    /// </summary>
    public SaveRefusal? ReadLog()
    {
        Log = new LoadedLog(_header.Tick, [], [], 0, []);
        if (_header.Format < SaveFormat.FirstWithLog)
            return null;
        var entry = _header.Log;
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
        return Matching ? Waiting(entry, commands) : Whole(entry, commands);
    }

    /// <summary>
    /// Whether a system of the sim handles the command kind of a name, the systems made: a matching load drops a waiting
    /// command of one none handles, before reading it (decision 414's amendment). Null for every kind handled.
    /// </summary>
    // S1: no sim state: the load's own question, asked of the queue while it reads.
    public Func<string, bool>? Handles { get; init; }

    /// <summary>The command log <see cref="ReadLog"/> read; none before it reads.</summary>
    public LoadedLog Log { get; private set; } = new(0, [], [], 0, []);

    // A load of the same: the whole log, its history kept.
    private SaveRefusal? Whole(SaveLogEntry entry, LoggedCommand[] commands)
    {
        var kinds = new (SavedLayout, byte[])[entry.Kinds.Count];
        for (var k = 0; k < kinds.Length; k++)
        {
            if (_world.SavedCommandNamed(entry.Kinds[k].Layout.Name) is null)
                return Refused(SaveRefusal.UnknownCommand, new SaveRefusalDetail(entry.Kinds[k].Layout.Name));
            if (Kind(entry.Kinds[k], 0, out kinds[k]) is { } refusal)
                return refusal;
        }
        Log = new LoadedLog(entry.From, entry.Start, commands, (int)entry.Pending, kinds);
        return null;
    }

    // A matching load's (decision 414's amendment): the history starts again at the save's tick, its start unknown, and
    // only the commands waiting are read, a kind this build has no field list for dropped with them, noted.
    private SaveRefusal? Waiting(SaveLogEntry entry, LoggedCommand[] commands)
    {
        var ran = commands.Length - (int)entry.Pending;
        var ranOf = new long[entry.Kinds.Count]; // each kind's rows that ran: its first ones, read past
        var waitingOf = new long[entry.Kinds.Count];
        for (var c = 0; c < commands.Length; c++)
        {
            if (c < ran)
                ranOf[commands[c].Kind]++;
            else
                waitingOf[commands[c].Kind]++;
        }
        var kept = new List<(SavedLayout, byte[])>();
        var keptAt = new int[entry.Kinds.Count]; // each kind's place among those kept, -1 for one dropped or not waiting
        keptAt.AsSpan().Fill(-1);
        for (var k = 0; k < keptAt.Length; k++)
        {
            if (waitingOf[k] == 0)
                continue;
            var name = entry.Kinds[k].Layout.Name;
            if (_world.SavedCommandNamed(name) is null || Handles?.Invoke(name) == false)
            {
                Note(LoadChange.Dropped, LoadItem.Command, name, null, waitingOf[k]);
                continue;
            }
            if (Kind(entry.Kinds[k], ranOf[k], out var kind) is { } refusal)
                return refusal;
            keptAt[k] = kept.Count;
            kept.Add(kind);
        }
        var waiting = new List<LoggedCommand>();
        for (var c = ran; c < commands.Length; c++)
        {
            if (keptAt[commands[c].Kind] >= 0)
                waiting.Add(commands[c] with { Kind = keptAt[commands[c].Kind] });
        }
        Log = new LoadedLog(_header.Tick, [], [.. waiting], waiting.Count, [.. kept]);
        return null;
    }

    // A kind's rows past its first `skip`, read and written as this build's: null, or why not.
    private SaveRefusal? Kind(SaveCommandKindEntry entry, long skip, out (SavedLayout Layout, byte[] Rows) kind)
    {
        kind = default;
        var file = entry.Layout;
        var here = _world.SavedCommandNamed(file.Name)!; // !: the callers refused or dropped a kind with none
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
        var all = new byte[entry.Rows * file.Size];
        if (_file.ReadRows(entry.Blocks, all) is { } unread)
            return unread;
        if (map is null)
        {
            // Laid out as this build's, positions where they were: the rows as read, past `skip`, copied only then.
            var read = skip == 0 ? all : all[(int)(skip * file.Size)..];
            if (RefsInRange(file, read) is { } outOfRange)
                return outOfRange;
            kind = (here, read);
            return null;
        }
        var count = entry.Rows - skip;
        var rows = new byte[count * here.Size];
        if (Commands(map, file, all.AsSpan((int)(skip * file.Size)), rows, count) is { } refusal)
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
    private SaveRefusal? Commands(RowMap map, SavedLayout file, ReadOnlySpan<byte> from, byte[] to, long count)
    {
        var gone = new Dictionary<(int Field, int Value), long>(); // looked up only (D2): commands by the field and place gone
        for (var row = 0L; row < count; row++)
        {
            var source = from.Slice((int)(row * file.Size), file.Size);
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

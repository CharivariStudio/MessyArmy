using System.Buffers.Binary;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// What a capture writes of the command log (decision 414, #304), its blocks not written yet: the start, every command
/// that ran, then those waiting, each a stamp and a row of its kind.
/// </summary>
internal sealed record SaveLogDraft(
    long From,
    IReadOnlyList<SaveStartEntry> Start,
    long Commands,
    long Pending,
    long FirstTick,
    long LastTick,
    IReadOnlyList<SaveRawBlock> Stamps,
    (SavedLayout Layout, long Rows, IReadOnlyList<SaveRawBlock> Blocks)[] Kinds
);

/// <summary>
/// A save's command log as a load read it (decision 414, #304), before the game's handlers take it back: each stamp,
/// its kind a place among <see cref="Kinds"/>, and each kind's rows in this build's layout, those of the commands that
/// ran first, then those waiting.
/// </summary>
/// <param name="From">The tick its history starts after.</param>
/// <param name="Start">What the sim was made from, by keys.</param>
/// <param name="Commands">Every stamp, those that ran then those waiting.</param>
/// <param name="Pending">How many of them, the last, wait for the tick after the save's.</param>
/// <param name="Kinds">Each kind, by this build's field list, and its rows.</param>
internal sealed record LoadedLog(
    long From,
    IReadOnlyList<SaveStartEntry> Start,
    LoggedCommand[] Commands,
    int Pending,
    (SavedLayout Layout, byte[] Rows)[] Kinds
);

internal sealed partial class CommandQueue
{
    /// <summary>
    /// Writes the log into <paramref name="sink"/> (decision 414, #304), on the sim's thread between two ticks, the sim
    /// at <paramref name="tick"/>: every command that ran, then those waiting, stamped for the next tick, in (player,
    /// sequence) order, each kind it names by name. After every block the checksum covers: it covers none of these.
    /// </summary>
    /// <exception cref="InvalidOperationException">A kind it names has no field list: its assembly's components aren't the game's.</exception>
    public SaveLogDraft EmitLog(ISaveSink sink, long tick)
    {
        using (Profile.Zone())
        {
            var waiting = Waiting();
            var kinds = Log.Kinds;
            var rows = new long[kinds.Count]; // each kind's rows: those that ran, then those waiting
            foreach (var kind in kinds)
                rows[kind.Place] = kind.Count;
            foreach (var (_, _, kind, _) in waiting)
                rows[kind.Log.Place]++;
            // D5: a name is one kind's, so this order breaks every tie.
            var named = kinds
                .AsValueEnumerable()
                .Where(kind => rows[kind.Place] > 0)
                .OrderBy(static kind => kind.Name, StringComparer.Ordinal)
                .ToArray();
            var fileOf = new int[kinds.Count];
            for (var i = 0; i < named.Length; i++)
            {
                if (named[i].Layout is null)
                {
                    throw new InvalidOperationException(
                        $"The command log holds a command of {named[i].Name}, which has no field list for a save: it's noted by the LoumComponents.Register of the assembly whose system handles it, so register that assembly's components with the game's (GameDefinition.Combine)."
                    );
                }
                fileOf[named[i].Place] = i;
            }

            var commands = Log.Commands;
            var total = commands.Length + waiting.Length;
            var stamps = sink.BeginColumn((long)total * LoggedCommand.Size, LoggedCommand.Size);
            var piece = new byte[Math.Min(Math.Max(total, 1), 4096) * LoggedCommand.Size];
            var at = 0;
            foreach (var command in commands)
                at = Stamp(sink, piece, at, command with { Kind = fileOf[command.Kind] });
            foreach (var (player, sequence, kind, _) in waiting)
                at = Stamp(sink, piece, at, new LoggedCommand(tick + 1, sequence, player, fileOf[kind.Log.Place]));
            sink.Write(piece.AsSpan(0, at));

            var written = new (SavedLayout, long, IReadOnlyList<SaveRawBlock>)[named.Length];
            for (var i = 0; i < named.Length; i++)
            {
                var kind = named[i];
                var blocks = sink.BeginColumn(rows[kind.Place] * kind.Size, kind.Size);
                sink.Write(kind.Rows);
                var row = new byte[kind.Size];
                foreach (var (_, _, held, index) in waiting)
                {
                    if (held.Log != kind)
                        continue;
                    held.Write(index, row);
                    sink.Write(row);
                }
                written[i] = (kind.Layout!, rows[kind.Place], blocks); // !: refused above when null
            }
            return new SaveLogDraft(
                Log.From,
                Log.Start,
                total,
                waiting.Length,
                commands.IsEmpty ? 0 : commands[0].Tick,
                commands.IsEmpty ? 0 : commands[^1].Tick,
                stamps,
                written
            );
        }
    }

    // A stamp into `piece` at `at`, little-endian (decision 377), the piece handed to the sink when full: where the next goes.
    private static int Stamp(ISaveSink sink, byte[] piece, int at, in LoggedCommand command)
    {
        if (at == piece.Length)
        {
            sink.Write(piece);
            at = 0;
        }
        var row = piece.AsSpan(at, LoggedCommand.Size);
        BinaryPrimitives.WriteInt64LittleEndian(row, command.Tick);
        BinaryPrimitives.WriteInt64LittleEndian(row[sizeof(long)..], command.Sequence);
        BinaryPrimitives.WriteInt32LittleEndian(row[(2 * sizeof(long))..], command.Player);
        BinaryPrimitives.WriteInt32LittleEndian(row[((2 * sizeof(long)) + sizeof(int))..], command.Kind);
        return at + LoggedCommand.Size;
    }

    /// <summary>A stamp a save wrote, from its <see cref="LoggedCommand.Size"/> bytes.</summary>
    public static LoggedCommand Stamp(ReadOnlySpan<byte> row) =>
        new(
            BinaryPrimitives.ReadInt64LittleEndian(row),
            BinaryPrimitives.ReadInt64LittleEndian(row[sizeof(long)..]),
            BinaryPrimitives.ReadInt32LittleEndian(row[(2 * sizeof(long))..]),
            BinaryPrimitives.ReadInt32LittleEndian(row[((2 * sizeof(long)) + sizeof(int))..])
        );

    /// <summary>
    /// Gives back the log a load read (decision 414, #304), on a sim given its systems, after
    /// <see cref="Restore(IReadOnlyList{SaveSequenceEntry})"/>: its commands that ran join the log, from where its history
    /// started, and those waiting wait again, stamped as they were, for the tick after the save's. Null, or the name of a
    /// kind no system handles, which refuses a load of the same; a matching load read none such (decision 414's
    /// amendment), what waited of one dropped as it read it.
    /// </summary>
    public string? RestoreLog(LoadedLog loaded)
    {
        var handlers = new ICommandKind[loaded.Kinds.Length];
        for (var k = 0; k < handlers.Length; k++)
        {
            if (Named(loaded.Kinds[k].Layout.Name) is not { } handler)
                return loaded.Kinds[k].Layout.Name;
            handlers[k] = handler;
        }
        Log.From = loaded.From;
        Log.Start = loaded.Start;
        var ran = loaded.Commands.Length - loaded.Pending;
        var ranOf = new int[handlers.Length]; // each kind's rows that ran: its first ones
        for (var c = 0; c < ran; c++)
        {
            var command = loaded.Commands[c];
            ranOf[command.Kind]++;
            Log.Add(command with { Kind = handlers[command.Kind].Log.Place });
        }
        for (var k = 0; k < handlers.Length; k++)
            handlers[k].Log.Add(loaded.Kinds[k].Rows.AsSpan(0, ranOf[k] * loaded.Kinds[k].Layout.Size));
        var next = ranOf; // from here, each kind's next row: its waiting ones
        for (var c = ran; c < loaded.Commands.Length; c++)
        {
            var command = loaded.Commands[c];
            var (layout, rowsOf) = loaded.Kinds[command.Kind];
            Wait(
                command.Player,
                command.Sequence,
                handlers[command.Kind],
                handlers[command.Kind].Add(rowsOf.AsSpan(next[command.Kind]++ * layout.Size, layout.Size))
            ); // stamped as it was: its sequence number was taken, as the save's next ones say
        }
        return null;
    }
}

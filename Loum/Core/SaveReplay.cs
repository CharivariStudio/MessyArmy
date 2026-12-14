using System.Globalization;
using Loum.Authoring;

namespace Loum.Core;

/// <summary>
/// What a replay of a save gave (decision 414, #304): the save's game played again from its seed, its start and its
/// command log, on the same build and data, and its end compared with the save's checksum. A refusal, or how far it went
/// and whether it ends where the save does; never both.
/// </summary>
public sealed class SimReplay
{
    /// <summary>A replay refused for <paramref name="refusal"/>, about <paramref name="subject"/>.</summary>
    internal SimReplay(SaveRefusal refusal, string? subject = null)
    {
        Refusal = refusal;
        Subject = subject;
    }

    /// <summary>A replay that reached <paramref name="tick"/> on <paramref name="checksum"/>, the save's <paramref name="saved"/>, or parted from its log at <paramref name="parted"/>.</summary>
    internal SimReplay(long tick, ulong checksum, ulong saved, long commands, long? parted)
    {
        Tick = tick;
        Checksum = checksum;
        Saved = saved;
        Commands = commands;
        PartedAt = parted;
    }

    /// <summary>
    /// Why it couldn't replay, null when it did: the file's own refusals, <see cref="SaveRefusal.OtherBuild"/> or
    /// <see cref="SaveRefusal.OtherData"/> when it was played on another (a replay reproduces on the same alone),
    /// <see cref="SaveRefusal.NoHistory"/> when its log doesn't go back to tick 0, <see cref="SaveRefusal.UnknownCommand"/>
    /// for a kind no system of this build handles, and a broken log's.
    /// </summary>
    public SaveRefusal? Refusal { get; }

    /// <summary>What a refusal is about, as text: which assembly's version or which content hash differs, the tick the history starts at, the command kind, the map; null otherwise.</summary>
    public string? Subject { get; }

    /// <summary>True when the replay reached the save's tick on the save's checksum.</summary>
    public bool Matches => Refusal is null && PartedAt is null && Checksum == Saved;

    /// <summary>The tick it reached: the save's, or the one before the tick it parted from the log on.</summary>
    public long Tick { get; }

    /// <summary>The replayed sim's checksum at <see cref="Tick"/>.</summary>
    public ulong Checksum { get; }

    /// <summary>The save's checksum, at its tick.</summary>
    public ulong Saved { get; }

    /// <summary>How many of the log's commands it sent, those waiting at the save among them.</summary>
    public long Commands { get; }

    /// <summary>
    /// The tick a command of the log couldn't be sent for as it was: the replayed sim stamped it with another sequence
    /// number, so the log doesn't hold what the sim was sent. Null when every command was sent as logged.
    /// </summary>
    public long? PartedAt { get; }

    /// <summary>
    /// When it ends on another checksum, where the replayed sim's map route tables part from the save's (decision 428):
    /// the first map and kind whose hashes differ, both said, as a search other than the save's gives; null when they
    /// don't, and when it matches.
    /// </summary>
    public string? Maps { get; init; }
}

public sealed partial class Sim
{
    /// <summary>
    /// Replays the save at <paramref name="path"/> (decision 414, #304): a new sim made from its seed and the start it
    /// records, given its systems by <paramref name="addSystems"/>, as a new game does, each command of its log sent for
    /// its tick, by its player, in the order the log holds them, those waiting at the save sent after its last tick; then
    /// its checksum compared with the save's. It's refused when the build or the data aren't the save's, which a replay
    /// reproduces on alone, and when its log doesn't go back to tick 0. It blocks, on this thread, and disposes its sim.
    /// </summary>
    /// <param name="path">The save's file.</param>
    /// <param name="data">The checked data the save was played on.</param>
    /// <param name="addSystems">Adds the game's systems, as a new game does.</param>
    /// <param name="threads">Threads Loum's passes split over, 0 for the default: the result is the same whatever.</param>
    /// <param name="rowsPerWorker">The fewest rows a worker gets, 1 or more.</param>
    /// <param name="pathWorkers">Path workers, 0 to <see cref="MostPathWorkers"/>.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A count is out of range.</exception>
    /// <remarks>What building a sim of <paramref name="data"/> or <paramref name="addSystems"/> throws comes out of here, as it does from a new game.</remarks>
    public static SimReplay Replay(
        string path,
        GameData data,
        Action<Sim> addSystems,
        int threads,
        int rowsPerWorker,
        int pathWorkers
    )
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(addSystems);
        ArgumentOutOfRangeException.ThrowIfNegative(threads);
        ArgumentOutOfRangeException.ThrowIfLessThan(rowsPerWorker, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(pathWorkers);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pathWorkers, MostPathWorkers);
        if (SaveFile.Open(path, out var opened) is { } unopened)
            return new SimReplay(unopened);
        using var file = opened!; // !: no refusal, a file
        var header = file.Header;
        if ((file.VerifyChecksum() ?? SaveFile.Fits(header, SaveFile.MachineMemory)) is { } broken)
            return new SimReplay(broken);
        if (OtherBuildOrData(header, data) is { } other)
            return other;
        if (header.Format < SaveFormat.FirstWithLog || header.Log.From > 0)
        {
            var from = header.Format < SaveFormat.FirstWithLog ? header.Tick : header.Log.From;
            return new SimReplay(SaveRefusal.NoHistory, from.ToString(CultureInfo.InvariantCulture)); // D7: once, invariant
        }
        if (SimStart.Of(data, header.Log.Start) is not { } start)
            return new SimReplay(SaveRefusal.OtherData, "start");
        using var sim = new Sim(header.Seed, data, start, threads, rowsPerWorker, pathWorkers);
        addSystems(sim);
        if (sim.Tick != 0)
        {
            throw new InvalidOperationException(
                "AddSystems stepped the sim it was handed: it adds the game's systems only."
            );
        }
        return sim.Replay(file);
    }

    // Decision 376: a replay reproduces on the same build and data alone, said with which part differs. D7: a refusal's
    // text, written once, invariant, never on a tick.
    private static SimReplay? OtherBuildOrData(SaveHeader header, GameData data)
    {
        var builds = SimContent.BuildsOf(data);
        if (!header.Builds.AsValueEnumerable().SequenceEqual(builds))
        {
            var saved = header
                .Builds.AsValueEnumerable()
                .Select(static b => $"{b.Assembly}@{b.Version}")
                .JoinToString(", ");
            var built = builds.AsValueEnumerable().Select(static b => $"{b.Assembly}@{b.Version}").JoinToString(", ");
            return new SimReplay(SaveRefusal.OtherBuild, $"saved by {saved}; this build is {built}");
        }
        var hash = SimContent.ContentHashOf(data);
        return header.ContentHash == hash
            ? null
            : new SimReplay(
                SaveRefusal.OtherData,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"saved on content {header.ContentHash:x16}; this data is {hash:x16}"
                )
            );
    }

    // The replay itself, on this sim just made and given its systems.
    private SimReplay Replay(SaveFile file)
    {
        var header = file.Header;
        var loader = new SaveLoader(
            file,
            _world,
            _content,
            _events,
            _streams,
            DescribeSave(),
            _simState.Entity,
            SaveFile.MachineMemory
        );
        if (loader.ReadLog() is { } unread)
            return new SimReplay(unread, loader.Subject ?? loader.Detail?.Subject);
        var log = loader.Log;
        var kinds = new ICommandKind[log.Kinds.Length];
        for (var k = 0; k < kinds.Length; k++)
        {
            if (_commands.Named(log.Kinds[k].Layout.Name) is not { } kind)
                return new SimReplay(SaveRefusal.UnknownCommand, log.Kinds[k].Layout.Name);
            kinds[k] = kind;
        }
        var next = new int[kinds.Length]; // each kind's next row
        var sent = 0;
        for (var tick = 0L; ; tick++)
        {
            // What the log holds for the next tick, sent between this tick and it: those waiting at the save, after its last.
            while (sent < log.Commands.Length && log.Commands[sent].Tick == tick + 1)
            {
                var command = log.Commands[sent];
                var (layout, rows) = log.Kinds[command.Kind];
                var row = rows.AsSpan(next[command.Kind]++ * layout.Size, layout.Size);
                if (Send(command.Player, kinds[command.Kind], row, command.Sequence).Sequence != command.Sequence)
                    return new SimReplay(tick, Checksum(), header.ValuesChecksum, sent, tick + 1);
                sent++;
            }
            if (tick == header.Tick)
                break;
            Step();
        }
        var checksum = Checksum();
        // Decision 428: the checksum covers the maps' route tables; when they differ, say so, another search's say.
        return new SimReplay(header.Tick, checksum, header.ValuesChecksum, sent, null)
        {
            Maps = checksum == header.ValuesChecksum ? null : MapTablesDiffering(header.MapTables),
        };
    }

    // A logged command sent as Send<T> sends one: stamped for the next tick with the sequence number it ran with, its
    // player's next unless a relay gave one past it after a command it kept was lost (#384), the numbers skipped again.
    private CommandStamp Send(int player, ICommandKind kind, ReadOnlySpan<byte> row, long sequence)
    {
        Claim();
        try
        {
            return _commands.Send(_simState.Read().Tick + 1, player, kind, row, sequence);
        }
        finally
        {
            Release();
        }
    }
}

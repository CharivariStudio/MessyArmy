using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;

namespace Loum.Benchmarks;

/// <summary>
/// A rollback as mode C would pay it through what exists (decision 517, #405): a sim's state captured to a save in
/// memory at a tick, the sim run on <see cref="Ticks"/> ticks with a command each, then that save restored into a new
/// sim, strict, as a hot reload loads its own, and those ticks replayed with the same commands. Every restore and every
/// replayed tick is checked against the first run's checksums, so a fast but wrong restore can't be measured. The test
/// game's <see cref="Trotting"/> moves every unit every tick and its <see cref="Digging"/> takes each tick's command.
/// In a file of its own, on no benchmark's sim, so <c>Loum.Tests</c> compiles it too and checks it at 1k units.
/// </summary>
internal sealed class Rollback
{
    /// <summary>How many ticks the first run takes past the capture: the most a rollback replays, decision M-1's D at 300 ms.</summary>
    public const int Ticks = 6;

    private readonly GameData _data;
    private readonly int _threads;
    private readonly byte[] _save;
    private readonly ulong[] _checksums = new ulong[Ticks + 1];
    private readonly AssignDigger[] _commands = new AssignDigger[Ticks];

    /// <summary>
    /// Captures <paramref name="sim"/> at its tick, then runs it <see cref="Ticks"/> ticks, an <see cref="AssignDigger"/>
    /// sent before each to one of its <paramref name="units"/> units, their <see cref="SimId"/>s 1 up, each tick's
    /// checksum kept: what a restore and its replays are checked against.
    /// </summary>
    /// <param name="sim">A sim given <see cref="AddSystems"/>, between two ticks; it ends <see cref="Ticks"/> ticks on.</param>
    /// <param name="data">The data it was built from, which every restore loads with.</param>
    /// <param name="threads">The threads every restored sim gets, as the sim's constructor takes them.</param>
    /// <param name="units">How many units it holds.</param>
    public Rollback(Sim sim, GameData data, int threads, int units)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfLessThan(units, Ticks);
        _data = data;
        _threads = threads;
        Tick = sim.Tick;
        _checksums[0] = sim.Checksum();
        using (var stream = new MemoryStream())
        {
            Write(sim, stream);
            _save = stream.ToArray();
        }
        for (var i = 0; i < Ticks; i++)
        {
            // A unit apart each tick, digging a place no entity is: the job's target is only an id.
            _commands[i] = new AssignDigger(new SimId(1L + ((long)i * (units / Ticks))), new SimId(units + 1L + i));
            Replay(sim);
            _checksums[i + 1] = sim.Checksum();
        }
    }

    /// <summary>The tick the save was captured at.</summary>
    public long Tick { get; }

    /// <summary>The save's length in bytes, compressed.</summary>
    public int SaveLength => _save.Length;

    /// <summary>The test game's systems a rollback's sims run, both the first one's and every restored one's.</summary>
    public static void AddSystems(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        sim.Add(static setup => new Trotting(setup));
        sim.Add(static setup => new Digging(setup));
    }

    /// <summary>Every unit of <paramref name="sim"/> given a <see cref="Trot"/> it never ends, so every tick changes every unit.</summary>
    public static void TrotAll(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var units = new List<Entity>();
        using (var query = sim.World.Query().With<SimId>(Access.Read).Build())
        {
            foreach (var chunk in query)
                units.AddRange(chunk.Entities.ToArray());
        }
        // Straight into the world, not through SpawnSystem: between two ticks, and a Trot grants nothing to compute again.
        foreach (var unit in units)
            sim.World.Set(unit, new Trot(0, int.MaxValue));
    }

    /// <summary>The save of <paramref name="sim"/>, captured and written to <paramref name="stream"/> from its start, as a hot reload writes it.</summary>
    public static void Write(Sim sim, MemoryStream stream)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(stream);
        stream.SetLength(0);
        using var capture = sim.Capture();
        capture.Write(stream);
    }

    /// <summary>The save opened over its bytes, nothing copied; the caller disposes it.</summary>
    /// <exception cref="InvalidOperationException">The save is refused.</exception>
    public SaveFile Open()
    {
        if (SaveFile.Open(new MemoryStream(_save, writable: false), out var opened) is { } refused)
            throw new InvalidOperationException($"The rollback's save is refused: {refused}.");
        return opened!; // !: no refusal, a save
    }

    /// <summary>A new sim, <paramref name="file"/> loaded into it strict, its checksum the capture's.</summary>
    /// <exception cref="InvalidOperationException">The load is refused, or its checksum isn't the capture's.</exception>
    public Sim Load(SaveFile file)
    {
        var load = Sim.Load(
            file,
            _data,
            SaveCheck.Strict,
            AddSystems,
            _threads,
            Workers.DefaultRowsPerWorker,
            Sim.DefaultPathWorkers,
            memory: null
        );
        return load.Sim ?? throw new InvalidOperationException($"The rollback's load is refused: {load.Refusal}.");
    }

    /// <summary>A new sim restored from the save: <see cref="Open"/>, then <see cref="Load"/>.</summary>
    public Sim Restore()
    {
        using var file = Open();
        return Load(file);
    }

    /// <summary>
    /// The next tick of <paramref name="sim"/>, from <see cref="Tick"/> to <see cref="Tick"/> plus <see cref="Ticks"/>,
    /// with the command the first run sent before it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim is already <see cref="Ticks"/> ticks past the capture, or before it.</exception>
    public void Replay(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        sim.Send(0, _commands[Past(sim, Ticks - 1)]);
        sim.Step();
    }

    /// <summary>Throws unless <paramref name="sim"/>'s checksum is the first run's at its tick.</summary>
    /// <exception cref="InvalidOperationException">It isn't, or the sim isn't between the capture and <see cref="Ticks"/> ticks past it.</exception>
    public void Check(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var past = Past(sim, Ticks);
        if (sim.Checksum() != _checksums[past])
        {
            throw new InvalidOperationException(
                $"The rollback's sim parts from the first run at tick {sim.Tick}, {past} past the capture."
            );
        }
    }

    // How many ticks `sim` is past the capture, at most `most`.
    private int Past(Sim sim, int most)
    {
        var past = sim.Tick - Tick;
        if (past < 0 || past > most)
        {
            throw new InvalidOperationException(
                $"The sim is at tick {sim.Tick}, not between the capture's, {Tick}, and {Tick + most}."
            );
        }
        return (int)past;
    }
}

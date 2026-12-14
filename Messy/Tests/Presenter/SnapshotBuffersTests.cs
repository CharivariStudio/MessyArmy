using System.Diagnostics;
using Loum.Core;
using Loum.Presentation;
using Loum.TestSupport;
using Messy.Cli;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Tests.Data;

namespace Messy.Tests.Presenter;

/// <summary>
/// Messy's snapshot handed between two threads (decision 517 as amended, mode B's first step, #401): a game run in
/// mode A, a frame a tick, is the record; the same game run again on the commands it was sent, published after every
/// tick on one thread and taken at random on another, must show every frame it takes as mode A showed that tick, its
/// change lists the union of the ticks since its last take, and every moment exactly once, in order: each job started
/// and ended, each refused order, each change of the map.
/// </summary>
public sealed class SnapshotBuffersTests
{
    private const int Ticks = 1_200;

    // What mode A's frame read after one tick: what a buffer of that tick must hold.
    private sealed record Frame(
        SimId[] Ids,
        bool[] Has,
        Position[] Previous,
        Position[] Current,
        int[] Moved,
        int[][] Jobs,
        JobMoment[] Started,
        JobMoment[] Ended,
        Rejection[] Rejections,
        MapChange[] Map,
        long Edits
    );

    // A game played in mode A: the frame after each tick, by tick (0 the session's first), and what was sent before
    // each, to send again.
    private sealed record Played(Frame[] Frames, List<(long Tick, Action<SimSession> Send)> Sent);

    [Fact]
    public void Two_ticks_published_before_one_take_give_both_ticks_moments_in_order()
    {
        var played = Play(1);
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);
        using var session = new SimSession(game.Sim);
        var view = new View(session);
        SnapshotBuffersKit.Start(session);
        var (moments, taken) = (0, 0L);

        for (var tick = 1L; tick <= Ticks; tick++)
        {
            Replay(played, session, tick);
            SnapshotBuffersKit.Tick(session);
            if (tick % 2 == 0)
            {
                Assert.True(SnapshotBuffersKit.Take(session));
                moments += view.Check(played.Frames, taken);
                taken = tick;
            }
        }

        Assert.True(moments > 10, $"only {moments} moments: the script should refuse, edit and build");
    }

    [Fact]
    public void A_game_ticking_on_one_thread_and_taken_on_another_shows_every_moment_once_and_every_frame_as_mode_A()
    {
        foreach (var seed in (ulong[])[1, 2, 3])
        {
            var played = Play(seed);
            var game = MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);
            using var session = new SimSession(game.Sim);
            var view = new View(session);
            SnapshotBuffersKit.Start(session);
            var done = 0;
            Exception? failed = null;
            var ticking = new Thread(() =>
            {
                try
                {
                    game.Sim.MoveToCurrentThread();
                    var pace = new Random((int)seed);
                    // A fill as slow as a large game's, now and then: a take falls between a buffer's fill and its
                    // handover, the race the tick stamps are for, the carried moments then shown once all the same.
                    SnapshotBuffersKit.OnFilled(session, () => Thread.SpinWait(pace.Next(4) == 0 ? 20_000 : 0));
                    for (var tick = 1L; tick <= Ticks; tick++)
                    {
                        Replay(played, session, tick);
                        SnapshotBuffersKit.Tick(session, Stopwatch.GetTimestamp());
                        Thread.SpinWait(pace.Next(0, 2_000));
                    }
                }
                catch (Exception e)
                {
                    failed = e;
                }
                finally
                {
                    Volatile.Write(ref done, 1);
                }
            });
            ticking.IsBackground = true; // never keeps the test host alive
            ticking.Start();
            var random = new Random((int)seed * 31);
            var (takes, empty, moments, taken) = (0, 0, 0, 0L);
            var finished = false;
            try
            {
                while (!finished)
                {
                    finished = Volatile.Read(ref done) == 1; // read before the take: the last take sees the last tick
                    if (random.Next(8) == 0)
                        Thread.Sleep(random.Next(0, 2));
                    else
                        Thread.SpinWait(random.Next(0, 20_000));
                    if (!SnapshotBuffersKit.Take(session))
                    {
                        empty++;
                        view.CheckEmpty();
                        continue;
                    }
                    takes++;
                    var tick = SnapshotBuffersKit.Taken(session);
                    Assert.True(tick > taken, $"took tick {tick} after {taken}");
                    moments += view.Check(played.Frames, taken);
                    Assert.True(SnapshotBuffersKit.Due(session) > 0);
                    taken = tick;
                }
            }
            finally
            {
                ticking.Join(); // its ticks run to the end whatever failed here
                game.Sim.MoveToCurrentThread(); // back, to be disposed here
            }

            Assert.Null(failed);
            Assert.Equal(Ticks, taken); // every tick's moments in some frame
            var all = played.Frames.AsSpan(1).ToArray().AsValueEnumerable();
            Assert.Equal(all.Sum(f => f.Started.Length + f.Ended.Length + f.Rejections.Length + f.Map.Length), moments);
            Assert.True(takes > 10 && empty > 0, $"seed {seed}: {takes} takes and {empty} with nothing new");
        }
    }

    // The game of `seed` played in mode A, a frame a tick: CI's checksum script (CrossModeTests.Script), a building
    // placed off the map every 9 ticks, refused, and from tick 300 a builder sent off its site every 150 ticks, its job
    // cancelled, and set to build again 30 ticks later.
    private static Played Play(ulong seed)
    {
        var script = RunCommand.Options.Parse([GameDataFileTests.Folder, .. CrossModeTests.Script.Split(' ')]);
        Assert.NotNull(script);
        var data = BakedContent.Data;
        var (move, edit, place, build) = (script.Move!, script.Edit!, script.Place!, script.Build!); // !: the script has each
        var game = MessyGame.New(data, seed, Factions.Goblin, Factions.Orc);
        using var session = new SimSession(game.Sim);
        var view = new View(session);
        var frames = new Frame[Ticks + 1];
        frames[0] = view.Record();
        var sent = new List<(long Tick, Action<SimSession> Send)>();
        var site = default(SimId?);
        for (var tick = 1L; tick <= Ticks; tick++)
        {
            void Send<T>(T command)
                where T : unmanaged
            {
                sent.Add((tick, s => s.Send(command)));
                session.Send(command);
            }

            if (tick == (move.At ?? 1))
                Send(new MoveUnit(view.Id(move.Unit), move.To));
            if (tick == (edit.At ?? 1))
                Send(edit.Command(data));
            if (tick == place.At)
                Send(place.Command(data));
            if (tick % 9 == 0)
                Send(place.Command(data) with { X = -3, Y = -3 }); // off the map: refused
            if (tick == build.At && view.SiteAt(MessyMap.Centre(build.X, build.Y)) is { } placed)
            {
                site = placed; // none on a seed whose map refused the building there
                foreach (var unit in build.Units)
                    Send(new AssignBuilder(view.Id(unit), placed));
            }
            if (tick >= 300 && tick % 150 == 0)
                Send(new MoveUnit(view.Id(build.Units[0]), move.To));
            if (site is { } again && tick >= 330 && tick % 150 == 30)
                Send(new AssignBuilder(view.Id(build.Units[0]), again));
            session.Step(1);
            frames[tick] = view.Record();
        }
        return new Played(frames, sent);
    }

    // Sends what the record's game was sent before `tick`, in the same order.
    private static void Replay(Played played, SimSession session, long tick)
    {
        foreach (var (at, send) in played.Sent)
        {
            if (at == tick)
                send(session);
        }
    }

    // What a test reads of a session's snapshot: the units' positions and jobs, the moments, the map's changes.
    private sealed class View
    {
        private readonly SimSession _session;
        private readonly Snapshot _snapshot;
        private readonly Channel<Position> _positions;
        private readonly Channel<Construction> _sites;
        private readonly Channel<UnitJob>[] _jobs;
        private readonly List<SimId> _ids = [];

        public View(SimSession session)
        {
            _session = session;
            _snapshot = session.Snapshot;
            _positions = _snapshot.Component<Position>();
            _sites = _snapshot.Component<Construction>();
            _jobs = new Channel<UnitJob>[_snapshot.JobLayers];
            for (var layer = 0; layer < _jobs.Length; layer++)
                _jobs[layer] = _snapshot.Jobs(layer);
        }

        public Frame Record()
        {
            var count = _snapshot.Count;
            var (ids, has, previous, current) = (
                new SimId[count],
                new bool[count],
                new Position[count],
                new Position[count]
            );
            for (var slot = 0; slot < count; slot++)
            {
                ids[slot] = _snapshot.IdOf(slot);
                has[slot] = _positions.Has(slot);
                if (has[slot])
                    (previous[slot], current[slot]) = (_positions.Previous(slot), _positions.Current(slot));
            }
            var jobs = new int[_jobs.Length][];
            for (var layer = 0; layer < jobs.Length; layer++)
                jobs[layer] = _jobs[layer].Changed.ToArray();
            return new Frame(
                ids,
                has,
                previous,
                current,
                _positions.Changed.ToArray(),
                jobs,
                _snapshot.JobsStarted.ToArray(),
                _snapshot.JobsEnded.ToArray(),
                _snapshot.Rejections.ToArray(),
                _snapshot.Map.Changes.ToArray(),
                _snapshot.Map.Edits
            );
        }

        // The entity whose id is `value`, found by its slot as a presenter finds it.
        public SimId Id(long value)
        {
            for (var slot = 0; slot < _snapshot.Count; slot++)
            {
                if (_snapshot.IdOf(slot).Value == value)
                    return _snapshot.IdOf(slot);
            }
            throw new InvalidOperationException($"No entity {value} in the snapshot.");
        }

        // The site under construction standing on `at`, as `--build` finds it; null for none.
        public SimId? SiteAt(Position at)
        {
            for (var slot = 0; slot < _snapshot.Count; slot++)
            {
                if (_sites.Has(slot) && _positions.Has(slot) && _positions.Current(slot) == at)
                    return _snapshot.IdOf(slot);
            }
            return null;
        }

        // Checks the frame taken against the record's frame of its tick, its changes and moments against the record's
        // since `taken`, the tick taken before; how many moments it held.
        public int Check(Frame[] frames, long taken)
        {
            var tick = (int)SnapshotBuffersKit.Taken(_session);
            var now = frames[tick];
            Assert.Equal(now.Ids.Length, _snapshot.Count);
            for (var slot = 0; slot < now.Ids.Length; slot++)
            {
                Assert.Equal(now.Ids[slot], _snapshot.IdOf(slot));
                if (slot < _ids.Count)
                    Assert.Equal(_ids[slot], _snapshot.IdOf(slot)); // a slot's entity never changes
                else
                    _ids.Add(_snapshot.IdOf(slot));
                Assert.Equal(now.Has[slot], _positions.Has(slot));
                if (now.Has[slot])
                {
                    Assert.Equal(now.Previous[slot], _positions.Previous(slot));
                    Assert.Equal(now.Current[slot], _positions.Current(slot));
                }
            }
            var since = frames.AsSpan((int)taken + 1, tick - (int)taken);
            Assert.Equal(Union(since, f => f.Moved), Sorted(_positions.Changed));
            for (var layer = 0; layer < _jobs.Length; layer++)
                Assert.Equal(Union(since, f => f.Jobs[layer]), Sorted(_jobs[layer].Changed));
            var started = Joined(since, f => f.Started);
            var ended = Joined(since, f => f.Ended);
            var rejections = Joined(since, f => f.Rejections);
            var map = Joined(since, f => f.Map);
            Assert.Equal(started, _snapshot.JobsStarted.ToArray());
            Assert.Equal(ended, _snapshot.JobsEnded.ToArray());
            Assert.Equal(rejections, _snapshot.Rejections.ToArray());
            Assert.Equal(map, _snapshot.Map.Changes.ToArray());
            Assert.Equal(now.Edits, _snapshot.Map.Edits);
            return started.Length + ended.Length + rejections.Length + map.Length;
        }

        // A take with nothing new: every change list and moment empty.
        public void CheckEmpty()
        {
            Assert.True(_positions.Changed.IsEmpty);
            Assert.True(_snapshot.JobsStarted.IsEmpty && _snapshot.JobsEnded.IsEmpty);
            Assert.True(_snapshot.Rejections.IsEmpty && _snapshot.Map.Changes.IsEmpty);
        }

        private static int[] Union(ReadOnlySpan<Frame> frames, Func<Frame, int[]> slots)
        {
            var union = new SortedSet<int>();
            foreach (var frame in frames)
                union.UnionWith(slots(frame));
            return [.. union];
        }

        private static T[] Joined<T>(ReadOnlySpan<Frame> frames, Func<Frame, T[]> moments)
        {
            var joined = new List<T>();
            foreach (var frame in frames)
                joined.AddRange(moments(frame));
            return [.. joined];
        }

        private static int[] Sorted(ReadOnlySpan<int> slots)
        {
            var sorted = slots.ToArray();
            Array.Sort(sorted);
            return sorted;
        }
    }
}

using Loum.Core;
using Loum.Ecs;

namespace Loum.Tests.Core;

/// <summary>
/// Loum's worker pool (decisions 182, 183, 185, 187 and 188): a pass's rows cut into one
/// contiguous range per worker in chunk order, as many workers as the rows pay for, every row
/// once, the sim's thread as worker 0, and what a worker throws rethrown on the caller's thread.
/// </summary>
public sealed class WorkersTests
{
    private struct Value
    {
        public int Number;
    }

    // Tables of the sizes given, one per prefab: each unit's value is its place in the spawn order.
    private static World NewWorld(params int[] tables)
    {
        var world = new World();
        world.Register<Value>(ComponentKind.State);
        var at = 0;
        for (var t = 0; t < tables.Length; t++)
        {
            var prefab = world.CreatePrefab($"units::kind{t}");
            world.Set(prefab, new Value());
            var units = new Entity[tables[t]];
            world.Spawn(prefab, units);
            foreach (var unit in units)
                world.Set(unit, new Value { Number = at++ });
        }

        return world;
    }

    // Records each part: which worker ran it, on which thread, and the values of its rows.
    private sealed class Recorder : IPartJob
    {
        private readonly List<(int Worker, int Thread, int Tag, int[] Rows)> _parts = [];
        private readonly Lock _lock = new();

        public IReadOnlyList<(int Worker, int Thread, int Tag, int[] Rows)> Parts => _parts;

        public void Run(Query.Chunk part, int tag, int worker)
        {
            var values = part.Field<Value>(0);
            var rows = new int[values.Length];
            for (var i = 0; i < rows.Length; i++)
                rows[i] = values[i].Number;
            lock (_lock)
                _parts.Add((worker, Environment.CurrentManagedThreadId, tag, rows));
        }

        // Every worker's rows in its parts' order, by worker.
        public int[][] ByWorker(int workers)
        {
            var result = new int[workers][];
            for (var w = 0; w < workers; w++)
            {
                result[w] = _parts
                    .AsValueEnumerable()
                    .Where(p => p.Worker == w)
                    .OrderBy(static p => p.Rows.Length == 0 ? -1 : p.Rows[0])
                    .SelectMany(static p => p.Rows)
                    .ToArray();
            }

            return result;
        }
    }

    private static Query Values(World world) => world.Query().With<Value>(Access.ReadWrite).Build();

    [Fact]
    public void Each_worker_gets_one_contiguous_range_in_chunk_order_and_every_row_once()
    {
        using var world = NewWorld(10, 1, 25, 4);
        using var query = Values(world);
        using var workers = new Workers(4, rowsPerWorker: 1);
        var recorder = new Recorder();

        workers.Run(query, 3, new ChunkSet(), recorder);

        // 40 rows over 4 workers: 0-9, 10-19, 20-29, 30-39, cut across the tables.
        var ranges = recorder.ByWorker(4);
        for (var w = 0; w < 4; w++)
            Assert.Equal(ValueEnumerable.Range(w * 10, 10).ToArray(), ranges[w]);
        Assert.All(recorder.Parts, static p => Assert.Equal(3, p.Tag));
        Assert.All(
            recorder.Parts.AsValueEnumerable().Where(static p => p.Worker == 0).ToArray(),
            static p => Assert.Equal(Environment.CurrentManagedThreadId, p.Thread)
        );
        Assert.DoesNotContain(
            recorder.Parts.AsValueEnumerable().Where(static p => p.Worker != 0).ToArray(),
            static p => p.Thread == Environment.CurrentManagedThreadId
        );
    }

    [Theory]
    [InlineData(40, 41, 1)] // fewer rows than M: the sim's thread alone
    [InlineData(40, 40, 1)]
    [InlineData(40, 20, 2)]
    [InlineData(40, 13, 3)]
    [InlineData(40, 1, 4)] // as many as the pool has
    public void A_pass_uses_as_many_workers_as_its_rows_pay_for(int rows, int rowsPerWorker, int used)
    {
        using var world = NewWorld(rows);
        using var query = Values(world);
        using var workers = new Workers(4, rowsPerWorker);
        var recorder = new Recorder();

        workers.Run(query, 0, new ChunkSet(), recorder);

        Assert.Equal(
            ValueEnumerable.Range(0, used).ToArray(),
            recorder.Parts.AsValueEnumerable().Select(static p => p.Worker).Distinct().Order().ToArray()
        );
        Assert.Equal(rows, recorder.Parts.AsValueEnumerable().Sum(static p => p.Rows.Length));
    }

    [Fact]
    public void A_pass_with_no_row_runs_nothing()
    {
        using var world = NewWorld();
        using var query = Values(world);
        using var workers = new Workers(4, rowsPerWorker: 1);
        var recorder = new Recorder();

        workers.Run(query, 0, new ChunkSet(), recorder);

        Assert.Empty(recorder.Parts);
    }

    [Fact]
    public void Several_queries_in_one_dispatch_are_tagged_by_their_index()
    {
        using var world = NewWorld(6, 6);
        using var first = Values(world);
        using var second = world.Query().With<Value>(Access.Read).Build();
        using var workers = new Workers(3, rowsPerWorker: 1);
        var recorder = new Recorder();

        workers.Run([first, second], new ChunkSet(), recorder);

        Assert.Equal(24, recorder.Parts.AsValueEnumerable().Sum(static p => p.Rows.Length));
        Assert.Equal(
            12,
            recorder.Parts.AsValueEnumerable().Where(static p => p.Tag == 1).Sum(static p => p.Rows.Length)
        );
    }

    [Theory]
    [InlineData(16)] // every query in one dispatch
    [InlineData(2)] // two at a time, then the last alone
    [InlineData(1)] // one at a time
    public void A_pass_groups_its_queries_by_the_worlds_free_loop_slots(int maxLoops)
    {
        using var world = new World(maxLoops);
        world.Register<Value>(ComponentKind.State);
        var prefab = world.CreatePrefab("units::kind");
        world.Set(prefab, new Value());
        world.Spawn(prefab, new Entity[10]);
        var queries = new Query[5];
        for (var q = 0; q < queries.Length; q++)
            queries[q] = world.Query().With<Value>(Access.Read).Build();
        using var workers = new Workers(2, rowsPerWorker: 1);
        var recorder = new Recorder();

        try
        {
            workers.Run(queries, new ChunkSet(), recorder);
        }
        finally
        {
            foreach (var query in queries)
                query.Dispose();
        }

        for (var q = 0; q < queries.Length; q++)
        {
            var tag = q;
            Assert.Equal(
                10,
                recorder.Parts.AsValueEnumerable().Where(p => p.Tag == tag).Sum(static p => p.Rows.Length)
            );
        }
        Assert.Equal(maxLoops, world.FreeLoops); // every loop ended
    }

    [Fact]
    public void One_thread_runs_every_pass_on_the_callers()
    {
        using var world = NewWorld(30, 30);
        using var query = Values(world);
        using var workers = new Workers(1, rowsPerWorker: 1);
        var recorder = new Recorder();

        workers.Run(query, 0, new ChunkSet(), recorder);

        Assert.Equal(1, workers.Count);
        Assert.All(recorder.Parts, static p => Assert.Equal(0, p.Worker));
        Assert.Equal(60, recorder.Parts.AsValueEnumerable().Sum(static p => p.Rows.Length));
    }

    // Throws on the workers given, after the others have run.
    private sealed class Thrower(params int[] throwing) : IPartJob
    {
        private int _ran;

        public int Ran => Volatile.Read(ref _ran);

        public void Run(Query.Chunk part, int tag, int worker)
        {
            Interlocked.Increment(ref _ran);
            if (throwing.AsSpan().Contains(worker))
                throw new InvalidOperationException($"worker {worker}");
        }
    }

    [Fact]
    public void What_a_worker_throws_comes_out_on_the_callers_thread_the_first_by_rows()
    {
        using var world = NewWorld(40);
        using var query = Values(world);
        using var workers = new Workers(4, rowsPerWorker: 1);
        var thrower = new Thrower(3, 1);
        var set = new ChunkSet();

        var error = Assert.Throws<InvalidOperationException>(() => workers.Run(query, 0, set, thrower));

        Assert.Equal("worker 1", error.Message);
        Assert.Equal(4, thrower.Ran); // every worker ran its part before the error came out
        Assert.Equal(Loum.Interop.Native.DefaultLoops, world.FreeLoops); // the loop ended

        var recorder = new Recorder(); // the pool still works, its errors forgotten
        workers.Run(query, 0, set, recorder);
        Assert.Equal(40, recorder.Parts.AsValueEnumerable().Sum(static p => p.Rows.Length));
    }

    [Fact]
    public void What_the_callers_own_range_throws_comes_out_once_the_others_are_done()
    {
        using var world = NewWorld(40);
        using var query = Values(world);
        using var workers = new Workers(4, rowsPerWorker: 1);
        var thrower = new Thrower(0, 2);

        var error = Assert.Throws<InvalidOperationException>(() => workers.Run(query, 0, new ChunkSet(), thrower));

        Assert.Equal("worker 0", error.Message);
        Assert.Equal(4, thrower.Ran);
    }

    [Fact]
    public void A_disposed_pool_runs_nothing_and_a_second_Dispose_is_nothing()
    {
        using var world = NewWorld(40);
        using var query = Values(world);
        var workers = new Workers(4, rowsPerWorker: 1);
        workers.Run(query, 0, new ChunkSet(), new Recorder()); // its threads started

        workers.Dispose();
        workers.Dispose();

        var recorder = new Recorder();
        Assert.Throws<ObjectDisposedException>(() => workers.Run(query, 0, new ChunkSet(), recorder));
        Assert.Empty(recorder.Parts);
        Assert.Equal(Loum.Interop.Native.DefaultLoops, world.FreeLoops);
    }

    // Dispatches another pass from inside its own, on the running pass's set, or disposes the pool.
    private sealed class Nester(Workers workers, Query query, ChunkSet set, bool dispose) : IPartJob
    {
        // The running pass's chunks after the refusal: a nested pass mustn't have touched them.
        public int Kept { get; private set; } = -1;

        public void Run(Query.Chunk part, int tag, int worker)
        {
            if (worker != 0)
                return;
            try
            {
                if (dispose)
                    workers.Dispose();
                else
                    workers.Run(query, 1, set, new Recorder());
            }
            finally
            {
                Kept = set.Count;
            }
        }
    }

    [Theory]
    [InlineData(false, "A pass is running on this pool")]
    [InlineData(true, "The pool can't be disposed during a pass")]
    public void A_job_can_neither_dispatch_another_pass_nor_dispose_the_pool(bool dispose, string refusal)
    {
        using var world = NewWorld(10);
        using var query = Values(world);
        using var other = Values(world);
        using var workers = new Workers(2, rowsPerWorker: 1);
        var set = new ChunkSet();

        var nester = new Nester(workers, other, set, dispose);

        var error = Assert.Throws<InvalidOperationException>(() => workers.Run(query, 0, set, nester));

        Assert.StartsWith(refusal, error.Message);
        Assert.Equal(1, nester.Kept); // the running pass's one chunk, neither added to nor cleared
        Assert.Equal(Loum.Interop.Native.DefaultLoops, world.FreeLoops); // the nested pass began no loop
        var recorder = new Recorder();
        workers.Run(query, 0, set, recorder); // the pool still works
        Assert.Equal(10, recorder.Parts.AsValueEnumerable().Sum(static p => p.Rows.Length));
    }

    [Fact]
    public void A_pool_starts_a_thread_only_when_a_pass_splits()
    {
        using var world = NewWorld(40);
        using var query = Values(world);
        using var workers = new Workers(4, rowsPerWorker: 100);
        var recorder = new Recorder();

        workers.Run(query, 0, new ChunkSet(), recorder);

        Assert.Equal(0, workers.SplitPasses);
        Assert.Equal(0, workers.Started);
        Assert.All(recorder.Parts, static p => Assert.Equal(Environment.CurrentManagedThreadId, p.Thread));

        using var wider = new Workers(4, rowsPerWorker: 20); // 40 rows: 2 workers
        wider.Run(query, 0, new ChunkSet(), new Recorder());
        Assert.Equal(1, wider.Started);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void A_pool_needs_a_thread_and_a_row(int threads, int rowsPerWorker) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Workers(threads, rowsPerWorker));

    [Fact]
    public void The_default_is_half_the_cores_from_2_to_4() =>
        Assert.Equal(Math.Clamp(Environment.ProcessorCount / 2, 2, 4), Workers.DefaultThreads);

    // Allocates on every worker but the caller's.
    private sealed class Allocator : IPartJob
    {
        public void Run(Query.Chunk part, int tag, int worker)
        {
            if (worker != 0)
                GC.KeepAlive(new byte[1_000]);
        }
    }

    [Fact]
    public void A_workers_allocation_is_counted_on_the_callers_side()
    {
        using var world = NewWorld(40);
        using var query = Values(world);
        using var workers = new Workers(4, rowsPerWorker: 1);
        var set = new ChunkSet();
        var job = new Allocator();
        workers.Run(query, 0, set, job); // warm: the set's arrays, the threads' first run
        // A blocking GC before the reading (decision 485): it waits out a background GC's mark under way, whose end
        // would void a context taken during it and count its unused part as allocated (.NET's accounting, #202). The
        // workers take contexts in the run, so a mark begun by another test meanwhile and ending in it still could.
        GC.Collect();

        var before = Allocations.ManagedBytes;
        workers.Run(query, 0, set, job);
        var allocated = Allocations.ManagedBytes - before;

        Assert.InRange(allocated, 3_000, 3_400); // three workers' arrays, each a little over 1 000 bytes
    }

    // Sleeps on every worker but the caller's, then counts its part: a pass returning early misses some.
    private sealed class Slow : IPartJob
    {
        private int _rows;

        public int Rows => Volatile.Read(ref _rows);

        public void Run(Query.Chunk part, int tag, int worker)
        {
            if (worker != 0)
                Thread.Sleep(2);
            Interlocked.Add(ref _rows, part.Count);
        }
    }

    [Fact]
    public void Passes_of_changing_widths_each_wait_for_every_worker()
    {
        // One pool, passes of 4, 2, 3 and 1 workers in turn: the barrier counts one release a
        // worker each pass, so a count left over would let a later pass return while a worker
        // still reads its set.
        using var workers = new Workers(4, rowsPerWorker: 10);
        var set = new ChunkSet();
        foreach (var rows in new[] { 40, 20, 40, 30, 10, 40, 20 })
        {
            using var world = NewWorld(rows);
            using var query = Values(world);
            var job = new Slow();

            workers.Run(query, 0, set, job);

            Assert.Equal(rows, job.Rows); // every part done before Run returned
        }
    }

    // Counts each worker's runs and rows in a pass; on the passes it's told to, the workers but the caller's sleep a
    // little first, so the barrier's wait outlasts its spin and the caller sleeps in the OS.
    private sealed class Counted : IPartJob
    {
        private readonly int[] _runs = new int[4];
        private int _rows;

        public bool Slow { get; set; }

        public int Rows => Volatile.Read(ref _rows);

        public int Runs(int worker) => Volatile.Read(ref _runs[worker]);

        public void Clear()
        {
            Array.Clear(_runs);
            Volatile.Write(ref _rows, 0);
        }

        public void Run(Query.Chunk part, int tag, int worker)
        {
            if (Slow && worker != 0)
                Thread.Sleep(1);
            Interlocked.Increment(ref _runs[worker]);
            Interlocked.Add(ref _rows, part.Count);
        }
    }

    [Fact]
    public void Thousands_of_passes_of_any_width_each_wake_every_worker_once_and_wait_for_it()
    {
        // #191: 6,000 passes of 1 to 4 workers in a seeded order, some after a pause that puts the workers to sleep
        // in the OS before their wake, some whose workers sleep so the caller does at the barrier. A lost wake would
        // hang a pass (run on a thread of its own, so the test fails instead); a wake too many would run a worker
        // twice in a pass, or let a pass return before a worker is done with it.
        // Disposed only once the runner is back: a hung pass refuses its pool's Dispose, and its loops are open.
        var worlds = new Worlds(10, 20, 30, 40);
        var workers = new Workers(4, rowsPerWorker: 10);
        var set = new ChunkSet();
        var job = new Counted();
        string? failed = null;
        var passes = 0;
        var runner = new Thread(() =>
        {
            var random = new Random(191); // the test's own sequence, never the sim's
            for (var pass = 0; pass < 6_000 && failed is null; pass++)
            {
                var width = random.Next(1, 5);
                job.Clear();
                job.Slow = random.Next(40) == 0;
                if (random.Next(40) == 0)
                    Thread.Sleep(2); // past every worker's spin: each is woken from its sleep
                workers.Run(worlds.Query(width - 1), 0, set, job);
                var runs = $"{job.Runs(0)} {job.Runs(1)} {job.Runs(2)} {job.Runs(3)}";
                var expected = ValueEnumerable.Range(0, 4).Select(w => w < width ? "1" : "0").JoinToString(" ");
                if (job.Rows != width * 10 || runs != expected)
                    failed = $"Pass {pass} of {width} workers: {job.Rows} rows, runs by worker {runs}.";
                passes++;
            }
        })
        {
            IsBackground = true,
        };

        runner.Start();

        Assert.True(runner.Join(TimeSpan.FromMinutes(2)), $"Pass {passes} never came back: a wake was lost.");
        workers.Dispose();
        worlds.Dispose();
        Assert.Null(failed);
        Assert.Equal(6_000, passes);
    }

    // One world and query per row count, each its own table: a pass's width set by which it runs.
    private sealed class Worlds : IDisposable
    {
        private readonly World[] _worlds;
        private readonly Query[] _queries;

        public Worlds(params int[] rows)
        {
            _worlds = [.. rows.AsValueEnumerable().Select(static r => NewWorld(r))];
            _queries = [.. _worlds.AsValueEnumerable().Select(static w => Values(w))];
        }

        public Query Query(int index) => _queries[index];

        public void Dispose()
        {
            foreach (var query in _queries)
                query.Dispose();
            foreach (var world in _worlds)
                world.Dispose();
        }
    }
}

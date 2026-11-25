using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Support;

namespace Loum.Tests.Core;

/// <summary>
/// The count of wakes Loum's threads wait on (#191): every wake given is taken once, whether its taker was spinning
/// or asleep in the OS, a wake given before anyone waits is kept for the next to wait, and a prepared thread's first
/// sleep allocates nothing.
/// </summary>
public sealed class WakesTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    [Fact]
    public void A_wake_given_before_anyone_waits_is_kept_for_the_next_to_wait()
    {
        using var wakes = new Wakes();
        wakes.Wake(2);

        var taker = new Thread(() =>
        {
            wakes.Wait();
            wakes.Wait();
        })
        {
            IsBackground = true, // a lost wake fails the test rather than hang the run
        };
        taker.Start();

        Assert.True(taker.Join(Patience), "The two wakes given before were not both kept.");
    }

    [Fact]
    public void A_waiter_sleeps_past_its_spin_until_a_wake_comes()
    {
        using var wakes = new Wakes();
        var done = 0;
        var taker = new Thread(() =>
        {
            wakes.Wait();
            Volatile.Write(ref done, 1);
        })
        {
            IsBackground = true, // a lost wake fails the test rather than hang the run
        };
        taker.Start();

        Thread.Sleep(200); // far past the spin: the taker is asleep in the OS by now
        Assert.Equal(0, Volatile.Read(ref done));
        wakes.Wake();

        Assert.True(taker.Join(Patience), "The sleeping waiter was never woken.");
        Assert.Equal(1, done);
    }

    [Fact]
    public void Every_wake_given_is_taken_once_by_threads_spinning_or_asleep()
    {
        // Three takers and 30,000 wakes given 1 to 3 at a time, now and then after a pause long enough for the takers
        // to fall asleep in the OS: every one is taken (none lost: the count gets there) and none twice (it stays
        // there, nobody taking a wake never given).
        const int Given = 30_000;
        using var wakes = new Wakes();
        var taken = 0;
        var stop = false;
        var takers = new Thread[3];
        for (var t = 0; t < takers.Length; t++)
        {
            takers[t] = new Thread(() =>
            {
                while (true)
                {
                    wakes.Wait();
                    if (Volatile.Read(ref stop))
                        return;
                    Interlocked.Increment(ref taken);
                }
            })
            {
                IsBackground = true, // a lost wake fails the test rather than hang the run
            };
            takers[t].Start();
        }

        var random = new Random(191); // the test's own sequence, never the sim's
        for (var given = 0; given < Given; )
        {
            var count = Math.Min(random.Next(1, 4), Given - given);
            wakes.Wake(count);
            given += count;
            if (random.Next(500) == 0)
                Thread.Sleep(2);
        }

        Assert.True(
            SpinWait.SpinUntil(() => Volatile.Read(ref taken) >= Given, Patience),
            $"{Volatile.Read(ref taken)} of {Given} wakes taken: some were lost."
        );
        Thread.Sleep(50);
        Assert.Equal(Given, Volatile.Read(ref taken)); // none taken twice
        Volatile.Write(ref stop, true);
        wakes.Wake(takers.Length);
        foreach (var taker in takers)
            Assert.True(taker.Join(Patience), "A taker never woke to stop.");
    }

    [Fact]
    public void A_prepared_thread_allocates_nothing_the_first_time_it_sleeps_in_the_OS()
    {
        // #191: a thread's first OS wait makes its wait state, 192 bytes on .NET 11 (none on .NET 10, #189), unless
        // Prepare made it first. A fresh thread, prepared, then asleep in the OS (far past its spin) until woken: its
        // own count is all the wait's, and the wakes are made on this thread, so their making prepares no other. A
        // blocking GC after the preparing and before the reading (#202, decision 485): the preparing's allocation took
        // the thread an allocation context, and a background GC whose mark began before it and ends during the wait
        // would void that context and count its unused part, up to about 8 KB, as the thread's (.NET's accounting).
        // The blocking GC waits out such a mark and leaves the thread no context to void.
        using var wakes = new Wakes();
        var allocated = -1L;
        var waited = 0L;
        var ready = 0;
        var taker = new Thread(() =>
        {
            Wakes.Prepare();
            GC.Collect();
            var since = Environment.TickCount64;
            var before = GC.GetAllocatedBytesForCurrentThread();
            Volatile.Write(ref ready, 1); // the 200 ms count from here: a slow start can't cut the wait short
            wakes.Wait();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            waited = Environment.TickCount64 - since;
        })
        {
            IsBackground = true, // a lost wake fails the test rather than hang the run
        };
        taker.Start();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref ready) == 1, Patience), "The waiter never started.");

        Thread.Sleep(200);
        wakes.Wake();

        Assert.True(taker.Join(Patience), "The sleeping waiter was never woken.");
        Assert.True(waited >= 150, $"The wait took {waited} ms: it never slept in the OS.");
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void A_wake_is_one_or_more() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var wakes = new Wakes();
            wakes.Wake(0);
        });
}

/// <summary>
/// The pool's handovers allocate nothing when its threads really sleep (#191, decision 49): the workers asleep in the
/// OS before their wake, and the caller asleep at the barrier while they finish. The native counts are process-wide,
/// so alone.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class WakesAllocationTests
{
    // Sleeps on every worker but the caller's: the caller's wait at the barrier outlasts its spin.
    private sealed class Sleeper : IPartJob
    {
        public void Run(Query.Chunk part, int tag, int worker)
        {
            if (worker != 0)
                Thread.Sleep(2);
        }
    }

    [Fact]
    public void A_pass_whose_threads_sleep_in_the_OS_before_their_wake_and_at_the_barrier_allocates_nothing()
    {
        using var world = new World();
        world.Register<Value>(ComponentKind.State);
        var prefab = world.CreatePrefab("units::kind");
        world.Set(prefab, new Value { Number = 1 });
        world.Spawn(prefab, new Entity[40]);
        using var query = world.Query().With<Value>(Access.ReadWrite).Build();
        using var workers = new Workers(4, rowsPerWorker: 10);
        var set = new ChunkSet();
        var job = new Sleeper();

        AllocationGuard.AssertNone(
            () =>
            {
                Thread.Sleep(2); // past every worker's spin: each is asleep in the OS when it's woken
                workers.Run(query, 0, set, job);
            },
            times: 50
        );
    }

    private struct Value
    {
        public int Number;
    }
}

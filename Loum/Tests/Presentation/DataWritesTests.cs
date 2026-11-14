using Loum.Presentation;

namespace Loum.Tests.Presentation;

/// <summary>
/// An editor's writes in turn (decisions 443 and 448): one at a time in the order they came, off the adding thread,
/// the bake's lock held from the first until the last is done, and no write lost when one is added just as the last
/// one ends. Each write here is a function the test controls, so nothing waits on a clock.
/// </summary>
public sealed class DataWritesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("loum-write-queue-").FullName;

    private string LockFile => Path.Combine(_folder, "artifacts", "data-writes.lock");

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_write_runs_off_the_adding_thread_while_the_add_returns()
    {
        var queue = new DataWrites(null);
        using var started = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var thread = Environment.CurrentManagedThreadId;
        var ranOn = thread;

        queue.Add(() =>
        {
            ranOn = Environment.CurrentManagedThreadId;
            started.Set();
            go.Wait();
            return (true, ["written"]);
        });

        // Started while this thread waits, so on another: a write not started when drained may run on the draining one.
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(queue.Busy);
        Assert.Empty(queue.Finished());
        go.Set();
        var said = queue.Drain();
        Assert.Equal([(true, "written")], said.ConvertAll(s => (s.Done, s.Lines[0])));
        Assert.NotEqual(thread, ranOn);
        Assert.False(queue.Busy);
    }

    [Fact]
    public void Writes_run_one_at_a_time_in_the_order_they_came()
    {
        var queue = new DataWrites(null);
        using var go = new ManualResetEventSlim();
        var running = 0;
        var overlapped = 0;
        var order = new System.Collections.Concurrent.ConcurrentQueue<int>();

        for (var i = 0; i < 4; i++)
        {
            var n = i;
            queue.Add(() =>
            {
                if (Interlocked.Increment(ref running) > 1)
                    _ = Interlocked.Exchange(ref overlapped, 1);
                go.Wait();
                order.Enqueue(n);
                _ = Interlocked.Decrement(ref running);
                return (true, [$"{n}"]);
            });
        }
        go.Set();
        var said = queue.Drain();

        Assert.Equal([0, 1, 2, 3], order);
        Assert.Equal(0, overlapped);
        Assert.Equal(["0", "1", "2", "3"], said.ConvertAll(s => s.Lines[0]));
    }

    [Fact]
    public void The_lock_is_held_from_the_first_add_until_the_last_write_is_done()
    {
        var queue = new DataWrites(LockFile);
        using var go = new ManualResetEventSlim();
        var heldDuringWrite = false;

        queue.Add(() =>
        {
            go.Wait();
            heldDuringWrite = !WriteLock.Wait(LockFile, TimeSpan.Zero).Free;
            return (true, []);
        });

        Assert.False(WriteLock.Wait(LockFile, TimeSpan.Zero).Free);
        go.Set();
        _ = queue.Drain();
        Assert.True(heldDuringWrite);
        Assert.True(WriteLock.Wait(LockFile, TimeSpan.Zero).Free);
        Assert.False(File.Exists(LockFile));
    }

    [Fact]
    public void A_write_added_just_as_the_last_one_ends_is_run_and_holds_the_lock_again()
    {
        var queue = new DataWrites(LockFile);
        var added = false;
        var lockFreeAtTheBoundary = false;
        var secondHeldTheLock = false;
        // Where the worker has found the queue empty and let go of the lock, before its task ends: the moment a save
        // lands as the previous write finishes. The add comes from the worker's own thread, as another thread would.
        queue.Idled = () =>
        {
            if (added)
                return;
            added = true;
            lockFreeAtTheBoundary = WriteLock.Wait(LockFile, TimeSpan.Zero).Free;
            queue.Add(() =>
            {
                secondHeldTheLock = !WriteLock.Wait(LockFile, TimeSpan.Zero).Free;
                return (true, ["second"]);
            });
        };

        queue.Add(() => (true, ["first"]));
        var said = queue.Drain();

        Assert.True(added);
        Assert.True(lockFreeAtTheBoundary);
        Assert.Equal(["first", "second"], said.ConvertAll(s => s.Lines[0]));
        Assert.All(said, s => Assert.True(s.Done));
        Assert.True(secondHeldTheLock);
        Assert.False(queue.Busy);
        Assert.True(WriteLock.Wait(LockFile, TimeSpan.Zero).Free);
    }

    [Fact]
    public void A_write_that_throws_is_said_and_the_ones_after_it_still_run_and_the_lock_is_let_go_of()
    {
        var queue = new DataWrites(LockFile);
        using var go = new ManualResetEventSlim();

        queue.Add(() =>
        {
            go.Wait();
            throw new InvalidOperationException("broken");
        });
        queue.Add(() => (true, ["after"]));
        go.Set();
        var said = queue.Drain();

        Assert.Equal([(false, "broken"), (true, "after")], said.ConvertAll(s => (s.Done, s.Lines[0])));
        Assert.False(queue.Busy);
        Assert.True(WriteLock.Wait(LockFile, TimeSpan.Zero).Free);
    }

    [Fact]
    public void A_lock_it_can_not_take_is_said_and_the_write_still_runs()
    {
        using var other = WriteLock.Hold(LockFile);
        Assert.NotNull(other);
        var queue = new DataWrites(LockFile);

        queue.Add(() => (true, ["written"]));
        var said = queue.Drain();

        Assert.Equal(2, said.Count);
        Assert.StartsWith("warning: ", said[0].Lines[0], StringComparison.Ordinal);
        Assert.Equal("written", said[1].Lines[0]);
    }
}

using System.Collections.Concurrent;
using Loum.Presentation;

namespace Loum.Tests.Presentation;

/// <summary>
/// A progress of parts: the average of what each part reported, its parts at 0 until they report, every report run
/// through the context of the thread that made it, or at once where there was none.
/// </summary>
public sealed class SharedProgressTests
{
    [Fact]
    public void It_reports_the_average_of_its_parts()
    {
        var reported = new List<float>();
        var progress = Made(null, reported.Add);
        var scene = progress.Part();
        var sounds = progress.Part();

        scene.Report(0.5f);
        sounds.Report(1f);

        Assert.Equal([0.25f, 0.75f], reported);
    }

    [Fact]
    public void A_part_that_never_reports_counts_as_zero()
    {
        var reported = new List<float>();
        var progress = Made(null, reported.Add);
        var only = progress.Part();
        _ = progress.Part();

        only.Report(1f);

        Assert.Equal([0.5f], reported);
    }

    [Fact]
    public void Reports_run_on_the_creators_context_in_the_order_the_parts_reported()
    {
        var context = new QueuedContext();
        var reported = new List<(float Done, int Thread)>();
        var progress = Made(context, done => reported.Add((done, Environment.CurrentManagedThreadId)));
        var scene = progress.Part();
        var sounds = progress.Part();

        scene.Report(0.5f);
        sounds.Report(1f);
        scene.Report(1f);
        Assert.Empty(reported);
        var runner = new Thread(() => context.RunAll());
        runner.Start();
        runner.Join();

        Assert.Equal(
            [(0.25f, runner.ManagedThreadId), (0.75f, runner.ManagedThreadId), (1f, runner.ManagedThreadId)],
            reported
        );
    }

    [Fact]
    public async Task Parts_asked_and_reporting_at_once_from_the_thread_pool_sum_on_the_creators_context()
    {
        const int Count = 16;
        var context = new QueuedContext();
        var reported = new List<(float Done, int Thread)>();
        var progress = Made(context, done => reported.Add((done, Environment.CurrentManagedThreadId)));
        var asked = new Task[Count];
        for (var i = 0; i < Count; i++)
        {
            asked[i] = Task.Run(() =>
            {
                var part = progress.Part();
                part.Report(0.5f);
                part.Report(1f);
            });
        }

        await Task.WhenAll(asked);
        Assert.Empty(reported);
        var runner = new Thread(() => context.RunAll());
        runner.Start();
        runner.Join();

        Assert.Equal(2 * Count, reported.Count);
        Assert.All(reported, report => Assert.Equal(runner.ManagedThreadId, report.Thread));
        Assert.Equal(1f, reported[^1].Done);
        for (var i = 1; i < reported.Count; i++)
            Assert.True(reported[i].Done >= reported[i - 1].Done, $"report {i} went back");
    }

    [Fact]
    public async Task Without_a_context_parts_reporting_at_once_report_one_at_a_time()
    {
        const int Count = 16;
        var reported = new List<float>(); // unguarded: two reports running at once could lose one
        var progress = Made(null, reported.Add);
        var reporting = new Task[Count];
        for (var i = 0; i < Count; i++)
        {
            var part = progress.Part();
            reporting[i] = Task.Run(() => part.Report(1f));
        }

        await Task.WhenAll(reporting);

        Assert.Equal(Count, reported.Count);
        Assert.Equal(1f, reported[^1]); // the last report found every part done
    }

    /// <summary>A progress made on a thread whose context is <paramref name="context"/>, that context then put back.</summary>
    private static SharedProgress Made(SynchronizationContext? context, Action<float> report)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            return new SharedProgress(report);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>A context that keeps its posts until <see cref="RunAll"/> runs them, in order, on its caller's thread.</summary>
    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _posts = new();

        public override void Post(SendOrPostCallback d, object? state) => _posts.Enqueue((d, state));

        public void RunAll()
        {
            while (_posts.TryDequeue(out var post))
                post.Callback(post.State);
        }
    }
}

using Loum.Presentation;

namespace Loum.Tests.Presentation;

/// <summary>A progress of parts: the average of what each part reported, its parts at 0 until they report.</summary>
public sealed class SharedProgressTests
{
    [Fact]
    public async Task It_reports_the_average_of_its_parts()
    {
        // Progress<T> posts its reports (here to the thread pool, with no synchronization context): wait for the value.
        var reached = new TaskCompletionSource<float>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new SharedProgress(done =>
        {
            if (done >= 0.75f)
                reached.TrySetResult(done);
        });
        var scene = progress.Part();
        var sounds = progress.Part();

        scene.Report(0.5f);
        sounds.Report(1f);

        Assert.Equal(0.75f, await reached.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task A_part_that_never_reports_counts_as_zero()
    {
        var reported = new TaskCompletionSource<float>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new SharedProgress(done => reported.TrySetResult(done));
        var only = progress.Part();
        _ = progress.Part();

        only.Report(1f);

        Assert.Equal(0.5f, await reported.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}

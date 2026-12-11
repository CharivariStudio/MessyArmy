using Loum.Presentation;

namespace Loum.Tests.Presentation;

/// <summary>
/// <c>wait-for-writes</c> (decision 448): the bake waits while an editor holds the lock on its writes into the data,
/// goes on once it's let go of, and goes on after its wait saying so; and what a stopped <c>footprints</c> run left
/// beside the generated file is deleted.
/// </summary>
public sealed class WriteLockTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("loum-write-lock-").FullName;

    private string LockFile => Path.Combine(_folder, "artifacts", "data-writes.lock");

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void With_no_lock_file_the_bake_goes_on_at_once_saying_nothing()
    {
        var output = new StringWriter();

        var exit = WriteLock.Run([LockFile], output);

        Assert.Equal(0, exit);
        Assert.Equal("", output.ToString());
    }

    [Fact]
    public void A_lock_file_nothing_holds_as_a_crashed_editor_leaves_it_lets_the_bake_go_on_at_once()
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(LockFile)!); // !: a file's folder
        File.WriteAllText(LockFile, "");

        var (free, waited) = WriteLock.Wait(LockFile, TimeSpan.FromSeconds(5));

        Assert.True(free);
        Assert.True(waited < TimeSpan.FromSeconds(1), $"waited {waited}");
    }

    [Fact]
    public void A_held_lock_is_held_and_its_file_deleted_once_let_go_of()
    {
        using (var held = WriteLock.Hold(LockFile))
        {
            Assert.NotNull(held);
            Assert.False(WriteLock.Wait(LockFile, TimeSpan.Zero).Free);
        }

        Assert.True(WriteLock.Wait(LockFile, TimeSpan.Zero).Free);
        Assert.False(File.Exists(LockFile));
    }

    [Fact]
    public void A_lock_already_held_is_not_taken_again_and_its_file_stays()
    {
        using var held = WriteLock.Hold(LockFile);
        Assert.NotNull(held);

        Assert.Null(WriteLock.Hold(LockFile));
        Assert.True(File.Exists(LockFile));
        Assert.False(WriteLock.Wait(LockFile, TimeSpan.Zero).Free);
    }

    [Fact]
    public void The_bake_waits_while_the_lock_is_held()
    {
        using var held = WriteLock.Hold(LockFile);
        Assert.NotNull(held);

        var (free, waited) = WriteLock.Wait(LockFile, TimeSpan.FromMilliseconds(300));

        Assert.False(free);
        Assert.True(waited >= TimeSpan.FromMilliseconds(300), $"waited {waited}");
    }

    [Fact]
    public void The_bake_goes_on_once_the_lock_is_let_go_of_without_waiting_its_limit()
    {
        var held = WriteLock.Hold(LockFile);
        Assert.NotNull(held);
        var output = new StringWriter();
        var exit = -1;
        // A thread of its own: whether it starts before the lock is let go of or after, it must end long before 30 s.
        var bake = new Thread(() => exit = WriteLock.Run([LockFile], output, TimeSpan.FromSeconds(30)));
        bake.Start();

        Thread.Sleep(200);
        held.Dispose();

        Assert.True(bake.Join(TimeSpan.FromSeconds(10)), "the bake still waited after the lock was let go of");
        Assert.Equal(0, exit);
        Assert.DoesNotContain("still holds", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void After_its_wait_the_bake_goes_on_saying_the_lock_is_still_held()
    {
        using var held = WriteLock.Hold(LockFile);
        Assert.NotNull(held);
        var output = new StringWriter();

        var exit = WriteLock.Run([LockFile], output, TimeSpan.FromMilliseconds(200));

        Assert.Equal(0, exit);
        Assert.Contains("still holds", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("going on without its writes", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_bake_waits_five_seconds_at_most() => Assert.Equal(TimeSpan.FromSeconds(5), WriteLock.MostWait);

    [Fact]
    public void A_wrong_use_says_how_to_use_it()
    {
        var output = new StringWriter();

        var exit = WriteLock.Run([], output);

        Assert.Equal(1, exit);
        Assert.Contains(WriteLock.Usage, output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_stopped_footprints_run_left_beside_the_generated_file_since_it_began_is_deleted_and_nothing_else()
    {
        var generated = Path.Combine(_folder, FootprintCommand.GeneratedFile);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(generated)!); // !: a file's folder
        File.WriteAllText(generated, "footprints: { types: {} }\n");
        var left = Path.Combine(Path.GetDirectoryName(generated)!, ".footprints.yaml.0123abcd.writing"); // !: as above
        File.WriteAllText(left, "half");
        var other = Path.Combine(Path.GetDirectoryName(generated)!, "other.yaml"); // !: as above
        File.WriteAllText(other, "");

        var older = Path.Combine(Path.GetDirectoryName(generated)!, ".footprints.yaml.0000ffff.writing"); // !: as above
        File.WriteAllText(older, "another run's, before");
        var since = DateTime.UtcNow.AddMinutes(-1);
        File.SetLastWriteTimeUtc(older, since.AddMinutes(-1));

        var deleted = FootprintCommand.DeleteLeftovers(_folder, since);

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(left));
        Assert.True(File.Exists(generated));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(older));
    }

    [Fact]
    public void A_file_whose_time_the_file_system_rounded_to_before_the_run_began_is_still_deleted()
    {
        var generated = Path.Combine(_folder, FootprintCommand.GeneratedFile);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(generated)!); // !: a file's folder
        var left = Path.Combine(Path.GetDirectoryName(generated)!, ".footprints.yaml.0123abcd.writing"); // !: as above
        File.WriteAllText(left, "half");
        var since = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(left, since.AddMilliseconds(-500));

        Assert.Equal(1, FootprintCommand.DeleteLeftovers(_folder, since));
        Assert.False(File.Exists(left));
    }

    [Fact]
    public void A_data_folder_without_its_generated_folder_has_nothing_to_delete() =>
        Assert.Equal(0, FootprintCommand.DeleteLeftovers(_folder, DateTime.MinValue));
}

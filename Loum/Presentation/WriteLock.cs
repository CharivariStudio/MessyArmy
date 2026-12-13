using System.Diagnostics;
using System.Globalization;

namespace Loum.Presentation;

/// <summary>
/// The lock that keeps a build from baking the data while an editor tool is writing into it. While an engine's editor
/// has writes to make (a footprint after a scene's save, say), it holds the lock (<see cref="Hold"/>), and the bake
/// waits for it before it reads the data, at most <see cref="MostWait"/>, then bakes on saying so. It's a lock the
/// system holds, never the file's being there: an editor that crashed lets go of it with its process, so a file left
/// behind holds nothing. An editor tool rarely calls it itself: <see cref="DataWrites"/> holds it for its writes.
/// </summary>
/// <remarks>
/// Decision 448. The editor holds <see cref="LockFile"/>, opened alone; the bake waits through the game's program,
/// <c>wait-for-writes</c> (<see cref="Run(IReadOnlyList{string}, TextWriter)"/>), which
/// <c>Loum/Tools/Bake/Bake.targets</c> runs.
/// </remarks>
// D3, D7: a tool's clock and text, never the sim's.
public static class WriteLock
{
    /// <summary>
    /// The command's line in the usage the game's program prints: <c>wait-for-writes &lt;lock file&gt;</c>, what
    /// <see cref="Run(IReadOnlyList{string}, TextWriter)"/> runs.
    /// </summary>
    public const string Usage = "wait-for-writes <lock file>";

    /// <summary>
    /// The lock file, from the project's folder (the bake's working directory, the Godot project's <c>res://</c>):
    /// under <c>artifacts/</c>, which git ignores and nothing reads as data, so neither the data's watchers (the
    /// language server, <c>run --watch</c>) nor Godot's import ever see it come and go. An editor, whose working
    /// directory may be another, makes it absolute before it hands it to <see cref="Hold"/> or
    /// <see cref="DataWrites"/>: in Godot, <c>ProjectSettings.GlobalizePath($"res://{WriteLock.LockFile}")</c>.
    /// </summary>
    /// <remarks><c>Bake.targets</c> names the same path (<c>LoumBakeLock</c>).</remarks>
    public const string LockFile = "artifacts/data-writes.lock";

    /// <summary>
    /// How long the bake waits for the editor's writes before it bakes on without them, 5 s: as long as an editor gives
    /// a save's write.
    /// </summary>
    public static readonly TimeSpan MostWait = TimeSpan.FromSeconds(5);

    // How often a held lock is tried again.
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(50);

    // How long the editor tries to take the lock while a bake looks at it, which takes it for an instant: a save
    // waits no longer when it can't be taken at all.
    private static readonly TimeSpan MostToHold = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Takes the lock at <paramref name="path"/>, held for as long as the stream it gives is open: dispose it once the
    /// writes are done, and the file is deleted as it closes. Null when it couldn't be taken within a fifth of a second
    /// (another editor holds it, or the folder can't be written): write on unheld then. It never throws but for a null
    /// path: whatever else failed, a save goes on.
    /// </summary>
    /// <param name="path">The lock file: <see cref="LockFile"/>, made absolute.</param>
    /// <returns>The open lock file, or null when the lock couldn't be taken.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static FileStream? Hold(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); // !: a file's folder
                return new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.DeleteOnClose
                );
            }
            catch (Exception) // a bake's look at it, for a moment, tried again; else, a save never failed by it
            {
                if (Stopwatch.GetElapsedTime(start) >= MostToHold)
                    return null;
                Thread.Sleep(Retry);
            }
        }
    }

    /// <summary>
    /// Waits until nothing holds the lock at <paramref name="path"/>, at most <paramref name="most"/>, the calling
    /// thread blocked meanwhile: what the bake does before it reads the data.
    /// </summary>
    /// <param name="path">The lock file's path.</param>
    /// <param name="most">The longest to wait: <see cref="TimeSpan.Zero"/> only looks.</param>
    /// <returns>
    /// Whether the lock is free (or there's no file), false when it's still held after <paramref name="most"/>; and how
    /// long it waited.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static (bool Free, TimeSpan Waited) Wait(string path, TimeSpan most)
    {
        ArgumentNullException.ThrowIfNull(path);
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            if (Free(path))
                return (true, Stopwatch.GetElapsedTime(start));
            if (Stopwatch.GetElapsedTime(start) >= most)
                return (false, Stopwatch.GetElapsedTime(start));
            Thread.Sleep(Retry);
        }
    }

    /// <summary>
    /// Runs the <c>wait-for-writes</c> command, for a game's program to offer: waits for the lock file at most
    /// <see cref="MostWait"/>, saying on <paramref name="output"/> how long when it waited, and that the bake goes on
    /// without the writes when the lock is still held.
    /// </summary>
    /// <param name="args">The command's arguments after its name: the lock file, alone.</param>
    /// <param name="output">Where it says what it waited for.</param>
    /// <returns>0 whether or not the lock was let go of, so the bake never fails by it; 1 for a wrong use.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="args"/> or <paramref name="output"/> is null.
    /// </exception>
    public static int Run(IReadOnlyList<string> args, TextWriter output) => Run(args, output, MostWait);

    /// <summary><see cref="Run(IReadOnlyList{string}, TextWriter)"/>, a test giving the wait.</summary>
    internal static int Run(IReadOnlyList<string> args, TextWriter output, TimeSpan most)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args is not [var path])
        {
            output.WriteLine($"usage: {Usage}");
            return 1;
        }
        var (free, waited) = Wait(path, most);
        var seconds = waited.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
        if (!free)
        {
            output.WriteLine(
                $"The editor still holds `{path}` after {seconds} s, writing into the data: going on without its writes; build again once they're done."
            );
        }
        else if (waited >= Retry)
        {
            output.WriteLine($"Waited {seconds} s for the editor's writes into the data (`{path}`).");
        }
        return 0;
    }

    // Whether nothing holds the lock: no file, or one that opens beside others. An open with any sharing conflicts with
    // the editor's, opened alone (on Unix, .NET's flock: shared against its exclusive one); a file being deleted, on
    // Windows, is refused access for the moment it takes, so that counts as held.
    // On Unix the editor's release deletes the file and then closes it: a bake that opened the file just before the
    // delete and takes its flock after the close, while the editor has meanwhile taken a new file's lock, sees free
    // what is held. It takes a release and a take again inside one open, a few microseconds, and costs one bake that
    // reads the data before a save's write lands; comparing the file's id after the open would close it.
    // A file nothing holds, a crashed editor's, is left where it is: deleting it here could delete one an editor has
    // just opened to lock, which would then hold a lock no bake sees.
    private static bool Free(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

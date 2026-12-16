#if TOOLS
using System.Diagnostics;
using System.Text;

namespace Loum.GodotKit.Editor;

/// <summary>
/// The game's program run for a tool (decision 448): Write footprints' <c>footprints</c>, a save's, and Write looks'
/// <c>looks</c>, each as its tool prepared it (<see cref="ProgramRun"/>), its Godot paths made whole on the editor's
/// thread, so that <see cref="Run"/> calls no Godot API and runs on any thread. Stopped at its limit, with its children,
/// what it was writing beside its files deleted.
/// </summary>
internal static class ToolProgram
{
    // How long a program's pipes may stay open once it ended, and how long a stopped one may take to go.
    private static readonly TimeSpan Closing = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The game's program run as <paramref name="run"/> says: its exit code and what it said. Stopped at its limit,
    /// the files it was writing beside its own are deleted (decision 448). It calls no Godot API, so it runs on any
    /// thread.
    /// </summary>
    public static (int Exit, List<string> Lines) Run(ProgramRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var program = run.Program;
        if (program.Length == 0 || !File.Exists(program))
        {
            return (
                1,
                [
                    $"The game's program isn't built{(program.Length == 0 ? "" : $": `{program}`")}. Build the project (Godot's Build, or `dotnet build`), then write again.",
                ]
            );
        }
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = run.Folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        foreach (var argument in run.Arguments)
            start.ArgumentList.Add(argument);
        var started = DateTime.UtcNow;
        using var process =
            Process.Start(start) ?? throw new InvalidOperationException($"`{program}` couldn't be started.");
        // The limit runs from here: the input is fed on a task of its own, since a pipe holds a few kilobytes and a
        // program that never reads it would block a write here for ever.
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        var feed = Task.Run(() =>
        {
            try
            {
                process.StandardInput.BaseStream.Write(run.Input);
                process.StandardInput.Close();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) // it stopped before reading it
            { }
        });
        if (!process.WaitForExit(run.Limit))
            return (1, Stopped(process, run, started));
        var lines = new List<string>();
        // Its output ends when its pipes close; a child it left running may hold them: what came is said.
        try
        {
            _ = Task.WhenAll(output, errors, feed).Wait(Closing);
        }
        catch (AggregateException) // a stream that failed: what the others said is said
        { }
        if (!output.IsCompleted || !errors.IsCompleted)
        {
            lines.Add(
                $"`{program}` ended, but its output stayed open {Closing.TotalSeconds} s: what it said there is left out."
            );
        }
        else if (!feed.IsCompleted)
        {
            lines.Add($"`{program}` ended, but its input stayed open {Closing.TotalSeconds} s.");
        }
        foreach (var text in new[] { output, errors })
        {
            if (!text.IsCompletedSuccessfully)
                continue;
            foreach (var line in text.Result.Split('\n'))
            {
                if (line.TrimEnd('\r') is { Length: > 0 } said)
                    lines.Add(said);
            }
        }
        return (process.ExitCode, lines);
    }

    // A program at its limit stopped, with its children, waited for a while, and what it was writing beside its files
    // deleted (decision 448): said as stopped whatever of that fails, a failure as a further line.
    private static List<string> Stopped(Process process, ProgramRun run, DateTime started)
    {
        var lines = new List<string>
        {
            $"`{run.Program}` took more than {run.Limit.TotalSeconds} s, and was stopped: see what it wrote with git.",
        };
        var gone = false;
        try
        {
            process.Kill(entireProcessTree: true);
            // Bounded, as a child that escaped could hold its pipes.
            gone = process.WaitForExit(Closing);
            // The feed's write, blocked on a pipe nothing reads any more, ends (its ObjectDisposedException caught).
            process.StandardInput.BaseStream.Dispose();
        }
        catch (Exception e) // whatever failed, it was stopped at its limit, and that's said first
        {
            lines.Add($"Stopping it failed: {e.Message}");
        }
        if (!gone)
        {
            lines.Add($"It hadn't ended {Closing.TotalSeconds} s after it was stopped: what it was writing is left.");
            return lines;
        }
        try
        {
            _ = run.Leftovers(started); // gone, so never under it: its own cleanup never ran
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lines.Add($"What it was writing beside its files couldn't be deleted: {e.Message}");
        }
        return lines;
    }
}

/// <summary>
/// A run of the game's program as a tool prepared it: the <paramref name="Program"/>, started in the project's
/// <paramref name="Folder"/> with its <paramref name="Arguments"/>, its whole paths among them, given the
/// <paramref name="Input"/> on its standard input (empty for none), never changed after, and stopped after
/// <paramref name="Limit"/>, what it was writing beside its files then deleted by <paramref name="Leftovers"/>, from
/// its start, as its command knows them.
/// </summary>
internal sealed record ProgramRun(
    string Program,
    string Folder,
    IReadOnlyList<string> Arguments,
    byte[] Input,
    TimeSpan Limit,
    Func<DateTime, int> Leftovers
);
#endif

using Loum.Interop;
using Loum.Tests.Support;
#if LOUM_PROFILE
using System.Diagnostics;
#endif

namespace Loum.Tests.Interop;

/// <summary>
/// Tracy's side of the library (decisions 369 to 373): locations made once, zones nested on a
/// thread's bounded stack, frames, plots and threads' names in the Profile build;
/// <see cref="LoumStatus.Unavailable"/> in every other.
/// </summary>
public sealed unsafe class ProfileTests
{
    private static LoumStatus Location(ReadOnlySpan<byte> name, out ulong location)
    {
        ulong made = 0;
        LoumStatus status;
        fixed (byte* n = name)
        {
            status = RawNative.loum_profile_location(n, name.Length, &made);
        }
        location = made;
        return status;
    }

    private static LoumStatus Named(ReadOnlySpan<byte> name)
    {
        fixed (byte* n = name)
        {
            return RawNative.loum_profile_thread_name(n, name.Length);
        }
    }

    [Fact]
    public void The_native_side_times_zones_in_the_profile_build_only()
    {
#if LOUM_PROFILE
        Assert.Equal(LoumStatus.Ok, Location("Probe zone"u8, out var first));
        Assert.Equal(LoumStatus.Ok, Location("Probe zone"u8, out var again));
        Assert.Equal(first, again); // the same name, the same location
        Assert.Equal(LoumStatus.Ok, Location("Another probe zone"u8, out var other));
        Assert.NotEqual(first, other);
        var longest = new byte[Native.ProfileMaxName];
        Array.Fill(longest, (byte)'a');
        Assert.Equal(LoumStatus.Ok, Location(longest, out _)); // as long as a name may be
        Assert.Equal(LoumStatus.BadArgument, Location([.. longest, (byte)'a'], out _));
        fixed (byte* n = "x"u8)
        {
            ulong none = 0;
            Assert.Equal(LoumStatus.BadArgument, RawNative.loum_profile_location(n, 0, &none)); // empty
            Assert.Equal(LoumStatus.BadArgument, Location("a\0b"u8, out _)); // Tracy reads C strings
        }
        ulong ignored = 0;
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_profile_location(null, 4, &ignored));
        fixed (byte* n = "Probe zone"u8)
        {
            Assert.Equal(LoumStatus.BadArgument, RawNative.loum_profile_location(n, 10, null));
        }

        // A thread's zones nest, at most LOUM_PROFILE_MAX_DEPTH deep, and end innermost first.
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_profile_zone_begin(ulong.MaxValue));
        Assert.Equal(LoumStatus.NotFound, RawNative.loum_profile_zone_end());
        for (var depth = 0; depth < Native.ProfileMaxDepth; depth++)
            Assert.Equal(LoumStatus.Ok, RawNative.loum_profile_zone_begin(first));
        Assert.Equal(LoumStatus.TooDeep, RawNative.loum_profile_zone_begin(first));
        for (var depth = 0; depth < Native.ProfileMaxDepth; depth++)
            Assert.Equal(LoumStatus.Ok, RawNative.loum_profile_zone_end());
        Assert.Equal(LoumStatus.NotFound, RawNative.loum_profile_zone_end());

        Assert.Equal(LoumStatus.Ok, RawNative.loum_profile_frame());
        Assert.Equal(LoumStatus.Ok, RawNative.loum_profile_plot(first, 42));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_profile_plot(ulong.MaxValue, 42));
        Assert.Equal(LoumStatus.Ok, Named("Probe thread"u8));
        Assert.Equal(LoumStatus.BadArgument, Named([]));
#else
        // Decision 369: Tracy is the Profile build's.
        Assert.Equal(LoumStatus.Unavailable, Location("Probe zone"u8, out _));
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_profile_zone_begin(0));
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_profile_zone_end());
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_profile_frame());
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_profile_plot(0, 42));
        Assert.Equal(LoumStatus.Unavailable, Named("Probe thread"u8));
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_profile_stop());
#endif
    }

#if LOUM_PROFILE
    [Fact]
    public void The_profile_library_has_no_crash_handler_of_tracys()
    {
        // TRACY_NO_CRASH_HANDLER: Tracy installs its handler as a viewer connects, taking .NET's own
        // SIGSEGV (its null references) for a crash and aborting the run being profiled. Built
        // without it, the library holds none of it. Windows' handler is an unhandled-exception filter
        // instead. Each is known by a text of Tracy's own, in the library whichever debug information
        // it's built with (symbols are in a PDB on Windows): there, the filter's first report. The
        // text is looked for in Tracy's source too: reworded by an upgrade, it would prove nothing.
        var file = LoumNative.FileName;
        var library = File.ReadAllBytes(Path.Combine(Repository.NativeFolder, file));
        var crashHandlerText = OperatingSystem.IsWindows()
            ? "Exception EXCEPTION_ACCESS_VIOLATION"
            : "TracyCrashHandler";
        var client = Path.Combine(Repository.Root, "Loum", "Native", "extern", "tracy", "public", "client");

        Assert.Contains(
            crashHandlerText,
            File.ReadAllText(Path.Combine(client, "TracyProfiler.cpp")),
            StringComparison.Ordinal
        );
        Assert.True(library.AsSpan().IndexOf("Tracy Profiler"u8) >= 0, $"{file} has no Tracy");
        Assert.True(
            library.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(crashHandlerText)) < 0,
            $"{file} has Tracy's crash handler"
        );
    }
#endif

    [Fact]
    public void A_zone_never_opened_on_this_thread_isnt_ended_by_another_threads()
    {
        // Each thread's zones are its own: one begun here isn't another thread's to end.
#if LOUM_PROFILE
        Assert.Equal(LoumStatus.Ok, Location("Probe threads"u8, out var location));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_profile_zone_begin(location));
        var elsewhere = LoumStatus.Ok;
        var thread = new Thread(() => elsewhere = RawNative.loum_profile_zone_end());
        thread.Start();
        thread.Join();

        Assert.Equal(LoumStatus.NotFound, elsewhere);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_profile_zone_end());
#else
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_profile_zone_end());
#endif
    }
}

/// <summary>A location past the last one made isn't one: alone, so no other test makes it meanwhile.</summary>
[Collection(AllocationGuardCollection.Name)]
public sealed unsafe class ProfileBoundTests
{
    [Fact]
    public void A_location_past_the_last_made_is_none()
    {
#if LOUM_PROFILE
        ulong location = 0;
        var name = System.Text.Encoding.UTF8.GetBytes($"Probe bound {Guid.NewGuid():N}"); // made now: the last
        fixed (byte* n = name)
        {
            Assert.Equal(LoumStatus.Ok, RawNative.loum_profile_location(n, name.Length, &location));
        }

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_profile_zone_begin(location + 1));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_profile_plot(location + 1, 1));
#else
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_profile_zone_begin(1));
#endif
    }
}

#if LOUM_PROFILE
/// <summary>A process's exit stops Tracy (decision 369): apart, since a test in an unsafe class can't await.</summary>
public sealed class ProfileExitTests
{
    [Fact]
    public async Task Tracy_is_stopped_as_the_process_exits()
    {
        // Decision 369. A test can't call loum_profile_stop here, which would end Tracy for every other
        // test in this process, nor watch its own exit: so this assembly runs as a program of its own
        // (Support/ExitProbe.cs). Its handler runs after Tracy's, and reads whether Tracy has stopped.
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } set ? set : "dotnet";
        var info = new ProcessStartInfo(host, [typeof(ProfileTests).Assembly.Location, ExitProbe.Argument])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(info)!; // !: null only when UseShellExecute reuses a process, off here
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token); // both at once: a full pipe would block
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            Assert.Fail("A process exiting with Tracy on ran over a minute.");
        }

        Assert.True(process.ExitCode == 0, $"It exited with {process.ExitCode}:\n{await output}{await errors}");
        Assert.Equal(nameof(LoumStatus.Ok), (await output).Trim()); // NotFound: Tracy still ran
    }
}
#endif

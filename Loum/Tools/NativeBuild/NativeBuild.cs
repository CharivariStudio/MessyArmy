// One native build at a time in a build folder (#182). Ninja has no lock of its own: two runs in
// one folder, or a run cut off mid-write, can leave its deps log (.ninja_deps) truncated, and from
// then on every build recompiles the same files. Every build in one checkout shares the folder:
// Godot's, Rider's, the terminal's. So LoumBuildNative (Loum/Native/Native.targets) holds this
// lock around CMake's configure and build steps: a second build waits for the first. The lock is a
// file opened with FileShare.None, which the OS releases when its process ends, so a killed build
// never leaves it held; MSBuild disposes it at the end of the build (RegisterTaskObject), failed
// or cancelled. It runs as an MSBuild step, compiled against .NET Standard; the tests compile the
// lock without its tasks (LOUM_NATIVE_BUILD_TESTS).

#nullable enable

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Loum.Build;

/// <summary>The lock on a native build folder: one holder at a time, across processes.</summary>
internal static class NativeBuildLock
{
    /// <summary>
    /// Opens <paramref name="path"/> for this build alone, waiting while another holds it:
    /// <paramref name="waiting"/> is called once, when the wait begins. Returns null if
    /// <paramref name="cancelled"/> says so first.
    /// </summary>
    public static FileStream? Wait(string path, Action waiting, Func<bool> cancelled)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); // !: a file's full path has a folder
        var told = false;
        while (!cancelled())
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e) when (IsHeld(e))
            {
                if (!told)
                    waiting();
                told = true;
                Thread.Sleep(200);
            }
        }
        return null;
    }

    // Held elsewhere: Windows' sharing violation, or flock's EWOULDBLOCK (11 on Linux, 35 on macOS).
    private static bool IsHeld(IOException e) =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? e.HResult == unchecked((int)0x80070020)
            : e.HResult is 11 or 35;
}

#if !LOUM_NATIVE_BUILD_TESTS
/// <summary>Takes the native build folder's lock until <see cref="LoumNativeUnlock"/> or the build's end.</summary>
public sealed class LoumNativeLock : Microsoft.Build.Utilities.Task, Microsoft.Build.Framework.ICancelableTask
{
    private volatile bool _cancelled;

    /// <summary>The lock file, in the build folder.</summary>
    [Microsoft.Build.Framework.Required]
    public string LockFile { get; set; } = "";

    public void Cancel() => _cancelled = true;

    public override bool Execute()
    {
        var held = NativeBuildLock.Wait(
            LockFile,
            () =>
                Log.LogMessage(
                    Microsoft.Build.Framework.MessageImportance.High,
                    "loum_native: another build is building the native library in this folder: waiting for it"
                ),
            () => _cancelled
        );
        if (held is null)
            return false;
        // Disposed by MSBuild at the build's end if LoumNativeUnlock never runs (a cancelled build).
        BuildEngine4.RegisterTaskObject(
            Key(LockFile),
            held,
            Microsoft.Build.Framework.RegisteredTaskObjectLifetime.Build,
            allowEarlyCollection: false
        );
        return true;
    }

    internal static string Key(string lockFile) => "loum_native.lock:" + Path.GetFullPath(lockFile);
}

/// <summary>Lets go of the lock <see cref="LoumNativeLock"/> took.</summary>
public sealed class LoumNativeUnlock : Microsoft.Build.Utilities.Task
{
    /// <summary>The lock file <see cref="LoumNativeLock"/> was given.</summary>
    [Microsoft.Build.Framework.Required]
    public string LockFile { get; set; } = "";

    public override bool Execute()
    {
        var held = BuildEngine4.UnregisterTaskObject(
            LoumNativeLock.Key(LockFile),
            Microsoft.Build.Framework.RegisteredTaskObjectLifetime.Build
        );
        (held as IDisposable)?.Dispose();
        return true;
    }
}
#endif

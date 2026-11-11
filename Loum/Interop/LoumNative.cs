using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: DisableRuntimeMarshalling] // every native call passes blittable types only

namespace Loum.Interop;

/// <summary>
/// Finds and loads <c>loum_native</c>, the one native library (the Flecs layer and every kernel).
/// .NET allows one import resolver per assembly, so this is it: hosts say where the library is
/// with <see cref="SetDirectory"/> instead of installing their own.
/// </summary>
public static class LoumNative
{
    /// <summary>The <c>LOUM_ABI_VERSION</c> of <c>loum_native.h</c> this code was built with (generated, decision 58).</summary>
    internal const int AbiVersion = Native.AbiVersion;

    internal const string Library = "loum_native";

    /// <summary>Overrides every other location (the coverage build, a debug build of the library).</summary>
    internal const string DirectoryVariable = "LOUM_NATIVE_DIR";

    private static string? _directory;
    private static bool _checked;

    // The resolver's first answer, kept (#120): .NET asks for the library once per import, at its first call, and
    // again when its JIT installs optimised code with the import inlined (tier 1, a loop replaced on the stack), on
    // the thread that runs it, inside a tick. The search in Resolve allocates (the variable, the paths, the
    // iterator), so it runs once a process (decision 49); what .NET itself allocates to ask (the name it passes)
    // stays.
    private static IntPtr _answer;
    private static bool _answered;

    internal static string FileName =>
        OperatingSystem.IsWindows() ? "loum_native.dll"
        : OperatingSystem.IsMacOS() ? "loum_native.dylib"
        : "loum_native.so";

    /// <summary>Where the host keeps the library (Godot's export folder). Call before the first world.</summary>
    /// <exception cref="InvalidOperationException">The library is loaded already, from elsewhere.</exception>
    public static void SetDirectory(string directory)
    {
        // The same folder again is fine (a scene reloaded); another, once an import is bound, would never be read.
        if (Volatile.Read(ref _answered) && !string.Equals(directory, _directory, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{FileName} is already loaded: call SetDirectory before the first world."
            );
        }
        _directory = directory;
    }

    /// <summary>Called by <see cref="Native"/>'s static constructor, so before any native call.</summary>
    internal static void InstallResolver() => InstallResolver(typeof(LoumNative).Assembly);

    /// <summary>The same resolver for another assembly's imports: the tests' raw mirror of the ABI.</summary>
    internal static void InstallResolver(Assembly assembly) => NativeLibrary.SetDllImportResolver(assembly, Resolve);

    /// <summary>
    /// Checks once that the loaded library is the one this code expects, so a stale library fails
    /// here with a clear message instead of crashing on a changed struct.
    /// </summary>
    internal static void EnsureCompatible()
    {
        if (_checked)
            return;
        var version = Native.loum_abi_version();
        if (version != AbiVersion)
        {
            throw new InvalidOperationException(
                $"{FileName} has ABI version {version}, but Loum expects {AbiVersion}: the library is "
                    + "stale or newer than this code. Rebuild with `dotnet build`."
            );
        }

        _checked = true;
    }

    /// <summary>The folders tried in order before .NET's default probing.</summary>
    internal static IEnumerable<string> Candidates(string? variable, string? hostDirectory)
    {
        if (!string.IsNullOrEmpty(variable))
            yield return variable;
        if (!string.IsNullOrEmpty(hostDirectory))
            yield return hostDirectory;
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Library)
            return IntPtr.Zero;
        if (Volatile.Read(ref _answered))
            return _answer;

        var variable = Environment.GetEnvironmentVariable(DirectoryVariable);
        foreach (var directory in Candidates(variable, _directory))
        {
            var path = Path.Combine(directory, FileName);
            if (NativeLibrary.TryLoad(path, out var handle))
                return Answer(handle);
            if (directory == variable)
                throw new DllNotFoundException($"{DirectoryVariable} is set but {path} can't be loaded.");
        }
        return Answer(IntPtr.Zero); // .NET's default probing: next to the assembly (tests, the CLI)
    }

    // Two threads binding an import each at once find the same answer: the order of the writes is what matters.
    private static IntPtr Answer(IntPtr handle)
    {
        _answer = handle;
        Volatile.Write(ref _answered, true);
        return handle;
    }
}

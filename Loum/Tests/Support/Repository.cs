using Loum.Interop;

namespace Loum.Tests.Support;

/// <summary>The repository's files and the native library under test, for tests that check sources, headers and what ships.</summary>
internal static class Repository
{
    /// <summary>The folder holding Messy.slnx, found from the test's own folder.</summary>
    internal static string Root { get; } = FindRoot();

    /// <summary>
    /// The library under test's folder: <c>LOUM_NATIVE_DIR</c>'s when set (the sanitized and coverage
    /// runs point it at their build), else the copy beside the tests, from the same preset.
    /// </summary>
    internal static string NativeFolder =>
        Environment.GetEnvironmentVariable(LoumNative.DirectoryVariable) is { Length: > 0 } set
            ? set
            : AppContext.BaseDirectory;

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Messy.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException("No Messy.slnx above the test's folder.");
    }
}

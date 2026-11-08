using System.Runtime.InteropServices;

namespace Loum.Interop;

/// <summary>
/// <c>loum_profile.h</c>: Tracy, in the Profile build (decisions 369 to 373). Every one is
/// <see cref="LoumStatus.Unavailable"/> in any other build, where Loum never calls them.
/// </summary>
internal static partial class Native
{
    /// <summary>The location named <paramref name="name"/> (UTF-8), made the first time.</summary>
    internal static LoumStatus ProfileLocation(ReadOnlySpan<byte> name, out ulong location) =>
        loum_profile_location(name, name.Length, out location);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_profile_location(
        ReadOnlySpan<byte> name,
        int nameLength,
        out ulong location
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_zone_begin(ulong location);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_zone_end();

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_frame();

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_plot(ulong location, long value);

    /// <summary>This thread's name in Tracy (UTF-8).</summary>
    internal static LoumStatus ProfileThreadName(ReadOnlySpan<byte> name) =>
        loum_profile_thread_name(name, name.Length);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_profile_thread_name(ReadOnlySpan<byte> name, int nameLength);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_stop();
}

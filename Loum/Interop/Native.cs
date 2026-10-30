using System.Runtime.InteropServices;

namespace Loum.Interop;

/// <summary>
/// Every function of <c>loum_native</c>, under its C name so a call can be found in the headers.
/// One file per header: this one is <c>loum_native.h</c>.
/// </summary>
internal static unsafe partial class Native
{
    // Runs once, before the first call to any function below: the library is then found by our
    // resolver, never by chance.
    static Native() => LoumNative.InstallResolver();

    [LibraryImport(LoumNative.Library)]
    internal static partial int loum_abi_version();

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_native_allocations(long* count);
}

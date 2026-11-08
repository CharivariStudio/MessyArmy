#if LOUM_PROFILE
using Loum.Core;
#endif

namespace Loum.Tests.Support;

/// <summary>
/// This assembly run as a program of its own, by a test that needs a process to itself: a process's
/// exit, which no test can watch from inside (<c>ProfileExitTests</c>). The test runner never calls it.
/// </summary>
internal static class ExitProbe
{
    /// <summary>The argument that asks for the probe.</summary>
    internal const string Argument = "tracy-exit-probe";

    private static void Main(string[] args)
    {
#if LOUM_PROFILE
        if (args is not [Argument])
            return;
        _ = Tracy.Location("Probe exit"); // Tracy first used: its handler registered
        // Handlers run in the order they're added, so Tracy's has run: with none open, ending a zone
        // is refused while Tracy runs, and does nothing once it has stopped (profile_tests.cpp).
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Console.WriteLine(RawNative.loum_profile_zone_end());
#else
        _ = args;
#endif
    }
}

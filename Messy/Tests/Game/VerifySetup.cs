using System.Runtime.CompilerServices;

namespace Messy.Tests.Game;

/// <summary>Verify's setup for this assembly, run once when it loads.</summary>
public static class VerifySetup
{
    /// <summary>Keeps the snapshots in Snapshots/.</summary>
    [ModuleInitializer]
    public static void Initialize() => Verifier.UseProjectRelativeDirectory("Snapshots");
}

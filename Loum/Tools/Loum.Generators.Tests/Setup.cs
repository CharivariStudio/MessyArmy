using System.Runtime.CompilerServices;
using VerifyTests;

namespace Loum.Generators.Tests;

/// <summary>Verify's setup for this assembly, run once when it loads.</summary>
public static class Setup
{
    /// <summary>Lets Verify read generator results, and keeps the snapshots in Snapshots/.</summary>
    [ModuleInitializer]
    public static void Initialize()
    {
        VerifySourceGenerators.Initialize();
        Verifier.UseProjectRelativeDirectory("Snapshots");
    }
}

using System.Runtime.CompilerServices;
using EmptyFiles;

namespace Loum.Tests.Save;

/// <summary>Verify's setup for this assembly, run once when it loads.</summary>
public static class VerifySetup
{
    /// <summary>Keeps the snapshots in Snapshots/; a Godot text resource (the looks' <c>.tres</c>, decision 504) is text.</summary>
    [ModuleInitializer]
    public static void Initialize()
    {
        Verifier.UseProjectRelativeDirectory("Snapshots");
        FileExtensions.AddTextExtension("tres");
    }
}

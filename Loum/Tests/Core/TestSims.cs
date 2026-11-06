using Loum.Authoring;
using Loum.Core;

namespace Loum.Tests.Core;

/// <summary>Sims made the one way there is (decision 110): from data loaded with this assembly's LoumGame.Definition.</summary>
internal static class TestSims
{
    private static readonly string Assets = Path.Combine(Path.GetTempPath(), "loum-no-assets"); // never written: no look here has assets

    /// <summary>The smallest data a sim is made with: <c>sim:</c> only.</summary>
    public static GameData Minimal { get; } = Load("sim: { ticks_per_second: 20 }\n");

    /// <summary>A sim of <see cref="Minimal"/> with nothing spawned.</summary>
    public static Sim New(ulong seed = 42) => new(seed, Minimal, SimStart.Empty);

    /// <summary>Data from one file's text, which must have no error.</summary>
    public static GameData Load(string text) => Load([("data.yaml", text)]);

    /// <summary>
    /// Data from several files' text, which must have no error and no warning: a test's data
    /// leaving something out (decision 281) would test less than it says.
    /// </summary>
    public static GameData Load(IReadOnlyList<(string File, string Text)> files)
    {
        var load = GameData.Load(files, LoumGame.Definition, Assets);
        if (load.Data is null || load.Diagnostics.AsValueEnumerable().Any(static d => d.Severity == Severity.Warning))
        {
            throw new InvalidOperationException(
                load.Diagnostics.AsValueEnumerable()
                    .Where(static d => d.Severity != Severity.New)
                    .Select(static d => d.Message)
                    .JoinToString("\n")
            );
        }
        return load.Data;
    }
}

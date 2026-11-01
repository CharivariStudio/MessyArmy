using Loum.Authoring;
using Loum.Values;
using Messy.Game;

namespace Messy.Tests.Data;

/// <summary>The real game data, <c>Messy/Data</c>, read with Messy's declarations.</summary>
public sealed class GameDataFileTests
{
    private static readonly string Root = FindRoot();

    private static readonly DataLoad Load =
        GameData.LoadFolder(Path.Combine(Root, "Messy", "Data"), LoumGame.Definition, Path.Combine(Root, "Messy", "Art"));

    // The repo root, found from the test's folder upward: the data is read where it's written.
    private static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Messy.slnx"))) return folder.FullName;
        throw new InvalidOperationException("Messy.slnx isn't above the test's folder: run the tests from the repo.");
    }

    internal static GameData Data => Load.Data ?? throw new InvalidOperationException(
        "The data has errors: " + string.Join("\n", Load.Diagnostics.Where(d => d.Severity == Severity.Error)));

    [Fact]
    public void The_data_has_no_error_or_warning()
    {
        Assert.DoesNotContain(Load.Diagnostics, d => d.Severity != Severity.New);
    }

    [Fact]
    public void A_goblins_hunger_is_read_in_sim_units()
    {
        Assert.True(Data.TryFind<UnitEntry>("goblin", out var goblin));

        var needs = Data.Entry(goblin).Traits.Keyed<NeedData>();
        var hunger = Assert.Single(needs.ToArray(), need => Data.Key(need.Key) == "hunger").Data;
        Assert.Equal(10_000, hunger.Start);                       // 100 %
        Assert.Equal(new Rate(50, 5 * Data.TicksPerSecond), hunger.Decay);   // 0.5 % every 5s
    }

    [Fact]
    public void Each_faction_recruits_some_units()
    {
        foreach (var faction in Data.Entries<FactionEntry>())
            Assert.NotEqual(0, faction.Recruits.Count);
    }

    [Fact]
    public void Words_not_implemented_yet_are_listed_as_new()
    {
        Assert.Contains(Load.Diagnostics, d => d.Severity == Severity.New && d.Subject == "destructible");
    }
}

using System.Reflection;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Presenter;

/// <summary>
/// The presenter profile's bans of <c>Messy.Game</c>'s state (decision 506, <c>BannedSymbols.Presenter.txt</c>): each
/// names a type or a member Messy.Game has, so renaming one can't leave the presenter free to use it. That the analyzer
/// refuses them is Loum's <c>PresenterBanTests</c>'.
/// </summary>
public sealed class PresenterBansTests
{
    private static readonly string[] Entries =
    [
        .. File.ReadAllLines(
                Path.Combine(GameDataFileTests.Root, "Loum", "Tools", "Loum.Analyzers", "BannedSymbols.Presenter.txt")
            )
            .AsValueEnumerable()
            .Select(static line => line.Split(';')[0])
            .Where(static id => id.Length > 2 && id[2..].StartsWith("Messy.Game.", StringComparison.Ordinal)),
    ];

    [Fact]
    public void The_sim_s_map_its_objects_terrains_and_systems_are_banned()
    {
        Assert.Contains("T:Messy.Game.MessyMap", Entries);
        Assert.Contains("T:Messy.Game.MessyObjects", Entries);
        Assert.Contains("T:Messy.Game.MessyTerrains", Entries);
        Assert.Contains("T:Messy.Game.MessySystems", Entries);
        Assert.Contains("P:Messy.Game.MessyGame.Map", Entries);
    }

    [Fact]
    public void Each_ban_of_messy_game_names_one_of_its_types_or_members()
    {
        var game = typeof(MessyMap).Assembly;
        foreach (var entry in Entries)
        {
            var (kind, name) = (entry[0], entry[2..]);
            if (kind == 'T')
            {
                Assert.True(game.GetType(name) is not null, $"{entry} names no type of Messy.Game.");
                continue;
            }
            var dot = name.LastIndexOf('.');
            var type = game.GetType(name[..dot]);
            Assert.True(type is not null, $"{entry} names no type of Messy.Game.");
            var members = type.GetMember(
                name[(dot + 1)..],
                BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance
            );
            Assert.True(members.Length > 0, $"{entry} names no public member of {type.Name}.");
        }
    }
}

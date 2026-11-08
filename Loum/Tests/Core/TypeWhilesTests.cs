using Loum.Core;
using Loum.Ecs;

namespace Loum.Tests.Core;

/// <summary>
/// The types' side alone (decisions 332 and 333): what passes down from a companion sums each
/// section's <c>shared</c> lines and each holding <c>while</c>'s grant lines once in its chain, as
/// the traits are a union, even with two levels of one section in it (decision 285's case).
/// </summary>
public sealed class TypeWhilesTests
{
    [Fact]
    public void A_sections_lines_and_a_whiles_grant_count_once_in_a_chain()
    {
        using var world = new World();
        LoumComponents.Register(world);
        var companions = new Companions(world, traits: 4, view: 1, scopes: [], whiles: 1, stats: 1);
        world.SealComponents();
        int own = companions.Live.Words,
            holds = companions.Holds.Words;
        Entity[] made = [world.CreateEntity(), world.CreateEntity()];
        var holding = new ulong[holds];
        TraitBits.Set(holding, 0); // the section's `while`, holding on both levels
        foreach (var companion in made)
        {
            world.SetWords(companion, companions.Live, new ulong[own]);
            world.SetWords(companion, companions.Holds, holding);
            world.SetWords(companion, companions.Passed, new ulong[companions.Passed.Words]);
            world.SetWords(companion, companions.PassedMods, new ulong[companions.PassedMods.Words]);
        }
        var types = new TypeWhiles(
            new TypeWhiles.Data(
                made,
                [
                    [0, 1],
                    [1],
                ], // the first `is` the second, both of one section
                new ulong[2 * own],
                new ulong[4 * own], // each trait alone: none included
                new ulong[2 * holds],
                [],
                [null],
                new ulong[own],
                [],
                0,
                new StatMods[2],
                [new StatMods(100, 0, 0, 0, 0, 0, 0, 0)], // the section's block's line
                [0, 0],
                [],
                [
                    [(0, new StatMods(0, 0, 10, 0, 0, 0, 0, 0))],
                ], // the `while`'s grant line
                new ulong[2 * own],
                1,
                own,
                holds,
                [],
                [
                    [],
                    [],
                ]
            ),
            companions,
            viewWords: 1
        );
        var words = new ulong[companions.PassedMods.Words];

        types.Pass(world, first: true);
        world.GetWords(made[0], companions.PassedMods, words);

        Assert.Equal(new StatMods(100, 0, 10, 0, 0, 0, 0, 0), StatMods.Read(words));
    }
}

using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

// Every unit's value of every need, with its SimId: one chunk per need, as a game's system reads them.
[Read<Bounded>("$need"), Read<SimId>]
public readonly partial struct NeedValuesQuery;

/// <summary>The real data, built into a sim and started with two factions (decisions 73 to 75, 105, 112).</summary>
public sealed class MessyStartTests
{
    // Looks into the sim as a system does: the units, their SimIds, and the values they started with.
    private sealed class Census(SystemSetup setup) : ISystem
    {
        private readonly NeedValuesQuery _needs = NeedValuesQuery.Build(setup.World);

        public List<Entity> Units { get; } = [];

        public List<long> Values { get; } = [];

        public List<long> Ids { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var chunk in _needs.Chunks)
            {
                Units.AddRange(chunk.Entities);
                foreach (var id in chunk.SimId)
                    Ids.Add(id.Value);
                foreach (var need in chunk.Bounded)
                    Values.Add(need.Value);
            }
        }
    }

    private static GameData Data => GameDataFileTests.Data;

    private static Id<FactionEntry> Faction(EntryKey<FactionEntry> key) => Data.Id(key);

    // The units and their need values, in the world's order, after one tick.
    private static Census Run(IReadOnlySet<Id<FactionEntry>> factions) => Run(Data, factions);

    private static Census Run(GameData data, IReadOnlySet<Id<FactionEntry>> factions)
    {
        using var sim = new Sim(42, data, MessyStart.Of(data, factions));
        Census? census = null;
        sim.Add(setup => census = new Census(setup));
        sim.Step();
        Assert.NotNull(census);
        return census;
    }

    [Fact]
    public void The_picked_factions_start_with_their_recruits_and_each_unit_with_its_needs()
    {
        var recruits =
            Data.Entry(Faction(Factions.Goblin)).Recruits.Items.AsValueEnumerable().Sum(r => r.Value)
            + Data.Entry(Faction(Factions.Orc)).Recruits.Items.AsValueEnumerable().Sum(r => r.Value);

        var census = Run(new HashSet<Id<FactionEntry>> { Faction(Factions.Goblin), Faction(Factions.Orc) });

        Assert.Equal(recruits, census.Units.AsValueEnumerable().Distinct().Count());
        Assert.Equal( // every recruit's SimId, 1 to the last, none twice (decision 139)
            ValueEnumerable.Range(1, (int)recruits).Select(static id => (long)id).ToArray(),
            census.Ids.AsValueEnumerable().Distinct().Order().ToArray()
        );
        Assert.Contains(10_000L, census.Values); // hunger starts at 100 %
        Assert.Contains(5_000L, census.Values); // happiness at 50 %
    }

    [Fact]
    public void The_order_the_factions_are_picked_in_changes_nothing()
    {
        // Goblins and skeletons start with different needs, so the world's order of values tells them apart.
        var one = Run(new HashSet<Id<FactionEntry>> { Faction(Factions.Goblin), Faction(Factions.Skeleton) });
        var other = Run(new HashSet<Id<FactionEntry>> { Faction(Factions.Skeleton), Faction(Factions.Goblin) });

        Assert.Equal(one.Values, other.Values);
        Assert.Equal(one.Units, other.Units);
        Assert.Equal(one.Ids, other.Ids);
    }

    [Fact]
    public void Too_few_factions_are_refused()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            MessyStart.Of(Data, new HashSet<Id<FactionEntry>> { Faction(Factions.Goblin) })
        );

        Assert.StartsWith("Pick 2 factions (`start.factions`): 1 is picked.", error.Message);
    }

    [Fact]
    public void Too_many_factions_are_refused()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            MessyStart.Of(
                Data,
                new HashSet<Id<FactionEntry>>
                {
                    Faction(Factions.Goblin),
                    Faction(Factions.Orc),
                    Faction(Factions.Troll),
                }
            )
        );

        Assert.StartsWith("Pick 2 factions (`start.factions`): 3 are picked.", error.Message);
    }

    [Fact]
    public void A_faction_of_another_load_is_refused()
    {
        var other = GameData
            .LoadFolder(
                GameDataFileTests.Folder,
                LoumGame.Definition,
                Path.Combine(GameDataFileTests.Root, "Messy", "Art")
            )
            .Data;
        Assert.NotNull(other);

        var error = Assert.Throws<ArgumentException>(() =>
            MessyStart.Of(Data, new HashSet<Id<FactionEntry>> { Faction(Factions.Goblin), other.Id(Factions.Orc) })
        );

        Assert.StartsWith("A picked faction isn't one of this data's", error.Message);
    }

    // Equal by place: what a set of its own could do with another load's ids.
    private sealed class ByPlace : IEqualityComparer<Id<FactionEntry>>
    {
        public bool Equals(Id<FactionEntry>? x, Id<FactionEntry>? y) => x?.GetHashCode() == y?.GetHashCode();

        public int GetHashCode(Id<FactionEntry> id) => id.GetHashCode();
    }

    [Fact]
    public void A_sets_own_comparer_cant_pass_another_loads_faction_for_this_ones()
    {
        var other = GameData
            .LoadFolder(
                GameDataFileTests.Folder,
                LoumGame.Definition,
                Path.Combine(GameDataFileTests.Root, "Messy", "Art")
            )
            .Data;
        Assert.NotNull(other);

        Assert.Throws<ArgumentException>(() =>
            MessyStart.Of(
                Data,
                new HashSet<Id<FactionEntry>>(new ByPlace()) { Faction(Factions.Goblin), other.Id(Factions.Orc) }
            )
        );
    }

    [Fact]
    public void A_null_pick_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            MessyStart.Of(Data, new HashSet<Id<FactionEntry>> { Faction(Factions.Goblin), null! })
        );

        Assert.StartsWith("A picked faction isn't one of this data's", error.Message);
    }

    [Fact]
    public void The_real_data_written_backwards_over_many_files_starts_the_same_world()
    {
        var folder = Directory.CreateTempSubdirectory("messy-order-");
        try
        {
            var files = Directory.GetFiles(GameDataFileTests.Folder, "*.yaml", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.Ordinal);
            var sections = new List<string>();
            var reordered = false;
            foreach (var file in files)
            {
                var lines = File.ReadAllLines(file);
                var cut = GameDataFileTests.Sections(lines, backwards: true);
                // A file whose sections each hold one entry, `types:` alone, has nothing to reorder (decision 70's split).
                reordered |= !GameDataFileTests
                    .Sections(lines, backwards: false)
                    .AsValueEnumerable()
                    .SequenceEqual(cut);
                sections.AddRange(cut);
            }
            Assert.True(reordered, "The cut reordered no file's blocks."); // the cut does reorder
            for (var i = 0; i < sections.Count; i++)
                File.WriteAllText(Path.Combine(folder.FullName, $"{sections.Count - i:D3}.yaml"), sections[i]); // the files' order backwards too
            var load = GameData.LoadFolder(
                folder.FullName,
                LoumGame.Definition,
                Path.Combine(GameDataFileTests.Root, "Messy", "Art")
            );
            var backwards =
                load.Data
                ?? throw new InvalidOperationException(
                    "The data written backwards has errors: "
                        + load.Diagnostics.AsValueEnumerable()
                            .Where(d => d.Severity == Severity.Error)
                            .JoinToString("\n")
                );

            Assert.Equal(Data.Dump(), backwards.Dump());
            var one = Run(new HashSet<Id<FactionEntry>> { Faction(Factions.Goblin), Faction(Factions.Skeleton) });
            var other = Run(
                backwards,
                new HashSet<Id<FactionEntry>> { backwards.Id(Factions.Goblin), backwards.Id(Factions.Skeleton) }
            );
            Assert.Equal(one.Values, other.Values);
            Assert.Equal(one.Units, other.Units);
            Assert.Equal(one.Ids, other.Ids);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void The_baked_content_starts_the_same_world_as_the_YAML()
    {
        var baked = Messy.Content.BakedContent.Data;

        var one = Run(new HashSet<Id<FactionEntry>> { Faction(Factions.Goblin), Faction(Factions.Skeleton) });
        var other = Run(
            baked,
            new HashSet<Id<FactionEntry>> { baked.Id(Factions.Goblin), baked.Id(Factions.Skeleton) }
        );

        Assert.Equal(one.Values, other.Values);
        Assert.Equal(one.Units, other.Units);
        Assert.Equal(one.Ids, other.Ids);
    }
}

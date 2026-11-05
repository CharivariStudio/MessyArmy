using Loum.Generators.Components;
using Loum.Generators.Data;

namespace Loum.Generators.Tests;

/// <summary>
/// The data generator's output for each kind of field, the assembly's list, and each of its
/// errors. The snapshots are in Snapshots/DataGeneratorTests.*.verified.*.
/// </summary>
public sealed class DataGeneratorTests
{
    // Every kind of field, in two files: a section that spawns with a check, a one-block section,
    // two words, one with a Bake.
    private static readonly string[] AcceptedShapes =
    [
        """
            using Loum.Authoring;
            using Loum.Values;
            namespace Game.Rules;
            [Section("map_objects", Spawns = true)]
            public partial struct MapObjectEntry
            {
                public Id<FactionEntry> Is;
                public Words Traits;
                public Id<FactionEntry>? Owner;
                [Count(Min = 1)] public IdMap<MapObjectEntry, long>? Drops;
                [Count(Min = 0, Max = 9, Exclusive = true)] public long Size;
                [Percent] public long? Chance;
                public Stat? Mood;
                [Percent(Min = 0, Max = 100)] public NameMap Levels;
                public const int NotData = 3;
                public static long AlsoNotData;
                private static void Check(in MapObjectEntry entry, Id<MapObjectEntry> self, DataCheck check) { }
            }
            [Section("factions", Scope = "faction")] public partial struct FactionEntry { public Words? Traits; }
            [Section("sim_rules", Single = true)] public partial struct SimRuleSettings { [Count] public long Speed; }
            [Section("status")] public partial struct StatusEntry { }   // already singular: kept, not StatuEntry
            """,
        """
            using Loum.Authoring;
            using Loum.Values;
            namespace Game.Rules;
            [Word("needs", KeyedBy = "need", On = [typeof(MapObjectEntry)])]
            public partial struct NeedData
            {
                [Percent(Min = 0, Max = 100)] public long Start;
                [Rate(UnitKind.Percent, Min = 0)] public Rate? Decay;
                [Decimal(Min = -5, Max = 100)] public long? Level;
                [Decimal] public NameMap? Marks;
                [Rate(UnitKind.Decimal)] public Rate? Drift;
                public bool? Shown;
                public bool Kept;
                private static void Bake(in NeedData need, WordBake bake) { }
            }
            [Word("glows", On = [typeof(MapObjectEntry), typeof(FactionEntry)])]
            public partial struct GlowData { [Count] public long LightRadius; }
            """,
    ];

    [Fact]
    public Task Each_declaration_gets_its_field_list_and_the_assembly_its_list() =>
        Verify(Generate.Run(new DataGenerator(), AcceptedShapes));

    [Fact]
    public void The_generated_code_compiles()
    {
        // With the components generator, as a build runs both: LoumGame uses its LoumComponents.
        var (files, problems) = Generate.CompileWithOutput(
            [new DataGenerator(), new ComponentsGenerator()],
            AcceptedShapes
        );
        Assert.Equal(9, files); // six declarations, the list, the game, the components
        Assert.Empty(problems);
    }

    [Fact]
    public void Only_an_entry_of_a_section_that_spawns_can_be_in_a_start()
    {
        var (_, problems) = Generate.CompileWithOutput(
            [new DataGenerator(), new ComponentsGenerator()],
            """
            using Loum.Authoring;
            using Loum.Core;
            namespace Game.Rules;
            [Section("factions")] public partial struct FactionEntry { }
            [Section("units", Spawns = true)] public partial struct UnitEntry { public Id<FactionEntry> Is; }
            public static class Starts
            {
                public static SimStart Of(Id<UnitEntry> unit, Id<FactionEntry> faction) =>
                    SimStart.Empty.Spawn(unit, 5).Spawn(faction, 5);
            }
            """
        );

        var problem = Assert.Single(problems);
        Assert.Equal("CS0315", problem.Id); // FactionEntry isn't ISpawnData<FactionEntry> (decision 109)
        Assert.Equal(8, problem.Location.GetLineSpan().StartLinePosition.Line); // the Spawn(faction, 5) line, from 0
    }

    [Fact]
    public Task An_assembly_without_declarations_gets_nothing() =>
        Verify(Generate.Run(new DataGenerator(), "namespace Game.Rules; public struct NotData { }"));

    [Fact]
    public Task Each_broken_rule_of_a_declaration_is_an_error_on_it_and_it_is_left_out() =>
        Verify(
            Generate.Run(
                new DataGenerator(),
                """
                using Loum.Authoring;
                namespace Game.Rules;
                [Section("units")] public struct UnitEntry { }                         // not partial
                [Section("units")] public partial record struct UnitRecordEntry { }    // a record, and misnamed
                public partial class Outer { [Section("inner")] public partial struct InnerEntry { } }
                [Section("Bad-Key")] public partial struct BadEntry { }
                [Section("goblins")] public partial struct OrcEntry { }
                [Section("trolls")] public partial struct TrollsEntry { }             // one name per key: the singular
                [Word("needs")] public partial struct NeedData { }                     // no On
                [Word("glows", On = [typeof(NotASection)])] public partial struct GlowData { }
                public struct NotASection { }
                [Section("sim", Single = true)] public partial struct SimSettings { public Words Traits; private static void Check(in SimSettings s, Id<SimSettings> self, DataCheck check) { } }
                [Word("lights", On = [typeof(OrcEntry)])] public partial struct LightData { private static void Check(in LightData d, Id<OrcEntry> self, DataCheck check) { } }
                [Section("generics")] public partial struct GenericEntry<T> { }
                [Section("hiddens")] file partial struct HiddenEntry { }
                [Section("worlds", Single = true, Spawns = true)] public partial struct WorldSettings { }   // one block: never spawned
                [Word("sounds", On = [typeof(OrcEntry)])] public partial struct SoundData { private static void Bake(SoundData d) { } }
                [Section("rocks")] public partial struct RockEntry { private static void Bake(in RockEntry r, WordBake bake) { } }   // a section has no Bake
                [Section("trees")] public partial struct TreeEntry : ISpawnData<TreeEntry> { }   // spawning said by hand, not by Spawns
                [Section("secrets")] internal partial struct SecretEntry { }   // internal: baked content elsewhere couldn't name it
                [Section("baked_content")] public partial struct BakedContentEntry { }   // its handles would be the bake's own class
                [Word("stat", On = [typeof(OrcEntry)])] public partial struct StatData { }   // a named trait's own stat
                [Word("zones", On = [typeof(OrcEntry)])] public partial struct ZoneData { }   // a stat's zones
                [Word("include", On = [typeof(OrcEntry)])] public partial struct IncludeData { }   // the key that lists named traits
                [Word("look", On = [typeof(OrcEntry)])] public partial struct LookData { }   // an entry's look
                [Word("modifiers", On = [typeof(OrcEntry)])] public partial struct ModifiersData { }   // a block's modifiers
                [Word("while", On = [typeof(OrcEntry)])] public partial struct WhileData { }   // a block's conditional traits
                [Section("tribes", Scope = "self")] public partial struct TribeEntry { }   // Loum's own scope word
                [Section("clans", Scope = "Clan")] public partial struct ClanEntry { }   // not snake_case
                [Section("camp", Single = true, Scope = "camp_level")] public partial struct CampSettings { }   // one block: not a level of a chain
                """ + Wide
            )
        );

    // A section of 65 fields, one past what a value's mark of written fields holds (decision 292).
    private static string Wide
    {
        get
        {
            var fields = new System.Text.StringBuilder();
            for (var f = 0; f < 65; f++)
                fields.Append(System.Globalization.CultureInfo.InvariantCulture, $" public Id<OrcEntry>? F{f};");
            return $"\n[Section(\"wides\")] public partial struct WideEntry {{{fields} }}\n";
        }
    }

    [Fact]
    public Task Each_broken_rule_of_a_field_is_an_error_on_it_and_its_declaration_is_left_out() =>
        Verify(
            Generate.Run(
                new DataGenerator(),
                """
                using Loum.Authoring;
                using Loum.Values;
                namespace Game.Rules;
                [Section("units")]
                public partial struct UnitEntry
                {
                    public long NoUnit;
                    [Count, Percent] public long TwoUnits;
                    public Rate NoRateUnit;
                    [Percent] public Rate WrongRateUnit;
                    public string Text;
                    public Id<NotASection> Elsewhere;
                    [Count] public IdMap<UnitEntry, int> NotLong;
                    [Count] public Stat Measured;
                    public Stat Required;
                    [Decimal] public bool Flag;
                    public NameMap Unitless;
                    public Id<UnitEntry> Parent;
                    public Words Words;
                    public long Is;
                    internal long Hidden;
                    [Count] public readonly long Fixed;
                    public long Property { get; set; }
                    [Count] public long Look;
                    [Count] public long HP;
                    [Count] public long Hp;
                    private static int Check(UnitEntry entry) => 0;
                }
                public struct NotASection { }
                """
            )
        );

    [Fact]
    public Task A_key_declared_twice_is_an_error_on_both() =>
        Verify(
            Generate.Run(
                new DataGenerator(),
                """
                using Loum.Authoring;
                namespace Game.Rules.A { [Section("units")] public partial struct UnitEntry { } }
                namespace Game.Rules.B { [Section("units")] public partial struct UnitEntry { } }
                """
            )
        );

    [Fact]
    public Task The_engines_list_is_internal() =>
        Verify(
            Generate.RunAs(
                "Loum",
                new DataGenerator(),
                """
                using Loum.Authoring;
                namespace Loum.Authoring.Probe;
                [Section("probes")] public partial struct ProbeEntry { }
                """,
                "namespace Loum.Ecs; public sealed class World { }" // what makes an assembly the engine
            )
        );
}

using Loum.Generators.Components;
using Loum.Generators.Data;
using Microsoft.CodeAnalysis;

namespace Loum.Generators.Tests;

/// <summary>
/// The data generator's output for each kind of field, the assembly's list, and each of its
/// errors. The snapshots are in Snapshots/DataGeneratorTests.*.verified.*.
/// </summary>
public sealed class DataGeneratorTests
{
    // Every kind of field, in two files: a section that spawns with a check, a one-block section with its own,
    // two traits, one with a Bake.
    private static readonly string[] AcceptedShapes =
    [
        """
            using Loum.Authoring;
            using Loum.Values;
            namespace Game.Rules;
            [SectionData("map_objects", Spawns = true)]
            public partial struct MapObjectEntry
            {
                public Id<FactionEntry> Is;
                public TraitBlock Traits;
                public Id<FactionEntry>? Owner;
                [Count(Min = 1)] public IdMap<MapObjectEntry, long>? Drops;
                [Count(Min = 0, Max = 9, Exclusive = true)] public long Size;
                [Percent] public long? Chance;
                [Tiles(Min = 0, Max = 16)] public long? Reach;
                public Stat? Mood;
                [Percent(Min = 0, Max = 100)] public NameMap Levels;
                public const int NotData = 3;
                public static long AlsoNotData;
                private static void Check(in MapObjectEntry entry, Id<MapObjectEntry> self, DataCheck check) { }
            }
            [SectionData("factions", Scope = "faction")] public partial struct FactionEntry { public TraitBlock? Traits; }
            [SectionData("sim_rules", Single = true)]
            public partial struct SimRuleSettings { [Count] public long Speed; private static void Check(in SimRuleSettings rules, DataCheck check) { } }
            [SectionData("status")] public partial struct StatusEntry { }   // already singular: kept, not StatuEntry
            """,
        """
            using Loum.Authoring;
            using Loum.Values;
            namespace Game.Rules;
            [TraitData("needs", KeyedBy = "need", On = [typeof(MapObjectEntry)])]
            public partial struct NeedData
            {
                [Percent(Min = 0, Max = 100)] public long Start;
                [Rate(UnitKind.Percent, Min = 0)] public Rate? Decay;
                [Decimal(Min = -5, Max = 100)] public long? Level;
                [Decimal] public NameMap? Marks;
                [Rate(UnitKind.Decimal)] public Rate? Drift;
                public bool? Shown;
                public bool Kept;
                public string Gait;
                public string? Pace;
                private static void Bake(in NeedData need, TraitBake bake) { }
            }
            [TraitData("glows", On = [typeof(MapObjectEntry), typeof(FactionEntry)])]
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

    // Decisions 318, 322 to 324: a line trait, a stat with its part, a choice of keys each with its unit.
    private const string LineShapes = """
        using Loum.Authoring;
        namespace Game.Rules;
        [SectionData("map_objects", Spawns = true)] public partial struct MapObjectEntry { public TraitBlock Traits; }
        public enum DoseKind
        {
            [Decimal(Min = -10, Max = 10)] Flat,
            [Count(Min = 0)] Percent,
        }
        public enum TiltKind { [Count] Lean }
        [TraitData("doses", Lines = true, On = [typeof(MapObjectEntry)])]
        public partial struct DoseData
        {
            public StatPath Stat;
            public Choice<DoseKind, long> Amount;
            public StatPath? Also;
            public Choice<TiltKind, long>? Tilt;
        }
        """;

    [Fact]
    public Task A_line_trait_says_so_and_a_choice_reads_each_of_its_keys() =>
        Verify(Generate.Run(new DataGenerator(), LineShapes));

    [Fact]
    public void A_line_trait_with_a_choice_compiles()
    {
        var (files, problems) = Generate.CompileWithOutput(
            [new DataGenerator(), new ComponentsGenerator()],
            LineShapes
        );

        Assert.Equal(5, files); // two declarations, the list, the game, the components
        Assert.Empty(problems);
    }

    // Decisions 437, 444 and 500: a footprint's fields, a tile from another, rows of sub-tiles, shapes and a grid of
    // whole tiles, each required or not.
    private const string TileShapes = """
        using Loum.Authoring;
        using Loum.Values;
        namespace Game.Rules;
        [SectionData("map_objects")] public partial struct MapObjectEntry { public TraitBlock Traits; }
        [TraitData("footprint", On = [typeof(MapObjectEntry)])]
        public partial struct FootprintData
        {
            public TileOffset From;
            public TileRows Rows;
            public TileOffset? Shift;
            public TileRows? Spare;
            public Shapes Shapes;
            public Shapes? Others;
            public TileGrid Grid;
            public TileGrid? Plan;
        }
        """;

    [Fact]
    public Task A_tile_and_rows_of_sub_tiles_are_generated() => Verify(Generate.Run(new DataGenerator(), TileShapes));

    [Fact]
    public void A_tile_and_rows_of_sub_tiles_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(
            [new DataGenerator(), new ComponentsGenerator()],
            TileShapes
        );

        Assert.Equal(5, files); // two declarations, the list, the game, the components
        Assert.Empty(problems);
    }

    // Decision 501: a block, a block in a block, used by a trait, an effect and a section's entry, and one block in two.
    private const string BlockShapes = """
        using Loum.Authoring;
        namespace Game.Rules;
        [SectionData("families", Scope = "family")] public partial struct FamilyEntry { public TraitBlock Traits; }
        [SectionData("buildings")] public partial struct BuildingEntry { public TraitBlock Traits; public Requires? Upkeep; }
        [BlockData]
        public partial struct Requires
        {
            [Count(Min = 1)] public IdMap<FamilyEntry, long>? Families;
            [Count(Min = 1)] public NameMap? Resources;
        }
        [BlockData]
        public partial struct Output
        {
            [Count(Min = 0)] public long Points;
            public Requires? Requires;
        }
        [TraitData("constructible", On = [typeof(BuildingEntry)])]
        public partial struct ConstructibleData
        {
            [Count(Min = 0)] public long Points;
            public Requires? Requires;
        }
        [TraitData("producer", On = [typeof(BuildingEntry)])]
        public partial struct ProducerData { public Output Output; }
        [EffectData("build")] public partial struct BuildEffect { public Requires? Requires; }
        """;

    [Fact]
    public Task A_block_and_a_block_in_a_block_are_generated() =>
        Verify(Generate.Run(new DataGenerator(), BlockShapes));

    [Fact]
    public void A_block_and_a_block_in_a_block_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(
            [new DataGenerator(), new ComponentsGenerator()],
            BlockShapes
        );

        Assert.Equal(10, files); // seven declarations, the list, the game, the components
        Assert.Empty(problems);
    }

    // Decision 502: a quota in a section's entry, a block, a trait and an effect, required or not, bounded or not.
    private const string QuotaShapes = """
        using Loum.Authoring;
        namespace Game.Rules;
        [SectionData("families", Scope = "family")] public partial struct FamilyEntry { public TraitBlock Traits; }
        [SectionData("buildings")]
        public partial struct BuildingEntry { public TraitBlock Traits; [Count(Min = 1)] public IdQuota<FamilyEntry>? Guards; }
        [BlockData] public partial struct Requires { [Count(Min = 1)] public IdQuota<FamilyEntry>? Families; }
        [TraitData("constructible", On = [typeof(BuildingEntry)])]
        public partial struct ConstructibleData { public Requires? Requires; }
        [TraitData("workplace", On = [typeof(BuildingEntry)])]
        public partial struct WorkplaceData { public IdQuota<FamilyEntry> Workers; }
        [EffectData("hire")] public partial struct HireEffect { [Count(Min = 0, Max = 9)] public IdQuota<FamilyEntry> Crew; }
        """;

    [Fact]
    public Task A_quota_is_generated() => Verify(Generate.Run(new DataGenerator(), QuotaShapes));

    [Fact]
    public void A_quota_compiles()
    {
        var (files, problems) = Generate.CompileWithOutput(
            [new DataGenerator(), new ComponentsGenerator()],
            QuotaShapes
        );

        Assert.Equal(9, files); // six declarations, the list, the game, the components
        Assert.Empty(problems);
    }

    // Decision 502: a quota's counts are counts, of the entries of a section.
    [Fact]
    public Task A_broken_quota_is_an_error_on_it() =>
        Verify(
            Generate.Run(
                new DataGenerator(),
                """
                using Loum.Authoring;
                namespace Game.Rules;
                [SectionData("units")] public partial struct UnitEntry { public TraitBlock Traits; }
                [TraitData("crews", On = [typeof(UnitEntry)])]
                public partial struct CrewData
                {
                    [Percent] public IdQuota<UnitEntry>? Share;   // a count, not a percent
                    public IdQuota<NotASection>? Elsewhere;
                }
                public struct NotASection { }
                """
            )
        );

    // Decision 501: a block follows a data struct's rules, holds no chain nor traits, takes no unit, has one mark.
    [Fact]
    public Task A_broken_block_is_an_error_on_it() =>
        Verify(
            Generate.Run(
                new DataGenerator(),
                """
                using Loum.Authoring;
                namespace Game.Rules;
                [SectionData("units")] public partial struct UnitEntry { public TraitBlock Traits; }
                [BlockData] public struct Whole { [Count] public long Points; }
                [BlockData] internal partial struct Hidden { [Count] public long Points; }
                [BlockData] public partial struct Chained { public Id<UnitEntry> Is; public TraitBlock Traits; }
                [BlockData] public partial struct Counted { [Count] public long Points; }
                [TraitData("works", On = [typeof(UnitEntry)])]
                public partial struct WorkData { [Count] public Counted Counted; }
                [BlockData, TraitData("twice", On = [typeof(UnitEntry)])] public partial struct TwiceData { [Count] public long Points; }
                """
            )
        );

    // C# refuses a struct holding itself, `?` or not (CS0523): a block can't nest in itself, and the generator, adding
    // nothing of its own, neither throws (CS8785) nor loops on it.
    [Fact]
    public void A_block_holding_itself_is_left_to_the_compiler()
    {
        var (_, problems) = Generate.CompileWithOutput(
            [new DataGenerator()],
            """
            using Loum.Authoring;
            namespace Game.Rules;
            [BlockData] public partial struct Looped { public Looped? Again; }
            """
        );

        Assert.Contains(problems, static p => p.Id == "CS0523");
        Assert.DoesNotContain(
            problems,
            static p => p.Id == "CS8785" || p.Id.StartsWith("LOUM", StringComparison.Ordinal)
        );
    }

    [Fact]
    public Task A_tile_or_rows_of_sub_tiles_with_a_unit_is_an_error_on_it() =>
        Verify(
            Generate.Run(
                new DataGenerator(),
                """
                using Loum.Authoring;
                using Loum.Values;
                namespace Game.Rules;
                [SectionData("plots")]
                public partial struct PlotEntry
                {
                    [Count] public TileOffset From;
                    [Count] public TileRows Rows;
                    [Count] public Shapes Shapes;
                    [Count] public TileGrid Grid;
                }
                """
            )
        );

    // Decisions 340 to 342: two forms of one verb told apart by their fields, an amount, and a
    // declared event listed with its name; decision 249: a list of ids, an effect's `Traits` a field as any.
    private const string EffectShapes = """
        using Loum.Authoring;
        using Loum.Ecs;
        using Loum.Values;
        namespace Game.Rules;
        [SectionData("map_objects", Spawns = true)] public partial struct MapObjectEntry { public TraitBlock Traits; }
        [EffectData("drop")] public partial struct DropAmount { public Stat Stat; [Count(Min = 0)] public Amount Amount; }
        [EffectData("drop")] public partial struct DropAll { public Stat Stat; public bool All; }
        [EffectData("scatter")] public partial struct Scatter { public IdList<MapObjectEntry> Traits; }
        [HookEvent("crumble")] public readonly record struct Crumbled(Entity Thing) : IHookEvent { public Entity Subject => Thing; }
        """;

    [Fact]
    public Task Effects_forms_and_declared_events_are_generated() =>
        Verify(Generate.Run(new DataGenerator(), EffectShapes));

    [Fact]
    public void Effects_forms_and_declared_events_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(
            [new DataGenerator(), new ComponentsGenerator()],
            EffectShapes
        );

        Assert.Equal(7, files); // three forms, the section, the list, the game, the components
        Assert.Empty(problems);
    }

    // Decisions 341 and 342: an effect's field taking every effect's key, an effect holding a block
    // of traits, a list of ids of no section, an event not saying its subject, an event named as a
    // zone's, an event holding a managed field.
    private const string BrokenEffects = """
        using Loum.Authoring;
        using Loum.Ecs;
        namespace Game.Rules;
        [SectionData("map_objects", Spawns = true)] public partial struct MapObjectEntry { public TraitBlock Traits; }
        [EffectData("drop")] public partial struct DropAt { public Stat Stat; public bool? Scope; }
        [EffectData("spill")] public partial struct Spilt { public TraitBlock Traits; }
        [EffectData("strew")] public partial struct Strewn { public IdList<Strewn> Things; }
        [HookEvent("crumble")] public readonly record struct Crumbled(Entity Thing);
        [HookEvent("enter_ruin")] public readonly record struct Ruined(Entity Thing) : IHookEvent { public Entity Subject => Thing; }
        [HookEvent("chat")] public readonly record struct Chatted(Entity Thing, string Line) : IHookEvent { public Entity Subject => Thing; }
        """;

    [Fact]
    public Task Each_broken_rule_of_an_effect_or_an_event_is_an_error_on_it() =>
        Verify(Generate.Run(new DataGenerator(), BrokenEffects));

    // Decisions 315, 316 and 327: an entry's shared block beside its traits, each sharing a trait
    // can say, an enum field read by its members' names, a line's required stat.
    private const string SharedShapes = """
        using Loum.Authoring;
        namespace Game.Rules;
        [SectionData("map_objects", Spawns = true)] public partial struct MapObjectEntry { public TraitBlock Traits; public TraitBlock? Shared; }
        [SectionData("camps")] public partial struct CampEntry { public TraitBlock? Traits; public TraitBlock? Shared; }   // optional traits, a Shared beside them
        public enum Reach { Near, FarAway }
        [TraitData("tallies", Lines = true, On = [typeof(MapObjectEntry)], Sharing = Sharing.Yes)]
        public partial struct TallyData { public Stat Stat; public Reach? By; }
        [TraitData("auras", On = [typeof(MapObjectEntry)], Sharing = Sharing.Never)]
        public partial struct AuraData { public Reach Reach; }
        [TraitData("hums", On = [typeof(MapObjectEntry)], Sharing = Sharing.NotYet)]
        public partial struct HumData { public bool? Loud; }
        """;

    [Fact]
    public Task A_shared_block_a_traits_sharing_and_an_enum_field_are_generated() =>
        Verify(Generate.Run(new DataGenerator(), SharedShapes));

    [Fact]
    public void A_shared_block_a_traits_sharing_and_an_enum_field_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(
            [new DataGenerator(), new ComponentsGenerator()],
            SharedShapes
        );

        Assert.Equal(8, files); // five declarations, the list, the game, the components
        Assert.Empty(problems);
    }

    [Fact]
    public Task Each_broken_rule_of_a_shared_block_or_an_enum_field_is_an_error_on_it() =>
        Verify(
            Generate.Run(
                new DataGenerator(),
                """
                using Loum.Authoring;
                namespace Game.Rules;
                [SectionData("map_objects")] public partial struct MapObjectEntry { public TraitBlock Traits; }
                [SectionData("loners")] public partial struct LonerEntry { public TraitBlock? Shared; }   // no Traits beside it
                [SectionData("oddities")] public partial struct OddityEntry { public TraitBlock Traits; public long Shared; }   // not a TraitBlock
                [SectionData("rules", Single = true)] public partial struct RuleSettings { public TraitBlock Traits; public TraitBlock? Shared; }   // one block
                [TraitData("wraps", On = [typeof(MapObjectEntry)])]
                public partial struct WrapData { public TraitBlock Traits; public TraitBlock? Shared; }   // a trait has no chain
                public enum Reach { Near, Far }
                [TraitData("pulls", On = [typeof(MapObjectEntry)])]
                public partial struct PullData { [Count] public Reach Reach; }   // an enum has no unit
                public enum Empty { }
                [TraitData("voids", On = [typeof(MapObjectEntry)])]
                public partial struct VoidData { public Empty Kind; }   // an enum with no member
                [TraitData("gauges", On = [typeof(MapObjectEntry)])]
                public partial struct GaugeData { public Stat Stat; }   // required outside a line
                """
            )
        );

    [Fact]
    public Task Each_broken_rule_of_a_line_trait_or_a_choice_is_an_error_on_it() =>
        Verify(
            Generate.Run(
                new DataGenerator(),
                """
                using Loum.Authoring;
                using Loum.Values;
                namespace Game.Rules;
                [SectionData("map_objects")] public partial struct MapObjectEntry { public TraitBlock Traits; }
                [TraitData("waves", Lines = true, KeyedBy = "wave", On = [typeof(MapObjectEntry)])]
                public partial struct WaveData { [Count] public long Size; }   // a line trait isn't keyed
                [TraitData("paces", Lines = true, On = [typeof(MapObjectEntry)])]
                public partial struct PaceData { [Rate(UnitKind.Integer)] public Rate Pace; }   // no short form
                public enum BareKind { [Count] Good, Bare }
                [TraitData("picks", On = [typeof(MapObjectEntry)])]
                public partial struct PickData { public Choice<BareKind, long> Pick; }   // a key with no unit
                public enum SizeKind { [Count] Size }
                [TraitData("hits", On = [typeof(MapObjectEntry)])]
                public partial struct HitData { [Count] public long Size; public Choice<SizeKind, long> Hit; }   // a key taken
                public enum WideKind { [Count] Wide }
                [TraitData("spans", On = [typeof(MapObjectEntry)])]
                public partial struct SpanData { public Choice<WideKind, int> Span; }   // not a long
                [TraitData("modifiers", Lines = true, On = [typeof(MapObjectEntry)])]
                public partial struct ModifierData { [Count] public long Size; }   // Loum's own trait
                public enum LeanKind { [Count] Lean }
                [TraitData("leans", On = [typeof(MapObjectEntry)])]
                public partial struct LeanData { [Count] public long Lean; public Choice<LeanKind, long>? Tilt; }   // an optional choice's key taken
                public enum NoKind { }
                [TraitData("nones", On = [typeof(MapObjectEntry)])]
                public partial struct NoneData { public Choice<NoKind, long> None; }   // a choice with no key
                [TraitData("pulses", Lines = true, On = [typeof(MapObjectEntry)])]
                public partial struct PulseData { public StatPath Stat; private static void Bake(in PulseData pulse, TraitBake bake) { } }   // a line trait never bakes
                """
            )
        );

    [Fact]
    public void Only_an_entry_of_a_section_that_spawns_can_be_in_a_start()
    {
        var (_, problems) = Generate.CompileWithOutput(
            [new DataGenerator(), new ComponentsGenerator()],
            """
            using Loum.Authoring;
            using Loum.Core;
            namespace Game.Rules;
            [SectionData("factions")] public partial struct FactionEntry { }
            [SectionData("units", Spawns = true)] public partial struct UnitEntry { public Id<FactionEntry> Is; }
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
                [SectionData("units")] public struct UnitEntry { }                         // not partial
                [SectionData("units")] public partial record struct UnitRecordEntry { }    // a record, and misnamed
                public partial class Outer { [SectionData("inner")] public partial struct InnerEntry { } }
                [SectionData("Bad-Key")] public partial struct BadEntry { }
                [SectionData("goblins")] public partial struct OrcEntry { }
                [SectionData("trolls")] public partial struct TrollsEntry { }             // one name per key: the singular
                [TraitData("needs")] public partial struct NeedData { }                     // no On
                [TraitData("glows", On = [typeof(NotASection)])] public partial struct GlowData { }
                public struct NotASection { }
                [SectionData("sim", Single = true)] public partial struct SimSettings { public TraitBlock Traits; private static void Check(in SimSettings s, Id<SimSettings> self, DataCheck check) { } }
                [TraitData("lights", On = [typeof(OrcEntry)])] public partial struct LightData { private static void Check(in LightData d, Id<OrcEntry> self, DataCheck check) { } }
                [SectionData("generics")] public partial struct GenericEntry<T> { }
                [SectionData("hiddens")] file partial struct HiddenEntry { }
                [SectionData("worlds", Single = true, Spawns = true)] public partial struct WorldSettings { }   // one block: never spawned
                [TraitData("sounds", On = [typeof(OrcEntry)])] public partial struct SoundData { private static void Bake(SoundData d) { } }
                [SectionData("rocks")] public partial struct RockEntry { private static void Bake(in RockEntry r, TraitBake bake) { } }   // a section has no Bake
                [SectionData("trees")] public partial struct TreeEntry : ISpawnData<TreeEntry> { }   // spawning said by hand, not by Spawns
                [SectionData("secrets")] internal partial struct SecretEntry { }   // internal: baked content elsewhere couldn't name it
                [SectionData("baked_content")] public partial struct BakedContentEntry { }   // its handles would be the bake's own class
                [SectionData("stats")] public partial struct StatEntry { }   // its handles would be the stats' own class
                [TraitData("include", On = [typeof(OrcEntry)])] public partial struct IncludeData { }   // the key that lists named traits
                [TraitData("look", On = [typeof(OrcEntry)])] public partial struct LookData { }   // an entry's look
                [TraitData("modifiers", On = [typeof(OrcEntry)])] public partial struct ModifiersData { }   // a block's modifiers
                [TraitData("while", On = [typeof(OrcEntry)])] public partial struct WhileData { }   // a block's conditional traits
                [SectionData("tribes", Scope = "self")] public partial struct TribeEntry { }   // Loum's own scope word
                [SectionData("clans", Scope = "Clan")] public partial struct ClanEntry { }   // not snake_case
                [SectionData("camp", Single = true, Scope = "camp_level")] public partial struct CampSettings { }   // one block: not a level of a chain
                [SectionData("rivers")] public partial struct RiverEntry { private static void Check(in RiverEntry r, DataCheck check) { } }   // an entry's check has its id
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
            return $"\n[SectionData(\"wides\")] public partial struct WideEntry {{{fields} }}\n";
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
                [SectionData("units")]
                public partial struct UnitEntry
                {
                    public long NoUnit;
                    [Count, Percent] public long TwoUnits;
                    public Rate NoRateUnit;
                    [Percent] public Rate WrongRateUnit;
                    public double Text;
                    [Count] public string Named;
                    public Id<NotASection> Elsewhere;
                    [Count] public IdMap<UnitEntry, int> NotLong;
                    [Count] public Stat Measured;
                    public Stat Required;
                    [Decimal] public bool Flag;
                    public NameMap Unitless;
                    public Id<UnitEntry> Parent;
                    public TraitBlock Words;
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
                namespace Game.Rules.A { [SectionData("units")] public partial struct UnitEntry { } }
                namespace Game.Rules.B { [SectionData("units")] public partial struct UnitEntry { } }
                """
            )
        );

    [Fact]
    public Task A_section_a_keyed_trait_and_an_event_sharing_a_line_of_a_saves_table_are_an_error_on_each() =>
        Verify(
            Generate.Run(
                new DataGenerator(),
                """
                using Loum.Authoring;
                using Loum.Ecs;
                namespace Game.Rules
                {
                    [SectionData("units")] public partial struct UnitEntry { }
                    [SectionData("needs")] public partial struct NeedEntry { }
                    [TraitData("needs", KeyedBy = "need", On = [typeof(UnitEntry)])] public partial struct NeedData { [Count] public long Value; }
                    [SectionData("on_hatch")] public partial struct OnHatchEntry { }
                    [HookEvent("hatch")] public readonly record struct Hatched(Entity Subject) : IHookEvent;
                }
                """
            )
        );

    [Fact]
    public void A_one_block_section_and_a_keyed_trait_may_share_a_key()
    {
        var (_, problems) = Generate.CompileWithOutput(
            new DataGenerator(),
            """
            using Loum.Authoring;
            namespace Game.Rules
            {
                [SectionData("units")] public partial struct UnitEntry { }
                [SectionData("needs", Single = true)] public partial struct NeedSettings { }
                [TraitData("needs", KeyedBy = "need", On = [typeof(UnitEntry)])] public partial struct NeedData { [Count] public long Value; }
            }
            """
        );

        Assert.DoesNotContain(problems, static problem => problem.Id == "LOUM1205");
    }

    [Fact]
    public void A_section_and_a_trait_with_no_keys_may_share_a_key()
    {
        var (_, problems) = Generate.CompileWithOutput(
            new DataGenerator(),
            """
            using Loum.Authoring;
            namespace Game.Rules
            {
                [SectionData("banners")] public partial struct BannerEntry { }
                [TraitData("banners", On = [typeof(BannerEntry)])] public partial struct BannerData { [Count] public long Color; }
            }
            """
        );

        Assert.DoesNotContain(problems, static problem => problem.Id == "LOUM1205");
    }

    [Fact]
    public Task The_engines_list_is_internal() =>
        Verify(
            Generate.RunAs(
                "Loum",
                new DataGenerator(),
                """
                using Loum.Authoring;
                namespace Loum.Authoring.Probe;
                [SectionData("probes")] public partial struct ProbeEntry { }
                """,
                "namespace Loum.Ecs; public sealed class World { }" // what makes an assembly the engine
            )
        );

    // Each mark writes the struct's shape under its name: two would be one file twice, and Roslyn
    // drops the whole generator's output on it.
    private const string TwoMarks = """
        using Loum.Authoring;
        namespace Game.Rules;
        [SectionData("map_objects")] public partial struct MapObjectEntry { public TraitBlock Traits; }
        [TraitData("glow", On = [typeof(MapObjectEntry)])] [EffectData("glow")] public partial struct GlowData { [Count] public long Light; }
        [SectionData("shine")] [EffectData("shine")] public partial struct ShineEntry { [Count] public long Light; }
        """;

    [Fact]
    public Task A_struct_with_two_marks_writing_its_shape_is_one_error_on_it() =>
        Verify(Generate.Run(new DataGenerator(), TwoMarks));

    [Fact]
    public void A_struct_with_two_marks_leaves_the_generators_output_for_the_others()
    {
        var (_, problems) = Generate.CompileWithOutput([new DataGenerator(), new ComponentsGenerator()], TwoMarks);

        Assert.Equal(
            ["LOUM1232", "LOUM1232"],
            [
                .. problems
                    .AsValueEnumerable()
                    .Where(static p => p.Severity == DiagnosticSeverity.Error)
                    .Select(static p => p.Id),
            ]
        ); // and no CS8785 for a file written twice
        Assert.DoesNotContain(problems, static p => p.Id == "CS8785");
    }
}

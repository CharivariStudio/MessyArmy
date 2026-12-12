using Loum.Generators.Queries;

namespace Loum.Generators.Tests;

/// <summary>
/// The query generator's output and each of its errors. The snapshots are in
/// Snapshots/QueriesGeneratorTests.*.verified.*.
/// </summary>
public class QueriesGeneratorTests
{
    private const string Components = """
        using Loum.Ecs;
        namespace Game.Rules;
        [State] public struct NeedValue { public long Value; }
        [Derived] public struct NeedRate { public long Value; }
        [SharedFixed] public struct NeedLimits { public long Min, Max; }
        [Fixed] public struct Speed { public long Value; }
        [SharedState] public struct Morale { public long Bonus; }
        [Tag] public struct Asleep;
        [Sparse] public struct Tally { public int Count; }
        public struct Unmarked { public long Value; }
        """;

    // Every feature: a variable, a fixed target, optional terms of both kinds, With, Without, a
    // renamed term, and a query nested in a partial class.
    private static readonly string[] Accepted =
    [
        Components,
        """
            using Loum.Ecs;
            namespace Game.Rules;
            [Write<NeedValue>("$need"), Read<NeedLimits>("$need")]
            public readonly partial struct NeedsQuery;

            // Decision 382: a [Derived] is written as a [State] is.
            [Write<NeedRate>, Read<NeedRate>("food", Name = "FoodRate")]
            public readonly partial struct RatesQuery;

            [Read<Speed>, Read<Morale>(Optional = true), Read<NeedValue>("food", Name = "Food", Optional = true),
             With<Asleep>, Without<NeedValue>("thirst")]
            public readonly partial struct EverythingQuery;

            public static partial class Systems
            {
                [Read<Speed>] internal readonly partial struct NestedQuery;
            }

            // Stats (decisions 150 and 152): each Bounded term is five native terms, so Speed is term 10 and Morale 11. A stat's
            // variable may stand alone: its five terms share it.
            [Write<Loum.Values.Bounded>("$need"), Read<Loum.Values.Bounded>("food", Name = "Food"), Read<Speed>,
             Read<Morale>(Optional = true)]
            public readonly partial struct StatsQuery;

            // Names that would clash with the generated code's own: theirs are __loum..., so these work.
            [Read<NeedValue>("$query", Name = "class"), Read<NeedLimits>("$query"), Read<Speed>("builder")]
            public readonly partial struct OddNamesQuery;

            // Decision 510: an optional written term, its row's `ref` read only when its Has says so.
            [Read<Speed>, Write<NeedValue>(Optional = true)]
            public readonly partial struct OptionalWriteQuery;
            """,
    ];

    // Each term's chunk and row (decision 510): the row's property per term, `ref` for a written one, Has for an optional.
    [Fact]
    public Task Each_term_gives_its_chunk_what_its_kind_says() =>
        Verify(Generate.Run(new QueriesGenerator(), Accepted));

    [Fact]
    public void The_generated_queries_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(new QueriesGenerator(), Accepted);
        Assert.Equal(7, files);
        Assert.Empty(problems);
    }

    // Decision 511: a named trait's component, as the bake writes it, and a [Tag] held as bits.
    private const string Held = """
        using Loum.Ecs;
        namespace Game.Rules;
        [TraitComponent("builder", "rate", "reach")] public readonly partial struct Builder;
        [TraitComponent("busy")] public readonly partial struct Busy;
        [Tag(Storage = Storage.Bits)] public struct Marked;
        """;

    private const string HeldQueries = """
        using Loum.Ecs;
        namespace Game.Rules;
        // A trait read, its stats a Bounded each; with a trait and without a bits tag, both one native term.
        [Read<Speed>, Read<Builder>, With<Busy>, Without<Marked>]
        public readonly partial struct BuildersQuery;

        // Written in place, each stat a BoundedRef; and an optional trait, its row's Has its bit or its chunk's tag.
        [Write<Builder>, Read<NeedValue>(Optional = true)]
        public readonly partial struct WritingQuery;

        [Read<Speed>, Read<Builder>(Optional = true), With<Marked>]
        public readonly partial struct MaybeQuery;
        """;

    // Decision 511: a query naming a trait or a tag held as bits walks rows only, by runs of rows holding what it asks.
    [Fact]
    public Task A_named_trait_and_a_tag_held_as_bits_are_one_term_each_and_walked_by_runs() =>
        Verify(Generate.Run(new QueriesGenerator(), Components, Held, HeldQueries));

    [Fact]
    public void The_generated_queries_naming_traits_compile_with_their_components()
    {
        // A game's components only: Components' [Derived] is the engine's alone (LOUM1006).
        const string Game = """
            using Loum.Ecs;
            namespace Game.Rules;
            [State] public struct NeedValue { public long Value; }
            [Fixed] public struct Speed { public long Value; }
            """;
        var (files, problems) = Generate.CompileWithOutput(
            [new QueriesGenerator(), new Loum.Generators.Components.ComponentsGenerator()],
            Game,
            Held,
            HeldQueries
        );

        Assert.Equal(5, files); // three queries; the components' registration; Builder's stats
        Assert.Empty(problems);
    }

    [Fact]
    public Task A_trait_or_a_bits_tag_read_with_no_stat_or_a_target_is_an_error() =>
        Verify(
            Generate.Run(
                new QueriesGenerator(),
                Components,
                Held,
                """
                using Loum.Ecs;
                namespace Game.Rules;
                [Read<Busy>] public readonly partial struct ReadsStatlessTrait;
                [Write<Busy>] public readonly partial struct WritesStatlessTrait;
                [Read<Marked>] public readonly partial struct ReadsBitsTag;
                [Read<Builder>("x")] public readonly partial struct TraitWithTarget;
                [With<Marked>("x"), Read<Speed>] public readonly partial struct BitsTagWithTarget;
                """
            )
        );

    // Decision 513: a game's jobs and its layers' bits, as the bake writes them: each job's handle marked with its layer.
    private const string Jobs = """
        using Loum.Core;
        using Loum.Ecs;
        namespace Game.Rules;
        public static class Jobs
        {
            [HeldOn(typeof(Active.Task))] public const string Build = "build";
            [HeldOn(typeof(Active.Need))] public const string Eat = "eat";
            public const string Loose = "loose";
        }
        public static class Active
        {
            [Tag(Storage = Storage.Bits), JobLayer("need")] public struct Need;
            [Tag(Storage = Storage.Bits), JobLayer("task")] public struct Task;
        }
        [State, Job(Jobs.Build)] public record struct BuildJob(SimId To, int Step) : IJob { public readonly SimId Target => To; }
        [State, Job(Jobs.Eat)] public record struct EatJob(SimId At) : IJob { public readonly SimId Target => At; }
        """;

    // Decision 513: Active<T> is its job read, or written, and the bit of the layer its handle is marked with.
    [Fact]
    public Task Active_names_a_job_and_takes_its_layers_bit_from_its_handle() =>
        Verify(
            Generate.Run(
                new QueriesGenerator(),
                Components,
                Jobs,
                """
                using Loum.Ecs;
                namespace Game.Rules;
                [Active<BuildJob>, Read<Speed>]
                public readonly partial struct BuildersQuery;

                [Active<EatJob>(Write = true, Name = "Meal")]
                public readonly partial struct EatersQuery;
                """
            )
        );

    [Fact]
    public void The_generated_queries_naming_active_jobs_compile_with_their_components()
    {
        const string Game = """
            using Loum.Ecs;
            namespace Game.Rules;
            [Fixed] public struct Speed { public long Value; }
            [Active<BuildJob>, Read<Speed>] public readonly partial struct BuildersQuery;
            [Active<EatJob>(Write = true)] public readonly partial struct EatersQuery;
            """;
        var (files, problems) = Generate.CompileWithOutput(
            [new QueriesGenerator(), new Loum.Generators.Components.ComponentsGenerator()],
            Jobs,
            Game
        );

        Assert.Equal(3, files); // two queries; the components' registration
        Assert.Empty(problems);
    }

    // Decision 513: Active<T> of what isn't a job, or of a job whose [Job] names no handle marked with its layer.
    [Fact]
    public Task Active_of_what_isnt_a_job_or_of_a_job_without_a_layer_is_an_error() =>
        Verify(
            Generate.Run(
                new QueriesGenerator(),
                Components,
                Jobs,
                """
                using Loum.Core;
                using Loum.Ecs;
                namespace Game.Rules;
                [State, Job("build")] public record struct LiteralJob(SimId To) : IJob { public readonly SimId Target => To; }
                [State, Job(Jobs.Loose)] public record struct LooseJob(SimId To) : IJob { public readonly SimId Target => To; }
                [State] public record struct NotAJob(SimId To) : IJob { public readonly SimId Target => To; }
                [Active<Speed>] public readonly partial struct ActiveSpeed;
                [Active<NotAJob>] public readonly partial struct ActiveUnmarked;
                [Active<LiteralJob>] public readonly partial struct ActiveLiteral;
                [Active<LooseJob>] public readonly partial struct ActiveLoose;
                """
            )
        );

    [Fact]
    public Task Each_broken_rule_is_an_error_on_its_query() =>
        Verify(
            Generate.Run(
                new QueriesGenerator(),
                Components,
                """
                using Loum.Ecs;
                namespace Game.Rules;
                [Read<Speed>] public partial struct NotReadonly;
                [Read<Speed>] public readonly struct NotPartial;
                [Read<Unmarked>] public readonly partial struct ReadsUnmarked;
                [Write<Speed>] public readonly partial struct WritesFixed;
                [Write<Morale>] public readonly partial struct WritesSharedState;
                [Read<Asleep>] public readonly partial struct ReadsTag;
                [Read<Speed>, Read<Tally>] public readonly partial struct QueriesSparse;
                [Read<NeedValue>("$"), Read<NeedValue>("bad name")] public readonly partial struct BadTargets;
                [Read<NeedValue>("$nede"), Read<NeedLimits>("$need")] public readonly partial struct LoneVariable;
                [Read<NeedValue>("a"), Read<NeedValue>("b")] public readonly partial struct SameName;
                [Read<Speed>(Optional = true), Without<Asleep>] public readonly partial struct NothingMustMatch;
                public class Plain { [Read<Speed>] public readonly partial struct InNonPartial; }
                [Read<Speed>] file readonly partial struct FileLocal;
                [Read<Speed>] public readonly partial record struct RecordQuery;
                [Read<Speed>] public readonly ref partial struct RefQuery;
                [Read<Speed>] public readonly partial struct Generic<T>;
                [Read<Speed>] public readonly partial struct TwoParts;
                [Read<NeedValue>] public readonly partial struct TwoParts;
                [Read<Speed>, Read<NeedValue>(Name = "1x")] public readonly partial struct BadName;
                [Read<Speed>, Read<NeedValue>("$v", Optional = true), Read<NeedLimits>("$v", Optional = true)]
                public readonly partial struct OptionalOnlyVariable;
                [Read<Speed>, Without<NeedValue>("$v"), Without<NeedLimits>("$v")] public readonly partial struct WithoutOnlyVariable;
                [Read<Speed>("world")] public readonly partial struct TargetNamedWorld;
                [Read<NeedValue>("Food"), Read<NeedLimits>("food")] public readonly partial struct TargetsByCase;
                [Read<Speed>(Name = "Chunk")] public readonly partial struct NamedChunk;
                [Read<Speed>(Name = "ToString")] public readonly partial struct NamedToString;
                [Read<Speed>(Name = "Row")] public readonly partial struct NamedRow;
                [Read<Speed>(Name = "Entity")] public readonly partial struct NamedEntity;
                [Read<Speed>, Read<NeedValue>("$a"), Read<NeedValue>("$a", Name = "A2"), Read<NeedValue>("$b", Name = "B1"),
                 Read<NeedValue>("$b", Name = "B2"), Read<NeedValue>("$c", Name = "C1"), Read<NeedValue>("$c", Name = "C2"),
                 Read<NeedValue>("$d", Name = "D1"), Read<NeedValue>("$d", Name = "D2"), Read<NeedValue>("$e", Name = "E1"),
                 Read<NeedValue>("$e", Name = "E2"), Read<NeedValue>("$f", Name = "F1"), Read<NeedValue>("$f", Name = "F2"),
                 Read<NeedValue>("$g", Name = "G1"), Read<NeedValue>("$g", Name = "G2"), Read<NeedValue>("$h", Name = "H1"),
                 Read<NeedValue>("$h", Name = "H2"), Read<NeedValue>("$i", Name = "I1"), Read<NeedValue>("$i", Name = "I2")]
                public readonly partial struct TooMany;
                [With<Loum.Values.Bounded>("$s"), Read<Speed>] public readonly partial struct StatAsWith;
                [Read<Loum.Values.Bounded>, Read<Speed>] public readonly partial struct StatWithoutTarget;
                [Read<Loum.Values.Bounded>("$s", Optional = true), Read<Speed>] public readonly partial struct OptionalStat;
                [Read<Loum.Values.Bounded>("a", Name = "A"), Read<Loum.Values.Bounded>("b", Name = "B"),
                 Read<Loum.Values.Bounded>("c", Name = "C"), Read<Loum.Values.Bounded>("d", Name = "D"),
                 Read<Loum.Values.Bounded>("e", Name = "E"), Read<Loum.Values.Bounded>("f", Name = "F")]
                public readonly partial struct TooManyStats;
                """
            )
        );
}

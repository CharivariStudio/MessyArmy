using Loum.Generators.Components;

namespace Loum.Generators.Tests;

/// <summary>
/// The component generator's output for each mark, its order, and each of its errors. The
/// snapshots are in Snapshots/ComponentsGeneratorTests.*.verified.*.
/// </summary>
public class ComponentsGeneratorTests
{
    [Fact]
    public Task Each_mark_a_game_may_use_registers_its_kind_in_name_order() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                // Two files, out of order: the output is sorted by full name all the same.
                """
                using Loum.Ecs;
                namespace Game.Rules.Needs;
                [State] public struct NeedValue { public long Value; }
                [SharedFixed] public struct NeedLimits { public long Min, Max; }
                [Tag] public struct Starving;
                """,
                """
                using Loum.Ecs;
                namespace Game.Rules;
                [Fixed] public struct Speed { public long Value; }
                [SharedState] public struct Morale { public long Bonus; }
                [Sparse] public struct Stacks { public int Count; }
                public static class Holder { [State] internal struct Timer { public int Ticks; } }
                """
            )
        );

    // Decision 511: a named trait's component, its stats written into it; a [Tag] held as bits; what grants a trait; a
    // game's storage override, with its place.
    private const string Traits = """
        using Loum.Ecs;
        [assembly: TraitStorage<Game.Rules.Busy>(Storage.Bits)]
        namespace Game.Rules;
        [TraitComponent("builder", "rate", "work_2")] public readonly partial struct Builder;
        [TraitComponent("busy")] public readonly partial struct Busy;
        [State, Grants<Busy>] public struct Job { public int Spot; }
        [Tag(Storage = Storage.Bits), Grants<Busy>] public struct Rushed;
        [Tag] public struct Asleep;
        """;

    [Fact]
    public Task A_trait_a_bits_tag_a_grant_and_an_override_register_as_they_say() =>
        Verify(Generate.Run(new ComponentsGenerator(), Traits));

    // Decision 512: a job's component, a [State] implementing IJob, tied to its entry by its key; and decision 513's
    // layer it's held on, its bit a [Tag] held as bits tied to the layer by its key.
    private const string Jobs = """
        using Loum.Core;
        using Loum.Ecs;
        namespace Game.Rules;
        public static class Jobs { [HeldOn(typeof(Active.Task))] public const string Build = "build"; }
        public static class Active { [Tag(Storage = Storage.Bits), JobLayer("task")] public struct Task; }
        [State, Job(Jobs.Build)] public record struct BuildJob(SimId To, int Spot) : IJob { public readonly SimId Target => To; }
        """;

    [Fact]
    public Task A_jobs_component_registers_after_its_state_tied_to_its_entrys_key() =>
        Verify(Generate.Run(new ComponentsGenerator(), Jobs));

    [Fact]
    public void A_jobs_component_and_its_registration_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(new ComponentsGenerator(), Jobs);

        Assert.Equal(1, files);
        Assert.Empty(problems);
    }

    [Fact]
    public Task A_job_on_what_isnt_a_state_implementing_IJob_or_with_a_key_no_entry_can_be_is_an_error_on_it() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                """
                using Loum.Core;
                using Loum.Ecs;
                namespace Game.Rules;
                [State, Job("plain")] public struct NoInterface { public int Spot; }
                [Fixed, Job("fixed")] public struct FixedJob : IJob { public SimId Target => default; }
                [Job("unmarked")] public struct Unmarked : IJob { public SimId Target => default; }
                [State, Job("fine")] public struct Fine : IJob { public SimId To; public readonly SimId Target => To; }
                [State, Job("Bad Key")] public struct BadKey : IJob { public SimId To; public readonly SimId Target => To; }
                """
            )
        );

    [Fact]
    public Task A_job_layer_on_what_isnt_a_tag_held_as_bits_or_with_a_key_no_layer_can_be_is_an_error_on_it() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                """
                using Loum.Core;
                using Loum.Ecs;
                namespace Game.Rules;
                [JobLayer("alone")] public struct Alone;
                [Tag, JobLayer("table")] public struct InTable;
                [State, JobLayer("state")] public struct Stated { public int Value; }
                [Tag(Storage = Storage.Bits), JobLayer("Bad Key")] public struct BadKey;
                [Tag(Storage = Storage.Bits), JobLayer("fine")] public struct Fine;
                """
            )
        );

    [Fact]
    public void The_trait_components_and_their_registration_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(new ComponentsGenerator(), Traits);

        Assert.Equal(2, files); // the registration and Builder's stats: Busy has none to write
        Assert.Empty(problems);
    }

    [Fact]
    public Task A_broken_trait_grant_or_storage_is_an_error_on_it() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                """
                using Loum.Ecs;
                [assembly: TraitStorage<Game.Rules.Speed>(Storage.Bits)]
                namespace Game.Rules;
                [TraitComponent("builder", "rate")] public readonly partial struct Builder;
                [TraitComponent("busy")] public readonly partial struct Busy;
                [Fixed] public struct Speed { public long Value; }
                [State(Storage = Storage.Bits)] public struct Held { public int Value; }
                [State, Grants<Builder>] public struct GrantsStats { public int Value; }
                [State, Grants<Speed>] public struct GrantsNoTrait { public int Value; }
                [Fixed, Grants<Busy>] public struct FixedGrants { public int Value; }
                [TraitComponent("lazy")] public partial struct NotReadonly;
                [TraitComponent("idle")] public readonly struct NotPartial;
                """
            )
        );

    [Fact]
    public Task A_derived_outside_the_engine_is_an_error_on_its_struct_and_it_is_left_out() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                """
                using Loum.Ecs;
                namespace Game.Rules;
                [Derived] public struct NeedRate { public long Value; }
                [State] public struct NeedValue { public long Value; }
                """
            )
        );

    [Fact]
    public Task The_engine_registers_its_derived_components() =>
        Verify(
            Generate.RunAs(
                "Loum",
                new ComponentsGenerator(),
                """
                using Loum.Ecs;
                namespace Loum.Core;
                [Derived] public struct NeedRate { public long Value; }
                [State] public struct NeedValue { public long Value; }
                """,
                "namespace Loum.Ecs; public sealed class World { }" // what makes an assembly the engine
            )
        );

    [Fact]
    public Task An_assembly_without_components_gets_an_empty_registration() =>
        Verify(Generate.Run(new ComponentsGenerator(), "namespace Game.Rules; public struct NotAComponent { }"));

    [Fact]
    public Task Each_broken_rule_is_an_error_on_its_struct_and_it_is_left_out() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                """
                using Loum.Ecs;
                namespace Game.Rules;
                [State, Fixed] public struct TwoMarks { public long Value; }
                [State] public struct HoldsText { public string Text; }
                [Tag] public struct TagWithData { public int Value; }
                [State] public struct Generic<T> where T : unmanaged { public T Value; }
                public class Outer { [State] private struct Hidden { public int Value; } }
                [State] public struct Fine { public long Value; }
                """
            )
        );

    // Every shape a component may take, in two files: registered, and the output compiles.
    private static readonly string[] AcceptedShapes =
    [
        """
            using Loum.Ecs;
            namespace Game.Rules;
            [State] public record struct Position(long X, long Y);
            [Fixed] public readonly struct Capacity { public readonly int Value; public Capacity(int v) => Value = v; }
            [Tag] public struct Hungry { public const int Threshold = 3; public static int Seen; }
            [State] public readonly record struct Facing(long X, long Y);
            [Tag] public readonly record struct Marked;
            public record Owner { [State] public struct InRecord { public long Value; } }
            [State] public struct Hunger { public long Value; [Tag] public struct Starving; }   // flat names: no scope
            public struct Holder { [State] public struct InStruct { public long Value; } }
            internal class Rules { [Fixed] protected internal struct InClass { public long Value; } }
            [SharedFixed] public partial struct Split;
            """,
        """
            namespace Game.Rules;
            public partial struct Split { public long Value; }   // its fields in another file
            """,
    ];

    [Fact]
    public Task Each_shape_a_component_may_take_is_registered() =>
        Verify(Generate.Run(new ComponentsGenerator(), AcceptedShapes));

    [Fact]
    public void The_generated_registration_compiles()
    {
        var (files, problems) = Generate.CompileWithOutput(new ComponentsGenerator(), AcceptedShapes);
        Assert.Equal(1, files); // the generator ran: one that throws writes nothing
        Assert.Empty(problems);
    }

    // Decision 360: each kind of field reflection knows, and the shapes it leaves out (shown without values).
    private const string FieldShapes = """
        using System.Runtime.InteropServices;
        using Loum.Ecs;
        namespace Game.Rules;
        public enum Mood : byte { Calm, Wild }
        public enum Side { Left, Right }
        public struct Rate { public long PerTick; public Mood Mood; }
        public struct Inner { public Rate Rate; public bool On; }
        [State] public struct Kinds { public bool On; public sbyte I8; public byte U8; public short I16; public ushort U16; public char Letter; public int I32; public uint U32; public long I64; public ulong U64; public float F32; public double F64; }
        [State] public struct Typed { public Mood Mood; public Side Side; public Entity Target; }
        [State] public struct Nested { public Inner Inner; public int After; }
        [State] public struct Property { public long Value { get; } }
        [Fixed] public readonly record struct Positional(Entity Prefab, int Count);
        public struct Box<T> where T : unmanaged { public T Value; }
        [State] public struct GenericField { public Box<int> Box; }
        [Fixed, StructLayout(LayoutKind.Explicit)] public struct Explicit { [FieldOffset(0)] public long Value; }
        [Fixed, StructLayout(LayoutKind.Sequential, Pack = 1)] public struct Packed { public byte A; public long B; }
        [Fixed] public struct ExplicitInside { public Explicit Inner; }
        [State] public struct Accented { public int Santé; }
        [State] public struct Blank { public int _; }
        public struct Soigné { public int Value; }
        [State] public struct AccentedInside { public Soigné Inner; }
        """;

    [Fact]
    public Task Each_field_kind_is_described_and_a_shape_reflection_cannot_take_is_left_out() =>
        Verify(Generate.Run(new ComponentsGenerator(), FieldShapes));

    [Fact]
    public void The_generated_descriptions_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(new ComponentsGenerator(), FieldShapes);
        Assert.Equal(1, files);
        Assert.Empty(problems);
    }

    [Fact]
    public Task More_broken_shapes_are_errors_on_their_struct() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                """
                using Loum.Ecs;
                namespace Game.Rules;
                [State] public ref struct OnTheStackOnly { public long Value; }
                [State] file struct FileLocal { public long Value; }
                public class Box<T> { [State] public struct InGeneric { public long Value; } }
                public class Open { private class Closed { [State] public struct InPrivate { public long Value; } } }
                public class Family { [State] private protected struct PrivateProtected { public long Value; } }
                [Tag] public struct TagWithProperty { public int Value { get; set; } }
                [Tag] public record struct PositionalTag(int Value);
                [Tag] public partial struct SplitTag;
                [State, Fixed, Tag] public partial struct ThreeMarks;
                """,
                """
                namespace Game.Rules;
                public partial struct SplitTag { public int Value; }   // the tag's field, in another file
                """
            )
        );

    // Decisions 387, 392 and 398: what a save holds, listed apart from what reflection takes.
    private const string SavedShapes = """
        using Loum.Authoring;
        using Loum.Core;
        using Loum.Ecs;
        namespace Game.Rules;
        public enum Mood : byte { Calm, Wild }
        [SectionData("places")] public partial struct PlaceEntry { [Count] public long Size; }
        [TraitData("charms", KeyedBy = "charm", On = [typeof(PlaceEntry)])] public partial struct CharmData { [Count] public long Size; }
        public struct Inner { public short Length; public Mood Mood; public long Worn; }
        public struct Box<T> where T : unmanaged { public T Value; }
        public struct Empty;
        [State] public struct Padded { public byte A; public long B; public bool C; }
        [State(Version = 4)] public struct Nested { public int First; public Inner Inner; public char Last; }
        [State] public struct Pointing { public Entity Mate; public Ref<PlaceEntry> Home; public Ref<CharmData> Charm; }
        [State] public struct Positions { public GaugeRef Gauge; public ZoneRef Zone; public EffectRef Effect; }
        [SharedState(Version = 2)] public struct Shared { public long Bonus; }
        [Sparse(Version = 3)] public struct Few { public int Count; }
        [State] public struct Property { public long Value { get; set; } }
        [State] public record struct Position(long X, long Y);
        [State] public struct Accented { public int Santé; }
        [State] public struct GenericInside { public Box<int> Box; public int After; }
        [State] public struct Nothing;
        [State] public struct NothingInside { public Empty First; public int After; }
        [State] public struct Floats { public float A; public double B; }
        [Fixed] public struct NotSaved { public long Value; }
        [SharedFixed] public struct NorThis { public long Value; }
        [HookEvent("hatch", Version = 2)] public readonly record struct Hatched(Entity Subject, Ref<PlaceEntry> Where, GaugeRef Gauge, ZoneRef To) : IHookEvent;
        [SavedEvent] public readonly record struct Moved(Entity Who, EffectRef Why);
        [State] public struct Owned { public SimId Owner; }
        [State] public struct ZoneOnATarget { public ZoneRef Zone; }
        """;

    [Fact]
    public Task Each_saved_component_and_event_lists_its_fields_for_a_save() =>
        Verify(Generate.Run(new ComponentsGenerator(), SavedShapes));

    [Fact]
    public void The_generated_field_lists_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(
            [new ComponentsGenerator(), new Loum.Generators.Data.DataGenerator()],
            SavedShapes
        );
        Assert.True(files > 0);
        Assert.Empty(problems);
    }

    // Decision 449: a table's row lists its fields as a component's, numbers and Refs one after another.
    private const string TableRows = """
        using Loum.Authoring;
        using Loum.Ecs;
        namespace Game.Rules;
        [SectionData("places")] public partial struct PlaceEntry { [Count] public long Size; }
        public struct Point { public int X; public int Y; }
        [SavedTable] public record struct Tile(Ref<PlaceEntry> Place);
        [SavedTable(Version = 2)] public record struct Standing(Point At, Ref<PlaceEntry> Place);
        [SavedTable] public struct Holding { public Entity Who; }
        [SavedTable] public struct Gapped { public byte A; public int B; }
        [SavedTable] public struct Trailing { public int A; public byte B; }
        """;

    [Fact]
    public Task Each_saved_table_row_lists_its_fields_and_one_with_an_entity_or_a_gap_is_an_error() =>
        Verify(Generate.Run(new ComponentsGenerator(), TableRows));

    // Decision 414 (#304): the command kinds the assembly's systems handle, each as the save's command log writes it, by
    // the name the command catalogue gives it; what the log can't write is an error on the kind.
    private const string CommandKinds = """
        using Loum.Authoring;
        using Loum.Core;
        using Loum.Ecs;
        namespace Game.Rules;
        [SectionData("places")] public partial struct PlaceEntry { }
        public enum Way { Left, Right }
        public record struct At(int X, int Y);
        public readonly record struct Move(SimId Unit, At To, Way Way, bool Run);
        public readonly record struct Build(Ref<PlaceEntry> Place, long Points);
        [ConsoleHidden, ConsoleName("cheat.gold")] public readonly record struct Gold(int Amount);
        [ConsoleHidden] public readonly struct Ping { }
        [ConsoleHidden] public readonly record struct Point(Entity Who);
        [ConsoleHidden, ConsoleName("move")] public readonly record struct Shove(int By);
        [ConsoleHidden, ConsoleName("Bad Name")] public readonly record struct Bad(int X);
        internal sealed class Handler
            : ICommandHandler<Move>, ICommandHandler<Build>, ICommandHandler<Gold>, ICommandHandler<Ping>,
              ICommandHandler<Point>, ICommandHandler<Shove>, ICommandHandler<Bad>
        {
            public void Handle(in Tick tick, in Command<Move> command) { }
            public void Handle(in Tick tick, in Command<Build> command) { }
            public void Handle(in Tick tick, in Command<Gold> command) { }
            public void Handle(in Tick tick, in Command<Ping> command) { }
            public void Handle(in Tick tick, in Command<Point> command) { }
            public void Handle(in Tick tick, in Command<Shove> command) { }
            public void Handle(in Tick tick, in Command<Bad> command) { }
        }
        internal static class Nested
        {
            private readonly record struct Private(int X);
            private sealed class Handler : ICommandHandler<Private>
            {
                public void Handle(in Tick tick, in Command<Private> command) { }
            }
        }
        """;

    [Fact]
    public Task Each_command_kind_lists_its_fields_for_the_log_and_one_it_cant_write_is_an_error() =>
        Verify(Generate.Run(new ComponentsGenerator(), CommandKinds));

    [Fact]
    public Task What_a_save_cant_describe_is_an_error_on_its_struct_and_it_is_left_out() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                """
                using System;
                using System.Runtime.CompilerServices;
                using System.Runtime.InteropServices;
                using Loum.Authoring;
                using Loum.Core;
                using Loum.Ecs;
                namespace Game.Rules;
                [State] public unsafe struct Pointer { public int* Value; }
                [State] public unsafe struct FunctionPointer { public delegate*<void> Value; }
                [State] public struct PointerSized { public nint Value; }
                [State] public struct UnsignedPointerSized { public nuint Value; }
                [State] public unsafe struct Buffer { public fixed int Values[4]; }
                [State, StructLayout(LayoutKind.Explicit)] public struct Explicit { [FieldOffset(0)] public long Value; }
                [State, StructLayout(LayoutKind.Sequential, Pack = 1)] public struct Packed { public byte A; public long B; }
                [State, StructLayout(LayoutKind.Auto)] public struct Auto { public long Value; }
                [Fixed, StructLayout(LayoutKind.Explicit)] public struct Layout { [FieldOffset(0)] public long Value; }
                [State] public struct LayoutInside { public Layout Inner; }
                [State] public struct Dated { public DateTime When; }
                [State] public struct Money { public decimal Amount; }
                [State] public struct Tuple { public (int A, int B) Pair; }
                [State] public struct Maybe { public int? Value; }
                public struct NotData;
                [State] public struct RefToNothing { public Ref<NotData> Target; }
                [TraitData("plain", On = [typeof(OneEntry)])] public partial struct PlainTrait { [Count] public long Size; }
                [SectionData("ones")] public partial struct OneEntry { [Count] public long Size; }
                [SectionData("rules", Single = true)] public partial struct OneOnly { [Count] public long Size; }
                [State] public struct RefToUnkeyed { public Ref<PlainTrait> Target; }
                [State] public struct RefToSingle { public Ref<OneOnly> Target; }
                [InlineArray(2)] public struct Two { private byte _first; }
                [State] public struct Inline { public Two Marks; public long Age; }
                [State, InlineArray(2)] public struct InlineItself { private byte _first; }
                [State] public struct Captured(int a) { public int B; public readonly int A => a; }
                [State] public struct Foreign { public Microsoft.CodeAnalysis.Text.TextSpan Span; }
                [State] public struct TwoGauges { public GaugeRef A; public GaugeRef B; public ZoneRef Zone; }
                [HookEvent("lost", Version = 1)] public readonly record struct NoGauge(Entity Subject, ZoneRef To) : IHookEvent;
                [SavedEvent, HookEvent("both")] public readonly record struct Both(Entity Subject) : IHookEvent;
                [State(Version = 0)] public struct NoVersion { public long Value; }
                [HookEvent("bad", Version = -1)] public readonly record struct BadVersion(Entity Subject) : IHookEvent;
                [SavedEvent] public unsafe struct PointerEvent { public int* Value; }
                [Sparse] public unsafe struct SparseBuffer { public fixed byte Values[2]; }
                [SharedState] public unsafe struct SharedPointer { public int* Value; }
                [Fixed] public unsafe struct NotSavedPointer { public int* Value; }
                [State] public struct Fine { public long Value; }
                public struct L9 { public int X; }
                public struct L8 { public L9 A; }
                public struct L7 { public L8 A; }
                public struct L6 { public L7 A; }
                public struct L5 { public L6 A; }
                public struct L4 { public L5 A; }
                public struct L3 { public L4 A; }
                public struct L2 { public L3 A; }
                public struct L1 { public L2 A; }
                public struct L0 { public L1 A; }
                [State] public struct TooDeep { public L0 A; }
                """
            )
        );

    [Fact]
    public Task A_games_event_the_data_generator_refuses_is_only_left_out_here() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                """
                using Loum.Authoring;
                namespace Game.Rules;
                [HookEvent("managed")] public record struct Managed(string Text);
                [HookEvent("generic")] public record struct Generic<T>(T Value) where T : unmanaged;
                public class Outer { [HookEvent("hidden")] private struct Hidden { public int Value; } }
                """
            )
        );

    [Fact]
    public Task Loums_own_event_of_a_broken_shape_is_an_error_on_its_struct() =>
        Verify(
            Generate.Run(
                new ComponentsGenerator(),
                """
                using Loum.Ecs;
                namespace Game.Rules;
                public class Outer { [SavedEvent] private struct Hidden { public int Value; } }
                [SavedEvent] public ref struct OnTheStack { public int Value; }
                [SavedEvent] public record struct Generic<T>(T Value) where T : unmanaged;
                [SavedEvent] public record struct Managed(string Text);
                """
            )
        );

    [Fact]
    public Task An_assembly_named_after_a_keyword_gets_a_valid_namespace() =>
        Verify(
            Generate.RunAs(
                "my.class",
                new ComponentsGenerator(),
                "using Loum.Ecs; namespace Game; [State] public struct Value { public long X; }"
            )
        );
}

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
        [State, StructLayout(LayoutKind.Explicit)] public struct Explicit { [FieldOffset(0)] public long Value; }
        [State, StructLayout(LayoutKind.Sequential, Pack = 1)] public struct Packed { public byte A; public long B; }
        [State] public struct ExplicitInside { public Explicit Inner; }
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

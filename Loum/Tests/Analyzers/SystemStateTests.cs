using System.Globalization;
using Loum.Analyzers;
using Loum.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Loum.Tests.Analyzers;

/// <summary>
/// LOUM2003 (decisions 386 and 394): a system holds nothing that can change between two ticks, since
/// a load would lose it, unless it's marked as no sim state. Each source is compiled against Loum,
/// and a system's <c>Run</c> is written once here.
/// </summary>
public sealed class SystemStateTests
{
    private const string Prelude = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Loum.Core;
        using Loum.Ecs;

        """;

    private const string Run = "public void Run(in Tick tick) { }";

    [Theory]
    [InlineData("a field that isn't readonly", "private long _seen;", "_seen")]
    [InlineData("a static one", "private static long _seen;", "_seen")]
    [InlineData("a public one", "public int Seen;", "Seen")]
    [InlineData("an auto property with a setter", "public long Seen { get; set; }", "Seen")]
    [InlineData("an auto property with a private setter", "public long Seen { get; private set; }", "Seen")]
    [InlineData("a readonly array", "private readonly int[] _seen = new int[4];", "_seen")]
    [InlineData("a static readonly array", "private static readonly int[] Seen = new int[4];", "Seen")]
    [InlineData("a readonly list", "private readonly List<int> _seen = [];", "_seen")]
    [InlineData("a readonly dictionary", "private readonly Dictionary<int, int> _seen = [];", "_seen")]
    [InlineData("a readonly set", "private readonly HashSet<int> _seen = [];", "_seen")]
    [InlineData("a collection behind an interface", "private readonly IList<int> _seen = [];", "_seen")]
    [InlineData("an array behind a get-only property", "public int[] Seen { get; } = new int[4];", "Seen")]
    [InlineData("a tuple holding an array", "private readonly (int[] Seen, int Count) _seen = default;", "_seen")]
    [InlineData("memory", "private readonly System.Memory<int> _seen = default;", "_seen")]
    [InlineData("a priority queue", "private readonly PriorityQueue<int, int> _seen = new();", "_seen")]
    [InlineData("an immutable array's builder", "private readonly ImmutableArray<int>.Builder _seen = null!;", "_seen")]
    [InlineData("a field-like event", "public event System.Action Fired = null!;", "Fired")]
    [InlineData("a mark with no reason", """[NotSimState("")] private long _seen;""", "_seen")]
    [InlineData("a mark with a blank reason", """[NotSimState("  ")] private long _seen;""", "_seen")]
    public void What_can_change_between_two_ticks_is_refused(string what, string member, string name)
    {
        var errors = Analyze(
            $$"""
            class Keeper : ISystem
            {
                {{member}}
                {{Run}}
            }
            """
        );

        Assert.True(errors.Length == 1, what);
        Assert.Contains($"'{name}'", errors[0]);
        Assert.Contains("'Keeper'", errors[0]);
    }

    [Theory]
    [InlineData("a readonly value", "private readonly long _every = 3;")]
    [InlineData("a constant", "private const long Every = 3;")]
    [InlineData("a static readonly value", "private static readonly long Every = 3;")]
    [InlineData("a readonly class", "private readonly SystemSetup _setup = null!;")]
    [InlineData("a readonly stream", "private readonly SimRandom _random = null!;")]
    [InlineData("a readonly query", "private readonly Query _query = null!;")]
    [InlineData("a readonly reader", "private readonly EventReader<int> _reader = null!;")]
    [InlineData("an entity", "private readonly Entity _key = default;")]
    [InlineData("a read-only list", "private readonly IReadOnlyList<int> _keys = [];")]
    [InlineData("a read-only dictionary", "private readonly IReadOnlyDictionary<int, int> _keys = null!;")]
    [InlineData("an immutable array", "private readonly ImmutableArray<int> _keys = [];")]
    [InlineData("an immutable dictionary", "private readonly ImmutableDictionary<int, int> _keys = null!;")]
    [InlineData(
        "a read-only collection",
        "private readonly System.Collections.ObjectModel.ReadOnlyCollection<int> _keys = null!;"
    )]
    [InlineData(
        "a read-only dictionary's class",
        "private readonly System.Collections.ObjectModel.ReadOnlyDictionary<int, int> _keys = null!;"
    )]
    [InlineData("a tuple of what can't change", "private readonly (long Every, Entity Key) _keys = default;")]
    [InlineData("an event with its own add and remove", "public event System.Action Fired { add { } remove { } }")]
    [InlineData("a get-only value", "public long Every { get; } = 3;")]
    [InlineData("a computed property", "public long Every => 3;")]
    [InlineData("a property with no field of its own", "public long Every { get => 3; set { } }")]
    public void What_cant_change_passes(string what, string member)
    {
        var errors = Analyze(
            $$"""
            class Keeper : ISystem
            {
                {{member}}
                {{Run}}
            }
            """
        );

        Assert.True(errors.Length == 0, what);
    }

    [Theory]
    [InlineData("a field", """[NotSimState("a buffer")] private readonly int[] _buffer = new int[4];""")]
    [InlineData("a field that isn't readonly", """[NotSimState("this pass's")] private bool _whole;""")]
    [InlineData("an auto property", """[NotSimState("this pass's")] public bool Whole { get; set; }""")]
    [InlineData("an auto property's field", """[field: NotSimState("this pass's")] public bool Whole { get; set; }""")]
    public void The_mark_says_it_isnt_sim_state(string what, string member)
    {
        var errors = Analyze(
            $$"""
            class Keeper : ISystem
            {
                {{member}}
                {{Run}}
            }
            """
        );

        Assert.True(errors.Length == 0, what);
    }

    [Fact]
    public void Another_assemblys_mark_of_the_same_name_doesnt_count()
    {
        var errors = Analyze(
            $$"""
            namespace Loum.Core
            {
                class NotSimStateAttribute(string why) : System.Attribute { public string Why => why; }
            }

            class Keeper : Loum.Core.ISystem
            {
                [Loum.Core.NotSimState("mine")] private long _seen;
                public void Run(in Loum.Core.Tick tick) => _seen++;
            }
            """
        );

        Assert.Single(errors);
    }

    [Fact]
    public void A_class_that_isnt_a_system_keeps_what_it_likes()
    {
        Assert.Empty(
            Analyze(
                """
                class Scratch
                {
                    private long _seen;
                    public long Next() => ++_seen;
                }
                """
            )
        );
    }

    [Fact]
    public void A_system_by_inheritance_is_a_system()
    {
        var errors = Analyze(
            $$"""
            abstract class Base : ISystem
            {
                {{Run}}
            }

            class Keeper : Base
            {
                private long _seen;
                public long Seen() => ++_seen;
            }
            """
        );

        Assert.Single(errors);
        Assert.Contains("'Keeper'", errors[0]);
    }

    [Fact]
    public void A_system_deriving_from_a_system_doesnt_report_its_fields_again()
    {
        var errors = Analyze(
            $$"""
            abstract class Base : ISystem
            {
                protected long _seen;
                {{Run}}
            }

            class Keeper : Base;
            """
        );

        Assert.Single(errors);
        Assert.Contains("'Base'", errors[0]);
    }

    [Fact]
    public void A_field_of_the_class_a_system_derives_from_is_the_systems()
    {
        var errors = Analyze(
            $$"""
            abstract class Base
            {
                protected long _seen;
            }

            class Keeper : Base, ISystem
            {
                {{Run}}
            }
            """
        );

        Assert.Single(errors);
        Assert.Contains("'_seen'", errors[0]);
        Assert.Contains("'Keeper'", errors[0]);
    }

    [Fact]
    public void A_partial_systems_fields_are_each_checked_once()
    {
        var errors = Analyze(
            $$"""
            partial class Keeper : ISystem
            {
                private long _seen;
                {{Run}}
            }

            partial class Keeper
            {
                private long _other;
                public long Sum() => _seen + _other;
            }
            """
        );

        Assert.Equal(2, errors.Length);
    }

    [Fact]
    public void A_primary_constructors_parameter_used_in_a_member_is_a_field_never_readonly()
    {
        var errors = Analyze(
            """
            class Keeper(long seen) : ISystem
            {
                public void Run(in Tick tick) => seen++;
            }
            """
        );

        Assert.Single(errors);
        Assert.Contains("'seen'", errors[0]);
    }

    [Fact]
    public void A_primary_constructors_parameter_of_the_class_a_system_derives_from_is_the_systems()
    {
        var errors = Analyze(
            $$"""
            abstract class Base(long seen)
            {
                protected long Next() => ++seen;
            }

            class Keeper() : Base(0), ISystem
            {
                {{Run}}
            }
            """
        );

        Assert.Single(errors);
        Assert.Contains("'seen'", errors[0]);
        Assert.Contains("'Keeper'", errors[0]);
    }

    [Fact]
    public void A_primary_constructors_parameter_kept_in_a_readonly_field_passes()
    {
        Assert.Empty(
            Analyze(
                $$"""
                class Keeper(long every) : ISystem
                {
                    private readonly long _every = every;
                    public long Every { get; } = every;
                    public long Twice => _every * 2;
                    {{Run}}
                }
                """
            )
        );
    }

    [Fact]
    public void A_primary_constructors_parameter_can_be_marked()
    {
        Assert.Empty(
            Analyze(
                """
                class Keeper([NotSimState("what the test reads")] List<int> log) : ISystem
                {
                    public void Run(in Tick tick) => log.Add(1);
                }
                """
            )
        );
    }

    [Fact]
    public async Task Without_Loum_nothing_is_checked()
    {
        var compilation = CSharpCompilation.Create(
            "Game.Rules",
            [
                CSharpSyntaxTree.ParseText(
                    """
                    namespace Loum.Core
                    {
                        interface ISystem;
                        class NotSimStateAttribute : System.Attribute;
                        class Keeper : ISystem { public long Seen; }
                    }
                    """
                ),
            ],
            [
                .. References
                    .AsValueEnumerable()
                    .Where(static r => !r.Display!.EndsWith("Loum.dll", StringComparison.Ordinal)),
            ],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        Assert.Empty(
            compilation
                .GetDiagnostics()
                .AsValueEnumerable()
                .Where(static d => d.Severity == DiagnosticSeverity.Error)
                .ToArray()
        );

        var all = await compilation.WithAnalyzers([new SystemStateAnalyzer()]).GetAnalyzerDiagnosticsAsync();

        Assert.DoesNotContain(all, d => d.Id is "LOUM2003" or "AD0001");
    }

    [Fact]
    public void Another_assemblys_system_of_the_same_name_doesnt_turn_the_rule_on()
    {
        Assert.Empty(
            Analyze(
                """
                namespace Loum.Core
                {
                    interface ISystem;
                    class Keeper : ISystem { public long Seen; }
                }
                """
            )
        );
    }

    private static readonly MetadataReference[] References = AppDomain
        .CurrentDomain.GetAssemblies()
        .AsValueEnumerable()
        .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
        .Append(typeof(World).Assembly)
        .Append(typeof(System.Collections.Immutable.ImmutableArray).Assembly)
        .Distinct()
        .Select(assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location))
        .ToArray();

    // The LOUM2003 errors. A compile error, or the analyzer throwing (AD0001), fails the test first,
    // so neither can pass as "no finding".
    private static string[] Analyze(string source)
    {
        var compilation = CSharpCompilation.Create(
            "Game.Rules",
            [CSharpSyntaxTree.ParseText(Prelude + source, new CSharpParseOptions(LanguageVersion.Latest))],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var compileErrors = compilation
            .GetDiagnostics()
            .AsValueEnumerable()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.True(compileErrors.Length == 0, compileErrors.AsValueEnumerable().JoinToString("\n"));

        var all = compilation.WithAnalyzers([new SystemStateAnalyzer()]).GetAnalyzerDiagnosticsAsync().Result;
        Assert.DoesNotContain(all, d => d.Id == "AD0001");
        return all.AsValueEnumerable()
            .Where(d => d.Id == "LOUM2003")
            .Select(d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();
    }
}

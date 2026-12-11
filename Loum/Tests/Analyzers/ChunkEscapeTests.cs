using System.Globalization;
using Loum.Analyzers;
using Loum.Ecs;
using Loum.Tests.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Loum.Tests.Analyzers;

/// <summary>
/// LOUM2001 and LOUM2002 (decisions 54 and 57): inside a chunk's loop, nothing that can point into
/// memory is stored outside the loop or returned, and queries are iterated by foreach only. Each
/// source is compiled against Loum and this test assembly, whose generated NeedsQuery gives a real
/// generated chunk.
/// </summary>
public class ChunkEscapeTests
{
    // What every source may use: helpers that take or hand back spans in every way C# allows.
    private const string Prelude = """
        using System;
        using Loum.Ecs;
        using Loum.Tests.Ecs;
        using ZLinq;

        static unsafe class Helpers
        {
            public static Hunger* Kept;
            public static Hunger*[] All = new Hunger*[1];
            public static bool Try(Span<Hunger> from, out Span<Hunger> to) { to = from; return true; }
            public static void Put(Span<Hunger> from, out Span<Hunger> to) => to = from;
            public static Span<Hunger> Pass(Span<Hunger> from) => from;
            public static void Deconstruct(this NeedsQuery.Chunk chunk, out Span<Hunger> hunger, out ReadOnlySpan<Entity> entities)
            {
                hunger = chunk.Hunger;
                entities = chunk.Entities;
            }
        }

        struct Inner { public int X; public int Get => X; }

        ref struct Holder
        {
            public Span<Hunger> Values;
            public Span<Hunger> Property { readonly get => Values; set => Values = value; }
            public void Set(Span<Hunger> values) => Values = values;
            public System.Collections.Generic.List<int> List;
            public int Plain;
            public static int Spare;
            public int this[Span<Hunger> keep] { get { Values = keep; return 0; } }   // a getter that stores
            public int this[Span<Hunger> keep, bool set] { readonly get => 0; set { Values = keep; } }   // a setter that stores
            public ref int this[Span<Hunger> keep, int i] { get { Values = keep; return ref Spare; } }   // a ref getter that stores
            public Inner In;
            public int this[Span<Hunger> keep, char c] { get { Values = keep; return 0; } readonly set { } }   // a storing getter, readonly setter
            public readonly Holder Copy => this;
            public int Sneaky { get { Values = default; return 0; } }
            public readonly int Length() => Values.Length;
            public static Holder operator +(Holder holder, Span<Hunger> values) { holder.Values = values; return holder; }
            public void operator -=(Span<Hunger> values) => Values = values;   // C# 14: an instance compound operator
        }

        static class HolderExtensions
        {
            extension(ref Holder holder)   // C# 14: an extension block on a ref receiver
            {
                public void Put(Span<Hunger> values) => holder.Values = values;
            }
        }

        unsafe class Box { public Hunger* Pointer; }

        """;

    [Theory]
    [InlineData(
        "a span kept in a local declared before the loop",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks) saved = chunk.Hunger;
            """
    )]
    [InlineData(
        "the chunk itself kept",
        """
            NeedsQuery.Chunk saved = default;
            foreach (var chunk in needs.Chunks) saved = chunk;
            """
    )]
    [InlineData(
        "through a local of the loop",
        """
            ReadOnlySpan<Entity> saved = default;
            foreach (var chunk in needs.Chunks)
            {
                var entities = chunk.Entities;
                saved = entities.Slice(0, 1);
            }
            """
    )]
    [InlineData(
        "through a method that hands the span back",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks) saved = Helpers.Pass(chunk.Hunger);
            """
    )]
    [InlineData(
        "the core binding's chunk",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in raw) saved = chunk.Field<Hunger>(0);
            """
    )]
    [InlineData(
        "a pattern variable",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks) if (chunk is var c) saved = c.Hunger;
            """
    )]
    [InlineData(
        "a property pattern's variable",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks) if (chunk.Hunger is { IsEmpty: false } values) saved = values;
            """
    )]
    [InlineData(
        "a list pattern's variable",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks) if (chunk.Hunger is [_, ..] values) saved = values;
            """
    )]
    [InlineData(
        "a switch expression's arm",
        """
            Span<Hunger> saved = default;
            var k = 0;
            foreach (var chunk in needs.Chunks) saved = k switch { 0 => chunk.Hunger, _ => default };
            """
    )]
    [InlineData(
        "an out var, then assigned",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks)
                if (Helpers.Try(chunk.Hunger, out var taken)) saved = taken;
            """
    )]
    [InlineData(
        "an out argument declared before the loop",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks) Helpers.Put(chunk.Hunger, out saved);
            """
    )]
    [InlineData(
        "a deconstruction",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks) (saved, _) = chunk;
            """
    )]
    [InlineData(
        "a deconstructing foreach",
        """
            Span<Hunger> saved = default;
            foreach (var (hunger, _) in needs.Chunks) saved = hunger;
            """
    )]
    [InlineData(
        "a property of an outer ref struct",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder.Property = chunk.Hunger;
            """
    )]
    [InlineData(
        "a field of an outer ref struct",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder.Values = chunk.Hunger;
            """
    )]
    [InlineData(
        "through a field of a loop local",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks)
            {
                var holder = new Holder();
                holder.Values = chunk.Hunger;
                saved = holder.Values;
            }
            """
    )]
    [InlineData(
        "written through a ref local",
        """
            Span<Hunger> saved = default;
            foreach (var chunk in needs.Chunks)
            {
                ref var slot = ref saved;
                slot = chunk.Hunger;
            }
            """
    )]
    [InlineData(
        "a span parameter",
        """
            foreach (var chunk in needs.Chunks) parameter = chunk.Hunger;
            """
    )]
    [InlineData(
        "a mutating method of an outer ref struct",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder.Set(chunk.Hunger);
            """
    )]
    [InlineData(
        "a user-defined compound operator",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder += chunk.Hunger;
            """
    )]
    [InlineData(
        "a C# 14 instance compound operator",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder -= chunk.Hunger;
            """
    )]
    [InlineData(
        "a C# 14 extension block on a ref receiver",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder.Put(chunk.Hunger);
            """
    )]
    [InlineData(
        "a mutating indexer getter on an outer ref struct",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) { var x = holder[chunk.Hunger]; }
            """
    )]
    [InlineData(
        "an indexer setter given a span",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder[chunk.Hunger, true] = 1;
            """
    )]
    [InlineData(
        "an indexer setter given a span, compound",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder[chunk.Hunger, true] += 1;
            """
    )]
    [InlineData(
        "an indexer setter given a span, incremented",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder[chunk.Hunger, true]++;
            """
    )]
    [InlineData(
        "an indexer setter given a span, deconstructed into",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) (holder[chunk.Hunger, true], _) = (1, 2);
            """
    )]
    [InlineData(
        "a compound on a storing getter (the getter runs first)",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder[chunk.Hunger, 'a'] += 1;
            """
    )]
    [InlineData(
        "an increment on a storing getter",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder[chunk.Hunger, 'a']++;
            """
    )]
    [InlineData(
        "a storing getter read inside a tuple literal",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) { var t = (holder[chunk.Hunger], 1); }
            """
    )]
    [InlineData(
        "a span-typed property deconstructed into, reported once",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) (holder.Property, _) = chunk;
            """
    )]
    [InlineData(
        "a ref indexer given a span, written through",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) holder[chunk.Hunger, 0] = 1;
            """
    )]
    [InlineData(
        "a mutating getter on an outer ref struct",
        """
            var holder = new Holder();
            foreach (var chunk in needs.Chunks) { var x = holder.Sneaky; }
            """
    )]
    [InlineData(
        "an outer span given other memory: refused too, by place",
        """
            var pool = new Hunger[8];
            Span<Hunger> buffer = default;
            foreach (var chunk in needs.Chunks) buffer = pool.AsSpan(0, chunk.Count);
            """
    )]
    [InlineData(
        "a ZLinq query built over the chunk's span",
        """
            var saved = ZLinq.ValueEnumerable.AsValueEnumerable(Span<Hunger>.Empty);
            foreach (var chunk in needs.Chunks) saved = ZLinq.ValueEnumerable.AsValueEnumerable(chunk.Hunger);
            """
    )]
    [InlineData(
        "a stat's view (decision 150)",
        """
            Loum.Ecs.BoundedSpan saved = default;
            foreach (var chunk in default(Loum.Tests.Core.VitalsQuery).Chunks) saved = chunk.Bounded;
            """
    )]
    public void Storing_memory_outside_a_chunks_loop_is_an_error(string what, string body)
    {
        var errors = Analyze(Method(body));

        Assert.True(errors.Length == 1, $"{what}: {errors.Length} errors. {string.Join("; ", errors)}");
        Assert.StartsWith("LOUM2001", errors[0]);
    }

    [Theory]
    [InlineData("a static pointer", "fixed (Hunger* values = chunk.Hunger) Helpers.Kept = values;")]
    [InlineData("an array element", "fixed (Hunger* values = chunk.Hunger) Helpers.All[0] = values;")]
    [InlineData("a pointer's target", "fixed (Hunger* values = chunk.Hunger) *slot = values;")]
    [InlineData("a class's field", "fixed (Hunger* values = chunk.Hunger) box.Pointer = values;")]
    [InlineData("an outer pointer", "fixed (Hunger* values = chunk.Hunger) kept = values;")]
    [InlineData("a new class object", "fixed (Hunger* values = chunk.Hunger) box = new Box { Pointer = values };")]
    public void Storing_a_pointer_outside_a_chunks_loop_is_an_error(string what, string statement)
    {
        var errors = Analyze(
            Method(
                $$"""
                unsafe
                {
                    Hunger* kept = null;
                    var box = new Box();
                    Hunger** slot = &kept;
                    foreach (var chunk in needs.Chunks) { {{statement}} }
                }
                """
            )
        );

        Assert.True(errors.Length >= 1, $"{what}: no error");
        Assert.All(errors, error => Assert.StartsWith("LOUM2001", error));
    }

    [Fact]
    public void A_ref_structs_own_fields_are_outside_too()
    {
        var errors = Analyze(
            """
            ref struct Keeper
            {
                private Span<Hunger> _kept;

                public void Keep(NeedsQuery needs)
                {
                    foreach (var chunk in needs.Chunks) _kept = chunk.Hunger;
                }

                public void KeepThroughMethod(NeedsQuery needs)
                {
                    foreach (var chunk in needs.Chunks) Store(chunk.Hunger);
                }

                private void Store(Span<Hunger> values) => _kept = values;
            }
            """
        );

        Assert.Equal(2, errors.Length);
    }

    [Theory]
    [InlineData(
        """
            Span<Hunger> a = default, b = default;
            var flag = true;
            foreach (var chunk in needs.Chunks)
            {
                ref var either = ref flag ? ref a : ref b;
                either = chunk.Hunger;
            }
            """
    )]
    [InlineData(
        """
            Holder a = default, b = default;
            var flag = true;
            foreach (var chunk in needs.Chunks)
            {
                ref var either = ref flag ? ref a : ref b;
                either.Set(chunk.Hunger);
            }
            """
    )]
    public void A_ref_conditional_to_outside_variables_is_refused_for_each_branch(string body)
    {
        var errors = Analyze(Method(body));

        Assert.Equal(2, errors.Length);
        Assert.All(errors, error => Assert.Contains("Taking a ref to", error));
    }

    [Fact]
    public void A_ref_structs_own_counter_is_fine()
    {
        var errors = Analyze(
            """
            ref struct Counter
            {
                private int _rows;

                public void Count(NeedsQuery needs)
                {
                    foreach (var chunk in needs.Chunks) _rows += chunk.Count;
                }
            }
            """
        );

        Assert.Empty(errors);
    }

    [Fact]
    public void Returning_memory_from_a_chunks_loop_is_an_error()
    {
        var errors = Analyze(
            """
            static class Systems
            {
                static Span<Hunger> First(NeedsQuery needs)
                {
                    foreach (var chunk in needs.Chunks) return chunk.Hunger;
                    return default;
                }

                static ref Hunger FirstValue(NeedsQuery needs)
                {
                    foreach (var chunk in needs.Chunks) return ref chunk.Hunger[0];
                    throw new InvalidOperationException();
                }

                static Span<Hunger> Matched(NeedsQuery needs)
                {
                    foreach (var chunk in needs.Chunks) if (chunk.Hunger is var values) return values;
                    return default;
                }
            }
            """
        );

        Assert.Equal(3, errors.Length);
    }

    [Fact]
    public void Nested_loops_report_once_naming_the_inner_chunk()
    {
        var errors = Analyze(
            Method(
                """
                Span<Hunger> saved = default;
                foreach (var chunk in needs.Chunks)
                foreach (var inner in raw)
                    saved = inner.Field<Hunger>(0);
                """
            )
        );

        Assert.Equal(2, errors.Length); // outside both loops: each loop reports its own
        Assert.Contains(errors, error => error.Contains("'inner'"));
        Assert.Contains(errors, error => error.Contains("'chunk'"));
    }

    [Fact]
    public void Iterating_a_query_by_hand_is_an_error()
    {
        var errors = Analyze(
            Method(
                """
                var loop = raw.GetEnumerator();
                try
                {
                    while (loop.MoveNext()) _ = loop.Current.Count;
                }
                finally
                {
                    loop.Dispose();
                }
                """
            )
        );

        Assert.Equal(["LOUM2002", "LOUM2002"], errors.AsValueEnumerable().Select(error => error[..8]).ToArray());
    }

    // Decision 510: a row points into its chunk's columns, so it and its references stay in its loop as a chunk's do.
    [Theory]
    [InlineData(
        "the row itself kept",
        """
            NeedsQuery.Row saved = default;
            foreach (var row in needs) saved = row;
            """
    )]
    [InlineData(
        "a reference to its written term kept",
        """
            var spare = new Hunger();
            ref var kept = ref spare;
            foreach (var row in needs) kept = ref row.Hunger;
            """
    )]
    [InlineData(
        "its shared term's reference kept",
        """
            var spare = new HungerLimits();
            ref readonly var kept = ref spare;
            foreach (var row in needs) kept = ref row.HungerLimits;
            """
    )]
    public void Storing_a_row_or_its_references_outside_its_loop_is_an_error(string what, string body)
    {
        var errors = Analyze(Method(body));

        Assert.True(errors.Length == 1, $"{what}: {errors.Length} errors. {string.Join("; ", errors)}");
        Assert.StartsWith("LOUM2001", errors[0], StringComparison.Ordinal);
        Assert.Contains("'row'", errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Iterating_a_querys_rows_by_hand_is_an_error()
    {
        var errors = Analyze(
            Method(
                """
                var loop = needs.GetEnumerator();
                try
                {
                    while (loop.MoveNext()) _ = loop.Current.Entity;
                }
                finally
                {
                    loop.Dispose();
                }
                """
            )
        );

        Assert.Equal(["LOUM2002", "LOUM2002"], errors.AsValueEnumerable().Select(error => error[..8]).ToArray());
    }

    [Fact]
    public void Working_inside_a_row_loop_or_copying_out_is_fine()
    {
        var errors = Analyze(
            Method(
                """
                var total = 0L;
                Hunger last = default;
                foreach (var row in needs)
                {
                    row.Hunger.Value += row.HungerLimits.Max;   // written in place
                    ref var hunger = ref row.Hunger;            // a ref local of the loop
                    hunger.Value++;
                    last = row.Hunger;                          // a copy, not Flecs' memory
                    total += last.Value + row.Entity.GetHashCode();
                }
                """
            )
        );

        Assert.Empty(errors);
    }

    [Fact]
    public void A_ref_to_a_shared_value_is_already_held_by_the_compiler()
    {
        // The generated ref properties are [UnscopedRef]: a ref lives as long as its chunk, so the
        // compiler refuses both escapes itself.
        var errors = CompileErrors(
            Prelude
                + """
                static class Systems
                {
                    static ref readonly HungerLimits Limits(NeedsQuery needs)
                    {
                        foreach (var chunk in needs.Chunks) return ref chunk.HungerLimits;
                        throw new InvalidOperationException();
                    }

                    static void Keep(NeedsQuery needs)
                    {
                        var spare = new HungerLimits();
                        ref readonly var limits = ref spare;
                        foreach (var chunk in needs.Chunks) limits = ref chunk.HungerLimits;
                    }
                }
                """
        );

        Assert.Equal(["CS8168", "CS8374"], errors.AsValueEnumerable().Select(e => e.Id).Order().ToArray());
    }

    [Fact]
    public void Working_inside_the_loop_or_copying_out_is_fine()
    {
        var errors = Analyze(
            """
            static class Systems
            {
                static void Run(NeedsQuery needs, int unused = 0)   // a default value: no false scope
                {
                    Hunger[] copy = [];
                    Span<long> scratch = stackalloc long[4];
                    var outer = new Holder { List = new() };
                    var rows = 0;
                    var total = 0L;
                    foreach (var chunk in needs.Chunks)
                    {
                        var values = chunk.Hunger;                  // a local of the loop
                        foreach (ref var value in values) value.Value++;
                        copy = chunk.Hunger.ToArray();              // a copy, not Flecs' memory
                        rows += chunk.Count;                        // a plain value
                        scratch[0] = rows;                          // writing a value into an outer span's memory
                        rows += scratch.Length + outer.Length();    // reading outer memory holders
                        outer.List.Add(rows);                       // a class held by an outer ref struct
                        rows += outer.List.Count;
                        outer.Plain++;                              // plain numbers carry no memory
                        outer.Plain += chunk.Count;
                        rows += outer.In.Get;                       // a plain struct member's getter
                        outer.In.X += 1;
                        outer.Copy.Set(chunk.Hunger);               // a by-value copy, a temporary of the loop
                        var copied = outer.Copy[chunk.Hunger];
                        ref readonly var view = ref scratch;        // a readonly ref: nothing written through it
                        total += values[0].Value;
                        var holder = new Holder { Values = values };   // a struct of the loop
                        ref var first = ref values[0];
                        first.Value = 1;                            // writing a value through a ref
                        var pick = Pick(new Hunger[2]);
                        total += values.AsValueEnumerable().Select(h => h.Value).Sum(); // a query of the loop, its result copied
                        _ = chunk.Hunger;                           // discards
                        Helpers.Try(chunk.Hunger, out _);

                        static Span<Hunger> Pick(Hunger[] from)
                        {
                            Span<Hunger> picked = from;
                            return picked;                          // a local function's own span
                        }
                    }
                }
            }
            """
        );

        Assert.Empty(errors);
    }

    // A method over a generated query (needs), the binding's own query (raw) and a span parameter.
    private static string Method(string body) =>
        $$"""
            static class Systems
            {
                static void Run(NeedsQuery needs, Query raw, Span<Hunger> parameter)
                {
            {{body.Split('\n').AsValueEnumerable().Select(line => "        " + line).JoinToString("\n")}}
                }
            }
            """;

    private static readonly MetadataReference[] References = AppDomain
        .CurrentDomain.GetAssemblies()
        .AsValueEnumerable()
        .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
        .Append(typeof(World).Assembly)
        .Append(typeof(NeedsQuery).Assembly)
        .Distinct()
        .Select(assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location))
        .ToArray();

    // The LOUM2001 and LOUM2002 errors, as "id line: message". A compile error, or the analyzer
    // throwing (AD0001), fails the test first, so neither can pass as "no finding".
    private static string[] Analyze(string source)
    {
        var compilation = Compile(Prelude + source);
        var compileErrors = CompileErrors(compilation);
        Assert.True(compileErrors.Length == 0, compileErrors.AsValueEnumerable().JoinToString("\n"));

        var all = compilation.WithAnalyzers([new ChunkEscapeAnalyzer()]).GetAnalyzerDiagnosticsAsync().Result;
        Assert.DoesNotContain(all, d => d.Id == "AD0001");
        return all.AsValueEnumerable()
            .Where(d => d.Id is "LOUM2001" or "LOUM2002")
            .Select(d =>
                $"{d.Id} {d.Location.GetLineSpan().StartLinePosition.Line}: {d.GetMessage(CultureInfo.InvariantCulture)}"
            )
            .ToArray();
    }

    private static CSharpCompilation Compile(string source) =>
        CSharpCompilation.Create(
            "Game.Rules",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest))],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true)
        );

    private static Diagnostic[] CompileErrors(string source) => CompileErrors(Compile(source));

    private static Diagnostic[] CompileErrors(Compilation compilation) =>
        compilation.GetDiagnostics().AsValueEnumerable().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
}

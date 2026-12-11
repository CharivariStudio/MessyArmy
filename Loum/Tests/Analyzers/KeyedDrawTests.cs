using System.Globalization;
using Loum.Analyzers;
using Loum.Ecs;
using Loum.Tests.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Loum.Tests.Analyzers;

/// <summary>
/// LOUM2004 and LOUM2005 (decisions 409 and 418): inside a query's loop, a draw is keyed by the unit, the tick and a
/// declared purpose, made in the row's loop, since rows come in another order after a load; and keyed draws are never
/// copied. Each source is compiled against Loum and this test assembly, whose generated NeedsQuery gives a real chunk.
/// </summary>
public sealed class KeyedDrawTests
{
    private const string Prelude = """
        using System;
        using System.Collections.Generic;
        using Loum.Core;
        using Loum.Tests.Ecs;

        class Drawing
        {
            private static readonly DrawPurpose Hunger = DrawPurpose.Of("hunger");
            private readonly DrawPurpose _bite = DrawPurpose.Of("bite");
            private readonly NeedsQuery _needs = default;
            private readonly SimRandom _random = null!;
            private readonly SimId _unit = default;
            private readonly SimId _other = default;

        """;

    // ---------- refused

    [Theory]
    [InlineData("Next", "hunger.Value += _random.Next(3);")]
    [InlineData("NextUInt", "hunger.Value += (int)_random.NextUInt();")]
    [InlineData("Range", "hunger.Value += (int)_random.Range(1, 3);")]
    [InlineData("Chance", "if (_random.Chance(10)) hunger.Value++;")]
    public void A_plain_draw_in_a_query_loop_is_refused(string draw, string line)
    {
        var errors = Analyze(
            $$"""
                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                            {{line}}
                    }
                }
            }
            """
        );

        var error = Assert.Single(errors);
        Assert.StartsWith("LOUM2004", error, StringComparison.Ordinal);
        Assert.Contains($"'{draw}'", error, StringComparison.Ordinal);
        Assert.Contains("'chunk'", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "in a lambda inside the loop",
        "",
        "Func<int> roll = () => _random.Next(3); chunk.Hunger[0].Value += roll();"
    )]
    [InlineData("in a local function outside it", "int Roll() => _random.Next(3);", "chunk.Hunger[0].Value += Roll();")]
    [InlineData("in a method of the file", "", "chunk.Hunger[0].Value += Helper();")]
    [InlineData(
        "through two local functions",
        "int Inner() => _random.Next(3); int Outer() => Inner();",
        "chunk.Hunger[0].Value += Outer();"
    )]
    public void A_plain_draw_reached_from_the_loop_is_refused(string where, string before, string inside)
    {
        var errors = Analyze(
            $$"""
                private int Helper() => _random.Next(3);

                public void Run(in Tick tick)
                {
                    {{before}}
                    foreach (var chunk in _needs.Chunks)
                    {
                        {{inside}}
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{where}: {string.Join("; ", errors)}");
    }

    [Fact]
    public void A_draw_in_nested_query_loops_is_refused_once()
    {
        var errors = Analyze(
            """
                public void Run(in Tick tick)
                {
                    foreach (var outer in _needs.Chunks)
                    {
                        foreach (var inner in _needs.Chunks)
                            inner.Hunger[0].Value += _random.Next(3);
                    }
                }
            }
            """
        );

        Assert.Contains("'inner'", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("before the loop", "var draws = _random.For(_unit, tick, Hunger);", "")]
    [InlineData("once a chunk", "", "var draws = _random.For(_unit, tick, Hunger);")]
    public void Keyed_draws_made_outside_the_rows_loop_are_refused_in_it(string where, string before, string inChunk)
    {
        var errors = Analyze(
            $$"""
                public void Run(in Tick tick)
                {
                    {{before}}
                    foreach (var chunk in _needs.Chunks)
                    {
                        {{inChunk}}
                        foreach (ref var hunger in chunk.Hunger)
                            hunger.Value += draws.Next(3); // each row the next word: row order again
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{where}: {string.Join("; ", errors)}");
        Assert.Contains("outside the row's loop", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("made in the call", "DrawPurpose.Of(\"hunger\")")]
    [InlineData("a local", "purpose")]
    [InlineData("a default", "default")]
    public void A_purpose_not_declared_once_is_refused(string what, string purpose)
    {
        var errors = Analyze(
            $$"""
                public void Run(in Tick tick)
                {
                    var purpose = Hunger;
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                            hunger.Value += _random.For(_unit, tick, {{purpose}}).Next(3);
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{what}: {string.Join("; ", errors)}");
        Assert.Contains("purpose", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("to a method", "private static int Roll(ref KeyedRandom keys) => keys.Next(6);", "", "Roll(ref draws)")]
    [InlineData("to a local function", "", "static int Roll(ref KeyedRandom keys) => keys.Next(6);", "Roll(ref draws)")]
    [InlineData("through a ref alias", "", "", "Alias(ref draws)")]
    public void Keyed_draws_made_before_the_loop_passed_on_in_it_are_refused(
        string how,
        string method,
        string local,
        string use
    )
    {
        var errors = Analyze(
            $$"""
                {{method}}

                private static int Alias(ref KeyedRandom keys) => 0;

                public void Run(in Tick tick)
                {
                    {{local}}
                    var draws = _random.For(_unit, tick, Hunger);
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                        {
                            {{(
                use.StartsWith("Alias", StringComparison.Ordinal)
                    ? "ref var mine = ref draws; hunger.Value += mine.Next(6);"
                    : $"hunger.Value += {use};"
            )}}
                        }
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{how}: {string.Join("; ", errors)}");
        Assert.Contains("outside the row's loop", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a lambda made before the loop", "Func<int> roll = () => _random.Next(3);", "roll()", "lambda")]
    [InlineData("a property of the file", "", "Lucky", "'Lucky'")]
    public void A_stream_drawn_from_out_of_sight_of_the_loop_is_refused(
        string what,
        string before,
        string inside,
        string said
    )
    {
        var errors = Analyze(
            $$"""
                private int Lucky => _random.Next(3);

                public void Run(in Tick tick)
                {
                    {{before}}
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                            hunger.Value += {{inside}};
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{what}: {string.Join("; ", errors)}");
        Assert.Contains(said, errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "a chunk's key, looped over in a local function",
        """
                var key = _random.For(_unit, tick, Hunger);
                void All(ref KeyedRandom k, Span<Hunger> rows) { foreach (ref var h in rows) h.Value += k.Next(6); }
                All(ref key, chunk.Hunger);
            """
    )]
    [InlineData(
        "a reference reassigned to an outer key",
        """
                foreach (ref var hunger in chunk.Hunger)
                {
                    var mine = _random.For(_unit, tick, Hunger);
                    ref var alias = ref mine;
                    alias = ref outer;
                    hunger.Value += alias.Next(6);
                }
            """
    )]
    [InlineData(
        "an indexer reached through a method",
        """
                foreach (ref var hunger in chunk.Hunger)
                    hunger.Value += Via();
            """
    )]
    public void Keyed_or_plain_draws_reached_another_way_are_refused(string how, string inChunk)
    {
        var errors = Analyze(
            $$"""
                private int this[int bound] => _random.Next(bound);
                private int Via() => this[3];

                public void Run(in Tick tick)
                {
                    var outer = _random.For(_unit, tick, Hunger);
                    foreach (var chunk in _needs.Chunks)
                    {
                        {{inChunk}}
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{how}: {string.Join("; ", errors)}");
        Assert.StartsWith("LOUM2004", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a method of the file", "", "Fill(ref key, chunk.Hunger);")]
    [InlineData(
        "a local function declared before the loop",
        "void Before(ref KeyedRandom k, Span<Hunger> rows) { foreach (ref var h in rows) h.Value += k.Next(6); }",
        "Before(ref key, chunk.Hunger);"
    )]
    [InlineData(
        "a lambda declared in the loop",
        "",
        "Spread spread = (ref KeyedRandom k) => { var t = 0; foreach (var h in new int[3]) t += k.Next(6); return t; }; chunk.Hunger[0].Value += spread(ref key);"
    )]
    public void A_chunks_key_looped_over_in_a_function_is_refused(string where, string before, string inChunk)
    {
        var errors = Analyze(
            $$"""
                private delegate int Spread(ref KeyedRandom keys);

                private static void Fill(ref KeyedRandom k, Span<Hunger> rows)
                {
                    foreach (ref var h in rows)
                        h.Value += k.Next(6);
                }

                public void Run(in Tick tick)
                {
                    {{before}}
                    foreach (var chunk in _needs.Chunks)
                    {
                        var key = _random.For(_unit, tick, Hunger); // once a chunk, every row sharing it
                        {{inChunk}}
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{where}: {string.Join("; ", errors)}");
        Assert.StartsWith("LOUM2004", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "a ref-returning property assigned",
        "private long _x; private ref long Slot { get { _x = _random.Next(6); return ref _x; } }",
        "Slot = hunger.Value;"
    )]
    [InlineData(
        "a setter",
        "private long _x; private long Rolled { get => _x; set => _x = value + _random.Next(6); }",
        "Rolled = hunger.Value;"
    )]
    [InlineData(
        "a constructor",
        "private readonly struct Roll { public readonly int V; public Roll(SimRandom r) { V = r.Next(6); } }",
        "hunger.Value += new Roll(_random).V;"
    )]
    [InlineData(
        "an operator",
        "private readonly struct Die { public readonly SimRandom R; public Die(SimRandom r) => R = r; public static int operator +(Die d, int x) => d.R.Next(6) + x; }",
        "hunger.Value += new Die(_random) + 1;"
    )]
    public void A_member_of_the_file_drawing_from_a_stream_is_refused_in_the_loop(
        string what,
        string member,
        string inRow
    )
    {
        var errors = Analyze(
            $$"""
                {{member}}

                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                            {{inRow}}
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{what}: {string.Join("; ", errors)}");
        Assert.StartsWith("LOUM2004", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "a conversion",
        "private readonly struct Roll { public readonly long V; public Roll(long v) { V = v; } public static implicit operator Roll(SimRandom r) => new Roll(r.Next(6)); }",
        "Roll r = _random; hunger.Value += r.V;"
    )]
    [InlineData(
        "a compound operator",
        "private static SimRandom S = null!; private readonly struct Roll { public readonly long V; public Roll(long v) { V = v; } public static Roll operator +(Roll a, Roll b) => new Roll(a.V + S.Next(6)); }",
        "var r = default(Roll); r += r; hunger.Value += r.V;"
    )]
    [InlineData(
        "an increment",
        "private static SimRandom S = null!; private readonly struct Roll { public readonly long V; public Roll(long v) { V = v; } public static Roll operator ++(Roll a) => new Roll(a.V + S.Next(6)); }",
        "var r = default(Roll); r++; hunger.Value += r.V;"
    )]
    [InlineData(
        "a setter by ??=",
        "private long? _x; private long? Rolled { get => _x; set => _x = value + _random.Next(6); }",
        "Rolled ??= hunger.Value;"
    )]
    [InlineData(
        "a setter by a nested deconstruction",
        "private long? _x; private long? Rolled { get => _x; set => _x = value + _random.Next(6); }",
        "((Rolled, var z), _) = ((hunger.Value, 2), 1);"
    )]
    [InlineData(
        "a setter by deconstruction",
        "private long? _x; private long? Rolled { get => _x; set => _x = value + _random.Next(6); }",
        "(Rolled, _) = (hunger.Value, 1);"
    )]
    public void An_operator_or_a_write_of_the_file_drawing_from_a_stream_is_refused_in_the_loop(
        string what,
        string member,
        string inRow
    )
    {
        var errors = Analyze(
            $$"""
                {{member}}

                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                        {
                            {{inRow}}
                        }
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{what}: {string.Join("; ", errors)}");
        Assert.StartsWith("LOUM2004", errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_chunks_key_looped_over_at_any_parameter_of_a_function_reached_twice_is_refused()
    {
        // H marks G seen at its first parameter before F's call asks of its second, which G loops over.
        var errors = Analyze(
            """
                private static void G(ref KeyedRandom p, ref KeyedRandom q, Span<Hunger> rows) { p.Next(6); foreach (ref var h in rows) h.Value += q.Next(6); }
                private static void H(ref KeyedRandom x, Span<Hunger> rows) { var other = _Made(); G(ref x, ref other, rows); }
                private static void F(ref KeyedRandom a, Span<Hunger> rows) { var d = _Made(); G(ref d, ref a, rows); H(ref a, rows); }
                private static KeyedRandom _Made() => default;

                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        var key = _random.For(_unit, tick, Hunger);
                        F(ref key, chunk.Hunger);
                    }
                }
            }
            """
        );

        Assert.Single(errors);
    }

    [Fact]
    public void A_generic_function_looping_over_a_chunks_key_is_refused_called_or_as_a_delegate()
    {
        var errors = Analyze(
            """
                private delegate void RefAct(ref KeyedRandom k, Span<Hunger> rows);

                private static void Fill<T>(ref KeyedRandom k, Span<Hunger> rows)
                {
                    foreach (ref var h in rows)
                        h.Value += k.Next(6);
                }

                public void Run(in Tick tick)
                {
                    RefAct act = Fill<int>;
                    foreach (var chunk in _needs.Chunks)
                    {
                        var key = _random.For(_unit, tick, Hunger);
                        Fill<long>(ref key, chunk.Hunger);
                    }
                }
            }
            """
        );

        Assert.Equal(2, errors.Length);
    }

    [Fact]
    public void A_function_looping_over_a_key_it_is_given_is_refused_as_a_delegate()
    {
        var errors = Analyze(
            """
                private delegate void RefAct(ref KeyedRandom k, Span<Hunger> rows);

                private static void Fill(ref KeyedRandom k, Span<Hunger> rows)
                {
                    foreach (ref var h in rows)
                        h.Value += k.Next(6);
                }

                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        void Outer(ref KeyedRandom k, Span<Hunger> rows) => Fill(ref k, rows);
                        RefAct act = Outer; // its caller passes a chunk's key, unseen
                        var key = _random.For(_unit, tick, Hunger);
                        act(ref key, chunk.Hunger);
                    }
                }
            }
            """
        );

        Assert.Contains("delegate", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Fact]
    public void A_lambda_looping_over_a_key_it_is_given_is_refused_wherever_it_is_made()
    {
        var errors = Analyze(
            """
                private delegate void Fill(ref KeyedRandom k, Span<Hunger> rows);

                public void Run(in Tick tick)
                {
                    Fill fill = (ref KeyedRandom k, Span<Hunger> rows) => { foreach (ref var r in rows) r.Value += k.Next(3); };
                    foreach (var chunk in _needs.Chunks)
                    {
                        var k = _random.For(_unit, tick, Hunger);
                        fill(ref k, chunk.Hunger);
                    }
                }
            }
            """
        );

        Assert.Contains("lambda", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Fact]
    public void A_function_looping_over_an_alias_of_the_key_it_is_given_is_refused()
    {
        var errors = Analyze(
            """
                private static void FillAll(ref KeyedRandom k, Span<Hunger> rows)
                {
                    ref var a = ref k;
                    foreach (ref var r in rows)
                        r.Value += a.Next(3);
                }

                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        var k = _random.For(_unit, tick, Hunger);
                        FillAll(ref k, chunk.Hunger);
                    }
                }
            }
            """
        );

        Assert.StartsWith("LOUM2004", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Fact]
    public void A_function_looping_over_a_ref_local_later_aliased_to_its_key_is_refused()
    {
        var errors = Analyze(
            """
                private static void FillAll(ref KeyedRandom k, Span<Hunger> rows)
                {
                    var spare = Spare();
                    ref var a = ref spare;
                    a = ref k; // from here, the given key
                    foreach (ref var r in rows)
                        r.Value += a.Next(3);
                }

                private static KeyedRandom Spare() => default;

                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        var k = _random.For(_unit, tick, Hunger);
                        FillAll(ref k, chunk.Hunger);
                    }
                }
            }
            """
        );

        Assert.StartsWith("LOUM2004", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "a rejection loop",
        "var k = _random.For(_unit, tick, Hunger); var tries = 0; while (k.Next(10) < 5 && tries++ < 10) { }"
    )]
    [InlineData(
        "a rejection loop beside a chunk loop",
        "var k = _random.For(_unit, tick, Hunger); foreach (var b in _needs.Chunks) { } while (k.Next(10) < 5) { }"
    )]
    [InlineData(
        "a helper looping over the row's key",
        "var k = _random.For(_unit, tick, Hunger); h.Value += Reroll(ref k);"
    )]
    public void A_rows_key_passes_in_a_chunk_loop_with_no_braces(string what, string inRow)
    {
        var errors = Analyze(
            $$"""
                private static int Reroll(ref KeyedRandom k) { var v = 0; while ((v = k.Next(10)) < 5) { } return v; }

                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                        foreach (ref var h in chunk.Hunger)
                        {
                            {{inRow}}
                        }
                }
            }
            """
        );

        Assert.True(errors.Length == 0, $"{what}: {string.Join("; ", errors)}");
    }

    [Fact]
    public void A_function_given_a_rows_key_may_loop_over_it()
    {
        var errors = Analyze(
            """
                private static int Pick(ref KeyedRandom k)
                {
                    int v;
                    do
                        v = k.Next(6);
                    while (v == 3); // a rejection loop
                    return v;
                }

                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        int Outer(ref KeyedRandom k) => Pick(ref k); // passes a row's key on, declared once a chunk
                        foreach (ref var hunger in chunk.Hunger)
                        {
                            var key = _random.For(_unit, tick, Hunger);
                            int Local(ref KeyedRandom k) { int v; do v = k.Next(6); while (v == 3); return v; }
                            hunger.Value += Local(ref key) + Pick(ref key) + Outer(ref key);
                        }
                    }
                }
            }
            """
        );

        Assert.Empty(errors);
    }

    // ---------- decision 510: a loop over a query's rows is the row's own loop

    [Fact]
    public void A_plain_draw_in_a_row_loop_is_refused()
    {
        var errors = Analyze(
            """
                public void Run(in Tick tick)
                {
                    foreach (var row in _needs)
                        row.Hunger.Value += _random.Next(3);
                }
            }
            """
        );

        var error = Assert.Single(errors);
        Assert.StartsWith("LOUM2004", error, StringComparison.Ordinal);
        Assert.Contains("'Next'", error, StringComparison.Ordinal);
        Assert.Contains("'row'", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Keyed_draws_made_before_a_row_loop_are_refused_in_it()
    {
        var errors = Analyze(
            """
                public void Run(in Tick tick)
                {
                    var draws = _random.For(_unit, tick, Hunger);
                    foreach (var row in _needs)
                        row.Hunger.Value += draws.Next(3);
                }
            }
            """
        );

        var error = Assert.Single(errors);
        Assert.StartsWith("LOUM2004", error, StringComparison.Ordinal);
        Assert.Contains("keyed draws made outside the row's loop", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_made_in_a_row_loop_passes_in_any_loop_inside_it_and_in_a_function_looping_over_it()
    {
        // The row loop's body is the row's: a loop inside it is the row's rejection loop, not a loop over rows.
        var errors = Analyze(
            """
                private static int Reroll(ref KeyedRandom k) { var v = 0; while ((v = k.Next(10)) < 5) { } return v; }

                public void Run(in Tick tick)
                {
                    foreach (var row in _needs)
                    {
                        var key = _random.For(_unit, tick, Hunger);
                        var tries = 0;
                        while (key.Next(10) < 5 && tries++ < 10)
                            row.Hunger.Value++;
                        for (var i = 0; i < 2; i++)
                            row.Hunger.Value += key.Next(2);
                        row.Hunger.Value += Reroll(ref key);
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 0, string.Join("; ", errors));
    }

    [Fact]
    public void What_a_method_draws_is_seen_alike_whichever_file_the_analyzer_reaches_first()
    {
        // Seen from its own file it's refused; from another, which LOUM2004 doesn't follow, it isn't: never by luck.
        const string Own = """
            using Loum.Core;
            using Loum.Tests.Ecs;

            class Drawing
            {
                private readonly NeedsQuery _needs = default;
                private readonly SimRandom _random = null!;
                public long Roll() => _random.Next(6);
                public void Run()
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                            hunger.Value += Roll();
                    }
                }
            }
            """;
        const string Other = """
            using Loum.Tests.Ecs;

            class Other
            {
                private readonly NeedsQuery _needs = default;
                private readonly Drawing _drawing = new();
                public void Run()
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                            hunger.Value += _drawing.Roll();
                    }
                }
            }
            """;
        for (var run = 0; run < 8; run++)
        {
            var errors = AnalyzeFiles(run % 2 == 0 ? [Own, Other] : [Other, Own]);

            Assert.Single(errors);
        }
    }

    [Theory]
    [InlineData("a local function", "int Local() => _random.Next(3); Func<int> roll = Local;")]
    [InlineData("a method", "Func<int> roll = Helper;")]
    public void A_drawing_method_taken_as_a_delegate_is_refused(string what, string before)
    {
        var errors = Analyze(
            $$"""
                private int Helper() => _random.Next(3);

                public void Run(in Tick tick)
                {
                    {{before}}
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                            hunger.Value += roll();
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{what}: {string.Join("; ", errors)}");
        Assert.Contains("delegate", errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_drawing_property_assigned_or_named_in_the_loop_passes()
    {
        var errors = Analyze(
            """
                private int Rolled
                {
                    get => _random.Next(3);
                    set { }
                }

                private string Named() => nameof(Rolled);

                public void Run(in Tick tick)
                {
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                        {
                            Rolled = (int)hunger.Value; // its setter alone runs
                            _ = nameof(Rolled) + Named(); // nothing runs
                        }
                    }
                }
            }
            """
        );

        Assert.Empty(errors);
    }

    [Fact]
    public void A_streams_draw_taken_as_a_delegate_is_refused()
    {
        var errors = Analyze(
            """
                public void Run(in Tick tick)
                {
                    Func<int, int> roll = _random.Next;
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                            hunger.Value += roll(3);
                    }
                }
            }
            """
        );

        Assert.Contains("delegate", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("by value", "private static int Roll(KeyedRandom draws) => draws.Next(6);", "", "Roll(draws)")]
    [InlineData("by in", "private static int Roll(in KeyedRandom draws) => 0;", "", "Roll(in draws)")]
    [InlineData("in a local function", "", "int Roll(KeyedRandom draws) => 0;", "Roll(draws)")]
    public void Keyed_draws_taken_other_than_by_ref_are_refused(string how, string method, string local, string call)
    {
        var errors = Analyze(
            $$"""
                {{method}}

                public void Run(in Tick tick)
                {
                    {{local}}
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                        {
                            var draws = _random.For(_unit, tick, Hunger);
                            hunger.Value += {{call}};
                        }
                    }
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{how}: {string.Join("; ", errors)}");
        Assert.StartsWith("LOUM2005: Parameter 'draws'", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("from a condition", "var copy = tick.Number > 0 ? draws : draws;", "")]
    [InlineData("from a switch", "var copy = tick.Number switch { _ => draws };", "")]
    [InlineData("from a cast", "var copy = (KeyedRandom)draws;", "")]
    [InlineData("by a readonly reference", "ref readonly var copy = ref draws;", "")]
    [InlineData("returned by value", "", "private static KeyedRandom Copy(ref KeyedRandom keys) => keys;")]
    [InlineData("as out", "", "private static void Make(out KeyedRandom keys) => keys = default;")]
    [InlineData(
        "from a ref return",
        "var copy = Same(ref draws);",
        "private static ref KeyedRandom Same(ref KeyedRandom keys) => ref keys;"
    )]
    [InlineData("by an is pattern", "if (draws is var copy) _ = copy.Next(6);", "")]
    [InlineData("by a property pattern", "if (draws is { } copy) _ = copy.Next(6);", "")]
    [InlineData("by a case pattern", "switch (draws) { case var copy: _ = copy.Next(6); break; }", "")]
    [InlineData(
        "through generic code",
        "var copy = Same(draws);",
        "private static T Same<T>(T x) where T : allows ref struct => x;"
    )]
    public void Other_copies_of_keyed_draws_are_refused(string how, string inRun, string method)
    {
        var errors = Analyze(
            $$"""
                {{method}}

                public void Run(in Tick tick)
                {
                    var draws = _random.For(_unit, tick, Hunger);
                    {{inRun}}
                }
            }
            """
        );

        Assert.True(errors.Length == 1, $"{how}: {string.Join("; ", errors)}");
        Assert.StartsWith("LOUM2005", errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_return_by_readonly_reference_is_refused_as_what_it_is()
    {
        var errors = Analyze(
            """
                private static ref readonly KeyedRandom Get(ref KeyedRandom keys) => ref keys;
            }
            """
        );

        Assert.Contains("readonly reference", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Fact]
    public void A_copy_of_keyed_draws_is_refused()
    {
        var errors = Analyze(
            """
                public void Run(in Tick tick)
                {
                    var draws = _random.For(_unit, tick, Hunger);
                    var copy = draws;
                    _ = draws.Next(6) + copy.Next(6); // the same roll twice
                }
            }
            """
        );

        Assert.StartsWith("LOUM2005", Assert.Single(errors), StringComparison.Ordinal);
    }

    // ---------- passed

    [Fact]
    public void Keyed_draws_made_in_the_row_pass_in_any_loop_inside_it()
    {
        var errors = Analyze(
            """
                private static int Roll(ref KeyedRandom draws) => draws.Next(6);

                public void Run(in Tick tick)
                {
                    var once = _random.Next(3); // one draw a tick, in no row's order
                    foreach (var chunk in _needs.Chunks)
                    {
                        foreach (ref var hunger in chunk.Hunger)
                        {
                            var draws = _random.For(_unit, tick, Hunger);
                            for (var i = 0; i < 3; i++) // several draws from one key
                                hunger.Value += draws.Next(6);
                            var v = 0;
                            while (v < 2) // a rejection loop
                                v = draws.Next(6);
                            hunger.Value += once + v + (int)draws.Range(0, 2) + (draws.Chance(10) ? 1 : 0);
                            hunger.Value += Roll(ref draws) + Roll(ref draws);
                            var pair = _random.For(_unit, tick, _bite).And(_other); // a pair, by both
                            hunger.Value += pair.Next(6) + _random.For(_unit, tick, _bite).And(_other).Next(6);
                            ref var same = ref draws; // a reference, not a copy
                            hunger.Value += same.Next(6);
                            static int Local(ref KeyedRandom keys) => keys.Next(6); // the row's key, by ref
                            hunger.Value += Local(ref draws);
                            var other = _random.For(_other, tick, Hunger);
                            ref var pick = ref (hunger.Value > 3 ? ref draws : ref other); // either row key
                            hunger.Value += pick.Next(6);
                        }
                    }
                }
            }
            """
        );

        Assert.Empty(errors);
    }

    [Fact]
    public void A_draw_in_a_loop_over_anything_but_a_query_passes()
    {
        var errors = Analyze(
            """
                public void Run(in Tick tick)
                {
                    foreach (var i in new[] { 1, 2, 3 })
                        _ = _random.Next(i);
                }
            }
            """
        );

        Assert.Empty(errors);
    }

    private static readonly MetadataReference[] References = AppDomain
        .CurrentDomain.GetAssemblies()
        .AsValueEnumerable()
        .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
        .Append(typeof(World).Assembly)
        .Append(typeof(NeedsQuery).Assembly)
        .Distinct()
        .Select(assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location))
        .ToArray();

    // The LOUM2004 and LOUM2005 errors, as "id: message". A compile error, or the analyzer throwing (AD0001), fails
    // the test first, so neither can pass as "no finding".
    private static string[] Analyze(string source) => AnalyzeFiles([Prelude + source]);

    private static string[] AnalyzeFiles(string[] sources)
    {
        var compilation = CSharpCompilation.Create(
            "Game.Rules",
            [
                .. sources
                    .AsValueEnumerable()
                    .Select(source =>
                        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest))
                    ),
            ],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var compileErrors = compilation
            .GetDiagnostics()
            .AsValueEnumerable()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.True(compileErrors.Length == 0, compileErrors.AsValueEnumerable().JoinToString("\n"));

        var all = compilation.WithAnalyzers([new KeyedDrawAnalyzer()]).GetAnalyzerDiagnosticsAsync().Result;
        Assert.DoesNotContain(all, d => d.Id == "AD0001");
        return all.AsValueEnumerable()
            .Where(d => d.Id is "LOUM2004" or "LOUM2005")
            .Select(d => $"{d.Id}: {d.GetMessage(CultureInfo.InvariantCulture)}")
            .ToArray();
    }
}

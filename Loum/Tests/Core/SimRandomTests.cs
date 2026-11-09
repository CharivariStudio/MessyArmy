using Loum.Core;

namespace Loum.Tests.Core;

/// <summary>
/// The sim's random streams: RandN's ChaCha8 behind SimRandom (decisions 62 and 63), the same
/// numbers on every platform and run. The pinned values come from a separate script calling RandN
/// directly with the same seed expansion, so they catch a change in the wrapper or in RandN (a new
/// version may change what a seed gives: the package is pinned, these say when).
/// </summary>
public class SimRandomTests
{
    private static readonly ulong Stream = SimRandom.StreamOf("Loum.Tests.Stream");

    [Fact]
    public void A_stream_name_has_a_fixed_key()
    {
        Assert.Equal(1530260587680729733UL, Stream);
    }

    [Fact]
    public void A_seed_and_a_stream_always_give_the_same_bits()
    {
        var random = new SimRandom(42, Stream);

        Assert.Equal(
            [836425229u, 1229767254u, 3904681649u, 4235934667u, 2937311369u],
            ValueEnumerable.Range(0, 5).Select(_ => random.NextUInt()).ToArray()
        );
    }

    [Fact]
    public void Next_gives_the_pinned_values()
    {
        var random = new SimRandom(42, Stream);

        Assert.Equal([3, 2, 1, 6, 6, 2, 4, 4], ValueEnumerable.Range(0, 8).Select(_ => random.Next(7)).ToArray());
    }

    [Fact]
    public void Range_gives_the_pinned_values_past_32_bits()
    {
        var random = new SimRandom(42, Stream);

        Assert.Equal(
            [-861544490492L, -133346764519L, -617329899230L, 58077751861L],
            ValueEnumerable.Range(0, 4).Select(_ => random.Range(-1_000_000_000_000L, 1_000_000_000_000L)).ToArray()
        );
    }

    [Fact]
    public void Next_is_uniform()
    {
        // 70,000 rolls of 7: each value about 10,000 times. A bias like taking the bits modulo the
        // bound would show at large bounds; at 7 it's a check that no value is favoured.
        var random = new SimRandom(1, 2);
        var counts = new int[7];
        for (var i = 0; i < 70_000; i++)
            counts[random.Next(7)]++;

        Assert.All(counts, count => Assert.InRange(count, 9_600, 10_400));
    }

    [Fact]
    public void Next_refuses_an_empty_bound()
    {
        var random = new SimRandom(1, 2);

        Assert.Equal(0, random.Next(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => random.Next(0));
    }

    [Fact]
    public void Range_covers_both_ends()
    {
        var random = new SimRandom(3, 4);

        Assert.Equal(
            [-2L, -1L, 0L, 1L, 2L],
            ValueEnumerable.Range(0, 1_000).Select(_ => random.Range(-2, 2)).Distinct().Order().ToArray()
        );
        Assert.Equal(5L, random.Range(5, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => random.Range(2, 1));
    }

    [Fact]
    public void Range_over_all_of_long_reaches_both_halves()
    {
        var random = new SimRandom(3, 4);
        var values = ValueEnumerable.Range(0, 1_000).Select(_ => random.Range(long.MinValue, long.MaxValue)).ToList();

        Assert.Contains(values, value => value < 0);
        Assert.Contains(values, value => value > 0);
    }

    [Fact]
    public void Chance_is_never_at_0_and_always_at_100()
    {
        var random = new SimRandom(5, 6);

        Assert.DoesNotContain(true, ValueEnumerable.Range(0, 1_000).Select(_ => random.Chance(0)).ToArray());
        Assert.DoesNotContain(false, ValueEnumerable.Range(0, 1_000).Select(_ => random.Chance(100)).ToArray());
    }

    [Fact]
    public void A_restored_position_resumes_the_same_numbers()
    {
        // What a save does: keep the position, restore it into a stream of the same seed.
        var played = new SimRandom(42, Stream);
        for (var i = 0; i < 37; i++)
            played.NextUInt();
        var saved = played.Position;
        var expected = ValueEnumerable.Range(0, 10).Select(_ => played.Next(1_000)).ToList();

        var loaded = new SimRandom(42, Stream) { Position = saved };

        Assert.Equal(expected, ValueEnumerable.Range(0, 10).Select(_ => loaded.Next(1_000)).ToArray());
    }

    [Theory]
    [InlineData(42UL, 7UL, 5UL)]
    [InlineData(1UL, 0UL, 0UL)]
    [InlineData(ulong.MaxValue, 0x9E3779B97F4A7C15UL, 1UL << 40)]
    public void A_block_is_the_words_a_stream_reads_there(ulong seed, ulong stream, ulong block)
    {
        // Decision 340: the stateless block is ChaCha8's, word for word what a stream of the pair gives.
        var random = new SimRandom(seed, stream) { Position = (block, 0) };
        var expected = new uint[16];
        for (var i = 0; i < 16; i++)
            expected[i] = random.NextUInt();
        var words = new uint[16];

        SimRandom.Block(seed, stream, block, words);

        Assert.Equal(expected, words);
        Assert.Throws<ArgumentException>(() => SimRandom.Block(seed, stream, block, new uint[15]));
    }

    // ---------- keyed draws (decisions 409 and 418)

    private static readonly DrawPurpose Lay = DrawPurpose.Of("lay");
    private static readonly DrawPurpose Hatch = DrawPurpose.Of("hatch");

    private static uint[] Words(KeyedRandom draws, int count)
    {
        var words = new uint[count];
        for (var i = 0; i < count; i++)
            words[i] = draws.NextUInt();
        return words;
    }

    private static uint[] Words(SimRandom random, long unit, long tick, int count, DrawPurpose? purpose = null) =>
        Words(random.For(new SimId(unit), new Tick(tick), purpose ?? Lay), count);

    [Fact]
    public void A_keyed_draw_is_the_words_of_its_own_blocks_from_its_ticks_counter()
    {
        var random = new SimRandom(42, Stream);
        var key = new DrawKey(42, Stream, SimRandom.StreamOf("lay"), 0, 7);
        var expected = new uint[48];
        for (var block = 0; block < 3; block++)
            SimRandom.Block(key, (5UL << 24) + (ulong)block, expected.AsSpan(block * 16, 16));

        Assert.Equal(expected, Words(random, unit: 7, tick: 5, 48));
    }

    [Fact]
    public void A_keyed_draw_depends_on_its_unit_tick_and_purpose_only_and_moves_no_stream()
    {
        var random = new SimRandom(42, Stream);
        var plain = new SimRandom(42, Stream);
        plain.NextUInt();

        var first = Words(random, 3, 10, 8);

        Assert.Equal(first, Words(random, 3, 10, 8)); // again, in any order and after anything
        random.NextUInt();
        Assert.Equal(first, Words(random, 3, 10, 8));
        Assert.NotEqual(first, Words(random, 4, 10, 8));
        Assert.NotEqual(first, Words(random, 3, 11, 8));
        Assert.NotEqual(first, Words(random, 3, 10, 8, Hatch)); // laying and hatching draw apart
        Assert.NotEqual(first, Words(new SimRandom(43, Stream), 3, 10, 8));
        Assert.NotEqual(first, Words(new SimRandom(42, SimRandom.StreamOf("another")), 3, 10, 8));
        Assert.Equal(plain.Position, random.Position); // only the plain draw moved it
    }

    [Fact]
    public void A_pair_is_keyed_by_both_and_in_its_own_order()
    {
        var random = new SimRandom(42, Stream);
        var alone = Words(random, 3, 10, 8);
        var pair = Words(random.For(new SimId(3), new Tick(10), Lay).And(new SimId(9)), 8);

        Assert.Equal(pair, Words(random.For(new SimId(3), new Tick(10), Lay).And(new SimId(9)), 8));
        Assert.NotEqual(alone, pair);
        Assert.NotEqual(pair, Words(random.For(new SimId(3), new Tick(10), Lay).And(new SimId(8)), 8));
        Assert.NotEqual(pair, Words(random.For(new SimId(9), new Tick(10), Lay).And(new SimId(3)), 8));
    }

    [Fact]
    public void Keys_differing_anywhere_share_no_word()
    {
        // Each lane in turn, its neighbours as close as can be: a tick and the next, a unit and the one after, two
        // purposes, a pair and its unit alone. A tick's last block and the next tick's first are the test below.
        var random = new SimRandom(42, Stream);
        var seen = new HashSet<uint>();
        var words = 0;
        foreach (
            var draws in (uint[][])
                [
                    Words(random, 3, 10, 64),
                    Words(random, 3, 11, 64),
                    Words(random, 4, 10, 64),
                    Words(random, 3, 10, 64, Hatch),
                    Words(random.For(new SimId(3), new Tick(10), Lay).And(new SimId(4)), 64),
                    Words(random.For(new SimId(4), new Tick(10), Lay).And(new SimId(3)), 64),
                ]
        )
        {
            foreach (var word in draws)
            {
                seen.Add(word);
                words++;
            }
        }

        Assert.True(seen.Count >= words - 1, $"{words - seen.Count} words alike"); // a chance pair of 32 bits: once in 2^32 · 384²/2
    }

    [Fact]
    public void A_ticks_last_block_and_the_next_ticks_first_are_apart()
    {
        // The counter is the tick above 24 bits and the block below: block 2^24 - 1 of tick 10, the last a key could
        // read, 268 million words in, and block 0 of tick 11, its first draws. Reading that far in a test would take
        // minutes, so the blocks are asked for directly, and tick 11's draws checked to be its block 0.
        var key = new DrawKey(42, Stream, SimRandom.StreamOf("lay"), 0, 3);
        var last = new uint[16];
        var next = new uint[16];
        SimRandom.Block(key, (10UL << 24) | 0xFF_FFFF, last);
        SimRandom.Block(key, 11UL << 24, next);

        Assert.NotEqual(last, next);
        Assert.Empty(last.AsValueEnumerable().Intersect(next).ToArray());
        Assert.Equal(next, Words(new SimRandom(42, Stream), unit: 3, tick: 11, 16));
    }

    [Fact]
    public void A_keyed_draw_reads_as_many_words_as_its_draws_need()
    {
        var draws = new SimRandom(42, Stream).For(new SimId(1), new Tick(1), Lay);
        var hits = 0;
        for (var i = 0; i < 10_000; i++) // far past s4a's 64 words, which threw
        {
            if (draws.Chance(10))
                hits++;
        }

        Assert.InRange(hits, 800, 1_200);
    }

    [Fact]
    public void A_keyed_draw_of_no_unit_is_refused()
    {
        var random = new SimRandom(42, Stream);

        Assert.Throws<ArgumentOutOfRangeException>(() => _ = random.For(default, new Tick(1), Lay).NextUInt());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = random.For(new SimId(1), new Tick(1), Lay).And(default).NextUInt()
        );
        Assert.Throws<ArgumentException>(() => DrawPurpose.Of(""));
    }

    [Fact]
    public void A_key_pairs_once()
    {
        var random = new SimRandom(42, Stream);

        // A third unit would replace the second, so (a, b, c) would draw as (a, c).
        Assert.Throws<InvalidOperationException>(() =>
            _ = random.For(new SimId(1), new Tick(1), Lay).And(new SimId(2)).And(new SimId(3)).NextUInt()
        );
    }

    [Fact]
    public void A_key_not_from_a_stream_draws_nothing()
    {
        // Its key all zeros: every unit and tick would share its words.
        Assert.Throws<InvalidOperationException>(() => _ = default(KeyedRandom).NextUInt());
        Assert.Throws<InvalidOperationException>(() => _ = new KeyedRandom().Next(6));
        Assert.Throws<InvalidOperationException>(() => _ = default(KeyedRandom).And(new SimId(1)).NextUInt());
        Assert.Throws<InvalidOperationException>(() => _ = default(KeyedRandom).Chance(100)); // reads no word, still refused
        Assert.Throws<InvalidOperationException>(() => _ = default(KeyedRandom).Range(4, 4));
    }

    [Fact]
    public void A_keyed_draw_stays_in_its_bounds_and_refuses_none()
    {
        var random = new SimRandom(42, Stream);
        for (var unit = 1L; unit <= 2_000; unit++)
        {
            var draws = random.For(new SimId(unit), new Tick(unit), Lay);
            Assert.InRange(draws.Next(6), 0, 5);
            Assert.InRange(draws.Range(-3, 3), -3, 3);
            Assert.InRange(draws.Range(0, 1L << 40), 0, 1L << 40);
            Assert.Equal(long.MinValue + 7, draws.Range(long.MinValue + 7, long.MinValue + 7));
            _ = draws.Range(long.MinValue, long.MaxValue); // every value: no bound to break
            Assert.True(draws.Chance(100));
            Assert.False(draws.Chance(0));
        }
        var bad = random.For(new SimId(1), new Tick(1), Lay);
        var below = false;
        var reversed = false;
        try
        {
            bad.Next(0);
        }
        catch (ArgumentOutOfRangeException)
        {
            below = true;
        }
        try
        {
            bad.Range(2, 1);
        }
        catch (ArgumentOutOfRangeException)
        {
            reversed = true;
        }
        Assert.True(below && reversed);
    }

    [Fact]
    public void A_keyed_chance_is_about_what_it_says()
    {
        var random = new SimRandom(42, Stream);
        var hits = 0;
        for (var unit = 1L; unit <= 100_000; unit++)
        {
            if (random.For(new SimId(unit), new Tick(9), Lay).Chance(10))
                hits++;
        }

        Assert.InRange(hits, 9_500, 10_500);
    }
}

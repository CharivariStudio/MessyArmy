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
}

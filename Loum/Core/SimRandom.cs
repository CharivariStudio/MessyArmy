using System.Numerics;
using RandN.Distributions;
using RandN.Rngs;

namespace Loum.Core;

/// <summary>
/// Deterministic random numbers, identical on every platform and every run with the same seed:
/// RandN's ChaCha8 and its uniform integer distributions, which RandN marks portable (decision
/// 63). Each system draws from its own stream, seeded from the sim's seed and the system's type
/// (decision 62), so adding a roll in one system, or a new system, never shifts another's.
/// Integers only: no float in the sim. RandN stays behind this class: no RandN type reaches game
/// code, and swapping the generator touches this file only.
/// </summary>
public sealed class SimRandom
{
    private const uint ChaCha8 = 4; // double rounds: ChaCha8, fast and far beyond what a game needs

    private readonly ChaCha _rng;
    private readonly ulong _seed;
    private readonly ulong _stream;

    /// <summary>The stream <paramref name="stream"/> of <paramref name="seed"/>: same pair, same numbers.</summary>
    internal SimRandom(ulong seed, ulong stream)
    {
        _seed = seed;
        _stream = stream;
        // ChaCha's 256-bit key from the 64-bit seed (SplitMix64); the stream is ChaCha's own.
        Span<uint> key = stackalloc uint[8];
        var x = seed;
        for (var i = 0; i < key.Length; i += 2)
        {
            var z = Next64(ref x);
            key[i] = (uint)z;
            key[i + 1] = (uint)(z >> 32);
        }
        _rng = ChaCha.Create(new ChaCha.Seed(key, stream), ChaCha8);
    }

    /// <summary>The next 32 random bits.</summary>
    public uint NextUInt() => _rng.NextUInt32();

    /// <summary>A value in [0, <paramref name="maxExclusive"/>), every value equally likely.</summary>
    public int Next(int maxExclusive)
    {
        if (maxExclusive <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), "The bound is at least 1.");
        return Uniform.Int32.Create(0, maxExclusive).Sample(_rng);
    }

    /// <summary>A value in [<paramref name="min"/>, <paramref name="max"/>], both inclusive, every value equally likely.</summary>
    public long Range(long min, long max)
    {
        if (max < min)
            throw new ArgumentOutOfRangeException(nameof(max), "max is below min.");
        return Uniform.Int64.CreateInclusive(min, max).Sample(_rng);
    }

    /// <summary>True <paramref name="percent"/> times out of 100.</summary>
    public bool Chance(int percent) => percent >= 100 || (percent > 0 && Next(100) < percent);

    /// <summary>
    /// The draws of <paramref name="unit"/> at <paramref name="tick"/> for <paramref name="purpose"/> (decisions 409
    /// and 418): what a system draws per row, inside a query's loop, where a plain draw doesn't compile (LOUM2004).
    /// Keyed by this stream, the purpose, the unit and the tick, never by the order rows come in, so a unit draws the
    /// same in any row order, on any worker and after a load, as Loum's own hooks draw (decision 340); two purposes, a
    /// unit laying and hatching, draw apart. <see cref="KeyedRandom.And"/> keys a pair by both units. It moves this
    /// stream nowhere and a save holds nothing of it. Draw as many as needed from one <see cref="KeyedRandom"/>, passed
    /// only by <c>ref</c> (LOUM2005): a copy would draw the same words again.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="unit"/> is no unit's, <c>default</c>.</exception>
    public KeyedRandom For(SimId unit, in Tick tick, DrawPurpose purpose)
    {
        if (unit.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(unit),
                "Key a draw by a unit's SimId, from 1: default is no unit."
            );
        }
        return new(new DrawKey(_seed, _stream, purpose.Key, 0, (ulong)unit.Value), tick.Number);
    }

    /// <summary>How many words a ChaCha block holds: a stream's place in one is below it.</summary>
    internal const uint BlockWords = 16;

    /// <summary>Where the stream is, for a save: restoring it resumes the exact same numbers.</summary>
    internal (ulong Block, uint Word) Position
    {
        get => (_rng.Position.Block, _rng.Position.Word);
        set => _rng.Position = new ChaCha.Counter(value.Block, value.Word);
    }

    /// <summary>
    /// One ChaCha8 block, without a stream to keep: the 16 words the stream <paramref name="stream"/> of
    /// <paramref name="seed"/> gives at block <paramref name="block"/>, the same words a <see cref="SimRandom"/> of that
    /// pair reads there. What tests the ChaCha8 a keyed draw shares against RandN's.
    /// </summary>
    internal static void Block(ulong seed, ulong stream, ulong block, Span<uint> words)
    {
        if (words.Length < 16)
            throw new ArgumentException("A block is 16 words.", nameof(words));
        Span<uint> state = stackalloc uint[16];
        state[0] = 0x61707865; // "expand 32-byte k"
        state[1] = 0x3320646E;
        state[2] = 0x79622D32;
        state[3] = 0x6B206574;
        var x = seed;
        for (var i = 4; i < 12; i += 2)
        {
            var z = Next64(ref x);
            state[i] = (uint)z;
            state[i + 1] = (uint)(z >> 32);
        }
        state[12] = (uint)block;
        state[13] = (uint)(block >> 32);
        state[14] = (uint)stream;
        state[15] = (uint)(stream >> 32);
        Rounds(state, words);
    }

    /// <summary>
    /// One ChaCha8 block of a keyed draw (decision 418), counter <paramref name="counter"/>: the seed, the stream, the
    /// purpose and the other unit each fill a quarter of ChaCha's key, each through a bijection, and the unit its nonce.
    /// So two keys that differ anywhere differ in ChaCha's input, and no two share a word: nothing is hashed together.
    /// </summary>
    internal static void Block(in DrawKey key, ulong counter, Span<uint> words)
    {
        Span<uint> state = stackalloc uint[16];
        state[0] = 0x61707865; // "expand 32-byte k"
        state[1] = 0x3320646E;
        state[2] = 0x79622D32;
        state[3] = 0x6B206574;
        Lane(state, 4, key.Seed);
        Lane(state, 6, key.Stream);
        Lane(state, 8, key.Purpose);
        Lane(state, 10, key.Other);
        state[12] = (uint)counter;
        state[13] = (uint)(counter >> 32);
        state[14] = (uint)key.Unit;
        state[15] = (uint)(key.Unit >> 32);
        Rounds(state, words);

        // SplitMix64's finalizer: a bijection, so a lane's 64 bits are spread over its words and none collide.
        static void Lane(Span<uint> state, int at, ulong value)
        {
            var z = value;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            state[at] = (uint)z;
            state[at + 1] = (uint)(z >> 32);
        }
    }

    private static void Rounds(ReadOnlySpan<uint> state, Span<uint> words)
    {
        state.CopyTo(words);
        for (var round = 0; round < ChaCha8; round++)
        {
            Quarter(words, 0, 4, 8, 12);
            Quarter(words, 1, 5, 9, 13);
            Quarter(words, 2, 6, 10, 14);
            Quarter(words, 3, 7, 11, 15);
            Quarter(words, 0, 5, 10, 15);
            Quarter(words, 1, 6, 11, 12);
            Quarter(words, 2, 7, 8, 13);
            Quarter(words, 3, 4, 9, 14);
        }
        for (var i = 0; i < 16; i++)
            words[i] += state[i];
    }

    private static void Quarter(Span<uint> s, int a, int b, int c, int d)
    {
        s[a] += s[b];
        s[d] = BitOperations.RotateLeft(s[d] ^ s[a], 16);
        s[c] += s[d];
        s[b] = BitOperations.RotateLeft(s[b] ^ s[c], 12);
        s[a] += s[b];
        s[d] = BitOperations.RotateLeft(s[d] ^ s[a], 8);
        s[c] += s[d];
        s[b] = BitOperations.RotateLeft(s[b] ^ s[c], 7);
    }

    /// <summary>A stable 64-bit key for a stream name, the same in every process (FNV-1a over UTF-16).</summary>
    internal static ulong StreamOf(string name)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in name)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private static ulong Next64(ref ulong x)
    {
        var z = x += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>
    /// Lemire's method on one word (decision 340): its value in [0, <paramref name="range"/>), or
    /// false when the word is one of the few that would bias it and the next must be read.
    /// </summary>
    internal static bool Scaled(uint word, uint range, out uint value)
    {
        var m = (ulong)word * range;
        value = (uint)(m >> 32);
        var low = (uint)m;
        return low >= range || low >= unchecked(0u - range) % range;
    }
}

/// <summary>
/// What a keyed draw is for (decision 418): <c>private static readonly DrawPurpose Lay = DrawPurpose.Of("lay");</c>,
/// declared once by the system that draws, so two of its loops keyed by the same unit and tick draw apart. Named, so a
/// purpose added never moves another's draws. LOUM2004 takes only a declared one, never one made in a loop.
/// </summary>
public readonly struct DrawPurpose
{
    private DrawPurpose(ulong key) => Key = key;

    /// <summary>Its key: the name's, FNV-1a, so two names of one system collide once in 2^64.</summary>
    internal ulong Key { get; }

    /// <summary>The purpose named <paramref name="name"/>: the same in every process and build.</summary>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty.</exception>
    public static DrawPurpose Of(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new(SimRandom.StreamOf(name));
    }
}

/// <summary>What keys a draw (decision 418): each a lane of ChaCha's input of its own, so no two keys share a word.</summary>
/// <param name="Seed">The sim's seed.</param>
/// <param name="Stream">The system's stream, or an effect line's key.</param>
/// <param name="Purpose">The draw's purpose.</param>
/// <param name="Other">The pair's other unit, 0 for none.</param>
/// <param name="Unit">The unit, or a type's subject.</param>
internal readonly record struct DrawKey(ulong Seed, ulong Stream, ulong Purpose, ulong Other, ulong Unit);

/// <summary>
/// The draws keyed by a stream, a purpose, a subject, perhaps a second, and a tick (decisions 340, 409 and 418): ChaCha8
/// blocks of their own read in order, as many as the draws need, each draw unbiased. The counter is the tick above 24
/// bits and the block below, so a key has 2^24 blocks a tick, 268 million words, past what any tick draws. Made by
/// <see cref="SimRandom.For"/>, used where it's made: it holds its words itself, so it allocates nothing, and no save
/// holds it, since the same key gives the same words. Passed only by <c>ref</c> (LOUM2005): a copy reads the same words.
/// </summary>
public ref struct KeyedRandom
{
    private const int BlockBits = 24;

    private readonly DrawKey _key;
    private readonly ulong _first;
    private readonly bool _made; // false for default or new KeyedRandom(), whose all-zero key every unit would share
    private Words _words;
    private long _next;

    internal KeyedRandom(DrawKey key, long tick)
    {
        _key = key;
        _first = unchecked((ulong)tick << BlockBits);
        _made = true;
        _next = 0;
    }

    /// <summary>
    /// The draws of the pair of this unit and <paramref name="other"/> (decision 418), from their first word: an
    /// attacker's roll against each target, the same whatever order rows come in. The pair is ordered: (A, B) draws
    /// apart from (B, A). A symmetric event, two units becoming friends, orders its pair itself, by <see cref="SimId"/>
    /// say, so both sides draw alike.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="other"/> is no unit's, <c>default</c>.</exception>
    /// <exception cref="InvalidOperationException">This key is a pair already: a third unit would replace the second.</exception>
    public readonly KeyedRandom And(SimId other)
    {
        Made();
        if (_key.Other != 0)
        {
            throw new InvalidOperationException(
                "A key pairs once: For(a, tick, purpose).And(b), never .And(b).And(c), which would draw as (a, c)."
            );
        }
        if (other.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(other),
                "Pair a draw with a unit's SimId, from 1: default is no unit."
            );
        }
        return new(_key with { Other = (ulong)other.Value }, (long)(_first >> BlockBits));
    }

    /// <summary>The next 32 random bits.</summary>
    public uint NextUInt()
    {
        Made();
        return Word();
    }

    /// <summary>A value in [0, <paramref name="maxExclusive"/>), every value equally likely.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxExclusive"/> is below 1.</exception>
    public int Next(int maxExclusive)
    {
        if (maxExclusive <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), "The bound is at least 1.");
        Made();
        return (int)Below((ulong)maxExclusive);
    }

    /// <summary>A value in [<paramref name="min"/>, <paramref name="max"/>], both inclusive, every value equally likely.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="max"/> is below <paramref name="min"/>.</exception>
    public long Range(long min, long max)
    {
        if (max < min)
            throw new ArgumentOutOfRangeException(nameof(max), "max is below min.");
        Made();
        return unchecked(min + (long)Below((ulong)(max - min) + 1));
    }

    /// <summary>True <paramref name="percent"/> times out of 100.</summary>
    public bool Chance(long percent)
    {
        Made();
        return percent >= 100 || (percent > 0 && (long)Below(100) < percent);
    }

    // Every draw first, even one that reads no word, a Chance(100) or a Next(1): a key all zeros every unit would share.
    private readonly void Made()
    {
        if (!_made)
        {
            throw new InvalidOperationException(
                "A KeyedRandom comes from SimRandom.For: a default one would give every unit the same words."
            );
        }
    }

    // A value in [0, range) with no bias, a word refused now and then; a range of 0 is all 2^64 values.
    private ulong Below(ulong range)
    {
        if (range == 1)
            return 0;
        if (range is > 0 and <= uint.MaxValue)
        {
            uint value;
            while (!SimRandom.Scaled(Word(), (uint)range, out value)) { }
            return value;
        }
        while (true) // Lemire's method on two words, for a range past 2^32
        {
            var word = ((ulong)Word() << 32) | Word();
            if (range == 0)
                return word;
            var high = Math.BigMul(word, range, out var low);
            if (low >= range || low >= unchecked(0 - range) % range)
                return high;
        }
    }

    // A key past 2^24 blocks in a tick would read the next tick's first: 268 million words, which no tick reaches.
    private uint Word()
    {
        if (_next % 16 == 0)
            SimRandom.Block(_key, _first + (ulong)(_next / 16), _words);
        return _words[(int)(_next++ % 16)];
    }

    [System.Runtime.CompilerServices.InlineArray(16)]
    private struct Words
    {
        private uint _word;
    }
}

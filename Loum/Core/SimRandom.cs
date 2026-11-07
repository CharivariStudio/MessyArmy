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

    /// <summary>The stream <paramref name="stream"/> of <paramref name="seed"/>: same pair, same numbers.</summary>
    internal SimRandom(ulong seed, ulong stream)
    {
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

    /// <summary>Where the stream is, for a save: restoring it resumes the exact same numbers.</summary>
    internal (ulong Block, uint Word) Position
    {
        get => (_rng.Position.Block, _rng.Position.Word);
        set => _rng.Position = new ChaCha.Counter(value.Block, value.Word);
    }

    /// <summary>
    /// One ChaCha8 block, without a stream to keep (decision 340): the 16 words the stream
    /// <paramref name="stream"/> of <paramref name="seed"/> gives at block <paramref name="block"/>,
    /// the same words a <see cref="SimRandom"/> of that pair reads there. A pure function: what
    /// an effect draws from depends on its seed, line, subject and tick only.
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
}

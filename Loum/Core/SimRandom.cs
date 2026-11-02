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

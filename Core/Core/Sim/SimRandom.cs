namespace Messy.Core.Sim;

/// <summary>
/// Deterministic random numbers (xoshiro128**), identical on every platform. Each system draws
/// from its own stream, so adding a roll in one system never shifts another's results.
/// </summary>
public sealed class SimRandom
{
    private uint _s0, _s1, _s2, _s3;

    public SimRandom(ulong seed, string stream)
    {
        // SplitMix64 over the seed mixed with a stable hash of the stream name.
        var x = seed ^ StableHash(stream);
        _s0 = (uint)Next64(ref x);
        _s1 = (uint)Next64(ref x);
        _s2 = (uint)Next64(ref x);
        _s3 = (uint)Next64(ref x);
        if ((_s0 | _s1 | _s2 | _s3) == 0) _s0 = 1;
    }

    public uint NextUInt()
    {
        var result = RotateLeft(_s1 * 5, 7) * 9;
        var t = _s1 << 9;
        _s2 ^= _s0;
        _s3 ^= _s1;
        _s1 ^= _s2;
        _s0 ^= _s3;
        _s2 ^= t;
        _s3 = RotateLeft(_s3, 11);
        return result;
    }

    /// <summary>A value in [0, maxExclusive), without modulo bias.</summary>
    public int Next(int maxExclusive)
    {
        if (maxExclusive <= 0) throw new ArgumentOutOfRangeException(nameof(maxExclusive));
        var bound = (uint)maxExclusive;
        var threshold = (uint)(-bound % bound);
        while (true)
        {
            var r = NextUInt();
            if (r >= threshold) return (int)(r % bound);
        }
    }

    /// <summary>A value in [min, max], both inclusive.</summary>
    public long Range(long min, long max)
    {
        if (max < min) throw new ArgumentOutOfRangeException(nameof(max));
        var span = max - min + 1;
        if (span <= int.MaxValue) return min + Next((int)span);
        var r = ((ulong)NextUInt() << 32) | NextUInt();
        return min + (long)(r % (ulong)span);
    }

    /// <summary>True `percent` times out of 100.</summary>
    public bool Chance(int percent) => percent >= 100 || (percent > 0 && Next(100) < percent);

    private static uint RotateLeft(uint x, int k) => (x << k) | (x >> (32 - k));

    private static ulong Next64(ref ulong x)
    {
        var z = x += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    // string.GetHashCode is randomized per process; this one is not (FNV-1a).
    private static ulong StableHash(string text)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in text)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        return hash;
    }
}

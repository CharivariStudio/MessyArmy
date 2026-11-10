namespace Loum.Tests.Support;

/// <summary>
/// std::mt19937, the generator the path benchmark drew its grids with: the same seed gives the same grid here, on
/// every platform, as it did there.
/// </summary>
internal sealed class Mt19937
{
    private const int Size = 624,
        Shift = 397;
    private readonly uint[] _state = new uint[Size];
    private int _at = Size;

    internal Mt19937(uint seed)
    {
        _state[0] = seed;
        for (var i = 1; i < Size; i++)
            _state[i] = (1_812_433_253u * (_state[i - 1] ^ (_state[i - 1] >> 30))) + (uint)i;
    }

    /// <summary>The next 32 bits.</summary>
    internal uint Next()
    {
        if (_at >= Size)
            Twist();
        var word = _state[_at++];
        word ^= word >> 11;
        word ^= (word << 7) & 0x9D2C_5680u;
        word ^= (word << 15) & 0xEFC6_0000u;
        return word ^ (word >> 18);
    }

    /// <summary>The next draw below <paramref name="bound"/>, as the benchmark took it: the remainder.</summary>
    internal int Below(int bound) => (int)(Next() % (uint)bound);

    private void Twist()
    {
        for (var i = 0; i < Size; i++)
        {
            var mixed = (_state[i] & 0x8000_0000u) | (_state[(i + 1) % Size] & 0x7FFF_FFFFu);
            _state[i] = _state[(i + Shift) % Size] ^ (mixed >> 1) ^ ((mixed & 1) != 0 ? 0x9908_B0DFu : 0u);
        }
        _at = 0;
    }
}

/// <summary>A grid of costs to search, with the pairs of tiles to search it between.</summary>
/// <param name="Name">What a failed check says of it.</param>
/// <param name="Costs">One a tile, row by row; 0 a tile nothing crosses.</param>
/// <param name="Pairs">Each a start and a goal, as places row by row.</param>
internal sealed record PathMap(string Name, int Width, int Height, byte[] Costs, (int From, int Goal)[] Pairs);

/// <summary>
/// The maps a path grid's routes are checked on (decision 420): the benchmark's own grids, drawn as it drew them,
/// and generated maps in the manner of the real ones it also ran, which aren't ours to copy (Moving AI's Warcraft
/// III, city and island maps).
/// </summary>
internal static class PathMaps
{
    /// <summary>The benchmark's layouts of dirt among the open tiles: none, patches, and tile by tile.</summary>
    internal static readonly char[] Layouts = ['U', 'P', 'N'];

    /// <summary>
    /// A grid of the path benchmark (the one behind decision 420): <paramref name="size"/> tiles a side, rock on
    /// <paramref name="rockPercent"/> of them from mt19937(12345), its pairs drawn next from the same stream
    /// (20,000 at 64 a side, 5,000 at 256), and dirt, costing 2, from mt19937(777): none (<c>U</c>), in patches
    /// (<c>P</c>: 45 % noise smoothed 4 times by the majority of each 3 × 3) or tile by tile (<c>N</c>: the noise).
    /// </summary>
    internal static PathMap Benchmark(int size, int rockPercent, char layout)
    {
        var rock = new Mt19937(12_345);
        var blocked = new bool[size * size];
        for (var i = 0; i < blocked.Length; i++)
            blocked[i] = rock.Below(100) < rockPercent;
        var pairs = new List<(int, int)>();
        while (pairs.Count < 20_000 / (size / 64))
        {
            int fromX = rock.Below(size),
                fromY = rock.Below(size),
                goalX = rock.Below(size),
                goalY = rock.Below(size);
            if (!blocked[(fromY * size) + fromX] && !blocked[(goalY * size) + goalX])
                pairs.Add(((fromY * size) + fromX, (goalY * size) + goalX));
        }
        var dirt = new Mt19937(777);
        var noise = new bool[size * size];
        for (var i = 0; i < noise.Length; i++)
            noise[i] = dirt.Below(100) < 45;
        var patches = noise;
        for (var round = 0; round < 4; round++)
        {
            var next = new bool[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var count = 0;
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if (patches[(Math.Clamp(y + dy, 0, size - 1) * size) + Math.Clamp(x + dx, 0, size - 1)])
                                count++;
                        }
                    }
                    next[(y * size) + x] = count >= 5;
                }
            }
            patches = next;
        }
        var costs = new byte[size * size];
        for (var i = 0; i < costs.Length; i++)
        {
            var isDirt = layout == 'P' ? patches[i] : layout == 'N' && noise[i];
            costs[i] = (byte)(
                blocked[i] ? 0
                : isDirt ? 2
                : 1
            );
        }
        return new PathMap($"{size}x{size}, {rockPercent} % rock, layout {layout}", size, size, costs, [.. pairs]);
    }

    /// <summary>
    /// In the manner of the benchmark's city maps: blocks of buildings between streets of several widths, some
    /// blocks opened into yards; a building costs <paramref name="building"/> to cross, 0 for not at all, the
    /// street 1 (or 8 under buildings costing 1, the benchmark's 0.125).
    /// </summary>
    internal static PathMap City(int size, byte street, byte building, uint seed, int pairs)
    {
        var random = new Mt19937(seed);
        var costs = new byte[size * size];
        Array.Fill(costs, street);
        for (var top = 1 + random.Below(3); top < size - 4; )
        {
            var height = 4 + random.Below(12);
            for (var left = 1 + random.Below(3); left < size - 4; )
            {
                var width = 4 + random.Below(14);
                var yard = random.Below(4) == 0; // an open court inside the block
                for (var y = top; y < Math.Min(size, top + height); y++)
                {
                    for (var x = left; x < Math.Min(size, left + width); x++)
                    {
                        var inside = y > top + 1 && y < top + height - 2 && x > left + 1 && x < left + width - 2;
                        if (!(yard && inside))
                            costs[(y * size) + x] = building;
                    }
                }
                left += width + 1 + random.Below(4);
            }
            top += height + 1 + random.Below(4);
        }
        return new PathMap(
            $"city {size}, buildings {building}, seed {seed}",
            size,
            size,
            costs,
            Pairs(costs, random, pairs)
        );
    }

    /// <summary>
    /// In the manner of the benchmark's Warcraft III and island maps: wide areas of each of <paramref name="terrains"/>
    /// (0 for what nothing crosses), from noise smoothed <paramref name="rounds"/> times by each 3 × 3's most common
    /// cost, the lower on a tie.
    /// </summary>
    internal static PathMap Regions(int width, int height, byte[] terrains, int rounds, uint seed, int pairs)
    {
        var random = new Mt19937(seed);
        var costs = new byte[width * height];
        for (var i = 0; i < costs.Length; i++)
            costs[i] = terrains[random.Below(terrains.Length)];
        var counts = new int[256];
        for (var round = 0; round < rounds; round++)
        {
            var next = new byte[costs.Length];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    Array.Clear(counts);
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var near = (Math.Clamp(y + dy, 0, height - 1) * width) + Math.Clamp(x + dx, 0, width - 1);
                            counts[costs[near]]++;
                        }
                    }
                    var most = 0;
                    for (var cost = 1; cost < counts.Length; cost++)
                    {
                        if (counts[cost] > counts[most])
                            most = cost;
                    }
                    next[(y * width) + x] = (byte)most;
                }
            }
            costs = next;
        }
        return new PathMap(
            $"regions {width}x{height} of {terrains.Length} terrains, seed {seed}",
            width,
            height,
            costs,
            Pairs(costs, random, pairs)
        );
    }

    // `count` pairs of tiles something crosses, drawn from `random`: none when the map has no such tile.
    private static (int, int)[] Pairs(byte[] costs, Mt19937 random, int count)
    {
        if (!costs.AsValueEnumerable().Any(static cost => cost != 0))
            return [];
        var pairs = new List<(int, int)>();
        while (pairs.Count < count)
        {
            int from = random.Below(costs.Length),
                goal = random.Below(costs.Length);
            if (costs[from] != 0 && costs[goal] != 0)
                pairs.Add((from, goal));
        }
        return [.. pairs];
    }
}

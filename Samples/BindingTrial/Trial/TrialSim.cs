using System.Runtime.InteropServices;
using Messy.Core.Defs;
using Messy.Ecs;

namespace Messy.BindingTrial;

/// <summary>xoshiro128**, as SimRandom, with its state visible so it can be saved.</summary>
public sealed class Rng
{
    public uint S0, S1, S2, S3;

    public Rng(ulong seed)
    {
        var x = seed;
        S0 = (uint)Next64(ref x);
        S1 = (uint)Next64(ref x);
        S2 = (uint)Next64(ref x);
        S3 = (uint)Next64(ref x);
        if ((S0 | S1 | S2 | S3) == 0) S0 = 1;
    }

    public int Next(int maxExclusive)
    {
        var result = RotateLeft(S1 * 5, 7) * 9;
        var t = S1 << 9;
        S2 ^= S0;
        S3 ^= S1;
        S1 ^= S2;
        S0 ^= S3;
        S2 ^= t;
        S3 = RotateLeft(S3, 11);
        return (int)(result % (uint)maxExclusive);
    }

    private static uint RotateLeft(uint x, int k) => (x << k) | (x >> (32 - k));

    private static ulong Next64(ref ulong x)
    {
        var z = x += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}

/// <summary>
/// The trial sim of Samples/FlecsTrial, step for step, on Messy.Ecs. Movement runs in the C++
/// kernel, one call per block of entities. Every random draw follows SimId order, unless
/// <see cref="OrderSensitive"/> is set (the trap).
/// </summary>
public sealed class TrialSim : IDisposable
{
    public const int Size = 64;
    private const long Hungry = 9_900;
    private const int Nutrition = 3_000;

    private readonly Query _units, _foods, _buildings, _walkers;
    private readonly List<(Entity Stat, Query Query)> _needs = new();
    private readonly Entity _hunger;
    private readonly ulong _worksAt;

    private TrialSim(GameDefs defs, bool orderSensitive)
    {
        World = new World();
        Content = new Content(World, defs);
        OrderSensitive = orderSensitive;
        _units = World.Query(World.Id<SimId>(), World.Id<UnitRef>());
        _foods = World.Query(World.Id<SimId>(), World.Id<Food>());
        _buildings = World.Query(World.Id<SimId>(), World.Id<Building>());
        _walkers = World.Query(World.Id<Pos>(), World.Id<Goal>());
        foreach (var stat in Content.StatsInOrder.Where(s => Content.PathOf[s.Id].IsNeed))
            _needs.Add((stat, World.Query(World.Pair<StatV>(stat.Id), World.Id<UnitRef>())));
        _hunger = Content.Stats[new StatPath("needs", "hunger")];
        _worksAt = World.Id<WorksAt>();
    }

    public World World { get; }
    public Content Content { get; }
    public bool OrderSensitive { get; }
    public Rng Rng { get; private set; } = new(1);
    public long Tick { get; private set; }
    public int NextId { get; private set; } = 1;

    public static TrialSim New(GameDefs defs, ulong seed, bool orderSensitive = false)
    {
        var sim = new TrialSim(defs, orderSensitive) { Rng = new Rng(seed) };
        for (var i = 0; i < 3; i++)
        {
            var id = sim.NextId++;
            sim.World.Entity().Add<Building>().Set(new SimId { Value = id }).Set(sim.RandomPos());
        }
        for (var i = 0; i < 40; i++)
        {
            var def = (ushort)sim.Rng.Next(defs.Units.Count);
            sim.SpawnUnit(def, sim.RandomPos());
        }
        for (var i = 0; i < 10; i++) sim.SpawnFood(sim.RandomPos());
        return sim;
    }

    public void Step()
    {
        Tick++;

        foreach (var (stat, query) in _needs) Checks.Decay(Content, query, stat.Id, Tick);

        // Movement in the C++ kernel: one call per block, straight on Flecs memory.
        if (Tick % 2 == 0)
            foreach (var chunk in _walkers)
                Kernels.Walk(MemoryMarshal.Cast<Pos, int>(chunk.Field<Pos>(0)), MemoryMarshal.Cast<Goal, int>(chunk.Field<Goal>(1)));

        var foods = Sorted(_foods);
        var units = Sorted(_units);
        World.DeferBegin();
        foreach (var food in foods)
        {
            var pos = food.Get<Pos>();
            var winner = units.FirstOrDefault(u => IsHungry(u) && Same(u.Get<Pos>(), pos));
            if (winner.IsNull) continue;
            ref var hunger = ref winner.GetMut<StatV>(_hunger.Id);
            hunger.Raw = Math.Min(hunger.Max, hunger.Raw + food.Get<Food>().Nutrition);
            food.Destruct();
        }
        World.DeferEnd();

        foods = Sorted(_foods);
        foreach (var u in Ordered(_units))
        {
            var pos = u.Get<Pos>();
            var g = u.Get<Goal>();
            if (pos.X != g.X || pos.Y != g.Y) continue;
            var goal = IsHungry(u) && foods.Count > 0
                ? foods.OrderBy(f => Distance(f.Get<Pos>(), pos)).ThenBy(f => f.Get<SimId>().Value).First().Get<Pos>()
                : RandomPos();
            u.Set(new Goal { X = goal.X, Y = goal.Y });
        }

        if (Tick % 10 == 0) SpawnFood(RandomPos());

        if (Tick % 25 == 0)
        {
            var list = Ordered(_units);
            list[Rng.Next(list.Count)].Destruct();
            var def = (ushort)Rng.Next(Content.Defs.Units.Count);
            SpawnUnit(def, RandomPos());
        }

        if (Tick % 15 == 0)
        {
            var list = Ordered(_units);
            var worker = list[Rng.Next(list.Count)];
            var buildings = Sorted(_buildings);
            worker.Remove(World.Pair(_worksAt, World.Wildcard));
            worker.Add(World.Pair(_worksAt, buildings[Rng.Next(buildings.Count)].Id));
        }
    }

    /// <summary>FNV-1a over the whole state, in SimId order and stat-path order (same as the other trials).</summary>
    public ulong Checksum()
    {
        var h = 14695981039346656037UL;
        void Mix(long value)
        {
            for (var i = 0; i < 8; i++)
            {
                h ^= (byte)(value >> (i * 8));
                h *= 1099511628211UL;
            }
        }

        Mix(Tick);
        Mix(NextId);
        Mix(Rng.S0); Mix(Rng.S1); Mix(Rng.S2); Mix(Rng.S3);
        foreach (var b in Sorted(_buildings)) { Mix(b.Get<SimId>().Value); Mix(b.Get<Pos>().X); Mix(b.Get<Pos>().Y); }
        foreach (var u in Sorted(_units))
        {
            Mix(u.Get<SimId>().Value);
            Mix(u.Get<UnitRef>().Index);
            Mix(u.Get<Pos>().X); Mix(u.Get<Pos>().Y);
            Mix(u.Get<Goal>().X); Mix(u.Get<Goal>().Y);
            foreach (var stat in Content.StatsInOrder)
                Mix(u.Owns<StatV>(stat.Id) ? u.Get<StatV>(stat.Id).Raw : long.MinValue);
            var work = u.Target(_worksAt);
            Mix(work.IsNull ? -1 : work.Get<SimId>().Value);
        }
        foreach (var f in Sorted(_foods)) { Mix(f.Get<SimId>().Value); Mix(f.Get<Pos>().X); Mix(f.Get<Pos>().Y); }
        return h;
    }

    public string IterationOrder(int count) => string.Join(",", _units.Entities().Take(count).Select(e => e.Get<SimId>().Value));

    public byte[] Save()
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(Tick); w.Write(NextId);
        w.Write(Rng.S0); w.Write(Rng.S1); w.Write(Rng.S2); w.Write(Rng.S3);
        var buildings = Sorted(_buildings);
        w.Write(buildings.Count);
        foreach (var b in buildings) { w.Write(b.Get<SimId>().Value); w.Write(b.Get<Pos>().X); w.Write(b.Get<Pos>().Y); }
        var units = Sorted(_units);
        w.Write(units.Count);
        foreach (var u in units)
        {
            w.Write(u.Get<SimId>().Value);
            w.Write(Content.Defs.Units[u.Get<UnitRef>().Index].Key);
            w.Write(u.Get<Pos>().X); w.Write(u.Get<Pos>().Y);
            w.Write(u.Get<Goal>().X); w.Write(u.Get<Goal>().Y);
            var owned = Content.StatsInOrder.Where(s => u.Owns<StatV>(s.Id)).ToList();
            w.Write(owned.Count);
            foreach (var s in owned) { w.Write(Content.PathOf[s.Id].ToString()); w.Write(u.Get<StatV>(s.Id).Raw); }
            var work = u.Target(_worksAt);
            w.Write(work.IsNull ? 0 : work.Get<SimId>().Value);
        }
        var foods = Sorted(_foods);
        w.Write(foods.Count);
        foreach (var f in foods) { w.Write(f.Get<SimId>().Value); w.Write(f.Get<Pos>().X); w.Write(f.Get<Pos>().Y); w.Write(f.Get<Food>().Nutrition); }
        w.Flush();
        return stream.ToArray();
    }

    public static TrialSim Load(GameDefs defs, byte[] data, bool reverse, bool orderSensitive = false)
    {
        var sim = new TrialSim(defs, orderSensitive);
        using var r = new BinaryReader(new MemoryStream(data));
        sim.Tick = r.ReadInt64();
        sim.NextId = r.ReadInt32();
        sim.Rng = new Rng(0) { S0 = r.ReadUInt32(), S1 = r.ReadUInt32(), S2 = r.ReadUInt32(), S3 = r.ReadUInt32() };

        var buildings = Enumerable.Range(0, r.ReadInt32()).Select(_ => (Id: r.ReadInt32(), X: r.ReadInt32(), Y: r.ReadInt32())).ToList();
        var byId = new Dictionary<int, Entity>();
        foreach (var b in reverse ? Enumerable.Reverse(buildings) : buildings)
            byId[b.Id] = sim.World.Entity().Add<Building>().Set(new SimId { Value = b.Id }).Set(new Pos { X = b.X, Y = b.Y });

        var keys = defs.Units.ToDictionary(u => u.Key, u => u.Index);
        var paths = sim.Content.Stats.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
        var units = new List<(int Id, string Def, Pos Pos, Goal Goal, List<(string, long)> Stats, int Work)>();
        var unitCount = r.ReadInt32();
        for (var i = 0; i < unitCount; i++)
        {
            var id = r.ReadInt32();
            var def = r.ReadString();
            var pos = new Pos { X = r.ReadInt32(), Y = r.ReadInt32() };
            var goal = new Goal { X = r.ReadInt32(), Y = r.ReadInt32() };
            var stats = Enumerable.Range(0, r.ReadInt32()).Select(_ => (r.ReadString(), r.ReadInt64())).ToList();
            units.Add((id, def, pos, goal, stats, r.ReadInt32()));
        }
        foreach (var u in reverse ? Enumerable.Reverse(units) : units)
        {
            var e = sim.Content.Spawn(keys[u.Def]).Set(new SimId { Value = u.Id }).Set(u.Pos).Set(u.Goal);
            foreach (var (path, raw) in u.Stats) e.GetMut<StatV>(paths[path].Id).Raw = raw;
            if (u.Work != 0) e.Add(sim.World.Pair(sim._worksAt, byId[u.Work].Id));
        }

        var foods = Enumerable.Range(0, r.ReadInt32()).Select(_ => (Id: r.ReadInt32(), X: r.ReadInt32(), Y: r.ReadInt32(), N: r.ReadInt32())).ToList();
        foreach (var f in reverse ? Enumerable.Reverse(foods) : foods)
            sim.World.Entity().Set(new SimId { Value = f.Id }).Set(new Pos { X = f.X, Y = f.Y }).Set(new Food { Nutrition = f.N });
        return sim;
    }

    public void Dispose()
    {
        _units.Dispose();
        _foods.Dispose();
        _buildings.Dispose();
        _walkers.Dispose();
        foreach (var (_, q) in _needs) q.Dispose();
        World.Dispose();
    }

    private void SpawnUnit(ushort def, Pos pos) =>
        Content.Spawn(def).Set(new SimId { Value = NextId++ }).Set(pos).Set(new Goal { X = pos.X, Y = pos.Y });

    private void SpawnFood(Pos pos) =>
        World.Entity().Set(new SimId { Value = NextId++ }).Set(pos).Set(new Food { Nutrition = Nutrition });

    private Pos RandomPos()
    {
        var x = Rng.Next(Size);
        var y = Rng.Next(Size);
        return new Pos { X = x, Y = y };
    }

    private bool IsHungry(Entity u) => u.Owns<StatV>(_hunger.Id) && u.Get<StatV>(_hunger.Id).Raw < Hungry;

    private static bool Same(Pos a, Pos b) => a.X == b.X && a.Y == b.Y;

    private static int Distance(Pos a, Pos b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

    private static List<Entity> Sorted(Query query)
    {
        var list = query.Entities();
        list.Sort((a, b) => a.Get<SimId>().Value.CompareTo(b.Get<SimId>().Value));
        return list;
    }

    private List<Entity> Ordered(Query query) => OrderSensitive ? query.Entities() : Sorted(query);
}

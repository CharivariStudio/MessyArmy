// Frent sample — package: Include="Frent" Version="0.8.0-beta"
// Not part of Messy.sln. Same scenario in all four files: orc grunt vs skeleton, family/faction inheritance, loot on death.

using Frent;
using Frent.Components;
using Frent.Core;
using Frent.Systems;

// ---------- Components ----------
// Frent's idiom: components may carry their own update logic (closest to the current Trait classes).
enum Stat { Attack, Defense, Awareness }

struct Health    { public int Value, Max; }
struct BaseStats { public int Attack, Defense; }
struct Name      { public string Value; }

/// Unit -> faction -> family. Same chain as TraitContainer.Parent.
struct Inherits  { public Entity Parent; }

/// Frent has no "several components of one type" relation with data, so a host keeps its
/// modifiers in one component (the loader merges YAML stat_modifier entries into it).
struct StatModifiers
{
    public (Stat Stat, int Flat, int Percent)[] Items;
}

/// Faction-level trigger data: "on_die: drop_loot { bone, 3..6 }".
struct DropLootOnDeath { public string Loot; public int Min, Max; }

struct Loot { public string Resource; public int Amount; }
struct Dead : ITag { }

/// Behaviour lives on the component: world.Update() calls this for every entity that has
/// both Fighter and BaseStats. Structural changes made during Update are deferred by Frent.
struct Fighter : IEntityUpdate<BaseStats>
{
    public Entity Target;

    public void Update(Entity self, ref BaseStats stats)
    {
        // Killed earlier this tick: the Dead tag isn't applied until the update ends.
        if (self.Get<Health>().Value <= 0) return;

        ref Health health = ref Target.Get<Health>();
        if (health.Value <= 0) return;

        int attack  = StatQueries.Modified(self, Stat.Attack, stats.Attack);
        int defense = StatQueries.Modified(Target, Stat.Defense, Target.Get<BaseStats>().Defense);
        int damage  = Math.Max(1, attack - defense);

        health.Value -= damage;
        Console.WriteLine($"{self.Get<Name>().Value} hits {Target.Get<Name>().Value} for {damage} ({health.Value}/{health.Max})");
        if (health.Value <= 0)
            Target.Tag<Dead>();
    }
}

static class StatQueries
{
    /// Sums modifiers on the entity and every ancestor; integer math for determinism.
    public static int Modified(Entity e, Stat stat, int baseValue)
    {
        int flat = 0, percent = 0;
        for (Entity host = e; !host.IsNull; host = Parent(host))
        {
            if (!host.TryGet<StatModifiers>(out Ref<StatModifiers> mods)) continue;
            foreach (var m in mods.Value.Items)
            {
                if (m.Stat != stat) continue;
                flat += m.Flat;
                percent += m.Percent;
            }
        }
        int value = baseValue + flat;
        return value + value * percent / 100;
    }

    public static Entity Parent(Entity e)
        => e.TryGet<Inherits>(out Ref<Inherits> inherits) ? inherits.Value.Parent : Entity.Null;

    /// Nearest component up the chain (TraitContainer.TryGet equivalent).
    public static bool TryGetInherited<T>(Entity e, out T value)
    {
        for (Entity host = e; !host.IsNull; host = Parent(host))
        {
            if (host.TryGet<T>(out Ref<T> found)) { value = found.Value; return true; }
        }
        value = default!;
        return false;
    }
}

static class DeathSystem
{
    public static void Run(World world, Query deadQuery, DeterministicRng rng)
    {
        var buffer = new CommandBuffer(world);
        foreach (Entity dead in deadQuery.EnumerateWithEntities())
        {
            // Trigger lives on the faction; the unit inherits it through the chain.
            if (StatQueries.TryGetInherited<DropLootOnDeath>(dead, out var drop))
            {
                int amount = rng.Range(drop.Min, drop.Max + 1);
                buffer.Entity().With(new Loot { Resource = drop.Loot, Amount = amount }).End();
                Console.WriteLine($"{dead.Get<Name>().Value} dies and drops {amount} {drop.Loot}");
            }
            buffer.DeleteEntity(dead);
        }
        buffer.Playback();
    }
}

/// xorshift32: same sequence on every platform/runtime, unlike relying on System.Random.
class DeterministicRng
{
    private uint _state;
    public DeterministicRng(uint seed) => _state = seed == 0 ? 1u : seed;
    public int Range(int min, int maxExclusive)
    {
        _state ^= _state << 13; _state ^= _state >> 17; _state ^= _state << 5;
        return min + (int)(_state % (uint)(maxExclusive - min));
    }
}

// ---------- Setup (what the YAML loader would produce) ----------
static class Program
{
    static void Main()
    {
        using World world = new World();

        // families
        Entity brute = world.Create(new Name { Value = "family:brute" },
            new StatModifiers { Items = [(Stat.Attack, 0, 25)] });
        Entity worker = world.Create(new Name { Value = "family:worker" });

        // factions
        Entity orc = world.Create(new Name { Value = "faction:orc" }, new Inherits { Parent = brute });
        Entity skeleton = world.Create(new Name { Value = "faction:skeleton" }, new Inherits { Parent = worker },
            new DropLootOnDeath { Loot = "bone", Min = 3, Max = 6 });

        // units
        Entity grunt = world.Create(new Name { Value = "Orc grunt" },
            new Health { Value = 100, Max = 100 }, new BaseStats { Attack = 20, Defense = 10 },
            new Inherits { Parent = orc });
        Entity bones = world.Create(new Name { Value = "Skeleton" },
            new Health { Value = 60, Max = 60 }, new BaseStats { Attack = 10, Defense = 5 },
            new Inherits { Parent = skeleton });

        grunt.Add(new Fighter { Target = bones });
        bones.Add(new Fighter { Target = grunt });

        // Faction-wide buff: one write, every orc unit sees it.
        orc.Add(new StatModifiers { Items = [(Stat.Defense, 5, 0)] });

        Query deadQuery = world.CreateQuery().Tagged<Dead>().Build();
        Query lootQuery = world.CreateQuery().With<Loot>().Build();
        var rng = new DeterministicRng(42);

        for (int tick = 1; tick <= 5 && !Any(lootQuery); tick++)
        {
            Console.WriteLine($"-- tick {tick}");
            world.Update();                       // runs every Fighter.Update
            DeathSystem.Run(world, deadQuery, rng);
        }
    }

    // foreach disposes the enumerator; a leaked one keeps the world locked against structural changes.
    static bool Any(Query query)
    {
        foreach (Entity _ in query.EnumerateWithEntities()) return true;
        return false;
    }
}

// Arch sample — package: Include="Arch" Version="2.1.0"
// Not part of Messy.sln. Same scenario in all four files: orc grunt vs skeleton, family/faction inheritance, loot on death.

using Arch.Buffer;
using Arch.Core;
using Arch.Core.Extensions;

// ---------- Components (pure data) ----------
enum Stat { Attack, Defense, Awareness }

struct Health    { public int Value, Max; }
struct BaseStats { public int Attack, Defense; }
struct Target    { public Entity Value; }
struct Name      { public string Value; }

/// Unit -> faction -> family. Same chain as TraitContainer.Parent.
struct Inherits  { public Entity Parent; }

/// Arch.Relationships (the Arch.Extended add-on) would fit here, but its NuGet release (1.0.1)
/// is built against Arch 1.2.6.5-alpha and fails to load with Arch 2.x. So, like Frent, a host keeps
/// its modifiers in one component (the loader merges YAML stat_modifier entries into it).
struct StatModifiers
{
    public (Stat Stat, int Flat, int Percent)[] Items;
}

/// Faction-level trigger data: "on_die: drop_loot { bone, 3..6 }".
struct DropLootOnDeath { public string Loot; public int Min, Max; }

struct Loot { public string Resource; public int Amount; }
struct Dead { }   // Arch has no separate tag type; an empty struct is a zero-size component.

// ---------- Queries over the inheritance chain ----------
static class StatQueries
{
    /// Sums modifiers on the entity and every ancestor; integer math for determinism.
    public static int Modified(Entity e, Stat stat, int baseValue)
    {
        int flat = 0, percent = 0;
        for (Entity host = e; host != Entity.Null; host = Parent(host))
        {
            if (!host.TryGet(out StatModifiers mods)) continue;
            foreach (var m in mods.Items)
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
        => e.TryGet(out Inherits inherits) ? inherits.Parent : Entity.Null;

    /// Nearest component up the chain (TraitContainer.TryGet equivalent).
    public static bool TryGetInherited<T>(Entity e, out T value)
    {
        for (Entity host = e; host != Entity.Null; host = Parent(host))
            if (host.TryGet(out value)) return true;
        value = default!;
        return false;
    }
}

// ---------- Systems (behaviour) ----------
static class CombatSystem
{
    static readonly QueryDescription Fighters = new QueryDescription().WithAll<BaseStats, Target>().WithNone<Dead>();

    public static void Run(World world)
    {
        var buffer = new CommandBuffer();
        world.Query(in Fighters, (Entity attacker, ref BaseStats stats, ref Target target) =>
        {
            // Killed earlier this tick: the Dead tag isn't applied until Playback.
            if (attacker.Get<Health>().Value <= 0) return;

            Entity victim = target.Value;
            ref Health health = ref victim.Get<Health>();
            if (health.Value <= 0) return;

            int attack  = StatQueries.Modified(attacker, Stat.Attack, stats.Attack);
            int defense = StatQueries.Modified(victim, Stat.Defense, victim.Get<BaseStats>().Defense);
            int damage  = Math.Max(1, attack - defense);

            health.Value -= damage;
            Console.WriteLine($"{attacker.Get<Name>().Value} hits {victim.Get<Name>().Value} for {damage} ({health.Value}/{health.Max})");
            if (health.Value <= 0)
                buffer.Add(victim, new Dead());        // structural change -> deferred
        });
        buffer.Playback(world);
    }
}

static class DeathSystem
{
    static readonly QueryDescription DeadUnits = new QueryDescription().WithAll<Dead>();

    public static void Run(World world, DeterministicRng rng)
    {
        var buffer = new CommandBuffer();
        world.Query(in DeadUnits, (Entity dead) =>
        {
            // Trigger lives on the faction; the unit inherits it through the chain.
            if (StatQueries.TryGetInherited<DropLootOnDeath>(dead, out var drop))
            {
                int amount = rng.Range(drop.Min, drop.Max + 1);
                Entity loot = buffer.Create([Component<Loot>.ComponentType]);
                buffer.Set(loot, new Loot { Resource = drop.Loot, Amount = amount });
                Console.WriteLine($"{dead.Get<Name>().Value} dies and drops {amount} {drop.Loot}");
            }
            buffer.Destroy(dead);
        });
        buffer.Playback(world);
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
        using World world = World.Create();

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

        grunt.Add(new Target { Value = bones });
        bones.Add(new Target { Value = grunt });

        // Faction-wide buff: one write, every orc unit sees it.
        orc.Add(new StatModifiers { Items = [(Stat.Defense, 5, 0)] });

        var lootQuery = new QueryDescription().WithAll<Loot>();
        var rng = new DeterministicRng(42);
        for (int tick = 1; tick <= 5 && world.CountEntities(in lootQuery) == 0; tick++)
        {
            Console.WriteLine($"-- tick {tick}");
            CombatSystem.Run(world);
            DeathSystem.Run(world, rng);
        }
    }
}

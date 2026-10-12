// Friflo sample — package: Include="Friflo.Engine.ECS" Version="3.6.0"
// Not part of Messy.sln. Same scenario in all four files: orc grunt vs skeleton, family/faction inheritance, loot on death.

using Friflo.Engine.ECS;

// ---------- Components (pure data) ----------
enum Stat { Attack, Defense, Awareness }

struct Health    : IComponent { public int Value, Max; }
struct BaseStats : IComponent { public int Attack, Defense; }
struct Target    : IComponent { public Entity Value; }

/// Unit -> faction -> family. Same chain as TraitContainer.Parent.
struct Inherits  : IComponent { public Entity Parent; }

/// Stacked modifiers: one relation per stat per host (the loader merges
/// several YAML stat_modifier entries on the same stat into one).
struct StatModifier : IRelation<Stat>
{
    public Stat Stat;
    public int Flat, Percent;
    public Stat GetRelationKey() => Stat;
}

/// Faction-level trigger data: "on_die: drop_loot { bone, 3..6 }".
struct DropLootOnDeath : IComponent { public string Loot; public int Min, Max; }

struct Loot : IComponent { public string Resource; public int Amount; }
struct Dead : ITag { }

// ---------- Queries over the inheritance chain ----------
static class StatQueries
{
    /// Sums modifiers on the entity and every ancestor; integer math for determinism.
    public static int Modified(Entity e, Stat stat, int baseValue)
    {
        int flat = 0, percent = 0;
        for (var host = e; !host.IsNull; host = Parent(host))
        {
            foreach (var m in host.GetRelations<StatModifier>())
            {
                if (m.Stat != stat) continue;
                flat += m.Flat;
                percent += m.Percent;
            }
        }
        var value = baseValue + flat;
        return value + value * percent / 100;
    }

    public static Entity Parent(Entity e)
        => e.TryGetComponent<Inherits>(out var inherits) ? inherits.Parent : default;

    /// Nearest component up the chain (TraitContainer.TryGet equivalent).
    public static bool TryGetInherited<T>(Entity e, out T value) where T : struct, IComponent
    {
        for (var host = e; !host.IsNull; host = Parent(host))
            if (host.TryGetComponent(out value)) return true;
        value = default;
        return false;
    }
}

// ---------- Systems (behaviour) ----------
static class CombatSystem
{
    public static void Run(EntityStore store)
    {
        var buffer = store.GetCommandBuffer();
        store.Query<BaseStats, Target>().WithoutAnyTags(Tags.Get<Dead>())
            .ForEachEntity((ref BaseStats stats, ref Target target, Entity attacker) =>
            {
                // Killed earlier this tick: the Dead tag isn't applied until Playback.
                if (attacker.GetComponent<Health>().Value <= 0) return;

                var victim = target.Value;
                ref var health = ref victim.GetComponent<Health>();
                if (health.Value <= 0) return;

                var attack  = StatQueries.Modified(attacker, Stat.Attack, stats.Attack);
                var defense = StatQueries.Modified(victim, Stat.Defense, victim.GetComponent<BaseStats>().Defense);
                var damage  = Math.Max(1, attack - defense);

                health.Value -= damage;
                Console.WriteLine($"{attacker.Name.value} hits {victim.Name.value} for {damage} ({health.Value}/{health.Max})");
                if (health.Value <= 0)
                    buffer.AddTag<Dead>(victim.Id);       // structural change -> deferred
            });
        buffer.Playback();
    }
}

static class DeathSystem
{
    public static void Run(EntityStore store, ref DeterministicRng rng)
    {
        var buffer = store.GetCommandBuffer();
        foreach (var dead in store.Query().AllTags(Tags.Get<Dead>()).Entities)
        {
            // Trigger lives on the faction; the unit inherits it through the chain.
            if (StatQueries.TryGetInherited<DropLootOnDeath>(dead, out var drop))
            {
                var amount = rng.Range(drop.Min, drop.Max + 1);
                var loot = buffer.CreateEntity();
                buffer.AddComponent(loot, new Loot { Resource = drop.Loot, Amount = amount });
                Console.WriteLine($"{dead.Name.value} dies and drops {amount} {drop.Loot}");
            }
            buffer.DeleteEntity(dead.Id);
        }
        buffer.Playback();
    }
}

/// xorshift32: same sequence on every platform/runtime, unlike relying on System.Random.
struct DeterministicRng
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
        var store = new EntityStore();

        // families
        var brute = store.CreateEntity(new EntityName("family:brute"));
        brute.AddRelation(new StatModifier { Stat = Stat.Attack, Percent = 25 });

        var worker = store.CreateEntity(new EntityName("family:worker"));

        // factions
        var orc = store.CreateEntity(new EntityName("faction:orc"), new Inherits { Parent = brute });

        var skeleton = store.CreateEntity(new EntityName("faction:skeleton"), new Inherits { Parent = worker });
        skeleton.AddComponent(new DropLootOnDeath { Loot = "bone", Min = 3, Max = 6 });

        // units
        var grunt = store.CreateEntity(new EntityName("Orc grunt"),
            new Health { Value = 100, Max = 100 }, new BaseStats { Attack = 20, Defense = 10 },
            new Inherits { Parent = orc });

        var bones = store.CreateEntity(new EntityName("Skeleton"),
            new Health { Value = 60, Max = 60 }, new BaseStats { Attack = 10, Defense = 5 },
            new Inherits { Parent = skeleton });

        grunt.AddComponent(new Target { Value = bones });
        bones.AddComponent(new Target { Value = grunt });

        // Faction-wide buff: one write, every orc unit sees it next tick.
        orc.AddRelation(new StatModifier { Stat = Stat.Defense, Flat = 5 });

        var rng = new DeterministicRng(42);
        for (var tick = 1; tick <= 5 && !bones.IsNull && store.Query<Loot>().Count == 0; tick++)
        {
            Console.WriteLine($"-- tick {tick}");
            CombatSystem.Run(store);
            DeathSystem.Run(store, ref rng);
        }
    }
}

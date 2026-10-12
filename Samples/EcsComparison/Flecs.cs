// Flecs sample — package: Include="Flecs.NET.Release" Version="4.0.4-build.548"
// Not part of Messy.sln. Same scenario in all four files: orc grunt vs skeleton, family/faction inheritance, loot on death.

using Flecs.NET.Core;

// ---------- Components (pure data) ----------
// Stats are entities, so designers' stat names map 1:1 to world entities and mods can add new ones.
struct Health    { public int Value, Max; }
struct BaseStats { public int Attack, Defense; }
struct Target    { public Entity Value; }

/// Used as a pair (StatModifier, <stat entity>): one per stat per host, data attached to the pair.
struct StatModifier { public int Flat, Percent; }

/// Faction-level trigger data: "on_die: drop_loot { bone, 3..6 }".
struct DropLootOnDeath { public string Loot; public int Min, Max; }

struct Loot { public string Resource; public int Amount; }
struct Dead { }

static class Program
{
    static void Main()
    {
        using World world = World.Create();

        // Inherited components are stored once on the prefab and shared by every instance,
        // so a faction-wide change is one write (Flecs' default is to copy at instantiation).
        world.Component<StatModifier>().Add(Ecs.OnInstantiate, Ecs.Inherit);
        world.Component<DropLootOnDeath>().Add(Ecs.OnInstantiate, Ecs.Inherit);

        Entity attack  = world.Entity("Stat.Attack");
        Entity defense = world.Entity("Stat.Defense");

        // ---------- Setup (what the YAML loader would produce) ----------
        // Families and factions are prefabs; the unit -> faction -> family chain is IsA.
        Entity brute  = world.Prefab("family:brute").Set(attack, new StatModifier { Percent = 25 });
        Entity worker = world.Prefab("family:worker");

        Entity orc      = world.Prefab("faction:orc").IsA(brute);
        Entity skeleton = world.Prefab("faction:skeleton").IsA(worker)
            .Set(new DropLootOnDeath { Loot = "bone", Min = 3, Max = 6 });

        Entity grunt = world.Entity("Orc grunt").IsA(orc)
            .Set(new Health { Value = 100, Max = 100 })
            .Set(new BaseStats { Attack = 20, Defense = 10 });

        Entity bones = world.Entity("Skeleton").IsA(skeleton)
            .Set(new Health { Value = 60, Max = 60 })
            .Set(new BaseStats { Attack = 10, Defense = 5 });

        grunt.Set(new Target { Value = bones });
        bones.Set(new Target { Value = grunt });

        // Faction-wide buff: one write on the prefab, every orc unit sees it.
        orc.Set(defense, new StatModifier { Flat = 5 });

        // ---------- Systems (behaviour) ----------
        // Structural changes made inside a system are deferred until the system ends.
        world.System<BaseStats, Target>("Combat")
            .Without<Dead>()
            .Each((Entity attacker, ref BaseStats stats, ref Target target) =>
            {
                // Killed earlier this tick: the Dead tag isn't applied until the deferred merge.
                if (attacker.Get<Health>().Value <= 0) return;

                Entity victim = target.Value;
                ref Health health = ref victim.GetMut<Health>();
                if (health.Value <= 0) return;

                int atk = StatQueries.Modified(attacker, attack, stats.Attack);
                int def = StatQueries.Modified(victim, defense, victim.Get<BaseStats>().Defense);
                int damage = Math.Max(1, atk - def);

                health.Value -= damage;
                Console.WriteLine($"{attacker.Name()} hits {victim.Name()} for {damage} ({health.Value}/{health.Max})");
                if (health.Value <= 0)
                    victim.Add<Dead>();
            });

        var rng = new DeterministicRng(42);
        world.System("Death")
            .With<Dead>()
            .Each((Entity dead) =>
            {
                // DropLootOnDeath lives on the faction prefab; Has/Get see it through IsA.
                if (dead.Has<DropLootOnDeath>())
                {
                    ref readonly DropLootOnDeath drop = ref dead.Get<DropLootOnDeath>();
                    int amount = rng.Range(drop.Min, drop.Max + 1);
                    world.Entity().Set(new Loot { Resource = drop.Loot, Amount = amount });
                    Console.WriteLine($"{dead.Name()} dies and drops {amount} {drop.Loot}");
                }
                dead.Destruct();
            });

        using Query<Loot> loot = world.Query<Loot>();
        for (int tick = 1; tick <= 5 && loot.Count() == 0; tick++)
        {
            Console.WriteLine($"-- tick {tick}");
            world.Progress();   // runs Combat then Death, in declaration order
        }
    }
}

static class StatQueries
{
    /// Sums the modifiers owned by the entity and by every IsA ancestor.
    /// A plain Get would only return the nearest one (an override), not the sum.
    public static int Modified(Entity e, Entity stat, int baseValue)
    {
        int flat = 0, percent = 0;
        for (Entity host = e; host != 0; host = host.Target(Ecs.IsA))
        {
            if (!host.Owns<StatModifier>(stat)) continue;
            ref readonly StatModifier m = ref host.Get<StatModifier>(stat);
            flat += m.Flat;
            percent += m.Percent;
        }
        int value = baseValue + flat;
        return value + value * percent / 100;   // integer math, deterministic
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

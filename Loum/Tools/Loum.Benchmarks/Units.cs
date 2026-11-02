using Loum.Ecs;

namespace Loum.Benchmarks;

// Components and queries shaped like the needs system's: two needs per unit (a pair with each
// need), their limits shared on the prefab, and a position moved by a speed.

[Trait]
public struct Speed
{
    public long MilliTilesPerTick;
}

[State]
public struct Position
{
    public long X;
    public long Y;
}

[State]
public struct NeedValue
{
    public long Value;
}

[SharedTrait]
public struct NeedLimits
{
    public long Max;
    public long PerTick;
}

[Write<NeedValue>("$need"), Read<NeedLimits>("$need")]
public readonly partial struct NeedsQuery;

[Write<Position>, Read<Speed>]
public readonly partial struct MoveQuery;

/// <summary>A world of <c>count</c> units of one prefab, each with two needs.</summary>
internal sealed class Units : IDisposable
{
    public World World { get; }
    public Entity Hunger { get; }
    public Entity Thirst { get; }
    public Entity Prefab { get; }
    public Entity[] All { get; }

    public Units(int count)
    {
        World = new World();
        LoumComponents.Register(World);
        Hunger = World.CreateEntity();
        Thirst = World.CreateEntity();
        Prefab = World.CreatePrefab("units::goblin");
        World.Set(Prefab, Hunger, new NeedLimits { Max = 10_000, PerTick = 3 });
        World.Set(Prefab, Thirst, new NeedLimits { Max = 10_000, PerTick = 5 });
        World.Set(Prefab, Hunger, new NeedValue());
        World.Set(Prefab, Thirst, new NeedValue());
        World.Set(Prefab, new Position());
        World.Set(Prefab, new Speed { MilliTilesPerTick = 7 });
        All = new Entity[count];
        World.Spawn(Prefab, All);
    }

    public void Dispose() => World.Dispose();
}

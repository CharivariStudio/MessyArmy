using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// What the sim itself holds, on one entity of its own (decision 386): its seed, the tick, the
/// <see cref="SimId"/> counter, and what its services remember from one tick to the next, so a loaded
/// sim's first tick is the one an uninterrupted run would have had. A <see cref="StateAttribute"/>,
/// saved like any other. All zero is a sim that has run nothing, but for its seed and its counter, which starts at 1.
/// The random streams and the events aren't here: one stream per system is drawn too often for a
/// native call, and events are short-lived lists, so a save lists both itself.
/// </summary>
[State]
internal struct SimState
{
    /// <summary>What every random stream and effect's draws come from: a load reads it from here, and takes none.</summary>
    public ulong Seed;

    /// <summary>The ticks run so far: <see cref="Sim.Tick"/>.</summary>
    public long Tick;

    /// <summary>The <see cref="SimId"/> the next spawn gets (decision 139): from 1, never reused.</summary>
    public long NextSimId;

    /// <summary><see cref="World.Spawned"/> as of the last tick's end, so a load can give it back.</summary>
    public long Spawned;

    /// <summary><see cref="World.Spawned"/> at the stats system's last pass (decision 146): it differs when new units wait for it.</summary>
    public long StatsSeen;

    /// <summary><see cref="World.Spawned"/> at the placing pass's last run (decision 164).</summary>
    public long PlacingSeen;

    /// <summary><see cref="World.Spawned"/> at the <c>while</c> service's last evaluation (decision 216).</summary>
    public long WhilesSeen;

    /// <summary>
    /// The next evaluation visits every unit: an effect changed the bits of a unit no mark finds
    /// (decision 348), or a load's data differs (decision 386). Cleared by that evaluation.
    /// </summary>
    public bool VisitEvery;

    /// <summary>The units have been evaluated against the templates' views once: before that, every view's bit reads as flipped (decision 246).</summary>
    public bool ViewsSettled;

    /// <summary>The units have read what their types pass down once: before that, every bit of it reads as flipped (decision 333).</summary>
    public bool TypesSettled;
}

/// <summary>
/// Where a sim's <see cref="SimState"/> is: its one entity, which holds nothing else and is no unit,
/// having no <see cref="SimId"/>. Read and written whole, a native call each, on the sim's thread, a
/// few times a tick; so never held across a call that may write it too.
/// </summary>
internal sealed class SimStateCell
{
    private readonly World _world;

    /// <summary>Makes the entity, its state all zero, in <paramref name="world"/>, where <see cref="SimState"/> is registered.</summary>
    public SimStateCell(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = world;
        Entity = world.CreateEntity("Loum::Sim");
        world.Set(Entity, default(SimState));
    }

    /// <summary>The entity holding it.</summary>
    public Entity Entity { get; }

    /// <summary>The state as it is now.</summary>
    public SimState Read() => _world.Get<SimState>(Entity);

    /// <summary>Replaces the state.</summary>
    public void Write(in SimState state) => _world.Set(Entity, state);
}

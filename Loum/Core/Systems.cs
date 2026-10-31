using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A system: builds its queries once, in its constructor from a <see cref="SystemSetup"/>, then
/// runs once per tick, in the order the game added it (decision 62). It holds only what it built
/// at setup (queries, ids, its random stream): the sim's state lives in Flecs components.
/// </summary>
public interface ISystem
{
    /// <summary>One tick of the system's work: no allocation (CSharpRules X5).</summary>
    void Run(in Tick tick);
}

/// <summary>The tick being run: made by the sim only.</summary>
public readonly struct Tick
{
    internal Tick(long number) => Number = number;

    /// <summary>The tick's number: 1 for the first <see cref="Sim.Step"/>.</summary>
    public long Number { get; }
}

/// <summary>What a system gets when it's made: the world for its queries, and its random stream.</summary>
public sealed class SystemSetup
{
    internal SystemSetup(World world, SimRandom random)
    {
        World = world;
        Random = random;
    }

    /// <summary>The sim's world, to build the system's queries (<c>NeedsQuery.Build(setup.World)</c>).</summary>
    public World World { get; }

    /// <summary>The system's own stream: seeded from the sim's seed and the system's type.</summary>
    public SimRandom Random { get; }
}

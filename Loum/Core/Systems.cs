using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A system: builds its queries once, in its constructor from a <see cref="SystemSetup"/>, then
/// runs once per tick, in the order the game added it (decision 62). It holds only what it built
/// at setup (queries, ids, its random stream, its event readers): the sim's state lives in Flecs
/// components, and a reader's place is the sim's (decision 162).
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

/// <summary>
/// What a system gets when it's made: the world for its queries, its random stream, the entities
/// of the data's keys and entries, the fixed targets of its queries, and readers of the sim's events.
/// </summary>
public sealed class SystemSetup
{
    private readonly SimContent _content;
    private readonly SimEvents _events;

    internal SystemSetup(World world, SimRandom random, SimContent content, SimEvents events)
    {
        World = world;
        Random = random;
        _content = content;
        _events = events;
    }

    /// <summary>The sim's world, to build the system's queries (<c>NeedsQuery.Build(setup.World)</c>).</summary>
    public World World { get; }

    /// <summary>The system's own stream: seeded from the sim's seed and the system's type.</summary>
    public SimRandom Random { get; }

    /// <summary>
    /// The entity of a keyed word's key (<c>hunger</c>), the target of its pairs: what a query with a
    /// fixed target is built with (decision 46), <c>NeedQuery.Build(setup.World, need: setup.KeyOf(hunger))</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    public Entity KeyOf<T>(WordKey<T> key)
        where T : struct, IWordData<T>
    {
        ArgumentNullException.ThrowIfNull(key);
        return _content.KeyOf(key);
    }

    /// <summary>
    /// The entity of an entry (a state, <c>hunger_level</c>), the target of its pairs: what a query
    /// with a fixed target is built with, <c>LevelQuery.Build(setup.World, state: setup.EntityOf(hungerLevel))</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The id comes from another load of the data, or names a one-block section.</exception>
    public Entity EntityOf<T>(Id<T> id)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(id);
        return _content.PrefabOf(id);
    }

    /// <summary>
    /// A reader of the sim's events of kind <typeparamref name="T"/> (decision 162), such as
    /// <see cref="LevelChanged"/>: made at setup, read in <c>Run</c>, it sees what's published from
    /// now on, each event once.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim has no events of that kind.</exception>
    public EventReader<T> Events<T>()
        where T : unmanaged => _events.Of<T>().Reader();
}

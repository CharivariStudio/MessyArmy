using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// Every unit's level in every state (decisions 159 and 161): after the decay, one pass per state
/// moves a unit up while its stat reaches the next level's bound and down while it's below its
/// level's bound minus the margin, so a value at a bound doesn't flicker; a unit with no level yet
/// enters the one its value is in. Each change is a <see cref="LevelChanged"/> event (decision 162).
/// </summary>
internal sealed class LevelsSystem : ISystem
{
    private readonly (SimContent.StateInfo Info, Query Query)[] _states; // one query each: fixed targets keep it cached
    private readonly Events<LevelChanged> _changes;

    public LevelsSystem(World world, IReadOnlyList<SimContent.StateInfo> states, Events<LevelChanged> changes)
    {
        _states = new (SimContent.StateInfo, Query)[states.Count];
        for (var i = 0; i < states.Count; i++)
        {
            _states[i] = (
                states[i],
                world
                    .Query()
                    .With<StatValue>(states[i].Stat, Access.Read) // 0
                    .With<StateLevel>(states[i].State, Access.ReadWrite) // 1
                    .Optional<SimId>(Access.Read) // 2: every unit Loum spawns has one
                    .Build()
            );
        }
        _changes = changes;
    }

    public void Run(in Tick tick)
    {
        for (var state = 0; state < _states.Length; state++)
        {
            var (info, query) = _states[state];
            foreach (var chunk in query)
            {
                var values = chunk.Ints<StatValue>(0);
                var levels = chunk.Field<StateLevel>(1);
                var ids = chunk.Field<SimId>(2); // empty without one
                for (var i = 0; i < levels.Length; i++)
                {
                    var from = levels[i].Index;
                    var to = Level(info.Bounds, info.Margin, from, values[i]);
                    if (to == from)
                        continue;
                    levels[i] = new StateLevel(to);
                    _changes.Publish(
                        new LevelChanged(chunk.Entities[i], ids.IsEmpty ? default : ids[i], state, from, to)
                    );
                }
            }
        }
    }

    /// <summary>
    /// The level a value is in, from <paramref name="from"/>: up while it reaches the next bound,
    /// down while it's below the current bound minus <paramref name="margin"/>; from none (-1), the
    /// level it's in, with no margin.
    /// </summary>
    internal static int Level(int[] bounds, int margin, int from, int value)
    {
        if (from < 0)
        {
            var level = 0;
            while (level + 1 < bounds.Length && value >= bounds[level + 1])
                level++;
            return level;
        }

        var to = from;
        while (to + 1 < bounds.Length && value >= bounds[to + 1])
            to++;
        while (to > 0 && value < bounds[to] - margin)
            to--;
        return to;
    }
}

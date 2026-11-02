using Loum.Ecs;
using Loum.Values;

namespace Loum.Core;

/// <summary>
/// Every unit's level in every state (decisions 159 and 161): after the decay, one pass per state
/// moves a unit up while its stat reaches the next level's bound and down while it's below its
/// level's bound minus the margin, so a value at a bound doesn't flicker; a unit with no level yet
/// enters the one its value is in. Each change is a <see cref="LevelChanged"/> event (decision 162).
/// A placing instance, run before the decay (decision 164), only places new units, on the ticks
/// something spawned, so a unit's first level comes from its starting value.
/// </summary>
internal sealed class LevelsSystem : ISystem
{
    private readonly World _world;
    private readonly (SimContent.StateInfo Info, Query? Query)[] _states; // one query each: fixed targets keep it cached
    private readonly Events<LevelChanged> _changes;
    private readonly bool _placing;

    // S1: outside Flecs on purpose: it only says whether to look. Placed units are skipped, so losing
    // it (a load) costs one redundant pass, never a missed or repeated event.
    private long _seen; // World.Spawned at the last placing pass

    public LevelsSystem(
        World world,
        IReadOnlyList<SimContent.StateInfo> states,
        Events<LevelChanged> changes,
        bool placing = false
    )
    {
        _world = world;
        _placing = placing;
        _states = new (SimContent.StateInfo, Query?)[states.Count];
        for (var i = 0; i < states.Count; i++)
        {
            var stat = states[i].Stat;
            _states[i] = (
                states[i],
                stat.IsNone // a stat of a word not implemented yet: no unit has it (decision 169)
                    ? null
                    : world
                        .Query()
                        .With<StatValue>(stat, Access.Read) // 0
                        .With<StateLevel>(states[i].State, Access.ReadWrite) // 1
                        .Optional<SimId>(Access.Read) // 2: every unit Loum spawns has one
                        .With<StatMin>(stat, Access.Read) // 3
                        .With<StatMax>(stat, Access.Read) // 4
                        .With<StatFlat>(stat, Access.Read) // 5
                        .With<StatPercent>(stat, Access.Read) // 6
                        .Build()
            );
        }
        _changes = changes;
    }

    public void Run(in Tick tick)
    {
        if (_placing)
        {
            if (_world.Spawned == _seen)
                return; // nothing new to place: most ticks
            _seen = _world.Spawned;
        }

        for (var state = 0; state < _states.Length; state++)
        {
            var (info, query) = _states[state];
            if (query is null)
                continue;
            foreach (var chunk in query)
            {
                var values = chunk.Ints<StatValue>(0);
                var levels = chunk.Field<StateLevel>(1);
                var ids = chunk.Field<SimId>(2); // empty without one
                var min = chunk.Ints<StatMin>(3);
                var max = chunk.Ints<StatMax>(4);
                var flat = chunk.Ints<StatFlat>(5);
                var percent = chunk.Ints<StatPercent>(6);
                // Most chunks have no value modifier: one SIMD scan each, then the stored values as they are
                // (already within their limits), with no read per unit (decision 152's cost, paid only when used).
                var plain = flat.IndexOfAnyExcept(0) < 0 && percent.IndexOfAnyExcept(0) < 0;
                for (var i = 0; i < levels.Length; i++)
                {
                    var from = levels[i].Index;
                    if (_placing && from >= 0)
                        continue; // placed already: the pass after the decay moves it
                    // The value as read, its modifiers applied (decision 152): what a state splits.
                    var value = plain ? values[i] : Bounded.Read(values[i], flat[i], percent[i], min[i], max[i]);
                    var to = Level(info.Bounds, info.Margin, from, value);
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

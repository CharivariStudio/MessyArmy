using Messy.Core.Defs;

namespace Messy.Core.Sim;

/// <summary>
/// Tracks each host's level in every state and raises the level events. Entities read their own
/// stat; a faction reads the average of its living units, and the camp the average of all
/// recruited units (integer division). A new entity starts in its level without an event.
/// </summary>
public sealed class StateTracker
{
    private readonly SimWorld _world;
    private readonly StatId[] _stats;
    private readonly Dictionary<SimHost, byte>[] _levels;

    internal StateTracker(SimWorld world)
    {
        _world = world;
        var states = world.Defs.States;
        _stats = states.Select(s => world.StatIds[s.Stat]).ToArray();
        _levels = states.Select(_ => new Dictionary<SimHost, byte>()).ToArray();
    }

    /// <summary>The host's level in a state, or null if it doesn't have that stat.</summary>
    public byte? LevelOf(SimHost host, ushort state)
    {
        if (_levels[state].TryGetValue(host, out var level)) return level;
        // Not seen by an update yet (spawned this tick): compute without hysteresis.
        return Average(host, _stats[state]) is { } value ? Initial(_world.Defs.States[state], value) : null;
    }

    internal void Update()
    {
        for (ushort s = 0; s < _stats.Length; s++)
        {
            var def = _world.Defs.States[s];
            var levels = _levels[s];
            foreach (var host in levels.Keys.Where(h => h is SimEntity { Alive: false }).ToList())
                levels.Remove(host);

            foreach (var entity in _world.Entities)
                if (entity.HasStat(_stats[s]))
                    Track(def, s, entity, entity.Effective(_stats[s]), EventKind.Enter, EventKind.Exit);

            foreach (var faction in _world.Factions)
                if (faction.Recruited && Average(faction, _stats[s]) is { } average)
                    Track(def, s, faction, average, EventKind.FactionEnter, EventKind.FactionExit);

            if (Average(_world.Camp, _stats[s]) is { } camp)
                Track(def, s, _world.Camp, camp, null, null);
        }
    }

    private void Track(StateDef def, ushort state, SimHost host, long value, EventKind? enter, EventKind? exit)
    {
        var levels = _levels[state];
        if (!levels.TryGetValue(host, out var current))
        {
            levels[host] = Initial(def, value);
            return;
        }
        var next = Next(def, current, value);
        if (next == current) return;
        levels[host] = next;
        if (exit is { } x) _world.Events.Raise(new EventKey(x, new LevelRef(state, current)), host);
        if (enter is { } n) _world.Events.Raise(new EventKey(n, new LevelRef(state, next)), host);
    }

    /// <summary>The level `value` falls in, ignoring the margin.</summary>
    public static byte Initial(StateDef def, long value)
    {
        byte level = 0;
        while (level + 1 < def.Levels.Count && value >= def.Levels[level + 1].From) level++;
        return level;
    }

    /// <summary>Up a level at its bound; back down only `margin` below the current level's bound.</summary>
    public static byte Next(StateDef def, byte current, long value)
    {
        var level = current;
        while (level + 1 < def.Levels.Count && value >= def.Levels[level + 1].From) level++;
        if (level != current) return level;
        while (level > 0 && value < def.Levels[level].From - def.Margin) level--;
        return level;
    }

    private long? Average(SimHost host, StatId stat)
    {
        if (host is SimEntity entity) return entity.HasStat(stat) ? entity.Effective(stat) : null;
        long sum = 0, count = 0;
        foreach (var unit in _world.UnitsOf(host))
        {
            if (!unit.HasStat(stat)) continue;
            sum += unit.Effective(stat);
            count++;
        }
        return count == 0 ? null : sum / count;
    }
}

namespace Loum.Ecs;

/// <summary>
/// A unit's mark for the stats system (decision 146): its stats' effective values are to be
/// computed again. A column of its own, one byte a unit, so the stats system's pass reads little;
/// true on every prefab with a stat (<c>WordBake.SetStat</c>), so each instance starts marked,
/// whatever spawned it.
/// </summary>
[State]
internal struct StatsDirty
{
    public bool Value;
}

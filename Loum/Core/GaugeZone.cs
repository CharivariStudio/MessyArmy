using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A unit's zone in one gauge, <c>(GaugeZone, gauge)</c> (decisions 159 and 174): the index of the
/// gauge's zone it's in, -1 before its first tick (decision 161). Kept by Loum's threshold pass, read
/// by systems and by the snapshot; a zone's changes are <see cref="ZoneChanged"/> events.
/// </summary>
[State]
public readonly record struct GaugeZone
{
    internal GaugeZone(int index) => Index = index;

    /// <summary>The zone, from 0 (the gauge's first) up; -1 for none yet.</summary>
    public int Index { get; }

    /// <summary>No zone yet: what every prefab holds, so each unit enters its first.</summary>
    internal static GaugeZone None => new(-1);
}

/// <summary>
/// A unit changed zone in a gauge (decisions 159, 161, 162 and 174): published by the threshold pass,
/// read by the while service, events and presenters.
/// </summary>
/// <param name="Entity">The unit.</param>
/// <param name="Unit">Its stable id, for a save or a presenter; <c>default</c> for an entity the sim didn't number.</param>
/// <param name="Gauge">The gauge's place among the data's gauges (<c>data.Ids&lt;GaugeEntry&gt;()</c>).</param>
/// <param name="From">The zone it left, -1 for none (its first, decision 161).</param>
/// <param name="To">The zone it entered.</param>
public readonly record struct ZoneChanged(Entity Entity, SimId Unit, int Gauge, int From, int To);

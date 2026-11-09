using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A unit's zone in one gauge, <c>(GaugeZone, gauge)</c> (decisions 159 and 174): the gauge's zone it's
/// in, none before its first tick (decision 161). Kept by Loum's threshold pass, read
/// by systems and by the snapshot; a zone's changes are <see cref="ZoneChanged"/> events.
/// </summary>
[State]
public readonly record struct GaugeZone
{
    internal GaugeZone(int index) => Zone = new ZoneRef(index);

    /// <summary>The zone, by its place in the gauge (decision 398): what a save holds.</summary>
    public ZoneRef Zone { get; }

    /// <summary>The zone's place, from 0 (the gauge's first) up; -1 for none yet.</summary>
    public int Index => Zone.Index;

    /// <summary>No zone yet: what every prefab holds, so each unit enters its first.</summary>
    internal static GaugeZone None => new(-1);
}

/// <summary>
/// A unit changed zone in a gauge (decisions 159, 161, 162 and 174): published by the threshold pass,
/// read by the while service, events and presenters.
/// </summary>
/// <param name="Entity">The unit.</param>
/// <param name="Unit">Its stable id, for a save or a presenter; <c>default</c> for an entity the sim didn't number.</param>
/// <param name="Gauge">The gauge's place among the data's gauges (<c>data.Gauges</c>).</param>
/// <param name="From">The zone it left, none for its first (decision 161).</param>
/// <param name="To">The zone it entered; none for a linked stat gone with its trait (decisions 282 and 305).</param>
[SavedEvent]
public readonly record struct ZoneChanged(Entity Entity, SimId Unit, GaugeRef Gauge, ZoneRef From, ZoneRef To);

/// <summary>
/// A pass's <see cref="ZoneChanged"/> by unit (decisions 402 and 405). D5: a pass visits a row once,
/// and only a unit reaches it, each with its own <see cref="SimId"/>: no tie. A game can't make a
/// holder without one, and a companion, holding no <see cref="StatsDirty"/>, isn't in the query.
/// </summary>
internal readonly struct ZoneChangedBySimId : IEventKey<ZoneChanged>
{
    /// <inheritdoc/>
    public ulong Of(in ZoneChanged value) => (ulong)value.Unit.Value;
}

/// <summary>
/// A template's watched average in one gauge, <c>(TemplateAverage, gauge)</c> on its companion
/// (decisions 197, 228 and 239): the zone the average is in, none with no living unit below it; and
/// the average and the count of units it was taken over, as of the last threshold pass. Kept by
/// Loum's threshold pass, saved with the companion: the zone is the margin's memory, the value
/// and count are taken again every tick. Its own component, not <see cref="GaugeZone"/>, so no
/// query of units' zones ever counts a companion.
/// </summary>
[State]
public readonly record struct TemplateAverage
{
    internal TemplateAverage(int zone, int value, int count)
    {
        Zone = new ZoneRef(zone);
        Value = value;
        Count = count;
    }

    /// <summary>The zone the average is in; none with no unit below the template.</summary>
    public ZoneRef Zone { get; }

    /// <summary>The average of its units' values as read, in the stat's sim units, truncated; 0 with no unit.</summary>
    public int Value { get; }

    /// <summary>How many units it was taken over: those below the template with the gauge's stat.</summary>
    public int Count { get; }

    /// <summary>Before its first pass, and with no unit: no zone (decision 239).</summary>
    internal static TemplateAverage Empty => new(-1, 0, 0);
}

/// <summary>
/// A template changed zone in a gauge (decisions 197, 239 and 335): its value of the gauge's stat,
/// its average or its own stat (decision 288), one value a level. An average's is published by the
/// threshold pass after that gauge's units' <see cref="ZoneChanged"/> events; an own stat's by the
/// type-stats pass, before them, or after the <c>while</c>s when it's lost with its trait (decision
/// 334). Its own type, so a reader of units' changes never meets a companion.
/// </summary>
/// <param name="Template">The template's companion (decision 228).</param>
/// <param name="Gauge">The gauge's place among the data's gauges.</param>
/// <param name="From">The zone it left, none for its first, back from no unit, or from its own stat not held.</param>
/// <param name="To">The zone it entered, none when the template lost its last unit (decision 239), or its own stat.</param>
[SavedEvent]
public readonly record struct TemplateZoneChanged(Entity Template, GaugeRef Gauge, ZoneRef From, ZoneRef To);

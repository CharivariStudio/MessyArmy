using Godot;

namespace MessyArmy;

/// <summary>
/// The shape decision 518 set aside for per-entity events: one signal on the sim's object (a <c>RefCounted</c>, as
/// <c>ISim</c>'s implementation is) carrying the entity's id, every entity's node connected and filtering by id.
/// </summary>
internal sealed partial class SimSignals : RefCounted
{
    /// <summary>An entity's state changed: its id.</summary>
    [Signal]
    public delegate void EntityChangedEventHandler(long id);

    /// <summary>Emits <c>EntityChanged</c> for <paramref name="id"/>, through the span overload.</summary>
    public void Raise(long id) => EmitSignal(SignalName.EntityChanged, [id]);

    /// <summary>How many connections <c>EntityChanged</c> has.</summary>
    public int Connections => GetSignalConnectionList(SignalName.EntityChanged).Count;
}

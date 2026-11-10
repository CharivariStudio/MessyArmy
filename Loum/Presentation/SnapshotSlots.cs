using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Each entity's slot in a snapshot's columns (#104): given the first time a snapshot sees the entity, from 0 up, and
/// kept for the session. A presenter names an entity by its slot, a plain <c>int</c> (Rules 2 in Docs/Architecture.md):
/// the command envelope turns it back into its <see cref="SimId"/>.
/// </summary>
internal sealed class SnapshotSlots
{
    private readonly Dictionary<SimId, int> _slots = []; // looked up only (D2)
    private SimId[] _ids = new SimId[16];

    /// <summary>The slots given so far: every slot below it holds an entity.</summary>
    public int Count { get; private set; }

    /// <summary>The slot of <paramref name="id"/>, a new one the first time.</summary>
    public int SlotOf(SimId id)
    {
        if (_slots.TryGetValue(id, out var slot))
            return slot;
        slot = Count++;
        if (slot == _ids.Length)
            Array.Resize(ref _ids, slot * 2);
        _ids[slot] = id;
        _slots.Add(id, slot);
        return slot;
    }

    /// <summary>The slot of <paramref name="id"/> if it has one, giving none.</summary>
    public bool TryGetSlot(SimId id, out int slot) => _slots.TryGetValue(id, out slot);

    /// <summary>The entity in <paramref name="slot"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No entity has that slot.</exception>
    public SimId IdOf(int slot) =>
        (uint)slot < (uint)Count
            ? _ids[slot]
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, "No entity has that slot in this snapshot.");
}

using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Each entity's slot in a snapshot's columns (#104): given the first time a snapshot sees the entity, from 0 up, and
/// kept for the session. A presenter names an entity by its slot, a plain <c>int</c> (Rules 2 in Docs/Architecture.md):
/// the command envelope turns it back into its <see cref="SimId"/>. A restart (#403) forgets the ids of the game before
/// it, whose slots stay given and are never given again: the new game's entities take slots after them.
/// </summary>
internal sealed class SnapshotSlots
{
    private readonly Dictionary<SimId, int> _slots = []; // looked up only (D2)
    private SimId[] _ids = new SimId[16];
    private int _first; // the first slot of the game running: those before it are a game's before a restart

    /// <summary>
    /// The slots given so far: every slot below it holds an entity, or one of a game before a restart.
    /// </summary>
    public int Count { get; private set; }

    /// <summary>The first slot the game running gave: 0 until a restart.</summary>
    public int First => _first;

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

    /// <summary>
    /// The entity in <paramref name="slot"/>; <c>default</c>, no entity, for a slot of a game before a restart, whose
    /// id may name another entity in the game running.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No entity has that slot.</exception>
    public SimId IdOf(int slot) =>
        (uint)slot < (uint)Count
            ? (slot < _first ? default : _ids[slot])
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, "No entity has that slot in this snapshot.");

    /// <summary>
    /// A restart (#403): the ids given so far forgotten, their slots kept, and the next slot given at
    /// <paramref name="first"/> or after those given, whichever is later: the first slot of the new game.
    /// </summary>
    public void Restart(int first)
    {
        _slots.Clear();
        if (first > Count)
        {
            if (_ids.Length < first)
                Array.Resize(ref _ids, Math.Max(first, _ids.Length * 2));
            Array.Clear(_ids, Count, first - Count); // slots no frame took a game's ids for: none
            Count = first;
        }
        _first = Count;
    }
}

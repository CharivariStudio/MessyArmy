using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// One kind of value the snapshot holds for each entity, by its slot: what every <see cref="Channel{T}"/> is, the
/// type a presenter reads. Only Loum makes channels: take them from the session's snapshot
/// (<see cref="Snapshot.Templates"/>, <see cref="Snapshot.Component{T}"/>, <see cref="Snapshot.Jobs"/>,
/// <see cref="Snapshot.Traits"/>).
/// </summary>
/// <remarks>
/// "Channels and bindings" and "Reading the snapshot" in Docs/Architecture.md. One value per entity slot, at the last
/// snapshot and at the one before, with the slots whose value changed between the two. The snapshot copies every
/// channel generically; a channel never knows what its value means. Its constructor is <c>private protected</c>, so
/// only Loum's channels derive from it.
/// </remarks>
public abstract class Channel
{
    /// <summary>Only Loum's channels derive from it.</summary>
    private protected Channel() { }

    /// <summary>Reads every entity's value into the column of the previous tick, the snapshot's last step to come.</summary>
    internal abstract void TakePrevious(SnapshotSlots slots);

    /// <summary>Reads every entity's value, works out what changed, and keeps the old one as the previous.</summary>
    /// <param name="previousTaken">The previous column holds the tick before the last already (<see cref="TakePrevious"/>).</param>
    internal abstract void Copy(SnapshotSlots slots, bool previousTaken);

    /// <summary>Empties the change list: a frame that ran no tick changed nothing.</summary>
    internal abstract void ClearChanges();

    /// <summary>Frees the channel's query.</summary>
    internal abstract void Free();
}

/// <summary>Where a channel's values come from: its terms after the <see cref="SimId"/> (term 0), and how a chunk reads them.</summary>
internal interface IChannelSource<T>
    where T : unmanaged
{
    /// <summary>Adds its terms, from term 1.</summary>
    QueryBuilder Terms(QueryBuilder query);

    /// <summary>Reads a chunk's values, one per row, into <paramref name="values"/>.</summary>
    void Read(Query.Chunk chunk, Span<T> values);

    /// <summary>
    /// True when the chunk's rows hold the value, so a channel whose terms are all optional skips the rest, which have
    /// none: each unit's job, held by a few. Every row of a chunk alike, its table.
    /// </summary>
    bool Holds(Query.Chunk chunk) => true;
}

/// <summary>
/// One <typeparamref name="T"/> value for each entity of the snapshot, by its slot: its value at the last snapshot
/// (<see cref="Current"/>), its value at the tick before (<see cref="Previous"/>), to draw it between the two, and the
/// slots whose value changed since the snapshot before (<see cref="Changed"/>), so a view redraws only those. An entity
/// may have no value here (<see cref="Has"/>): it doesn't hold it, or it's gone. Take one from the session's snapshot,
/// <see cref="Snapshot.Component{T}"/> for a component of the game, and keep it: each step fills it again, never
/// replaces it.
/// </summary>
/// <remarks>
/// #104. Flat columns indexed by an entity's slot, the change list worked out during the copy. Copying allocates
/// nothing, but for its columns growing when the sim holds more entities than ever before.
/// </remarks>
/// <typeparam name="T">
/// The value: a component of the game (Messy's <c>Position</c>), a unit's job (<see cref="UnitJob"/>,
/// <see cref="Snapshot.Jobs"/>), or a number (a template's).
/// </typeparam>
public sealed class Channel<T> : Channel
    where T : unmanaged, IEquatable<T>
{
    private readonly Query _query;
    private readonly IChannelSource<T> _source;
    private T[] _previous = [];
    private T[] _current = [];
    private bool[] _has = [];
    private int[] _seenAt = []; // the copy that last saw each slot's entity hold the value
    private int[] _takenAt = []; // the copy whose previous value TakePrevious read for each slot
    private int _copy;
    private int[] _changed = [];
    private int _changes;
    private T[] _row = []; // one chunk's values, grown once to the widest chunk

    /// <summary>A channel whose query is the entities with a <see cref="SimId"/>, then <paramref name="source"/>'s terms.</summary>
    internal Channel(World world, IChannelSource<T> source)
    {
        _source = source;
        _query = source.Terms(world.Query().With<SimId>(Access.Read)).Build();
    }

    /// <summary>
    /// The slots whose value changed since the snapshot before, each once: an entity that has a value for the first
    /// time, one whose value differs, and one that no longer has it (gone, or its component removed), whose
    /// <see cref="Has"/> is then false. Empty after a frame that ran no tick (<see cref="SimSession.Step"/> of 0), so
    /// read it every frame, after the frame's step. The first list, as the session starts or as the channel is first
    /// asked for, holds every entity that has a value: read it before the next frame's step (in Godot's
    /// <c>_Ready</c>, say), which empties or replaces it.
    /// </summary>
    public ReadOnlySpan<int> Changed => _changed.AsSpan(0, _changes);

    /// <summary>
    /// Whether the entity in <paramref name="slot"/> has a value in this channel: false for a slot no entity has yet,
    /// for an entity that doesn't hold it, and for one that's gone. Ask it before <see cref="Current"/> and
    /// <see cref="Previous"/>.
    /// </summary>
    /// <param name="slot">The entity's slot in the snapshot.</param>
    public bool Has(int slot) => (uint)slot < (uint)_has.Length && _has[slot];

    /// <summary>The value of the entity in <paramref name="slot"/> at the last snapshot.</summary>
    /// <param name="slot">The entity's slot in the snapshot.</param>
    /// <exception cref="ArgumentOutOfRangeException">The entity in that slot has no value here (<see cref="Has"/>).</exception>
    public T Current(int slot) => _current[Checked(slot)];

    /// <summary>
    /// The value of the entity in <paramref name="slot"/> at the tick before the last snapshot's, to draw it between
    /// the two by the clock's <see cref="TickClock.Alpha"/>: its value then, even when several ticks ran since the
    /// snapshot before; its current one when it had none then, first seen at the last snapshot or regained in its last
    /// tick.
    /// </summary>
    /// <param name="slot">The entity's slot in the snapshot.</param>
    /// <exception cref="ArgumentOutOfRangeException">The entity in that slot has no value here (<see cref="Has"/>).</exception>
    public T Previous(int slot) => _previous[Checked(slot)];

    private int Checked(int slot) =>
        Has(slot)
            ? slot
            : throw new ArgumentOutOfRangeException(
                nameof(slot),
                slot,
                "No entity in that slot has this channel's value: ask Has first."
            );

    /// <inheritdoc/>
    internal override void TakePrevious(SnapshotSlots slots)
    {
        foreach (var chunk in _query)
        {
            if (!_source.Holds(chunk))
                continue;
            var ids = chunk.ReadField<SimId>(0);
            var values = Row(ids.Length);
            _source.Read(chunk, values);
            for (var i = 0; i < ids.Length; i++)
            {
                // Only an entity the last snapshot had: one born in the frame gets its slot at the copy, if it's
                // still there then, so every slot holds an entity.
                if (slots.TryGetSlot(ids[i], out var slot) && Has(slot))
                {
                    _previous[slot] = values[i];
                    _takenAt[slot] = _copy + 1; // the copy to come
                }
            }
        }
    }

    /// <inheritdoc/>
    internal override void Copy(SnapshotSlots slots, bool previousTaken)
    {
        _changes = 0;
        _copy++;
        foreach (var chunk in _query)
        {
            if (!_source.Holds(chunk))
                continue; // its rows hold no value: seen by no copy, so lost if they had one
            var ids = chunk.ReadField<SimId>(0);
            var values = Row(ids.Length);
            _source.Read(chunk, values);
            for (var i = 0; i < ids.Length; i++)
            {
                var slot = slots.SlotOf(ids[i]);
                Grow(slot);
                var value = values[i];
                _seenAt[slot] = _copy;
                if (!_has[slot])
                {
                    _has[slot] = true;
                    _previous[slot] = value;
                    _current[slot] = value;
                    _changed[_changes++] = slot;
                    continue;
                }

                if (!previousTaken)
                    _previous[slot] = _current[slot];
                else if (_takenAt[slot] != _copy)
                    _previous[slot] = value; // lost before the tick before the last, regained in the last: as if new
                if (!value.Equals(_current[slot]))
                    _changed[_changes++] = slot;
                _current[slot] = value;
            }
        }
        // What held the value at the last copy and isn't seen now has lost it: changed, and no longer had.
        for (var slot = 0; slot < _has.Length; slot++)
        {
            if (_has[slot] && _seenAt[slot] != _copy)
            {
                _has[slot] = false;
                _changed[_changes++] = slot;
            }
        }
    }

    /// <inheritdoc/>
    internal override void ClearChanges() => _changes = 0;

    /// <inheritdoc/>
    internal override void Free() => _query.Dispose();

    private Span<T> Row(int count)
    {
        if (_row.Length < count)
            _row = new T[count];
        return _row.AsSpan(0, count);
    }

    // Every column as long as the slots so far, doubled when a new one is past them: a column grows a few times in a
    // game, never in a tick that spawns nothing.
    private void Grow(int slot)
    {
        if (slot < _has.Length)
            return;
        var length = Math.Max(slot + 1, Math.Max(16, _has.Length * 2));
        Array.Resize(ref _previous, length);
        Array.Resize(ref _current, length);
        Array.Resize(ref _has, length);
        Array.Resize(ref _seenAt, length);
        Array.Resize(ref _takenAt, length);
        Array.Resize(ref _changed, length);
    }
}

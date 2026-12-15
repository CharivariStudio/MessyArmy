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
/// only Loum's channels derive from it. A channel only reads: its writer, on the sim's thread, copies the world into
/// columns, which a channel reads as they are when the sim runs on the presenter's thread, or through a buffer handed
/// over between the two threads otherwise (decision 517, amended, #401).
/// </remarks>
public abstract class Channel
{
    /// <summary>Only Loum's channels derive from it.</summary>
    private protected Channel() { }

    /// <summary>
    /// Reads <paramref name="columns"/> from now on: its writer's own in mode A, a published buffer's in mode B
    /// (decision 517, amended, #401).
    /// </summary>
    internal abstract void Show(ChannelColumns columns);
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

    /// <summary>
    /// The source reading <paramref name="game"/> after a restart (#403), whose slots <paramref name="slots"/> gives:
    /// itself when it reads nothing of a game's own, a component's channel say.
    /// </summary>
    IChannelSource<T> For(RunningGame game, SnapshotSlots slots) => this;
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
/// #104. Flat columns indexed by an entity's slot, the change list worked out during the copy, by the channel's writer
/// on the sim's thread (decision 517, amended, #401). Copying allocates nothing, but for its columns growing when the
/// sim holds more entities than ever before.
/// </remarks>
/// <typeparam name="T">
/// The value: a component of the game (Messy's <c>Position</c>), a unit's job (<see cref="UnitJob"/>,
/// <see cref="Snapshot.Jobs"/>), or a number (a template's).
/// </typeparam>
public sealed class Channel<T> : Channel
    where T : unmanaged, IEquatable<T>
{
    private ChannelColumns<T> _columns;

    /// <summary>A channel reading <paramref name="columns"/>, until it's shown others.</summary>
    internal Channel(ChannelColumns<T> columns) => _columns = columns;

    /// <summary>
    /// The slots whose value changed since the snapshot before, each once: an entity that has a value for the first
    /// time, one whose value differs, and one that no longer has it (gone, or its component removed), whose
    /// <see cref="Has"/> is then false. Empty after a frame that ran no tick (<see cref="SimSession.Step"/> of 0), so
    /// read it every frame, after the frame's step. The first list, as the session starts or as the channel is first
    /// asked for, holds every entity that has a value: read it before the next frame's step (in Godot's
    /// <c>_Ready</c>, say), which empties or replaces it.
    /// </summary>
    public ReadOnlySpan<int> Changed => _columns.ChangedSlots;

    /// <summary>
    /// Whether the entity in <paramref name="slot"/> has a value in this channel: false for a slot no entity has yet,
    /// for an entity that doesn't hold it, and for one that's gone. Ask it before <see cref="Current"/> and
    /// <see cref="Previous"/>.
    /// </summary>
    /// <param name="slot">The entity's slot in the snapshot.</param>
    public bool Has(int slot)
    {
        var has = _columns.Has;
        return (uint)slot < (uint)has.Length && has[slot];
    }

    /// <summary>The value of the entity in <paramref name="slot"/> at the last snapshot.</summary>
    /// <param name="slot">The entity's slot in the snapshot.</param>
    /// <exception cref="ArgumentOutOfRangeException">The entity in that slot has no value here (<see cref="Has"/>).</exception>
    public T Current(int slot) => _columns.Current[Checked(slot)];

    /// <summary>
    /// The value of the entity in <paramref name="slot"/> at the tick before the last snapshot's, to draw it between
    /// the two by the clock's <see cref="TickClock.Alpha"/>: its value then, even when several ticks ran since the
    /// snapshot before; its current one when it had none then, first seen at the last snapshot or regained in its last
    /// tick.
    /// </summary>
    /// <param name="slot">The entity's slot in the snapshot.</param>
    /// <exception cref="ArgumentOutOfRangeException">The entity in that slot has no value here (<see cref="Has"/>).</exception>
    public T Previous(int slot) => _columns.Previous[Checked(slot)];

    private int Checked(int slot) =>
        Has(slot)
            ? slot
            : throw new ArgumentOutOfRangeException(
                nameof(slot),
                slot,
                "No entity in that slot has this channel's value: ask Has first."
            );

    /// <inheritdoc/>
    internal override void Show(ChannelColumns columns) => _columns = (ChannelColumns<T>)columns;
}

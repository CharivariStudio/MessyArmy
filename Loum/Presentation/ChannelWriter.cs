using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// The columns a channel reads (decision 517, amended: modes B and C, #401): its change list, and in the derived type
/// one value a slot. A channel's writer owns one set, which mode A's channel reads as it is; each published buffer holds
/// a copy of its own, which mode B's channel reads.
/// </summary>
internal abstract class ChannelColumns
{
    /// <summary>The slots whose value changed, the first <see cref="Changes"/> of them.</summary>
    public int[] Changed = [];

    /// <summary>How many of <see cref="Changed"/> hold a slot.</summary>
    public int Changes;

    /// <summary>
    /// In a published buffer, the last tick each entry of <see cref="Changed"/> changed at, by its place there: what the
    /// presenter's take drops a change it has seen by. Unused in a writer's own columns.
    /// </summary>
    public long[] ChangedAt = [];

    /// <summary>The slots whose value changed.</summary>
    public ReadOnlySpan<int> ChangedSlots => Changed.AsSpan(0, Changes);

    /// <summary>
    /// Drops from the change list every slot that last changed at <paramref name="tick"/> or before, the others kept
    /// in order: the presenter's take, of the ticks it has seen.
    /// </summary>
    public void DropThrough(long tick)
    {
        var kept = 0;
        for (var i = 0; i < Changes; i++)
        {
            if (ChangedAt[i] <= tick)
                continue;
            Changed[kept] = Changed[i];
            ChangedAt[kept] = ChangedAt[i];
            kept++;
        }
        Changes = kept;
    }

    /// <summary>
    /// A channel a restart's new world can't read (#403): every slot that had a value has none, each listed changed.
    /// </summary>
    public void Empty()
    {
        var has = HasColumn;
        GrowChanges(has.Length);
        Changes = 0;
        for (var slot = 0; slot < has.Length; slot++)
        {
            if (!has[slot])
                continue;
            has[slot] = false;
            Changed[Changes++] = slot;
        }
    }

    /// <summary>Whether each slot has a value, by slot.</summary>
    protected abstract bool[] HasColumn { get; }

    /// <summary>Makes the change list room for <paramref name="count"/> slots, its stamps too.</summary>
    public void GrowChanges(int count)
    {
        if (Changed.Length < count)
            Array.Resize(ref Changed, Math.Max(count, Math.Max(16, Changed.Length * 2)));
        if (ChangedAt.Length < Changed.Length)
            Array.Resize(ref ChangedAt, Changed.Length);
    }
}

/// <summary>A <see cref="Channel{T}"/>'s columns: each slot's value at the last tick and at the one before, and whether it has one.</summary>
internal sealed class ChannelColumns<T> : ChannelColumns
    where T : unmanaged
{
    /// <inheritdoc/>
    protected override bool[] HasColumn => Has;

    /// <summary>Each slot's value at the tick before the last.</summary>
    public T[] Previous = [];

    /// <summary>Each slot's value at the last tick.</summary>
    public T[] Current = [];

    /// <summary>Whether each slot has a value.</summary>
    public bool[] Has = [];

    /// <summary>
    /// Copies the first <paramref name="count"/> slots' values of <paramref name="from"/>, growing to hold them: a slot
    /// past <paramref name="from"/>'s columns, which no entity holding the value has reached, has none.
    /// </summary>
    public void CopyValues(ChannelColumns<T> from, int count)
    {
        if (Has.Length < count)
        {
            var length = Math.Max(count, Math.Max(16, Has.Length * 2));
            Array.Resize(ref Previous, length);
            Array.Resize(ref Current, length);
            Array.Resize(ref Has, length);
        }
        var held = Math.Min(count, from.Has.Length);
        Array.Copy(from.Previous, Previous, held);
        Array.Copy(from.Current, Current, held);
        Array.Copy(from.Has, Has, held);
        Array.Clear(Has, held, count - held);
    }
}

/// <summary>
/// The sim's side of one channel (decision 517, amended, #401): its Flecs query, the change detection, and its own
/// columns, on the sim's thread alone. Mode A's channel reads those columns as they are, so it costs what one channel
/// did before the split; mode B copies them into each published buffer, with the slots changed since the last buffer the
/// presenter is known to have taken (<see cref="Keep"/>, <see cref="Drop"/>).
/// </summary>
internal abstract class ChannelWriter
{
    private int[] _kept = []; // mode B: the slots changed since the last buffer known taken, each once
    private int _keptCount;
    private long[] _keptAt = []; // by slot: the last tick it changed at while kept; 0 while not kept

    /// <summary>The writer's own columns: what mode A's channel reads.</summary>
    public abstract ChannelColumns Own { get; }

    /// <summary>Builds its query on <paramref name="world"/>: on the sim's thread, once.</summary>
    public abstract void Open(World world);

    /// <summary>Reads every entity's value into the previous column: before a frame's last tick (mode A).</summary>
    public abstract void TakePrevious(SnapshotSlots slots);

    /// <summary>Reads every entity's value, works out what changed, and keeps the old one as the previous.</summary>
    /// <param name="slots">The sim's side's slots, a new one given to an entity seen for the first time.</param>
    /// <param name="previousTaken">The previous column holds the tick before the last already (<see cref="TakePrevious"/>).</param>
    public abstract void Copy(SnapshotSlots slots, bool previousTaken);

    /// <summary>Empty columns of this channel's kind, for a published buffer.</summary>
    public abstract ChannelColumns NewColumns();

    /// <summary>Copies its own values of the first <paramref name="count"/> slots into <paramref name="into"/>.</summary>
    public abstract void CopyValues(ChannelColumns into, int count);

    /// <summary>Frees its query, if it built one, on its world's thread: <see cref="Open"/> builds another.</summary>
    public abstract void Free();

    /// <summary>
    /// The number of the game its source reads, as <see cref="RunningGame.Number"/> counts them: 0 for the session's
    /// first, one more each restart (#403).
    /// </summary>
    public long Game { get; private set; }

    /// <summary>
    /// A restart (#403), its query freed: its source now reads <paramref name="game"/>, whose slots
    /// <paramref name="slots"/> gives, before <see cref="Open"/> builds its query on that game's world. Its columns are
    /// kept, so the next copy finds every entity of the game before gone, its slot listed as changed.
    /// </summary>
    public void Restart(RunningGame game, SnapshotSlots slots)
    {
        Resource(game, slots);
        Game = game.Number;
    }

    /// <summary>
    /// Its source made to read <paramref name="game"/>: nothing for a source that reads nothing of a game's own.
    /// </summary>
    protected virtual void Resource(RunningGame game, SnapshotSlots slots) { }

    /// <summary>
    /// Mode B, after <see cref="Copy"/>: keeps the slots that changed in <paramref name="tick"/>, each stamped with it,
    /// beside those kept from the ticks before, until a buffer holding them is known to be taken.
    /// </summary>
    public void Keep(long tick)
    {
        var own = Own;
        for (var i = 0; i < own.Changes; i++)
        {
            var slot = own.Changed[i];
            if (_keptAt.Length <= slot)
                Array.Resize(ref _keptAt, Math.Max(slot + 1, Math.Max(16, _keptAt.Length * 2)));
            if (_keptAt[slot] == 0)
            {
                if (_keptCount == _kept.Length)
                    Array.Resize(ref _kept, Math.Max(16, _kept.Length * 2));
                _kept[_keptCount++] = slot;
            }
            _keptAt[slot] = tick;
        }
    }

    /// <summary>
    /// Mode B: forgets the slots kept that last changed at <paramref name="tick"/> or before, a buffer holding them
    /// having been taken; those that changed since stay.
    /// </summary>
    public void Drop(long tick)
    {
        var kept = 0;
        for (var i = 0; i < _keptCount; i++)
        {
            var slot = _kept[i];
            if (_keptAt[slot] <= tick)
            {
                _keptAt[slot] = 0;
                continue;
            }
            _kept[kept++] = slot;
        }
        _keptCount = kept;
    }

    /// <summary>
    /// Mode B: fills <paramref name="into"/>, a published buffer's columns, with its own values of the first
    /// <paramref name="count"/> slots and every slot kept, each with the last tick it changed at.
    /// </summary>
    public void Fill(ChannelColumns into, int count)
    {
        CopyValues(into, count);
        into.GrowChanges(_keptCount);
        for (var i = 0; i < _keptCount; i++)
        {
            var slot = _kept[i];
            into.Changed[i] = slot;
            into.ChangedAt[i] = _keptAt[slot];
        }
        into.Changes = _keptCount;
    }
}

/// <summary>
/// The sim's side of a <see cref="Channel{T}"/> (#104; decision 517, amended, #401): the entities with a
/// <see cref="SimId"/>, then <see cref="IChannelSource{T}"/>'s terms, read into its own columns.
/// </summary>
internal sealed class ChannelWriter<T> : ChannelWriter
    where T : unmanaged, IEquatable<T>
{
    private readonly ChannelColumns<T> _own = new();
    private IChannelSource<T> _source; // another after a restart (#403)
    private Query? _query; // built by Open, on the sim's thread
    private int[] _seenAt = []; // the copy that last saw each slot's entity hold the value
    private int[] _takenAt = []; // the copy whose previous value TakePrevious read for each slot
    private int _copy;
    private T[] _row = []; // one chunk's values, grown once to the widest chunk

    /// <summary>A writer reading <paramref name="source"/>'s values, its query built by <see cref="Open"/>.</summary>
    public ChannelWriter(IChannelSource<T> source) => _source = source;

    /// <inheritdoc/>
    public override ChannelColumns Own => _own;

    /// <summary>Its own columns, typed: what mode A's channel reads.</summary>
    public ChannelColumns<T> Columns => _own;

    /// <inheritdoc/>
    public override void Open(World world) => _query = _source.Terms(world.Query().With<SimId>(Access.Read)).Build();

    /// <inheritdoc/>
    public override void TakePrevious(SnapshotSlots slots)
    {
        foreach (var chunk in Opened())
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
                if (slots.TryGetSlot(ids[i], out var slot) && slot < _own.Has.Length && _own.Has[slot])
                {
                    _own.Previous[slot] = values[i];
                    _takenAt[slot] = _copy + 1; // the copy to come
                }
            }
        }
    }

    /// <inheritdoc/>
    public override void Copy(SnapshotSlots slots, bool previousTaken)
    {
        var own = _own;
        own.Changes = 0;
        _copy++;
        foreach (var chunk in Opened())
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
                if (!own.Has[slot])
                {
                    own.Has[slot] = true;
                    own.Previous[slot] = value;
                    own.Current[slot] = value;
                    own.Changed[own.Changes++] = slot;
                    continue;
                }

                if (!previousTaken)
                    own.Previous[slot] = own.Current[slot];
                else if (_takenAt[slot] != _copy)
                    own.Previous[slot] = value; // lost before the tick before the last, regained in the last: as if new
                if (!value.Equals(own.Current[slot]))
                    own.Changed[own.Changes++] = slot;
                own.Current[slot] = value;
            }
        }
        // What held the value at the last copy and isn't seen now has lost it: changed, and no longer had.
        for (var slot = 0; slot < own.Has.Length; slot++)
        {
            if (own.Has[slot] && _seenAt[slot] != _copy)
            {
                own.Has[slot] = false;
                own.Changed[own.Changes++] = slot;
            }
        }
    }

    /// <inheritdoc/>
    public override ChannelColumns NewColumns() => new ChannelColumns<T>();

    /// <inheritdoc/>
    public override void CopyValues(ChannelColumns into, int count) =>
        ((ChannelColumns<T>)into).CopyValues(_own, count);

    /// <inheritdoc/>
    public override void Free()
    {
        _query?.Dispose();
        _query = null;
    }

    /// <inheritdoc/>
    protected override void Resource(RunningGame game, SnapshotSlots slots) => _source = _source.For(game, slots);

    private Query Opened() =>
        _query ?? throw new InvalidOperationException("A channel's writer copies once its query is built (Open).");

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
        if (slot < _own.Has.Length)
            return;
        var length = Math.Max(slot + 1, Math.Max(16, _own.Has.Length * 2));
        Array.Resize(ref _own.Previous, length);
        Array.Resize(ref _own.Current, length);
        Array.Resize(ref _own.Has, length);
        Array.Resize(ref _seenAt, length);
        Array.Resize(ref _takenAt, length);
        Array.Resize(ref _own.Changed, length);
    }
}

/// <summary>
/// In place of a channel whose query the sim's thread couldn't build (a type that isn't a component, say): one asked
/// for in mode B, or one a restart's new world can't read (#403). Every channel after it keeps its place among the
/// buffers' columns. It copies nothing: the channel stays empty, and the next take or step throws why. After a restart,
/// <paramref name="emptied"/>: the first copy carries the slots its emptying listed gone, every later one none.
/// </summary>
internal sealed class RefusedWriter(ChannelWriter refused, bool emptied = false) : ChannelWriter
{
    private bool _listed = emptied; // the gone slots its emptying listed, for the next copy alone

    /// <inheritdoc/>
    public override ChannelColumns Own => refused.Own;

    /// <inheritdoc/>
    public override void Open(World world) { }

    /// <inheritdoc/>
    public override void TakePrevious(SnapshotSlots slots) { }

    /// <inheritdoc/>
    public override void Copy(SnapshotSlots slots, bool previousTaken)
    {
        if (_listed)
            _listed = false;
        else
            refused.Own.Changes = 0;
    }

    /// <inheritdoc/>
    public override ChannelColumns NewColumns() => refused.NewColumns();

    /// <inheritdoc/>
    public override void CopyValues(ChannelColumns into, int count) => refused.CopyValues(into, count); // none held

    /// <inheritdoc/>
    public override void Free() { }
}

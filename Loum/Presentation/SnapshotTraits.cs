using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// Each unit's named traits in a snapshot, as the game's data names them (<c>builder</c>), for a UI's filters: an
/// available builder is a unit with no job that holds <c>builder</c>. Read it from <see cref="Snapshot.Traits"/>; get a
/// trait's number once with <see cref="Of"/>, then ask each unit with <see cref="Has"/>, and look again at the units
/// in <see cref="Changed"/>. A unit holds a trait as the game's conditions read it: its own, its template's and those
/// its type passes down, and those its jobs grant.
/// </summary>
/// <remarks>
/// Decision 512. Copying allocates nothing, but for its columns growing past the most units seen so far. It reads the
/// columns its writer fills on the sim's thread, or a published buffer's copy of them (decision 517, amended, #401). A
/// restart reads the new game's data's traits (#403): a dev build's reload may have added or removed some.
/// </remarks>
public sealed class SnapshotTraits : Channel
{
    private readonly Dictionary<string, int> _byKey = []; // looked up only
    private int _named;
    private TraitColumns _columns;

    /// <summary>The traits named in <paramref name="content"/>'s data, read from <paramref name="columns"/>.</summary>
    internal SnapshotTraits(SimContent content, TraitColumns columns)
    {
        Read(content);
        _columns = columns;
    }

    /// <summary>
    /// The traits named in <paramref name="content"/>'s data from now on: the game a restart started's (#403).
    /// </summary>
    internal void Read(SimContent content)
    {
        _named = content.Bits.NamedCount;
        _byKey.Clear();
        var traits = content.Data.Ids<TraitEntry>();
        for (var t = 0; t < traits.Length; t++)
            _byKey.Add(content.Data.Key(traits[t]), t);
    }

    /// <summary>
    /// A trait's number among the data's named traits, what <see cref="Has"/> takes: <c>Of(Traits.Builder)</c>. A
    /// lookup by the trait's key: ask once and keep the number, not every frame.
    /// </summary>
    /// <param name="trait">The trait, by the bake's handle: <c>Traits.Builder</c>, say.</param>
    /// <returns>The trait's number; -1 when this data has no such trait.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="trait"/> is null.</exception>
    public int Of(EntryKey<TraitEntry> trait)
    {
        ArgumentNullException.ThrowIfNull(trait);
        return _byKey.TryGetValue(trait.Key, out var number) ? number : -1;
    }

    /// <summary>
    /// True when the unit in <paramref name="slot"/> held the trait numbered <paramref name="trait"/> at the last
    /// snapshot; false for a unit removed, a slot it hasn't seen, and a number <see cref="Of"/> didn't give.
    /// </summary>
    /// <param name="slot">The unit's slot in the snapshot.</param>
    /// <param name="trait">The trait's number, from <see cref="Of"/>.</param>
    public bool Has(int slot, int trait)
    {
        var columns = _columns;
        return (uint)slot < (uint)columns.Has.Length
            && columns.Has[slot]
            && (uint)trait < (uint)_named
            && TraitBits.Test(columns.Current.AsSpan(slot * columns.Words, columns.Words), trait);
    }

    /// <summary>
    /// The slots of the units whose traits differ from the snapshot before, each once, a unit first seen and a unit
    /// removed among them; empty after a frame that ran no tick.
    /// </summary>
    public ReadOnlySpan<int> Changed => _columns.ChangedSlots;

    /// <inheritdoc/>
    internal override void Show(ChannelColumns columns) => _columns = (TraitColumns)columns;
}

/// <summary>A <see cref="SnapshotTraits"/>' columns: each slot's named traits as bits, a few words a slot, and whether it has them.</summary>
internal sealed class TraitColumns(int words) : ChannelColumns
{
    /// <inheritdoc/>
    protected override bool[] HasColumn => Has;

    /// <summary>
    /// How many words a slot's traits take in <see cref="Current"/>: those of the game's data, another after a restart
    /// whose data names more or fewer traits (#403).
    /// </summary>
    public int Words { get; private set; } = words;

    /// <summary>Each slot's named traits at the last tick, <see cref="Words"/> words a slot.</summary>
    public ulong[] Current = [];

    /// <summary>Whether each slot is a unit holding the trait words.</summary>
    public bool[] Has = [];

    /// <summary>
    /// Copies the first <paramref name="count"/> slots' traits of <paramref name="from"/>, growing to hold them: a slot
    /// past <paramref name="from"/>'s columns has none.
    /// </summary>
    public void CopyValues(TraitColumns from, int count)
    {
        if (Words != from.Words)
            Relay(from.Words); // a restart's new data
        if (Has.Length < count)
        {
            var length = Math.Max(count, Math.Max(16, Has.Length * 2));
            Array.Resize(ref Current, length * Words);
            Array.Resize(ref Has, length);
        }
        var held = Math.Min(count, from.Has.Length);
        Array.Copy(from.Current, Current, held * Words);
        Array.Copy(from.Has, Has, held);
        Array.Clear(Has, held, count - held);
    }

    /// <summary>
    /// Lays the columns out <paramref name="words"/> words a slot, after a restart whose data names more or fewer
    /// traits (#403): every slot's traits dropped, whether it has them kept, so the next copy still finds the units
    /// gone.
    /// </summary>
    public void Relay(int words)
    {
        Words = words;
        Current = new ulong[Has.Length * words];
    }
}

/// <summary>
/// The sim's side of <see cref="SnapshotTraits"/> (decision 512; decision 517, amended, #401): the units holding the
/// trait words, every unit of the data, each one's own, its template's and its type's, read into its own columns.
/// </summary>
internal sealed class TraitsWriter : ChannelWriter
{
    private readonly TraitColumns _own;
    private SimContent _content; // the game's: another after a restart (#403)
    private TraitBits _bits;
    private WordsComponent _passed;
    private int _named;
    private int _words;
    private Query? _query; // built by Open, on the sim's thread
    private int[] _seenAt = [];
    private int _copy;
    private ulong[] _row = [];

    /// <summary>The traits of <paramref name="content"/>'s units, its query built by <see cref="Open"/>.</summary>
    public TraitsWriter(SimContent content)
    {
        (_content, _bits, _passed, _named, _words) = Read(content);
        _own = new TraitColumns(_words);
    }

    // What the writer reads of a game's content.
    private static (SimContent, TraitBits, WordsComponent, int Named, int Words) Read(SimContent content) =>
        (
            content,
            content.Bits,
            content.Companions.Passed,
            content.Bits.NamedCount,
            TraitBits.WordsFor(content.Bits.NamedCount)
        );

    /// <inheritdoc/>
    protected override void Resource(RunningGame game, SnapshotSlots slots)
    {
        (_content, _bits, _passed, _named, _words) = Read(game.Sim.Content);
        if (_own.Words != _words)
            _own.Relay(_words);
    }

    /// <inheritdoc/>
    public override ChannelColumns Own => _own;

    /// <summary>Its own columns, typed: what mode A's channel reads.</summary>
    public TraitColumns Columns => _own;

    /// <inheritdoc/>
    public override void Open(World world) =>
        _query = world
            .Query()
            .With<SimId>(Access.Read)
            .With(_bits.Own, Access.Read, Source.Self) // 1: its own
            .Optional(_bits.Template, Access.Read) // 2: its prefab's
            .Optional(_passed, _content.Companions.Type) // 3: its type's, up its pair
            .Build();

    /// <inheritdoc/>
    public override void TakePrevious(SnapshotSlots slots) { } // a unit's traits now only: no interpolation

    /// <inheritdoc/>
    public override void Copy(SnapshotSlots slots, bool previousTaken)
    {
        var own = _own;
        own.Changes = 0;
        _copy++;
        var query =
            _query ?? throw new InvalidOperationException("A channel's writer copies once its query is built (Open).");
        foreach (var chunk in query)
        {
            var ids = chunk.ReadField<SimId>(0);
            var words = chunk.Words(1, _bits.Own);
            var template = chunk.IsSet(2) ? chunk.SharedWords(2, _bits.Template) : default;
            var passed = chunk.IsSet(3) ? chunk.SharedWords(3, _passed) : default;
            for (var i = 0; i < ids.Length; i++)
            {
                var row = Row();
                words.Slice(i * _bits.Own.Words, _words).CopyTo(row);
                for (var w = 0; w < _words; w++)
                {
                    if (!template.IsEmpty)
                        row[w] |= template[w];
                    if (!passed.IsEmpty)
                        row[w] |= passed[w];
                }
                if ((_named & 63) != 0)
                    row[^1] &= (1UL << (_named & 63)) - 1; // the thresholds' hidden traits after the named ones
                var slot = slots.SlotOf(ids[i]);
                Grow(slot);
                _seenAt[slot] = _copy;
                var held = own.Current.AsSpan(slot * _words, _words);
                if (own.Has[slot] && held.SequenceEqual(row))
                    continue;
                own.Has[slot] = true;
                row.CopyTo(held);
                own.Changed[own.Changes++] = slot;
            }
        }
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
    public override ChannelColumns NewColumns() => new TraitColumns(_words);

    /// <inheritdoc/>
    public override void CopyValues(ChannelColumns into, int count) => ((TraitColumns)into).CopyValues(_own, count);

    /// <inheritdoc/>
    public override void Free()
    {
        _query?.Dispose();
        _query = null;
    }

    private Span<ulong> Row()
    {
        if (_row.Length < _words)
            _row = new ulong[_words];
        return _row.AsSpan(0, _words);
    }

    // As a channel's writer's columns: doubled when a slot is past them.
    private void Grow(int slot)
    {
        if (slot < _own.Has.Length)
            return;
        var length = Math.Max(slot + 1, Math.Max(16, _own.Has.Length * 2));
        Array.Resize(ref _own.Current, length * _words);
        Array.Resize(ref _own.Has, length);
        Array.Resize(ref _seenAt, length);
        Array.Resize(ref _own.Changed, length);
    }
}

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
/// Decision 512. Copying allocates nothing, but for its columns growing past the most units seen so far.
/// </remarks>
public sealed class SnapshotTraits : Channel
{
    private readonly Query _query;
    private readonly TraitBits _bits;
    private readonly WordsComponent _passed;
    private readonly Dictionary<string, int> _byKey; // looked up only
    private readonly int _named;
    private readonly int _words; // a unit's named traits, its own words in _current
    private ulong[] _current = [];
    private bool[] _has = [];
    private int[] _seenAt = [];
    private int _copy;
    private int[] _changed = [];
    private int _changes;
    private ulong[] _row = [];

    /// <summary>The traits of <paramref name="sim"/>'s units: those holding the trait words, every unit of the data.</summary>
    internal SnapshotTraits(Sim sim)
    {
        var content = sim.Content;
        _bits = content.Bits;
        _passed = content.Companions.Passed;
        _named = _bits.NamedCount;
        _words = TraitBits.WordsFor(_named);
        _byKey = [];
        var traits = content.Data.Ids<TraitEntry>();
        for (var t = 0; t < traits.Length; t++)
            _byKey.Add(content.Data.Key(traits[t]), t);
        _query = sim
            .World.Query()
            .With<SimId>(Access.Read)
            .With(_bits.Own, Access.Read, Source.Self) // 1: its own
            .Optional(_bits.Template, Access.Read) // 2: its prefab's
            .Optional(_passed, content.Companions.Type) // 3: its type's, up its pair
            .Build();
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
    public bool Has(int slot, int trait) =>
        (uint)slot < (uint)_has.Length
        && _has[slot]
        && (uint)trait < (uint)_named
        && TraitBits.Test(_current.AsSpan(slot * _words, _words), trait);

    /// <summary>
    /// The slots of the units whose traits differ from the snapshot before, each once, a unit first seen and a unit
    /// removed among them; empty after a frame that ran no tick.
    /// </summary>
    public ReadOnlySpan<int> Changed => _changed.AsSpan(0, _changes);

    /// <inheritdoc/>
    internal override void TakePrevious(SnapshotSlots slots) { } // a unit's traits now only: no interpolation

    /// <inheritdoc/>
    internal override void Copy(SnapshotSlots slots, bool previousTaken)
    {
        _changes = 0;
        _copy++;
        foreach (var chunk in _query)
        {
            var ids = chunk.ReadField<SimId>(0);
            var own = chunk.Words(1, _bits.Own);
            var template = chunk.IsSet(2) ? chunk.SharedWords(2, _bits.Template) : default;
            var passed = chunk.IsSet(3) ? chunk.SharedWords(3, _passed) : default;
            for (var i = 0; i < ids.Length; i++)
            {
                var row = Row();
                own.Slice(i * _bits.Own.Words, _words).CopyTo(row);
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
                var held = _current.AsSpan(slot * _words, _words);
                if (_has[slot] && held.SequenceEqual(row))
                    continue;
                _has[slot] = true;
                row.CopyTo(held);
                _changed[_changes++] = slot;
            }
        }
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

    private Span<ulong> Row()
    {
        if (_row.Length < _words)
            _row = new ulong[_words];
        return _row.AsSpan(0, _words);
    }

    // As Channel<T>'s columns: doubled when a slot is past them.
    private void Grow(int slot)
    {
        if (slot < _has.Length)
            return;
        var length = Math.Max(slot + 1, Math.Max(16, _has.Length * 2));
        Array.Resize(ref _current, length * _words);
        Array.Resize(ref _has, length);
        Array.Resize(ref _seenAt, length);
        Array.Resize(ref _changed, length);
    }
}

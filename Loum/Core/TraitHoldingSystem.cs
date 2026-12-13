using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// Keeps decision 511's derived state in step with the bits, the one truth for held: a unit's <see cref="TraitBits.Granted"/>
/// from the components it holds that grant a trait, computed again at SpawnSystem's slot for each unit a request touched,
/// its own bits then made whole as the effects pass makes them and the unit marked; and the tag of each named trait
/// stored as a table, held while the trait's bit is, its own or its prefab's. A load and a hot reload set the tags again
/// from the bits under the data's storage then (<see cref="TagAll"/>), a tag being derived, never saved. As a system,
/// right after the stats' first pass, it marks the units the slot granted to: the while system and the stats' second
/// pass then sum their modifiers, as they do an effect's, a mark set before that first pass being cleared by it.
/// </summary>
internal sealed class TraitHoldingSystem : ISystem
{
    private readonly World _world;
    private readonly TraitBits _bits;
    private readonly SimContent.HeldData _data;
    private readonly WhileSystem _whiles;
    private readonly StatMarks _marks;

    // S1: scratch, a unit at a time on the sim's thread.
    [NotSimState("scratch")]
    private readonly ulong[] _granted;

    [NotSimState("scratch")]
    private readonly ulong[] _was;

    [NotSimState("scratch")]
    private readonly ulong[] _own;

    [NotSimState("scratch")]
    private readonly ulong[] _whole;

    [NotSimState("scratch")]
    private readonly ulong[] _holds;

    [NotSimState("scratch")]
    private readonly ulong[] _effects;

    [NotSimState("scratch")]
    private readonly ulong[] _tags;

    [NotSimState("scratch: the units granted to at this tick's slot, marked in this tick's pass, none between ticks")]
    private readonly List<Entity> _granting = [];

    public TraitHoldingSystem(
        World world,
        TraitBits bits,
        SimContent.HeldData data,
        WhileSystem whiles,
        StatMarks marks
    )
    {
        _world = world;
        _bits = bits;
        _data = data;
        _whiles = whiles;
        _marks = marks;
        var own = bits.Own.Words;
        _granted = new ulong[bits.Granted?.Words ?? 0];
        _was = new ulong[_granted.Length];
        _own = new ulong[own];
        _whole = new ulong[own];
        _holds = new ulong[bits.Holds.Words];
        _effects = new ulong[bits.Effects.Words];
        _tags = new ulong[world.TagWords?.Words ?? 0];
    }

    /// <summary>
    /// The unit's grants computed again from the components it holds now (decision 511), after the slot's changes: when
    /// they changed, its <see cref="TraitBits.Granted"/> written, its own bits made whole, its tags set as its bits say and
    /// the unit marked for the while system and the stats' second pass. Nothing for an entity holding no trait.
    /// </summary>
    public void Grant(Entity unit)
    {
        if (_bits.Granted is not { } granted || !_world.TryGetWords(unit, granted, _was))
            return; // else what it was granted, read with the check: one native call
        _granted.AsSpan().Clear();
        if (_data.Grants.Length > 0)
        {
            if (_tags.Length > 0 && _world.TagWords is { } tags && !_world.TryGetWords(unit, tags, _tags))
                _tags.AsSpan().Clear();
            foreach (var (granter, tagBit, trait, _) in _data.Grants)
            {
                var holds = tagBit >= 0 ? TraitBits.Test(_tags, tagBit) : _world.HasId(unit, granter);
                if (holds)
                    TraitBits.Set(_granted, trait);
            }
        }
        if (_granted.AsSpan().SequenceEqual(_was))
            return; // nothing it holds grants otherwise: most changes
        _world.SetWords(unit, granted, _granted);
        _world.GetWords(unit, _bits.Own, _own);
        _world.GetWords(unit, _bits.Holds, _holds);
        _world.GetWords(unit, _bits.Effects, _effects);
        _whiles.Whole(_own, _holds, _effects, _granted, _whole);
        if (!_whole.AsSpan().SequenceEqual(_own))
        {
            _world.SetWords(unit, _bits.Own, _whole);
            Tag(unit, _whole);
        }
        _granting.Add(unit); // marked after the stats' first pass, which would clear a mark set now
    }

    /// <summary>Marks each unit the slot granted to, still alive, for the while system and the stats' second pass.</summary>
    public void Run(in Tick tick)
    {
        foreach (var unit in _granting)
        {
            if (_world.IsAlive(unit))
                Mark(unit);
        }
        _granting.Clear();
    }

    /// <summary>
    /// Every unit's grants computed from what it holds, as <see cref="Grant"/> does one: a sim's start, whose units come
    /// from the data's start and not the slot. Then every unit's tags as its bits say.
    /// </summary>
    public void GrantAll()
    {
        if (_bits.Granted is { } granted && _data.Grants.Length > 0)
        {
            foreach (var unit in Units(granted))
                Grant(unit);
        }
    }

    /// <summary>
    /// Every unit's table traits' tags set from its bits (decision 511): after a load or a hot reload, the tags derived and
    /// never saved, under the data's storage now; a unit's template's tags are its prefab's already.
    /// </summary>
    public void TagAll()
    {
        if (_data.Tables.Length == 0)
            return;
        foreach (var unit in Units(_bits.Own))
        {
            _world.GetWords(unit, _bits.Own, _own);
            Tag(unit, _own);
        }
    }

    // The living units holding `words`, listed before any is changed: a tag added or removed moves its table.
    private List<Entity> Units(WordsComponent words)
    {
        var units = new List<Entity>();
        using var query = _world.Query().With(words, Access.Read, Source.Self).BuildTransient();
        foreach (var chunk in query)
            units.AddRange(chunk.Entities);
        return units;
    }

    // The unit's table traits' tags as its own bits `own` and its prefab's tags say: held while either holds the trait.
    private void Tag(Entity unit, ReadOnlySpan<ulong> own)
    {
        if (_data.Tables.Length == 0)
            return;
        var prefab = _world.TryLookup<OwnPrefab>(unit, out var of, out _) ? of.Prefab : Entity.None;
        var held = _data.PrefabHeld.GetValueOrDefault(prefab);
        foreach (var (bit, tag) in _data.Tables)
        {
            var want = TraitBits.Test(own, bit) || (held is not null && TraitBits.Test(held, bit));
            if (want == _world.HasId(unit, tag))
                continue;
            if (want)
                _world.AddId(unit, tag);
            else
                _world.RemoveId(unit, tag);
        }
    }

    // Marks a unit for the while system and the stats' second pass (decision 181), as the effects pass does; one with no
    // stat holds no mark, so the service visits every unit this tick instead.
    private void Mark(Entity unit)
    {
        if (!_world.Has<StatsDirty>(unit))
        {
            _whiles.VisitEvery();
            return;
        }
        if (_world.Get<StatsDirty>(unit).Value)
            return;
        _world.Set(unit, new StatsDirty { Value = true });
        _marks.Count++;
    }
}

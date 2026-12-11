using System.Numerics;
using System.Runtime.InteropServices;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The <c>while</c> service (decision 198): evaluates the written <c>while</c>s whose inputs
/// flipped (decisions 200 and 216), then sets each marked unit's own modifier sums from the traits
/// it holds in play (decisions 172, 175, 181 and 219). Run after the threshold pass, which marks
/// every unit it moves and flips its zones' trait bits, and before the stats system's second pass,
/// which computes the sums (decision 173).
/// <para>
/// The evaluation makes each visited unit's bits whole from their sources when a zone includes
/// another trait, compares them with those it last saw (decision 216) and evaluates again the
/// <c>while</c>s the dependency index lists for the bits that differ, a spawned unit's every one;
/// a <c>while</c> starting or stopping to hold rewrites the unit's bits whole from their sources
/// (its zones with what they include, the grants of its <c>while</c>s holding) and marks it. It
/// visits the marked units, every unit on a tick something spawned; then again the units whose
/// grants flipped, until nothing flips, so a chain settles within the tick (decision 223).
/// A condition at a template's scope reads that template's view (decisions 238 and 247), refreshed
/// on the sim's thread before the evaluation and read up the scope's relationship (decision 255),
/// a named scope's from the sim's array (decision 267);
/// a chunk reaching a template whose view flipped is visited for the <c>while</c>s reading the
/// flipped bits there (decision 246). The threshold pass has settled the averages first, so a
/// template's flip reaches its units within the tick (decision 237).
/// </para>
/// <para>
/// A unit's sums on a stat are its traits' (decision 219): each trait it holds in play gives its
/// own modifiers once, whatever its sources, but for those its template has (counted on the
/// prefab, decision 153); plus what each holding <c>while</c>'s grant blocks write themselves.
/// Recomputed whole, so nothing adds up wrong whatever was missed. One pass over the units' chunks
/// per stat a trait or a grant block changes, a chunk with no mark skipped by one scan; nothing on
/// a quiet tick. Split over the workers (decision 182): each stat's sums are its own columns, each
/// unit's bits its own.
/// </para>
/// <para>
/// A linked stat (decision 305) starts when its trait is gained: on each marked unit whose trait's
/// bit is on and whose <see cref="TraitBits.Started"/> bit for it is off, its value is written from
/// its start, its remainder cleared and its period set to 0, so the stats system's second pass
/// computes it whole (decision 279); its bit cleared when the trait goes. A unit whose template
/// holds the trait from its data holds the stat as any other.
/// </para>
/// </summary>
internal sealed class WhileService : ISystem, IPartJob
{
    private readonly World _world;
    private readonly TraitBits _bits;

    [NotSimState("fixed at setup")]
    private readonly Query[] _stats; // one per stat: its own sums, the mark, the unit's bits, its template's
    private readonly int _grantedSums; // the sums queries' term reading what components grant (decision 511), -1 for none
    private readonly StatMarks _marks;

    [NotSimState("fixed at setup")]
    private readonly StatMods[][] _traits; // by stat and trait bit: each trait's own modifiers on it

    [NotSimState("fixed at setup")]
    private readonly ulong[][] _touching; // by stat, Own.Words each: the traits whose modifiers change it

    [NotSimState("fixed at setup")]
    private readonly ulong[][] _stacking; // by stat, Own.Words each: those of them an effect can stack (decision 351)

    [NotSimState("fixed at setup")]
    private readonly Entity[] _statKeys; // by stat: its key entity, its own sums' pair target
    private readonly StackCounts? _stacks; // decision 351: null when no effect adds a trait

    // S1: by worker, the marked units whose stacks the sim's thread adds after the barrier (decision
    // 182), each with the stat and its sum without them; empty between ticks, grown once.
    [NotSimState("scratch: empty between ticks")]
    private readonly List<(Entity Unit, int Stat, StatMods Sum, int Type)>[] _stacked;

    [NotSimState("scratch")]
    private readonly ulong[][] _stackedWords; // by worker: each unit of _stacked's, in its order, its own bits, its template's and those made whole without effects

    [NotSimState("fixed at setup")]
    private readonly StatMods[][] _written; // by stat and written `while`: its grant blocks' own modifiers on it

    [NotSimState("fixed at setup")]
    private readonly ulong[][] _writing; // by stat, Holds.Words each: the written `while`s whose blocks change it
    private readonly Evaluation _evaluation;
    private readonly Workers _workers;
    private readonly TemplateViews? _views; // the evaluation's: null in a bare world, or when no condition reads a scope
    private readonly TemplateViews? _refresh; // every companion's View kept for any reader (decision 267): null in a bare world
    private readonly TypeWhiles? _types; // decisions 287 and 331 to 333: null when no type has a `shared` block
    private readonly WordsComponent? _passed; // a companion's Passed, read up a unit's type

    [NotSimState("fixed at setup")]
    private readonly int[] _ownableSlot; // by stat: its slot in Passed among those a type may own, -1 for none
    private readonly Starts? _starts; // decision 305: null with no linked stat
    private readonly ChunkSet _set = new();

    // S1: masks per worker, reused by every pass; no sim state.
    [NotSimState("scratch")]
    private readonly ulong[][] _masks;

    [NotSimState("scratch")]
    private readonly ulong[][] _alone; // the traits of a stat its type passes as stacks only (decision 353)
    private readonly SimStateCell _state; // decision 386: the last evaluation's World.Spawned, a full visit asked for, whether the views and types have settled

    /// <summary>Builds the evaluation and a sums query per stat a trait held in play or a grant block changes.</summary>
    /// <param name="world">The world the bits are registered in.</param>
    /// <param name="gauges">The gauges: their zones' traits and what they include.</param>
    /// <param name="whiles">Every <c>while</c>, the written ones evaluated here.</param>
    /// <param name="traits">Each named trait's own modifiers summed per stat, by trait bit.</param>
    /// <param name="marks">The units marked this tick, counted (decision 181).</param>
    /// <param name="workers">The pool the passes split over.</param>
    /// <param name="bits">The components holding the traits and <c>while</c>s as bits.</param>
    /// <param name="views">Every companion's view, refreshed each tick for any reader (decision 267), and what conditions read at a template's scope; null in a bare world.</param>
    /// <param name="linked">The linked stats (decision 305) and each one's start by prefab; null with none.</param>
    /// <param name="types">The types' side: its <c>while</c>s, its companions, the stats what passes down changes and those a type may own; null with none.</param>
    /// <param name="effects">
    /// Decision 348: each named trait with what it includes, <see cref="TraitBits.Own"/>'s words
    /// each, what a unit holds of an effect's trait; the traits effects can give a unit, the same
    /// words; and the units' stacks (decision 351), null when no effect adds a trait. Null with
    /// none: an effect's trait then holds itself alone.
    /// </param>
    /// <param name="state">The sim's state (decision 386); null in a bare world, which gets one of its own.</param>
    public WhileService(
        World world,
        IReadOnlyList<SimContent.GaugeInfo> gauges,
        WhileRegistry whiles,
        IReadOnlyList<(Entity Stat, StatMods Mods)[]> traits,
        StatMarks marks,
        Workers workers,
        TraitBits bits,
        TemplateViews? views = null,
        (
            IReadOnlyList<SimContent.LinkedStat> Stats,
            IReadOnlyDictionary<(Entity Prefab, Entity Stat), int> Starts
        )? linked = null,
        (TypeWhiles Side, Companions Companions, IReadOnlyList<Entity> Stats, IReadOnlyList<Entity> Ownable)? types =
            null,
        (ulong[] Reach, ulong[] Given, StackCounts? Stacks)? effects = null,
        SimStateCell? state = null
    )
    {
        _state = state ?? new SimStateCell(world);
        _refresh = views;
        _views = views is { Count: > 0 } ? views : null;
        _types = types?.Side;
        _passed = types?.Companions.Passed;
        ArgumentOutOfRangeException.ThrowIfNotEqual(traits.Count, bits.TraitCount);
        _world = world;
        _bits = bits;
        _marks = marks;
        _workers = workers;
        var written = whiles.Written;
        // The traits a unit can hold in play (decision 209): its zones', with what they include, and
        // its grants'; every stat one of them or a grant block changes, in the order first met.
        var held = new ulong[bits.Own.Words];
        foreach (var gauge in gauges)
        {
            for (var zone = 0; zone < gauge.ZoneTraits.Length; zone++)
                Or(held, Reach(gauge, zone, bits.Own.Words));
        }
        foreach (var info in written)
            Or(held, info.Granted);
        if (effects is { } given)
            Or(held, given.Given); // decisions 348 and 511: what effects and components give it, with what that includes
        var stats = new List<Entity>();
        for (var t = TraitBits.Next(held, 0); t >= 0; t = TraitBits.Next(held, t + 1))
            Collect(stats, traits[t]);
        foreach (var info in written)
            Collect(stats, info.Grants);
        // Decision 332: what a type passes down changes its units' stats in play too.
        foreach (var stat in types?.Stats ?? [])
        {
            if (!stats.Contains(stat))
                stats.Add(stat);
        }
        // Decision 305: a linked stat starting is computed whole by the second pass too.
        List<Entity> computed = [.. stats];
        foreach (var l in linked?.Stats ?? [])
        {
            if (!computed.Contains(l.Stat))
                computed.Add(l.Stat);
        }
        Stats = computed;
        if (bits.LinkedCount != (linked?.Stats.Count ?? 0))
        {
            throw new ArgumentException(
                $"The bits hold {bits.LinkedCount} linked stat(s), {linked?.Stats.Count ?? 0} given: give the linked stats the bits were registered for.",
                nameof(linked)
            );
        }
        if (linked is { Stats.Count: > 0 } starting && bits.Started is { } started)
            _starts = new Starts(world, bits, started, starting.Stats, starting.Starts);

        _traits = new StatMods[stats.Count][];
        _touching = new ulong[stats.Count][];
        _stacking = new ulong[stats.Count][];
        _statKeys = [.. stats];
        _stacks = effects?.Stacks;
        _written = new StatMods[stats.Count][];
        _writing = new ulong[stats.Count][];
        for (var s = 0; s < stats.Count; s++)
        {
            _traits[s] = new StatMods[bits.TraitCount];
            _touching[s] = new ulong[bits.Own.Words];
            for (var t = TraitBits.Next(held, 0); t >= 0; t = TraitBits.Next(held, t + 1))
            {
                foreach (var (stat, mods) in traits[t])
                {
                    if (stat != stats[s])
                        continue;
                    _traits[s][t] = mods;
                    TraitBits.Set(_touching[s], t);
                }
            }
            _written[s] = new StatMods[written.Count];
            _writing[s] = new ulong[bits.Holds.Words];
            for (var w = 0; w < written.Count; w++)
            {
                foreach (var (stat, mods) in written[w].Grants)
                {
                    if (stat != stats[s])
                        continue;
                    _written[s][w] = mods;
                    TraitBits.Set(_writing[s], w);
                }
            }
        }
        IReadOnlyList<Entity> ownable = types?.Ownable ?? [];
        _ownableSlot = new int[stats.Count];
        for (var s = 0; s < stats.Count; s++)
        {
            _ownableSlot[s] = -1;
            for (var j = 0; j < ownable.Count && _ownableSlot[s] < 0; j++)
            {
                if (ownable[j] == stats[s])
                    _ownableSlot[s] = j;
            }
        }
        _stats = new Query[stats.Count]; // none when nothing held in play changes a stat: nothing to sum, ever
        _grantedSums = -1;
        for (var s = 0; s < stats.Count; s++)
        {
            var query = world
                .Query()
                .With<OwnMods>(stats[s], Access.Write) // 0: on every unit with the stat
                .With<StatsDirty>(Access.Read) // 1
                .With(bits.Own, Access.Read) // 2: on every unit of the data
                .With(bits.Holds, Access.Read) // 3
                .With(bits.Template, Access.Read) // 4: on the prefab
                .Optional(bits.Effects, Access.Read); // 5: what effects gave it, whose stacks count (decision 351)
            if (types is { } typed)
            {
                query.Optional(typed.Companions.Passed, typed.Companions.Type); // 6: what its type passes down (decision 333)
                query.Optional<OwnPrefab>(Access.Read); // 7: on the prefab, which type that is
            }
            if (bits.Granted is { } granted) // what holds a stacked trait beside effects: what components grant (decision 511)
            {
                query.Optional(granted, Access.Read);
                _grantedSums = types is null ? 6 : 8;
            }
            _stats[s] = query.Build();
            _stacking[s] = new ulong[bits.Own.Words];
            for (var w = 0; w < bits.Own.Words && _stacks is { } counts; w++)
                _stacking[s][w] = _touching[s][w] & (w < counts.Stackable.Length ? counts.Stackable[w] : 0);
        }
        _stacked = new List<(Entity, int, StatMods, int)>[workers.Count];
        _stackedWords = new ulong[workers.Count][];
        for (var w = 0; w < workers.Count; w++)
        {
            _stacked[w] = [];
            _stackedWords[w] = [];
        }
        _masks = new ulong[workers.Count][];
        _alone = new ulong[workers.Count][];
        for (var w = 0; w < workers.Count; w++)
        {
            _masks[w] = new ulong[bits.Own.Words];
            _alone[w] = new ulong[bits.Own.Words];
        }
        _evaluation = new Evaluation(
            world,
            bits,
            written,
            gauges,
            workers.Count,
            _views,
            types is { } side ? (side.Companions.Passed, side.Companions.Type, held) : null,
            effects?.Reach
        );
    }

    // A zone's trait's bit with what it includes; a bare world's gauge gives the trait alone.
    private static ulong[] Reach(SimContent.GaugeInfo gauge, int zone, int words)
    {
        if (zone < gauge.ZoneMasks.Length)
            return gauge.ZoneMasks[zone];
        var reach = new ulong[words];
        TraitBits.Set(reach, gauge.ZoneTraits[zone]);
        return reach;
    }

    private static void Or(Span<ulong> into, ReadOnlySpan<ulong> bits)
    {
        for (var w = 0; w < into.Length && w < bits.Length; w++)
            into[w] |= bits[w];
    }

    private static void Collect(List<Entity> stats, (Entity Stat, StatMods Mods)[] grants)
    {
        foreach (var (stat, _) in grants)
        {
            if (!stats.Contains(stat))
                stats.Add(stat);
        }
    }

    /// <summary>
    /// Every stat a trait held in play or a grant block changes, in the order first met, then each
    /// linked stat (decision 305): the only stats a unit's zones and <c>while</c>s can change or
    /// start, so the only ones the stats system's second pass computes (decision 173).
    /// </summary>
    public IReadOnlyList<Entity> Stats { get; }

    /// <summary>
    /// A unit's traits made whole from their sources (decision 175's rule), as its next visit here
    /// makes them: each zone's trait in <paramref name="traits"/> with what the zone includes, then
    /// what each <c>while</c> in <paramref name="holds"/> grants, then each trait in
    /// <paramref name="effects"/> and in <paramref name="granted"/> with what it includes (decisions 348 and 511). For
    /// the effects pass, which runs before this service writes a zone's includes (decisions 252 and 339), and the
    /// Spawning slot.
    /// </summary>
    /// <param name="traits">The unit's own bits, <see cref="TraitBits.Own"/>'s words.</param>
    /// <param name="holds">Its <c>while</c>s holding, <see cref="TraitBits.Holds"/>'s words.</param>
    /// <param name="effects">The traits effects gave it, <see cref="TraitBits.Effects"/>' words.</param>
    /// <param name="granted">The traits its components grant it, <see cref="TraitBits.Granted"/>'s words; empty for none.</param>
    /// <param name="into">Its bits made whole, as many words as <paramref name="traits"/>.</param>
    internal void Whole(
        ReadOnlySpan<ulong> traits,
        ReadOnlySpan<ulong> holds,
        ReadOnlySpan<ulong> effects,
        ReadOnlySpan<ulong> granted,
        Span<ulong> into
    ) => _evaluation.Whole(traits, holds, effects, granted, into);

    /// <summary>
    /// Has this tick's evaluation visit every unit: an effect changed the bits of a unit holding no
    /// stat, so no mark finds it (decision 348). Cleared by <see cref="Run"/>.
    /// </summary>
    internal void VisitEvery()
    {
        var state = _state.Read();
        state.VisitEvery = true;
        _state.Write(state);
    }

    /// <summary>
    /// A rebuild's part (decision 382): each marked unit's own sums from the bits and stacks it holds,
    /// the pass <see cref="Run"/> ends with. Nothing is evaluated: what an evaluation decides (a
    /// unit's traits, its <c>while</c>s holding, what it last saw) is saved. A sim that never ran a
    /// tick composes again what its types pass down, which the sums read.
    /// </summary>
    internal void Rebuild()
    {
        if (!_state.Read().TypesSettled)
            _types?.Pass(_world, first: true);
        _workers.Run(_stats, _set, this);
        AddStacks();
    }

    /// <summary>
    /// The sums the types pass down from load, before the first tick: a unit is placed, and hears
    /// its zone's hooks (decision 339), by its value with them, the first stats pass running before
    /// this service's <see cref="Run"/>.
    /// </summary>
    internal void PassFromLoad() => _types?.PassFromLoad(_world);

    /// <summary>
    /// What the views and the types keep of their last composition, given back from the columns a load wrote
    /// (decision 386), so the first tick after it is the one an uninterrupted run would have had.
    /// </summary>
    internal void RestoreKept()
    {
        _refresh?.Restore(_world);
        _types?.Restore(_world);
    }

    public void Run(in Tick tick)
    {
        // Decision 386: what this service remembers from the tick before, read once here for the
        // views and the types too; written back only when it changes, which most ticks it doesn't.
        var state = _state.Read();
        var spawned = _world.Spawned != state.WhilesSeen;
        _refresh?.Refresh(_world, first: !state.ViewsSettled); // decision 246: the templates' views, and what flipped since the units last read them
        if (_types is not null && _refresh is not null)
        {
            // Decisions 287 and 223: the types' `while`s against the views, again on what they
            // grant, until nothing flips; then what passes down to the units.
            for (var round = 0; _types.Evaluate(_world, _refresh); round++)
            {
                if (round == Authoring.GameData.MaxChain)
                {
                    throw new InvalidOperationException(
                        $"A chain of the types' `while`s still flips after {round + 1} passes: the loader allows {Authoring.GameData.MaxChain} steps (decision 223)."
                    );
                }
                _refresh.Refresh(_world, first: !state.ViewsSettled);
            }
            _types.Pass(_world, first: !state.TypesSettled);
            _marks.Whole |= _types.SumsChanged; // decision 332: its units' stats computed again whole
        }
        var evaluated =
            _evaluation.Needed
            && (spawned || state.VisitEvery || _marks.Count > 0 || _views is { Any: true } || _types is { Any: true });
        if (evaluated)
        {
            // Decision 223: again on the units whose grants flipped a trait some `while` reads, until
            // nothing does; the loader bounds a chain to MaxChain `while`s, each a pass, and the last
            // pass flips nothing a `while` reads: at most MaxChain + 1 passes a tick.
            _evaluation.Every = spawned || state.VisitEvery;
            for (var round = 0; ; round++)
            {
                _workers.Run(_evaluation.Query, 0, _set, _evaluation);
                _marks.Count += _evaluation.Collect();
                if (!_evaluation.Flipped)
                    break;
                if (round == Authoring.GameData.MaxChain)
                {
                    throw new InvalidOperationException(
                        $"A chain of `while`s still flips after {round + 1} passes: the loader allows {Authoring.GameData.MaxChain} steps (decision 223)."
                    );
                }
                _evaluation.Every = _evaluation.Unmarked; // a unit with no mark flipped: no mark to find it by
                _evaluation.Scoped = false; // a template's flip: read in the first pass, nothing a unit flips changes it
            }
            _evaluation.Scoped = true;
        }
        _refresh?.Settled(_world);
        _types?.Settled(_world, first: !state.TypesSettled);
        Remember(state, evaluated && spawned);
        if (_marks.Count == 0)
            return; // no unit changed zone, no `while` flipped: most ticks
        if (_starts is not null)
        {
            // Decision 305, before the second pass computes them; one linked stat a dispatch, so a
            // unit's Started words are written by one worker at a time (decision 186).
            for (var l = 0; l < _starts.Queries.Length; l++)
                _workers.Run(_starts.Queries[l], l, _set, _starts);
        }
        _workers.Run(_stats, _set, this); // every stat in one dispatch (decision 189)
        AddStacks();
    }

    // Decision 386: what this tick changed of what the service remembers: nothing, most ticks. A tick
    // with no evaluation leaves its spawns for the next; the views and the types settled once settle for good.
    private void Remember(in SimState before, bool saw)
    {
        var views = _refresh is not null;
        var types = _types is not null;
        if (!saw && !before.VisitEvery && (before.ViewsSettled || !views) && (before.TypesSettled || !types))
            return;
        var state = before;
        if (saw)
            state.WhilesSeen = _world.Spawned;
        state.VisitEvery = false;
        state.ViewsSettled |= views;
        state.TypesSettled |= types;
        _state.Write(state);
    }

    // Decisions 351 and 353, on the sim's thread after the barrier (decision 182): each unit the
    // workers set aside gets each trait of the stat it holds that can stack counted whole, its type's
    // stacks with its own, at most its cap, less what its template, its type and its own sums
    // counted of it already; its own sums written again. What its row and its part say the worker
    // kept, so only its stacks are read here, a native call each: this runs for every unit set aside.
    private void AddStacks()
    {
        if (_stacks is not { } counts)
            return;
        int own = _bits.Own.Words,
            templated = _bits.Template.Words;
        for (var worker = 0; worker < _stacked.Length; worker++)
        {
            var list = _stacked[worker];
            ReadOnlySpan<ulong> kept = _stackedWords[worker];
            foreach (var (unit, stat, without, type) in list)
            {
                var sum = without;
                var changed = false;
                var traits = kept[..own];
                var templates = kept.Slice(own, templated);
                var held = kept.Slice(own + templated, own); // what holds it but effects
                kept = kept[((2 * own) + templated)..];
                var slice = _ownableSlot[stat] + 1;
                var stacking = _stacking[stat];
                for (var w = 0; w < own; w++)
                {
                    for (var bits = traits[w] & stacking[w]; bits != 0; bits &= bits - 1)
                    {
                        var trait = (w << 6) + BitOperations.TrailingZeroCount(bits);
                        var passing = _types?.PassingOf(type, trait, slice) ?? default;
                        var template = TraitBits.Test(templates, trait);
                        var counted = (template ? 1 : 0) + passing.Times + (template || passing.Counted ? 0 : 1);
                        var whole = counts.Times(
                            trait,
                            template || passing.Counted || TraitBits.Test(held, trait),
                            passing.Stacks + counts.Of(unit, trait)
                        );
                        if (whole != counted)
                        {
                            sum += _traits[stat][trait].Times(whole - counted);
                            changed = true;
                        }
                    }
                }
                if (changed) // else the worker's write stands: most units, a stack or none
                    _world.Set(unit, _statKeys[stat], Own(sum));
            }
            list.Clear();
        }
    }

    void IPartJob.Run(Query.Chunk part, int tag, int worker)
    {
        var marks = part.Field<StatsDirty>(1);
        if (MemoryMarshal.AsBytes(marks).IndexOfAnyExcept((byte)0) < 0)
            return; // no unit marked here: most parts, one scan
        var own = part.Field<OwnMods>(0);
        int words = _bits.Own.Words,
            slots = _bits.Holds.Words;
        var traits = part.Words(2, _bits.Own);
        var holds = part.Words(3, _bits.Holds);
        // The traits that change this stat, less those the template counts and those its type
        // passes down (decision 333): once a part, each trait once. Decision 332: on a stat a type
        // may own, only what reaches the units below its owner; decision 353: not what it passes as
        // stacks only, whose once a unit holding it otherwise counts.
        var template = part.SharedWords(4, _bits.Template);
        ReadOnlySpan<ulong> passed = default,
            alone = default;
        if (_passed is { } p && part.IsSet(6))
        {
            var at = Companions.PassedAt(_ownableSlot[tag] + 1, words);
            passed = part.SharedWords(6, p).Slice(at, words);
            alone = part.SharedWords(6, p).Slice(at + words, words);
        }
        var mask = _masks[worker].AsSpan();
        var touching = _touching[tag];
        for (var w = 0; w < words; w++)
            mask[w] = touching[w] & ~template[w] & ~(w < passed.Length ? passed[w] : 0);
        var mods = _traits[tag];
        var written = _written[tag];
        var writing = _writing[tag];
        // Decisions 351 and 353: a unit an effect stacked a trait of this stat on, or holding one its
        // type passes as stacks only, is finished on the sim's thread.
        var stacking = _stacking[tag];
        var effects =
            part.IsSet(5) && stacking.AsSpan().IndexOfAnyExcept(0UL) >= 0 ? part.Words(5, _bits.Effects) : default;
        var granted =
            _grantedSums >= 0 && part.IsSet(_grantedSums) && stacking.AsSpan().IndexOfAnyExcept(0UL) >= 0
                ? part.Words(_grantedSums, _bits.Granted!.Value) // !: a term with it
                : default;
        var lone = _alone[worker].AsSpan();
        var anyAlone = false;
        for (var w = 0; w < words; w++)
        {
            lone[w] = (w < alone.Length ? alone[w] : 0) & stacking[w];
            anyAlone |= lone[w] != 0;
        }
        const int Unknown = -2;
        var type = Unknown; // the part's, one prefab's: looked up by the first unit set aside
        for (var i = 0; i < own.Length; i++)
        {
            if (!marks[i].Value)
                continue;
            var sum = default(StatMods);
            for (var w = 0; w < words; w++)
            {
                for (var bits = traits[(i * words) + w] & mask[w]; bits != 0; bits &= bits - 1)
                    sum += mods[(w << 6) + BitOperations.TrailingZeroCount(bits)];
            }
            for (var w = 0; w < slots; w++)
            {
                for (var bits = holds[(i * slots) + w] & writing[w]; bits != 0; bits &= bits - 1)
                    sum += written[(w << 6) + BitOperations.TrailingZeroCount(bits)];
            }
            own[i] = Own(sum);
            if (
                (!effects.IsEmpty && Intersects(effects.Slice(i * words, words), stacking))
                || (anyAlone && Intersects(traits.Slice(i * words, words), lone))
            )
            {
                if (type == Unknown)
                    type = TypeOf(part);
                var size = (2 * words) + template.Length;
                var at = _stacked[worker].Count * size;
                if (_stackedWords[worker].Length < at + size)
                    Array.Resize(ref _stackedWords[worker], Math.Max(at + size, 2 * _stackedWords[worker].Length));
                var kept = _stackedWords[worker].AsSpan(at, size);
                var row = traits.Slice(i * words, words);
                row.CopyTo(kept);
                template.CopyTo(kept[words..]);
                _evaluation.Whole(
                    row,
                    holds.Slice(i * slots, slots),
                    [],
                    granted.IsEmpty ? default : granted.Slice(i * words, words), // decision 511: holding it but effects
                    kept[(words + template.Length)..]
                );
                _stacked[worker].Add((part.Entities[i], tag, sum, type));
            }
        }
    }

    // The place among the types of the one a part's units are of, what passes down to them; -1 for
    // none: no type side, or units spawned from no entry.
    private int TypeOf(Query.Chunk part) =>
        _types is { } types
        && part.IsSet(7)
        && _stacks?.CompanionOf(part.Shared<OwnPrefab>(7).Prefab) is { IsNone: false } companion
            ? types.PlaceOf(companion)
            : -1;

    private static bool Intersects(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b)
    {
        for (var w = 0; w < a.Length && w < b.Length; w++)
        {
            if ((a[w] & b[w]) != 0)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Starts each linked stat on the marked units that gained its trait, and forgets it on those
    /// that lost it (decisions 279 and 305): one query a linked stat, a part whose template holds
    /// the trait from its data skipped, a part with no mark skipped by one scan.
    /// </summary>
    private sealed class Starts : IPartJob
    {
        private readonly TraitBits _bits;
        private readonly WordsComponent _started;
        private readonly IReadOnlyList<SimContent.LinkedStat> _linked;
        private readonly IReadOnlyDictionary<(Entity Prefab, Entity Stat), int> _starts;

        public Starts(
            World world,
            TraitBits bits,
            WordsComponent started,
            IReadOnlyList<SimContent.LinkedStat> linked,
            IReadOnlyDictionary<(Entity Prefab, Entity Stat), int> starts
        )
        {
            _bits = bits;
            _started = started;
            _linked = linked;
            _starts = starts;
            Queries = new Query[linked.Count];
            for (var l = 0; l < linked.Count; l++)
            {
                var stat = linked[l].Stat;
                Queries[l] = world
                    .Query()
                    .With<StatValue>(stat, Access.ReadWrite) // 0
                    .With<StatAcc>(stat, Access.ReadWrite) // 1
                    .With<StatEvery>(stat, Access.ReadWrite) // 2
                    .With<StatsDirty>(Access.Read) // 3
                    .With(bits.Own, Access.Read) // 4
                    .With(started, Access.ReadWrite) // 5
                    .With(bits.Template, Access.Read) // 6: on the prefab
                    .With<OwnPrefab>(Access.Read) // 7: on the prefab, the start's
                    .Build();
            }
        }

        /// <summary>One query a linked stat, by its bit in <see cref="TraitBits.Started"/>.</summary>
        public Query[] Queries { get; }

        public void Run(Query.Chunk part, int tag, int worker)
        {
            var linked = _linked[tag];
            if (TraitBits.Test(part.SharedWords(6, _bits.Template), linked.Trait))
                return; // held from the data: started with the unit
            var marks = part.Field<StatsDirty>(3);
            if (MemoryMarshal.AsBytes(marks).IndexOfAnyExcept((byte)0) < 0)
                return; // no unit marked here: no gain, no loss
            var start = _starts[(part.Shared<OwnPrefab>(7).Prefab, linked.Stat)];
            var value = part.Ints<StatValue>(0);
            var acc = part.Ints<StatAcc>(1);
            var every = part.Ints<StatEvery>(2);
            var traits = part.Words(4, _bits.Own);
            var started = part.Words(5, _started);
            int words = _bits.Own.Words,
                slots = _started.Words;
            for (var i = 0; i < marks.Length; i++)
            {
                if (!marks[i].Value)
                    continue;
                var holds = TraitBits.Test(traits.Slice(i * words, words), linked.Trait);
                var row = started.Slice(i * slots, slots);
                if (holds == TraitBits.Test(row, linked.Slot))
                    continue;
                if (!holds)
                {
                    TraitBits.Clear(row, linked.Slot); // gone: asleep until the trait comes back
                    continue;
                }
                TraitBits.Set(row, linked.Slot);
                value[i] = start;
                acc[i] = 0;
                every[i] = 0; // "not computed yet": the second pass gives it its phase and limits (decision 146)
            }
        }
    }

    // The sums as the column keeps them, each within Limits.Bound (decision 151): a few grants' worth.
    private static OwnMods Own(in StatMods sum) =>
        new()
        {
            ValueFlat = Within(sum.ValueFlat),
            ValuePercent = Within(sum.ValuePercent),
            DecayFlat = Within(sum.DecayFlat),
            DecayPercent = Within(sum.DecayPercent),
            MinFlat = Within(sum.MinFlat),
            MinPercent = Within(sum.MinPercent),
            MaxFlat = Within(sum.MaxFlat),
            MaxPercent = Within(sum.MaxPercent),
        };

    private static int Within(long value) => (int)Math.Clamp(value, -Limits.Bound, Limits.Bound);

    /// <summary>
    /// The evaluation (decisions 200, 204 and 216): on each visited unit, the written
    /// <c>while</c>s whose inputs flipped since it last looked evaluated again; their holds bits,
    /// the unit's bits and its mark set from them. Split over the workers: a unit's bits are
    /// written by one worker, each worker counts its own marks and flips. At most 63 traits (Seen's
    /// evaluated bit in the same word) and 64 <c>while</c>s, the usual case, take a path on plain
    /// words.
    /// </summary>
    private sealed class Evaluation : IPartJob
    {
        private readonly TraitBits _bits;
        private readonly ConditionStep[]?[] _steps; // by slot; null: never holds (a threshold at another scope, decision 242)
        private readonly ulong[] _granted; // by slot, Own.Words each: the traits it grants the unit
        private readonly ulong[] _index; // by trait bit, Holds.Words each: the slots reading it (decision 200)
        private readonly ulong[] _every; // every slot: a spawned unit's first evaluation
        private readonly ulong[] _zones; // every zone's and threshold's trait: the bits the threshold pass sets
        private readonly ulong[] _reach; // by trait bit, Own.Words each: a zone's trait and what it includes
        private readonly ulong[] _named; // by trait an effect can give, Own.Words each: it and what it includes (decisions 253 and 348)
        private readonly ulong[] _traits; // every trait's bit: not Seen's last, which says it was evaluated
        private readonly ulong[] _read; // every trait some `while` reads: a flip of one is a chain's next step
        private readonly bool _includes; // a zone's trait includes another: a unit's bits made whole on each visit
        private readonly bool _word; // one word of traits, of Seen and of `while`s: the path on plain words
        private readonly TemplateViews? _views;
        private readonly ulong[] _scoped; // by view and bit, Holds.Words each: the slots reading it there (decision 246)

        // S1: per-worker counts and scratch, added up or reused after each pass; no sim state.
        private readonly long[] _marked;
        private readonly bool[] _flipped;
        private readonly bool[] _unmarked;
        private readonly ulong[][] _scratch;
        private readonly ulong[][] _chunkViews; // a chunk's views, read by its units' conditions
        private readonly ulong[][] _extra; // the slots a chunk's templates' flips select
        private readonly int[] _terms; // by view: the query's term reading it up its relationship, -1 for a named scope
        private readonly int _passedTerm; // the query's term reading what a unit's type passes down, -1 for none
        private readonly int _grantedTerm; // the query's term reading what components grant a unit (decision 511), -1 for none
        private readonly WordsComponent _passed;
        private readonly ulong[] _ownable = []; // the traits a unit can hold itself in play: its own sums skip those its type passes down

        public Evaluation(
            World world,
            TraitBits bits,
            IReadOnlyList<WhileRegistry.WhileInfo> written,
            IReadOnlyList<SimContent.GaugeInfo> gauges,
            int workers,
            TemplateViews? views,
            (WordsComponent Passed, Relationship Type, ulong[] Ownable)? passed = null,
            ulong[]? named = null
        )
        {
            _bits = bits;
            _views = views;
            int own = bits.Own.Words,
                holds = bits.Holds.Words;
            _word = own == 1 && bits.Seen.Words == 1 && holds == 1;
            _steps = new ConditionStep[]?[written.Count];
            _granted = new ulong[written.Count * own];
            _index = new ulong[bits.TraitCount * holds];
            _every = new ulong[holds];
            for (var slot = 0; slot < written.Count; slot++)
            {
                TraitBits.Set(_every, slot);
                _steps[slot] = written[slot].Steps;
                written[slot].Granted.AsSpan().CopyTo(_granted.AsSpan(slot * own, own));
                foreach (var step in written[slot].Steps ?? [])
                {
                    if (step.Code is StepCode.Bit or StepCode.Carrier && step.Operand < bits.TraitCount)
                        TraitBits.Set(_index.AsSpan(step.Operand * holds, holds), slot);
                }
            }
            var viewBits = views is null ? 0 : views.Words * 64;
            _scoped = new ulong[(views?.Count ?? 0) * viewBits * holds];
            for (var slot = 0; slot < written.Count; slot++)
            {
                foreach (var step in written[slot].Steps ?? [])
                {
                    if (step.Code == StepCode.ScopeBit)
                        TraitBits.Set(_scoped.AsSpan(((step.View * viewBits) + step.Operand) * holds, holds), slot);
                }
            }
            _zones = new ulong[own];
            _reach = new ulong[bits.TraitCount * own];
            _named = named ?? new ulong[bits.TraitCount * own];
            if (named is null)
            {
                for (var trait = 0; trait < bits.TraitCount; trait++)
                    TraitBits.Set(_named.AsSpan(trait * own, own), trait); // a bare world's: each trait alone
            }
            _traits = new ulong[own];
            _read = new ulong[own];
            for (var trait = 0; trait < bits.TraitCount; trait++)
            {
                TraitBits.Set(_traits, trait);
                if (_index.AsSpan(trait * holds, holds).IndexOfAnyExcept(0UL) >= 0)
                    TraitBits.Set(_read, trait);
            }
            // A threshold's hidden trait (decision 217) is the threshold pass's as a zone's is: kept
            // whole, including nothing. A permanent modifier's (decision 253) comes from effects.
            for (var trait = bits.NamedCount; trait < bits.FirstLine; trait++)
            {
                TraitBits.Set(_zones, trait);
                TraitBits.Set(_reach.AsSpan(trait * own, own), trait);
            }
            foreach (var gauge in gauges)
            {
                for (var zone = 0; zone < gauge.ZoneTraits.Length; zone++)
                {
                    var trait = gauge.ZoneTraits[zone];
                    TraitBits.Set(_zones, trait);
                    var reach = Reach(gauge, zone, own);
                    reach.AsSpan().CopyTo(_reach.AsSpan(trait * own, own));
                    var count = 0;
                    foreach (var word in reach)
                        count += BitOperations.PopCount(word);
                    _includes |= count > 1;
                }
            }
            _marked = new long[workers];
            _flipped = new bool[workers];
            _unmarked = new bool[workers];
            _scratch = new ulong[workers][];
            _chunkViews = new ulong[workers][];
            _extra = new ulong[workers][];
            for (var w = 0; w < workers; w++)
            {
                _scratch[w] = new ulong[holds + own];
                _chunkViews[w] = new ulong[(views?.Count ?? 0) * (views?.Words ?? 0)];
                _extra[w] = new ulong[holds];
            }
            var query = world
                .Query()
                .With(bits.Own, Access.ReadWrite) // 0
                .With(bits.Seen, Access.ReadWrite) // 1
                .With(bits.Holds, Access.ReadWrite) // 2
                .With(bits.Template, Access.Read) // 3: on the prefab
                .Optional<StatsDirty>(Access.ReadWrite) // 4: on every unit with a stat
                .Optional(bits.Effects, Access.Read); // 5: what effects gave it (decision 348); none in a bare world
            // 6 with grants: what its components grant it (decision 511), the fourth source its bits are made whole from.
            _grantedTerm = -1;
            if (bits.Granted is { } granted)
            {
                query.Optional(granted, Access.Read);
                _grantedTerm = 6;
            }
            // Then each view a relationship reaches, read up it on the companion (decisions 255 and
            // 268); optional, for a unit whose chain lacks the level (decision 241).
            _terms = new int[views?.Count ?? 0];
            var term = _grantedTerm >= 0 ? 7 : 6;
            for (var v = 0; v < _terms.Length; v++)
            {
                if (views!.SourceOf(v).Up is not { } up) // !: a view to read comes with the views
                {
                    _terms[v] = -1;
                    continue;
                }
                query.Optional(views.View, up);
                _terms[v] = term++;
            }
            // Decision 333: what a unit's type passes down, read up its type's relationship.
            _passedTerm = -1;
            if (passed is { } p)
            {
                _passed = p.Passed;
                _ownable = p.Ownable;
                query.Optional(p.Passed, p.Type);
                _passedTerm = term;
            }
            Query = query.Build();
        }

        /// <summary>Every unit of the data: its bits.</summary>
        public Query Query { get; }

        /// <summary>True to visit every unit, false for the marked ones only.</summary>
        public bool Every { get; set; }

        /// <summary>True when a chunk whose templates' views flipped is visited for them (decision 246): the first pass.</summary>
        public bool Scoped { get; set; } = true;

        /// <summary>True when the last pass flipped a grant's trait: another pass settles it (decision 223).</summary>
        public bool Flipped { get; private set; }

        /// <summary>True when a unit it flipped has no mark to be found by: the next pass visits every unit.</summary>
        public bool Unmarked { get; private set; }

        /// <summary>
        /// False with no written <c>while</c> and no zone including another trait: the threshold
        /// pass's bits are then whole already, and nothing is evaluated.
        /// </summary>
        public bool Needed => _steps.Length > 0 || _includes || _passedTerm >= 0;

        /// <summary>
        /// The units the last pass marked, its workers' counts added; <see cref="Flipped"/> and
        /// <see cref="Unmarked"/> set.
        /// </summary>
        public long Collect()
        {
            var marked = 0L;
            foreach (ref var count in _marked.AsSpan())
            {
                marked += count;
                count = 0;
            }
            Flipped = false;
            Unmarked = false;
            for (var w = 0; w < _flipped.Length; w++)
            {
                Flipped |= _flipped[w];
                Unmarked |= _unmarked[w];
                _flipped[w] = false;
                _unmarked[w] = false;
            }

            return marked;
        }

        public void Run(Query.Chunk part, int tag, int worker)
        {
            var marks = part.IsSet(4) ? part.Field<StatsDirty>(4) : default;
            var views = ChunkViews(part, worker, out var scoped);
            var extra = _extra[worker];
            int own = _bits.Own.Words,
                seen = _bits.Seen.Words,
                holds = _bits.Holds.Words;
            // Decision 333: what its type passes down, read as its own traits are (never as what
            // carries a `while`, decision 331). A flip of it is visited for the `while`s reading it,
            // and marks every unit only for a trait a unit can hold itself, whose own sums skip it:
            // a change of the sums alone is the stats pass's, every unit whole (decision 332).
            ReadOnlySpan<ulong> passed = default;
            var all = false;
            if (_passedTerm >= 0 && part.IsSet(_passedTerm))
            {
                var words = part.SharedWords(_passedTerm, _passed);
                passed = words[..own];
                if (Scoped)
                {
                    var flipped = words[own..(2 * own)];
                    for (
                        var b = TraitBits.Next(flipped, 0);
                        b >= 0 && b < _bits.TraitCount; // the first flip is every bit, the words' padding with them
                            b = TraitBits.Next(flipped, b + 1)
                    )
                    {
                        var readers = _index.AsSpan(b * holds, holds);
                        for (var r = 0; r < holds; r++)
                        {
                            extra[r] |= readers[r];
                            scoped |= readers[r] != 0;
                        }
                    }
                    for (var w = 0; w < own && w < _ownable.Length; w++)
                        all |= (flipped[w] & _ownable[w]) != 0;
                    scoped |= all;
                }
            }
            if (!Every && !scoped && (marks.IsEmpty || MemoryMarshal.AsBytes(marks).IndexOfAnyExcept((byte)0) < 0))
                return; // nothing marked here: most parts on most ticks
            var traits = part.Words(0, _bits.Own);
            var seens = part.Words(1, _bits.Seen);
            var held = part.Words(2, _bits.Holds);
            var effects = part.IsSet(5) ? part.Words(5, _bits.Effects) : default;
            var granted =
                _grantedTerm >= 0 && part.IsSet(_grantedTerm)
                    ? part.Words(_grantedTerm, _bits.Granted!.Value)
                    : default; // !: a term with it
            var template = part.SharedWords(3, _bits.Template);
            var scratch = _scratch[worker];
            var rows = traits.Length / own;
            for (var i = 0; i < rows; i++)
            {
                if (!Every && !scoped && !marks[i].Value)
                    continue;
                var changed = _word
                    ? EvaluateWord(
                        ref traits[i],
                        ref seens[i],
                        ref held[i],
                        (effects.IsEmpty ? 0UL : effects[i]) | (granted.IsEmpty ? 0UL : granted[i]), // decision 511: both made whole alike
                        template,
                        passed,
                        views,
                        extra[0],
                        worker
                    )
                    : Evaluate(
                        new Unit(
                            traits.Slice(i * own, own),
                            seens.Slice(i * seen, seen),
                            held.Slice(i * holds, holds),
                            effects.IsEmpty ? default : effects.Slice(i * own, own),
                            granted.IsEmpty ? default : granted.Slice(i * own, own)
                        ),
                        template,
                        passed,
                        views,
                        extra,
                        scratch,
                        worker
                    );
                if (all && !marks.IsEmpty && !marks[i].Value)
                {
                    marks[i].Value = true; // what its type passes down changed: its sums are computed again
                    _marked[worker]++;
                }
                if (!changed)
                    continue;
                if (marks.IsEmpty)
                {
                    _unmarked[worker] = true; // no stat, no mark: a next pass looks at every unit
                }
                else if (!marks[i].Value)
                {
                    marks[i].Value = true; // its sums change (decision 181), and the next pass finds it
                    _marked[worker]++;
                }
            }
        }

        // The chunk's templates' views, one per scope the data's conditions read: up the scope's
        // relationship to its companion (none where its chain lacks the level, decision 241), or a
        // named scope's from the array (decision 267); and in the extra slots what their flips
        // select (decision 246), scoped when there's one.
        private ReadOnlySpan<ulong> ChunkViews(Query.Chunk part, int worker, out bool scoped)
        {
            var extra = _extra[worker];
            extra.AsSpan().Clear();
            scoped = false;
            var views = _chunkViews[worker];
            if (_views is null)
                return views; // no view: none read
            var words = _views.Words;
            var holds = extra.Length;
            var viewBits = words * 64;
            for (var v = 0; v < _views.Count; v++)
            {
                var into = views.AsSpan(v * words, words);
                ReadOnlySpan<ulong> view,
                    flipped;
                var term = _terms[v];
                if (term >= 0 && part.IsSet(term))
                {
                    var both = part.SharedWords(term, _views.View); // the companion's: its view, then its flips
                    view = both[..words];
                    flipped = both[words..];
                }
                else if (term < 0 && _views.SourceOf(v).Named is var c and >= 0)
                {
                    view = _views.Current.AsSpan(c * words, words);
                    flipped = _views.Flipped.AsSpan(c * words, words);
                }
                else
                {
                    into.Clear(); // the level lacking (decision 241): nothing of another chunk's
                    continue;
                }
                view.CopyTo(into);
                if (!Scoped || !_views.Any)
                    continue;
                for (var b = TraitBits.Next(flipped, 0); b >= 0 && b < viewBits; b = TraitBits.Next(flipped, b + 1))
                {
                    var readers = _scoped.AsSpan(((v * viewBits) + b) * holds, holds);
                    for (var r = 0; r < holds; r++)
                    {
                        extra[r] |= readers[r];
                        scoped |= readers[r] != 0;
                    }
                }
            }
            return views;
        }

        // One unit's bits, as Evaluate reads and writes them.
        private readonly ref struct Unit(
            Span<ulong> traits,
            Span<ulong> seen,
            Span<ulong> holds,
            ReadOnlySpan<ulong> effects,
            ReadOnlySpan<ulong> granted
        )
        {
            public readonly Span<ulong> Traits = traits;
            public readonly Span<ulong> Seen = seen;
            public readonly Span<ulong> Holds = holds;
            public readonly ReadOnlySpan<ulong> Effects = effects;
            public readonly ReadOnlySpan<ulong> Granted = granted; // decision 511: what its components grant it
        }

        // Evaluate on plain words: one word of traits, Seen's evaluated bit in it, one of `while`s.
        private bool EvaluateWord(
            ref ulong traits,
            ref ulong seen,
            ref ulong holds,
            ulong effects,
            ReadOnlySpan<ulong> template,
            ReadOnlySpan<ulong> passed,
            ReadOnlySpan<ulong> views,
            ulong extra,
            int worker
        )
        {
            if (_includes)
                traits = WholeWord(traits, holds, effects); // a zone's includes come with it, this tick
            var evaluated = 1UL << _bits.TraitCount; // below 64 on this path: Seen is one word
            var select = _every[0]; // never evaluated: spawned since the last pass
            // Its own and its template's (decision 224): what carries a `while` on it. What its type
            // passes down flips through its type's Passed, the chunk's extra (decision 333).
            var has = traits | (template[0] & _traits[0]);
            if ((seen & evaluated) != 0)
            {
                var diff = (has ^ seen) & _traits[0];
                if (diff == 0 && extra == 0)
                    return false; // nothing flipped since it last looked, here or at its templates
                select = extra;
                for (; diff != 0; diff &= diff - 1)
                    select |= _index[BitOperations.TrailingZeroCount(diff)];
            }
            seen = has | evaluated; // what it evaluated against: a grant's flip shows in the next pass

            var now = holds;
            var own = new ReadOnlySpan<ulong>(ref traits);
            for (; select != 0; select &= select - 1)
            {
                var slot = BitOperations.TrailingZeroCount(select);
                var steps = _steps[slot];
                var bit = 1UL << slot;
                now =
                    steps is not null && Conditions.Evaluate(steps, own, template, passed, views, _views?.Words ?? 0)
                        ? now | bit
                        : now & ~bit;
            }
            if (now == holds)
                return false;
            holds = now;
            var next = WholeWord(traits, now, effects);
            if (((next ^ traits) & _read[0]) != 0)
                _flipped[worker] = true; // a chain's next step, settled by another pass (decision 223)
            traits = next;

            return true;
        }

        // Whole on plain words.
        private ulong WholeWord(ulong traits, ulong holds, ulong effects)
        {
            var next = 0UL;
            for (var zones = traits & _zones[0]; zones != 0; zones &= zones - 1)
                next |= _reach[BitOperations.TrailingZeroCount(zones)];
            for (; holds != 0; holds &= holds - 1)
                next |= _granted[BitOperations.TrailingZeroCount(holds)];
            for (; effects != 0; effects &= effects - 1)
                next |= _named[BitOperations.TrailingZeroCount(effects)];
            return next;
        }

        // Evaluates the unit's `while`s whose inputs flipped, all of them the first time; true when one
        // started or stopped holding, the unit's bits then made whole from their sources (decision
        // 175's rule: nothing drifts, and a trait two sources give stays while either does).
        private bool Evaluate(
            Unit unit,
            ReadOnlySpan<ulong> template,
            ReadOnlySpan<ulong> passed,
            ReadOnlySpan<ulong> views,
            ReadOnlySpan<ulong> extra,
            Span<ulong> scratch,
            int worker
        )
        {
            var words = unit.Holds.Length;
            var select = scratch[..words];
            var next = scratch.Slice(words, unit.Traits.Length);
            if (_includes)
            {
                Whole(unit.Traits, unit.Holds, unit.Effects, unit.Granted, next);
                next.CopyTo(unit.Traits); // a zone's includes come with it, this tick
            }
            if (!TraitBits.Test(unit.Seen, _bits.TraitCount))
            {
                _every.CopyTo(select); // never evaluated: spawned since the last pass
            }
            else
            {
                var flipped = Differ(unit, template, select);
                for (var r = 0; r < select.Length; r++)
                {
                    select[r] |= extra[r];
                    flipped |= extra[r] != 0;
                }
                if (!flipped)
                    return false; // nothing flipped since it last looked, here or at its templates
            }
            // What it evaluated against, its template's traits with its own (decision 224): a grant's
            // flip shows in the next pass, one a trait passed down already gives too among them
            // (what carries a `while` is its own, decision 331); its type's flips come through Passed.
            for (var w = 0; w < unit.Traits.Length; w++)
                unit.Seen[w] = unit.Traits[w] | (template[w] & _traits[w]);
            TraitBits.Set(unit.Seen, _bits.TraitCount);

            var changed = false;
            for (var slot = TraitBits.Next(select, 0); slot >= 0; slot = TraitBits.Next(select, slot + 1))
            {
                var steps = _steps[slot];
                var now =
                    steps is not null
                    && Conditions.Evaluate(steps, unit.Traits, template, passed, views, _views?.Words ?? 0);
                if (now == TraitBits.Test(unit.Holds, slot))
                    continue;
                if (now)
                    TraitBits.Set(unit.Holds, slot);
                else
                    TraitBits.Clear(unit.Holds, slot);
                changed = true;
            }
            if (!changed)
                return false;

            Whole(unit.Traits, unit.Holds, unit.Effects, unit.Granted, next);
            for (var w = 0; w < next.Length; w++)
            {
                if (((next[w] ^ unit.Traits[w]) & _read[w]) != 0)
                    _flipped[worker] = true; // a chain's next step, settled by another pass (decision 223)
            }
            next.CopyTo(unit.Traits);

            return true;
        }

        // The `while`s reading a bit that differs from what the unit last saw, its template's traits
        // with its own (decision 224), into select; false for none.
        private bool Differ(Unit unit, ReadOnlySpan<ulong> template, Span<ulong> select)
        {
            var words = select.Length;
            select.Clear();
            var flipped = false;
            for (var w = 0; w < unit.Traits.Length; w++)
            {
                var has = unit.Traits[w] | (template[w] & _traits[w]);
                for (var diff = (has ^ unit.Seen[w]) & _traits[w]; diff != 0; diff &= diff - 1)
                {
                    var bit = (w << 6) + BitOperations.TrailingZeroCount(diff);
                    var readers = _index.AsSpan(bit * words, words);
                    for (var r = 0; r < words; r++)
                        select[r] |= readers[r];
                    flipped = true;
                }
            }

            return flipped;
        }

        // A unit's bits from their sources: each zone's trait it's in with what it includes, then
        // what every holding `while` grants, then what effects gave it, with what that includes
        // (decision 348), then what its components grant it, alike (decision 511). Anything else is dropped.
        internal void Whole(
            ReadOnlySpan<ulong> traits,
            ReadOnlySpan<ulong> holds,
            ReadOnlySpan<ulong> effects,
            ReadOnlySpan<ulong> granted,
            Span<ulong> next
        )
        {
            var own = next.Length;
            next.Clear();
            for (var w = 0; w < own; w++)
            {
                for (var zones = traits[w] & _zones[w]; zones != 0; zones &= zones - 1)
                {
                    var reach = _reach.AsSpan(((w << 6) + BitOperations.TrailingZeroCount(zones)) * own, own);
                    for (var r = 0; r < own; r++)
                        next[r] |= reach[r];
                }
            }
            for (var slot = TraitBits.Next(holds, 0); slot >= 0; slot = TraitBits.Next(holds, slot + 1))
            {
                var grants = _granted.AsSpan(slot * own, own);
                for (var w = 0; w < own; w++)
                    next[w] |= grants[w];
            }
            Named(effects, next);
            Named(granted, next);
        }

        // Each trait of `traits` with what it includes, into `next`.
        private void Named(ReadOnlySpan<ulong> traits, Span<ulong> next)
        {
            var own = next.Length;
            for (var trait = TraitBits.Next(traits, 0); trait >= 0; trait = TraitBits.Next(traits, trait + 1))
            {
                var reach = _named.AsSpan(trait * own, own);
                for (var w = 0; w < own; w++)
                    next[w] |= reach[w];
            }
        }
    }
}

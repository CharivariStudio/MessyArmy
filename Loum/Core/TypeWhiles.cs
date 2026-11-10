using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The types' side of <c>shared</c> (decisions 272, 287 and 331 to 333). Each companion holds what
/// its type holds through <c>shared</c> in <see cref="Companions.Live"/>, its blocks' includes from
/// the build; on the sim's thread, before the units' evaluation, the <c>while</c>s running on each
/// type are evaluated against the views (a type reads its own view, a scope the view it reaches),
/// what they grant written into <see cref="Companions.Live"/>, until nothing flips (decision 223).
/// Then each companion's <see cref="Companions.Passed"/> is composed, its <c>Live</c> with its
/// chain's, with what flipped since its units last read it, and its <see cref="Companions.PassedMods"/>,
/// the modifier sums what passes down gives each stat: the units below point to them. A few dozen
/// companions; nothing per unit.
/// </summary>
internal sealed class TypeWhiles
{
    private readonly Data _data;
    private readonly Companions _companions;

    // S1: scratch for one companion, and what was last written and last read by the units; the
    // state itself is on the companions (Live, Holds, Passed, PassedMods), saved with them, and whether
    // the units have read it at all is the sim's (SimState.TypesSettled, decision 386). Between two
    // ticks what was last composed equals those columns, but for _passing, which composing again gives.
    private readonly ulong[] _live;
    private readonly ulong[] _holds;
    private readonly ulong[] _present;
    private readonly ulong[] _nextLive;
    private readonly StackCounts? _stacks; // decision 351: null when no effect adds a trait
    private readonly ulong[] _effects; // one companion's Effects
    private readonly ulong[] _removed; // one companion's Removed
    private readonly ulong[] _nextHolds;
    private readonly ulong[] _views;
    private readonly ulong[] _passed; // by companion, Block words each: as last composed, its bits then its slices' (Companions.PassedAt) without the flips
    private readonly Passing[] _passing; // by companion, trait that can stack and slice: as last composed (decision 353)
    private readonly Passing[] _lastPassing; // by companion: what its units last read
    private readonly Passing[] _passingBefore; // one companion's _passing, before it's composed again
    private readonly int _slices; // Passed's slices: one for every stat, one for each a type may own
    private readonly int[] _sliceOf; // by stat: its slice of Passed
    private readonly int[] _levelStacks; // one chain's stacks of one trait, by level
    private readonly bool[] _levelOtherwise; // and whether each level holds it otherwise
    private readonly ulong[] _last; // by companion: what its units last read
    private readonly ulong[] _before; // one companion's _passed, before it's composed again
    private readonly ulong[] _chainLive; // one companion's chain's Live, Own words a level
    private readonly int[] _firstOwner; // by ownable slot: the first level of a chain owning it, the chain's length for none
    private readonly int[] _cut; // by stat: the level of a chain from which its lines stop reaching the units
    private readonly StatMods[] _mods; // by companion and stat: as last composed
    private readonly bool[] _sumsTick; // by companion: its sums changed in the last composition, said in its PassedMods' last word
    private readonly ulong[] _word; // one companion's Passed, as written
    private readonly ulong[] _modWords; // one companion's PassedMods, as written
    private readonly StatMods[] _sum; // one companion's sums, as composed
    private readonly bool[] _sectionSeen; // a chain's sections whose block's lines are added already
    private readonly ulong[] _slotSeen; // a chain's `while`s whose grants' lines are added already

    /// <summary>The static part of the types' side, built with the sim from the data.</summary>
    /// <param name="Companions">Every companion, in the data's order: the views' order.</param>
    /// <param name="Chains">Each companion's chain, as places in <paramref name="Companions"/>, its own first.</param>
    /// <param name="Named">Each companion's traits its <c>shared</c> blocks include by name (decision 346), <paramref name="OwnWords"/> each.</param>
    /// <param name="Reach">By trait an effect can give, a named one or a permanent modifier's line (decision 253), <paramref name="OwnWords"/> each: it with what it includes.</param>
    /// <param name="Present">Each companion's <c>shared</c> blocks' <c>while</c>s, <paramref name="HoldsWords"/> each, by type bit.</param>
    /// <param name="Carried">By named trait, <paramref name="HoldsWords"/> each: the <c>while</c>s it carries that run on a type.</param>
    /// <param name="Steps">By type bit: the condition on a type; null where it never holds there.</param>
    /// <param name="Granted">By type bit, <paramref name="OwnWords"/> each: the traits it grants the type, with what they include.</param>
    /// <param name="Views">By companion, <paramref name="ViewCount"/> each: the place of the companion whose view each scope reads, -1 for none.</param>
    /// <param name="ViewCount">How many scopes the data's conditions read.</param>
    /// <param name="Lines">By companion, <paramref name="Stats"/> each: its entry's <c>shared</c> block's own modifier lines (decision 332).</param>
    /// <param name="SectionLines">By section, <paramref name="Stats"/> each: its own <c>shared</c> block's lines, added once in a chain.</param>
    /// <param name="Sections">Each companion's section, by its place in <paramref name="SectionLines"/>.</param>
    /// <param name="TraitMods">By trait bit: each named trait's own modifiers, by stat.</param>
    /// <param name="SlotMods">By type bit: the modifier lines its grant blocks write, by stat.</param>
    /// <param name="Prefabs">Each companion's prefab's trait bits, <paramref name="OwnWords"/> each: what its units' prefab counts already.</param>
    /// <param name="Stats">How many stats the data declares.</param>
    /// <param name="OwnWords">A unit's traits' words: <see cref="TraitBits.Own"/>'s.</param>
    /// <param name="HoldsWords">A type's <c>while</c>s' words: <see cref="Companions.Holds"/>'.</param>
    /// <param name="Ownable">Each stat some type may hold as its own (decision 334), by its place among the data's stats: its slot in <see cref="Companions.Passed"/>.</param>
    /// <param name="Owned">By companion: the stats it may hold as its own, by slot in <paramref name="Ownable"/>, each with the trait it holds it by, -1 when held from load.</param>
    internal sealed record Data(
        Entity[] Companions,
        int[][] Chains,
        ulong[] Named,
        ulong[] Reach,
        ulong[] Present,
        ulong[] Carried,
        ConditionStep[]?[] Steps,
        ulong[] Granted,
        int[] Views,
        int ViewCount,
        StatMods[] Lines,
        StatMods[] SectionLines,
        int[] Sections,
        (int Stat, StatMods Mods)[][] TraitMods,
        (int Stat, StatMods Mods)[][] SlotMods,
        ulong[] Prefabs,
        int Stats,
        int OwnWords,
        int HoldsWords,
        int[] Ownable,
        (int Slot, int Held)[][] Owned
    )
    {
        /// <summary>
        /// Whether anything but effects gives the companion at <paramref name="c"/> the named trait
        /// now (decision 351): what its <c>shared</c> blocks include, unless removed (decision 346),
        /// or what its holding <c>while</c>s grant. On the sim's thread; the scratch is the caller's.
        /// </summary>
        public bool HeldOtherwise(
            World world,
            Companions companions,
            int c,
            int trait,
            Span<ulong> removed,
            Span<ulong> holds
        )
        {
            world.GetWords(Companions[c], companions.Removed, removed);
            var named = Named.AsSpan(c * OwnWords, OwnWords);
            for (var t = TraitBits.Next(named, 0); t >= 0; t = TraitBits.Next(named, t + 1))
            {
                if (!TraitBits.Test(removed, t) && TraitBits.Test(Reach.AsSpan(t * OwnWords, OwnWords), trait))
                    return true;
            }
            world.GetWords(Companions[c], companions.Holds, holds);
            for (var slot = TraitBits.Next(holds, 0); slot >= 0; slot = TraitBits.Next(holds, slot + 1))
            {
                if (TraitBits.Test(Granted.AsSpan(slot * OwnWords, OwnWords), trait))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The types' side over <paramref name="data"/>, its <paramref name="companions"/>' components,
    /// <paramref name="stacks"/> the types' stacks (decision 351), null when no effect adds a trait.
    /// </summary>
    public TypeWhiles(Data data, Companions companions, int viewWords, StackCounts? stacks = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(companions);
        _data = data;
        _companions = companions;
        _stacks = stacks;
        var count = data.Companions.Length;
        _live = new ulong[data.OwnWords];
        _holds = new ulong[data.HoldsWords];
        _present = new ulong[data.HoldsWords];
        _nextLive = new ulong[data.OwnWords];
        _effects = new ulong[companions.Effects.Words];
        _removed = new ulong[companions.Removed.Words];
        _nextHolds = new ulong[data.HoldsWords];
        _views = new ulong[data.ViewCount * viewWords];
        _slices = 1 + data.Ownable.Length;
        var block = Block;
        _passed = new ulong[count * block];
        _last = new ulong[count * block];
        _before = new ulong[block];
        var stacking = stacks?.Count ?? 0;
        _passing = new Passing[count * stacking * _slices];
        _lastPassing = new Passing[_passing.Length];
        _passingBefore = new Passing[stacking * _slices];
        _sliceOf = new int[data.Stats];
        for (var j = 0; j < data.Ownable.Length; j++)
            _sliceOf[data.Ownable[j]] = 1 + j;
        var longest = data.Chains.AsValueEnumerable().Select(static c => c.Length).DefaultIfEmpty(0).Max();
        _levelStacks = new int[longest];
        _levelOtherwise = new bool[longest];
        _chainLive = new ulong[longest * data.OwnWords];
        _firstOwner = new int[data.Ownable.Length];
        _cut = new int[data.Stats];
        _mods = new StatMods[count * data.Stats];
        _sumsTick = new bool[count];
        _word = new ulong[companions.Passed.Words];
        _modWords = new ulong[companions.PassedMods.Words];
        _sum = new StatMods[data.Stats];
        _sectionSeen = new bool[data.Stats == 0 ? 0 : data.SectionLines.Length / data.Stats];
        _slotSeen = new ulong[data.HoldsWords];
    }

    /// <summary>
    /// What a type passes down of a trait that can stack, on one slice of stats (decisions 332, 351
    /// and 353), from the levels of its chain reaching them: the stacks they hold, the times its
    /// modifiers count in the type's sums, at most its cap, and whether those count its once (a
    /// level, or the prefab, holds it otherwise, or it's held with no stack). None where no level
    /// reaching them holds it.
    /// </summary>
    internal readonly record struct Passing(int Stacks, int Times, bool Counted);

    // A companion's words in _passed: its bits, then each slice's two (Companions.PassedAt, less the flips).
    private int Block => (1 + (2 * _slices)) * _data.OwnWords;

    /// <summary>True when the last <see cref="Pass"/> found what passes down flipped somewhere since the units read it.</summary>
    public bool Any { get; private set; }

    /// <summary>True when the last <see cref="Pass"/> changed a companion's sums: the stats pass computes its units whole.</summary>
    public bool SumsChanged { get; private set; }

    /// <summary>
    /// One round of the types' <c>while</c>s against <paramref name="views"/>, each companion's
    /// that holds rewriting its <see cref="Companions.Live"/> whole from its sources (decision 175's
    /// rule): its blocks' traits and what its holding <c>while</c>s grant. True when one changed:
    /// the views are then refreshed and another round settles it.
    /// </summary>
    public bool Evaluate(World world, TemplateViews views)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(views);
        var words = views.Words;
        var changed = false;
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            var companion = _data.Companions[c];
            world.GetWords(companion, _companions.Live, _live);
            world.GetWords(companion, _companions.Holds, _holds);
            // What runs on it: its blocks' `while`s, and those of every trait it holds (decision 331).
            _data.Present.AsSpan(c * _data.HoldsWords, _data.HoldsWords).CopyTo(_present);
            for (var t = TraitBits.Next(_live, 0); t >= 0; t = TraitBits.Next(_live, t + 1))
            {
                if (t < _data.Carried.Length / _data.HoldsWords)
                    Or(_present, _data.Carried.AsSpan(t * _data.HoldsWords, _data.HoldsWords));
            }
            for (var v = 0; v < _data.ViewCount; v++)
            {
                var into = _views.AsSpan(v * words, words);
                var from = _data.Views[(c * _data.ViewCount) + v];
                if (from < 0)
                    into.Clear(); // a level its chain lacks (decision 241)
                else
                    views.Current.AsSpan(from * words, words).CopyTo(into);
            }
            var own = views.Current.AsSpan(c * words, words); // the type's own side: its view
            _nextHolds.AsSpan().Clear();
            for (var slot = TraitBits.Next(_present, 0); slot >= 0; slot = TraitBits.Next(_present, slot + 1))
            {
                if (_data.Steps[slot] is { } steps && Conditions.Evaluate(steps, own, [], [], _views, words))
                    TraitBits.Set(_nextHolds, slot);
            }
            // Decision 175's rule, as a unit's: made whole from its sources, its `shared` includes but
            // those an effect removed (decision 346), what its holding `while`s grant, and what
            // effects gave it (decision 348), each with what it includes.
            world.GetWords(companion, _companions.Effects, _effects);
            world.GetWords(companion, _companions.Removed, _removed);
            _nextLive.AsSpan().Clear();
            var named = _data.Named.AsSpan(c * _data.OwnWords, _data.OwnWords);
            for (var t = TraitBits.Next(named, 0); t >= 0; t = TraitBits.Next(named, t + 1))
            {
                if (!TraitBits.Test(_removed, t))
                    Or(_nextLive, _data.Reach.AsSpan(t * _data.OwnWords, _data.OwnWords));
            }
            for (var t = TraitBits.Next(_effects, 0); t >= 0; t = TraitBits.Next(_effects, t + 1))
                Or(_nextLive, _data.Reach.AsSpan(t * _data.OwnWords, _data.OwnWords));
            for (var slot = TraitBits.Next(_nextHolds, 0); slot >= 0; slot = TraitBits.Next(_nextHolds, slot + 1))
                Or(_nextLive, _data.Granted.AsSpan(slot * _data.OwnWords, _data.OwnWords));
            if (_nextHolds.AsSpan().SequenceEqual(_holds) && _nextLive.AsSpan().SequenceEqual(_live))
                continue;
            world.SetWords(companion, _companions.Holds, _nextHolds);
            world.SetWords(companion, _companions.Live, _nextLive);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Composes what passes down from each companion, its <c>Live</c> with its chain's, and the
    /// sums it gives each stat: its chain's blocks' lines, each trait it passes down once (none its
    /// prefab counts already, decision 153), the lines of the <c>while</c>s holding up its chain;
    /// on a stat a level of its chain holds as its own, only what's held below that level, the rest
    /// acting on the type (decision 332); written with what flipped since its units last read it
    /// (decision 246's rule).
    /// </summary>
    /// <param name="world">The world the companions are in.</param>
    /// <param name="first">True when the units never read what passes down: every bit reads as flipped.</param>
    public void Pass(World world, bool first) => Compose(world, writeBits: true, first);

    // writeMods false leaves PassedMods and _mods alone; with writeBits false too it writes nothing to the world: a
    // load's composing again, for _passing only, Restore then setting what it kept from the columns.
    private void Compose(World world, bool writeBits, bool first, bool writeMods = true)
    {
        ArgumentNullException.ThrowIfNull(world);
        Any = false;
        SumsChanged = false;
        int own = _data.OwnWords,
            stats = _data.Stats,
            block = Block,
            stacking = (_stacks?.Count ?? 0) * _slices;
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            var chain = _data.Chains[c];
            var composed = _passed.AsSpan(c * block, block);
            composed.CopyTo(_before);
            composed.Clear();
            var passing = _passing.AsSpan(c * stacking, stacking);
            passing.CopyTo(_passingBefore);
            passing.Clear();
            var passed = composed[..own];
            _sum.AsSpan().Clear();
            _sectionSeen.AsSpan().Clear();
            _slotSeen.AsSpan().Clear();
            // Decision 332: where each stat a type may own stops reaching the units, its first owner.
            _cut.AsSpan().Fill(int.MaxValue);
            _firstOwner.AsSpan().Fill(chain.Length);
            for (var k = 0; k < chain.Length; k++)
            {
                var live = _chainLive.AsSpan(k * own, own);
                world.GetWords(_data.Companions[chain[k]], _companions.Live, live);
                foreach (var (slot, held) in _data.Owned[chain[k]])
                {
                    if (_firstOwner[slot] == chain.Length && (held < 0 || TraitBits.Test(live, held)))
                        _firstOwner[slot] = k;
                }
            }
            for (var j = 0; j < _data.Ownable.Length; j++)
            {
                _cut[_data.Ownable[j]] = _firstOwner[j];
                var reaching = composed.Slice(Counted(1 + j), own);
                for (var k = 0; k < _firstOwner[j]; k++)
                    Or(reaching, _chainLive.AsSpan(k * own, own));
            }
            for (var k = 0; k < chain.Length; k++)
            {
                var level = chain[k];
                Or(passed, _chainLive.AsSpan(k * own, own));
                for (var s = 0; s < stats; s++)
                {
                    if (k < _cut[s])
                        _sum[s] += _data.Lines[(level * stats) + s];
                }
                // A section's block and a `while`'s grant once in a chain, as their traits are (a union).
                var section = _data.Sections[level];
                if (stats > 0 && !_sectionSeen[section])
                {
                    _sectionSeen[section] = true;
                    for (var s = 0; s < stats; s++)
                    {
                        if (k < _cut[s])
                            _sum[s] += _data.SectionLines[(section * stats) + s];
                    }
                }
                world.GetWords(_data.Companions[level], _companions.Holds, _holds);
                for (var slot = TraitBits.Next(_holds, 0); slot >= 0; slot = TraitBits.Next(_holds, slot + 1))
                {
                    if (TraitBits.Test(_slotSeen, slot))
                        continue;
                    TraitBits.Set(_slotSeen, slot);
                    foreach (var (stat, line) in _data.SlotMods[slot])
                    {
                        if (k < _cut[stat])
                            _sum[stat] += line;
                    }
                }
            }
            passed.CopyTo(composed.Slice(Counted(0), own));
            var prefab = _data.Prefabs.AsSpan(c * own, own);
            for (var t = TraitBits.Next(passed, 0); t >= 0; t = TraitBits.Next(passed, t + 1))
            {
                if (t >= _data.TraitMods.Length)
                    continue;
                var lowest = 0; // the first level holding it: below a stat's owner, it reaches the units
                while (!TraitBits.Test(_chainLive.AsSpan(lowest * own, own), t))
                    lowest++;
                // Once, the prefab's data counted there already (decision 219); one that can stack as
                // its slice says (decision 353).
                var held = TraitBits.Test(prefab, t);
                var index = _stacks?.IndexOf(t) ?? -1;
                if (index >= 0)
                    Passes(world, chain, t, lowest, held, composed, passing.Slice(index * _slices, _slices));
                foreach (var (stat, mods) in _data.TraitMods[t])
                {
                    if (lowest >= _cut[stat])
                        continue;
                    var times =
                        index >= 0 ? passing[(index * _slices) + _sliceOf[stat]].Times
                        : held ? 0
                        : 1;
                    if (times != 0)
                        _sum[stat] += times == 1 ? mods : mods.Times(times);
                }
            }
            var sums = _mods.AsSpan(c * stats, stats);
            var sumsChanged = !_sum.AsSpan().SequenceEqual(sums);
            // Written when they change, with their last word saying so this tick, and again the
            // tick after to say they didn't (decision 332: the stats pass computes its units whole).
            if (writeMods && (sumsChanged || _sumsTick[c] || first))
            {
                _sum.AsSpan().CopyTo(sums);
                for (var stat = 0; stat < stats; stat++)
                    sums[stat].WriteTo(_modWords.AsSpan(stat * Companions.ModWords, Companions.ModWords));
                _modWords[^1] = sumsChanged ? 1UL : 0;
                world.SetWords(_data.Companions[c], _companions.PassedMods, _modWords);
            }
            var changed = !composed.SequenceEqual(_before) || !passing.SequenceEqual(_passingBefore);
            Any |=
                first
                || !composed.SequenceEqual(_last.AsSpan(c * block, block))
                || !passing.SequenceEqual(_lastPassing.AsSpan(c * stacking, stacking));
            SumsChanged |= sumsChanged;
            if ((changed || first) && writeBits)
                Write(world, c, first);
            _sumsTick[c] = sumsChanged;
        }
    }

    // Decisions 332, 351 and 353: what the chain passes down of a trait that can stack, on each
    // slice of stats, from the levels reaching it: on a stat a level holds as its own, those below
    // it. Where it passes as stacks only, the type's slice says so, for the units holding it
    // otherwise to count its once themselves.
    private void Passes(
        World world,
        int[] chain,
        int trait,
        int lowest,
        bool prefab,
        Span<ulong> composed,
        Span<Passing> into
    )
    {
        var counts = _stacks!; // !: a trait can stack only with stacks
        var own = _data.OwnWords;
        var any = false;
        for (var k = 0; k < chain.Length; k++)
        {
            _levelStacks[k] = counts.Of(_data.Companions[chain[k]], trait);
            any |= _levelStacks[k] > 0;
        }
        for (var k = 0; k < chain.Length; k++)
            _levelOtherwise[k] = any && HeldOtherwise(world, chain[k], trait); // with no stack, once either way
        for (var x = 0; x < _slices; x++)
        {
            var cut = x == 0 ? chain.Length : _firstOwner[x - 1];
            if (lowest >= cut)
                continue; // held from the owner up only: it acts on the owner (decision 332)
            var stacks = 0;
            var based = prefab;
            for (var k = 0; k < cut; k++)
            {
                stacks += _levelStacks[k];
                based |= _levelOtherwise[k];
            }
            into[x] = new Passing(stacks, counts.Times(trait, based, stacks) - (prefab ? 1 : 0), based || stacks == 0);
            if (into[x].Counted)
                continue;
            TraitBits.Clear(composed.Slice(Counted(x), own), trait);
            TraitBits.Set(composed.Slice(Counted(x) + own, own), trait);
        }
    }

    // Where a slice's counted traits start in a companion's _passed: Companions.PassedAt less the flips.
    private int Counted(int slice) => Companions.PassedAt(slice, _data.OwnWords) - _data.OwnWords;

    /// <summary>
    /// What the type at <paramref name="c"/> passes down of <paramref name="trait"/> on the stats
    /// of <paramref name="slice"/>, as last composed (decision 353); none for a trait that can't stack.
    /// </summary>
    internal Passing PassingOf(int c, int trait, int slice)
    {
        var index = _stacks?.IndexOf(trait) ?? -1;
        return index < 0 || c < 0 ? default : _passing[(((c * _stacks!.Count) + index) * _slices) + slice]; // !: an index only with stacks
    }

    /// <summary>Whether anything but effects gives the companion at <paramref name="c"/> the named trait now (<see cref="Data.HeldOtherwise"/>).</summary>
    internal bool HeldOtherwise(World world, int c, int trait) =>
        _data.HeldOtherwise(world, _companions, c, trait, _removed, _holds);

    /// <summary>The place among the companions of <paramref name="companion"/>, -1 for none, reading only what the build fixed, so a worker may call it: a few dozen, looked at in turn.</summary>
    internal int PlaceOf(Entity companion)
    {
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            if (_data.Companions[c] == companion)
                return c;
        }
        return -1;
    }

    /// <summary>
    /// The sums passing down from load, before the first tick (decisions 332 and 333): no
    /// <c>while</c> holds yet, so they're its <c>Live</c> as built. The first stats pass reads them
    /// as it reads a prefab's chain; the bits wait for the first tick's <see cref="Pass"/>, which
    /// has every unit read every one.
    /// </summary>
    public void PassFromLoad(World world) => Compose(world, writeBits: false, first: true);

    /// <summary>
    /// What it keeps of its last composition, given back from the columns a load wrote (decision 386), between two
    /// ticks: <c>_passed</c> and <c>_last</c> are the composed part of each companion's <see cref="Companions.Passed"/>,
    /// <c>_mods</c> and <c>_sumsTick</c> its <see cref="Companions.PassedMods"/>, and <c>_passing</c>, in no column,
    /// is composed again from what's saved (<c>Live</c>, <c>Holds</c>, <c>Removed</c> and the companions' stacks, which
    /// nothing changes after a tick's <see cref="Pass"/>), then copied to <c>_lastPassing</c>. Writes nothing.
    /// </summary>
    public void Restore(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        Compose(world, writeBits: false, first: false, writeMods: false);
        _passing.AsSpan().CopyTo(_lastPassing);
        int own = _data.OwnWords,
            stats = _data.Stats,
            block = Block;
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            var companion = _data.Companions[c];
            world.GetWords(companion, _companions.Passed, _word);
            var composed = _passed.AsSpan(c * block, block);
            _word.AsSpan(0, own).CopyTo(composed); // its bits; the flips that follow them aren't kept
            _word.AsSpan(2 * own, block - own).CopyTo(composed[own..]); // then its slices
            composed.CopyTo(_last.AsSpan(c * block, block));
            world.GetWords(companion, _companions.PassedMods, _modWords);
            for (var stat = 0; stat < stats; stat++)
            {
                _mods[(c * stats) + stat] = StatMods.Read(
                    _modWords.AsSpan(stat * Companions.ModWords, Companions.ModWords)
                );
            }
            _sumsTick[c] = _modWords[^1] != 0;
        }
        Any = false;
        SumsChanged = false;
    }

    /// <summary>After the units' evaluation: they read what passes down as it is now.</summary>
    /// <param name="world">The world the companions are in.</param>
    /// <param name="first">True when this is the first time they read it: its flips are cleared whatever they were.</param>
    public void Settled(World world, bool first)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!Any && !first)
            return; // nothing flipped: most ticks
        _passed.AsSpan().CopyTo(_last);
        _passing.AsSpan().CopyTo(_lastPassing);
        for (var c = 0; c < _data.Companions.Length; c++)
            Write(world, c, first: false);
        Any = false;
    }

    // A companion's Passed: what passes down, what flipped since its units read it (its bits, a
    // slice's, or what it counts of a trait that can stack, decision 353), then its slices.
    private void Write(World world, int companion, bool first)
    {
        var own = _data.OwnWords;
        var block = Block;
        var composed = _passed.AsSpan(companion * block, block);
        var last = _last.AsSpan(companion * block, block);
        composed[..own].CopyTo(_word);
        composed[own..].CopyTo(_word.AsSpan(2 * own));
        var flipped = _word.AsSpan(own, own);
        for (var w = 0; w < own; w++)
            flipped[w] = first ? ulong.MaxValue : composed[w] ^ last[w];
        for (var at = own; at < block; at += own)
        {
            for (var w = 0; w < own; w++)
                flipped[w] |= composed[at + w] ^ last[at + w];
        }
        if (_stacks is { Count: > 0 } counts)
        {
            var stacking = counts.Count * _slices;
            var passing = _passing.AsSpan(companion * stacking, stacking);
            var read = _lastPassing.AsSpan(companion * stacking, stacking);
            for (var t = TraitBits.Next(counts.Stackable, 0); t >= 0; t = TraitBits.Next(counts.Stackable, t + 1))
            {
                var at = counts.IndexOf(t) * _slices;
                if (!passing.Slice(at, _slices).SequenceEqual(read.Slice(at, _slices)))
                    TraitBits.Set(flipped, t); // its units' sums again: the cap may count their stacks otherwise
            }
        }
        world.SetWords(_data.Companions[companion], _companions.Passed, _word);
    }

    private static void Or(Span<ulong> into, ReadOnlySpan<ulong> bits)
    {
        for (var w = 0; w < into.Length && w < bits.Length; w++)
            into[w] |= bits[w];
    }
}

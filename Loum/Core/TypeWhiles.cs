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
    // state itself is on the companions (Live, Holds, Passed, PassedMods), saved with them.
    private readonly ulong[] _live;
    private readonly ulong[] _holds;
    private readonly ulong[] _present;
    private readonly ulong[] _nextLive;
    private readonly ulong[] _effects; // one companion's Effects
    private readonly ulong[] _removed; // one companion's Removed
    private readonly ulong[] _nextHolds;
    private readonly ulong[] _views;
    private readonly ulong[] _passed; // by companion, (1 + ownable) * Own words each: as last composed, what reaches the units of each ownable stat after its bits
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
    private bool _first = true; // S1: a load rebuilds the sim, every unit reading every bit once: nothing missed

    /// <summary>The static part of the types' side, built with the sim from the data.</summary>
    /// <param name="Companions">Every companion, in the data's order: the views' order.</param>
    /// <param name="Chains">Each companion's chain, as places in <paramref name="Companions"/>, its own first.</param>
    /// <param name="Named">Each companion's traits its <c>shared</c> blocks include by name (decision 346), <paramref name="OwnWords"/> each.</param>
    /// <param name="Reach">By named trait, <paramref name="OwnWords"/> each: it with what it includes.</param>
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
    );

    /// <summary>The types' side over <paramref name="data"/>, its <paramref name="companions"/>' components.</summary>
    public TypeWhiles(Data data, Companions companions, int viewWords)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(companions);
        _data = data;
        _companions = companions;
        var count = data.Companions.Length;
        _live = new ulong[data.OwnWords];
        _holds = new ulong[data.HoldsWords];
        _present = new ulong[data.HoldsWords];
        _nextLive = new ulong[data.OwnWords];
        _effects = new ulong[companions.Effects.Words];
        _removed = new ulong[companions.Removed.Words];
        _nextHolds = new ulong[data.HoldsWords];
        _views = new ulong[data.ViewCount * viewWords];
        var block = (1 + data.Ownable.Length) * data.OwnWords;
        _passed = new ulong[count * block];
        _last = new ulong[count * block];
        _before = new ulong[block];
        var longest = data.Chains.AsValueEnumerable().Select(static c => c.Length).DefaultIfEmpty(0).Max();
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
    public void Pass(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        Any = false;
        SumsChanged = false;
        int own = _data.OwnWords,
            stats = _data.Stats,
            block = (1 + _data.Ownable.Length) * own;
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            var chain = _data.Chains[c];
            var composed = _passed.AsSpan(c * block, block);
            composed.CopyTo(_before);
            composed.Clear();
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
                var reaching = composed.Slice((1 + j) * own, own);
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
            var prefab = _data.Prefabs.AsSpan(c * own, own);
            for (var t = TraitBits.Next(passed, 0); t >= 0; t = TraitBits.Next(passed, t + 1))
            {
                if (TraitBits.Test(prefab, t) || t >= _data.TraitMods.Length)
                    continue; // counted on the prefab: once (decision 219)
                var lowest = 0; // the first level holding it: below a stat's owner, it reaches the units
                while (!TraitBits.Test(_chainLive.AsSpan(lowest * own, own), t))
                    lowest++;
                foreach (var (stat, mods) in _data.TraitMods[t])
                {
                    if (lowest < _cut[stat])
                        _sum[stat] += mods;
                }
            }
            var sums = _mods.AsSpan(c * stats, stats);
            var sumsChanged = !_sum.AsSpan().SequenceEqual(sums);
            // Written when they change, with their last word saying so this tick, and again the
            // tick after to say they didn't (decision 332: the stats pass computes its units whole).
            if (sumsChanged || _sumsTick[c] || _first)
            {
                _sum.AsSpan().CopyTo(sums);
                for (var stat = 0; stat < stats; stat++)
                    sums[stat].WriteTo(_modWords.AsSpan(stat * Companions.ModWords, Companions.ModWords));
                _modWords[^1] = sumsChanged ? 1UL : 0;
                world.SetWords(_data.Companions[c], _companions.PassedMods, _modWords);
            }
            var changed = !composed.SequenceEqual(_before);
            Any |= _first || !composed.SequenceEqual(_last.AsSpan(c * block, block));
            SumsChanged |= sumsChanged;
            if (changed || _first)
                Write(world, c);
            _sumsTick[c] = sumsChanged;
        }
    }

    /// <summary>After the units' evaluation: they read what passes down as it is now.</summary>
    public void Settled(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!Any && !_first)
            return; // nothing flipped: most ticks
        _passed.AsSpan().CopyTo(_last);
        _first = false;
        for (var c = 0; c < _data.Companions.Length; c++)
            Write(world, c);
        Any = false;
    }

    // A companion's Passed: what passes down, what flipped since its units read it (its bits, or
    // whether it reaches them on a stat a type may own), then what reaches them of each such stat.
    private void Write(World world, int companion)
    {
        var own = _data.OwnWords;
        var block = (1 + _data.Ownable.Length) * own;
        var composed = _passed.AsSpan(companion * block, block);
        var last = _last.AsSpan(companion * block, block);
        composed[..own].CopyTo(_word);
        var flipped = _word.AsSpan(own, own);
        for (var w = 0; w < own; w++)
            flipped[w] = _first ? ulong.MaxValue : composed[w] ^ last[w];
        for (var j = 0; j < _data.Ownable.Length; j++)
        {
            var at = (1 + j) * own;
            composed.Slice(at, own).CopyTo(_word.AsSpan(own + at, own));
            for (var w = 0; w < own; w++)
                flipped[w] |= composed[at + w] ^ last[at + w];
        }
        world.SetWords(_data.Companions[companion], _companions.Passed, _word);
    }

    private static void Or(Span<ulong> into, ReadOnlySpan<ulong> bits)
    {
        for (var w = 0; w < into.Length && w < bits.Length; w++)
            into[w] |= bits[w];
    }
}

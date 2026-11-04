using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// What a condition reads at a template's scope (decisions 238, 246 and 247): each companion's
/// view, its entry's static traits (its prefab's template bits, entries' among them), the live
/// traits up its chain with what they include, and its own averages' zones with what they include;
/// refreshed on the sim's thread before each evaluation, a few dozen companions, so workers read
/// arrays and never the world. Each refresh says which bits flipped since the views last
/// evaluated against (decision 246): the units of the prefabs linking a flipped companion are
/// evaluated again for the <c>while</c>s reading those bits there.
/// </summary>
internal sealed class TemplateViews
{
    private readonly Data _data;
    private readonly ulong[] _live; // S1: one companion's live bits, read and folded; no sim state

    /// <summary>The views' static part, built with the sim from the data.</summary>
    /// <param name="Count">How many scopes the data's conditions read: a chunk's views, in order.</param>
    /// <param name="Words">Each view's words: a prefab's template bits'.</param>
    /// <param name="Companions">Every companion, in the data's order.</param>
    /// <param name="Static">Each companion's entry's template bits, <paramref name="Words"/> each.</param>
    /// <param name="Chains">Each companion's chain, as places in <paramref name="Companions"/>, its own first.</param>
    /// <param name="Averages">Each companion's watched averages: the gauge's entity and each zone's trait with what it includes.</param>
    /// <param name="Reach">Each named trait's bit with what it includes, <paramref name="Words"/> each: a live trait's whole.</param>
    /// <param name="Sources">Where a chunk finds each view's companion: a word of its prefab's link, or one named companion (its place), -1 for none.</param>
    /// <param name="Places">Each companion's place in <paramref name="Companions"/>: where its view is.</param>
    /// <param name="Links">The prefabs' link to their companions (decision 238).</param>
    /// <param name="Live">The companions' live traits.</param>
    internal sealed record Data(
        int Count,
        int Words,
        Entity[] Companions,
        ulong[] Static,
        int[][] Chains,
        (Entity Gauge, ulong[][] Masks)[][] Averages,
        ulong[][] Reach,
        (int Word, int Named)[] Sources,
        IReadOnlyDictionary<Entity, int> Places,
        WordsComponent Links,
        WordsComponent Live
    );

    public TemplateViews(Data data)
    {
        _data = data;
        Current = new ulong[data.Companions.Length * data.Words];
        Flipped = new ulong[Current.Length];
        _last = new ulong[Current.Length];
        _live = new ulong[data.Live.Words];
        // Decision 246's snapshot starts empty: the first evaluation reads every scoped bit as flipped.
        // S1: so does a load, which rebuilds the sim: nothing is missed, a scoped `while` evaluated once more.
        _first = true;
    }

    // S1: what the units were last evaluated against, outside Flecs on purpose: lost on a load, every
    // scoped bit reads as flipped once, never missed.
    private readonly ulong[] _last;
    private bool _first;

    /// <summary>How many views a chunk reads.</summary>
    public int Count => _data.Count;

    /// <summary>Each view's words.</summary>
    public int Words => _data.Words;

    /// <summary>Each companion's view as of the last <see cref="Refresh"/>, <see cref="Words"/> each.</summary>
    public ulong[] Current { get; }

    /// <summary>Each companion's bits that differ from what its units were last evaluated against.</summary>
    public ulong[] Flipped { get; }

    /// <summary>True when the last <see cref="Refresh"/> found a flipped bit.</summary>
    public bool Any { get; private set; }

    /// <summary>The prefabs' link to their companions, which a chunk reads shared.</summary>
    public WordsComponent Links => _data.Links;

    /// <summary>
    /// The place of the companion a view reads for a chunk with this <paramref name="link"/>, -1
    /// where its chain lacks the level (decision 241).
    /// </summary>
    public int Place(int view, ReadOnlySpan<ulong> link)
    {
        var (word, named) = _data.Sources[view];
        if (word < 0)
            return named;
        var companion = new Entity(link[word]);
        return companion.IsNone ? -1 : _data.Places[companion];
    }

    /// <summary>Builds each companion's view from the world, and what flipped since the last evaluation.</summary>
    public void Refresh(World world)
    {
        var words = _data.Words;
        Any = false;
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            var view = Current.AsSpan(c * words, words);
            _data.Static.AsSpan(c * words, words).CopyTo(view);
            // Decision 238: the live traits up its chain, each with what it includes.
            foreach (var level in _data.Chains[c])
            {
                world.GetWords(_data.Companions[level], _data.Live, _live);
                // A named trait's, with what it includes: no threshold's is ever live.
                for (
                    var t = TraitBits.Next(_live, 0);
                    t >= 0 && t < _data.Reach.Length;
                    t = TraitBits.Next(_live, t + 1)
                )
                {
                    Or(view, _data.Reach[t]);
                }
            }
            // Decision 247: its own averages' zones, the template's alone.
            foreach (var (gauge, masks) in _data.Averages[c])
            {
                var zone = world.Get<TemplateAverage>(_data.Companions[c], gauge).Zone;
                if (zone >= 0)
                    Or(view, masks[zone]);
            }
            var flipped = Flipped.AsSpan(c * words, words);
            var last = _last.AsSpan(c * words, words);
            for (var w = 0; w < words; w++)
            {
                flipped[w] = _first ? ulong.MaxValue : view[w] ^ last[w];
                Any |= flipped[w] != 0;
            }
        }
    }

    /// <summary>After the evaluation: its units are evaluated against the current views.</summary>
    public void Settled()
    {
        Current.AsSpan().CopyTo(_last);
        Flipped.AsSpan().Clear();
        _first = false;
        Any = false;
    }

    private static void Or(Span<ulong> into, ReadOnlySpan<ulong> bits)
    {
        for (var w = 0; w < into.Length && w < bits.Length; w++)
            into[w] |= bits[w];
    }
}

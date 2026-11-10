using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// What a condition reads at a template's scope (decisions 238, 246 and 247): each companion's
/// view, its entry's static traits (its prefab's template bits, entries' among them), the live
/// traits up its chain with what they include, and its own averages' zones with what they include;
/// composed on the sim's thread before each evaluation, a few dozen companions, and written with
/// the bits that flipped since the views last evaluated against into the companion's
/// <see cref="Companions.View"/> (decision 268), which a unit's chunk reads up its type's or
/// scope's relationship (decision 255). A named scope's view is one companion for every chunk,
/// read here at its place (decision 267). The units of the prefabs whose companions flipped are
/// evaluated again for the <c>while</c>s reading those bits there (decision 246).
/// </summary>
internal sealed class TemplateViews
{
    private readonly Data _data;
    private readonly ulong[] _live; // S1: one companion's live bits, read and folded; no sim state
    private readonly ulong[] _view; // S1: one companion's view as composed, before it's compared; no sim state
    private readonly ulong[] _both; // S1: one companion's View as written, view then flipped; no sim state

    /// <summary>Where a chunk finds one view: up a relationship, or at one named companion's place.</summary>
    /// <param name="Up">The relationship to the companion (<c>type</c>'s or a relative scope's); null for a named scope.</param>
    /// <param name="Named">A named scope's companion's place in <see cref="Data.Companions"/>, -1 for none or up a relationship.</param>
    internal readonly record struct Source(Relationship? Up, int Named);

    /// <summary>The views' static part, built with the sim from the data.</summary>
    /// <param name="Count">How many scopes the data's conditions read: a chunk's views, in order.</param>
    /// <param name="Words">Each view's words: a prefab's template bits'.</param>
    /// <param name="Companions">Every companion, in the data's order.</param>
    /// <param name="Static">Each companion's entry's template bits, <paramref name="Words"/> each.</param>
    /// <param name="Chains">Each companion's chain, as places in <paramref name="Companions"/>, its own first.</param>
    /// <param name="Averages">Each companion's watched averages: the gauge's entity and each zone's trait with what it includes.</param>
    /// <param name="Reach">Each named trait's bit with what it includes, <paramref name="Words"/> each: a live trait's whole.</param>
    /// <param name="Sources">Where a chunk finds each view.</param>
    /// <param name="View">The companions' views (decision 268).</param>
    /// <param name="Live">The companions' live traits.</param>
    /// <param name="OwnZones">Each companion's own stats' gauges (decision 288): the gauge's entity, its <see cref="GaugeZone"/>'s target, and each zone's trait with what it includes.</param>
    /// <param name="Thresholds">The companions' thresholds on their values (decision 336), its view holding them; none without.</param>
    internal sealed record Data(
        int Count,
        int Words,
        Entity[] Companions,
        ulong[] Static,
        int[][] Chains,
        (Entity Gauge, ulong[][] Masks)[][] Averages,
        ulong[][] Reach,
        Source[] Sources,
        WordsComponent View,
        WordsComponent Live,
        (Entity Gauge, ulong[][] Masks)[][]? OwnZones = null,
        WordsComponent? Thresholds = null
    );

    /// <summary>The views over <paramref name="data"/>, every companion's flipped on the first refresh (decision 246).</summary>
    /// <exception cref="ArgumentException">The View isn't a view then its flips: twice <see cref="Data.Words"/>.</exception>
    public TemplateViews(Data data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.View.Words != 2 * data.Words)
        {
            throw new ArgumentException(
                $"A View holds a view then its flips (decision 268): {2 * data.Words} words, not {data.View.Words}: build the views from the sim's content (SimContent.Views), whose View the Companions registered over the bits' Template words.",
                nameof(data)
            );
        }
        _data = data;
        Current = new ulong[data.Companions.Length * data.Words];
        Flipped = new ulong[Current.Length];
        _last = new ulong[Current.Length];
        _live = new ulong[data.Live.Words];
        _view = new ulong[data.Words];
        _both = new ulong[data.View.Words];
    }

    // What the units were last evaluated against, starting empty (decision 246): between two ticks it
    // equals what its View holds first, so a load can take it from there. Whether they've been
    // evaluated at all is the sim's (SimState.ViewsSettled, decision 386).
    private readonly ulong[] _last;

    /// <summary>How many views a chunk reads.</summary>
    public int Count => _data.Count;

    /// <summary>Each view's words.</summary>
    public int Words => _data.Words;

    /// <summary>
    /// Each companion's view as of the last <see cref="Refresh"/>, <see cref="Words"/> each: what
    /// its <see cref="Companions.View"/> holds first.
    /// </summary>
    public ulong[] Current { get; }

    /// <summary>Each companion's bits that differ from what its units were last evaluated against: its View's second half.</summary>
    public ulong[] Flipped { get; }

    /// <summary>True when the last <see cref="Refresh"/> found a flipped bit.</summary>
    public bool Any { get; private set; }

    /// <summary>The companions' views, which a chunk reads up a relationship.</summary>
    public WordsComponent View => _data.View;

    /// <summary>Where a chunk finds view <paramref name="view"/>.</summary>
    public Source SourceOf(int view) => _data.Sources[view];

    /// <summary>Composes each companion's view from the world, and what flipped since the last evaluation; writes those that changed.</summary>
    /// <param name="world">The world the companions are in.</param>
    /// <param name="first">True when the units were never evaluated against the views: every bit reads as flipped (decision 246).</param>
    public void Refresh(World world, bool first)
    {
        var words = _data.Words;
        Any = false;
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            var view = _view.AsSpan();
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
            // Decision 247: its own averages' zones, the template's alone; its own stats' too (decision 288).
            foreach (var (gauge, masks) in _data.Averages[c])
            {
                var zone = world.Get<TemplateAverage>(_data.Companions[c], gauge).Zone.Index;
                if (zone >= 0)
                    Or(view, masks[zone]);
            }
            foreach (var (gauge, masks) in _data.OwnZones?[c] ?? [])
            {
                var zone = world.Get<GaugeZone>(_data.Companions[c], gauge).Index;
                if (zone >= 0)
                    Or(view, masks[zone]);
            }
            // Decision 336: the thresholds on its value.
            if (_data.Thresholds is { } thresholds)
            {
                world.GetWords(_data.Companions[c], thresholds, _live);
                Or(view, _live);
            }
            var current = Current.AsSpan(c * words, words);
            var flipped = Flipped.AsSpan(c * words, words);
            var last = _last.AsSpan(c * words, words);
            var changed = !view.SequenceEqual(current);
            view.CopyTo(current);
            for (var w = 0; w < words; w++)
            {
                var now = first ? ulong.MaxValue : view[w] ^ last[w];
                changed |= now != flipped[w];
                flipped[w] = now;
                Any |= now != 0;
            }
            if (changed)
                Write(world, c); // most ticks none: a view changes when a template's state does
        }
    }

    /// <summary>
    /// What it keeps, given back from the columns a load wrote (decision 386), between two ticks: each companion's
    /// <see cref="Current"/> and what its units were last evaluated against are its View's first half, and
    /// <see cref="Flipped"/> its second. Writes nothing.
    /// </summary>
    public void Restore(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var words = _data.Words;
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            world.GetWords(_data.Companions[c], _data.View, _both);
            _both.AsSpan(0, words).CopyTo(Current.AsSpan(c * words, words));
            _both.AsSpan(0, words).CopyTo(_last.AsSpan(c * words, words));
            _both.AsSpan(words, words).CopyTo(Flipped.AsSpan(c * words, words));
        }
        Any = false;
    }

    /// <summary>After the evaluation: its units are evaluated against the current views.</summary>
    public void Settled(World world)
    {
        var words = _data.Words;
        Current.AsSpan().CopyTo(_last);
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            var flipped = Flipped.AsSpan(c * words, words);
            if (flipped.IndexOfAnyExcept(0UL) < 0)
                continue;
            flipped.Clear();
            Write(world, c);
        }
        Any = false;
    }

    // A companion's View: its view, then its flipped bits.
    private void Write(World world, int companion)
    {
        var words = _data.Words;
        Current.AsSpan(companion * words, words).CopyTo(_both);
        Flipped.AsSpan(companion * words, words).CopyTo(_both.AsSpan(words));
        world.SetWords(_data.Companions[companion], _data.View, _both);
    }

    private static void Or(Span<ulong> into, ReadOnlySpan<ulong> bits)
    {
        for (var w = 0; w < into.Length && w < bits.Length; w++)
            into[w] |= bits[w];
    }
}

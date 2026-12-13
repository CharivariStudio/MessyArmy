namespace Loum.Presentation.Looks;

/// <summary>
/// How an engine loads a look's resource, now or in the background: the engine's side of a
/// <see cref="LookStore{T}"/>. Implement it to bring looks to an engine other than Godot, whose kit has its own; the
/// store calls it on the engine's main thread only.
/// </summary>
/// <typeparam name="T">What the engine's looks are: Godot's <c>Resource</c>.</typeparam>
/// <remarks>Decision 504: Godot's kit loads each look's <c>.tres</c> through its <c>ResourceLoader</c>.</remarks>
public interface ILookLoader<T>
    where T : class
{
    /// <summary>Loads the look's resource now.</summary>
    /// <param name="id">The look.</param>
    /// <returns>The resource; null when the look has none, or it can't load.</returns>
    T? Load(LookId id);

    /// <summary>Starts loading the look's resource in the background.</summary>
    /// <param name="id">The look.</param>
    /// <returns>False when the load can't start: the look has no resource.</returns>
    bool Start(LookId id);

    /// <summary>How far a load <see cref="Start"/> began has come.</summary>
    /// <param name="id">The look.</param>
    /// <returns>From 0 to 1 while it runs; null once it has ended, done or failed.</returns>
    float? Progress(LookId id);

    /// <summary>Takes what a load <see cref="Start"/> began brought, waiting for it while it still runs.</summary>
    /// <param name="id">The look.</param>
    /// <returns>The resource; null when the load failed.</returns>
    T? Finish(LookId id);

    /// <summary>Waits for the engine's next frame: what a preload waits on between two looks at its loads.</summary>
    /// <returns>Done at the engine's next frame.</returns>
    Task NextFrame();
}

/// <summary>
/// Gives the game's looks, each loaded the first time it's asked for and kept, or beforehand, in the background, for a
/// loading screen. The engine's loading is apart, an <see cref="ILookLoader{T}"/>. A look that can't load, or that's
/// of another type than asked, is reported once and given empty: the game shows nothing there rather than stop, as for
/// an asset slot the artist hasn't set yet. Godot's kit wraps one (<c>LookService</c>); build one only to bring looks
/// to another engine. Use it from the engine's main thread.
/// </summary>
/// <typeparam name="T">What the engine's looks are: Godot's <c>Resource</c>.</typeparam>
/// <remarks>
/// Decision 504; the preload, decision 480. Each look is kept for the store's life, and a later
/// <see cref="Of{TLook}"/> takes a preloaded look whether its load is done or not.
/// </remarks>
/// <param name="loader">The engine's loading.</param>
/// <param name="say">Where a look that's missing, or of another type, is reported, once each.</param>
public sealed class LookStore<T>(ILookLoader<T> loader, Action<string> say)
    where T : class
{
    // Every look asked for and loaded, or given empty: looked up only.
    private readonly Dictionary<LookId, T> _kept = [];

    // The loads a preload started and no one has taken yet: looked up only.
    private readonly HashSet<LookId> _started = [];

    // The looks said already: each said once. Looked up only.
    private readonly HashSet<LookId> _said = [];

    /// <summary>
    /// The look <paramref name="id"/> names, as a <typeparamref name="TLook"/>: kept from before, or taken from a
    /// preload, waiting for it while it still runs, or loaded now and kept. One it can't load is reported once, and an
    /// empty <typeparamref name="TLook"/> kept in its place; one of another type is reported once, and an empty one
    /// given.
    /// </summary>
    /// <typeparam name="TLook">The look's class: its section's, or an entry's own deriving it.</typeparam>
    /// <param name="id">The look, by its section and key.</param>
    /// <returns>The look, or an empty one when it can't be had.</returns>
    /// <exception cref="ArgumentException"><paramref name="id"/> names no look (<c>default</c>).</exception>
    public TLook Of<TLook>(LookId id)
        where TLook : class, T, new()
    {
        Check(id);
        if (!_kept.TryGetValue(id, out var look))
        {
            look = (_started.Remove(id) ? loader.Finish(id) : loader.Load(id)) ?? Missing<TLook>(id);
            _kept.Add(id, look);
        }
        if (look is TLook typed)
            return typed;
        Say(
            id,
            $"`{id}`'s look is a {look.GetType().Name}, not a {typeof(TLook).Name}: write the looks again (Write looks), then build"
        );
        return new TLook();
    }

    /// <summary>
    /// Loads the looks <paramref name="ids"/> name in the background, so that a later <see cref="Of{TLook}"/> gives
    /// each at once: what a loading screen waits on. Those kept or loading already aren't loaded again. One that can't
    /// start is reported, and left for <see cref="Of{TLook}"/>.
    /// </summary>
    /// <param name="ids">The looks.</param>
    /// <param name="progress">
    /// Told how far the loads are, from 0 to 1, the average of theirs, as it grows: a loading screen's bar.
    /// </param>
    /// <returns>Done once every load has ended, its look kept.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ids"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// One of <paramref name="ids"/> names no look (<c>default</c>): none is loaded.
    /// </exception>
    public async Task Preload(IReadOnlyList<LookId> ids, IProgress<float>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(ids);
        foreach (var id in ids)
            Check(id); // before any starts: all or none
        var waiting = new List<LookId>();
        foreach (var id in ids)
        {
            if (_kept.ContainsKey(id) || waiting.Contains(id))
                continue;
            if (_started.Contains(id) || (loader.Start(id) && _started.Add(id)))
                waiting.Add(id);
            else
                Say(id, NoLook(id));
        }

        var reported = -1f;
        while (true)
        {
            var sum = 0f;
            var running = false;
            foreach (var id in waiting)
            {
                // Taken by Of meanwhile, or ended: done.
                if (_started.Contains(id) && loader.Progress(id) is { } done)
                {
                    sum += Math.Clamp(done, 0f, 1f);
                    running = true;
                }
                else
                {
                    sum += 1f;
                }
            }
            var now = waiting.Count == 0 ? 1f : sum / waiting.Count;
            if (now > reported)
            {
                progress?.Report(now);
                reported = now;
            }
            if (!running)
                break;
            await loader.NextFrame();
        }

        foreach (var id in waiting)
        {
            if (!_started.Remove(id))
                continue; // taken by Of meanwhile
            if (loader.Finish(id) is { } look)
                _kept.Add(id, look);
            else
                Say(id, NoLook(id)); // left for Of, which keeps an empty one of the type it's asked for
        }
    }

    private static void Check(LookId id)
    {
        if (!id.IsValid)
        {
            throw new ArgumentException(
                "A look is named by its LookId: LookId.Of(...) of a bake's handle.",
                nameof(id)
            );
        }
    }

    // An empty look of the type asked for, kept in the place of one that can't load: said once.
    private TLook Missing<TLook>(LookId id)
        where TLook : class, T, new()
    {
        Say(id, NoLook(id));
        return new TLook();
    }

    private static string NoLook(LookId id) =>
        $"`{id}` has no look to load: write the looks (Write looks, decision 504), or check its entry is in the data";

    private void Say(LookId id, string message)
    {
        if (_said.Add(id))
            say(message);
    }
}

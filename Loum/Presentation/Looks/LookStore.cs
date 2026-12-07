namespace Loum.Presentation.Looks;

/// <summary>
/// An engine's side of a <see cref="LookStore{T}"/> (decision 504): how a look's resource loads, now or in the
/// background. Godot's kit loads each look's <c>.tres</c> through its <c>ResourceLoader</c>. Called on the engine's main
/// thread only.
/// </summary>
/// <typeparam name="T">What the engine's looks are: Godot's <c>Resource</c>.</typeparam>
public interface ILookLoader<T>
    where T : class
{
    /// <summary>The look's resource, loaded now; null when it has none, or it can't load.</summary>
    T? Load(LookId id);

    /// <summary>The look's resource starting to load in the background; false when it can't start (it has none).</summary>
    bool Start(LookId id);

    /// <summary>How far a load <see cref="Start"/> began has come, from 0 to 1; null once it has ended, done or failed.</summary>
    float? Progress(LookId id);

    /// <summary>What a load <see cref="Start"/> began brought, waited for while it still runs; null when it failed.</summary>
    T? Finish(LookId id);

    /// <summary>Done at the engine's next frame: what a preload waits on between two looks at its loads.</summary>
    Task NextFrame();
}

/// <summary>
/// The looks a presenter asked for (decision 504), the engine's loading apart (<see cref="ILookLoader{T}"/>): each loaded
/// the first time it's asked for (<see cref="Of{TLook}"/>) and kept for the store's life, or loaded beforehand in the
/// background for a loading screen (<see cref="Preload"/>, decision 480), a later <see cref="Of{TLook}"/> taking it
/// whether its load is done or not. A look with no resource, or of another type than asked, is said once and given
/// empty: the presenter shows nothing there rather than stop, as for an asset slot the artist hasn't set yet. Godot's
/// kit wraps one (<c>LookService</c>). The engine's main thread only.
/// </summary>
/// <param name="loader">The engine's loading.</param>
/// <param name="say">Where a look that's missing, or of another type, is said, once each.</param>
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
    /// The look <paramref name="id"/> names, as a <typeparamref name="TLook"/>: kept from before, or taken from a preload
    /// (waited for while it runs), or loaded now and kept. One it can't load is said once, and an empty
    /// <typeparamref name="TLook"/> kept in its place; one of another type is said once, and an empty one given.
    /// </summary>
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
    /// The looks <paramref name="ids"/> name loaded in the background, those not kept or loading already, the task done
    /// once every one has ended, kept then, its progress reported as it grows, the average of theirs, up to 1. One that
    /// can't start is said, and left for <see cref="Of{TLook}"/>.
    /// </summary>
    /// <exception cref="ArgumentException">One of <paramref name="ids"/> names no look (<c>default</c>).</exception>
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

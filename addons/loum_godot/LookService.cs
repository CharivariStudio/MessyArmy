using System.Diagnostics.CodeAnalysis;
using Godot;
using Loum.Presentation.Looks;

namespace Loum.GodotKit;

/// <summary>
/// The looks a presenter reads (decision 504): each entry's look resource, the class Write looks generates for its
/// section, by its <see cref="LookId"/>. A node takes it by <c>[Inject]</c>, bound in the game's composition to the
/// service Write looks writes (Messy's <c>MessyLooks</c>), whose typed <c>Of</c>s read it by the bake's handle:
/// <c>looks.Of(Buildings.Warehouse)</c> is a <c>BuildingLook</c>. The one place a mod's looks built in memory, or a test's
/// own, would change (decision 107). Godot's main thread only.
/// </summary>
/// <example>
/// A building's look read by its handle, its prefab put in the scene:
/// <code source="Docs/Presenter/Snippets/Kit/Looks.cs" region="Of" lang="csharp"/>
/// </example>
public interface ILooks
{
    /// <summary>
    /// The look <paramref name="id"/> names, as a <typeparamref name="T"/>: loaded the first time it's asked for, kept
    /// after. One that's missing, or of another type, is said once and given empty: its slots unset, as an artist's not
    /// set yet.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="id"/> names no look (<c>default</c>).</exception>
    [SuppressMessage(
        "Naming",
        "CA1716",
        Justification = "Decision 504 names it: `looks.Of(Buildings.Warehouse)`. Of is a Visual Basic keyword, and no Visual Basic consumes the kit."
    )]
    T Of<T>(LookId id)
        where T : Resource, new();

    /// <summary>
    /// The looks <paramref name="ids"/> name loaded in the background (decision 480), their progress reported, so that a
    /// later <see cref="Of{T}"/> takes each at once: what a loading screen waits on.
    /// </summary>
    /// <exception cref="ArgumentException">One of <paramref name="ids"/> names no look (<c>default</c>).</exception>
    Task Preload(IReadOnlyList<LookId> ids, IProgress<float>? progress = null);
}

/// <summary>
/// The kit's <see cref="ILooks"/> on Godot's resources (decision 504): each look the <c>.tres</c> at
/// <c>&lt;folder&gt;/&lt;section&gt;/&lt;key&gt;.tres</c>, loaded through <c>ResourceLoader</c> when first asked for and
/// kept (Loum's <see cref="LookStore{T}"/>), or beforehand on Godot's loader threads, the game's scripts warmed up first
/// as the scenes' are (<see cref="ScriptWarmup"/>, #240). A game derives it once, naming its looks' folder: the service
/// Write looks writes does. What can't load is said in Godot's output, once.
/// </summary>
public abstract class LookService : ILooks
{
    private readonly LookStore<Resource> _store;

    /// <summary>The looks under <paramref name="folder"/>, a <c>res://</c> path.</summary>
    protected LookService(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        _store = new LookStore<Resource>(
            new Loader(folder.TrimEnd('/')),
            message => GD.PushError($"[Looks] {message}")
        );
    }

    /// <inheritdoc/>
    public T Of<T>(LookId id)
        where T : Resource, new() => _store.Of<T>(id);

    /// <inheritdoc/>
    public Task Preload(IReadOnlyList<LookId> ids, IProgress<float>? progress = null)
    {
        // Before any load on Godot's loader threads: they then only read GodotSharp's cache of native bases (#240).
        ScriptWarmup.Run(typeof(LookService).Assembly);
        return _store.Preload(ids, progress);
    }

    // Godot's loading of a look: its `.tres`, now or on the loader threads, checked once a frame.
    private sealed class Loader(string folder) : ILookLoader<Resource>
    {
        private readonly SceneTree? _tree = Engine.GetMainLoop() as SceneTree;

        public Resource? Load(LookId id) =>
            ResourceLoader.Exists(PathOf(id)) ? ResourceLoader.Load<Resource>(PathOf(id)) : null;

        // Never without a scene tree, whose frames a preload waits on: what it asks is loaded when asked for then.
        public bool Start(LookId id) =>
            _tree is not null
            && ResourceLoader.Exists(PathOf(id))
            && ResourceLoader.LoadThreadedRequest(PathOf(id), nameof(Resource), useSubThreads: true) == Error.Ok;

        public float? Progress(LookId id)
        {
            var done = new Godot.Collections.Array();
            return ResourceLoader.LoadThreadedGetStatus(PathOf(id), done) is ResourceLoader.ThreadLoadStatus.InProgress
                ? done.Count > 0
                    ? (float)done[0]
                    : 0f
                : null;
        }

        public Resource? Finish(LookId id) => ResourceLoader.LoadThreadedGet(PathOf(id));

        public async Task NextFrame()
        {
            if (_tree is not null)
                await _tree.ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
        }

        private string PathOf(LookId id) => $"{folder}/{id.Section}/{id.Key}.tres";
    }
}

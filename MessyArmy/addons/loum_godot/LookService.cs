using System.Diagnostics.CodeAnalysis;
using Godot;
using Loum.Presentation.Looks;

namespace Loum.GodotKit;

/// <summary>
/// What each entry of the game's data shows on screen: its look, a Godot resource with a slot per thing it shows (a
/// building's name, icon, scene). A value the data writes is the data's, read-only in Godot's inspector; an asset the
/// data leaves out is set there by the artist. A node takes it by <c>[Inject]</c> and reads an entry's look by the
/// entry's handle, through the typed <c>Of</c> the game's generated looks add: <c>looks.Of(Buildings.Warehouse)</c> is
/// a <c>BuildingLook</c>. Use it from Godot's main thread only.
/// </summary>
/// <remarks>
/// Decision 504: each look is the class Write looks generates for its section, read by its <see cref="LookId"/>.
/// Bound in the game's composition to the service Write looks writes (Messy's <c>MessyLooks</c>), beside which it
/// writes the typed <c>Of</c>s, extensions of this interface reading a look by the bake's handle. The one place a
/// mod's looks built in memory, or a test's own, would change (decision 107).
/// </remarks>
/// <example>
/// A building's look read by its handle, its prefab put in the scene:
/// <code source="Docs/Presenter/Snippets/Kit/Looks.cs" region="Of" lang="csharp"/>
/// </example>
public interface ILooks
{
    /// <summary>
    /// The look <paramref name="id"/> names, as its section's class <typeparamref name="T"/>: loaded the first time
    /// it's asked for, kept after. One that's missing, or of another class, is reported once and given empty, its slots
    /// unset as an artist's not set yet: the game never stops on a look. A game reads it by the entry's handle, through
    /// the typed <c>Of</c> its generated looks add, rather than by id.
    /// </summary>
    /// <typeparam name="T">
    /// The look's class, which the editor's Write looks generated: its section's, or an entry's own deriving it.
    /// </typeparam>
    /// <param name="id">The look, by its section and key.</param>
    /// <exception cref="ArgumentException"><paramref name="id"/> names no look (<c>default</c>).</exception>
    [SuppressMessage(
        "Naming",
        "CA1716",
        Justification = "Decision 504 names it: `looks.Of(Buildings.Warehouse)`. Of is a Visual Basic keyword, and no Visual Basic consumes the kit."
    )]
    T Of<T>(LookId id)
        where T : Resource, new();

    /// <summary>
    /// Loads the looks <paramref name="ids"/> name in the background, so that a later <see cref="Of{T}"/> gives each at
    /// once: what a loading screen waits on before the scene that shows them.
    /// </summary>
    /// <remarks>Decision 480.</remarks>
    /// <param name="ids">The looks: a section's whole set, as the game's generated looks list it, or any.</param>
    /// <param name="progress">Told how far the loads are, from 0 to 1: a loading screen's bar.</param>
    /// <returns>Done once every look has loaded, or failed to and been reported.</returns>
    /// <exception cref="ArgumentException">One of <paramref name="ids"/> names no look (<c>default</c>).</exception>
    Task Preload(IReadOnlyList<LookId> ids, IProgress<float>? progress = null);
}

/// <summary>
/// The kit's <see cref="ILooks"/>, reading each look from its Godot resource under one folder: loaded the first time
/// it's asked for and kept, or beforehand, in the background, by <see cref="Preload"/>. A game doesn't derive it by
/// hand: the looks service the editor's Write looks generates derives it, naming the game's looks folder. A look that
/// can't load is reported once in Godot's output.
/// </summary>
/// <remarks>
/// Decision 504. Each look is the <c>.tres</c> at <c>&lt;folder&gt;/&lt;section&gt;/&lt;key&gt;.tres</c>, loaded
/// through <c>ResourceLoader</c> and kept by Loum's <see cref="LookStore{T}"/>; a preload loads on Godot's loader
/// threads, the game's scripts warmed up first as the scenes' are (<c>ScriptWarmup</c>, #240).
/// </remarks>
public abstract class LookService : ILooks
{
    private readonly LookStore<Resource> _store;

    /// <summary>Reads the looks under <paramref name="folder"/>, the folder Write looks writes them into.</summary>
    /// <param name="folder">The looks' folder, a <c>res://</c> path.</param>
    /// <exception cref="ArgumentNullException"><paramref name="folder"/> is null.</exception>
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

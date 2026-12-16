using System.Diagnostics.CodeAnalysis;
using Godot;
using Loum.Presentation;
using Loum.Presentation.Scenes;

namespace Loum.GodotKit;

/// <summary>
/// The scenes on Godot, a set loaded and unloaded by key (decision 483): a key's name is the scene's path,
/// <c>res://</c> or <c>uid://</c> (a uid survives the scene's moving), loaded on Godot's loader threads (its
/// dependencies on sub threads) while the game renders on, instantiated on the main thread. A scene goes under
/// <c>Scenes/World</c>, in the root's canvas (the game's camera moves it), or <c>Scenes/Overlay</c>, a canvas layer fixed
/// on screen, inside a node of its own named after its key's last part, its holder, added to the layer when the scene's
/// asked for: the scenes stack in the order they were asked for, whenever each arrives. <see cref="Switch"/> only
/// reports its progress: a loading screen is the caller's.
/// </summary>
/// <remarks>
/// Every call starts at once, beside the others: a caller wanting one after another awaits. What a call means is fixed
/// when it's made: a key whose <see cref="Load"/> is pending is refused again; an <see cref="Unload"/> of a scene still
/// loading drops it, freed when it arrives instead of shown; and a scene takes its place in its layer by its call, not by
/// when its load ends, so the overlays stack in the order they were asked for. A change shows at a frame's start, never
/// inside a physics callback. The service's own nodes are added to the tree's root on Godot's next frame (decision 477:
/// a service that needs nodes isn't one). It lives as long as the game. Godot's main thread only.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA1001",
    Justification = "Its nodes belong to Godot's scene tree, which frees them; the service lives as long as the game."
)]
internal sealed class SceneService : ISceneService
{
    private readonly SceneTree? _tree = Engine.GetMainLoop() as SceneTree;
    private readonly Node _scenes = new() { Name = "Scenes" };
    private readonly Node _world = new() { Name = "World" };
    private readonly CanvasLayer _overlay = new() { Name = "Overlay", Layer = 10 };

    // Every scene asked for and not unloaded, loading or shown, in the order asked.
    private readonly List<Entry> _entries = [];

    // The shown ones' keys, in the same order: Loaded, kept beside _entries.
    private readonly List<SceneKey> _loaded = [];

    // Loads asked by Preload, not taken yet: Load or Switch take one, finished or not, so none is left behind.
    private readonly Dictionary<string, Task<PackedScene?>> _loads = [];

    /// <summary>
    /// Its nodes, added to the tree on the next frame (the tree may be busy making a node); the game's scripts loaded
    /// first, on the main thread (<see cref="ScriptWarmup"/>).
    /// </summary>
    public SceneService()
    {
        // Before any load on Godot's loader threads: they then only read GodotSharp's cache of native bases (#240).
        ScriptWarmup.Run(typeof(SceneService).Assembly);
        Loaded = _loaded.AsReadOnly(); // live, and a caller can't cast it back to the list and write to it
        _scenes.AddChild(_world);
        _scenes.AddChild(_overlay);
        if (_tree is null)
            GD.PrintErr("[Scenes] no scene tree: no scene is shown.");
        else
            _tree.Root.CallDeferred(Node.MethodName.AddChild, _scenes);
    }

    /// <inheritdoc/>
    public IReadOnlyList<SceneKey> Loaded { get; }

    /// <inheritdoc/>
    public bool TryGet<T>(SceneKey scene, [NotNullWhen(true)] out T? root)
        where T : class
    {
        Check(scene);
        // A root that freed itself (or was freed elsewhere) isn't handed back: its first use would throw.
        root =
            Find(scene)?.Node is { } node && GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion()
                ? node as T
                : null;
        return root is not null;
    }

    /// <inheritdoc/>
    public Task Preload(SceneKey scene, IProgress<float>? progress = null)
    {
        Check(scene);
        if (!_loads.TryGetValue(scene.Name, out var loading))
        {
            loading = Get(scene.Name, progress);
            _loads[scene.Name] = loading;
        }

        return loading;
    }

    /// <inheritdoc/>
    public Task<bool> Load(SceneKey scene, SceneLayer layer, IProgress<float>? progress = null) =>
        Switch([(scene, layer)], [], progress);

    /// <inheritdoc/>
    public Task<bool> Unload(SceneKey scene)
    {
        Check(scene);
        if (Find(scene) is not { } entry)
            return Task.FromResult(false);
        Forget(entry); // its key free from now on; a load still running frees what it brings
        return Leave(entry);
    }

    /// <inheritdoc/>
    public Task<bool> Switch(
        IReadOnlyList<(SceneKey Scene, SceneLayer Layer)> load,
        IReadOnlyList<SceneKey> unload,
        IProgress<float>? progress = null
    )
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(unload);
        for (var i = 0; i < load.Count; i++)
        {
            var (scene, layer) = load[i];
            Check(scene);
            _ = Container(layer);

            // Twice, it would be shown twice and unloaded once; in unload too, shown then taken away at once.
            if (
                load.AsValueEnumerable().Take(i).Any(earlier => earlier.Scene == scene)
                || unload.AsValueEnumerable().Contains(scene)
            )
            {
                throw new ArgumentException(
                    $"{scene.Name} is named twice: a switch loads a scene once, and doesn't unload what it loads.",
                    nameof(load)
                );
            }
        }

        for (var i = 0; i < unload.Count; i++)
        {
            var scene = unload[i];
            Check(scene);
            if (unload.AsValueEnumerable().Take(i).Contains(scene))
            {
                throw new ArgumentException(
                    $"{scene.Name} is named twice: a switch unloads a scene once.",
                    nameof(unload)
                );
            }
        }

        foreach (var (scene, _) in load)
        {
            if (Find(scene) is not null)
            {
                GD.PrintErr($"[Scenes] {scene.Name} is loaded already, or loading: unload it first; nothing changed");
                return Task.FromResult(false);
            }
        }

        // Their places taken now, in the order given, so a call made meanwhile sees them: each holder in its layer at
        // once, an empty node, so the scenes stack in the order of the calls whenever each arrives.
        var entries = new Entry[load.Count];
        for (var i = 0; i < entries.Length; i++)
        {
            var (scene, layer) = load[i];
            var holder = new Node { Name = scene.Name.GetFile().GetBaseName() };
            Container(layer).AddChild(holder);
            entries[i] = new Entry(scene, holder);
            _entries.Add(entries[i]);
        }

        return Swap(entries, unload, progress);
    }

    // An Unload's scene gone at a frame's start, with its holder; a scene still loading is freed when it arrives.
    private async Task<bool> Leave(Entry entry)
    {
        await NextFrame();
        Free(entry.Holder);
        return true;
    }

    // A Switch's scenes (a Load's one), their places taken, loaded at once, then shown and the old ones unloaded at the
    // same frame's start; none shown when one couldn't load. True when every one is shown: false too when one was
    // unloaded while it loaded, the rest switched all the same.
    private async Task<bool> Swap(Entry[] entries, IReadOnlyList<SceneKey> unload, IProgress<float>? progress)
    {
        // Every new scene loading at once, the bar the average of their parts; a single one (a Load's) reports
        // straight to it, not through a SharedProgress part, which posts its reports through the main thread's context,
        // so after the load is done.
        var shared = entries.Length > 1 && progress is not null ? new SharedProgress(progress.Report) : null;
        var parts = new IProgress<float>?[entries.Length];
        for (var i = 0; i < parts.Length; i++)
            parts[i] = shared is null ? progress : shared.Part();
        var taking = new Task<Node?>[entries.Length];
        for (var i = 0; i < taking.Length; i++)
            taking[i] = Take(entries[i].Scene, parts[i]);
        var made = await Task.WhenAll(taking);
        await NextFrame();

        // All or none: one that couldn't load leaves the old scenes as they were.
        if (Array.IndexOf(made, null) >= 0)
        {
            for (var i = 0; i < entries.Length; i++)
            {
                _entries.Remove(entries[i]);
                Free(entries[i].Holder);
                Free(made[i]);
            }

            return false; // said by Take
        }

        var shown = true;
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i].Dropped)
            {
                Free(made[i]); // unloaded while it loaded: not shown
                shown = false;
            }
            else
            {
                Show(entries[i], made[i]!); // !: none is null, checked above
            }
        }
        foreach (var scene in unload)
        {
            if (Find(scene) is { } old)
            {
                Forget(old);
                Free(old.Holder);
            }
            else
            {
                GD.PushWarning($"[Scenes] {scene.Name} wasn't loaded: nothing to unload");
            }
        }

        return shown;
    }

    private static void Check(SceneKey scene)
    {
        if (!scene.IsValid)
        {
            throw new ArgumentException(
                "A scene is named by its key: pass one of the game's SceneKeys.",
                nameof(scene)
            );
        }
    }

    private Node Container(SceneLayer layer) =>
        layer switch
        {
            SceneLayer.World => _world,
            SceneLayer.Overlay => _overlay,
            _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, "A scene goes to World or Overlay."),
        };

    // The scene asked for and not unloaded, loading or shown; null when none.
    private Entry? Find(SceneKey scene) => _entries.AsValueEnumerable().FirstOrDefault(entry => entry.Scene == scene);

    // Into its holder, which keeps its place in its layer; in Loaded after every scene asked before it and shown.
    private void Show(Entry entry, Node node)
    {
        var listed = _entries
            .AsValueEnumerable()
            .TakeWhile(other => !ReferenceEquals(other, entry))
            .Count(other => other.Node is not null);

        entry.Holder.AddChild(node);
        entry.Node = node;
        _loaded.Insert(listed, entry.Scene);
    }

    // Out of the scenes asked for, and of Loaded when it was shown; a load still running frees what it brings.
    private void Forget(Entry entry)
    {
        _entries.Remove(entry);
        entry.Dropped = true;
        if (entry.Node is not null)
            _loaded.Remove(entry.Scene);
    }

    // Out of the tree at once, so the next scene never meets it (two cameras, a name taken twice), then freed at the
    // frame's end; nothing for none, or for one freed already (a holder an Unload freed, then its failed switch).
    private static void Free(Node? node)
    {
        if (node is null || !GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion())
            return;
        node.GetParent()?.RemoveChild(node);
        node.QueueFree();
    }

    // The next frame's start: a change of the tree there, never inside a physics callback.
    private async Task NextFrame()
    {
        if (_tree is not null)
            await _tree.ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
    }

    // The scene instantiated, from a Preload before (taken, finished or not) or loaded now; null, said, when it can't
    // load or instantiate.
    private async Task<Node?> Take(SceneKey scene, IProgress<float>? progress)
    {
        PackedScene? packed;
        if (_loads.Remove(scene.Name, out var loading))
        {
            packed = await loading;
            progress?.Report(1f);
        }
        else
        {
            packed = await Get(scene.Name, progress);
        }

        if (packed?.Instantiate() is { } node)
            return node;
        if (packed is not null)
            GD.PrintErr($"[Scenes] couldn't instantiate {scene.Name}");
        return null;
    }

    // The scene loaded on Godot's loader threads, checked once a frame, its progress reported as it changes, up to 1;
    // null, said, when it can't load.
    private async Task<PackedScene?> Get(string path, IProgress<float>? progress)
    {
        if (_tree is null)
            return null; // said by the constructor
        if (ResourceLoader.LoadThreadedRequest(path, nameof(PackedScene), useSubThreads: true) != Error.Ok)
        {
            GD.PrintErr($"[Scenes] couldn't start loading {path}");
            return null;
        }

        var done = new Godot.Collections.Array();
        var reported = -1f;
        while (ResourceLoader.LoadThreadedGetStatus(path, done) is ResourceLoader.ThreadLoadStatus.InProgress)
        {
            var now = done.Count > 0 ? (float)done[0] : 0f;
            if (now > reported)
            {
                progress?.Report(now);
                reported = now;
            }

            await _tree.ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
        }

        if (ResourceLoader.LoadThreadedGet(path) is PackedScene packed)
        {
            progress?.Report(1f);
            return packed;
        }

        GD.PrintErr($"[Scenes] couldn't load {path}");
        return null;
    }

    // A scene asked for: its key, its holder in its layer, its node once shown; dropped when unloaded before it arrived.
    private sealed class Entry(SceneKey scene, Node holder)
    {
        public SceneKey Scene { get; } = scene;

        public Node Holder { get; } = holder;

        public Node? Node { get; set; }

        public bool Dropped { get; set; }
    }
}

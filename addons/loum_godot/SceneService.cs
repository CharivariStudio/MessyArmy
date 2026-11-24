using Godot;
using Loum.Presentation.Scenes;

namespace Loum.GodotKit;

/// <summary>
/// The scenes on Godot: a key's name is the scene's path, <c>res://</c> or <c>uid://</c> (a uid survives the scene's
/// moving), loaded on Godot's loader threads (its dependencies on sub threads), instantiated on the main thread.
/// <see cref="Replace"/> and <see cref="Add"/> take effect one after another in the order they're called, each at the
/// start of a frame (never inside a physics callback); <see cref="Preload"/> runs beside them. The main scene lives
/// under <c>Scenes/Scene</c>; the added ones under <c>Scenes/World</c>, beside it in the same canvas (its camera
/// moves them), or <c>Scenes/Overlay</c>, a canvas layer over everything, fixed on screen; <see cref="Unload"/> removes
/// an added scene by its key. The service's own nodes,
/// added to the tree's root on Godot's next frame (decision 477: a service that needs nodes isn't one). It lives as
/// long as the game. Godot's main thread only.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Reliability",
    "CA1001",
    Justification = "Its nodes belong to Godot's scene tree, which frees them; the service lives as long as the game."
)]
internal sealed class SceneService : ISceneService
{
    private readonly SceneTree? _tree = Engine.GetMainLoop() as SceneTree;
    private readonly Node _scenes = new() { Name = "Scenes" };
    private readonly Node _main = new() { Name = "Scene" };
    private readonly Node _world = new() { Name = "World" };
    private readonly CanvasLayer _overlay = new() { Name = "Overlay", Layer = 10 };

    // The metadata an added scene's root holds its key in.
    private static readonly StringName SceneMeta = "loum_scene";

    // Loads asked by Preload, not taken yet: Replace or Add take one, finished or not, so none is left behind.
    private readonly Dictionary<string, Task<PackedScene?>> _loads = [];

    // The last Replace or Add asked: the next one starts once it's done.
    private Task _last = Task.CompletedTask;

    /// <summary>
    /// Its nodes, added to the tree on the next frame (the tree may be busy making a node); the game's scripts loaded
    /// first, on the main thread (<see cref="ScriptWarmup"/>).
    /// </summary>
    public SceneService()
    {
        // Before any load on Godot's loader threads: they then only read GodotSharp's cache of native bases (#240).
        ScriptWarmup.Run(typeof(SceneService).Assembly);
        _scenes.AddChild(_main);
        _scenes.AddChild(_world);
        _scenes.AddChild(_overlay);
        if (_tree is null)
            GD.PrintErr("[Scenes] no scene tree: no scene is shown.");
        else
            _tree.Root.CallDeferred(Node.MethodName.AddChild, _scenes);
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
    public Task<bool> Replace(SceneKey scene, IProgress<float>? progress = null)
    {
        Check(scene);
        return InTurn(async () =>
        {
            if (await Take(scene, progress) is not { } node)
                return false; // said by Take; the current scenes stay
            Clear(_overlay);
            Clear(_world);
            Clear(_main);
            _main.AddChild(node);
            return true;
        });
    }

    /// <inheritdoc/>
    public Task<IAddedScene> Add(
        SceneKey scene,
        SceneLayer layer = SceneLayer.Overlay,
        IProgress<float>? progress = null
    )
    {
        Check(scene);
        var container = layer switch
        {
            SceneLayer.World => _world,
            SceneLayer.Overlay => (Node)_overlay,
            _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, "A scene is added to World or Overlay."),
        };
        return InTurn<IAddedScene>(async () =>
        {
            if (await Take(scene, progress) is not { } node)
                return new AddedScene(scene, null); // said by Take; a handle that does nothing
            node.SetMeta(SceneMeta, scene.Name); // what Unload finds it by
            container.AddChild(node);
            return new AddedScene(scene, node);
        });
    }

    /// <inheritdoc/>
    public Task<bool> Unload(SceneKey scene)
    {
        Check(scene);
        return InTurn(() =>
        {
            var removed = false;
            foreach (var container in (ReadOnlySpan<Node>)[_world, _overlay])
            {
                foreach (var added in container.GetChildren())
                {
                    if (added.GetMeta(SceneMeta, "").AsString() != scene.Name)
                        continue;
                    container.RemoveChild(added);
                    added.QueueFree();
                    removed = true;
                }
            }

            return Task.FromResult(removed);
        });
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

    // After the call before it, at the start of a frame: the calls take effect in order, outside physics callbacks.
    private Task<T> InTurn<T>(Func<Task<T>> act)
    {
        var turn = After(_last, act);
        _last = turn;
        return turn;
    }

    private async Task<T> After<T>(Task previous, Func<Task<T>> act)
    {
        await Task.WhenAny(previous); // done, however it ended
        if (_tree is not null)
            await _tree.ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
        return await act();
    }

    // The scene instantiated, from a Preload before (taken, finished or not) or loaded now; null, said, when it can't
    // load or instantiate. Nothing is cleared before this succeeds.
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

    // Out of the tree at once, so the next scene never meets the old one (two cameras, a name taken twice), then
    // freed at the frame's end.
    private static void Clear(Node container)
    {
        foreach (var old in container.GetChildren())
        {
            container.RemoveChild(old);
            old.QueueFree();
        }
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

    // A scene added over the main one: disposing it takes its node out of the tree at once and frees it, once; a
    // Replace that freed it already leaves it nothing to do.
    private sealed class AddedScene(SceneKey scene, Node? node) : IAddedScene
    {
        private Node? _node = node;

        public SceneKey Scene { get; } = scene;

        public bool Added { get; } = node is not null;

        public void Dispose()
        {
            if (_node is not null && GodotObject.IsInstanceValid(_node))
            {
                _node.GetParent()?.RemoveChild(_node);
                _node.QueueFree();
            }

            _node = null;
        }
    }
}

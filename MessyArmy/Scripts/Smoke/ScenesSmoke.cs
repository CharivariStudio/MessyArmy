using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Loum.Presentation.Console;
using Loum.Presentation.Scenes;

namespace Messy.Presenter;

/// <summary>
/// The scenes' smoke run (#246, decision 483), local only like the game's: the game's start through the scene service,
/// from the real Bootstrap to the game. <c>./godot --headless --path . res://Messy/Presenter/ScenesSmoke.tscn</c>
/// starts the Bootstrap as its child, waits for the loading screen, the console and the menu, checks a second Load of a
/// loaded key refused, a scene that can't load (alone, then in a switch) leaving the scenes as they were, and a switch
/// naming a scene twice thrown, then types the console's <c>play</c> (the menu's Play button there and pressable):
/// the loading screen shown, a second <c>play</c> refused while it starts, then the game in, the menu out, the screen
/// hidden, the first answered done and <c>play</c> gone with the menu; then leaves the game, its scene unloaded, and
/// with <c>-- --worker</c>, the sim on a thread of its own, that thread gone with it (#404). Exits 0, or 1 saying what
/// failed. A missing scene's errors in the output are its own.
/// </summary>
public sealed partial class ScenesSmoke : Node
{
    // At most this long for a step to come, in milliseconds: a run that hangs checks nothing. Time, not frames:
    // headless frames run uncapped, so a few hundred can pass before a cold load ends.
    private const ulong MostTime = 30_000;

    // A scene that doesn't exist: its loads must fail and change nothing.
    private static readonly SceneKey Missing = new("res://Messy/Presenter/NoSuchScene.tscn");

    // The name a session's sim worker thread carries, as Linux lists it (15 characters, its limit).
    private const string WorkerName = "Loum sim worker";

    [Inject]
    internal ISceneService SceneService { get; set; } = null!; // !: filled by the composition, in the constructor

    [Inject]
    internal IConsole Console { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <inheritdoc/>
    public override void _Ready() => _ = Run();

    // Never faulted: whatever fails inside is caught and said.
    private async Task Run()
    {
        var held = false;
        try
        {
            held = await Check();
        }
        catch (Exception error) // whatever failed, the run ends, saying it: a smoke run that hangs checks nothing
        {
            GD.PrintErr($"smoke: {error}");
        }
        GD.Print($"smoke: {(held ? "ok" : "FAILED")}");
        GetTree().Quit(held ? 0 : 1);
    }

    private async Task<bool> Check()
    {
        if (!Provided())
            return false;

        var bootstrap = GD.Load<PackedScene>("res://Messy/Presenter/Bootstrap.tscn").Instantiate();
        AddChild(bootstrap);

        // The start: the loading screen, the console and the menu loaded in that order, the screen hidden, the
        // Bootstrap gone.
        SceneKey[] started = [MessyScenes.Loading, KitScenes.Console, MessyScenes.MainMenu];
        if (
            !await Until(
                () => !IsInstanceValid(bootstrap) && Is(started) && Screen() is { Visible: false },
                "the Bootstrap's start"
            )
        )
        {
            return false;
        }
        GD.Print("smoke: the start loaded the loading screen, the console and the menu, then hid the screen");

        if (await SceneService.Load(MessyScenes.MainMenu, SceneLayer.Overlay) || !Is(started))
        {
            GD.PrintErr("smoke: a second Load of the menu wasn't refused, or changed the scenes");
            return false;
        }
        if (await SceneService.Load(Missing, SceneLayer.Overlay) || !Is(started))
        {
            GD.PrintErr("smoke: a scene that can't load was shown, or changed the scenes");
            return false;
        }
        if (await SceneService.Switch([(Missing, SceneLayer.World)], [MessyScenes.MainMenu]) || !Is(started))
        {
            GD.PrintErr("smoke: a switch to a scene that can't load wasn't all or none");
            return false;
        }
        var holders = Holders();
        if (
            !await Thrown(() => SceneService.Switch([(Missing, SceneLayer.World), (Missing, SceneLayer.Overlay)], []))
            || Holders() != holders
            || !Is(started)
        )
        {
            GD.PrintErr("smoke: a switch naming a scene twice didn't throw, or changed something before it did");
            return false;
        }
        GD.Print("smoke: a second Load refused, a missing scene changing nothing, a scene named twice thrown");

        // Play, typed: the screen shown at once, then the game in and the menu out at the same frame, the screen
        // hidden.
        if (
            !SceneService.TryGet<MainMenu>(MessyScenes.MainMenu, out var menu)
            || menu.GetNodeOrNull<Button>("Center/Buttons/Play") is not { Disabled: false, Visible: true }
        )
        {
            GD.PrintErr("smoke: no menu, or no Play button a player can press in it");
            return false;
        }
        var typed = Console.Submit("play").AsTask();
        if (Screen() is not { Visible: true })
        {
            GD.PrintErr("smoke: play didn't show the loading screen");
            return false;
        }
        if (!await Answered("play", ConsoleStatus.Failed, "starting already"))
        {
            GD.PrintErr("smoke: a second play while the game starts wasn't refused");
            return false;
        }
        SceneKey[] played = [MessyScenes.Loading, KitScenes.Console, MessyScenes.Game];
        if (!await Until(() => Is(played) && Screen() is { Visible: false }, "the game after Play"))
            return false;
        if ((IsInstanceValid(menu) && menu.IsInsideTree()) || !SceneService.TryGet<Node>(MessyScenes.Game, out _))
        {
            GD.PrintErr("smoke: after Play the menu's node stayed in the tree, or the game's isn't shown");
            return false;
        }
        if (await typed != ConsoleStatus.Done || !await Answered("play", ConsoleStatus.Failed, "unknown command"))
        {
            GD.PrintErr("smoke: play wasn't answered done, or it's still there with the menu gone");
            return false;
        }
        GD.Print(
            "smoke: play showed the loading screen, refused a second, then the game in place of the menu, the screen"
                + " hidden, and play went with the menu"
        );
        return await Left();
    }

    // Leaving the game (#404): its scene unloaded, its host's session disposed, and with the sim on a worker
    // (`-- --worker`) the worker's thread, there while the game played, gone with it. Threads are counted by their name
    // on Linux alone, which lists them; elsewhere only the unload is checked, said so.
    private async Task<bool> Left()
    {
        var worker = OS.GetCmdlineUserArgs().AsSpan().Contains("--worker");
        var counted = WorkerThreads() >= 0;
        if (counted && !await Until(() => WorkerThreads() == (worker ? 1 : 0), "the game's worker thread"))
            return false;
        if (!await SceneService.Unload(MessyScenes.Game) || SceneService.TryGet<Node>(MessyScenes.Game, out _))
        {
            GD.PrintErr("smoke: the game's scene didn't unload");
            return false;
        }
        // A thread joined may linger in the system's list a moment after: frames on until it's gone, MostTime at most.
        if (counted && !await Until(() => WorkerThreads() == 0, "the sim worker thread's end"))
            return false;
        GD.Print(
            counted
                ? $"smoke: the game left, its sim {(worker ? "worker's thread joined" : "on the main thread")}, no worker thread left"
                : "smoke: the game left; its threads aren't counted on this system"
        );
        return true;
    }

    // The threads named as a session's sim worker, from /proc on Linux; -1 elsewhere, which lists none by name.
    private static int WorkerThreads()
    {
        if (!OperatingSystem.IsLinux())
            return -1;
        var count = 0;
        foreach (var task in Directory.GetDirectories("/proc/self/task"))
        {
            try
            {
                if (File.ReadAllText(Path.Combine(task, "comm")).TrimEnd('\n') == WorkerName)
                    count++;
            }
            catch (IOException) // a thread gone meanwhile
            {
                // Not counted: it ended.
            }
        }
        return count;
    }

    // Whether the typed line was answered with this status, its answer saying this: which failure, not just any.
    private async Task<bool> Answered(string line, ConsoleStatus status, string says) =>
        await Console.Submit(line) == status && Console.Log.Last?.Text.Contains(says, StringComparison.Ordinal) == true;

    // The loading screen the Bootstrap keeps; null when it isn't shown.
    private LoadingScreen? Screen() =>
        SceneService.TryGet<LoadingScreen>(MessyScenes.Loading, out var screen) ? screen : null;

    // Whether the scenes shown are these, in this order.
    private bool Is(SceneKey[] scenes) => SceneService.Loaded.AsValueEnumerable().SequenceEqual(scenes);

    // Whether the call refused its scenes with an ArgumentException on its `load`, thrown at once or in its task.
    private static async Task<bool> Thrown(Func<Task<bool>> call)
    {
        try
        {
            _ = await call();
        }
        catch (ArgumentException refused)
        {
            return refused.ParamName == "load";
        }
        return false;
    }

    // The scenes' holders in both layers: a refused call adds none.
    private int Holders() =>
        GetNode("/root/Scenes/World").GetChildCount() + GetNode("/root/Scenes/Overlay").GetChildCount();

    // Until it holds, a frame at a time; false, said with the scenes shown, when it doesn't within MostTime.
    private async Task<bool> Until(Func<bool> holds, string what)
    {
        var until = Time.GetTicksMsec() + MostTime;
        while (!holds())
        {
            if (Time.GetTicksMsec() >= until)
            {
                var shown = SceneService.Loaded.AsValueEnumerable().Select(scene => scene.Name).JoinToString(", ");
                GD.PrintErr($"smoke: {what} didn't come in {MostTime} ms; shown: {shown}");
                return false;
            }
            _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        return true;
    }

    // A scene's services (decision 486): a provider and a user made by code, the user found nothing before the tree,
    // its scene's provider in it, a node of another scene none, and once the provider left, neither the user nor one
    // added after it.
    private bool Provided()
    {
        var scene = new Node { Name = "ProvidingScene" };
        var provider = new SmokeProvider();
        var deep = new Node();
        var user = new SmokeUser();
        scene.AddChild(provider);
        scene.AddChild(deep);
        deep.AddChild(user);
        var before = user.Service;
        AddChild(scene);
        var found = user.Service;
        var outside = new SmokeUser();
        AddChild(outside);
        var elsewhere = outside.Service;
        scene.RemoveChild(provider);
        provider.QueueFree();
        var late = new SmokeUser();
        deep.AddChild(late);
        var held =
            before is null
            && ReferenceEquals(found, provider)
            && elsewhere is null
            && late.Service is null
            && user.Service is null;
        scene.QueueFree();
        outside.QueueFree();
        if (!held)
        {
            GD.PrintErr(
                $"smoke: a scene's service: before the tree {before is not null}, found {found is not null}, "
                    + $"elsewhere {elsewhere is not null}, after its provider left {late.Service is not null} "
                    + $"(the one that had found it {user.Service is not null})"
            );
            return false;
        }
        GD.Print("smoke: a scene's service found from below, not from another scene, gone with its provider");
        return true;
    }
}

/// <summary>What the scenes' smoke run's provider provides (decision 486).</summary>
internal interface ISmokeService
{
    /// <summary>Something to read.</summary>
    int Answer { get; }
}

/// <summary>The scenes' smoke run's provider: made by code, so it offers itself to its parent.</summary>
[ProvideToScene(typeof(ISmokeService))]
internal sealed partial class SmokeProvider : Node, ISmokeService
{
    /// <inheritdoc/>
    public int Answer => 42;
}

/// <summary>The scenes' smoke run's user of a scene's service.</summary>
internal sealed partial class SmokeUser : Node
{
    /// <summary>Its scene's service, if any.</summary>
    [InjectFromScene]
    internal partial ISmokeService? Service { get; }
}

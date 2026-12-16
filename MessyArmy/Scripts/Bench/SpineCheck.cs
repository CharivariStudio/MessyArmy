using Godot;

namespace MessyArmy;

/// <summary>
/// spine-godot on our Godot (#429's step 8, decision 518's S10): whether its GDExtension is loaded, a
/// <c>SpineSprite</c> made and played from C# by name (<c>Call</c>), its animation set once and every frame, what a
/// <c>Call</c> allocates, and a skeleton held in a <c>Resource</c> export with the skeleton type's hint, through a saved
/// scene. Skipped, not failed, when the extension isn't in the project, unless the run asks for this check alone. The
/// skeleton is spine-runtimes' example, spineboy, from the folder <c>--spine</c> names. Every spine-godot wrapper and
/// <c>Variant</c> it makes is disposed on the main thread. Without that, two runs of four aborted with glibc's
/// "corrupted size vs. prev_size" (spine-godot's Godot 4.7.2 build on Godot 4.8), and none of eight with it; the
/// suspect, not proven, is a spine-godot object let go of on .NET's finalizer thread.
/// </summary>
internal sealed class SpineCheck(GodotCosts bench, BenchReport report, BenchOptions options)
{
    private const int Calls = 1_000;
    private const string Saved = "user://spine-check/holder.tscn";

    private static readonly StringName GetAnimationState = "get_animation_state";
    private static readonly StringName SetAnimation = "set_animation";
    private static readonly StringName GetTrackTime = "get_track_time";
    private static readonly StringName IsLoaded = "is_skeleton_data_loaded";

    private static readonly string[] Classes =
    [
        "SpineSprite",
        "SpineSkeletonDataResource",
        "SpineAtlasResource",
        "SpineSkeletonFileResource",
        "SpineAnimationState",
        "SpineTrackEntry",
    ];

    /// <summary>Runs the check.</summary>
    public async Task Run()
    {
        BenchReport.Line("");
        BenchReport.Line("### spine-godot");
        BenchReport.Line("");
        if (!ClassDB.ClassExists("SpineSprite"))
        {
            BenchReport.Line("- spine-godot isn't loaded: no SpineSprite class, its GDExtension isn't in the project");
            if (options.Only is ["spine"])
                report.Fail("spine: asked for alone, and spine-godot isn't loaded");
            return;
        }
        var missing = Array.FindAll(Classes, static name => !ClassDB.ClassExists(name));
        report.Check(
            missing.Length == 0,
            $"spine-godot's GDExtension is loaded: {string.Join(", ", Classes)}"
                + (missing.Length == 0 ? "" : $" (missing: {string.Join(", ", missing)})")
        );
        if (options.Spine is not { } folder)
        {
            BenchReport.Line("- no --spine folder: what needs a skeleton is skipped");
            return;
        }

        using var atlas = ResourceLoader.Load($"{folder}/spineboy.atlas");
        using var file = ResourceLoader.Load($"{folder}/spineboy-pro.skel");
        using var dataValue = ClassDB.Instantiate("SpineSkeletonDataResource");
        using var data = dataValue.As<Resource>();
        Set(data, "atlas_res", atlas);
        Set(data, "skeleton_file_res", file);
        report.Check(
            data.Call(IsLoaded).AsBool(),
            $"a SpineSkeletonDataResource made in C# from the imported atlas ({atlas?.GetClass()}) and skeleton "
                + $"({file?.GetClass()}) loads"
        );

        using var spriteValue = ClassDB.Instantiate("SpineSprite");
        var sprite = spriteValue.As<Node2D>();
        Set(sprite, "skeleton_data_res", data);
        bench.AddChild(sprite);
        await bench.NextFrame();
        using (var stateValue = sprite.Call(GetAnimationState))
        using (var state = stateValue.As<GodotObject>())
        {
            report.Check(
                state?.GetClass() == "SpineAnimationState",
                "a SpineSprite made in C# gives its animation state"
            );
            if (state is not null)
            {
                await Playing(state);
                Allocations(state);
                await Exported(data);
            }
        }
        await bench.Clear(sprite);
        // What no using could reach, a temporary Variant of Godot's own, finalized now, while the wrappers above still
        // hold their objects: the last release of each stays on the main thread.
        CostTable.Settle();
    }

    // An object handed to Godot: the Variant made for the call holds a reference, let go of here, not by its finalizer.
    private static void Set(GodotObject target, StringName property, GodotObject? value)
    {
        using var argument = value is null ? new Variant() : (Variant)value; // nil for none
        target.Set(property, argument);
    }

    // The animation set once, then every frame: decision 518 (its S10) has a script set it on a change alone, since
    // setting it every frame restarts it, which this checks.
    private async Task Playing(GodotObject state)
    {
        const int Frames = 30;
        double onceTime;
        using (var once = state.Call(SetAnimation, "walk", true, 0))
        {
            await bench.Frames(Frames);
            onceTime = TrackTime(once);
        }

        double everyTime = 0;
        for (var i = 0; i < Frames; i++)
        {
            using var every = state.Call(SetAnimation, "walk", true, 0);
            await bench.NextFrame();
            if (i == Frames - 1)
                everyTime = TrackTime(every);
        }
        report.Check(
            onceTime > 0 && everyTime < onceTime,
            $"set_animation once plays on ({onceTime:F4} s into the track after {Frames} frames); set every frame "
                + $"it restarts each time ({everyTime:F4} s)"
        );
    }

    // A track entry's time, its wrapper let go of at once.
    private static double TrackTime(Variant entry)
    {
        using var track = entry.As<GodotObject>();
        using var time = track.Call(GetTrackTime);
        return time.AsDouble();
    }

    // What a call by name allocates: the arguments' array of the params overload, a track entry's wrapper when read.
    private static void Allocations(GodotObject state)
    {
        var table = new CostTable(
            "spine-godot: set_animation from C# by Call",
            "call",
            "managed bytes a call",
            "ns a call"
        );
        Row(table, "Call(name, params Variant[]), the result disposed", state, span: false, wrap: false);
        Row(table, "Call(name, ReadOnlySpan<Variant>), the result disposed", state, span: true, wrap: false);
        Row(table, "Call(name, ReadOnlySpan<Variant>), the track entry read as an object, disposed", state, true, true);
        table.Print();
    }

    private static void Row(CostTable table, string name, GodotObject state, bool span, bool wrap)
    {
        Call(state, span, wrap, Calls / 10);
        CostTable.Settle();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        Call(state, span, wrap, Calls);
        var ticks = System.Diagnostics.Stopwatch.GetTimestamp() - start;
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        table.Row(name, CostTable.Bytes(bytes, Calls), CostTable.Ns(ticks, Calls));
    }

    private static void Call(GodotObject state, bool span, bool wrap, int count)
    {
        for (var i = 0; i < count; i++)
        {
            using var entry = span
                ? state.Call(SetAnimation, ["walk", true, 0])
                : state.Call(SetAnimation, "walk", true, 0);
            if (wrap)
                entry.As<GodotObject>().Dispose();
        }
    }

    // The skeleton in a Resource export with the type's hint: the inspector's filter, and a saved scene's round trip.
    private async Task Exported(Resource data)
    {
        var holder = new SpineHolder { Skeleton = data };
        var hint = "";
        foreach (var property in holder.GetPropertyList())
        {
            if (property["name"].AsString() == nameof(SpineHolder.Skeleton))
            {
                hint = $"{(PropertyHint)property["hint"].AsInt64()} \"{property["hint_string"].AsString()}\"";
            }
        }
        report.Check(
            hint == "ResourceType \"SpineSkeletonDataResource\"",
            $"a [Export(PropertyHint.ResourceType, \"SpineSkeletonDataResource\")] Resource shows as {hint}"
        );

        DirAccess.MakeDirRecursiveAbsolute("user://spine-check");
        using var packed = new PackedScene();
        var packing = packed.Pack(holder);
        var saving = ResourceSaver.Save(packed, Saved);
        holder.Free();
        using var loaded = ResourceLoader.Load<PackedScene>(Saved, cacheMode: ResourceLoader.CacheMode.Ignore);
        var instance = loaded?.Instantiate();
        var again = instance as SpineHolder;
        using var skeleton = again?.Skeleton;
        report.Check(
            packing == Error.Ok
                && saving == Error.Ok
                && skeleton?.GetClass() == "SpineSkeletonDataResource"
                && skeleton.Call(IsLoaded).AsBool(),
            $"the export saved in a scene ({Saved}) and loaded back holds a loaded SpineSkeletonDataResource "
                + $"(pack {packing}, save {saving}, read back {skeleton?.GetClass() ?? "nothing"})"
        );
        instance?.Free();
        await bench.NextFrame();
    }
}

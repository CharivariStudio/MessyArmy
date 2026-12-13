using System.Reflection;
using Godot;

namespace Loum.GodotKit;

/// <summary>
/// Loads every C# script of the game once, on the main thread, before any scene loads in the background (#240).
/// GodotSharp (4.7) keeps each script's native base class in a plain static <c>Dictionary</c>,
/// <c>GodotObject._nativeNames</c>, written the first time a script with that base loads
/// (<c>InternalGetClassNativeBaseName</c>), from whichever thread loads it, with no lock: two loader threads loading
/// scripts of new bases at once corrupted it ("Operations that change non-concurrent collections must have exclusive
/// access"), every script loading after failing. Once every base the game's scripts have is in it, every later
/// lookup is a read, which threads may share. The scripts are kept for the game's life, so no loader thread builds
/// their bridge again. The scripts are those Godot lists for the assembly (<see cref="AssemblyHasScriptsAttribute"/>),
/// by their <see cref="ScriptPathAttribute"/>: a Godot object of a type with none, made by a <c>Resource</c> script's
/// constructor on a loader thread, isn't covered (the Manual's scenes page says so). The smoke run checks the cache
/// holds them all.
/// </summary>
internal static class ScriptWarmup
{
    // Held for the game's life: a script freed and loaded again on a loader thread would run its bridge there again.
    private static readonly List<Resource> Scripts = [];
    private static bool _done;

    /// <summary>How many scripts it loaded, by their paths: 0 until it runs.</summary>
    public static int Loaded => Scripts.Count;

    /// <summary>How many script paths it couldn't load: said when it runs, as the warm-up then covers less.</summary>
    public static int Missed { get; private set; }

    /// <summary>Each script of <paramref name="assembly"/>, by its Godot path, loaded once: on the main thread, first.</summary>
    /// <exception cref="InvalidOperationException">Called on another thread than Godot's main one.</exception>
    public static void Run(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (_done)
            return;
        if (OS.GetThreadCallerId() != OS.GetMainThreadId())
        {
            throw new InvalidOperationException(
                "The scripts' warm-up (#240) runs on Godot's main thread, before any background load: make the scene service there first"
            );
        }

        _done = true;
        foreach (var type in ScriptTypes(assembly))
        {
            // A partial class declared in several files carries a path for each.
            foreach (var script in type.GetCustomAttributes<ScriptPathAttribute>(false))
            {
                if (ResourceLoader.Exists(script.Path) && ResourceLoader.Load(script.Path) is { } loaded)
                    Scripts.Add(loaded);
                else
                    Missed++;
            }
        }

        if (Loaded == 0 || Missed > 0)
        {
            GD.PrintErr(
                $"[Scenes] the scripts' warm-up (#240) loaded {Loaded} scripts and missed {Missed}: background loads of the missed ones may corrupt GodotSharp's cache"
            );
        }
    }

    // The assembly's script types: Godot's own list when it has one, else every type that loads.
    private static Type[] ScriptTypes(Assembly assembly)
    {
        if (
            assembly.GetCustomAttribute<AssemblyHasScriptsAttribute>() is
            { RequiresLookup: false, ScriptTypes: { } listed }
        )
        {
            return listed;
        }

        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException partly) // the types that load are enough: a type that doesn't is no script
        {
            var loaded = new List<Type>();
            foreach (var type in partly.Types)
            {
                if (type is not null)
                    loaded.Add(type);
            }

            return [.. loaded];
        }
    }
}

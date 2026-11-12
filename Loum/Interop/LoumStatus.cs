using System.Runtime.CompilerServices;

namespace Loum.Interop;

// LoumStatus is written from loum_native.h before compilation (Loum/Tools/HeaderConstants, decision 60).

/// <summary>
/// A native call refused: the arguments were checked and found wrong, so nothing was done, but for a
/// corrupt save block, found out partway through, whose target may be partly written.
/// </summary>
public sealed class LoumNativeException(string message) : InvalidOperationException(message);

internal static class Status
{
    /// <summary>Throws unless the call succeeded. <paramref name="what"/> names the call for the message.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Check(LoumStatus status, string what)
    {
        if (status != LoumStatus.Ok)
            Throw(status, what);
    }

    /// <summary>
    /// Throws unless the call succeeded, the message naming <paramref name="verb"/> and the
    /// component's type. For calls made every tick: nothing is formatted unless it throws (rule X5).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Check(LoumStatus status, string verb, Type component)
    {
        if (status != LoumStatus.Ok)
            Throw(status, verb, component);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Throw(LoumStatus status, string verb, Type component) =>
        Throw(status, $"{verb} {component.Name}");

    // Native memory running out: an OutOfMemoryException (InsufficientMemoryException derives from
    // it), so a catch of the runtime's own catches it too.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Throw(LoumStatus status, string what)
    {
        if (status == LoumStatus.OutOfMemory)
            throw new InsufficientMemoryException($"{what}: out of native memory.");
        throw new LoumNativeException($"{what}: {Describe(status)}");
    }

    internal static string Describe(LoumStatus status) =>
        status switch
        {
            LoumStatus.BadWorld => "the world was freed, or never created.",
            LoumStatus.DeadEntity => "the entity was deleted, or never existed.",
            LoumStatus.UnknownComponent => "not a component of this world.",
            LoumStatus.WrongSize => "the value's size isn't the component's size (stale generated code or library?).",
            LoumStatus.NotFound => "the entity has no such component.",
            LoumStatus.BadArgument => "a bad argument (null, negative length, out of range or unknown flag).",
            LoumStatus.AlreadyExists => "a component with this name is already registered.",
            LoumStatus.TooManyWorlds => "too many worlds alive at once (dispose them).",
            LoumStatus.OutOfMemory => "out of native memory.",
            LoumStatus.Failed => "the native library refused the operation (Flecs or Blosc2).",
            LoumStatus.NotAPrefab =>
                "not a prefab (only prefabs can be spawned, used as a base, or hold a shared component).",
            LoumStatus.NotAQuery => "not a live query of this world (disposed?).",
            LoumStatus.QueryBusy => "the query is already being iterated (a loop over it inside its own loop?).",
            LoumStatus.NotIterating => "the query isn't being iterated.",
            LoumStatus.Iterating => "not while a query of this world is being iterated: do it after the loop.",
            LoumStatus.TooManyLoops =>
                "too many query loops running at once in this world (raise the world's maxLoops?).",
            LoumStatus.InUse =>
                "a live query uses this entity (dispose the query first), or the component to make sparse is held, or was (register it before anything holds it).",
            LoumStatus.AlreadySpawned =>
                "this prefab, or one built on it, has spawned: its list of per-unit components is fixed (add them before its first spawn; values may still change).",
            LoumStatus.Unavailable =>
                "not in this build: the Flecs Explorer is a dev build's (a release build's library has no REST or HTTP code), Tracy the Profile build's (-c Profile).",
            LoumStatus.TooDeep => "Tracy's zones nest too deep on this thread (a zone begun and never ended?).",
            LoumStatus.TooSmall => "the target can't hold the compressed block (give it the block's compress bound).",
            LoumStatus.Corrupt =>
                "the compressed block isn't what it should be: truncated, altered, or not the size the save says.",
            LoumStatus.BadBuffer => "the save buffer was freed, or never made.",
            LoumStatus.BadGrid => "the path grid was freed, or never made (its sim disposed?).",
            LoumStatus.BadMosaic => "the mosaic was freed, or never made (its sim disposed?).",
            _ => $"unknown status {(int)status}.",
        };
}

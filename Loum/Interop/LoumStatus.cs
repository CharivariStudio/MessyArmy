using System.Runtime.CompilerServices;

namespace Loum.Interop;

/// <summary>What every native function returns (<c>loum_status</c> in <c>loum_native.h</c>).</summary>
internal enum LoumStatus
{
    Ok = 0,
    BadWorld = 1,
    DeadEntity = 2,
    UnknownComponent = 3,
    WrongSize = 4,
    NotFound = 5,
    BadArgument = 6,
    AlreadyExists = 7,
    TooManyWorlds = 8,
    OutOfMemory = 9,
    Failed = 10,
    NotAPrefab = 11,
    NotAQuery = 12,
    QueryBusy = 13,
    NotIterating = 14,
    Iterating = 15,
    TooManyLoops = 16,
    InUse = 17,
    AlreadySpawned = 18,
}

/// <summary>A native call refused: the arguments were checked and found wrong, so nothing was done.</summary>
public sealed class LoumNativeException(string message) : InvalidOperationException(message);

internal static class Status
{
    /// <summary>Throws unless the call succeeded. <paramref name="what"/> names the call for the message.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Check(LoumStatus status, string what)
    {
        if (status != LoumStatus.Ok) Throw(status, what);
    }

    /// <summary>
    /// Throws unless the call succeeded, the message naming <paramref name="verb"/> and the
    /// component's type. For calls made every tick: nothing is formatted unless it throws (rule X5).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Check(LoumStatus status, string verb, Type component)
    {
        if (status != LoumStatus.Ok) Throw(status, verb, component);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Throw(LoumStatus status, string verb, Type component) =>
        Throw(status, $"{verb} {component.Name}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Throw(LoumStatus status, string what)
    {
        if (status == LoumStatus.OutOfMemory) throw new OutOfMemoryException($"{what}: out of native memory.");
        throw new LoumNativeException($"{what}: {Describe(status)}");
    }

    internal static string Describe(LoumStatus status) => status switch
    {
        LoumStatus.BadWorld => "the world was freed, or never created.",
        LoumStatus.DeadEntity => "the entity was deleted, or never existed.",
        LoumStatus.UnknownComponent => "not a component of this world.",
        LoumStatus.WrongSize => "the value's size isn't the component's size (stale generated code or library?).",
        LoumStatus.NotFound => "the entity has no such component.",
        LoumStatus.BadArgument => "a bad argument (null, negative length or unknown flag).",
        LoumStatus.AlreadyExists => "a component with this name is already registered.",
        LoumStatus.TooManyWorlds => "too many worlds alive at once (dispose them).",
        LoumStatus.Failed => "Flecs refused the operation.",
        LoumStatus.NotAPrefab => "not a prefab (only prefabs can be spawned, used as a base, or hold a shared component).",
        LoumStatus.NotAQuery => "not a live query of this world (disposed?).",
        LoumStatus.QueryBusy => "the query is already being iterated (a loop over it inside its own loop?).",
        LoumStatus.NotIterating => "the query isn't being iterated.",
        LoumStatus.Iterating => "not while a query of this world is being iterated: do it after the loop.",
        LoumStatus.TooManyLoops => "too many query loops running at once in this world (raise the world's maxLoops?).",
        LoumStatus.InUse => "a live query uses this entity: dispose the query first.",
        LoumStatus.AlreadySpawned => "this prefab, or one built on it, has spawned: its list of per-unit components is fixed (add them before its first spawn; values may still change).",
        _ => $"unknown status {(int)status}.",
    };
}

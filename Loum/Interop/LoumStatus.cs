using System.Runtime.CompilerServices;

namespace Loum.Interop;

/// <summary>
/// What every native function returns (<c>loum_status</c> in <c>loum_native.h</c>). The values are
/// the header's, generated into LoumStatuses (decision 58); this list of names is the one hand-made
/// part, since [LibraryImport] can't see a generated type, and NativeSignatureTests fails when it
/// misses a status of the header.
/// </summary>
internal enum LoumStatus
{
    Ok = LoumStatuses.Ok,
    BadWorld = LoumStatuses.BadWorld,
    DeadEntity = LoumStatuses.DeadEntity,
    UnknownComponent = LoumStatuses.UnknownComponent,
    WrongSize = LoumStatuses.WrongSize,
    NotFound = LoumStatuses.NotFound,
    BadArgument = LoumStatuses.BadArgument,
    AlreadyExists = LoumStatuses.AlreadyExists,
    TooManyWorlds = LoumStatuses.TooManyWorlds,
    OutOfMemory = LoumStatuses.OutOfMemory,
    Failed = LoumStatuses.Failed,
    NotAPrefab = LoumStatuses.NotAPrefab,
    NotAQuery = LoumStatuses.NotAQuery,
    QueryBusy = LoumStatuses.QueryBusy,
    NotIterating = LoumStatuses.NotIterating,
    Iterating = LoumStatuses.Iterating,
    TooManyLoops = LoumStatuses.TooManyLoops,
    InUse = LoumStatuses.InUse,
    AlreadySpawned = LoumStatuses.AlreadySpawned,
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
        LoumStatus.OutOfMemory => "out of native memory.",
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

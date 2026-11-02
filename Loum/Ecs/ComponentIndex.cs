namespace Loum.Ecs;

/// <summary>
/// A process-wide number per component type, given on first use. Each <see cref="World"/> maps it
/// to that world's own Flecs id, so worlds with different components never depend on each other.
/// The numbers aren't stable between runs and are never saved.
/// </summary>
internal static class ComponentIndex
{
    private static int _next = -1;

    internal static int Count => Volatile.Read(ref _next) + 1;

    internal static int Next() => Interlocked.Increment(ref _next);
}

internal static class ComponentIndex<T>
    where T : unmanaged
{
    internal static readonly int Value = ComponentIndex.Next();
}

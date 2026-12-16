using Godot;

namespace MessyArmy;

/// <summary>
/// Decision 518's instancing scope (its S2, option A), stood in for: the spawner opens it around
/// <c>PackedScene.Instantiate()</c> with the entity's id and look, and the first <see cref="BenchNode2D"/> constructed
/// inside takes them, the scope then empty. Thread-static, since Godot constructs a scene's nodes on the thread that
/// instances it.
/// </summary>
internal static class BenchSpawning
{
    [ThreadStatic]
    private static bool _open;

    [ThreadStatic]
    private static long _id;

    [ThreadStatic]
    private static Resource? _look;

    /// <summary>Opens the scope: the next <see cref="BenchNode2D"/> constructed takes this id and look.</summary>
    public static Scope Open(long id, Resource? look)
    {
        _open = true;
        _id = id;
        _look = look;
        return default;
    }

    /// <summary>Takes the scope's id and look, emptying it; none (0, null) when no scope is open.</summary>
    public static (long Id, Resource? Look) Take()
    {
        if (!_open)
            return (0, null);
        var taken = (_id, _look);
        Close();
        return taken;
    }

    private static void Close()
    {
        _open = false;
        _id = 0;
        _look = null;
    }

    /// <summary>The open scope: closed when disposed, whether a node took it or not.</summary>
    public readonly struct Scope : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose() => Close();
    }
}

/// <summary>What the construction checks' nodes did, in order: each a line naming the node and the step.</summary>
internal static class ConstructionLog
{
    private static readonly List<string> Lines = [];

    /// <summary>The steps logged since the last clear.</summary>
    public static IReadOnlyList<string> Steps => Lines;

    /// <summary>Logs a step.</summary>
    public static void Add(string step) => Lines.Add(step);

    /// <summary>Forgets every step.</summary>
    public static void Clear() => Lines.Clear();
}

using System.Runtime.InteropServices;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// What a game's system saves that isn't entities (decision 449): its rows of <typeparamref name="T"/>, a struct marked
/// <see cref="SavedTableAttribute"/>, handed to Loum when a save is taken. The system declares it at setup
/// (<see cref="SystemSetup.Table{T}"/>) and keeps the state it says, a map's grid say, as it likes between ticks: a
/// capture asks for the rows, on the sim's thread, between two ticks.
/// </summary>
/// <typeparam name="T">The row.</typeparam>
public interface ISavedTable<T>
    where T : unmanaged
{
    /// <summary>
    /// Rows a line, what <c>save dump</c> prints a line of and a load gives back: a grid's side, 1 for a list. From 1, and
    /// <see cref="Count"/> a whole number of lines.
    /// </summary>
    int Width { get; }

    /// <summary>How many rows it holds now.</summary>
    int Count { get; }

    /// <summary>Writes its <see cref="Count"/> rows into <paramref name="rows"/>, which holds that many, in its order: the same state, the same rows.</summary>
    void Write(Span<T> rows);
}

/// <summary>
/// A saved table as a load gives it back to its system at setup (decision 449), before the system is made: the rows
/// written in the build's layout, each <c>Ref</c> pointing at this data's entries. A <c>Ref</c> whose key is gone from
/// the data is none, which only a <c>SaveCheck.Dev</c> load gives (a tolerant one refuses the save); the system
/// says what none becomes.
/// </summary>
/// <typeparam name="T">The row.</typeparam>
public sealed class LoadedTable<T>
    where T : unmanaged
{
    private readonly T[] _rows;

    internal LoadedTable(int width, T[] rows)
    {
        Width = width;
        _rows = rows;
    }

    /// <summary>Rows a line, as the system that saved it said (<see cref="ISavedTable{T}.Width"/>).</summary>
    public int Width { get; }

    /// <summary>The rows, in the order they were written.</summary>
    public ReadOnlySpan<T> Rows => _rows;
}

/// <summary>A table a system declared, with its row's field list: what a capture asks for its rows.</summary>
internal abstract class SimTable
{
    private protected SimTable(SavedLayout layout, string system)
    {
        Layout = layout;
        System = system;
    }

    /// <summary>Its row's field list (decision 449), by which a save names it.</summary>
    public SavedLayout Layout { get; }

    /// <summary>The system that declared it, by its type's full name.</summary>
    public string System { get; }

    /// <summary>Rows a line.</summary>
    public abstract int Width { get; }

    /// <summary>Its rows now, as bytes, in its order: the table's own array, read until the next capture asks again.</summary>
    /// <exception cref="InvalidOperationException">The table says a width below 1, or a count that isn't whole lines.</exception>
    public abstract ReadOnlySpan<byte> Rows();
}

/// <summary>A table of <typeparamref name="T"/> rows, declared by a system.</summary>
internal sealed class SimTable<T>(SavedLayout layout, string system, ISavedTable<T> source) : SimTable(layout, system)
    where T : unmanaged
{
    /// <inheritdoc/>
    public override int Width => source.Width;

    private T[] _rows = [];

    /// <inheritdoc/>
    public override ReadOnlySpan<byte> Rows()
    {
        var width = source.Width;
        var count = source.Count;
        if (width < 1 || count < 0 || count % width != 0)
        {
            throw new InvalidOperationException(
                $"{System}'s table {Layout.Name} says {count} rows at {width} a line: a width is 1 or more, and the rows whole lines of it."
            );
        }
        if (_rows.Length != count)
            _rows = new T[count]; // kept for the next capture or checksum: a map's grid is the same size
        source.Write(_rows);
        return MemoryMarshal.AsBytes(_rows.AsSpan());
    }
}

/// <summary>A table a load read before the systems were set up (decision 449): its rows in the build's layout.</summary>
/// <param name="Layout">The build's field list of its row.</param>
/// <param name="Width">Rows a line.</param>
/// <param name="Rows">Its rows' bytes, in the build's layout.</param>
internal sealed record LoadedRows(SavedLayout Layout, int Width, byte[] Rows)
{
    /// <summary>The rows as <typeparamref name="T"/>, the build's row.</summary>
    public LoadedTable<T> As<T>()
        where T : unmanaged
    {
        var rows = new T[Rows.Length / Layout.Size];
        Rows.AsSpan().CopyTo(MemoryMarshal.AsBytes(rows.AsSpan()));
        return new LoadedTable<T>(Width, rows);
    }
}

/// <summary>
/// Thrown by <see cref="SystemSetup.RefuseLoad"/>: a game's system refuses the save a load hands it (decision 449). The
/// load catches it and gives <see cref="SaveRefusal.SystemRefused"/>, never a fault.
/// </summary>
internal sealed class LoadRefusedException : Exception
{
    /// <summary>Who refused and why aren't said.</summary>
    public LoadRefusedException() { }

    /// <summary><paramref name="message"/> says why.</summary>
    public LoadRefusedException(string message)
        : base(message) { }

    /// <summary><paramref name="message"/> says why, <paramref name="inner"/> what found it.</summary>
    public LoadRefusedException(string message, Exception inner)
        : base(message, inner) { }

    /// <summary>The system, by its type's full name.</summary>
    public string System { get; init; } = "";

    /// <summary>Its reason, a key the game's.</summary>
    public string Reason { get; init; } = "";
}

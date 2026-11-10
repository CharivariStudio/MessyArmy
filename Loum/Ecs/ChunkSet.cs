using System.Runtime.ExceptionServices;
using Loum.Interop;

namespace Loum.Ecs;

/// <summary>
/// The chunks of one or more queries' loops, gathered by the sim's thread and kept while those
/// loops run (decisions 183, 185 and 189), so workers read parts of them: rows cut across chunks
/// and tables, each part a <see cref="Query.Chunk"/>. Each loop stays open until
/// <see cref="Clear"/>, so the chunks' addresses stay Flecs' (structural changes wait meanwhile),
/// and each one takes one of the world's loop slots. Reused: it grows to the most chunks a pass
/// gathers, then allocates nothing.
/// </summary>
internal sealed class ChunkSet
{
    // B2: native chunks kept on purpose (decisions 183 and 185): their loops stay open until
    // Clear, which ends them and forgets the chunks; a part checks its loop runs on every read.
    private LoumChunk[] _chunks = new LoumChunk[16];
    private Query[] _queryOf = new Query[16]; // each chunk's query
    private int[] _loopOf = new int[16]; // and its loop's number
    private int[] _tagOf = new int[16]; // and the tag it was added with
    private long[] _firstRow = new long[17]; // each chunk's first row in the set; [Count] is every row
    private Query[] _open = new Query[4]; // the loops to end, in the order they began
    private int[] _openLoops = new int[4];
    private int _openCount;

    /// <summary>The chunks kept.</summary>
    public int Count { get; private set; }

    /// <summary>Every row of every chunk kept.</summary>
    public long Rows => _firstRow[Count];

    /// <summary>
    /// Starts <paramref name="query"/>'s loop and keeps every chunk of it, marked
    /// <paramref name="tag"/> (which of a pass's queries it is); the loop runs until <see cref="Clear"/>.
    /// </summary>
    /// <exception cref="LoumNativeException">The world has no loop slot left, or the query's loop already runs.</exception>
    public void Add(Query query, int tag)
    {
        if (_openCount == _open.Length) // grown first: a loop begun is always recorded, so Clear ends it
        {
            Array.Resize(ref _open, _open.Length * 2);
            Array.Resize(ref _openLoops, _openLoops.Length * 2);
        }

        var loop = query.Begin();
        _open[_openCount] = query;
        _openLoops[_openCount++] = loop;
        while (query.Next(loop))
        {
            if (Count == _chunks.Length)
                Grow();
            _chunks[Count] = query.Current;
            _queryOf[Count] = query;
            _loopOf[Count] = loop;
            _tagOf[Count] = tag;
            _firstRow[Count + 1] = _firstRow[Count] + query.Current.Count;
            Count++;
        }
    }

    /// <summary>
    /// Ends every loop, last begun first, and forgets the chunks: their addresses may move from
    /// here on. The set is empty after it even if ending a loop throws: the other loops still
    /// end, and the first error comes out after them.
    /// </summary>
    public void Clear()
    {
        Array.Clear(_chunks, 0, Count);
        Array.Clear(_queryOf, 0, Count);
        Count = 0;
        Exception? first = null;
        while (_openCount > 0)
        {
            _openCount--;
            var query = _open[_openCount];
            _open[_openCount] = null!; // !: the slot is past _openCount, never read again until set
            try
            {
                query.End(_openLoops[_openCount]);
            }
            catch (Exception error)
            {
                first ??= error;
            }
        }

        if (first is not null)
            ExceptionDispatchInfo.Throw(first);
    }

    /// <summary>Chunk <paramref name="index"/>'s first row in the set.</summary>
    public long FirstRow(int index) => _firstRow[index];

    /// <summary>The tag chunk <paramref name="index"/>'s query was added with.</summary>
    public int Tag(int index) => _tagOf[index];

    /// <summary>The chunk holding row <paramref name="row"/> of the set, 0 to <see cref="Rows"/> excluded.</summary>
    public int ChunkAt(long row)
    {
        if ((ulong)row >= (ulong)Rows)
            throw new ArgumentOutOfRangeException(nameof(row), row, $"The set has {Rows} rows.");
        // The last chunk whose first row is at or before `row`. Empty chunks share their next's
        // first row: Flecs skips empty tables (ChunkSetTests), but the loop below guards anyway.
        var found = Array.BinarySearch(_firstRow, 0, Count + 1, row);
        var index = found >= 0 ? found : ~found - 1;
        while (_firstRow[index + 1] == row && index + 1 < Count)
            index++;
        return index;
    }

    /// <summary>
    /// Rows <paramref name="start"/> to <paramref name="start"/> + <paramref name="rows"/> of chunk
    /// <paramref name="index"/>, read as a chunk.
    /// </summary>
    public Query.Chunk Part(int index, int start, int rows)
    {
        if ((uint)index >= (uint)Count)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"The set keeps {Count} chunks.");
        var count = _chunks[index].Count;
        if (start < 0 || rows < 0 || start > count - rows)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rows),
                $"Rows {start} to {start + rows} aren't within chunk {index}'s {count}."
            );
        }

        return new Query.Chunk(_queryOf[index], _loopOf[index], this, index, start, rows);
    }

    /// <summary>Chunk <paramref name="index"/>, as the native side filled it.</summary>
    internal ref readonly LoumChunk At(int index) => ref _chunks[index];

    /// <summary>Chunk <paramref name="index"/>'s rows' entities, while its loop runs.</summary>
    public ReadOnlySpan<Entity> Entities(int index) =>
        ChunkMemory.Column<Entity>(_chunks[index].Entities, _chunks[index].Count);

    /// <summary>Chunk <paramref name="index"/>'s term <paramref name="term"/> as bytes, <paramref name="rowSize"/> a row, while its loop runs: for what reads every column by its list.</summary>
    public ReadOnlySpan<byte> Bytes(int index, int term, int rowSize) =>
        ChunkMemory.Column<byte>(_chunks[index].Fields[term], checked(_chunks[index].Count * rowSize));

    /// <summary>Chunk <paramref name="index"/>'s term <paramref name="term"/> as bytes to write, <paramref name="rowSize"/> a row, while its loop runs: for what a load writes by a save's list.</summary>
    public Span<byte> WritableBytes(int index, int term, int rowSize) =>
        ChunkMemory.Column<byte>(_chunks[index].Fields[term], checked(_chunks[index].Count * rowSize));

    /// <summary>Chunk <paramref name="index"/>'s value of <paramref name="var"/>.</summary>
    public Entity Var(int index, QueryVar var) => new(_chunks[index].Vars[var.Index]);

    private void Grow()
    {
        var size = _chunks.Length * 2;
        Array.Resize(ref _chunks, size);
        Array.Resize(ref _queryOf, size);
        Array.Resize(ref _loopOf, size);
        Array.Resize(ref _tagOf, size);
        Array.Resize(ref _firstRow, size + 1);
    }
}

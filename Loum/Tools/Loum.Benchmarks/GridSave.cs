using System.Diagnostics;
using System.Globalization;
using Loum.Core;
using Loum.Ecs;

namespace Loum.Benchmarks;

/// <summary>A tile of a grid a system saves (decision 449): a terrain's place, as a <c>Ref</c> holds it, one int.</summary>
/// <param name="Terrain">The terrain's place plus one.</param>
[SavedTable]
internal record struct GridCell(int Terrain);

/// <summary>
/// What a map's grid adds to a save (#142, decision 449): a sim of a thousand units, saved without a grid and with one
/// of <c>side</c> squared tiles drawn as Messy's throwaway generator draws them (60 % grass, 25 % dirt, 8 % water, 7 %
/// rock): the file's bytes each way, and the median of 7 captures written and of 7 loads. <c>grid-save 512</c>.
/// </summary>
internal static class GridSave
{
    private const int Rounds = 7;

    public static int Run(int side, TextWriter output)
    {
        var path = Path.Combine(Path.GetTempPath(), $"loum-grid-{Environment.ProcessId}.sav");
        try
        {
            foreach (var grid in (ReadOnlySpan<bool>)[false, true])
            {
                var cells = grid ? Cells(side) : null;
                using var sim = SaveWorld.New(1000, outOfOrder: false, threads: 1, systems: s => Add(s, side, cells));
                var saving = new double[Rounds];
                for (var round = 0; round < Rounds; round++)
                {
                    var clock = Stopwatch.StartNew();
                    using (var capture = sim.Capture())
                        capture.WriteAsync(path).GetAwaiter().GetResult();
                    saving[round] = clock.Elapsed.TotalMilliseconds;
                }
                var loading = new double[Rounds];
                for (var round = 0; round < Rounds; round++)
                {
                    var clock = Stopwatch.StartNew();
                    var load = Sim.Load(
                        path,
                        SaveWorld.DataOf(),
                        SaveCheck.Strict,
                        s => Add(s, side, cells),
                        threads: 1
                    );
                    loading[round] = clock.Elapsed.TotalMilliseconds;
                    using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                }
                Array.Sort(saving);
                Array.Sort(loading);
                output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{(grid ? $"grid {side} x {side}" : "no grid")}: {new FileInfo(path).Length} bytes, saved in {saving[Rounds / 2]:F1} ms, loaded in {loading[Rounds / 2]:F1} ms"
                    )
                );
            }
            return 0;
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The generator's draw, from a seed of its own.
    private static GridCell[] Cells(int side)
    {
        var random = new Random(1);
        var cells = new GridCell[side * side];
        for (var i = 0; i < cells.Length; i++)
        {
            var roll = random.Next(100);
            cells[i] = new GridCell(
                roll < 60 ? 1
                : roll < 85 ? 2
                : roll < 93 ? 3
                : 4
            );
        }
        return cells;
    }

    private static void Add(Sim sim, int side, GridCell[]? cells)
    {
        if (cells is not null)
            sim.Add(setup => new Gridded(setup, side, cells));
    }

    // A system holding a grid, saved as a table, read back as it was.
    private sealed class Gridded : ISystem, ISavedTable<GridCell>
    {
        [NotSimState("the grid, which a save holds through its table: what the benchmark measures")]
        private readonly GridCell[] _cells;

        public Gridded(SystemSetup setup, int side, GridCell[] cells)
        {
            Width = side;
            _cells = setup.Loaded<GridCell>() is { } loaded ? loaded.Rows.ToArray() : cells;
            setup.Table(this);
        }

        public int Width { get; }

        public int Count => _cells.Length;

        public void Write(Span<GridCell> rows) => _cells.CopyTo(rows);

        public void Run(in Tick tick) { }
    }
}

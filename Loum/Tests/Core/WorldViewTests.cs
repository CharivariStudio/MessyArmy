using Loum.Ecs;
using Loum.Tests.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Loum.Tests.Core;

/// <summary>
/// A watcher's read-only view (decision 417): what compiles from it, against this assembly's generated queries, and what
/// a query built from it refuses.
/// </summary>
public sealed class WorldViewTests
{
    private const string Prelude = """
        using Loum.Core;
        using Loum.Ecs;
        using Loum.Tests.Core;
        using Loum.Tests.Ecs;

        class Watching
        {
        """;

    [Fact]
    public void A_query_that_writes_nothing_builds_from_a_view_and_reads_alive()
    {
        var errors = Compile(
            """
                public bool Watch(WorldView view, Entity unit)
                {
                    var vitals = ReadVitalsQuery.Build(view);
                    return view.IsAlive(unit);
                }
            }
            """
        );

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("a query that writes", "NeedsQuery.Build(view);", "CS1503")] // no Build takes a view
    [InlineData("freeing its world", "view.Dispose();", "CS1061")]
    [InlineData("reaching its world", "_ = view.World;", "CS1061")] // internal, so no member from another assembly
    public void What_would_change_the_world_doesnt_compile_from_a_view(string what, string line, string error)
    {
        var errors = Compile(
            $$"""
                public void Watch(WorldView view) => Helper(view);

                private static void Helper(WorldView view)
                {
                    {{line}}
                }
            }
            """
        );

        Assert.True(
            errors.AsValueEnumerable().Any(e => e.StartsWith(error, StringComparison.Ordinal)),
            $"{what}: {string.Join("; ", errors)}"
        );
    }

    // The door generated code builds through compiles from a view, as C# goes: LOUM2006 refuses it written by hand
    // (GeneratedDoorTests), and the builder and chunks refuse writes when run, below.

    [Fact]
    public void A_view_query_read_by_hand_gives_nothing_to_write_to()
    {
        using var world = new World();
        Loum.Tests.LoumComponents.Register(world);
        var hunger = world.CreateEntity();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, hunger, new HungerLimits { Max = 10 });
        world.Set(goblin, hunger, new Hunger { Value = 3 });
        world.Spawn(goblin, new Entity[2]);
        var view = new WorldView(world);
        using var query = QueryRegistration.Start(view).With<Hunger>(hunger, Access.Read).Build();

        var chunks = 0;
        var refused = 0;
        var read = 0;
        foreach (var chunk in query)
        {
            chunks++;
            read += chunk.ReadField<Hunger>(0).Length;
            try
            {
                chunk.Field<Hunger>(0)[0].Value++;
            }
            catch (InvalidOperationException)
            {
                refused++;
            }
        }

        Assert.Equal(2, read);
        Assert.Equal(chunks, refused);
        foreach (var chunk in query)
            Assert.Equal(3, chunk.ReadField<Hunger>(0)[0].Value); // nothing changed
    }

    [Fact]
    public void A_view_querys_stat_by_hand_gives_nothing_to_write_to()
    {
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                walker: { is: orc, traits: { vitals: { stamina: { start: 500, max: 1000 } } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("walker"), 2)
        );
        sim.Step();
        var builder = QueryRegistration.Start(new WorldView(sim.World));
        var stat = builder.Var();
        using var query = builder.Stat(stat, Access.Read).Build();

        var chunks = 0;
        var refused = 0;
        foreach (var chunk in query)
        {
            chunks++;
            Assert.Equal(500, chunk.ReadStat(0)[0].Value);
            try
            {
                chunk.Stat(0)[0].Change(1);
            }
            catch (InvalidOperationException)
            {
                refused++;
            }
        }

        Assert.True(chunks > 0);
        Assert.Equal(chunks, refused);
    }

    [Fact]
    public void A_query_built_by_hand_from_a_view_refuses_a_term_that_writes()
    {
        using var world = new World();
        Loum.Tests.LoumComponents.Register(world);
        var view = new WorldView(world);

        var refused = Assert.Throws<InvalidOperationException>(() =>
            QueryRegistration.Start(view).With<Hunger>(Access.ReadWrite)
        );

        Assert.Contains("WorldView", refused.Message, StringComparison.Ordinal);
        using var reading = QueryRegistration.Start(view).With<Hunger>(Access.Read).Build();
        Assert.Equal(0, reading.Count());
    }

    private static readonly MetadataReference[] References = AppDomain
        .CurrentDomain.GetAssemblies()
        .AsValueEnumerable()
        .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
        .Append(typeof(World).Assembly)
        .Append(typeof(NeedsQuery).Assembly)
        .Distinct()
        .Select(assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location))
        .ToArray();

    // The compile errors, as "id: message".
    private static string[] Compile(string source) =>
        CSharpCompilation
            .Create(
                "Game.Watchers",
                [CSharpSyntaxTree.ParseText(Prelude + source, new CSharpParseOptions(LanguageVersion.Latest))],
                References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            )
            .GetDiagnostics()
            .AsValueEnumerable()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Id}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")
            .ToArray();
}

using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using Loum.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Tests.Analyzers;

/// <summary>
/// The presenter profile (#104, "Presenters" in Docs/Architecture.md): BannedApiAnalyzers, run on the profile's own
/// list (<c>Loum/Tools/Loum.Analyzers/BannedSymbols.Presenter.txt</c>, which <c>Directory.Build.props</c> gives the
/// kit and the presenter), refuses any use of <c>Loum.Core</c>, <c>Loum.Authoring</c> and <c>Loum.Ecs</c>, and lets
/// <c>Loum.Presentation</c> through, and a value of a banned type passed on untouched.
/// </summary>
public sealed class PresenterBanTests
{
    [Theory]
    [InlineData(
        "Loum.Core",
        "_ = session.Snapshot.Time; var made = new Loum.Core.Sim(1, null!, Loum.Core.SimStart.Empty);"
    )]
    [InlineData("Loum.Core", "_ = Loum.Core.SimStart.Empty;")]
    [InlineData("Loum.Authoring", "_ = new Loum.Authoring.StatKey(\"hunger\", \"value\").Key;")]
    [InlineData("Loum.Ecs", "_ = Loum.Ecs.Entity.None;")]
    public void A_presenter_using_the_sim_s_namespaces_doesnt_build(string banned, string line)
    {
        var errors = Analyze(line);

        Assert.NotEmpty(errors);
        Assert.All(errors, error => Assert.Contains(banned, error, StringComparison.Ordinal));
    }

    // Decision 506: the sim's map, its objects, its terrains and its systems are no presenter's, by name; Messy.Game's
    // stand-ins, as Loum.Tests references no game.
    [Theory]
    [InlineData("MessyMap", "_ = map.Size;")]
    [InlineData("MessyGame.Map", "_ = game.Map;")]
    [InlineData("MessyObjects", "_ = objects.Count;")]
    [InlineData("MessyTerrains", "_ = terrains.Count;")]
    [InlineData("MessySystems", "_ = Messy.Game.MessySystems.Add(sim);")]
    public void A_presenter_using_the_sim_s_map_doesnt_build(string banned, string line)
    {
        var errors = Analyze(line);

        Assert.NotEmpty(errors);
        Assert.All(errors, error => Assert.Contains(banned, error, StringComparison.Ordinal));
        Assert.All(errors, error => Assert.Contains("decision 506", error, StringComparison.Ordinal));
    }

    [Fact]
    public void A_presenter_reading_the_session_and_passing_a_sim_on_builds()
    {
        var errors = Analyze(
            """
            var looks = session.Looks;
            _ = looks.TryColor(session.Snapshot.Templates.Current(0), "color", out var color);
            _ = color.Red + session.Snapshot.Time.Seconds;
            var clock = new TickClock(session.TickLength);
            session.Step(clock.Advance(System.TimeSpan.Zero));
            using var other = new SimSession(sim);
            using var started = new SimSession(game.Sim);
            _ = session.Map.Width + session.Map.Terrains.Count + session.Map.Radius(session.Map.Walker);
            _ = Loum.LoumQueries.TilesOf(session).Ready && Loum.LoumQueries.PlacedOf(session).Ready; // the map, asked
            _ = session.Snapshot.Map.Changes.Length + Messy.Game.MapRules.SubTilesOf();
            foreach (var rejection in session.Snapshot.Rejections)
            {
                _ = rejection.Sequence + rejection.Name.Length + rejection.Refusal.Value + rejection.Refusal.Name.Length;
                _ = rejection.Is(out System.DayOfWeek day) && rejection.Refusal.Is(out day) && day == System.DayOfWeek.Monday;
                _ = rejection == rejection && rejection.Refusal != rejection.Refusal;
                _ = rejection.ToString() + rejection.Refusal.ToString() + rejection.GetHashCode();
            }
            _ = session.Snapshot.Rejected(session.Send(0), out System.DayOfWeek _);
            var crew = Loum.LoumQueries.CrewOf(session, session.Snapshot.IdOf(0)); // decision 517: a query asked, read
            _ = crew.Ready || crew.Waiting;
            if (crew.TryGet(out var answer))
            {
                foreach (var member in answer)
                    _ = member.Active && member.Layer == answer.Tick && session.Snapshot.SlotOf(member.Unit) == answer.Length;
            }
            """
        );

        Assert.Empty(errors);
    }

    // Messy.Game's types the profile bans, and one it doesn't, as a game's assembly of its own.
    private const string StandIns = """
        namespace Messy.Game
        {
            public sealed class MessyMap { public int Size => 0; }
            public sealed class MessyObjects { public int Count => 0; }
            public sealed class MessyTerrains { public int Count => 0; }
            public static class MessySystems { public static MessyMap Add(Loum.Core.Sim sim) => null!; }
            public sealed class MessyGame
            {
                public Loum.Core.Sim Sim => null!;
                public MessyMap Map => null!;
            }
            public static class MapRules { public static int SubTilesOf() => 5; }
        }
        """;

    private static readonly MetadataReference[] References = AppDomain
        .CurrentDomain.GetAssemblies()
        .AsValueEnumerable()
        .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
        .Append(typeof(World).Assembly)
        .Distinct()
        .Select(assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location))
        .ToArray();

    private static readonly MetadataReference Game = Compiled(StandIns);

    // `source` compiled into an assembly of its own, referenced as a game's would be.
    private static PortableExecutableReference Compiled(string source)
    {
        var compilation = CSharpCompilation.Create(
            "Messy.Game",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest))],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, emitted.Diagnostics.AsValueEnumerable().JoinToString("\n"));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static string Metadata(string key) =>
        typeof(PresenterBanTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .AsValueEnumerable()
            .First(attribute => attribute.Key == key)
            .Value!; // !: Loum.Tests.csproj writes both

    private static readonly ImmutableArray<DiagnosticAnalyzer> Bans = Load();

    private static ImmutableArray<DiagnosticAnalyzer> Load()
    {
        var folder = Path.Combine(Metadata("BannedApiAnalyzers"), "analyzers", "dotnet", "cs");
        var loader = new Loader();
        var analyzers = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
        foreach (var file in Directory.GetFiles(folder, "*.dll"))
            analyzers.AddRange(new AnalyzerFileReference(file, loader).GetAnalyzers(LanguageNames.CSharp));
        Assert.NotEmpty(analyzers);
        return analyzers.ToImmutable();
    }

    // The RS0030 errors of a presenter's method. A compile error, or the analyzer throwing (AD0001), fails the test first.
    private static string[] Analyze(string body)
    {
        var source = $$"""
            using Loum.Presentation;

            class Presenter
            {
                void Frame(
                    SimSession session,
                    Loum.Core.Sim sim,
                    Messy.Game.MessyGame game,
                    Messy.Game.MessyMap map,
                    Messy.Game.MessyObjects objects,
                    Messy.Game.MessyTerrains terrains
                )
                {
                    {{body}}
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "Presenter",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest))],
            [.. References, Game],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var compileErrors = compilation
            .GetDiagnostics()
            .AsValueEnumerable()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.True(compileErrors.Length == 0, compileErrors.AsValueEnumerable().JoinToString("\n"));

        var options = new AnalyzerOptions([new BanList(Metadata("PresenterBans"))]);
        var all = compilation.WithAnalyzers(Bans, options).GetAnalyzerDiagnosticsAsync().Result;
        Assert.DoesNotContain(all, d => d.Id == "AD0001");
        return all.AsValueEnumerable()
            .Where(d => d.Id == "RS0030")
            .Select(d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();
    }

    // The profile's list, under the name BannedApiAnalyzers looks for (BannedSymbols.*.txt).
    private sealed class BanList(string path) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(File.ReadAllText(path));
    }

    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }

        public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
    }
}

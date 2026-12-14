using Loum.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Loum.Generators.Tests;

/// <summary>Runs a generator on sources, compiled against Loum and the runtime, as a test assembly.</summary>
internal static class Generate
{
    private static readonly MetadataReference[] References = AppDomain
        .CurrentDomain.GetAssemblies()
        .AsValueEnumerable()
        .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
        .Append(typeof(World).Assembly)
        .Distinct()
        .Select(assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location))
        .ToArray();

    /// <summary>Runs <paramref name="generator"/> on <paramref name="sources"/>, as assembly Game.Rules.</summary>
    internal static GeneratorDriver Run(IIncrementalGenerator generator, params string[] sources) =>
        RunAs("Game.Rules", generator, sources);

    /// <summary>
    /// Runs <paramref name="generator"/> on <paramref name="sources"/> parsed as C#'s preview: what this Roslyn calls
    /// preview, the SDK's compiler parses as released (partial constructors, C# 14).
    /// </summary>
    internal static GeneratorDriver RunPreview(IIncrementalGenerator generator, params string[] sources)
    {
        var options = new CSharpParseOptions(LanguageVersion.Preview);
        return CSharpGeneratorDriver
            .Create([generator.AsSourceGenerator()], parseOptions: options)
            .RunGenerators(Compile("Game.Rules", sources, options));
    }

    /// <summary>Runs <paramref name="generator"/> on <paramref name="sources"/>, as assembly <paramref name="assembly"/>.</summary>
    internal static GeneratorDriver RunAs(string assembly, IIncrementalGenerator generator, params string[] sources) =>
        CSharpGeneratorDriver.Create(generator).RunGenerators(Compile(assembly, sources));

    /// <summary>
    /// What the generator wrote for the sources (its files), the run's warnings and errors, and the
    /// errors of the sources compiled with its output: a generator that throws is only a warning
    /// (CS8785) with no file.
    /// </summary>
    internal static (int Files, IEnumerable<Diagnostic> Problems) CompileWithOutput(
        IIncrementalGenerator generator,
        params string[] sources
    ) => CompileWithOutput([generator], sources);

    /// <summary>
    /// As <see cref="CompileWithOutput(IIncrementalGenerator, string[])"/>, with several generators
    /// run together, as a build runs them: what one writes may use what another writes.
    /// </summary>
    internal static (int Files, IEnumerable<Diagnostic> Problems) CompileWithOutput(
        IIncrementalGenerator[] generators,
        params string[] sources
    ) => CompileWithOutput(CSharpParseOptions.Default, generators, sources);

    /// <summary>
    /// As <see cref="CompileWithOutput(IIncrementalGenerator[], string[])"/>, parsed with <paramref name="options"/>:
    /// a build's preprocessor symbols, <c>LOUM_NAMES</c> for a dev build's.
    /// </summary>
    internal static (int Files, IEnumerable<Diagnostic> Problems) CompileWithOutput(
        CSharpParseOptions options,
        IIncrementalGenerator[] generators,
        params string[] sources
    )
    {
        var driver = CSharpGeneratorDriver
            .Create(
                generators.AsValueEnumerable().Select(generator => generator.AsSourceGenerator()).ToArray(),
                parseOptions: options
            )
            .RunGeneratorsAndUpdateCompilation(Compile("Game.Rules", sources, options), out var output, out var run);
        var files = driver.GetRunResult().GeneratedTrees.Length;
        // The run's warnings too (CS8785: the generator threw); the sources' own warnings (a field
        // never assigned in a sample) don't count, only errors.
        return (
            files,
            run.AsValueEnumerable()
                .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
                .Concat(
                    output
                        .GetDiagnostics()
                        .AsValueEnumerable()
                        .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                )
                .ToList()
        );
    }

    /// <summary>The sources compiled as assembly Game.Rules, for a test that drives a generator itself.</summary>
    internal static CSharpCompilation Compilation(params string[] sources) => Compile("Game.Rules", sources);

    /// <summary>The sources compiled as assembly <paramref name="assembly"/>, for a test that drives a generator itself.</summary>
    internal static CSharpCompilation CompilationAs(string assembly, params string[] sources) =>
        Compile(assembly, sources);

    /// <summary>
    /// <paramref name="sources"/> built as assembly <paramref name="assembly"/>, with no generator, into a reference as a
    /// build hands one to the next project: metadata alone, no doc comments beside it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sources don't build: the test's own mistake.</exception>
    internal static MetadataReference Built(string assembly, params string[] sources)
    {
        using var image = new MemoryStream();
        var emitted = Compile(assembly, sources).Emit(image);
        if (!emitted.Success)
        {
            throw new InvalidOperationException(
                $"The referenced sources don't build: {emitted.Diagnostics.AsValueEnumerable().JoinToString("; ")}"
            );
        }
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    /// <summary>
    /// <paramref name="generator"/> run on <paramref name="sources"/> as assembly <paramref name="assembly"/>, which
    /// references <paramref name="reference"/> beside Loum and the runtime, parsed with <paramref name="options"/>; the
    /// errors of the sources compiled with its output, and the run's warnings, as
    /// <see cref="CompileWithOutput(CSharpParseOptions, IIncrementalGenerator[], string[])"/> gives them.
    /// </summary>
    internal static (GeneratorDriver Driver, IEnumerable<Diagnostic> Problems) RunWith(
        string assembly,
        MetadataReference reference,
        CSharpParseOptions options,
        IIncrementalGenerator generator,
        params string[] sources
    ) => RunWith(assembly, [reference], options, generator, sources);

    /// <summary>
    /// As <see cref="RunWith(string, MetadataReference, CSharpParseOptions, IIncrementalGenerator, string[])"/>, the
    /// assembly referencing each of <paramref name="references"/>.
    /// </summary>
    internal static (GeneratorDriver Driver, IEnumerable<Diagnostic> Problems) RunWith(
        string assembly,
        MetadataReference[] references,
        CSharpParseOptions options,
        IIncrementalGenerator generator,
        params string[] sources
    )
    {
        var compilation = Compile(assembly, sources, options).AddReferences(references);
        var driver = CSharpGeneratorDriver
            .Create([generator.AsSourceGenerator()], parseOptions: options)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var run);
        return (
            driver,
            run.AsValueEnumerable()
                .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
                .Concat(
                    output
                        .GetDiagnostics()
                        .AsValueEnumerable()
                        .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                )
                .ToList()
        );
    }

    private static CSharpCompilation Compile(string assembly, string[] sources, CSharpParseOptions? options = null) =>
        CSharpCompilation.Create(
            assembly,
            sources
                .AsValueEnumerable()
                .Select((source, i) => CSharpSyntaxTree.ParseText(source, options, path: $"File{i}.cs"))
                .ToArray(),
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true)
        );
}

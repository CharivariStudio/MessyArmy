using Loum.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Generators.Tests;

/// <summary>Runs a generator on sources, compiled against Loum and the runtime, as a test assembly.</summary>
internal static class Generate
{
    private static readonly MetadataReference[] References =
        AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
            .Append(typeof(World).Assembly)
            .Distinct()
            .Select(assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location))
            .ToArray();

    /// <summary>Runs <paramref name="generator"/> on <paramref name="sources"/>, as assembly Game.Rules.</summary>
    internal static GeneratorDriver Run(IIncrementalGenerator generator, params string[] sources) =>
        RunAs("Game.Rules", generator, sources);

    /// <summary>Runs <paramref name="generator"/> on <paramref name="sources"/>, as assembly <paramref name="assembly"/>.</summary>
    internal static GeneratorDriver RunAs(string assembly, IIncrementalGenerator generator, params string[] sources) =>
        CSharpGeneratorDriver.Create(generator).RunGenerators(Compile(assembly, sources));

    /// <summary>Runs <paramref name="generator"/> with <paramref name="files"/> as AdditionalFiles (a header's name and text).</summary>
    internal static GeneratorDriver RunWithFiles(IIncrementalGenerator generator, params (string Name, string Text)[] files) =>
        CSharpGeneratorDriver.Create([generator.AsSourceGenerator()],
                additionalTexts: files.Select(file => (AdditionalText)new TextFile(file.Name, file.Text)))
            .RunGenerators(Compile("Loum", []));

    private sealed class TextFile(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    /// <summary>
    /// What the generator wrote for the sources (its files), the run's warnings and errors, and the
    /// errors of the sources compiled with its output: a generator that throws is only a warning
    /// (CS8785) with no file.
    /// </summary>
    internal static (int Files, IEnumerable<Diagnostic> Problems) CompileWithOutput(IIncrementalGenerator generator,
        params string[] sources)
    {
        var driver = CSharpGeneratorDriver.Create(generator)
            .RunGeneratorsAndUpdateCompilation(Compile("Game.Rules", sources), out var output, out var run);
        var files = driver.GetRunResult().GeneratedTrees.Length;
        // The run's warnings too (CS8785: the generator threw); the sources' own warnings (a field
        // never assigned in a sample) don't count, only errors.
        return (files, run.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
            .Concat(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).ToList());
    }

    private static CSharpCompilation Compile(string assembly, string[] sources) =>
        CSharpCompilation.Create(assembly,
            sources.Select((source, i) => CSharpSyntaxTree.ParseText(source, path: $"File{i}.cs")),
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
}

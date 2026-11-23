using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Loum.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Godot.Generators.Injection;

/// <summary>
/// Writes the constructor of each Godot node with [Inject] members (decision 477): Godot creates the node through it,
/// and it hands the node to the presenter's composition, which fills those members (Pure.DI's
/// <c>Builders&lt;Node, InjectAttribute&gt;</c>, set up by the kit). The composition is the one
/// <c>[assembly: LoumComposition]</c> names; its one instance, <c>Shared</c>, is written here too. Nothing is
/// injected in the editor. A node whose base class has [Inject] members gets nothing: the base's constructor builds
/// up the whole object, by its runtime type. The code and the errors go through two pipelines: what's written holds
/// no place in a file, so an edit that only moves a class re-reports its errors without rewriting anything.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class InjectionGenerator : IIncrementalGenerator
{
    private const string CompositionAttribute = "Loum.Presentation.LoumCompositionAttribute";

    /// <summary>Sets up the pipelines: the injected classes and the composition, for the errors and for the code.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Roslyn finds the marked members by name without binding the rest of the code; a class with several is
        // described once per member, the same each time, so they're put together by name.
        var classes = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                InjectedClasses.Inject,
                static (node, _) =>
                    node
                        is BasePropertyDeclarationSyntax
                            or VariableDeclaratorSyntax
                            or MethodDeclarationSyntax
                            or ParameterSyntax,
                static (attributed, token) =>
                    InjectedClasses.Describe(attributed.TargetSymbol, GodotEngine.Instance, token)
            )
            .Where(static described => described is not null)
            .Select(static (described, _) => described!) // !: the Where above leaves no null
            .Collect()
            .Select(
                static (all, _) =>
                    new EquatableArray<InjectedClass>(
                        all.GroupBy(c => c.FullName)
                            .Select(g => g.First())
                            .OrderBy(c => c.FullName, System.StringComparer.Ordinal)
                            .ToImmutableArray()
                    )
            );
        var composition = context.CompilationProvider.Select(static (compilation, _) => Composition.Of(compilation));

        context.RegisterSourceOutput(
            classes.Combine(composition),
            static (output, pair) => Report(output, pair.Left, pair.Right)
        );

        var sources = classes.Select(
            static (all, _) =>
                new EquatableArray<InjectedSource>(
                    all.Where(c => c.Source is not null).Select(c => c.Source!).ToImmutableArray() // !: just checked
                )
        );
        var target = composition.Select(static (found, _) => found is { Problem: null } ? found.Target : null);
        context.RegisterSourceOutput(
            sources.Combine(target),
            static (output, pair) => Write(output, pair.Left, pair.Right)
        );
    }

    private static void Report(
        SourceProductionContext output,
        EquatableArray<InjectedClass> classes,
        Composition? composition
    )
    {
        if (composition is { Problem: { } problem })
            output.ReportDiagnostic(problem.ToDiagnostic());

        foreach (var injected in classes)
        {
            foreach (var classProblem in injected.Problems)
                output.ReportDiagnostic(classProblem.ToDiagnostic());
            if (injected.Source is not null && composition is null)
            {
                output.ReportDiagnostic(
                    new Problem(Diagnostics.NoComposition, injected.Place, injected.Name).ToDiagnostic()
                );
            }
        }
    }

    private static void Write(
        SourceProductionContext output,
        EquatableArray<InjectedSource> sources,
        CompositionTarget? target
    )
    {
        if (target is null)
            return;
        output.AddSource("LoumComposition.g.cs", SourceText.From(target.Source(), Encoding.UTF8));
        foreach (var source in sources)
            output.AddSource(source.HintName, SourceText.From(Source(source, target), Encoding.UTF8));
    }

    private static string Source(InjectedSource injected, CompositionTarget composition)
    {
        var text = Open(injected.Namespace, injected.Containers, injected.Declaration, out var indent);
        var body = indent + "    ";
        switch (injected.Constructor)
        {
            case ConstructorKind.Generated:
                text.AppendLine(
                    $"{body}/// <summary>Godot's constructor: the node's [Inject] members filled by the composition.</summary>"
                );
                text.AppendLine($"{body}public {injected.Name}() => InjectDependencies();");
                text.AppendLine();
                break;
            case ConstructorKind.Partial:
                var modifiers = injected.PartialModifiers.Length == 0 ? "" : injected.PartialModifiers + " ";
                text.AppendLine($"{body}{modifiers}partial {injected.Name}() => InjectDependencies();");
                text.AppendLine();
                break;
        }

        text.AppendLine(
            $"{body}/// <summary>Has the composition fill this node's [Inject] members, by its runtime type; not in the editor.</summary>"
        );
        text.AppendLine($"{body}private void InjectDependencies()");
        text.AppendLine($"{body}{{");
        text.AppendLine($"{body}    if ({GodotEngine.Instance.InjectWhen})");
        text.AppendLine(
            $"{body}        {composition.Global}.Shared.BuildUp((global::{GodotEngine.Instance.HostType})this);"
        );
        text.AppendLine($"{body}}}");
        return Close(text, indent);
    }

    // The file's header, namespace and nesting down to the type's declaration, opened; the indent inside the type.
    private static StringBuilder Open(
        string? ns,
        EquatableArray<string> containers,
        string declaration,
        out string indent
    )
    {
        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/> by Loum.Godot.Generators (decision 477)");
        text.AppendLine("#nullable enable");
        if (ns is not null)
            text.AppendLine($"namespace {ns};");
        text.AppendLine();
        indent = "";
        foreach (var container in containers)
        {
            text.AppendLine($"{indent}{container}");
            text.AppendLine($"{indent}{{");
            indent += "    ";
        }

        text.AppendLine($"{indent}{declaration}");
        text.AppendLine($"{indent}{{");
        return text;
    }

    private static string Close(StringBuilder text, string indent)
    {
        text.AppendLine($"{indent}}}");
        while (indent.Length > 0)
        {
            indent = indent.Substring(4);
            text.AppendLine($"{indent}}}");
        }

        return text.ToString();
    }

    /// <summary>What's written into the composition: its name and nesting, no place in a file.</summary>
    private sealed record CompositionTarget(
        string Global,
        string? Namespace,
        EquatableArray<string> Containers,
        string Declaration,
        string Name
    )
    {
        public string Source()
        {
            var text = Open(Namespace, Containers, Declaration, out var indent);
            text.AppendLine(
                $"{indent}    /// <summary>The composition the injected nodes' constructors reach: one for the process.</summary>"
            );
            text.AppendLine($"{indent}    internal static {Name} Shared {{ get; }} = new();");
            return Close(text, indent);
        }
    }

    /// <summary>The composition <c>[assembly: LoumComposition]</c> names, or why it can't be written into.</summary>
    private sealed record Composition(CompositionTarget? Target, Problem? Problem)
    {
        public static Composition? Of(Compilation compilation)
        {
            var attribute = compilation
                .Assembly.GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == CompositionAttribute);
            if (attribute is null)
                return null;

            var place = attribute.ApplicationSyntaxReference is { } reference
                ? Place.Of(reference.GetSyntax().GetLocation())
                : default;
            if (
                attribute.ConstructorArguments.Length != 1
                || attribute.ConstructorArguments[0].Value is not INamedTypeSymbol type
                || type.TypeKind == TypeKind.Error
            )
            {
                return Refused("the type");
            }

            var containers = InjectedClasses.Containers(type);
            var writable =
                type is { TypeKind: TypeKind.Class, IsRecord: false }
                && SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)
                && InjectedClasses.IsPartial(type)
                && containers.All(container =>
                    container.TypeKind == TypeKind.Class && InjectedClasses.IsPartial(container)
                );
            if (!writable)
                return Refused(type.Name);

            return new Composition(
                new CompositionTarget(
                    "global::" + type.ToDisplayString(),
                    type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : null,
                    new EquatableArray<string>(containers.Select(InjectedClasses.Declaration).ToImmutableArray()),
                    InjectedClasses.Declaration(type),
                    type.Name
                ),
                null
            );

            Composition Refused(string name) => new(null, new Problem(Diagnostics.CompositionNotPartial, place, name));
        }
    }
}

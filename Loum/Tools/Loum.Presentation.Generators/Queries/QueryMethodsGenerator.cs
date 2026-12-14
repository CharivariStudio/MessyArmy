using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Loum.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Presentation.Generators.Queries;

/// <summary>
/// Writes, in a presenter's assembly, a method a presenter asks each game query by (decision 517, #382):
/// <c>session.At(x, y)</c> for Messy's <c>At</c>. A game's queries are declared in its sim assembly, which never names
/// the session (CSharpRules A1), so their methods are written where the session is seen: here, for every query the
/// assembly sees, its own and the public ones of the assemblies it references, each assembly's in a class
/// <c>LoumQueries</c> of its own namespace, internal to the presenter's assembly. Loum's own queries are left out:
/// Loum.Generators writes theirs in Loum, which declares the session. A query is a struct implementing
/// <c>Loum.Core.IQuery&lt;T&gt;</c>, positional (its <c>Deconstruct</c> and the constructor of the same fields) or without
/// state; a <c>[DevOnly]</c> one is written inside <c>#if LOUM_NAMES</c>, a <c>[ConsoleHidden]</c> one not at all, as
/// Loum.Generators has them. A query whose method would take a name another of its assembly's or the session's own
/// takes is an error, LOUM1513, and gets none. Nothing is written for an assembly that sees no session.
/// </summary>
/// <remarks>
/// The assembly's own queries come by its syntax, each edit looking at the struct declarations it touched; a referenced
/// assembly's are found once per reference, kept while the reference is the same object (G1).
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class QueryMethodsGenerator : IIncrementalGenerator
{
    /// <summary>The step whose output is the queries of each assembly: a test checks an edit elsewhere leaves it cached.</summary>
    public const string QueriesStep = "Queries";

    private const string Session = "Loum.Presentation.SimSession";
    private const string Query = "Loum.Core.IQuery`1";
    private const string Hidden = "Loum.Core.ConsoleHiddenAttribute";
    private const string DevOnly = "Loum.Core.DevOnlyAttribute";
    private const string Presentation = "global::Loum.Presentation";

    private static readonly SymbolDisplayFormat Qualified =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
                | SymbolDisplayMiscellaneousOptions.UseSpecialTypes
        );

    // A referenced assembly's queries, by its reference: walked once while the reference stays the same object.
    private static readonly ConditionalWeakTable<MetadataReference, Box> Referenced = new();

    /// <summary>
    /// Sets up the pipeline: the assembly's own queries by their declarations, the references' and the session's names
    /// by the compilation, then a class of methods for each assembly.
    /// </summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var own = context
            .SyntaxProvider.CreateSyntaxProvider(
                static (node, _) =>
                    node
                        is StructDeclarationSyntax { BaseList: not null }
                            or RecordDeclarationSyntax
                            {
                                BaseList: not null,
                                ClassOrStructKeyword.RawKind: (int)SyntaxKind.StructKeyword
                            },
                static (syntax, token) => Own(syntax, token)
            )
            .Where(static asked => asked is not null)
            .Select(static (asked, _) => asked!) // !: the Where above leaves no null
            .Collect()
            .Select(
                static (all, _) =>
                    new EquatableArray<Asked>(
                        all.GroupBy(asked => asked.Type)
                            .Select(group => group.First())
                            .OrderBy(asked => asked.Type, StringComparer.Ordinal)
                            .ToImmutableArray()
                    )
            );
        var seen = context.CompilationProvider.Select(static (compilation, token) => Seen(compilation, token));
        var groups = own.Combine(seen)
            .Select(static (pair, _) => Grouped(pair.Left, pair.Right))
            .WithTrackingName(QueriesStep);
        context.RegisterSourceOutput(
            groups,
            static (output, all) =>
            {
                foreach (var assembly in all)
                {
                    foreach (var clash in assembly.Clashes)
                    {
                        output.ReportDiagnostic(
                            Diagnostic.Create(
                                Diagnostics.SameName,
                                Location.None,
                                clash.Type,
                                clash.Display,
                                clash.Taken
                            )
                        );
                    }
                    if (assembly.Queries.Items.Length > 0)
                    {
                        output.AddSource(
                            $"{assembly.Name}.LoumQueries.g.cs",
                            SourceText.From(Source(assembly), Encoding.UTF8)
                        );
                    }
                }
            }
        );
    }

    // A query declared in the compilation, when it sees a session and isn't Loum: null otherwise.
    private static Asked? Own(GeneratorSyntaxContext syntax, CancellationToken token)
    {
        var compilation = syntax.SemanticModel.Compilation;
        if (
            syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, token) is not INamedTypeSymbol type
            || compilation.GetTypeByMetadataName(Session) is not { } session
            || SymbolEqualityComparer.Default.Equals(session.ContainingAssembly, compilation.Assembly)
            || compilation.GetTypeByMetadataName(Query) is not { } query
            || FileLocal(type)
            || !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly)
        )
        {
            return null;
        }
        return Described(type, query, token);
    }

    // What the compilation sees beside its own declarations: its name, the session's members' names, and each
    // referenced assembly's public queries, by name; none where it sees no session.
    private static Compiled Seen(Compilation compilation, CancellationToken token)
    {
        if (
            compilation.GetTypeByMetadataName(Session) is not { } session
            || compilation.GetTypeByMetadataName(Query) is not { } query
        )
        {
            return new Compiled(compilation.AssemblyName ?? "", false, default, default);
        }
        var loum = session.ContainingAssembly;
        var found = ImmutableArray.CreateBuilder<Assembly>();
        foreach (
            var assembly in compilation
                .SourceModule.ReferencedAssemblySymbols.Where(assembly =>
                    !SymbolEqualityComparer.Default.Equals(assembly, loum)
                    && assembly.Modules.Any(module =>
                        module.ReferencedAssemblies.Any(identity => identity.Name == loum.Name)
                    )
                )
                .OrderBy(assembly => assembly.Name, StringComparer.Ordinal)
        )
        {
            token.ThrowIfCancellationRequested();
            var queries = compilation.GetMetadataReference(assembly) is { } reference
                ? Referenced.GetValue(reference, _ => new Box(Public(assembly, query, token))).Queries
                : Public(assembly, query, token);
            if (queries.Items.Length > 0)
                found.Add(new Assembly(assembly.Name, queries, default));
        }
        var members = new EquatableArray<string>(
            session
                .GetMembers()
                .Select(member => member.Name)
                .Distinct()
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToImmutableArray()
        );
        return new Compiled(
            compilation.AssemblyName ?? "",
            true,
            members,
            new EquatableArray<Assembly>(found.ToImmutable())
        );
    }

    // The public queries of a referenced assembly, sorted by type.
    private static EquatableArray<Asked> Public(
        IAssemblySymbol assembly,
        INamedTypeSymbol query,
        CancellationToken token
    )
    {
        var queries = new List<Asked>();
        Walk(assembly.GlobalNamespace, query, queries, token);
        return new EquatableArray<Asked>(
            queries.OrderBy(asked => asked.Type, StringComparer.Ordinal).ToImmutableArray()
        );
    }

    // Each public query among a namespace's types, nested ones and those of its namespaces included.
    private static void Walk(
        INamespaceOrTypeSymbol container,
        INamedTypeSymbol query,
        List<Asked> into,
        CancellationToken token
    )
    {
        foreach (var member in container.GetMembers())
        {
            token.ThrowIfCancellationRequested();
            if (member is INamespaceSymbol inner)
            {
                Walk(inner, query, into, token);
                continue;
            }
            if (member is not INamedTypeSymbol { DeclaredAccessibility: Accessibility.Public } type)
                continue; // a presenter asks a public query of another assembly; a nested one in a public type
            if (Described(type, query, token) is { } asked)
                into.Add(asked);
            Walk(type, query, into, token);
        }
    }

    // The assembly's own queries and the references', each assembly's with the queries whose method's name another of
    // its own or the session's takes left out, as clashes.
    private static EquatableArray<Assembly> Grouped(EquatableArray<Asked> own, Compiled seen)
    {
        if (!seen.Sees)
            return default;
        var groups = ImmutableArray.CreateBuilder<Assembly>();
        foreach (
            var (name, queries) in seen
                .Referenced.Select(assembly => (assembly.Name, assembly.Queries))
                .Prepend((seen.Name, own))
        )
        {
            if (queries.Items.Length == 0)
                continue;
            var kept = ImmutableArray.CreateBuilder<Asked>();
            var clashes = ImmutableArray.CreateBuilder<Clash>();
            var taken = new Dictionary<string, string>(StringComparer.Ordinal); // a method's name: its query, looked up only
            foreach (var asked in queries)
            {
                if (seen.SessionMembers.Items.Contains(asked.Display))
                {
                    clashes.Add(new Clash(asked.Type, asked.Display, "the session itself"));
                }
                else if (taken.TryGetValue(asked.Display, out var first))
                {
                    clashes.Add(new Clash(asked.Type, asked.Display, first));
                }
                else
                {
                    taken.Add(asked.Display, asked.Type);
                    kept.Add(asked);
                }
            }
            groups.Add(
                new Assembly(
                    name,
                    new EquatableArray<Asked>(kept.ToImmutable()),
                    new EquatableArray<Clash>(clashes.ToImmutable())
                )
            );
        }
        return new EquatableArray<Assembly>(groups.ToImmutable());
    }

    // The query `type` is, when it's one a presenter can ask by a method; null otherwise.
    private static Asked? Described(INamedTypeSymbol type, INamedTypeSymbol query, CancellationToken token)
    {
        if (
            type.TypeKind != TypeKind.Struct
            || type.IsGenericType
            || Has(type, Hidden)
            || type.AllInterfaces.FirstOrDefault(each =>
                SymbolEqualityComparer.Default.Equals(each.OriginalDefinition, query)
            )
                is not { } asks
            || Fields(type, token) is not { } fields
        )
        {
            return null;
        }
        var (summary, _) = DocComments.Of(type);
        return new Asked(
            type.ToDisplayString(Qualified),
            type.Name,
            asks.TypeArguments[0].ToDisplayString(Qualified),
            Has(type, DevOnly),
            summary,
            fields
        );
    }

    // A query's fields, in its positional record's order: its Deconstruct's, which the constructor of the same types
    // takes, a type from metadata saying no more whether it's a record; none for one without state; null for one with
    // state that isn't positional, which no method can make.
    private static EquatableArray<Field>? Fields(INamedTypeSymbol type, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var deconstruct = type.GetMembers("Deconstruct")
            .OfType<IMethodSymbol>()
            .FirstOrDefault(method =>
                !method.IsStatic
                && method.Parameters.Length > 0
                && method.Parameters.All(parameter => parameter.RefKind == RefKind.Out)
            );
        if (deconstruct is null)
        {
            var stateless = !type.GetMembers().OfType<IFieldSymbol>().Any(field => !field.IsStatic);
            return stateless ? new EquatableArray<Field>(ImmutableArray<Field>.Empty) : null;
        }
        var made = type.InstanceConstructors.Any(constructor =>
            constructor.DeclaredAccessibility == Accessibility.Public
            && constructor.Parameters.Length == deconstruct.Parameters.Length
            && constructor
                .Parameters.Zip(deconstruct.Parameters, (made, read) => (made, read))
                .All(pair => SymbolEqualityComparer.Default.Equals(pair.made.Type, pair.read.Type))
        );
        if (!made)
            return null;
        var (_, help) = DocComments.Of(type);
        var fields = ImmutableArray.CreateBuilder<Field>();
        foreach (var parameter in deconstruct.Parameters)
        {
            help.TryGetValue(parameter.Name, out var summary);
            fields.Add(new Field(Camel(parameter.Name), parameter.Type.ToDisplayString(Qualified), summary ?? ""));
        }
        return new EquatableArray<Field>(fields.ToImmutable());
    }

    // Whether the type, or one it's nested in, is file-local.
    private static bool FileLocal(INamedTypeSymbol? type)
    {
        for (; type is not null; type = type.ContainingType)
        {
            if (type.IsFileLocal)
                return true;
        }
        return false;
    }

    private static bool Has(ISymbol symbol, string attribute) =>
        symbol.GetAttributes().Any(mark => mark.AttributeClass?.ToDisplayString() == attribute);

    // A record's parameter as a method's: Target, target; an @ before a keyword, @event.
    private static string Camel(string name)
    {
        var camel = name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name.Substring(1);
        return SyntaxFacts.GetKeywordKind(camel) == SyntaxKind.None ? camel : "@" + camel;
    }

    // One assembly's queries, each asked by a method of its own, in the class LoumQueries of its namespace.
    private static string Source(Assembly assembly)
    {
        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/> by Loum.Presentation.Generators (#382, decision 517)");
        text.AppendLine("#nullable disable");
        text.AppendLine($"namespace {AssemblyNamespace.Of(assembly.Name)};");
        text.AppendLine();
        text.AppendLine(
            $"/// <summary>The queries of {Escaped(assembly.Name)}, each asked of a presenter's session by a method of its own: written in the presenter's assembly, which sees the session.</summary>"
        );
        text.AppendLine("internal static class LoumQueries");
        text.AppendLine("{");
        var first = true;
        foreach (var query in assembly.Queries)
        {
            if (!first)
                text.AppendLine();
            first = false;
            Method(text, query);
        }
        text.AppendLine("}");
        return text.ToString();
    }

    // A query's method on a presenter's session, as Loum.Generators writes Loum's: session.At(x, y).
    private static void Method(StringBuilder text, Asked query)
    {
        if (query.DevOnly)
            text.AppendLine("#if LOUM_NAMES");
        // The record's first sentence, what it asks: the rest is its own page's, how to ask it among it.
        var sentence = query.Summary.IndexOf(". ", StringComparison.Ordinal) is var end and >= 0
            ? query.Summary.Substring(0, end + 1)
            : query.Summary;
        var summary = sentence.Length == 0 ? "" : $" {Escaped(sentence)}";
        var dev = query.DevOnly ? "Dev builds only: asks" : "Asks";
        text.AppendLine(
            $"    /// <summary>{dev} <see cref=\"{query.Type}\"/> of the session's sim.{summary}</summary>"
        );
        // The session by a name no field of the query takes.
        var session = query.Fields.Any(field => field.Parameter == "session") ? "asked" : "session";
        text.AppendLine($"    /// <param name=\"{session}\">The session whose sim answers.</param>");
        foreach (var field in query.Fields)
        {
            var name = field.Parameter.TrimStart('@');
            var help = field.Summary.Length == 0 ? $"The query's <c>{name}</c>." : Escaped(field.Summary);
            text.AppendLine($"    /// <param name=\"{name}\">{help}</param>");
        }
        text.AppendLine(
            "    /// <returns>The handle its answer comes by: ready at once, or by the session's next step.</returns>"
        );
        var parameters = string.Concat(query.Fields.Select(field => $", {field.Declared} {field.Parameter}"));
        var arguments = string.Join(", ", query.Fields.Select(field => field.Parameter));
        text.AppendLine(
            $"    public static {Presentation}.QueryHandle<{query.Answer}> {query.Display}(this {Presentation}.SimSession {session}{parameters}) =>"
        );
        text.AppendLine($"        {session}.Ask<{query.Type}, {query.Answer}>(new {query.Type}({arguments}));");
        if (query.DevOnly)
            text.AppendLine("#endif");
    }

    // Plain text in a doc comment.
    private static string Escaped(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    // A referenced assembly's queries, as the reference cache holds them.
    private sealed class Box(EquatableArray<Asked> queries)
    {
        public EquatableArray<Asked> Queries { get; } = queries;
    }

    // What the compilation sees: its name, whether it sees a session, the session's members' names, and its references'
    // queries, by assembly.
    private sealed record Compiled(
        string Name,
        bool Sees,
        EquatableArray<string> SessionMembers,
        EquatableArray<Assembly> Referenced
    );

    // An assembly's queries, by its name, and those left out for their method's name.
    private sealed record Assembly(string Name, EquatableArray<Asked> Queries, EquatableArray<Clash> Clashes);

    // A query left out: its type, its method's name, and what takes that name.
    private sealed record Clash(string Type, string Display, string Taken);

    // A query: its type, its name, its answer's item, whether dev-only, its summary and its fields.
    private sealed record Asked(
        string Type,
        string Display,
        string Answer,
        bool DevOnly,
        string Summary,
        EquatableArray<Field> Fields
    );

    // A field as the method's parameter: its name, its declared type, and its help.
    private sealed record Field(string Parameter, string Declared, string Summary);
}

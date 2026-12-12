using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Generators.Queries;

/// <summary>
/// Writes each query declared as a <c>readonly partial struct</c> with [Read], [Write], [With] and
/// [Without] terms (decisions 46 to 48): <c>Build(world, fixed targets)</c>, which makes the terms
/// in declaration order through <c>Loum.Ecs.QueryRegistration</c>; its loop by row, <c>foreach (var b in query)</c>,
/// whose typed row gives a property per term (decision 510); and its loop by chunk, <c>query.Chunks</c>, whose typed
/// chunk's properties follow each component's mark (decision 42). A declaration that breaks a rule is an error on it,
/// and nothing is generated for it.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class QueriesGenerator : IIncrementalGenerator
{
    private static readonly (string Attribute, Op Op)[] Terms =
    [
        ("Loum.Ecs.ReadAttribute`1", Op.Read),
        ("Loum.Ecs.WriteAttribute`1", Op.Write),
        ("Loum.Ecs.WithAttribute`1", Op.With),
        ("Loum.Ecs.WithoutAttribute`1", Op.Without),
        ("Loum.Ecs.ActiveAttribute`1", Op.Active),
    ];

    private static readonly (string Attribute, string Kind)[] Marks =
    [
        ("Loum.Ecs.FixedAttribute", "Fixed"),
        ("Loum.Ecs.StateAttribute", "State"),
        ("Loum.Ecs.DerivedAttribute", "Derived"),
        ("Loum.Ecs.SharedFixedAttribute", "SharedFixed"),
        ("Loum.Ecs.SharedStateAttribute", "SharedState"),
        ("Loum.Ecs.TagAttribute", "Tag"),
        ("Loum.Ecs.SparseAttribute", "Sparse"),
        ("Loum.Ecs.TraitComponentAttribute", "Trait"),
    ];

    private const int MaxTerms = 16; // LOUM_MAX_TERMS
    private const string StatType = "Loum.Values.Bounded"; // a stat: five terms (decisions 150 and 152)
    private const int StatWidth = 5; // its value, its effective Min and Max, its value modifiers' sums (QueryBuilder.Stat)
    private const int MaxVars = 8; // LOUM_MAX_VARS

    /// <summary>Sets up the pipeline: each declaration with a term attribute, then its source.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Each attribute finds the declarations carrying it; a declaration with several kinds of
        // terms is found several times, and kept once (by full name) in the output step.
        var found = Terms
            .Select(term =>
                context
                    .SyntaxProvider.ForAttributeWithMetadataName(
                        term.Attribute,
                        static (node, _) => node is TypeDeclarationSyntax,
                        static (attributed, token) => Describe(attributed, token)
                    )
                    .Collect()
            )
            .Aggregate((all, next) => all.Combine(next).Select(static (pair, _) => pair.Left.AddRange(pair.Right)));

        context.RegisterSourceOutput(found, static (output, queries) => Emit(output, queries));
    }

    private enum Op
    {
        Read,
        Write,
        With,
        Without,
        Active, // decision 513: a job's component and its layer's bit, two terms
    }

    private enum TargetKind
    {
        None,
        Variable,
        Fixed,
    }

    // Plain values only, so the pipeline's cache compares them (decision 41's G1).
    private sealed record Term(
        Op Op,
        string Component,
        string ComponentName,
        string Kind,
        TargetKind Target,
        string TargetName,
        bool Optional,
        string Property,
        bool Stat,
        int Index
    )
    {
        // Decision 511: a named trait's component or a [Tag] held as bits, one native term whatever its storage, its
        // place among the query's such terms, and a trait's stats' names.
        public bool Held { get; init; }

        public int HeldIndex { get; init; }

        public EquatableArray<string> Stats { get; init; } = new(ImmutableArray<string>.Empty);
    }

    private sealed record Container(string Keyword, string Name);

    private sealed record Problem(string Id, string First, string Second = "", string Third = "");

    private sealed record Place(string Path, TextSpan Span, LinePositionSpan Lines)
    {
        public Location ToLocation() => Location.Create(Path, Span, Lines);
    }

    private sealed record QueryModel(
        string FullName,
        string Name,
        string Namespace,
        EquatableArray<Container> Containers,
        EquatableArray<Term> Terms,
        Place Place,
        EquatableArray<Problem> Problems
    );

    private static QueryModel Describe(GeneratorAttributeSyntaxContext attributed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var type = (INamedTypeSymbol)attributed.TargetSymbol;
        var name = type.Name;
        var problems = ImmutableArray.CreateBuilder<Problem>();
        var declaration = (TypeDeclarationSyntax)attributed.TargetNode;
        var tree = declaration.SyntaxTree;
        var place = new Place(
            tree.FilePath,
            declaration.Identifier.Span,
            tree.GetLineSpan(declaration.Identifier.Span, token).Span
        );

        // Shape: a readonly partial struct, not generic, its terms on one part, in partial
        // non-generic containers.
        var termAttributes = type.GetAttributes().Where(attribute => OpOf(attribute) != null).ToList();
        var partsWithTerms = termAttributes
            .Select(attribute =>
                attribute.ApplicationSyntaxReference?.SyntaxTree.FilePath
                + "|"
                + attribute.ApplicationSyntaxReference?.GetSyntax(token).Parent?.Parent?.SpanStart
            )
            .Distinct()
            .Count();
        // Not file-local (the generated part would be another type), not a record struct (its parts
        // must all be records) and not a ref struct (a system couldn't keep it in a field).
        var shapeOk =
            type.TypeKind == TypeKind.Struct
            && type.IsReadOnly
            && !type.IsGenericType
            && !type.IsFileLocal
            && !type.IsRecord
            && !type.IsRefLikeType
            && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
            && partsWithTerms <= 1;
        var containers = new List<Container>();
        for (var scope = type.ContainingType; scope != null; scope = scope.ContainingType)
        {
            var scopeSyntax =
                scope.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(token) as TypeDeclarationSyntax;
            if (
                scope.IsGenericType
                || scope.IsFileLocal
                || scopeSyntax == null
                || !scopeSyntax.Modifiers.Any(SyntaxKind.PartialKeyword)
            )
            {
                shapeOk = false;
            }

            containers.Insert(0, new Container(Keyword(scopeSyntax), scope.Name));
        }
        if (!shapeOk)
            problems.Add(new Problem(Diagnostics.NotReadonlyPartialStruct.Id, name));

        // Terms, in declaration order.
        var terms = new List<Term>();
        var written = new List<(Op Op, ITypeSymbol Component, string? Target, bool Optional, string? Name)>();
        foreach (var attribute in termAttributes)
        {
            var op = OpOf(attribute).GetValueOrDefault(); // termAttributes holds only those OpOf matched
            if (attribute.AttributeClass is not { TypeArguments.Length: 1 } attributeClass)
                continue;
            var component = attributeClass.TypeArguments[0];
            var customName =
                attribute.NamedArguments.FirstOrDefault(argument => argument.Key == "Name").Value.Value as string;
            if (op == Op.Active)
            {
                // Decision 513: the job's component, read or written, and its layer's bit, which the handle its [Job]
                // names says, as the bake wrote it from the data.
                var writes =
                    attribute.NamedArguments.FirstOrDefault(argument => argument.Key == "Write").Value.Value is true;
                written.Add((writes ? Op.Write : Op.Read, component, null, false, customName));
                if (!IsJob(component))
                    problems.Add(new Problem(Diagnostics.ActiveNotJob.Id, name, component.Name));
                else if (LayerOf(component, attributed.SemanticModel.Compilation, token) is { } layer)
                    written.Add((Op.With, layer, null, false, null));
                else
                    problems.Add(new Problem(Diagnostics.ActiveNoLayer.Id, name, component.Name));
                continue;
            }
            written.Add(
                (
                    op,
                    component,
                    attribute.ConstructorArguments.Length == 1
                        ? attribute.ConstructorArguments[0].Value as string
                        : null,
                    attribute.NamedArguments.FirstOrDefault(argument => argument.Key == "Optional").Value.Value is true,
                    customName
                )
            );
        }
        foreach (var (op, component, target, optional, named) in written)
        {
            var customName = named;
            var componentName = component.Name;
            var stat = component.ToDisplayString() == StatType && component.ContainingAssembly?.Name == "Loum";
            var kind = stat ? "Stat" : KindOf(component);

            // Decision 511: a named trait's component, its stats by name, or a [Tag] held as bits.
            var traitStats = kind == "Trait" ? TraitStats(component) : ImmutableArray<string>.Empty;
            var held = kind == "Trait" || (kind == "Tag" && HeldAsBits(component));
            if (kind == null)
                problems.Add(new Problem(Diagnostics.Unmarked.Id, name, componentName));
            if (kind == "Sparse")
                problems.Add(new Problem(Diagnostics.SparseTerm.Id, name, componentName));
            if (stat && (op is not (Op.Read or Op.Write) || optional || target == null))
                problems.Add(new Problem(Diagnostics.StatTerm.Id, name));
            if (op == Op.Write && kind is not (null or "State" or "Derived" or "Stat" or "Sparse" or "Trait"))
                problems.Add(new Problem(Diagnostics.WriteNotState.Id, name, componentName, kind));
            if (op is Op.Read or Op.Write && kind == "Tag")
                problems.Add(new Problem(Diagnostics.ReadsTag.Id, name, componentName));
            if (op is Op.Read or Op.Write && kind == "Trait" && traitStats.IsEmpty)
                problems.Add(new Problem(Diagnostics.ReadsStatlessTrait.Id, name, componentName));
            if (held && target != null)
                problems.Add(new Problem(Diagnostics.HeldTerm.Id, name, componentName));

            var targetKind = TargetKind.None;
            var targetName = "";
            if (target != null)
            {
                targetKind = target.StartsWith("$", StringComparison.Ordinal) ? TargetKind.Variable : TargetKind.Fixed;
                targetName = targetKind == TargetKind.Variable ? target.Substring(1) : target;
                if (!IsIdentifier(targetName))
                {
                    // Reported, then left out of the checks below, which need a name.
                    problems.Add(new Problem(Diagnostics.BadName.Id, name, target));
                    targetKind = TargetKind.None;
                    targetName = "";
                }
            }
            if (customName != null && !IsIdentifier(customName))
            {
                problems.Add(new Problem(Diagnostics.BadName.Id, name, customName));
                customName = null;
            }

            var property = op is Op.Read or Op.Write ? customName ?? componentName : "";
            terms.Add(
                new Term(
                    op,
                    component.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    componentName,
                    kind ?? "",
                    targetKind,
                    targetName,
                    optional && op is Op.Read or Op.Write && !stat, // an optional stat is LOUM1111's, alone
                    property,
                    stat,
                    0
                )
                {
                    Held = held,
                    Stats = new EquatableArray<string>(traitStats),
                }
            );
        }
        for (int i = 0, h = 0; i < terms.Count; i++)
        {
            if (terms[i].Held)
                terms[i] = terms[i] with { HeldIndex = h++ };
        }

        // Each term's first native term: a stat takes five.
        for (int i = 0, index = 0; i < terms.Count; i++)
        {
            terms[i] = terms[i] with { Index = index };
            index += terms[i].Stat ? StatWidth : 1;
        }
        var nativeTerms = terms.Sum(term => term.Stat ? StatWidth : 1);

        // Limits, variables, names, and a term that must match.
        var variables = terms
            .Where(term => term.Target == TargetKind.Variable)
            .Select(term => term.TargetName)
            .Distinct()
            .ToList();
        if (nativeTerms > MaxTerms)
        {
            problems.Add(
                new Problem(
                    Diagnostics.TooMany.Id,
                    name,
                    nativeTerms == terms.Count
                        ? $"{nativeTerms} terms"
                        : $"{nativeTerms} native terms (a Bounded is {StatWidth})"
                )
            );
        }
        if (variables.Count > MaxVars)
            problems.Add(new Problem(Diagnostics.TooMany.Id, name, $"{variables.Count} variables"));
        foreach (var variable in variables)
        {
            var uses = terms.Where(term => term.Target == TargetKind.Variable && term.TargetName == variable).ToList();
            // A stat's five terms share its variable: alone, it's every stat of the unit.
            if (uses.Count < 2 && !uses.Any(term => term.Stat))
                problems.Add(new Problem(Diagnostics.LoneVariable.Id, name, variable));
            // Flecs binds a variable only through a term that must match: in optional or Without
            // terms alone, chunk.<Var> would read an unbound value.
            else if (!uses.Any(MustMatch))
                problems.Add(new Problem(Diagnostics.UnboundVariable.Id, name, variable));
        }

        // The chunk's and the row's members (object's own and the nested types' names included), then Build's
        // parameters: no two alike, or the generated code wouldn't compile.
        var members = new List<string>
        {
            "Count",
            "Entities",
            "Entity",
            "Chunk",
            "Row",
            "ToString",
            "Equals",
            "GetHashCode",
            "GetType",
        };
        members.AddRange(terms.Where(term => term.Property != "").Select(term => term.Property));
        members.AddRange(terms.Where(term => term.Optional).Select(term => "Has" + term.Property));
        members.AddRange(variables.Select(Pascal));
        foreach (var clash in members.GroupBy(member => member).Where(group => group.Count() > 1))
            problems.Add(new Problem(Diagnostics.SameName.Id, name, clash.Key));
        var parameters = new List<string> { "world" };
        // One parameter per distinct target as written: "Food" and "food" are two targets that would
        // both become the parameter food.
        parameters.AddRange(
            terms
                .Where(term => term.Target == TargetKind.Fixed)
                .Select(term => term.TargetName)
                .Distinct()
                .Select(target => Camel(target).TrimStart('@'))
        );
        foreach (var clash in parameters.GroupBy(parameter => parameter).Where(group => group.Count() > 1))
            problems.Add(new Problem(Diagnostics.SameName.Id, name, clash.Key));

        if (!terms.Any(MustMatch))
            problems.Add(new Problem(Diagnostics.NothingMustMatch.Id, name));

        var ns = type.ContainingNamespace.IsGlobalNamespace ? "" : type.ContainingNamespace.ToDisplayString();
        return new QueryModel(
            type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            name,
            ns,
            new EquatableArray<Container>(containers.ToImmutableArray()),
            new EquatableArray<Term>(terms.ToImmutableArray()),
            place,
            new EquatableArray<Problem>(problems.ToImmutable())
        );
    }

    private static bool MustMatch(Term term) =>
        term.Op is Op.With || (term.Op is Op.Read or Op.Write && !term.Optional);

    private static Op? OpOf(AttributeData attribute)
    {
        var definition = attribute.AttributeClass?.ConstructedFrom;
        if (definition == null)
            return null;
        var metadataName = definition.ContainingNamespace.ToDisplayString() + "." + definition.MetadataName;
        foreach (var term in Terms)
        {
            if (term.Attribute == metadataName)
                return term.Op;
        }

        return null;
    }

    // Decision 511: a [TraitComponent]'s stats' names, as its attribute lists them.
    private static ImmutableArray<string> TraitStats(ITypeSymbol component)
    {
        foreach (var attribute in component.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != "Loum.Ecs.TraitComponentAttribute")
                continue;
            var arguments = attribute.ConstructorArguments;
            return arguments.Length > 1 && arguments[1].Kind == TypedConstantKind.Array
                ? arguments[1].Values.Select(value => value.Value as string ?? "").ToImmutableArray()
                : ImmutableArray<string>.Empty;
        }
        return ImmutableArray<string>.Empty;
    }

    // Decision 512: a job's component, a [Job] implementing IJob.
    private static bool IsJob(ITypeSymbol component) =>
        component.AllInterfaces.Any(candidate => candidate.ToDisplayString() == "Loum.Core.IJob")
        && component
            .GetAttributes()
            .Any(attribute => attribute.AttributeClass?.ToDisplayString() == "Loum.Core.JobAttribute");

    // Decision 513: the bit of the layer a job is held on, from the handle its [Job] names, the constant the bake writes
    // with [HeldOn(typeof(Active.Task))] beside it; null when its [Job] names no such handle (a literal, or a file the
    // data changed since).
    private static ITypeSymbol? LayerOf(ITypeSymbol component, Compilation compilation, CancellationToken token)
    {
        foreach (var attribute in component.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != "Loum.Core.JobAttribute")
                continue;
            var handle =
                attribute.ApplicationSyntaxReference?.GetSyntax(token) is AttributeSyntax syntax
                    ? HandleNamed(syntax, compilation, token)
                // A job of a referenced assembly: its handle among that assembly's `Jobs`, by the key its [Job] holds.
                : attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is string key
                    ? HandleOf(component.ContainingAssembly.GlobalNamespace, key)
                : null;
            return handle is null ? null : HeldOn(handle);
        }
        return null;
    }

    // The constant a [Job]'s argument names, `Jobs.Build`; null for a literal.
    private static IFieldSymbol? HandleNamed(AttributeSyntax syntax, Compilation compilation, CancellationToken token)
    {
        if (syntax.ArgumentList is not { Arguments.Count: 1 } arguments)
            return null;
        var model = compilation.GetSemanticModel(syntax.SyntaxTree);
        return model.GetSymbolInfo(arguments.Arguments[0].Expression, token).Symbol as IFieldSymbol;
    }

    // The handle of the job `key` among the `Jobs` classes the bake writes in `scope`, marked with its layer; null for none.
    private static IFieldSymbol? HandleOf(INamespaceSymbol scope, string key)
    {
        foreach (var type in scope.GetTypeMembers("Jobs"))
        {
            foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsConst && field.ConstantValue is string value && value == key && HeldOn(field) is not null)
                    return field;
            }
        }
        foreach (var inner in scope.GetNamespaceMembers())
        {
            if (HandleOf(inner, key) is { } found)
                return found;
        }
        return null;
    }

    // The layer's bit a job's handle is marked with, [HeldOn(typeof(Active.Task))]; null for none.
    private static ITypeSymbol? HeldOn(IFieldSymbol handle)
    {
        foreach (var held in handle.GetAttributes())
        {
            if (
                held.AttributeClass?.ToDisplayString() == "Loum.Core.HeldOnAttribute"
                && held.ConstructorArguments.Length == 1
                && held.ConstructorArguments[0].Value is ITypeSymbol layer
            )
            {
                return layer;
            }
        }
        return null;
    }

    // Decision 511: a [Tag(Storage = Storage.Bits)], held as a bit in Loum's word set of tags.
    private static bool HeldAsBits(ITypeSymbol component) =>
        component
            .GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass?.ToDisplayString() == "Loum.Ecs.TagAttribute"
                && attribute.NamedArguments.Any(argument => argument.Key == "Storage" && argument.Value.Value is 1)
            );

    private static string? KindOf(ITypeSymbol component)
    {
        foreach (var attribute in component.GetAttributes())
        {
            foreach (var mark in Marks)
            {
                if (attribute.AttributeClass?.ToDisplayString() == mark.Attribute)
                    return mark.Kind;
            }
        }

        return null;
    }

    private static string Keyword(TypeDeclarationSyntax? syntax) =>
        syntax switch
        {
            RecordDeclarationSyntax record => record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword)
                ? "record struct"
                : "record",
            StructDeclarationSyntax => "struct",
            InterfaceDeclarationSyntax => "interface",
            _ => "class",
        };

    // Letters, digits and _, ASCII, not starting with __ (the generated code's own names).
    private static bool IsIdentifier(string text) =>
        text.Length > 0
        && (char.IsLetter(text[0]) || text[0] == '_')
        && text.All(c => char.IsLetterOrDigit(c) || c == '_')
        && text.All(c => c < 128)
        && !text.StartsWith("__", StringComparison.Ordinal);

    private static string Escape(string name) =>
        SyntaxFacts.IsReservedKeyword(SyntaxFacts.GetKeywordKind(name)) ? "@" + name : name;

    private static string Pascal(string name) => char.ToUpperInvariant(name[0]) + name.Substring(1);

    private static string Camel(string name)
    {
        var camel = char.ToLowerInvariant(name[0]) + name.Substring(1);
        return SyntaxFacts.IsReservedKeyword(SyntaxFacts.GetKeywordKind(camel)) ? "@" + camel : camel;
    }

    private static readonly Dictionary<string, DiagnosticDescriptor> ById = new[]
    {
        Diagnostics.NotReadonlyPartialStruct,
        Diagnostics.Unmarked,
        Diagnostics.SparseTerm,
        Diagnostics.WriteNotState,
        Diagnostics.ReadsTag,
        Diagnostics.BadName,
        Diagnostics.LoneVariable,
        Diagnostics.TooMany,
        Diagnostics.SameName,
        Diagnostics.NothingMustMatch,
        Diagnostics.UnboundVariable,
        Diagnostics.StatTerm,
        Diagnostics.HeldTerm,
        Diagnostics.ReadsStatlessTrait,
        Diagnostics.ActiveNotJob,
        Diagnostics.ActiveNoLayer,
    }.ToDictionary(descriptor => descriptor.Id);

    private static void Emit(SourceProductionContext output, ImmutableArray<QueryModel> found)
    {
        // Once per declaration, in a stable order (G2).
        var queries = found
            .GroupBy(model => model.FullName)
            .Select(group => group.First())
            .OrderBy(model => model.FullName, StringComparer.Ordinal);
        foreach (var query in queries)
        {
            foreach (var problem in query.Problems)
            {
                output.ReportDiagnostic(
                    Diagnostic.Create(
                        ById[problem.Id],
                        query.Place.ToLocation(),
                        problem.First,
                        problem.Second,
                        problem.Third
                    )
                );
            }

            if (!query.Problems.Items.IsEmpty)
                continue;

            var file = query.FullName.Replace("global::", "").Replace('<', '_').Replace('>', '_') + ".Query.g.cs";
            output.AddSource(file, SourceText.From(Write(query), Encoding.UTF8));
        }
    }

    private static string Write(QueryModel query)
    {
        var terms = query.Terms.Items;
        var variables = terms
            .Where(term => term.Target == TargetKind.Variable)
            .Select(term => term.TargetName)
            .Distinct()
            .ToList();
        var fixedTargets = terms
            .Where(term => term.Target == TargetKind.Fixed)
            .Select(term => term.TargetName)
            .Distinct()
            .ToList();
        const string Ecs = "global::Loum.Ecs.";

        // The generated code's own names start with __loum, which no declared name can (IsIdentifier):
        // a target, variable or Name never clashes with them.
        static string Var(string variable) => "__loumVar_" + variable;
        var varFields = string.Concat(variables.Select(v => ", " + Var(v)));
        var varParameters = string.Concat(variables.Select(v => $", {Ecs}QueryVar {Var(v)}"));

        var code = new StringBuilder();
        code.AppendLine("// <auto-generated/>");
        code.AppendLine("// Loum.Generators: the query declared by its term attributes (decisions 46 to 48).");
        code.AppendLine("#nullable enable");
        code.AppendLine();
        if (query.Namespace != "")
            code.AppendLine($"namespace {query.Namespace};").AppendLine();

        var indent = "";
        foreach (var container in query.Containers)
        {
            code.AppendLine($"{indent}partial {container.Keyword} {container.Name}");
            code.AppendLine($"{indent}{{");
            indent += "    ";
        }
        void Add(string text) => code.AppendLine(text.Length == 0 ? "" : indent + text);
        void Fields(string prefix)
        {
            foreach (var variable in variables)
                Add($"{prefix}private readonly {Ecs}QueryVar {Var(variable)};");
        }
        void Assign(string prefix)
        {
            foreach (var variable in variables)
                Add($"{prefix}this.{Var(variable)} = {Var(variable)};");
        }

        Add($"readonly partial struct {query.Name} : global::System.IDisposable");
        Add("{");
        Add($"    private readonly {Ecs}Query? __loumQuery;");
        Fields("    ");
        Add("");
        Add($"    private {query.Name}({Ecs}Query __loumQuery{varParameters})");
        Add("    {");
        Add("        this.__loumQuery = __loumQuery;");
        Assign("        ");
        Add("    }");
        Add("");

        // Build: its parameters are the public names, world and the fixed targets. A query that writes nothing builds
        // from a read-only view too (decision 417), so a watcher can, and one that writes can't.
        void Build(string type, string name, bool readOnly, string summary)
        {
            Add($"    /// <summary>{summary}</summary>");
            var parameters = string.Join(
                ", ",
                new[] { $"{type} {name}" }.Concat(fixedTargets.Select(t => $"{Ecs}Entity {Camel(t)}"))
            );
            Add($"    public static {query.Name} Build({parameters})");
            Add("    {");
            Add($"        var __loumBuilder = {Ecs}QueryRegistration.Start({name});");
            foreach (var variable in variables)
                Add($"        var {Var(variable)} = __loumBuilder.Var();");
            foreach (var term in terms)
            {
                if (term.Held)
                {
                    // Decision 511: one native term whatever its storage, a trait's stats read once a chunk.
                    var use =
                        term.Op == Op.Without ? "Without"
                        : term.Optional ? "Optional"
                        : "With";
                    var access = term.Op == Op.Write ? "ReadWrite" : "Read";
                    var stats = term.Op is Op.Read or Op.Write ? "true" : "false";
                    Add(
                        $"        __loumBuilder.Held<{term.Component}>({Ecs}Access.{access}, {Ecs}HeldUse.{use}, stats: {stats});"
                    );
                    continue;
                }
                if (term.Stat)
                {
                    var statTarget = term.Target == TargetKind.Variable ? Var(term.TargetName) : Camel(term.TargetName);
                    var statAccess = term.Op == Op.Write ? "ReadWrite" : "Read";
                    Add($"        __loumBuilder.Stat({statTarget}, {Ecs}Access.{statAccess});");
                    continue;
                }

                var method = term.Op switch
                {
                    Op.Without => "Without",
                    _ when term.Optional => "Optional",
                    _ => "With",
                };
                var arguments = new List<string>();
                if (term.Target == TargetKind.Variable)
                    arguments.Add(Var(term.TargetName));
                if (term.Target == TargetKind.Fixed)
                    arguments.Add(Camel(term.TargetName));
                if (term.Op is Op.Read || (term.Op is Op.With && readOnly)) // a tag read, as a view's builder takes it
                    arguments.Add($"{Ecs}Access.Read");
                if (term.Op is Op.Write)
                    arguments.Add($"{Ecs}Access.ReadWrite"); // a Span is read and written
                Add($"        __loumBuilder.{method}<{term.Component}>({string.Join(", ", arguments)});");
            }
            Add($"        return new {query.Name}(__loumBuilder.Build(){varFields});");
            Add("    }");
            Add("");
        }
        Build(
            $"{Ecs}World",
            "world",
            readOnly: false,
            "Builds this query in <paramref name=\"world\"/>, once, when its system is made."
        );
        if (terms.All(term => term.Op != Op.Write))
        {
            Build(
                $"{Ecs}WorldView",
                "view",
                readOnly: true,
                "Builds this query, which writes nothing, in <paramref name=\"view\"/>'s world (decision 417), once, when its watcher is made."
            );
        }
        Add(
            $"    private {Ecs}Query __loumBuilt => __loumQuery ?? throw new global::System.InvalidOperationException("
        );
        Add($"        \"This {query.Name} wasn't made by {query.Name}.Build (a default value holds no query).\");");
        Add("");
        Add(
            terms.Any(term => term.Held)
                ? "    /// <summary>How many entities match now, its terms held as bits read row by row (decision 511): never inside its own loop.</summary>"
                : "    /// <summary>How many entities match now; an entity counts once per value of the variables.</summary>"
        );
        Add("    public int Count() => __loumBuilt.Count();");
        Add("");
        Add("    /// <summary>Frees the query now; its world frees it anyway.</summary>");
        Add("    public void Dispose() => __loumQuery?.Dispose();");
        Add("");
        Add(
            "    /// <summary>The loop by row (decision 510): each entity matched in turn, once per value of the variables, with a property per term.</summary>"
        );
        Add($"    public Enumerator GetEnumerator() => new(__loumBuilt{varFields});");
        Add("");
        // Decision 511: a query naming a trait or a tag held as bits walks rows only, its rows filtered by their bits.
        if (!terms.Any(term => term.Held))
            ChunkApi();
        Rows();
        Add("}");

        foreach (var _ in query.Containers)
        {
            indent = indent.Substring(4);
            code.AppendLine($"{indent}}}");
        }
        return code.ToString();

        // The loop by chunk, its chunk and their members.
        void ChunkApi()
        {
            Add(
                "    /// <summary>The loop by chunk: one per table (and per value of the variables), for a pass that needs a term's span at once.</summary>"
            );
            Add($"    public ChunkLoop Chunks => new(__loumBuilt{varFields});");
            Add("");

            Add("    /// <summary>The query's chunks, for <c>foreach</c>.</summary>");
            Add("    public readonly ref struct ChunkLoop");
            Add("    {");
            Add($"        private readonly {Ecs}Query? __loumQuery;");
            Fields("        ");
            Add("");
            Add($"        internal ChunkLoop({Ecs}Query __loumQuery{varParameters})");
            Add("        {");
            Add("            this.__loumQuery = __loumQuery;");
            Assign("            ");
            Add("        }");
            Add("");
            Add("        /// <summary>The loop: one chunk per table (and per value of the variables).</summary>");
            Add($"        public ChunkEnumerator GetEnumerator() => new(__loumBuilt.GetEnumerator(){varFields});");
            Add("");
            Add(
                $"        private {Ecs}Query __loumBuilt => __loumQuery ?? throw new global::System.InvalidOperationException("
            );
            Add("            \"A query's chunk loop comes from query.Chunks, never from default.\");");
            Add("    }");
            Add("");

            Add(
                "    /// <summary>The native loop underneath, by chunk: it ends in Dispose, which foreach calls even on break.</summary>"
            );
            Add("    public ref struct ChunkEnumerator");
            Add("    {");
            Add($"        private {Ecs}Query.Enumerator __loumInner;");
            Fields("        ");
            Add("");
            Add($"        internal ChunkEnumerator({Ecs}Query.Enumerator __loumInner{varParameters})");
            Add("        {");
            Add("            this.__loumInner = __loumInner;");
            Assign("            ");
            Add("        }");
            Add("");
            Add("        /// <summary>The current chunk.</summary>");
            Add($"        public readonly Chunk Current => new(__loumInner.Current{varFields});");
            Add("");
            Add("        /// <summary>Moves to the next chunk.</summary>");
            Add("        public bool MoveNext() => __loumInner.MoveNext();");
            Add("");
            Add("        /// <summary>Ends the native loop.</summary>");
            Add("        public void Dispose() => __loumInner.Dispose();");
            Add("    }");
            Add("");

            Add(
                "    /// <summary>One chunk: the rows of one table, its spans valid until the loop moves on.</summary>"
            );
            Add($"    [{Ecs}LoopScoped]");
            Add("    public readonly ref struct Chunk");
            Add("    {");
            Add($"        private readonly {Ecs}Query.Chunk __loumChunk;");
            Fields("        ");
            Add("");
            Add($"        internal Chunk({Ecs}Query.Chunk __loumChunk{varParameters})");
            Add("        {");
            Add("            this.__loumChunk = __loumChunk;");
            Assign("            ");
            Add("        }");
            Add("");
            Add("        /// <summary>The rows.</summary>");
            Add("        public int Count => __loumChunk.Count;");
            Add("");
            Add("        /// <summary>Each row's entity.</summary>");
            Add($"        public global::System.ReadOnlySpan<{Ecs}Entity> Entities => __loumChunk.Entities;");
            foreach (var term in terms)
            {
                var i = term.Index;
                if (term.Property == "")
                    continue;
                var property = Escape(term.Property);
                Add("");
                if (term.Optional)
                {
                    Add($"        /// <summary>Whether this chunk has {term.Property}.</summary>");
                    Add($"        public bool Has{term.Property} => __loumChunk.IsSet({i});");
                    Add("");
                }
                if (term.Stat && term.Op == Op.Write)
                {
                    Add(
                        $"        /// <summary>{term.ComponentName}: one stat per row, changed in place within its limits.</summary>"
                    );
                    Add($"        public global::Loum.Ecs.BoundedSpan {property} => __loumChunk.Stat({i});");
                }
                else if (term.Stat)
                {
                    Add($"        /// <summary>{term.ComponentName}: one stat per row, read only.</summary>");
                    Add(
                        $"        public global::Loum.Ecs.ReadOnlyBoundedSpan {property} => __loumChunk.ReadStat({i});"
                    );
                }
                else if (term.Kind is "SharedFixed" or "SharedState")
                {
                    Add(
                        $"        /// <summary>{term.ComponentName}: one value for every row, read from their prefab.</summary>"
                    );
                    Add("        [global::System.Diagnostics.CodeAnalysis.UnscopedRef]");
                    Add(
                        $"        public ref readonly {term.Component} {property} => ref __loumChunk.Shared<{term.Component}>({i});"
                    );
                }
                else if (term.Op == Op.Write)
                {
                    Add($"        /// <summary>{term.ComponentName}: one per row, written in place.</summary>");
                    Add(
                        $"        public global::System.Span<{term.Component}> {property} => __loumChunk.Field<{term.Component}>({i});"
                    );
                }
                else
                {
                    Add($"        /// <summary>{term.ComponentName}: one per row, read only.</summary>");
                    Add(
                        $"        public global::System.ReadOnlySpan<{term.Component}> {property} => __loumChunk.ReadField<{term.Component}>({i});"
                    );
                }
            }
            foreach (var variable in variables)
            {
                Add("");
                Add($"        /// <summary>The target ${variable} matched in this chunk.</summary>");
                Add($"        public {Ecs}Entity {Escape(Pascal(variable))} => __loumChunk.Var({Var(variable)});");
            }
            Add("    }");
            Add("");
        }

        // The loop by row and its row (decision 510). The enumerator holds nothing with a method taking its own
        // address (the query, a class; its loop's number; its variables' ids and targets; references and counts), never
        // the binding's enumerator, so its chunk's refill, inlined, leaves the JIT free to keep it in registers. It
        // takes each column's first reference once a chunk, the loop's liveness checked then, steps each per-row
        // reference to the next row's (RowWalk, ChunkMemory's arithmetic, decision 56) and counts the chunk's rows
        // down: a row costs a step a column and a count, as a loop over a chunk's spans does. An optional term a chunk
        // lacks starts from no reference and is stepped like the rest, never read, its Has the one test. A row gives a
        // property per term, `ref` for a written one, `Has` for an optional one, its entity and each variable's target.
        void Rows()
        {
            const string Walk = "global::Loum.Ecs.RowWalk.";
            const string Inline =
                "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]";
            static string Value(string variable) => "__loumValue_" + variable;
            static string Part(string field, int part) => field + "_" + part; // a stat's: value, Min, Max, flat, percent
            static string TraitPart(string field, int stat, int part) => $"{field}_{stat}_{part}"; // decision 511
            var shown = terms
                .Select((term, k) => (Term: term, Field: "__loumTerm" + k))
                .Where(t => t.Term.Property != "")
                .ToList();
            // Decision 511: a query naming a trait or a tag held as bits walks its chunks' runs of rows holding what it
            // asks, a trait's stats taken once a chunk; one naming none walks its chunks whole, as decision 510 does.
            var heldQuery = terms.Any(term => term.Held);
            static bool IsTrait(Term term) => ShapeOf(term) is RowShape.Trait or RowShape.WrittenTrait;

            // What a row holds of each term, and what its row is given.
            static string Held(Term term) =>
                ShapeOf(term) switch
                {
                    RowShape.WrittenStat => $"{Ecs}BoundedRef",
                    RowShape.Stat => "global::Loum.Values.Bounded",
                    RowShape.WrittenTrait => $"{term.Component}.Ref",
                    RowShape.Trait => term.Component,
                    RowShape.Write => $"ref {term.Component}",
                    _ => $"ref readonly {term.Component}",
                };

            // A trait's component as a row reads it: each stat from its five columns, read or written in place.
            string TraitValue(Term term, string field)
            {
                var stats = term.Stats.Items.Select(
                    (_, s) =>
                    {
                        var parts = Enumerable.Range(1, StatWidth - 1).Select(part => TraitPart(field, s, part));
                        return ShapeOf(term) == RowShape.WrittenTrait
                            ? $"{Walk}Stat(ref {TraitPart(field, s, 0)}, {string.Join(", ", parts)})"
                            : $"{Walk}ReadStat({TraitPart(field, s, 0)}, {string.Join(", ", parts)})";
                    }
                );
                var value = $"new {Held(term)}({string.Join(", ", stats)})";
                return term.Optional ? $"{field}Has ? {value} : default" : value;
            }

            Add(
                "    /// <summary>The native loop underneath, by row: it ends in Dispose, which foreach calls even on break.</summary>"
            );
            Add("    public ref struct Enumerator");
            Add("    {");
            Add($"        private readonly {Ecs}Query? __loumQuery;");
            Fields("        ");
            Add("        private int __loumLoop;");
            Add($"        private ref readonly {Ecs}Entity __loumEntities;");
            foreach (var (term, field) in shown)
            {
                switch (ShapeOf(term))
                {
                    case RowShape.WrittenStat:
                        Add($"        private ref int {Part(field, 0)};");
                        for (var part = 1; part < StatWidth; part++)
                            Add($"        private ref readonly int {Part(field, part)};");
                        break;
                    case RowShape.Stat:
                        for (var part = 0; part < StatWidth; part++)
                            Add($"        private ref readonly int {Part(field, part)};");
                        break;
                    case RowShape.Trait or RowShape.WrittenTrait:
                        for (var s = 0; s < term.Stats.Items.Length; s++)
                        {
                            for (var part = 0; part < StatWidth; part++)
                            {
                                var written = part == 0 && ShapeOf(term) == RowShape.WrittenTrait;
                                Add(
                                    $"        private ref {(written ? "" : "readonly ")}int {TraitPart(field, s, part)};"
                                );
                            }
                        }
                        Add($"        private int {field}Step;"); // 1 in the chunk's table, 0 on its type's companion
                        break;
                    case RowShape.Write:
                        Add($"        private ref {term.Component} {field};");
                        break;
                    default:
                        Add($"        private ref readonly {term.Component} {field};");
                        break;
                }
                if (term.Optional && !term.Held)
                    Add($"        private bool {field}Has;");
            }
            foreach (var variable in variables)
                Add($"        private {Ecs}Entity {Value(variable)};");
            Add("        private int __loumLeft;");
            Add("        private int __loumCount;");
            if (heldQuery)
                Add("        private int __loumChunkRows;");
            Add("");
            Add($"        internal Enumerator({Ecs}Query __loumQuery{varParameters})");
            Add("        {");
            Add("            this.__loumQuery = __loumQuery;");
            Assign("            ");
            Add("        }");
            Add("");

            var arguments = new List<string>
            {
                "in __loumEntities",
                heldQuery ? "__loumRow" : "__loumCount - __loumLeft",
            };
            foreach (var (term, field) in shown)
            {
                var parts = Enumerable.Range(1, StatWidth - 1).Select(part => Part(field, part));
                arguments.Add(
                    ShapeOf(term) switch
                    {
                        RowShape.WrittenStat => $"{Walk}Stat(ref {Part(field, 0)}, {string.Join(", ", parts)})",
                        RowShape.Stat => $"{Walk}ReadStat({Part(field, 0)}, {string.Join(", ", parts)})",
                        RowShape.Trait or RowShape.WrittenTrait => TraitValue(term, field),
                        RowShape.Write => $"ref {field}",
                        _ => $"in {field}",
                    }
                );
                if (term.Optional)
                    arguments.Add(field + "Has");
            }
            arguments.AddRange(variables.Select(Value));
            Add(
                "        /// <summary>The current row: only after MoveNext returned true, until the loop moves on.</summary>"
            );
            Add("        public readonly Row Current");
            Add("        {");
            Add($"            {Inline}");
            if (!heldQuery)
            {
                Add($"            get => new({string.Join(", ", arguments)});");
            }
            else
            {
                // Decision 511: an optional trait's Has, its row's own bit or its chunk's tag.
                Add("            get");
                Add("            {");
                Add("                var __loumRow = __loumCount - __loumLeft;");
                foreach (var (term, field) in shown.Where(t => t.Term.Held && t.Term.Optional))
                {
                    Add(
                        $"                var {field}Has = __loumQuery!.HeldHas(__loumLoop, {term.HeldIndex}, __loumRow); // !: a row only after MoveNext, which a default enumerator fails"
                    );
                }
                Add($"                return new({string.Join(", ", arguments)});");
                Add("            }");
            }
            Add("        }");
            Add("");

            Add(
                "        /// <summary>Moves to the next row: each column's reference a row on, or past a chunk's last row, the next chunk's first.</summary>"
            );
            Add($"        {Inline}");
            Add("        public bool MoveNext()");
            Add("        {");
            Add("            if (__loumLeft > 1)");
            Add("            {");
            Add("                __loumLeft--;");
            foreach (var (term, field) in shown)
            {
                switch (ShapeOf(term))
                {
                    case RowShape.WrittenStat:
                        Add($"                {Part(field, 0)} = ref {Walk}Next(ref {Part(field, 0)});");
                        for (var part = 1; part < StatWidth; part++)
                            Add($"                {Part(field, part)} = ref {Walk}NextRead(in {Part(field, part)});");
                        break;
                    case RowShape.Stat:
                        for (var part = 0; part < StatWidth; part++)
                            Add($"                {Part(field, part)} = ref {Walk}NextRead(in {Part(field, part)});");
                        break;
                    case RowShape.Write:
                        Add($"                {field} = ref {Walk}Next(ref {field});");
                        break;
                    case RowShape.Read:
                        Add($"                {field} = ref {Walk}NextRead(in {field});");
                        break;
                    case RowShape.Trait or RowShape.WrittenTrait:
                        StepTrait(term, field, "                ", $"{field}Step");
                        break;
                    default:
                        break; // a prefab's one value: the same for every row of the chunk
                }
            }
            Add("                return true;");
            Add("            }");
            Add(heldQuery ? "            return __loumNextRun();" : "            return __loumNextChunk();");
            Add("        }");
            Add("");

            // Decision 511: a trait's stats stepped `rows` of its step each, its table's a row, its type's not at all.
            void StepTrait(Term term, string field, string at, string rows)
            {
                for (var s = 0; s < term.Stats.Items.Length; s++)
                {
                    for (var part = 0; part < StatWidth; part++)
                    {
                        var name = TraitPart(field, s, part);
                        Add(
                            part == 0 && ShapeOf(term) == RowShape.WrittenTrait
                                ? $"{at}{name} = ref {Walk}Skip(ref {name}, {rows});"
                                : $"{at}{name} = ref {Walk}SkipRead(in {name}, {rows});"
                        );
                    }
                }
            }

            if (heldQuery)
            {
                Add(
                    "        // Decision 511: past a run's last row, the next run of rows holding what the query asks in this chunk,"
                );
                Add("        // each reference moved there; past the chunk's last run, the next chunk's first.");
                Add("        private bool __loumNextRun()");
                Add("        {");
                Add(
                    "            if (__loumLoop != 0 && __loumCount < __loumChunkRows && __loumQuery is { } __loumOwner)"
                );
                Add("            {");
                Add(
                    "                var __loumStart = __loumOwner.NextRun(__loumLoop, __loumCount, out var __loumEnd);"
                );
                Add("                if (__loumStart >= 0)");
                Add("                {");
                Add("                    __loumSkip(__loumStart - __loumCount + 1); // from the last run's last row");
                Add("                    __loumLeft = __loumEnd - __loumStart;");
                Add("                    __loumCount = __loumEnd;");
                Add("                    return true;");
                Add("                }");
                Add("            }");
                Add("            return __loumNextChunk();");
                Add("        }");
                Add("");
                Add("        // Every per-row reference `rows` rows on: a jump over rows the query's bits leave out.");
                Add("        private void __loumSkip(int rows)");
                Add("        {");
                foreach (var (term, field) in shown)
                {
                    switch (ShapeOf(term))
                    {
                        case RowShape.WrittenStat or RowShape.Stat:
                            for (var part = 0; part < StatWidth; part++)
                            {
                                var name = Part(field, part);
                                Add(
                                    part == 0 && ShapeOf(term) == RowShape.WrittenStat
                                        ? $"            {name} = ref {Walk}Skip(ref {name}, rows);"
                                        : $"            {name} = ref {Walk}SkipRead(in {name}, rows);"
                                );
                            }
                            break;
                        case RowShape.Write:
                            Add($"            {field} = ref {Walk}Skip(ref {field}, rows);");
                            break;
                        case RowShape.Read:
                            Add($"            {field} = ref {Walk}SkipRead(in {field}, rows);");
                            break;
                        case RowShape.Trait or RowShape.WrittenTrait:
                            StepTrait(term, field, "            ", $"rows * {field}Step");
                            break;
                        default:
                            break; // a prefab's one value
                    }
                }
                Add("        }");
                Add("");
            }

            Add(
                "        // The next chunk with rows: each column's first reference, taken once, the loop's liveness checked by NextRows."
            );
            Add($"        {Inline}");
            Add("        private bool __loumNextChunk()");
            Add("        {");
            // No count from the last chunk while this one's references are taken: a throw among them leaves none to read.
            Add("            __loumLeft = 0;");
            Add("            __loumCount = 0;");
            if (heldQuery)
                Add("            __loumChunkRows = 0;");
            Add("            var __loumOwner = __loumQuery ?? throw new global::System.InvalidOperationException(");
            Add("                \"A query's row loop comes from its foreach, never from default.\");");
            Add("            if (__loumLoop == 0)");
            Add("                __loumLoop = __loumOwner.BeginRows();");
            Add("            while (__loumOwner.NextRows(__loumLoop))");
            Add("            {");
            Add("                var __loumChunk = __loumOwner.RowsChunk(__loumLoop);");
            Add("                var __loumRows = __loumChunk.Count;");
            Add("                if (__loumRows == 0)");
            Add("                    continue;");
            if (heldQuery)
            {
                // Decision 511: the chunk's held columns once, then its first run of rows holding what the query asks.
                Add("                __loumOwner.TakeHeld(__loumLoop);");
                Add("                var __loumStart = __loumOwner.NextRun(__loumLoop, 0, out var __loumEnd);");
                Add("                if (__loumStart < 0)");
                Add("                    continue; // no row of it holds what the query asks");
            }
            Add("                __loumEntities = ref __loumChunk.FirstEntity();");
            foreach (var (term, field) in shown)
            {
                var i = term.Index;
                if (IsTrait(term))
                {
                    var h = term.HeldIndex;
                    for (var s = 0; s < term.Stats.Items.Length; s++)
                    {
                        for (var part = 0; part < StatWidth; part++)
                        {
                            Add(
                                part == 0 && ShapeOf(term) == RowShape.WrittenTrait
                                    ? $"                {TraitPart(field, s, part)} = ref __loumOwner.HeldStat(__loumLoop, {h}, {s}, {part});"
                                    : $"                {TraitPart(field, s, part)} = ref __loumOwner.ReadHeldStat(__loumLoop, {h}, {s}, {part});"
                            );
                        }
                    }
                    Add($"                {field}Step = __loumOwner.HeldStep(__loumLoop, {h});");
                    continue;
                }
                if (ShapeOf(term) is RowShape.WrittenStat or RowShape.Stat)
                {
                    Add(
                        ShapeOf(term) == RowShape.WrittenStat
                            ? $"                {Part(field, 0)} = ref __loumChunk.StatFirst({i});"
                            : $"                {Part(field, 0)} = ref __loumChunk.ReadStatFirst({i}, 0);"
                    );
                    for (var part = 1; part < StatWidth; part++)
                        Add($"                {Part(field, part)} = ref __loumChunk.ReadStatFirst({i}, {part});");
                    continue;
                }
                var first = ShapeOf(term) switch
                {
                    RowShape.Write => $"__loumChunk.First<{term.Component}>({i})",
                    RowShape.Read => $"__loumChunk.ReadFirst<{term.Component}>({i})",
                    _ => $"__loumChunk.Shared<{term.Component}>({i})",
                };
                if (!term.Optional)
                {
                    Add($"                {field} = ref {first};");
                    continue;
                }
                Add($"                {field}Has = __loumChunk.IsSet({i});");
                Add($"                if ({field}Has)");
                Add($"                    {field} = ref {first};");
                Add("                else");
                Add($"                    {field} = ref {Walk}Nothing<{term.Component}>();");
            }
            foreach (var variable in variables)
                Add($"                {Value(variable)} = __loumChunk.Var({Var(variable)});");
            // Counted only once every reference is taken: a throw above leaves no count to step the last chunk's on.
            if (heldQuery)
            {
                Add("                if (__loumStart > 0)");
                Add("                    __loumSkip(__loumStart);");
                Add("                __loumChunkRows = __loumRows;");
                Add("                __loumLeft = __loumEnd - __loumStart;");
                Add("                __loumCount = __loumEnd;");
            }
            else
            {
                Add("                __loumLeft = __loumRows;");
                Add("                __loumCount = __loumRows;");
            }
            Add("                return true;");
            Add("            }");
            // Past the last chunk, no count and no reference into a column: a row read by hand there reads nothing.
            Add("            __loumLeft = 0;");
            Add("            __loumCount = 0;");
            Add($"            __loumEntities = ref {Walk}Nothing<{Ecs}Entity>();");
            foreach (var (term, field) in shown)
            {
                if (IsTrait(term))
                {
                    for (var s = 0; s < term.Stats.Items.Length; s++)
                    {
                        for (var part = 0; part < StatWidth; part++)
                            Add($"            {TraitPart(field, s, part)} = ref {Walk}Nothing<int>();");
                    }
                    continue;
                }
                if (ShapeOf(term) is RowShape.WrittenStat or RowShape.Stat)
                {
                    for (var part = 0; part < StatWidth; part++)
                        Add($"            {Part(field, part)} = ref {Walk}Nothing<int>();");
                    continue;
                }
                Add($"            {field} = ref {Walk}Nothing<{term.Component}>();");
            }
            Add("            return false;");
            Add("        }");
            Add("");
            Add("        /// <summary>Ends the native loop.</summary>");
            Add("        public void Dispose()");
            Add("        {");
            Add("            if (__loumLoop == 0)");
            Add("                return;");
            Add("            __loumQuery?.EndRows(__loumLoop);");
            Add("            __loumLoop = 0;");
            Add("        }");
            Add("    }");
            Add("");

            Add(
                "    /// <summary>One row: an entity the query matched, a property per term, valid until the loop moves on.</summary>"
            );
            Add($"    [{Ecs}LoopScoped(Row = true)]");
            Add("    public readonly ref struct Row");
            Add("    {");
            Add($"        private readonly ref readonly {Ecs}Entity __loumEntities;");
            Add("        private readonly int __loumIndex;");
            foreach (var (term, field) in shown)
            {
                Add($"        private readonly {Held(term)} {field};");
                if (term.Optional)
                    Add($"        private readonly bool {field}Has;");
            }
            foreach (var variable in variables)
                Add($"        private readonly {Ecs}Entity {Value(variable)};");
            Add("");
            var parameters = new List<string> { $"ref readonly {Ecs}Entity __loumEntities", "int __loumIndex" };
            foreach (var (term, field) in shown)
            {
                parameters.Add($"{Held(term)} {field}");
                if (term.Optional)
                    parameters.Add($"bool {field}Has");
            }
            parameters.AddRange(variables.Select(v => $"{Ecs}Entity {Value(v)}"));
            Add($"        {Inline}");
            Add($"        internal Row({string.Join(", ", parameters)})");
            Add("        {");
            Add("            this.__loumEntities = ref __loumEntities;");
            Add("            this.__loumIndex = __loumIndex;");
            foreach (var (term, field) in shown)
            {
                Add(
                    ShapeOf(term) is RowShape.WrittenStat or RowShape.Stat or RowShape.Trait or RowShape.WrittenTrait
                        ? $"            this.{field} = {field};"
                        : $"            this.{field} = ref {field};"
                );
                if (term.Optional)
                    Add($"            this.{field}Has = {field}Has;");
            }
            foreach (var variable in variables)
                Add($"            this.{Value(variable)} = {Value(variable)};");
            Add("        }");
            Add("");
            Add("        /// <summary>The row's entity.</summary>");
            Add($"        public {Ecs}Entity Entity => {Walk}At(in __loumEntities, __loumIndex);");
            foreach (var (term, field) in shown)
            {
                var property = Escape(term.Property);
                var shape = ShapeOf(term);
                var summary = shape switch
                {
                    RowShape.WrittenStat =>
                        $"{term.ComponentName}: this row's stat, changed in place within its limits.",
                    RowShape.Stat => $"{term.ComponentName}: this row's stat as read, its modifiers applied.",
                    RowShape.WrittenTrait =>
                        $"{term.ComponentName}: this row's trait, its stats changed in place within their limits.",
                    RowShape.Trait =>
                        $"{term.ComponentName}: this row's trait, its stats as read, their modifiers applied.",
                    RowShape.Write => $"{term.ComponentName}: this row's, written in place.",
                    RowShape.Shared => $"{term.ComponentName}: its prefab's one value, read only.",
                    _ => $"{term.ComponentName}: this row's, read only.",
                };
                var returned = shape is RowShape.Stat or RowShape.WrittenStat or RowShape.Trait or RowShape.WrittenTrait
                    ? field
                    : "ref " + field;
                Add("");
                if (!term.Optional)
                {
                    Add($"        /// <summary>{summary}</summary>");
                    Add($"        public {Held(term)} {property} => {returned};");
                    continue;
                }
                Add($"        /// <summary>Whether this row has {term.Property}.</summary>");
                Add($"        public bool Has{term.Property} => {field}Has;");
                Add("");
                Add($"        /// <summary>{summary} Only when Has{term.Property}.</summary>");
                Add($"        public {Held(term)} {property}");
                Add("        {");
                Add("            get");
                Add("            {");
                Add($"                if (!{field}Has)");
                Add("                    throw new global::System.InvalidOperationException(");
                Add(
                    $"                        \"This row has no {term.Property}: read it when Has{term.Property} says it has.\");"
                );
                Add($"                return {returned};");
                Add("            }");
                Add("        }");
            }
            foreach (var variable in variables)
            {
                Add("");
                Add($"        /// <summary>The target ${variable} matched for this row.</summary>");
                Add($"        public {Ecs}Entity {Escape(Pascal(variable))} => {Value(variable)};");
            }
            Add("    }");
        }
    }

    // How a term reaches a row (decision 510): the loop by row keeps each chunk's columns, read once a chunk, and a row
    // takes a reference into each at its place, so the same row reads every term with no call.
    private enum RowShape
    {
        Read, // a per-unit column read: ref readonly
        Write, // a per-unit column written: ref
        Shared, // a prefab's one value: ref readonly, the column holding it alone, or nothing when an optional misses
        Stat, // a stat read: its Bounded, modifiers applied
        WrittenStat, // a stat written in place: its BoundedRef
        Trait, // decision 511: a named trait's stats read, its component's value, each a Bounded
        WrittenTrait, // its stats written in place: its component's Ref, each a BoundedRef
    }

    private static RowShape ShapeOf(Term term) =>
        term.Held ? (term.Op == Op.Write ? RowShape.WrittenTrait : RowShape.Trait)
        : term.Stat ? (term.Op == Op.Write ? RowShape.WrittenStat : RowShape.Stat)
        : term.Kind is "SharedFixed" or "SharedState" ? RowShape.Shared
        : term.Op == Op.Write ? RowShape.Write
        : RowShape.Read;
}

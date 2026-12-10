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
    );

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
        foreach (var attribute in termAttributes)
        {
            var op = OpOf(attribute).GetValueOrDefault(); // termAttributes holds only those OpOf matched
            if (attribute.AttributeClass is not { TypeArguments.Length: 1 } attributeClass)
                continue;
            var component = attributeClass.TypeArguments[0];
            var componentName = component.Name;
            var stat = component.ToDisplayString() == StatType && component.ContainingAssembly?.Name == "Loum";
            var kind = stat ? "Stat" : KindOf(component);
            var target =
                attribute.ConstructorArguments.Length == 1 ? attribute.ConstructorArguments[0].Value as string : null;
            var optional =
                attribute.NamedArguments.FirstOrDefault(argument => argument.Key == "Optional").Value.Value is true;
            var customName =
                attribute.NamedArguments.FirstOrDefault(argument => argument.Key == "Name").Value.Value as string;

            if (kind == null)
                problems.Add(new Problem(Diagnostics.Unmarked.Id, name, componentName));
            if (kind == "Sparse")
                problems.Add(new Problem(Diagnostics.SparseTerm.Id, name, componentName));
            if (stat && (op is not (Op.Read or Op.Write) || optional || target == null))
                problems.Add(new Problem(Diagnostics.StatTerm.Id, name));
            if (op == Op.Write && kind is not (null or "State" or "Derived" or "Stat" or "Sparse"))
                problems.Add(new Problem(Diagnostics.WriteNotState.Id, name, componentName, kind));
            if (op is Op.Read or Op.Write && kind == "Tag")
                problems.Add(new Problem(Diagnostics.ReadsTag.Id, name, componentName));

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
            );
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
            "    /// <summary>How many entities match now; an entity counts once per value of the variables.</summary>"
        );
        Add("    public int Count() => __loumBuilt.Count();");
        Add("");
        Add("    /// <summary>Frees the query now; its world frees it anyway.</summary>");
        Add("    public void Dispose() => __loumQuery?.Dispose();");
        Add("");
        Add(
            "    /// <summary>The loop by row (decision 510): each entity matched in turn, once per value of the variables, with a property per term.</summary>"
        );
        Add($"    public Enumerator GetEnumerator() => new(__loumBuilt.GetEnumerator(){varFields});");
        Add("");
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

        Add("    /// <summary>One chunk: the rows of one table, its spans valid until the loop moves on.</summary>");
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
                Add($"        public global::Loum.Ecs.ReadOnlyBoundedSpan {property} => __loumChunk.ReadStat({i});");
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
        Rows();
        Add("}");

        foreach (var _ in query.Containers)
        {
            indent = indent.Substring(4);
            code.AppendLine($"{indent}}}");
        }
        return code.ToString();

        // The loop by row and its row (decision 510): a ref struct per row giving a property per term, `ref` for a
        // written one, `Has` for an optional one, the row's entity and each variable's target; allocation-free, its
        // columns read once a chunk.
        void Rows()
        {
            const string Span = "global::System.Span";
            const string ReadOnlySpan = "global::System.ReadOnlySpan";
            static string Value(string variable) => "__loumValue_" + variable;
            var shown = terms
                .Select((term, k) => (Term: term, Field: "__loumTerm" + k))
                .Where(t => t.Term.Property != "")
                .ToList();

            // Each term's columns as the loop keeps them, and what a row holds of them.
            static string Column(Term term) =>
                ShapeOf(term) switch
                {
                    RowShape.WrittenStat => $"{Ecs}BoundedSpan",
                    RowShape.Stat => $"{Ecs}ReadOnlyBoundedSpan",
                    RowShape.Write => $"{Span}<{term.Component}>",
                    _ => $"{ReadOnlySpan}<{term.Component}>",
                };
            static string Held(Term term) =>
                ShapeOf(term) switch
                {
                    RowShape.WrittenStat => $"{Ecs}BoundedRef",
                    RowShape.Stat => "global::Loum.Values.Bounded",
                    RowShape.Write => $"ref {term.Component}",
                    _ => $"ref readonly {term.Component}",
                };
            static string Load(Term term)
            {
                var i = term.Index;
                return ShapeOf(term) switch
                {
                    RowShape.WrittenStat => $"__loumChunk.Stat({i})",
                    RowShape.Stat => $"__loumChunk.ReadStat({i})",
                    RowShape.Write => $"__loumChunk.Field<{term.Component}>({i})",
                    RowShape.Read => $"__loumChunk.ReadField<{term.Component}>({i})",
                    _ when term.Optional =>
                        $"__loumChunk.IsSet({i}) ? new {ReadOnlySpan}<{term.Component}>(in __loumChunk.Shared<{term.Component}>({i})) : default",
                    _ => $"new {ReadOnlySpan}<{term.Component}>(in __loumChunk.Shared<{term.Component}>({i}))",
                };
            }

            Add(
                "    /// <summary>The native loop underneath, by row: it ends in Dispose, which foreach calls even on break.</summary>"
            );
            Add("    public ref struct Enumerator");
            Add("    {");
            Add($"        private {Ecs}Query.Enumerator __loumInner;");
            Fields("        ");
            Add($"        private {ReadOnlySpan}<{Ecs}Entity> __loumEntities;");
            foreach (var (term, field) in shown)
                Add($"        private {Column(term)} {field};");
            foreach (var variable in variables)
                Add($"        private {Ecs}Entity {Value(variable)};");
            Add("        private int __loumRow;");
            Add("        private int __loumCount;");
            Add("");
            Add($"        internal Enumerator({Ecs}Query.Enumerator __loumInner{varParameters})");
            Add("        {");
            Add("            this.__loumInner = __loumInner;");
            Assign("            ");
            Add("        }");
            Add("");
            Add("        /// <summary>The current row: only after MoveNext, until the loop moves on.</summary>");
            Add("        public readonly Row Current");
            Add("        {");
            Add("            get");
            Add("            {");
            Add("                if ((uint)__loumRow >= (uint)__loumCount || !__loumInner.Running)");
            Add("                    throw new global::System.InvalidOperationException(");
            Add(
                "                        \"A query's row exists only after MoveNext, inside its loop: iterate the query with foreach.\");"
            );
            var arguments =
                string.Concat(shown.Select(t => ", " + t.Field))
                + string.Concat(variables.Select(v => ", " + Value(v)));
            Add($"                return new(__loumRow, __loumEntities{arguments});");
            Add("            }");
            Add("        }");
            Add("");
            Add(
                "        /// <summary>Moves to the next row, and past a chunk's last to the next chunk's first, its columns read once.</summary>"
            );
            Add("        public bool MoveNext()");
            Add("        {");
            Add("            if (++__loumRow < __loumCount)");
            Add("                return true;");
            Add("            while (__loumInner.MoveNext())");
            Add("            {");
            Add("                var __loumChunk = __loumInner.Current;");
            Add("                __loumCount = __loumChunk.Count;");
            Add("                if (__loumCount == 0)");
            Add("                    continue;");
            Add("                __loumRow = 0;");
            Add("                __loumEntities = __loumChunk.Entities;");
            foreach (var (term, field) in shown)
                Add($"                {field} = {Load(term)};");
            foreach (var variable in variables)
                Add($"                {Value(variable)} = __loumChunk.Var({Var(variable)});");
            Add("                return true;");
            Add("            }");
            Add("            __loumCount = 0;");
            Add("            return false;");
            Add("        }");
            Add("");
            Add("        /// <summary>Ends the native loop.</summary>");
            Add("        public void Dispose() => __loumInner.Dispose();");
            Add("    }");
            Add("");

            Add(
                "    /// <summary>One row: an entity the query matched, a property per term, valid until the loop moves on.</summary>"
            );
            Add($"    [{Ecs}LoopScoped(Row = true)]");
            Add("    public readonly ref struct Row");
            Add("    {");
            Add($"        private readonly {Ecs}Entity __loumEntity;");
            foreach (var (term, field) in shown)
            {
                Add($"        private readonly {Held(term)} {field};");
                if (term.Optional)
                    Add($"        private readonly bool {field}Has;");
            }
            foreach (var variable in variables)
                Add($"        private readonly {Ecs}Entity {Value(variable)};");
            Add("");
            var parameters =
                string.Concat(shown.Select(t => $", {Column(t.Term)} {t.Field}"))
                + string.Concat(variables.Select(v => $", {Ecs}Entity {Value(v)}"));
            Add($"        internal Row(int __loumRow, {ReadOnlySpan}<{Ecs}Entity> __loumEntities{parameters})");
            Add("        {");
            Add("            this.__loumEntity = __loumEntities[__loumRow];");
            foreach (var (term, field) in shown)
            {
                var shape = ShapeOf(term);
                var at = shape == RowShape.Shared ? "0" : "__loumRow";
                var assign = shape is RowShape.Stat or RowShape.WrittenStat
                    ? $"this.{field} = {field}[{at}];"
                    : $"this.{field} = ref {field}[{at}];";
                if (!term.Optional)
                {
                    Add($"            {assign}");
                    continue;
                }
                // A column an optional term didn't match is empty: its reference stays null, never read past Has.
                Add($"            this.{field}Has = !{field}.IsEmpty;");
                Add($"            if (this.{field}Has)");
                Add($"                {assign}");
            }
            foreach (var variable in variables)
                Add($"            this.{Value(variable)} = {Value(variable)};");
            Add("        }");
            Add("");
            Add("        /// <summary>The row's entity.</summary>");
            Add($"        public {Ecs}Entity Entity => __loumEntity;");
            foreach (var (term, field) in shown)
            {
                var property = Escape(term.Property);
                var shape = ShapeOf(term);
                var summary = shape switch
                {
                    RowShape.WrittenStat =>
                        $"{term.ComponentName}: this row's stat, changed in place within its limits.",
                    RowShape.Stat => $"{term.ComponentName}: this row's stat as read, its modifiers applied.",
                    RowShape.Write => $"{term.ComponentName}: this row's, written in place.",
                    RowShape.Shared => $"{term.ComponentName}: its prefab's one value, read only.",
                    _ => $"{term.ComponentName}: this row's, read only.",
                };
                var returned = shape is RowShape.Stat or RowShape.WrittenStat ? field : "ref " + field;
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
    }

    private static RowShape ShapeOf(Term term) =>
        term.Stat ? (term.Op == Op.Write ? RowShape.WrittenStat : RowShape.Stat)
        : term.Kind is "SharedFixed" or "SharedState" ? RowShape.Shared
        : term.Op == Op.Write ? RowShape.Write
        : RowShape.Read;
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Loum.Generators.Data;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Generators.Commands;

/// <summary>
/// Writes an assembly's command catalogue (#226), <c>LoumCommands.Catalogue</c>: each command kind a system of the
/// assembly handles (<c>ICommandHandler&lt;T&gt;</c>), its name for a console (its type's in snake_case, or its
/// <c>[ConsoleName]</c>), its help and its fields' from its doc comment, its fields' types, its refusals' names
/// (<c>[Refusals]</c>), and a method that makes it from its values and sends it, so a console shows and sends the game's
/// commands with no reflection and no knowledge of their types. Each query kind the assembly answers
/// (<c>IQueryHandler&lt;TQuery, TAnswer&gt;</c>, decision 517) is in the same catalogue, by the same rules, with a
/// method that makes it and asks it; and, in the assembly that declares <c>Loum.Presentation.SimSession</c>, Loum's,
/// a method a presenter asks it by, <c>session.CrewOf(site)</c>, in <c>LoumQueries</c>. A game's sim assembly never
/// names the session (CSharpRules A1): its queries' methods are written in its presenter's assembly, by
/// Loum.Presentation.Generators (#382). A struct both a command and a query, or answering several
/// <c>IQuery&lt;T&gt;</c>, is an error (#390), as is one of Loum's queries whose method's name the session or another
/// query takes. A
/// <c>[DevOnly]</c> command or query is written inside <c>#if LOUM_NAMES</c>, a <c>[ConsoleHidden]</c> one not at all,
/// nor one only its own file or type can name. Nothing is written for an assembly with neither.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class CommandsGenerator : IIncrementalGenerator
{
    private const string Handler = "Loum.Core.ICommandHandler<T>";
    private const string QueryHandler = "Loum.Core.IQueryHandler<TQuery, TAnswer>";
    private const string Query = "Loum.Core.IQuery<TAnswer>";
    private const string Hidden = "Loum.Core.ConsoleHiddenAttribute";
    private const string DevOnly = "Loum.Core.DevOnlyAttribute";
    private const string NameMark = "Loum.Core.ConsoleNameAttribute";
    private const string Refusals = "Loum.Core.RefusalsAttribute";
    private const string Ref = "Loum.Authoring.Ref<T>";
    private const string SectionData = "Loum.Authoring.ISectionData<T>";
    private const string SectionMark = "Loum.Authoring.SectionDataAttribute";
    private const string Session = "Loum.Presentation.SimSession";
    private const string Core = "global::Loum.Core";
    private const string Presentation = "global::Loum.Presentation";

    private static readonly Regex ConsoleName = new(
        "^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    private static readonly SymbolDisplayFormat Qualified =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
                | SymbolDisplayMiscellaneousOptions.UseSpecialTypes
        );

    /// <summary>Sets up the pipeline: the commands and queries the assembly's handlers take, then its catalogue.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var commands = context
            .SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is TypeDeclarationSyntax { BaseList: not null },
                static (syntax, token) => Handled(syntax, token)
            )
            .Collect()
            .Select(
                static (all, _) =>
                    new EquatableArray<Command>(
                        all.SelectMany(found => found)
                            .GroupBy(command => command.Type)
                            .Select(Merged)
                            .OrderBy(command => command.Name, StringComparer.Ordinal)
                            .ThenBy(command => command.Type, StringComparer.Ordinal)
                            .ToImmutableArray()
                    )
            );
        var assembly = context.CompilationProvider.Select(static (compilation, _) => TargetOf(compilation));
        var named = commands.Combine(assembly).Select(static (pair, _) => Named(pair.Left, pair.Right));
        context.RegisterSourceOutput(named, static (output, all) => Report(output, all));

        // What's written holds no place in a file: an edit that only moves a command re-reports its errors and
        // rewrites nothing.
        var written = named.Select(static (all, _) => Written(all));
        context.RegisterSourceOutput(
            written.Combine(assembly),
            static (output, input) => Write(output, input.Left, input.Right)
        );
    }

    // The assembly written for, with its session's members' names when it declares the session: Loum alone does.
    private static Target TargetOf(Compilation compilation)
    {
        if (
            compilation.GetTypeByMetadataName(Session) is not { } session
            || !SymbolEqualityComparer.Default.Equals(session.ContainingAssembly, compilation.Assembly)
        )
        {
            return new Target(compilation.AssemblyName ?? "", false, default);
        }

        // Its own and its bases', object's Equals among them: a call reaches any of them before an extension method.
        var members = Bases(session)
            .SelectMany(type => type.GetMembers())
            .Select(member => member.Name)
            .Distinct()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToImmutableArray();
        return new Target(compilation.AssemblyName ?? "", true, new EquatableArray<string>(members));
    }

    // The answers a struct says it has, IQuery<int>: a command's none, a query's one.
    private static List<string> Answers(INamedTypeSymbol command) =>
        command
            .AllInterfaces.Where(each => each.OriginalDefinition.ToDisplayString() == Query)
            .Select(each => $"IQuery<{each.TypeArguments[0].ToDisplayString()}>")
            .ToList();

    // The type and each type it derives from, object last.
    private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? each = type; each is not null; each = each.BaseType)
            yield return each;
    }

    // One struct as each of its handlers takes it, as one, with the errors of each: a struct handled as a command and
    // as a query is LOUM1610 on its command's description, so neither is picked silently.
    private static Command Merged(IGrouping<string, Command> group) =>
        group.First() with
        {
            Problems = new EquatableArray<Problem>(
                group.SelectMany(command => command.Problems).Distinct().ToImmutableArray()
            ),
        };

    // The commands and queries a type handles that the catalogue may name: each described, its errors with it.
    private static EquatableArray<Command> Handled(GeneratorSyntaxContext syntax, CancellationToken token)
    {
        if (syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, token) is not INamedTypeSymbol type)
            return default;
        var compilation = syntax.SemanticModel.Compilation;
        var found = ImmutableArray.CreateBuilder<Command>();
        foreach (var handled in type.AllInterfaces) // a system may inherit its handling from a generic base
        {
            var definition = handled.OriginalDefinition.ToDisplayString();
            var query = definition == QueryHandler;
            if (
                (definition != Handler && !query)
                || handled.TypeArguments[0] is not INamedTypeSymbol { TypeKind: TypeKind.Struct } command
            )
            {
                continue;
            }

            if (!Hides(command) && Nameable(command, compilation))
            {
                found.Add(Describe(command, query ? handled.TypeArguments[1] : null, token));
            }
            else if (!query && Answers(command) is { Count: > 0 } asks)
            {
                // Out of consoles, yet sent and asked: LOUM1610 alone, the console's rules not its.
                found.Add(
                    new Command(
                        command.ToDisplayString(Qualified),
                        command.Name,
                        "",
                        "",
                        false,
                        null,
                        default,
                        default,
                        Place.Nowhere,
                        new EquatableArray<Problem>([
                            new Problem(
                                Diagnostics.BothKinds,
                                Place.Of(command),
                                command.Name,
                                string.Join(" and ", asks)
                            ),
                        ])
                    )
                );
            }
        }

        return new EquatableArray<Command>(found.ToImmutable());
    }

    /// <summary>
    /// The command kinds <paramref name="type"/> handles: each struct <c>T</c> of an <c>ICommandHandler&lt;T&gt;</c> it
    /// implements, a generic base's among them. What the command log writes (#304); a query, asked and never sent, is
    /// none.
    /// </summary>
    internal static IEnumerable<INamedTypeSymbol> KindsHandledBy(INamedTypeSymbol type)
    {
        foreach (var handled in type.AllInterfaces) // a system may inherit its handling from a generic base
        {
            if (
                handled.OriginalDefinition.ToDisplayString() == Handler
                && handled.TypeArguments[0] is INamedTypeSymbol { TypeKind: TypeKind.Struct } command
            )
            {
                yield return command;
            }
        }
    }

    /// <summary>Whether code generated in <paramref name="compilation"/> can name <paramref name="command"/>: accessible to it, and in no file-local type.</summary>
    internal static bool Nameable(INamedTypeSymbol command, Compilation compilation) =>
        compilation.IsSymbolAccessibleWithin(command, compilation.Assembly) && !FileLocal(command); // accessible to the compilation, yet no other file can name it

    /// <summary>Whether <paramref name="command"/> is left out of consoles, <c>[ConsoleHidden]</c>.</summary>
    internal static bool Hides(INamedTypeSymbol command) => Has(command, Hidden);

    /// <summary>A command kind's name (#226): its <c>[ConsoleName]</c>'s, else its type's in snake_case.</summary>
    internal static string NameOf(INamedTypeSymbol command) =>
        Mark(command, NameMark)?.ConstructorArguments.FirstOrDefault().Value as string
        ?? DataGenerator.Snake(command.Name);

    /// <summary>Whether <paramref name="name"/> is a command's name: lowercase words of letters, digits and <c>_</c>, joined by dots.</summary>
    internal static bool IsName(string name) => ConsoleName.IsMatch(name);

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

    // A command, or a query when it names its answer's type.
    private static Command Describe(INamedTypeSymbol command, ITypeSymbol? answer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var place = Place.Of(command);
        var problems = new List<Problem>();
        var name = NameOf(command);
        if (!IsName(name))
            problems.Add(new Problem(Diagnostics.BadName, place, command.Name, name));
        else if (Loum.Presentation.Console.ConsoleOwnNames.Contains(name))
            problems.Add(new Problem(Diagnostics.ConsolesOwn, place, command.Name, name));

        var asks = Answers(command);
        if (answer is null && asks.Count > 0)
            problems.Add(new Problem(Diagnostics.BothKinds, place, command.Name, string.Join(" and ", asks)));
        else if (asks.Count > 1)
            problems.Add(new Problem(Diagnostics.TwoAnswers, place, command.Name, string.Join(" and ", asks)));

        var reasons = ImmutableArray.CreateBuilder<Reason>();
        if (answer is not null && Has(command, Refusals))
        {
            problems.Add(new Problem(Diagnostics.RefusedQuery, place, command.Name)); // it's answered, never refused
        }
        else if (Mark(command, Refusals) is { } refusals)
        {
            // Codes a CommandRejected.Reason, an int, holds whole.
            if (
                refusals.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol
                {
                    TypeKind: TypeKind.Enum,
                    EnumUnderlyingType.SpecialType: SpecialType.System_Int32
                        or SpecialType.System_Int16
                        or SpecialType.System_UInt16
                        or SpecialType.System_Byte
                        or SpecialType.System_SByte,
                } e
            )
            {
                foreach (var member in e.GetMembers().OfType<IFieldSymbol>())
                {
                    if (member.HasConstantValue)
                        reasons.Add(new Reason(Convert.ToInt32(member.ConstantValue, null), member.Name));
                }
            }
            else
            {
                var named = refusals.ConstructorArguments.FirstOrDefault().Value as ITypeSymbol;
                problems.Add(new Problem(Diagnostics.NotEnum, place, command.Name, named?.ToDisplayString() ?? "?"));
            }
        }

        var (summary, parameters) = DocComments.Of(command);
        var primary = command.InstanceConstructors.FirstOrDefault(constructor =>
            constructor.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax(token) is RecordDeclarationSyntax
            )
        );
        var fields = ImmutableArray.CreateBuilder<Field>();
        // A command with no state has no fields: made by its parameterless constructor.
        var stateless = !command.GetMembers().OfType<IFieldSymbol>().Any(field => !field.IsStatic);
        if (primary is null || !command.IsRecord)
        {
            if (!stateless)
            {
                problems.Add(
                    new Problem(
                        Diagnostics.NotPositional,
                        place,
                        command.Name,
                        answer is null ? "a command" : "a query"
                    )
                );
            }
        }
        else
        {
            foreach (var parameter in primary.Parameters)
            {
                parameters.TryGetValue(parameter.Name, out var help);
                var (kind, type) = Kind(parameter.Type);
                fields.Add(
                    new Field(
                        DataGenerator.Snake(parameter.Name),
                        help ?? "",
                        kind,
                        type,
                        Camel(parameter.Name),
                        parameter.Type.ToDisplayString(Qualified)
                    )
                );
            }
        }

        return new Command(
            command.ToDisplayString(Qualified),
            command.Name,
            name,
            summary,
            Has(command, DevOnly),
            answer?.ToDisplayString(Qualified),
            new EquatableArray<Field>(fields.ToImmutable()),
            new EquatableArray<Reason>(reasons.OrderBy(reason => reason.Code).ToImmutableArray()),
            place,
            new EquatableArray<Problem>(problems.ToImmutableArray())
        );
    }

    // How a field is read: an enum by its members, a Ref to a section's entry by its key, any other type as a value.
    private static (FieldKind Kind, string Type) Kind(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum)
            return (FieldKind.Enum, type.ToDisplayString(Qualified));
        if (
            type is INamedTypeSymbol { IsGenericType: true } named
            && named.OriginalDefinition.ToDisplayString() == Ref
            && named.TypeArguments[0] is INamedTypeSymbol entry
            && (
                entry.AllInterfaces.Any(candidate => candidate.OriginalDefinition.ToDisplayString() == SectionData)
                // Of this compilation: the interface comes from the data generator's output, which this one can't see.
                || Has(entry, SectionMark)
            )
        )
        {
            return (FieldKind.Entry, entry.ToDisplayString(Qualified));
        }

        return (FieldKind.Value, type.ToDisplayString(Qualified));
    }

    // A record's parameter as a method's: Target, target; an @ before a keyword, @event.
    private static string Camel(string name)
    {
        var camel = name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name.Substring(1);
        return SyntaxFacts.GetKeywordKind(camel) == SyntaxKind.None ? camel : "@" + camel;
    }

    // The commands and queries with the errors their names give: a console name an earlier one takes (LOUM1604); and,
    // where the assembly declares the session, a query whose method's name the session or an earlier query takes
    // (LOUM1612), which the session's member would hide or which would be written twice.
    private static EquatableArray<Command> Named(EquatableArray<Command> commands, Target target)
    {
        var names = new Dictionary<string, Command>(StringComparer.Ordinal);
        var methods = new Dictionary<string, Command>(StringComparer.Ordinal); // a method's name: its query
        var result = ImmutableArray.CreateBuilder<Command>(commands.Items.Length);
        foreach (var command in commands)
        {
            Problem? taken = null;
            // One out of consoles, an error already (LOUM1610), takes no name and isn't checked further.
            if (command.Name.Length == 0)
            {
                result.Add(command);
                continue;
            }

            if (names.TryGetValue(command.Name, out var first))
                taken = new Problem(Diagnostics.Duplicate, command.Place, first.Display, command.Display, command.Name);
            else
                names[command.Name] = command;
            if (taken is null && target.Asks && command.Answer is not null && command.Problems.Items.Length == 0)
            {
                if (target.SessionMembers.Items.Contains(command.Display))
                {
                    taken = new Problem(
                        Diagnostics.SameMethod,
                        command.Place,
                        command.Type,
                        command.Display,
                        "the session itself"
                    );
                }
                else if (methods.TryGetValue(command.Display, out var asked))
                {
                    taken = new Problem(
                        Diagnostics.SameMethod,
                        command.Place,
                        command.Type,
                        command.Display,
                        asked.Type
                    );
                }
                else
                {
                    methods[command.Display] = command;
                }
            }

            result.Add(
                taken is null
                    ? command
                    : command with
                    {
                        Problems = new EquatableArray<Problem>(command.Problems.Items.Add(taken)),
                    }
            );
        }

        return new EquatableArray<Command>(result.MoveToImmutable());
    }

    // Each command's and query's errors.
    private static void Report(SourceProductionContext output, EquatableArray<Command> commands)
    {
        foreach (var command in commands)
        {
            foreach (var problem in command.Problems)
                output.ReportDiagnostic(problem.ToDiagnostic());
        }
    }

    // The commands and queries written, none with an error, each without its place; null when the assembly has
    // neither, so no catalogue (a struct out of consoles, which LOUM1610 found, is none).
    private static EquatableArray<Command>? Written(EquatableArray<Command> commands)
    {
        if (!commands.Any(command => command.Name.Length > 0))
            return null;
        var written = ImmutableArray.CreateBuilder<Command>();
        foreach (var command in commands)
        {
            if (command.Problems.Items.Length == 0)
                written.Add(command with { Place = Place.Nowhere });
        }

        return new EquatableArray<Command>(written.ToImmutable());
    }

    private static void Write(SourceProductionContext output, EquatableArray<Command>? written, Target target)
    {
        if (written is { } commands)
            output.AddSource("LoumCommands.g.cs", SourceText.From(Source(commands, target), Encoding.UTF8));
    }

    private static string Source(EquatableArray<Command> all, Target target)
    {
        var commands = all.Where(command => command.Answer is null).ToList();
        var queries = all.Where(command => command.Answer is not null).ToList();
        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/> by Loum.Generators (#226, decision 517)");
        text.AppendLine("#nullable disable");
        text.AppendLine($"namespace {AssemblyNamespace.Of(target.Assembly)};");
        text.AppendLine();
        text.AppendLine(
            "/// <summary>The assembly's commands and queries, for a console or a command line: written from its handlers.</summary>"
        );
        text.AppendLine("public static class LoumCommands");
        text.AppendLine("{");
        text.AppendLine(
            "    /// <summary>Each command and query kind its systems handle, by name; a release build's without the dev-only ones.</summary>"
        );
        text.AppendLine($"    public static {Core}.CommandCatalogue Catalogue {{ get; }} =");
        text.AppendLine("        new(");
        text.AppendLine("            [");
        // The dev-only ones among the others by name: a release build leaves them out, and none is found by place.
        foreach (var command in commands)
        {
            if (command.DevOnly)
                text.AppendLine("#if LOUM_NAMES");
            text.AppendLine($"                new {Core}.CommandInfo(");
            text.AppendLine($"                    {Literal(command.Name)},");
            text.AppendLine($"                    {Literal(command.Summary)},");
            text.AppendLine($"                    {Fields(command)},");
            text.AppendLine(
                command.Reasons.Items.Length == 0
                    ? "                    [],"
                    : $"                    [{string.Join(", ", command.Reasons.Select(reason => $"({reason.Code}, {Literal(reason.Name)})"))}],"
            );
            text.AppendLine($"                    static (sink, values) => sink.Send({Made(command)})");
            text.AppendLine("                ),");
            if (command.DevOnly)
                text.AppendLine("#endif");
        }

        if (queries.Count == 0)
        {
            text.AppendLine("            ]");
        }
        else
        {
            text.AppendLine("            ],");
            text.AppendLine("            [");
            foreach (var query in queries)
            {
                if (query.DevOnly)
                    text.AppendLine("#if LOUM_NAMES");
                text.AppendLine($"                new {Core}.QueryInfo(");
                text.AppendLine($"                    {Literal(query.Name)},");
                text.AppendLine($"                    {Literal(query.Summary)},");
                text.AppendLine($"                    {Fields(query)},");
                text.AppendLine(
                    $"                    static (sink, values) => sink.Ask<{query.Type}, {query.Answer}>({Made(query)})"
                );
                text.AppendLine("                ),");
                if (query.DevOnly)
                    text.AppendLine("#endif");
            }

            text.AppendLine("            ]");
        }

        text.AppendLine("        );");
        text.AppendLine("}");
        if (queries.Count > 0 && target.Asks)
            AskMethods(text, queries);
        return text.ToString();
    }

    // Each query's method on a presenter's session: session.CrewOf(site).
    private static void AskMethods(StringBuilder text, List<Command> queries)
    {
        text.AppendLine();
        text.AppendLine(
            "/// <summary>The assembly's queries, each asked of a presenter's session by a method of its own: written from its query handlers.</summary>"
        );
        text.AppendLine("public static class LoumQueries");
        text.AppendLine("{");
        var first = true;
        foreach (var query in queries)
        {
            if (!first)
                text.AppendLine();
            first = false;
            if (query.DevOnly)
                text.AppendLine("#if LOUM_NAMES");
            // The record's first sentence, what it asks: the rest is its own page's, how to ask it among it.
            var sentence = query.Summary.IndexOf(". ", StringComparison.Ordinal) is var end and >= 0
                ? query.Summary.Substring(0, end + 1)
                : query.Summary;
            // A dev-only record's summary says so first (CSharpRules X8), as the method's own words already do.
            const string Dev = "Dev builds only: ";
            if (query.DevOnly && sentence.StartsWith(Dev, StringComparison.Ordinal) && sentence.Length > Dev.Length)
                sentence = char.ToUpperInvariant(sentence[Dev.Length]) + sentence.Substring(Dev.Length + 1);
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

        text.AppendLine("}");
    }

    private static string Fields(Command command) =>
        command.Fields.Items.Length == 0 ? "[]" : $"[{string.Join(", ", command.Fields.Select(FieldCode))}]";

    // The command or query made from the values read, in its fields' order.
    private static string Made(Command command)
    {
        var values = string.Join(", ", command.Fields.Select((field, at) => $"values.Read<{ValueType(field)}>({at})"));
        return $"new {command.Type}({values})";
    }

    private static string FieldCode(Field field) =>
        $"{Core}.CommandField.{field.Kind}<{field.Type}>({Literal(field.Name)}, {Literal(field.Summary)})";

    // The type a field's value is read as: an entry's is its Ref.
    private static string ValueType(Field field) =>
        field.Kind == FieldKind.Entry ? $"global::Loum.Authoring.Ref<{field.Type}>" : field.Type;

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    // Plain text in a doc comment.
    private static string Escaped(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static bool Has(ISymbol symbol, string attribute) => Mark(symbol, attribute) is not null;

    private static AttributeData? Mark(ISymbol symbol, string attribute) =>
        symbol.GetAttributes().FirstOrDefault(mark => mark.AttributeClass?.ToDisplayString() == attribute);

    // How a field is read: its CommandField factory's name.
    private enum FieldKind
    {
        Value,
        Enum,
        Entry,
    }

    // The assembly written for: its name, whether it declares a presenter's session, which the ask methods extend
    // (Loum's alone), and then the names of the session's members, which no ask method may take.
    private sealed record Target(string Assembly, bool Asks, EquatableArray<string> SessionMembers);

    // A place in a source file, by value, so the pipeline's cache compares it.
    private sealed record Place(string Path, TextSpan Span, LinePositionSpan Lines)
    {
        public static readonly Place Nowhere = new("", default, default);

        public static Place Of(ISymbol symbol)
        {
            var location = symbol.Locations.FirstOrDefault(candidate => candidate.IsInSource) ?? Location.None;
            return new Place(location.SourceTree?.FilePath ?? "", location.SourceSpan, location.GetLineSpan().Span);
        }

        public Location ToLocation() => Location.Create(Path, Span, Lines);
    }

    // An error to report, by value.
    private sealed record Problem(DiagnosticDescriptor Descriptor, Place Place, EquatableArray<string> Arguments)
    {
        public Problem(DiagnosticDescriptor descriptor, Place place, params string[] arguments)
            : this(descriptor, place, new EquatableArray<string>(arguments.ToImmutableArray())) { }

        public Diagnostic ToDiagnostic() =>
            Diagnostic.Create(Descriptor, Place.ToLocation(), Arguments.Items.Cast<object>().ToArray());
    }

    // A field: its name in snake_case, help, how it's read, and its type, an entry's its section's; and as an ask
    // method's parameter, its name and its declared type.
    private sealed record Field(
        string Name,
        string Summary,
        FieldKind Kind,
        string Type,
        string Parameter,
        string Declared
    );

    // A refusal's code and its enum member's name.
    private sealed record Reason(int Code, string Name);

    // A command or query kind: its type, name, help, whether dev-only, a query's answer type (null for a command),
    // fields, refusals, place and errors.
    private sealed record Command(
        string Type,
        string Display,
        string Name,
        string Summary,
        bool DevOnly,
        string? Answer,
        EquatableArray<Field> Fields,
        EquatableArray<Reason> Reasons,
        Place Place,
        EquatableArray<Problem> Problems
    );
}

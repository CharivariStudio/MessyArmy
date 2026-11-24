using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Loum.Generators.Components;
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
/// commands with no reflection and no knowledge of their types. A <c>[DevOnly]</c> command is written inside
/// <c>#if LOUM_NAMES</c>, a <c>[ConsoleHidden]</c> one not at all, nor one only its own file or type can name. Nothing
/// is written for an assembly with no command.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class CommandsGenerator : IIncrementalGenerator
{
    private const string Handler = "Loum.Core.ICommandHandler<T>";
    private const string Hidden = "Loum.Core.ConsoleHiddenAttribute";
    private const string DevOnly = "Loum.Core.DevOnlyAttribute";
    private const string NameMark = "Loum.Core.ConsoleNameAttribute";
    private const string Refusals = "Loum.Core.RefusalsAttribute";
    private const string Ref = "Loum.Authoring.Ref<T>";
    private const string SectionData = "Loum.Authoring.ISectionData<T>";
    private const string SectionMark = "Loum.Authoring.SectionDataAttribute";
    private const string Core = "global::Loum.Core";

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

    /// <summary>Sets up the pipeline: the commands the assembly's handlers take, then its catalogue.</summary>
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
                            .Select(group => group.First())
                            .OrderBy(command => command.Name, StringComparer.Ordinal)
                            .ThenBy(command => command.Type, StringComparer.Ordinal)
                            .ToImmutableArray()
                    )
            );
        var assembly = context.CompilationProvider.Select(static (compilation, _) => compilation.AssemblyName ?? "");
        context.RegisterSourceOutput(commands, static (output, all) => Report(output, all));

        // What's written holds no place in a file: an edit that only moves a command re-reports its errors and
        // rewrites nothing.
        var written = commands.Select(static (all, _) => Written(all));
        context.RegisterSourceOutput(
            written.Combine(assembly),
            static (output, input) => Write(output, input.Left, input.Right)
        );
    }

    // The commands a type handles that the catalogue may name: each described, its errors with it.
    private static EquatableArray<Command> Handled(GeneratorSyntaxContext syntax, CancellationToken token)
    {
        if (syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, token) is not INamedTypeSymbol type)
            return default;
        var compilation = syntax.SemanticModel.Compilation;
        var found = ImmutableArray.CreateBuilder<Command>();
        foreach (var handled in type.AllInterfaces) // a system may inherit its handling from a generic base
        {
            if (
                handled.OriginalDefinition.ToDisplayString() == Handler
                && handled.TypeArguments[0] is INamedTypeSymbol command
                && command.TypeKind == TypeKind.Struct
                && !Has(command, Hidden)
                && compilation.IsSymbolAccessibleWithin(command, compilation.Assembly)
                && !FileLocal(command) // accessible to the compilation, yet no other file can name it
            )
            {
                found.Add(Describe(command, token));
            }
        }

        return new EquatableArray<Command>(found.ToImmutable());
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

    private static Command Describe(INamedTypeSymbol command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var place = Place.Of(command);
        var problems = new List<Problem>();
        var name =
            Mark(command, NameMark)?.ConstructorArguments.FirstOrDefault().Value as string
            ?? DataGenerator.Snake(command.Name);
        if (!ConsoleName.IsMatch(name))
            problems.Add(new Problem(Diagnostics.BadName, place, command.Name, name));
        else if (Loum.Presentation.Console.ConsoleOwnNames.Contains(name))
            problems.Add(new Problem(Diagnostics.ConsolesOwn, place, command.Name, name));

        var reasons = ImmutableArray.CreateBuilder<Reason>();
        if (Mark(command, Refusals) is { } refusals)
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
                problems.Add(new Problem(Diagnostics.NotPositional, place, command.Name));
        }
        else
        {
            foreach (var parameter in primary.Parameters)
            {
                parameters.TryGetValue(parameter.Name, out var help);
                var (kind, type) = Kind(parameter.Type);
                fields.Add(new Field(DataGenerator.Snake(parameter.Name), help ?? "", kind, type));
            }
        }

        return new Command(
            command.ToDisplayString(Qualified),
            command.Name,
            name,
            summary,
            Has(command, DevOnly),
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

    // Each command's errors, and each name a second command takes.
    private static void Report(SourceProductionContext output, EquatableArray<Command> commands)
    {
        var names = new Dictionary<string, Command>(StringComparer.Ordinal);
        foreach (var command in commands)
        {
            foreach (var problem in command.Problems)
                output.ReportDiagnostic(problem.ToDiagnostic());
            if (names.TryGetValue(command.Name, out var first))
            {
                output.ReportDiagnostic(
                    new Problem(
                        Diagnostics.Duplicate,
                        command.Place,
                        first.Display,
                        command.Display,
                        command.Name
                    ).ToDiagnostic()
                );
                continue;
            }

            names[command.Name] = command;
        }
    }

    // The commands written, the first of a name and none with an error, each without its place; null when the
    // assembly has no command, so no catalogue.
    private static EquatableArray<Command>? Written(EquatableArray<Command> commands)
    {
        if (commands.Items.Length == 0)
            return null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var written = ImmutableArray.CreateBuilder<Command>();
        foreach (var command in commands)
        {
            if (names.Add(command.Name) && command.Problems.Items.Length == 0)
                written.Add(command with { Place = Place.Nowhere });
        }

        return new EquatableArray<Command>(written.ToImmutable());
    }

    private static void Write(SourceProductionContext output, EquatableArray<Command>? written, string assembly)
    {
        if (written is { } commands)
            output.AddSource("LoumCommands.g.cs", SourceText.From(Source(commands, assembly), Encoding.UTF8));
    }

    private static string Source(EquatableArray<Command> commands, string assembly)
    {
        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/> by Loum.Generators (#226)");
        text.AppendLine("#nullable disable");
        text.AppendLine($"namespace {ComponentsGenerator.Namespace(assembly)};");
        text.AppendLine();
        text.AppendLine(
            "/// <summary>The assembly's commands, for a console or a command line: written from its command handlers.</summary>"
        );
        text.AppendLine("public static class LoumCommands");
        text.AppendLine("{");
        text.AppendLine(
            "    /// <summary>Each command kind its systems handle, by name; a release build's without the dev-only ones.</summary>"
        );
        text.AppendLine($"    public static {Core}.CommandCatalogue Catalogue {{ get; }} =");
        text.AppendLine("        new(");
        text.AppendLine("            [");
        // The dev-only commands among the others by name: a release build leaves them out, and none is found by place.
        foreach (var command in commands)
        {
            if (command.DevOnly)
                text.AppendLine("#if LOUM_NAMES");
            text.AppendLine($"                new {Core}.CommandInfo(");
            text.AppendLine($"                    {Literal(command.Name)},");
            text.AppendLine($"                    {Literal(command.Summary)},");
            text.AppendLine(
                command.Fields.Items.Length == 0
                    ? "                    [],"
                    : $"                    [{string.Join(", ", command.Fields.Select(FieldCode))}],"
            );
            text.AppendLine(
                command.Reasons.Items.Length == 0
                    ? "                    [],"
                    : $"                    [{string.Join(", ", command.Reasons.Select(reason => $"({reason.Code}, {Literal(reason.Name)})"))}],"
            );
            var values = string.Join(
                ", ",
                command.Fields.Select((field, at) => $"values.Read<{ValueType(field)}>({at})")
            );
            text.AppendLine($"                    static (sink, values) => sink.Send(new {command.Type}({values}))");
            text.AppendLine("                ),");
            if (command.DevOnly)
                text.AppendLine("#endif");
        }

        text.AppendLine("            ]");
        text.AppendLine("        );");
        text.AppendLine("}");
        return text.ToString();
    }

    private static string FieldCode(Field field) =>
        $"{Core}.CommandField.{field.Kind}<{field.Type}>({Literal(field.Name)}, {Literal(field.Summary)})";

    // The type a field's value is read as: an entry's is its Ref.
    private static string ValueType(Field field) =>
        field.Kind == FieldKind.Entry ? $"global::Loum.Authoring.Ref<{field.Type}>" : field.Type;

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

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

    // A command field: its name in snake_case, help, how it's read, and its type, an entry's its section's.
    private sealed record Field(string Name, string Summary, FieldKind Kind, string Type);

    // A refusal's code and its enum member's name.
    private sealed record Reason(int Code, string Name);

    // A command kind: its type, name, help, whether dev-only, fields, refusals, place and errors.
    private sealed record Command(
        string Type,
        string Display,
        string Name,
        string Summary,
        bool DevOnly,
        EquatableArray<Field> Fields,
        EquatableArray<Reason> Reasons,
        Place Place,
        EquatableArray<Problem> Problems
    );
}

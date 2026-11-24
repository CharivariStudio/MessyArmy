using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Loum.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Presentation.Generators.Console;

/// <summary>A place in a source file, kept by value so the incremental pipeline can compare it.</summary>
internal readonly record struct Place(string Path, TextSpan Span, LinePositionSpan Lines)
{
    /// <summary>Where the symbol is first declared in source.</summary>
    public static Place Of(ISymbol symbol) =>
        Of(symbol.Locations.FirstOrDefault(location => location.IsInSource) ?? Location.None);

    /// <summary>The place of a location.</summary>
    public static Place Of(Location location) =>
        new(location.SourceTree?.FilePath ?? "", location.SourceSpan, location.GetLineSpan().Span);

    /// <summary>The place as Roslyn's location, to report at.</summary>
    public Location ToLocation() => Location.Create(Path, Span, Lines);
}

/// <summary>An error to report, by value.</summary>
internal sealed record Problem(DiagnosticDescriptor Descriptor, Place Place, EquatableArray<string> Arguments)
{
    /// <summary>An error with its message's arguments.</summary>
    public Problem(DiagnosticDescriptor descriptor, Place place, params string[] arguments)
        : this(descriptor, place, new EquatableArray<string>(arguments.ToImmutableArray())) { }

    /// <summary>The error, to report.</summary>
    public Diagnostic ToDiagnostic() =>
        Diagnostic.Create(Descriptor, Place.ToLocation(), Arguments.Items.Cast<object>().ToArray());
}

/// <summary>How a parameter's argument is read: by the console's parser of its type, or by one of its own.</summary>
internal enum ParameterKind
{
    /// <summary>A type Loum's console reads: a number, a bool, a string, a SimId.</summary>
    Loum,

    /// <summary>An enum: its own parser, by its members' names.</summary>
    Enum,

    /// <summary>A Ref to a section's entry: its own parser, by the entry's key.</summary>
    Entry,

    /// <summary>Any other type: a parser of the game's, marked [ConsoleParser], reads it.</summary>
    Game,
}

/// <summary>A command's parameter, as written: its name, help, type, and its default when it's optional.</summary>
/// <param name="Type">Its type, fully qualified; for an entry, the section's entry type.</param>
/// <param name="Default">Its default as C#; null when it's required.</param>
internal sealed record CommandParameter(string Name, string Summary, ParameterKind Kind, string Type, string? Default);

/// <summary>A command, as written: its method, name, help, parameters, whether it says anything, and dev-only.</summary>
/// <param name="Returns">Whether the method returns something the console reads; false for void.</param>
internal sealed record Command(
    string Method,
    string Name,
    string Summary,
    EquatableArray<CommandParameter> Parameters,
    bool Returns,
    bool DevOnly
);

/// <summary>
/// What the generator writes for a class with commands: its file, nesting and commands, the dev-only ones last. No
/// place in a file: a code edit that only moves the class doesn't rewrite it.
/// </summary>
internal sealed record CommandSource(
    string HintName,
    string? Namespace,
    EquatableArray<string> Containers,
    string Declaration,
    EquatableArray<Command> Commands
);

/// <summary>A parameter of a game's type, which a parser of the game's must read: checked against the marked parsers.</summary>
/// <param name="Type">The type, fully qualified: what [ConsoleParser]'s typeof gives.</param>
/// <param name="Shown">The type as the error shows it.</param>
internal sealed record GameParameter(string Method, string Name, string Type, string Shown, Place Place);

/// <summary>A class with [ConsoleCommand] methods: what's wrong with it, and what's written for it, null when nothing is.</summary>
internal sealed record CommandClass(
    string FullName,
    EquatableArray<Problem> Problems,
    EquatableArray<GameParameter> GameParameters,
    CommandSource? Source
);

/// <summary>A class marked [ConsoleParser]: the type it reads, fully qualified, and what's wrong with it.</summary>
internal sealed record ParserMark(string Type, Problem? Problem);

/// <summary>Reads a class's console commands, and a parser's mark.</summary>
internal static class CommandClasses
{
    /// <summary>The mark of a console command.</summary>
    public const string CommandAttribute = "Loum.Presentation.Console.ConsoleCommandAttribute";

    /// <summary>The mark of a game's parser.</summary>
    public const string ParserAttribute = "Loum.Presentation.Console.ConsoleParserAttribute";

    private const string Results = "Loum.Presentation.Console.ConsoleResult";
    private const string Commands = "Loum.Presentation.Console.IConsoleCommands";
    private const string Parser = "Loum.Presentation.Console.IConsoleParser<T>";
    private const string SimId = "Loum.Core.SimId";
    private const string Ref = "Loum.Authoring.Ref<T>";
    private const string SectionData = "Loum.Authoring.ISectionData<T>";
    private const string SectionMark = "Loum.Authoring.SectionDataAttribute";

    private static readonly Regex Name = new(
        "^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    private static readonly SymbolDisplayFormat Qualified =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
                | SymbolDisplayMiscellaneousOptions.UseSpecialTypes
        );

    /// <summary>The class a marked method belongs to, with every command it has.</summary>
    public static CommandClass Describe(INamedTypeSymbol type, CancellationToken token)
    {
        var problems = new List<Problem>();
        var games = new List<GameParameter>();
        var place = Place.Of(type);
        if (type.TypeKind != TypeKind.Class || type.IsStatic)
            problems.Add(new Problem(Diagnostics.NotClass, place, type.Name));
        var containers = Containers(type);
        if (!IsPartial(type) || !containers.All(IsPartial))
            problems.Add(new Problem(Diagnostics.NotPartial, place, type.Name));
        if (type.IsFileLocal)
            problems.Add(new Problem(Diagnostics.FileLocal, place, type.Name));
        if (Bases(type).FirstOrDefault(HasCommands) is { } commanding)
            problems.Add(new Problem(Diagnostics.Inherited, place, type.Name, commanding.Name));

        var commands = new List<Command>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
        {
            token.ThrowIfCancellationRequested();
            var mark = method
                .GetAttributes()
                .FirstOrDefault(attribute => attribute.AttributeClass?.ToDisplayString() == CommandAttribute);
            if (mark is null)
                continue;
            if (Read(type, method, mark, names, problems, games) is { } command)
                commands.Add(command);
        }

        // The dev-only commands last, so a release build, which leaves them out, keeps every other one's place.
        commands.Sort(
            (a, b) => a.DevOnly != b.DevOnly ? a.DevOnly.CompareTo(b.DevOnly) : string.CompareOrdinal(a.Name, b.Name)
        );
        var source =
            problems.Count > 0
                ? null
                : new CommandSource(
                    HintName(type),
                    type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : null,
                    new EquatableArray<string>(containers.Select(Declaration).ToImmutableArray()),
                    Declaration(type),
                    new EquatableArray<Command>(commands.ToImmutableArray())
                );
        return new CommandClass(
            type.ToDisplayString(),
            new EquatableArray<Problem>(problems.ToImmutableArray()),
            new EquatableArray<GameParameter>(games.ToImmutableArray()),
            source
        );
    }

    // A class whose commands the console runs: its own [ConsoleCommand] methods, or IConsoleCommands written by hand.
    private static bool HasCommands(INamedTypeSymbol type) =>
        type.AllInterfaces.Any(candidate => candidate.ToDisplayString() == Commands)
        || type.GetMembers()
            .OfType<IMethodSymbol>()
            .Any(method =>
                method.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == CommandAttribute)
            );

    private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            yield return current;
    }

    /// <summary>A class marked [ConsoleParser]: the type it reads, and an error when it doesn't implement its parser.</summary>
    public static ParserMark? Mark(INamedTypeSymbol type, AttributeData mark)
    {
        if (mark.ConstructorArguments.Length != 1 || mark.ConstructorArguments[0].Value is not ITypeSymbol read)
            return null;
        var implements = type.AllInterfaces.Any(candidate =>
            candidate.OriginalDefinition.ToDisplayString() == Parser
            && SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], read)
        );
        var shown = read.ToDisplayString();
        return new ParserMark(
            read.ToDisplayString(Qualified),
            implements ? null : new Problem(Diagnostics.ParserMismatch, Place.Of(type), type.Name, shown)
        );
    }

    // A marked method's command, its errors added; null when it can't be written.
    private static Command? Read(
        INamedTypeSymbol type,
        IMethodSymbol method,
        AttributeData mark,
        HashSet<string> names,
        List<Problem> problems,
        List<GameParameter> games
    )
    {
        var place = Place.Of(method);
        var shown = $"{type.Name}.{method.Name}";
        var before = problems.Count;
        var name = mark.ConstructorArguments.Length == 1 ? mark.ConstructorArguments[0].Value as string ?? "" : "";
        if (!Name.IsMatch(name))
            problems.Add(new Problem(Diagnostics.BadName, place, name));
        else if (!names.Add(name))
            problems.Add(new Problem(Diagnostics.Duplicate, place, type.Name, name));
        var devOnly = mark.NamedArguments.Any(argument => argument.Key == "DevOnly" && argument.Value.Value is true);
        if (method.IsGenericMethod)
            problems.Add(new Problem(Diagnostics.Generic, place, shown));
        var returns = !method.ReturnsVoid;
        if (method.IsAsync && !returns)
            problems.Add(new Problem(Diagnostics.BadReturn, place, shown, "async void"));
        else if (returns && !Readable(method.ReturnType))
            problems.Add(new Problem(Diagnostics.BadReturn, place, shown, method.ReturnType.ToDisplayString()));

        var (summary, parameterSummaries) = Documentation(method);
        var parameters = new List<CommandParameter>();
        foreach (var parameter in method.Parameters)
        {
            var at = Place.Of(parameter);
            if (parameter.RefKind != RefKind.None || parameter.IsParams)
            {
                var how = parameter.IsParams
                    ? "params"
                    : parameter.RefKind switch
                    {
                        RefKind.Ref => "ref",
                        RefKind.Out => "out",
                        RefKind.In => "in",
                        _ => "ref readonly",
                    };
                problems.Add(new Problem(Diagnostics.BadParameter, at, shown, parameter.Name, how));
                continue;
            }

            var (kind, typeName) = Kind(parameter.Type);
            if (kind == ParameterKind.Game)
                games.Add(new GameParameter(shown, parameter.Name, typeName, parameter.Type.ToDisplayString(), at));
            parameterSummaries.TryGetValue(parameter.Name, out var parameterSummary);
            parameters.Add(
                new CommandParameter(
                    parameter.Name,
                    parameterSummary ?? "",
                    kind,
                    typeName,
                    parameter.HasExplicitDefaultValue ? Literal(parameter.Type, parameter.ExplicitDefaultValue) : null
                )
            );
        }

        return problems.Count > before
            ? null
            : new Command(
                SyntaxFacts.GetKeywordKind(method.Name) == SyntaxKind.None ? method.Name : "@" + method.Name,
                name,
                summary,
                new EquatableArray<CommandParameter>(parameters.ToImmutableArray()),
                returns,
                devOnly
            );
    }

    // The return types the console reads.
    private static bool Readable(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String || type.ToDisplayString() == Results)
            return true;
        if (type is not INamedTypeSymbol named)
            return false;
        var definition = named.OriginalDefinition.ToDisplayString();
        if (definition is "System.Threading.Tasks.ValueTask" or "System.Threading.Tasks.Task")
            return true;
        if (definition is not ("System.Threading.Tasks.ValueTask<TResult>" or "System.Threading.Tasks.Task<TResult>"))
            return false;
        var result = named.TypeArguments[0];
        return result.SpecialType == SpecialType.System_String || result.ToDisplayString() == Results;
    }

    // How a parameter of the type is read, and the type as the generated code names it.
    private static (ParameterKind Kind, string Type) Kind(ITypeSymbol type)
    {
        var qualified = type.ToDisplayString(Qualified);
        switch (type.SpecialType)
        {
            case SpecialType.System_Int32:
            case SpecialType.System_Int64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Boolean:
            case SpecialType.System_String:
                return (ParameterKind.Loum, qualified);
        }

        if (type.ToDisplayString() == SimId)
            return (ParameterKind.Loum, qualified);
        if (type.TypeKind == TypeKind.Enum)
            return (ParameterKind.Enum, qualified);
        if (
            type is INamedTypeSymbol { IsGenericType: true } named
            && named.OriginalDefinition.ToDisplayString() == Ref
            && named.TypeArguments[0] is INamedTypeSymbol entry
            && IsSection(entry)
        )
        {
            return (ParameterKind.Entry, entry.ToDisplayString(Qualified));
        }

        return (ParameterKind.Game, qualified);
    }

    // A section's entry type: one compiled has the interface; one of this compilation may have only its mark yet, the
    // interface coming from Loum.Generators' output, which no other generator sees.
    private static bool IsSection(INamedTypeSymbol entry) =>
        entry.AllInterfaces.Any(candidate => candidate.OriginalDefinition.ToDisplayString() == SectionData)
        || entry.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == SectionMark);

    // A parameter's default as C#: a constant, an enum's member by its value, or default.
    private static string Literal(ITypeSymbol type, object? value)
    {
        if (value is null)
            return "default";
        if (type.TypeKind == TypeKind.Enum)
            return $"({type.ToDisplayString(Qualified)})({SymbolDisplay.FormatPrimitive(value, false, false)})";
        return value switch
        {
            float single => Floating("float", single, single.ToString("R", CultureInfo.InvariantCulture) + "f"),
            double number => Floating("double", number, number.ToString("R", CultureInfo.InvariantCulture) + "d"),
            decimal exact => exact.ToString(CultureInfo.InvariantCulture) + "m",
            long whole => whole.ToString(CultureInfo.InvariantCulture) + "L",
            ulong whole => whole.ToString(CultureInfo.InvariantCulture) + "UL",
            uint whole => whole.ToString(CultureInfo.InvariantCulture) + "U",
            _ => SymbolDisplay.FormatPrimitive(value, quoteStrings: true, useHexadecimalNumbers: false),
        };
    }

    // A float's or a double's literal: what has none (NaN, the infinities) by its type's name for it.
    private static string Floating(string type, double value, string literal) =>
        double.IsNaN(value) ? $"{type}.NaN"
        : double.IsPositiveInfinity(value) ? $"{type}.PositiveInfinity"
        : double.IsNegativeInfinity(value) ? $"{type}.NegativeInfinity"
        : literal;

    // The method's summary and each parameter's, as plain text on one line; empty where there's none.
    private static (string Summary, Dictionary<string, string> Parameters) Documentation(IMethodSymbol method)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        var xml = method.GetDocumentationCommentXml(expandIncludes: false);
        if (string.IsNullOrWhiteSpace(xml))
            return ("", parameters);
        XElement root;
        try
        {
            root = XElement.Parse(xml);
        }
        catch (XmlException)
        {
            return ("", parameters); // a broken comment has its own warning; the command just has no help
        }

        foreach (var parameter in root.Elements("param"))
        {
            if (parameter.Attribute("name")?.Value is { } name)
                parameters[name] = Text(parameter);
        }

        return (root.Element("summary") is { } summary ? Text(summary) : "", parameters);
    }

    // An element's text, its references by name, its spaces folded.
    private static string Text(XElement element)
    {
        var text = new StringBuilder();
        Append(element, text);
        return Regex.Replace(text.ToString(), "\\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
    }

    private static void Append(XElement element, StringBuilder text)
    {
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText plain:
                    text.Append(plain.Value);
                    break;
                case XElement { Name.LocalName: "see" or "seealso" } reference:
                    if (reference.Nodes().Any())
                        Append(reference, text);
                    else
                        text.Append(Referenced(reference));
                    break;
                case XElement { Name.LocalName: "paramref" or "typeparamref" } reference:
                    text.Append(reference.Attribute("name")?.Value);
                    break;
                case XElement inner:
                    Append(inner, text);
                    break;
            }
        }
    }

    // What a <see/> names: a keyword, or its member's last name (T:Game.Door is Door, M:Game.Door.Open(System.Int32) Open).
    private static string Referenced(XElement reference)
    {
        if (reference.Attribute("langword")?.Value is { } keyword)
            return keyword;
        var cref = reference.Attribute("cref")?.Value ?? "";
        var colon = cref.IndexOf(':');
        if (colon >= 0)
            cref = cref.Substring(colon + 1);
        var call = cref.IndexOf('(');
        if (call >= 0)
            cref = cref.Substring(0, call);
        var name = cref.Substring(cref.LastIndexOf('.') + 1);
        var arity = name.IndexOf('`');
        return arity >= 0 ? name.Substring(0, arity) : name;
    }

    /// <summary>Whether every declaration of the type says partial.</summary>
    private static bool IsPartial(INamedTypeSymbol type) =>
        type.DeclaringSyntaxReferences.Length > 0
        && type.DeclaringSyntaxReferences.All(reference =>
            reference.GetSyntax() is TypeDeclarationSyntax declaration
            && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
        );

    // "partial class Name<T>", as a part of the type is declared.
    private static string Declaration(INamedTypeSymbol type)
    {
        var keyword = type switch
        {
            { IsRecord: true, TypeKind: TypeKind.Struct } => "record struct",
            { IsRecord: true } => "record",
            { TypeKind: TypeKind.Struct } => "struct",
            { TypeKind: TypeKind.Interface } => "interface",
            _ => "class",
        };
        var parameters =
            type.TypeParameters.Length == 0 ? "" : $"<{string.Join(", ", type.TypeParameters.Select(p => p.Name))}>";
        return $"partial {keyword} {type.Name}{parameters}";
    }

    // The type's containers, outermost first.
    private static ImmutableArray<INamedTypeSymbol> Containers(INamedTypeSymbol type)
    {
        var containers = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
        for (var current = type.ContainingType; current is not null; current = current.ContainingType)
            containers.Insert(0, current);
        return containers.ToImmutable();
    }

    // A file name for the type's part: metadata names (Door`1), no character AddSource refuses.
    private static string HintName(INamedTypeSymbol type)
    {
        var names = Containers(type).Select(container => container.MetadataName).Append(type.MetadataName);
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } containing
            ? containing.ToDisplayString() + "."
            : "";
        return ns + string.Join(".", names).Replace('`', '_') + ".Console.g.cs";
    }
}

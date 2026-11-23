using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Loum.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Presentation.Generators.Console;

/// <summary>
/// Writes the console commands of each class with [ConsoleCommand] methods (#225): the class becomes an
/// <c>IConsoleCommands</c>, with a static array describing its commands (names, help from the doc comments,
/// parameters and their parsers) and a <c>Run</c> that calls the one asked for, its arguments read typed, no
/// reflection and no delegate. A dev-only command is written inside <c>#if LOUM_NAMES</c>, so a release build has
/// none. A parameter of a game's type needs a parser marked [ConsoleParser] in the assembly. The code and the errors
/// go through two pipelines: what's written holds no place in a file, so an edit that only moves a class re-reports its
/// errors without rewriting anything.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ConsoleGenerator : IIncrementalGenerator
{
    /// <summary>The step whose outputs are the classes' sources: a test checks a moved class leaves them cached.</summary>
    public const string SourcesStep = "Sources";

    private const string Console = "global::Loum.Presentation.Console";

    /// <summary>Sets up the pipelines: the classes with commands, the marked parsers, the errors and the code.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // A class with several commands is described once per command, the same each time: put together by name.
        var classes = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                CommandClasses.CommandAttribute,
                static (node, _) => node is MethodDeclarationSyntax,
                static (marked, token) => CommandClasses.Describe(marked.TargetSymbol.ContainingType, token)
            )
            .Collect()
            .Select(
                static (all, _) =>
                    new EquatableArray<CommandClass>(
                        all.GroupBy(c => c.FullName)
                            .Select(g => g.First())
                            .OrderBy(c => c.FullName, System.StringComparer.Ordinal)
                            .ToImmutableArray()
                    )
            );
        var parsers = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                CommandClasses.ParserAttribute,
                static (node, _) => node is ClassDeclarationSyntax,
                static (marked, _) =>
                    marked.TargetSymbol is INamedTypeSymbol type && marked.Attributes.Length == 1
                        ? CommandClasses.Mark(type, marked.Attributes[0])
                        : null
            )
            .Where(static mark => mark is not null)
            .Select(static (mark, _) => mark!) // !: the Where above leaves no null
            .Collect()
            .Select(static (all, _) => new EquatableArray<ParserMark>(all));

        context.RegisterSourceOutput(
            classes.Combine(parsers),
            static (output, pair) => Report(output, pair.Left, pair.Right)
        );

        // One output a class, so an edit of one class rewrites its file alone.
        var sources = classes
            .SelectMany(static (all, _) => all.Where(c => c.Source is not null).Select(c => c.Source!)) // !: checked
            .WithTrackingName(SourcesStep);
        context.RegisterSourceOutput(
            sources,
            static (output, source) => output.AddSource(source.HintName, SourceText.From(Source(source), Encoding.UTF8))
        );
    }

    private static void Report(
        SourceProductionContext output,
        EquatableArray<CommandClass> classes,
        EquatableArray<ParserMark> parsers
    )
    {
        var read = parsers.Select(mark => mark.Type).ToImmutableHashSet(System.StringComparer.Ordinal);
        foreach (var mark in parsers)
        {
            if (mark.Problem is { } problem)
                output.ReportDiagnostic(problem.ToDiagnostic());
        }

        foreach (var commands in classes)
        {
            foreach (var problem in commands.Problems)
                output.ReportDiagnostic(problem.ToDiagnostic());
            foreach (var parameter in commands.GameParameters)
            {
                if (!read.Contains(parameter.Type))
                {
                    output.ReportDiagnostic(
                        new Problem(
                            Diagnostics.NoParser,
                            parameter.Place,
                            parameter.Method,
                            parameter.Name,
                            parameter.Shown
                        ).ToDiagnostic()
                    );
                }
            }
        }
    }

    private static string Source(CommandSource commands)
    {
        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/> by Loum.Presentation.Generators (#225)");
        // The commands' types as declared, whatever their nullability: string and string? are one to the console.
        text.AppendLine("#nullable disable");
        if (commands.Namespace is not null)
            text.AppendLine($"namespace {commands.Namespace};");
        text.AppendLine();
        var indent = "";
        foreach (var container in commands.Containers)
        {
            text.AppendLine($"{indent}{container}");
            text.AppendLine($"{indent}{{");
            indent += "    ";
        }

        var body = indent + "    ";
        text.AppendLine($"{indent}{commands.Declaration} : {Console}.IConsoleCommands");
        text.AppendLine($"{indent}{{");

        text.AppendLine($"{body}// Its commands, the dev-only ones last: a release build leaves them out.");
        text.AppendLine($"{body}private static readonly {Console}.ConsoleCommandInfo[] LoumConsoleCommands =");
        text.AppendLine($"{body}[");
        var dev = false;
        foreach (var command in commands.Commands)
        {
            dev = Dev(text, dev, command.DevOnly);
            text.AppendLine($"{body}    new(");
            text.AppendLine($"{body}        {Literal(command.Name)},");
            text.AppendLine($"{body}        {Literal(command.Summary)},");
            if (command.Parameters.Items.Length == 0)
            {
                text.AppendLine($"{body}        []");
                text.AppendLine($"{body}    ),");
                continue;
            }

            text.AppendLine($"{body}        [");
            foreach (var parameter in command.Parameters)
            {
                var factory = parameter.Kind switch
                {
                    ParameterKind.Enum => "Enum",
                    ParameterKind.Entry => "Entry",
                    _ => "Of",
                };
                var optional = parameter.Default is null ? "" : ", optional: true";
                text.AppendLine(
                    $"{body}            {Console}.ConsoleParameter.{factory}<{parameter.Type}>({Literal(parameter.Name)}, {Literal(parameter.Summary)}{optional}),"
                );
            }

            text.AppendLine($"{body}        ]");
            text.AppendLine($"{body}    ),");
        }

        Dev(text, dev, false);
        text.AppendLine($"{body}];");
        text.AppendLine();

        text.AppendLine(
            $"{body}global::System.ReadOnlySpan<{Console}.ConsoleCommandInfo> {Console}.IConsoleCommands.Commands => LoumConsoleCommands;"
        );
        text.AppendLine();
        text.AppendLine(
            $"{body}global::System.Threading.Tasks.ValueTask<{Console}.ConsoleResult> {Console}.IConsoleCommands.Run(int loumCommand, {Console}.ConsoleArguments loumArguments)"
        );
        text.AppendLine($"{body}{{");
        text.AppendLine($"{body}    switch (loumCommand)");
        text.AppendLine($"{body}    {{");
        dev = false;
        for (var i = 0; i < commands.Commands.Items.Length; i++)
        {
            var command = commands.Commands.Items[i];
            dev = Dev(text, dev, command.DevOnly);
            var arguments = string.Join(
                ", ",
                command.Parameters.Select(
                    (parameter, at) =>
                        parameter.Default is null
                            ? $"loumArguments.Get<{ArgumentType(parameter)}>({at})"
                            : $"loumArguments.Get<{ArgumentType(parameter)}>({at}, {parameter.Default})"
                )
            );
            text.AppendLine($"{body}        case {i}:");
            if (command.Returns)
            {
                text.AppendLine(
                    $"{body}            return {Console}.ConsoleReturns.Of({command.Method}({arguments}));"
                );
            }
            else
            {
                text.AppendLine($"{body}            {command.Method}({arguments});");
                text.AppendLine($"{body}            return {Console}.ConsoleReturns.Done();");
            }
        }

        Dev(text, dev, false);
        text.AppendLine($"{body}        default:");
        text.AppendLine(
            $"{body}            throw new global::System.ArgumentOutOfRangeException(nameof(loumCommand), loumCommand, \"No such command\");"
        );
        text.AppendLine($"{body}    }}");
        text.AppendLine($"{body}}}");
        text.AppendLine($"{indent}}}");
        while (indent.Length > 0)
        {
            indent = indent.Substring(4);
            text.AppendLine($"{indent}}}");
        }

        return text.ToString();
    }

    // Opens the dev-only part at the first dev-only command, closes it after the last; whether it's open.
    private static bool Dev(StringBuilder text, bool open, bool devOnly)
    {
        if (devOnly && !open)
            text.AppendLine("#if LOUM_NAMES");
        else if (!devOnly && open)
            text.AppendLine("#endif");
        return devOnly;
    }

    // The type the argument is read as: an entry's is its Ref.
    private static string ArgumentType(CommandParameter parameter) =>
        parameter.Kind == ParameterKind.Entry ? $"global::Loum.Authoring.Ref<{parameter.Type}>" : parameter.Type;

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);
}

using Microsoft.CodeAnalysis;

namespace Loum.Generators.Commands;

/// <summary>
/// The command catalogue's errors (#226 and decision 517, LOUM1601 and up): each says what's wrong and what to do. Listed in
/// AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "Loum.Commands";

    public static readonly DiagnosticDescriptor NotPositional = new(
        "LOUM1601",
        "A command or a query in the catalogue is a positional record",
        "{0} is {1}, and the catalogue makes one from its fields in order: declare it a positional record struct, record struct {0}(...), give it no field, or leave it out of consoles with [ConsoleHidden]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadName = new(
        "LOUM1602",
        "A command's or a query's console name is lowercase words joined by dots",
        "{0}'s console name '{1}' isn't one: lowercase words of letters, digits and _, each starting with a letter, joined by dots (move_unit, camera.goto); say it with [ConsoleName]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotEnum = new(
        "LOUM1603",
        "A command's refusals are an enum of int codes",
        "{0} names its refusals {1}, which isn't an enum whose codes fit an int, as CommandRejected.Reason does: name the enum whose members are its handler's reason codes",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Duplicate = new(
        "LOUM1604",
        "Each command and query has a console name of its own",
        "{0} and {1} are both '{2}' in the console: rename one with [ConsoleName]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ConsolesOwn = new(
        "LOUM1605",
        "A command or a query isn't named as one of the console's own",
        "{0}'s console name '{1}' is one of the console's own commands (help, commands, clear): name it otherwise with [ConsoleName]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor RefusedQuery = new(
        "LOUM1606",
        "A query names no refusals",
        "{0} is a query, which is answered, never refused (decision 517): take its [Refusals] off, and say \"nothing there\" by an answer with no item",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}

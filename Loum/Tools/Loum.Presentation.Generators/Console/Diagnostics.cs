using Microsoft.CodeAnalysis;

namespace Loum.Presentation.Generators.Console;

/// <summary>
/// The console generator's errors (#225): each says what's wrong and what to do. Ids LOUM1501 and up, listed in
/// AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "Loum.Console";

    public static readonly DiagnosticDescriptor NotPartial = new(
        "LOUM1501",
        "A class with console commands is partial",
        "{0} has [ConsoleCommand] methods, so the generator writes its commands into it: declare it partial, and each class it's nested in",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotClass = new(
        "LOUM1502",
        "A class with console commands is a class the console can hold",
        "{0} has [ConsoleCommand] methods, but the console holds an object of a class, which it's given with console.Add(...): make it a class that isn't static (a record is one)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor FileLocal = new(
        "LOUM1503",
        "A class with console commands isn't file-local",
        "{0} is file-local, so its commands can't be written in another file: declare it internal or public",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadName = new(
        "LOUM1504",
        "A console command's name is lowercase words joined by dots",
        "'{0}' isn't a console command's name: lowercase words of letters, digits and _, each starting with a letter, joined by dots (camera.goto)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Duplicate = new(
        "LOUM1505",
        "A class names each console command once",
        "{0} names two console commands '{1}': rename one",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadReturn = new(
        "LOUM1506",
        "A console command returns what the console reads",
        "{0} returns {1}, which the console can't read: return void (not async void, which answers before it ends), string, ConsoleResult, or a ValueTask or Task of nothing, a string or a ConsoleResult",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadParameter = new(
        "LOUM1507",
        "A console command's parameter is a plain value",
        "{0}'s parameter {1} is {2}, and the console passes each argument by value: take it as a plain parameter",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Generic = new(
        "LOUM1508",
        "A console command isn't generic",
        "{0} is generic, and the console can't choose its type arguments: write a command for each type",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NoParser = new(
        "LOUM1509",
        "A console command's parameter has a parser",
        "{0}'s parameter {1} is of type {2}, which no console parser reads: take a type Loum reads (int, long, float, double, bool, string, SimId, an enum, a Ref to a section's entry), or write a parser of it marked [ConsoleParser(typeof({2}))] in this assembly",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ParserMismatch = new(
        "LOUM1510",
        "A console parser reads the type it's marked with",
        "{0} is marked [ConsoleParser(typeof({1}))], so it implements IConsoleParser<{1}>, and it doesn't: implement it, or mark the type it reads",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Inherited = new(
        "LOUM1511",
        "A class with console commands has no base class with any",
        "{0} has [ConsoleCommand] methods and so does its base class {1}: the console would run only {0}'s, so keep the chain's commands in one of its classes",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ConsolesOwn = new(
        "LOUM1512",
        "A console command isn't named as one of the console's own",
        "{0} is named '{1}', one of the console's own commands (help, commands, clear): name it otherwise",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}

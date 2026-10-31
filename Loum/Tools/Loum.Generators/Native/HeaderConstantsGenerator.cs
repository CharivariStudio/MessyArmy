using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Generators.Native;

/// <summary>
/// Writes loum_native's constants for C# from its C headers (decision 58), so no C value is typed
/// twice: each status becomes a constant of <c>Loum.Interop.LoumStatuses</c> (LOUM_BAD_WORLD:
/// LoumStatuses.BadWorld), and every <c>#define LOUM_X &lt;integer&gt;</c> a constant of
/// <c>Loum.Interop.Native</c> (LOUM_MAX_TERMS: Native.MaxTerms). The LoumStatus enum itself is
/// hand-written over these values: [LibraryImport]'s generator can't see a type another generator
/// writes, and the imports return it.
/// </summary>
/// <remarks>
/// The headers come as AdditionalFiles (loum_*.h, in Loum.csproj). Every line that looks like a
/// LOUM_ constant or an enum is either read exactly or reported at its line (CppRules H1): nothing
/// is skipped in silence, and nothing makes the generator throw. NativeSignatureTests then checks
/// what it wrote against clang's own reading of the same headers.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class HeaderConstantsGenerator : IIncrementalGenerator
{
    private const string Name = @"LOUM_[A-Z][A-Z0-9_]*";
    // Decimal only: a leading zero is octal in C (010 is 8), so it isn't the plain form.
    private const string Number = @"(?:\(\s*(?<value>-?(?:0|[1-9][0-9]*))\s*\)|(?<value>-?(?:0|[1-9][0-9]*)))";
    private const string Comment = @"(?:/\*(?<comment>(?:(?!\*/).)*)\*/)?";

    private static readonly Regex Define = new($@"^\s*#\s*define\s+(?<name>{Name})\s+{Number}\s*{Comment}\s*$");
    // Any LOUM_ macro with something after its name: a value, parameters (LOUM_X(a)), a comment.
    private static readonly Regex AnyDefine = new(@"^\s*#\s*define\s+(?<name>LOUM_\w*)(?!\w)(?!\s*$)");   // the whole name, then not the end
    private static readonly Regex Status = new($@"^\s*(?<name>{Name})\s*=\s*{Number}\s*,?\s*{Comment}\s*$");
    private static readonly Regex EnumStart = new(@"^\s*enum\s*\{\s*$");
    private static readonly Regex AnyEnum = new(@"^\s*(?:typedef\s+)?enum\b");
    private static readonly Regex EnumEnd = new(@"^\s*\}\s*;\s*$");
    private static readonly Regex Blank = new(@"^\s*(?:/\*(?:(?!\*/).)*\*/)?\s*$");

    // Defined in the headers for C, with values that aren't numbers: not constants for C#.
    private static readonly string[] NotConstants = ["LOUM_API", "LOUM_NODISCARD"];

    /// <summary>Sets up the pipeline: each header read on its own, then one source for all.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var headers = context.AdditionalTextsProvider
            .Where(static file => Path.GetFileName(file.Path) is var name && name.StartsWith("loum_", StringComparison.Ordinal)
                                  && name.EndsWith(".h", StringComparison.Ordinal))
            .Select(static (file, token) => Read(file.Path, file.GetText(token)?.ToString() ?? ""))
            .Collect();
        context.RegisterSourceOutput(headers, static (output, read) => Emit(output, read));
    }

    // A place in a header, as plain values (the pipeline caches by value: no Location in it).
    private sealed record Place(string Path, int Line, int Start, int Length)
    {
        public string Name => System.IO.Path.GetFileName(Path);

        public override string ToString() => $"{Name}:{Line + 1}";

        public Location ToLocation() =>
            Location.Create(Path, new TextSpan(Start, Length),
                new LinePositionSpan(new LinePosition(Line, 0), new LinePosition(Line, Length)));
    }

    // A status keeps the enum it's in (its opening line), so only the status enum's reach C#.
    private sealed record Constant(string Name, long Value, string? Comment, Place Place, bool IsStatus, Place? Enum);

    private sealed record Problem(string Text, string Reason, Place Place);

    private sealed record Header(string Path, EquatableArray<Constant> Constants, EquatableArray<Place> Enums,
        EquatableArray<Problem> Problems);

    private static Header Read(string path, string text)
    {
        var constants = ImmutableArray.CreateBuilder<Constant>();
        var enums = ImmutableArray.CreateBuilder<Place>();
        var problems = ImmutableArray.CreateBuilder<Problem>();
        var inEnum = false;
        var start = 0;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; start += lines[i].Length + 1, i++)
        {
            var line = lines[i].TrimEnd('\r');
            var place = new Place(path, i, start, line.Length);
            void NotPlain(string reason) => problems.Add(new Problem(line.Trim(), reason, place));

            if (inEnum)
            {
                if (EnumEnd.IsMatch(line)) inEnum = false;
                else if (Status.Match(line) is { Success: true } status)
                    Add(status, enums[enums.Count - 1], place, constants, NotPlain);
                else if (!Blank.IsMatch(line))
                    NotPlain("a status is `LOUM_NAME = <integer>,` on its own line, with an optional /* comment */");
            }
            else if (EnumStart.IsMatch(line))
            {
                inEnum = true;
                enums.Add(place);
            }
            else if (AnyEnum.IsMatch(line))
                NotPlain("the status enum opens with `enum {` alone on its line, and closes with `};`");
            else if (Define.Match(line) is { Success: true } define)
                Add(define, null, place, constants, NotPlain);
            else if (AnyDefine.Match(line) is { Success: true } other && !NotConstants.Contains(other.Groups["name"].Value))
                NotPlain("a constant is `#define LOUM_NAME <integer>` or `(-<integer>)`, with an optional /* comment */ and no computation");
        }
        if (inEnum) problems.Add(new Problem("enum {", "the enum never closes with `};`", enums[enums.Count - 1]));
        return new Header(path, new EquatableArray<Constant>(constants.ToImmutable()), new EquatableArray<Place>(enums.ToImmutable()),
            new EquatableArray<Problem>(problems.ToImmutable()));
    }

    // One matched constant, its value checked to fit what C# declares for it.
    private static void Add(Match match, Place? inEnum, Place place, ImmutableArray<Constant>.Builder constants, Action<string> notPlain)
    {
        var isStatus = inEnum is not null;
        if (!long.TryParse(match.Groups["value"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            notPlain("its value doesn't fit a 64-bit integer");
        else if (isStatus && value is < int.MinValue or > int.MaxValue)
            notPlain("a status is a 32-bit loum_status");
        else
        {
            var comment = match.Groups["comment"].Value.Trim();
            constants.Add(new Constant(match.Groups["name"].Value, value, comment.Length > 0 ? comment : null, place, isStatus, inEnum));
        }
    }

    private static void Emit(SourceProductionContext output, ImmutableArray<Header> read)
    {
        if (read.IsEmpty) return;   // a project without the headers: nothing to write

        // By path, so neither the output nor the errors depend on the order the files come in.
        var headers = read.OrderBy(header => header.Path, StringComparer.Ordinal).ToList();
        foreach (var problem in headers.SelectMany(header => header.Problems))
            output.ReportDiagnostic(Diagnostic.Create(Diagnostics.NotPlain, problem.Place.ToLocation(), problem.Text, problem.Reason));

        // The status enum is the one holding LOUM_OK (else the first): any other enum is an error at
        // its own line, and its constants stay out of C#.
        var all = headers.SelectMany(header => header.Constants).ToList();
        var enums = headers.SelectMany(header => header.Enums).ToList();
        var statusEnum = all.FirstOrDefault(constant => constant.Name == "LOUM_OK")?.Enum ?? enums.FirstOrDefault();
        foreach (var other in enums.Where(place => place != statusEnum))
            output.ReportDiagnostic(Diagnostic.Create(Diagnostics.SecondEnum, other.ToLocation(), statusEnum!.ToString()));   // !: other enums mean there is one

        // Two constants that would get one C# name (LOUM_MAX_TERMS twice, or LOUM_MAX__TERMS): the first wins.
        var constants = new System.Collections.Generic.List<Constant>();
        foreach (var group in all.Where(constant => !constant.IsStatus || constant.Enum == statusEnum)
                     .GroupBy(constant => (constant.IsStatus, Member: Pascal(constant.Name))))
        {
            var first = group.First();
            constants.Add(first);
            foreach (var other in group.Skip(1))
                output.ReportDiagnostic(Diagnostic.Create(Diagnostics.Twice, other.Place.ToLocation(), other.Name, group.Key.Member,
                    $"{first.Name} at {first.Place}"));
        }

        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/>");
        text.AppendLine("// Loum.Generators: loum_native's constants, from its C headers (decision 58). Change the");
        text.AppendLine("// headers, never this file: " + string.Join(", ", headers.Select(header => Path.GetFileName(header.Path))) + ".");
        text.AppendLine("#nullable enable");
        text.AppendLine();
        text.AppendLine("namespace Loum.Interop;");
        text.AppendLine();
        text.AppendLine("/// <summary>The values of <c>loum_status</c>, for the LoumStatus enum's members.</summary>");
        text.AppendLine("internal static class LoumStatuses");
        text.AppendLine("{");
        foreach (var status in constants.Where(constant => constant.IsStatus))
        {
            text.AppendLine($"    /// <summary>{Doc(status)}</summary>");
            text.AppendLine($"    internal const int {Pascal(status.Name)} = {status.Value.ToString(CultureInfo.InvariantCulture)};");
        }
        text.AppendLine("}");
        text.AppendLine();
        text.AppendLine("internal static partial class Native");
        text.AppendLine("{");
        foreach (var define in constants.Where(constant => !constant.IsStatus))
        {
            text.AppendLine($"    /// <summary>{Doc(define)}</summary>");
            var type = define.Value is >= int.MinValue and <= int.MaxValue ? "int" : "long";
            text.AppendLine($"    internal const {type} {Pascal(define.Name)} = {define.Value.ToString(CultureInfo.InvariantCulture)};");
        }
        text.AppendLine("}");
        output.AddSource("LoumNative.Constants.g.cs", SourceText.From(text.ToString(), Encoding.UTF8));
    }

    // The C comment, or the C name: XML-escaped, with the C name and file for finding it back.
    private static string Doc(Constant constant)
    {
        var where = $"<c>{constant.Name}</c> ({constant.Place.Name})";
        return constant.Comment is null ? where : $"{Escape(constant.Comment)}: {where}";
    }

    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    // LOUM_NOT_A_PREFAB: NotAPrefab. The names are LOUM_[A-Z][A-Z0-9_]*, so the result is an identifier.
    private static string Pascal(string name) =>
        string.Concat(name.Substring("LOUM_".Length).Split('_').Where(part => part.Length > 0)
            .Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1).ToLowerInvariant()));
}

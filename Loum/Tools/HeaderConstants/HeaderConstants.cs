// loum_native's constants for C#, written from its C headers before compilation (decisions 58 and
// 60): the LoumStatus enum and every `#define LOUM_X <integer>` as a constant of Loum.Interop.Native
// (LOUM_MAX_TERMS: Native.MaxTerms). It runs as an MSBuild step (HeaderConstants.targets), not as a
// Roslyn generator, so its output is ordinary source that every generator sees, [LibraryImport]'s
// included: the imports return LoumStatus. Nothing C is typed in C#.
//
// Every line that looks like a LOUM_ constant or an enum is either read exactly or reported at its
// line (CppRules H1): nothing is skipped in silence. NativeSignatureTests then checks the output
// against clang's own reading of the same headers. The reader is plain C# so the tests compile it
// (LOUM_HEADER_TESTS leaves the MSBuild task out). MSBuild compiles it against .NET Standard: no
// records (no IsExternalInit there), plain classes instead.

#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Loum.Build;

/// <summary>A header line that isn't in the plain form, as an MSBuild error at that line.</summary>
internal sealed class HeaderProblem(string code, string file, int line, string message)
{
    /// <summary>LOUM1201 to LOUM1204.</summary>
    public string Code { get; } = code;

    /// <summary>The header's path.</summary>
    public string File { get; } = file;

    /// <summary>The line, from 1.</summary>
    public int Line { get; } = line;

    /// <summary>What's wrong and what to write instead.</summary>
    public string Message { get; } = message;

    public override string ToString() => $"{System.IO.Path.GetFileName(File)}({Line}): {Code}: {Message}";
}

/// <summary>Reads loum_native's headers and writes their constants as C#.</summary>
internal static class HeaderConstantsReader
{
    private const string Name = @"LOUM_[A-Z][A-Z0-9_]*";

    // Decimal only: a leading zero is octal in C (010 is 8), so it isn't the plain form.
    private const string Number = @"(?:\(\s*(?<value>-?(?:0|[1-9][0-9]*))\s*\)|(?<value>-?(?:0|[1-9][0-9]*)))";
    private const string Comment = @"(?:/\*(?<comment>(?:(?!\*/).)*)\*/)?";

    private static readonly Regex Define = new($@"^\s*#\s*define\s+(?<name>{Name})\s+{Number}\s*{Comment}\s*$");

    // Any LOUM_ macro with something after its whole name: a value, parameters (LOUM_X(a)), a comment.
    private static readonly Regex AnyDefine = new(@"^\s*#\s*define\s+(?<name>LOUM_\w*)(?!\w)(?!\s*$)");
    private static readonly Regex Status = new($@"^\s*(?<name>{Name})\s*=\s*{Number}\s*,?\s*{Comment}\s*$");
    private static readonly Regex EnumStart = new(@"^\s*enum\s*\{\s*$");
    private static readonly Regex AnyEnum = new(@"^\s*(?:typedef\s+)?enum\b");
    private static readonly Regex EnumEnd = new(@"^\s*\}\s*;\s*$");
    private static readonly Regex Blank = new(@"^\s*(?:/\*(?:(?!\*/).)*\*/)?\s*$");

    // Defined in the headers for C, with values that aren't numbers: not constants for C#.
    private static readonly string[] NotConstants = ["LOUM_API", "LOUM_NODISCARD"];

    private const string Rule = "(CppRules H1, decision 58)";

    private sealed class Place(string file, int line)
    {
        public string File { get; } = file;
        public int Line { get; } = line;

        public override string ToString() => $"{Path.GetFileName(File)}:{Line}";
    }

    // A status keeps the enum it's in (its opening line), so only the status enum's reach C#.
    private sealed class Constant(string name, long value, string? comment, Place place, Place? inEnum)
    {
        public string Name { get; } = name;
        public long Value { get; } = value;
        public string? Comment { get; } = comment;
        public Place Place { get; } = place;
        public Place? Enum { get; } = inEnum;
    }

    /// <summary>
    /// The C# source for <paramref name="headers"/> (path and text), and the lines it couldn't
    /// read. Sorted by path, so neither depends on the order the files come in.
    /// </summary>
    internal static (string Source, IReadOnlyList<HeaderProblem> Problems) Generate(
        IEnumerable<(string Path, string Text)> headers
    )
    {
        var sorted = headers.OrderBy(header => header.Path, StringComparer.Ordinal).ToList();
        var problems = new List<HeaderProblem>();
        var constants = new List<Constant>();
        var enums = new List<Place>();
        foreach (var (path, text) in sorted)
            Read(path, text, constants, enums, problems);

        // The status enum is the one holding LOUM_OK (else the first): any other is an error at
        // its own line, and its constants stay out of C#.
        var statusEnum =
            constants.FirstOrDefault(constant => constant.Name == "LOUM_OK")?.Enum ?? enums.FirstOrDefault();
        foreach (var other in enums.Where(place => place != statusEnum))
        {
            problems.Add(
                new HeaderProblem(
                    "LOUM1203",
                    other.File,
                    other.Line,
                    $"an enum besides the statuses' (at {statusEnum}): the only enum is loum_status's values, other constants are #defines; this one's values aren't generated {Rule}"
                )
            );
        }

        // Two constants that would get one C# name (LOUM_MAX_TERMS twice, or LOUM_MAX__TERMS): the first wins.
        var kept = new List<Constant>();
        foreach (
            var group in constants
                .Where(constant => constant.Enum is null || constant.Enum == statusEnum)
                .GroupBy(constant => (IsStatus: constant.Enum is not null, Member: Pascal(constant.Name)))
        )
        {
            var first = group.First();
            kept.Add(first);
            foreach (var other in group.Skip(1))
            {
                problems.Add(
                    new HeaderProblem(
                        "LOUM1202",
                        other.Place.File,
                        other.Place.Line,
                        $"{other.Name} becomes C# {group.Key.Member}, already made from {first.Name} at {first.Place}: give each constant one name (decision 58)"
                    )
                );
            }
        }

        // Two statuses with one value would make one an alias of the other in C#: each has its own.
        foreach (var group in kept.Where(constant => constant.Enum is not null).GroupBy(constant => constant.Value))
        {
            foreach (var other in group.Skip(1))
            {
                problems.Add(
                    new HeaderProblem(
                        "LOUM1204",
                        other.Place.File,
                        other.Place.Line,
                        $"{other.Name} has the value {other.Value}, already {group.First().Name}'s at {group.First().Place}: each status has its own value (decision 58)"
                    )
                );
            }
        }

        return (
            Emit(sorted.Select(header => Path.GetFileName(header.Path)), kept),
            problems.OrderBy(problem => problem.File, StringComparer.Ordinal).ThenBy(problem => problem.Line).ToList()
        );
    }

    private static void Read(
        string path,
        string text,
        List<Constant> constants,
        List<Place> enums,
        List<HeaderProblem> problems
    )
    {
        Place? inEnum = null;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            var place = new Place(path, i + 1);
            void NotPlain(string reason) =>
                problems.Add(
                    new HeaderProblem(
                        "LOUM1201",
                        path,
                        i + 1,
                        $"\"{line.Trim()}\" isn't in the form the C# constants are read from: {reason} {Rule}"
                    )
                );

            if (inEnum is not null)
            {
                if (EnumEnd.IsMatch(line))
                    inEnum = null;
                else if (Status.Match(line) is { Success: true } status)
                    Add(status, inEnum, place, constants, NotPlain);
                else if (!Blank.IsMatch(line))
                    NotPlain("a status is `LOUM_NAME = <integer>,` on its own line, with an optional /* comment */");
            }
            else if (EnumStart.IsMatch(line))
            {
                inEnum = place;
                enums.Add(place);
            }
            else if (AnyEnum.IsMatch(line))
            {
                NotPlain("the status enum opens with `enum {` alone on its line, and closes with `};`");
            }
            else if (Define.Match(line) is { Success: true } define)
            {
                Add(define, null, place, constants, NotPlain);
            }
            else if (
                AnyDefine.Match(line) is { Success: true } other
                && !NotConstants.Contains(other.Groups["name"].Value)
            )
            {
                NotPlain(
                    "a constant is `#define LOUM_NAME <integer>` or `(-<integer>)` in decimal, with an optional /* comment */ and no computation"
                );
            }
        }
        if (inEnum is not null)
            problems.Add(new HeaderProblem("LOUM1201", path, inEnum.Line, $"the enum never closes with `}};` {Rule}"));
    }

    // One matched constant, its value checked to fit what C# declares for it.
    private static void Add(Match match, Place? inEnum, Place place, List<Constant> constants, Action<string> notPlain)
    {
        if (
            !long.TryParse(
                match.Groups["value"].Value,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var value
            )
        )
        {
            notPlain("its value doesn't fit a 64-bit integer");
        }
        else if (inEnum is not null && value is < int.MinValue or > int.MaxValue)
        {
            notPlain("a status is a 32-bit loum_status");
        }
        else
        {
            var comment = match.Groups["comment"].Value.Trim();
            constants.Add(
                new Constant(match.Groups["name"].Value, value, comment.Length > 0 ? comment : null, place, inEnum)
            );
        }
    }

    private static string Emit(IEnumerable<string> files, List<Constant> constants)
    {
        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/>");
        text.AppendLine("// loum_native's constants, written from its C headers before compilation (decisions 58 and");
        text.AppendLine(
            "// 60, Loum/Tools/HeaderConstants). Change the headers, never this file: " + string.Join(", ", files) + "."
        );
        text.AppendLine("#nullable enable");
        text.AppendLine();
        text.AppendLine("namespace Loum.Interop;");
        text.AppendLine();
        text.AppendLine(
            "/// <summary>What every native function returns (<c>loum_status</c>); Status.Describe says each in words.</summary>"
        );
        text.AppendLine("internal enum LoumStatus");
        text.AppendLine("{");
        foreach (var status in constants.Where(constant => constant.Enum is not null))
        {
            text.AppendLine($"    /// <summary>{Doc(status)}</summary>");
            text.AppendLine($"    {Pascal(status.Name)} = {status.Value.ToString(CultureInfo.InvariantCulture)},");
        }
        text.AppendLine("}");
        text.AppendLine();
        text.AppendLine("internal static partial class Native");
        text.AppendLine("{");
        foreach (var define in constants.Where(constant => constant.Enum is null))
        {
            text.AppendLine($"    /// <summary>{Doc(define)}</summary>");
            var type = define.Value is >= int.MinValue and <= int.MaxValue ? "int" : "long";
            text.AppendLine(
                $"    internal const {type} {Pascal(define.Name)} = {define.Value.ToString(CultureInfo.InvariantCulture)};"
            );
        }
        text.AppendLine("}");
        return text.ToString();
    }

    // The C comment, or the C name: XML-escaped, with the C name and file for finding it back.
    private static string Doc(Constant constant)
    {
        var where = $"<c>{constant.Name}</c> ({Path.GetFileName(constant.Place.File)})";
        return constant.Comment is null ? where : $"{Escape(constant.Comment)}: {where}";
    }

    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>LOUM_NOT_A_PREFAB: NotAPrefab. Names are LOUM_[A-Z][A-Z0-9_]*, so the result is an identifier.</summary>
    internal static string Pascal(string name) =>
        string.Concat(
            name.Substring("LOUM_".Length)
                .Split('_')
                .Where(part => part.Length > 0)
                .Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1).ToLowerInvariant())
        );
}

#if !LOUM_HEADER_TESTS
/// <summary>The MSBuild task (HeaderConstants.targets): reads the headers, writes the source, reports each problem at its line.</summary>
public sealed class LoumHeaderConstants : Microsoft.Build.Utilities.Task
{
    /// <summary>The headers (loum_*.h).</summary>
    [Microsoft.Build.Framework.Required]
    public Microsoft.Build.Framework.ITaskItem[] Headers { get; set; } = [];

    /// <summary>The C# file to write.</summary>
    [Microsoft.Build.Framework.Required]
    public string Output { get; set; } = "";

    /// <summary>Writes the source, only when it changed (so the compiler isn't rerun for nothing); the targets touch a stamp.</summary>
    public override bool Execute()
    {
        var (source, problems) = HeaderConstantsReader.Generate(
            Headers.Select(header => (header.GetMetadata("FullPath"), File.ReadAllText(header.GetMetadata("FullPath"))))
        );
        foreach (var problem in problems)
            Log.LogError(null, problem.Code, null, problem.File, problem.Line, 0, 0, 0, problem.Message);
        if (Log.HasLoggedErrors)
            return false;
        if (File.Exists(Output) && File.ReadAllText(Output) == source)
            return true; // unchanged: the compiler needn't rerun

        // Written aside, then swapped in: another build (Rider's design-time one) never reads it half-written.
        Directory.CreateDirectory(Path.GetDirectoryName(Output)!); // !: Output is a file path, so it has a folder
        var aside = $"{Output}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(aside, source);
            if (File.Exists(Output))
                File.Replace(aside, Output, null);
            else
                File.Move(aside, Output);
        }
        catch (IOException e)
        {
            // Windows refuses to replace a file another process holds open (a build running beside).
            Log.LogError($"Couldn't replace {Output} ({e.Message}): another build may hold it open; build again.");
            return false;
        }
        finally
        {
            if (File.Exists(aside))
                File.Delete(aside);
        }
        return true;
    }
}
#endif

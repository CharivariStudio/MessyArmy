using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Interop;

/// <summary>
/// Decision 56: every C# import matches its C declaration, read from the headers by the pinned
/// clang, so a header change without its C# change fails here instead of corrupting memory at the
/// first call. Loum's safe imports are checked against the allowed safe mapping, the tests' raw
/// mirror against the pointer one; both cover every function, both ways. The two structs shared
/// with C are checked field by field by clang itself.
/// </summary>
public class NativeSignatureTests
{
    private static readonly Lazy<IReadOnlyDictionary<string, CFunction>> Header = new(ReadHeaders);

    [Fact]
    public void Loums_imports_match_the_headers()
    {
        var imports = Imports(typeof(Native));
        var problems = Compare(imports, Safe);
        // A buffer crosses with its length: such an import is private, behind a wrapper passing the span's own.
        problems.AddRange(
            imports
                .Values.AsValueEnumerable()
                .Where(import => !import.IsPrivate && import.GetParameters().AsValueEnumerable().Any(IsSpan))
                .Select(import => $"{import.Name}: takes a span but isn't private behind a wrapper")
                .ToArray()
        );

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void The_tests_raw_mirror_matches_the_headers()
    {
        var problems = Compare(Imports(typeof(RawNative)), Raw);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Every_import_binds_to_an_export_of_the_library()
    {
        // .NET binds an import at its first call, so one no test calls would fail only in play: this
        // looks them all up, whatever the link kept (LOUM_GC_SECTIONS, decision 385) or exports.map lets
        // out. The library stays loaded by the imports past Free, EnsureCompatible having called one.
        LoumNative.EnsureCompatible();
        var library = NativeLibrary.Load(Path.Combine(Repository.NativeFolder, LoumNative.FileName));
        try
        {
            var missing = Imports(typeof(Native))
                .AsValueEnumerable()
                .Where(import =>
                    // !: Imports filtered on it
                    import.Value.GetCustomAttribute<LibraryImportAttribute>()!.LibraryName != LoumNative.Library
                    || !NativeLibrary.TryGetExport(library, import.Key, out _)
                )
                .Select(import => import.Key)
                .JoinToString(", ");

            Assert.True(missing.Length == 0, $"{LoumNative.FileName} doesn't bind {missing}");
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    [Fact]
    public void The_generated_constants_are_the_headers_own()
    {
        // Two readers of the headers must agree (decisions 58 and 60): clang here, the build step
        // (Loum/Tools/HeaderConstants) for the C#.
        var problems = new List<string>();
        // By name: two statuses with one value (refused, LOUM1204) would share ToString().
        Compare(
            "status",
            ReadStatuses(problems),
            Enum.GetNames<LoumStatus>()
                .AsValueEnumerable()
                .ToDictionary(name => name, name => (long)Enum.Parse<LoumStatus>(name)),
            problems
        );
        Compare("#define", ReadDefines(problems), Constants(typeof(Native)), problems);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Every_status_has_a_message()
    {
        // CppRules H2: Describe's messages are the one hand-written part, prose for C# users.
        var missing = Enum.GetValues<LoumStatus>()
            .AsValueEnumerable()
            .Where(status =>
                status != LoumStatus.Ok
                && Status.Describe(status).StartsWith("unknown status", StringComparison.Ordinal)
            )
            .ToList();

        Assert.True(missing.Count == 0, $"Status.Describe has no message for {string.Join(", ", missing)}");
    }

    private static void Compare(
        string kind,
        Dictionary<string, long> c,
        Dictionary<string, long> csharp,
        List<string> problems
    )
    {
        foreach (var (name, value) in c)
        {
            var member = Pascal(name);
            if (!csharp.TryGetValue(member, out var generated))
                problems.Add($"{kind} {name} = {value}: not generated ({member})");
            else if (generated != value)
                problems.Add($"{kind} {name}: {value} in C, {generated} generated");
        }
        var names = c.Keys.AsValueEnumerable().Select(Pascal).ToHashSet();
        problems.AddRange(
            csharp
                .Keys.AsValueEnumerable()
                .Where(member => !names.Contains(member))
                .Select(member => $"{kind} {member}: generated, not in the headers")
                .ToArray()
        );
    }

    // LOUM_NOT_A_PREFAB: NotAPrefab, written apart from the build step's own, on purpose.
    private static string Pascal(string name) =>
        name["LOUM_".Length..]
            .Split('_')
            .AsValueEnumerable()
            .Where(part => part.Length > 0)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant())
            .JoinToString("");

    private static Dictionary<string, long> Constants(Type type) =>
        type.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .AsValueEnumerable()
            .Where(field => field.IsLiteral && (field.FieldType == typeof(int) || field.FieldType == typeof(long)))
            .ToDictionary(
                field => field.Name,
                field => Convert.ToInt64(field.GetRawConstantValue(), CultureInfo.InvariantCulture)
            );

    // The status enum's constants, as clang evaluates them.
    private static Dictionary<string, long> ReadStatuses(List<string> problems)
    {
        var (exit, output) = Clang(
            ["-x", "c", "-std=c11", "-fsyntax-only", "-Xclang", "-ast-dump=json", "-"],
            IncludeEveryHeader()
        );
        Assert.True(exit == 0, output);
        using var dump = JsonDocument.Parse(output);
        var values = new Dictionary<string, long>();
        foreach (var declaration in dump.RootElement.GetProperty("inner").EnumerateArray())
        {
            if (
                declaration.GetProperty("kind").GetString() != "EnumDecl"
                || !declaration.TryGetProperty("inner", out var constants)
            )
            {
                continue;
            }

            var enumConstants = constants
                .EnumerateArray()
                .AsValueEnumerable()
                .Where(c => c.GetProperty("kind").GetString() == "EnumConstantDecl");
            foreach (var constant in enumConstants)
            {
                var name = constant.GetProperty("name").GetString()!; // !: every constant has a name
                if (!name.StartsWith("LOUM_", StringComparison.Ordinal))
                    continue;
                // A constant written with its value has it, evaluated, in its first child.
                if (
                    !constant.TryGetProperty("inner", out var evaluated)
                    || !evaluated[0].TryGetProperty("value", out var value)
                )
                {
                    problems.Add($"status {name} has no written value (CppRules H1)");
                    continue;
                }
                values[name] = long.Parse(value.GetString()!, CultureInfo.InvariantCulture); // !: clang writes it as text
            }
        }
        Assert.True(values.Count > 0, "clang found no status in the headers");
        return values;
    }

    // Every LOUM_* macro with a number, as the preprocessor sees it. Any other LOUM_* macro must be
    // an include guard (empty) or one of the export macros: a computed one (1 << 4) would be
    // refused by the build step, so the headers keep plain numbers (CppRules H1).
    private static Dictionary<string, long> ReadDefines(List<string> problems)
    {
        var (exit, output) = Clang(["-x", "c", "-std=c11", "-dM", "-E", "-"], IncludeEveryHeader());
        Assert.True(exit == 0, output);
        var values = new Dictionary<string, long>();
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Trim().Split(' ', 3);
            if (parts.Length < 2 || parts[0] != "#define" || !parts[1].StartsWith("LOUM_", StringComparison.Ordinal))
                continue;
            if (parts[1].Contains('('))
            {
                problems.Add($"#define {parts[1]}: a macro with parameters, not a constant (CppRules H1)");
                continue;
            }
            var text = parts.Length == 3 ? parts[2].Trim() : "";
            // Decimal only, as the build step reads it: a leading zero would be C's octal.
            var plain = Regex.Match(text, @"^(?:\((-?(?:0|[1-9][0-9]*))\)|(-?(?:0|[1-9][0-9]*)))$");
            if (
                plain.Success
                && long.TryParse(
                    plain.Groups[1].Success ? plain.Groups[1].Value : plain.Groups[2].Value,
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out var value
                )
            )
            {
                values[parts[1]] = value;
            }
            else if (text.Length > 0 && parts[1] is not ("LOUM_API" or "LOUM_NODISCARD"))
            {
                problems.Add($"#define {parts[1]} {text}: not a plain number, so not generated (CppRules H1)");
            }
        }
        return values;
    }

    [Fact]
    public void The_shared_structs_have_the_layout_of_C()
    {
        // Each C# offset becomes a C static assert: clang compiles them or names the one that differs.
        string Checks(Type type, string c, (string CSharp, string C)[] fields) =>
            $"_Static_assert(sizeof({c}) == {Marshal.SizeOf(type)}, \"{c}: size\");\n"
            + fields
                .AsValueEnumerable()
                .Select(field =>
                    $"_Static_assert(offsetof({c}, {field.C}) == {Marshal.OffsetOf(type, field.CSharp)}, \"{c}.{field.C}\");\n"
                )
                .JoinToString("");

        var source =
            "#include <stddef.h>\n#include \"loum_ecs.h\"\n"
            + Checks(
                typeof(LoumTerm),
                "loum_term",
                [
                    ("First", "first"),
                    ("Second", "second"),
                    ("SecondVar", "second_var"),
                    ("InOut", "inout"),
                    ("Oper", "oper"),
                    ("Source", "source"),
                ]
            )
            + Checks(
                typeof(LoumChunk),
                "loum_chunk",
                [
                    ("Count", "count"),
                    ("SetMask", "set_mask"),
                    ("SelfMask", "self_mask"),
                    ("_reserved", "reserved"),
                    ("Entities", "entities"),
                    ("Fields", "fields"),
                    ("Vars", "vars"),
                ]
            );

        var (exit, errors) = Clang(["-x", "c", "-std=c11", "-fsyntax-only", "-"], source);

        Assert.True(exit == 0, errors);
    }

    // C type -> what a safe import may declare for it.
    private static readonly Dictionary<string, Func<ParameterInfo, bool>> Safe = new()
    {
        ["uint64_t"] = p => p.ParameterType == typeof(ulong),
        ["int64_t"] = p => p.ParameterType == typeof(long),
        ["loum_world"] = p => p.ParameterType == typeof(ulong),
        ["loum_save_buffer"] = p => p.ParameterType == typeof(ulong),
        ["loum_path_grid"] = p => p.ParameterType == typeof(ulong),
        ["loum_mosaic"] = p => p.ParameterType == typeof(ulong),
        ["loum_mosaic2"] = p => p.ParameterType == typeof(ulong),
        ["int32_t"] = p => p.ParameterType == typeof(int),
        ["uint64_t *"] = p =>
            IsOut(p, typeof(ulong))
            || (p.ParameterType == typeof(Span<Entity>) && p.Member.Name is "loum_ecs_spawn" or "loum_ecs_spawn_shaped")
            || (
                p.ParameterType == typeof(Span<ulong>)
                && p.Member.Name
                    is "loum_ecs_entity_type"
                        or "loum_ecs_sparse_holders"
                        or "loum_ecs_sparse_targets"
                        or "loum_mosaic_storage_hashes"
                        or "loum_mosaic_masks"
                        or "loum_mosaic2_storage_hashes"
                        or "loum_mosaic2_masks"
            ),
        ["loum_world *"] = p => IsOut(p, typeof(ulong)),
        ["loum_save_buffer *"] = p => IsOut(p, typeof(ulong)),
        ["loum_path_grid *"] = p => IsOut(p, typeof(ulong)),
        ["loum_mosaic *"] = p => IsOut(p, typeof(ulong)),
        ["loum_mosaic2 *"] = p => IsOut(p, typeof(ulong)),
        ["int64_t *"] = p =>
            IsOut(p, typeof(long))
            || (
                p.ParameterType == typeof(Span<long>)
                && p.Member.Name is "loum_mosaic_portals" or "loum_mosaic2_portals"
            ),
        ["int32_t *"] = p =>
            IsOut(p, typeof(int))
            || (
                p.ParameterType == typeof(Span<int>)
                && p.Member.Name
                    is "loum_ecs_entity_type"
                        or "loum_path_route"
                        or "loum_mosaic_way_on"
                        or "loum_mosaic_route"
                        or "loum_mosaic_pieces"
                        or "loum_mosaic_leaf_pieces"
                        or "loum_mosaic_objects"
                        or "loum_mosaic2_way_on"
                        or "loum_mosaic2_route"
                        or "loum_mosaic2_pieces"
                        or "loum_mosaic2_leaf_pieces"
                        or "loum_mosaic2_objects"
            ),
        ["uint8_t *"] = p =>
            p.ParameterType == typeof(Span<byte>)
            && p.Member.Name
                is "loum_mosaic_pieces"
                    or "loum_mosaic_costs"
                    or "loum_mosaic_leaf_pieces"
                    or "loum_mosaic2_pieces"
                    or "loum_mosaic2_costs"
                    or "loum_mosaic2_leaf_pieces",
        ["const uint16_t *"] = p => p.ParameterType == typeof(ReadOnlySpan<ushort>),
        ["_Bool *"] = p =>
            IsOut(p, typeof(bool)) && p.GetCustomAttribute<MarshalAsAttribute>()?.Value == UnmanagedType.U1,
        ["const char *"] = p => p.ParameterType == typeof(ReadOnlySpan<byte>),
        ["char *"] = p => p.ParameterType == typeof(Span<byte>),
        ["const void *"] = p => p.ParameterType == typeof(ReadOnlySpan<byte>),
        ["void *"] = p => p.ParameterType == typeof(Span<byte>),
        ["const loum_term *"] = p => p.ParameterType == typeof(ReadOnlySpan<LoumTerm>),
        ["loum_chunk *"] = p => p.ParameterType == typeof(LoumChunk).MakeByRefType() && !p.IsOut,
        ["const int32_t *"] = p => p.ParameterType == typeof(ReadOnlySpan<int>),
        ["const uint64_t *"] = p => p.ParameterType == typeof(ReadOnlySpan<ulong>),
        ["const uint8_t *"] = p => p.ParameterType == typeof(ReadOnlySpan<byte>),
    };

    // C type -> the raw mirror's pointer type.
    private static readonly Dictionary<string, Func<ParameterInfo, bool>> Raw = new()
    {
        ["uint64_t"] = p => p.ParameterType == typeof(ulong),
        ["int64_t"] = p => p.ParameterType == typeof(long),
        ["loum_world"] = p => p.ParameterType == typeof(ulong),
        ["loum_save_buffer"] = p => p.ParameterType == typeof(ulong),
        ["loum_path_grid"] = p => p.ParameterType == typeof(ulong),
        ["loum_mosaic"] = p => p.ParameterType == typeof(ulong),
        ["loum_mosaic2"] = p => p.ParameterType == typeof(ulong),
        ["int32_t"] = p => p.ParameterType == typeof(int),
        ["uint64_t *"] = p => p.ParameterType == typeof(ulong).MakePointerType(),
        ["loum_world *"] = p => p.ParameterType == typeof(ulong).MakePointerType(),
        ["loum_save_buffer *"] = p => p.ParameterType == typeof(ulong).MakePointerType(),
        ["loum_path_grid *"] = p => p.ParameterType == typeof(ulong).MakePointerType(),
        ["loum_mosaic *"] = p => p.ParameterType == typeof(ulong).MakePointerType(),
        ["loum_mosaic2 *"] = p => p.ParameterType == typeof(ulong).MakePointerType(),
        ["uint8_t *"] = p => p.ParameterType == typeof(byte).MakePointerType(),
        ["const uint16_t *"] = p => p.ParameterType == typeof(ushort).MakePointerType(),
        ["int64_t *"] = p => p.ParameterType == typeof(long).MakePointerType(),
        ["int32_t *"] = p => p.ParameterType == typeof(int).MakePointerType(),
        ["_Bool *"] = p => p.ParameterType == typeof(byte).MakePointerType(),
        ["const char *"] = p => p.ParameterType == typeof(byte).MakePointerType(),
        ["char *"] = p => p.ParameterType == typeof(byte).MakePointerType(),
        ["const void *"] = p => p.ParameterType == typeof(void).MakePointerType(),
        ["void *"] = p => p.ParameterType == typeof(void).MakePointerType(),
        ["const loum_term *"] = p => p.ParameterType == typeof(LoumTerm).MakePointerType(),
        ["loum_chunk *"] = p => p.ParameterType == typeof(LoumChunk).MakePointerType(),
        ["const int32_t *"] = p => p.ParameterType == typeof(int).MakePointerType(),
        ["const uint64_t *"] = p => p.ParameterType == typeof(ulong).MakePointerType(),
        ["const uint8_t *"] = p => p.ParameterType == typeof(byte).MakePointerType(),
    };

    private static readonly Dictionary<string, Type> Returns = new()
    {
        ["loum_status"] = typeof(LoumStatus),
        ["int32_t"] = typeof(int),
    };

    private static List<string> Compare(
        Dictionary<string, MethodInfo> imports,
        Dictionary<string, Func<ParameterInfo, bool>> mapping
    )
    {
        var header = Header.Value;
        var problems = new List<string>();
        problems.AddRange(
            header
                .Keys.AsValueEnumerable()
                .Except(imports.Keys)
                .Select(name => $"{name}: in the headers, not imported")
                .ToArray()
        );
        problems.AddRange(
            imports
                .Keys.AsValueEnumerable()
                .Except(header.Keys)
                .Select(name => $"{name}: imported, not in the headers")
                .ToArray()
        );
        foreach (var (name, function) in header)
        {
            if (!imports.TryGetValue(name, out var import))
                continue;
            if (!Returns.TryGetValue(function.Return, out var returns) || import.ReturnType != returns)
                problems.Add($"{name}: returns {import.ReturnType.Name}, C returns {function.Return}");
            var parameters = import.GetParameters();
            if (parameters.Length != function.Parameters.Length)
            {
                problems.Add($"{name}: {parameters.Length} parameters, C has {function.Parameters.Length}");
                continue;
            }
            for (var i = 0; i < parameters.Length; i++)
            {
                var (cName, cType) = function.Parameters[i];
                if (!mapping.TryGetValue(cType, out var allowed))
                {
                    problems.Add($"{name}: C parameter {cName} has type {cType}, which has no C# mapping yet");
                }
                else if (!allowed(parameters[i]))
                {
                    problems.Add(
                        $"{name}: parameter {i} ({cName}) is {parameters[i].ParameterType} in C#, {cType} in C"
                    );
                }

                if (!SameName(cName, parameters[i].Name))
                    problems.Add($"{name}: parameter {i} is '{parameters[i].Name}' in C#, '{cName}' in C (swapped?)");
            }
        }
        return problems;
    }

    // C's snake_case against C#'s camelCase, so two parameters of one type can't be swapped
    // unnoticed. C's `out` (C#'s keyword) may have any C# name.
    private static bool SameName(string c, string? csharp) =>
        c == "out"
        || c.Split('_')
            .AsValueEnumerable()
            .Select((part, i) => i == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..])
            .JoinToString("") == csharp;

    private static bool IsSpan(ParameterInfo parameter) =>
        parameter.ParameterType.IsGenericType
        && parameter.ParameterType.GetGenericTypeDefinition() is var generic
        && (generic == typeof(Span<>) || generic == typeof(ReadOnlySpan<>));

    private static bool IsOut(ParameterInfo parameter, Type type) =>
        parameter.IsOut && parameter.ParameterType == type.MakeByRefType();

    private static Dictionary<string, MethodInfo> Imports(Type type) =>
        type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .AsValueEnumerable()
            .Where(method => method.GetCustomAttribute<LibraryImportAttribute>() is not null)
            .ToDictionary(method => method.GetCustomAttribute<LibraryImportAttribute>()!.EntryPoint ?? method.Name); // !: just filtered

    private sealed record CFunction(string Return, (string Name, string Type)[] Parameters);

    // Every header the build step reads (loum_*.h), included in order: clang sees all of them, not
    // only what one of them includes.
    private static string IncludeEveryHeader() =>
        Directory
            .EnumerateFiles(Path.Combine(Repository.Root, "Loum", "Native", "include"), "loum_*.h")
            .AsValueEnumerable()
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .Select(name => $"#include \"{name}\"\n")
            .JoinToString("");

    // Every loum_* function the headers declare, as clang sees it.
    private static Dictionary<string, CFunction> ReadHeaders()
    {
        var (exit, output) = Clang(
            ["-x", "c", "-std=c11", "-fsyntax-only", "-Xclang", "-ast-dump=json", "-"],
            IncludeEveryHeader()
        );
        Assert.True(exit == 0, output);
        using var dump = JsonDocument.Parse(output);
        var functions = new Dictionary<string, CFunction>();
        foreach (var declaration in dump.RootElement.GetProperty("inner").EnumerateArray())
        {
            if (declaration.GetProperty("kind").GetString() != "FunctionDecl")
                continue;
            var name = declaration.GetProperty("name").GetString()!; // !: clang names every function
            if (!name.StartsWith("loum_", StringComparison.Ordinal))
                continue;
            var type = declaration.GetProperty("type").GetProperty("qualType").GetString()!; // !: and types it
            var parameters = declaration.TryGetProperty("inner", out var inner)
                ? inner
                    .EnumerateArray()
                    .AsValueEnumerable()
                    .Where(p => p.GetProperty("kind").GetString() == "ParmVarDecl")
                    // !: the headers name every parameter (B1), and clang types each
                    .Select(p =>
                        (p.GetProperty("name").GetString()!, p.GetProperty("type").GetProperty("qualType").GetString()!)
                    )
                    .ToArray()
                : [];
            functions[name] = new CFunction(type[..type.IndexOf(" (", StringComparison.Ordinal)], parameters);
        }
        Assert.True(functions.Count > 0, "clang found no loum_* function in the headers");
        return functions;
    }

    // The pinned clang that built the library, on the headers in Loum/Native/include. Returns its
    // exit code and output (stdout, or stderr on failure). The default preset's CMake cache names
    // it (`dotnet build` reconfigures it), then any other preset's, for a checkout built otherwise.
    private static (int Exit, string Output) Clang(string[] arguments, string input)
    {
        var native = Path.Combine(Repository.Root, "artifacts", "native");
        if (!Directory.Exists(native))
            throw new InvalidOperationException($"No native build in {native}: run `dotnet build` first.");
        var caches = new[] { Path.Combine(native, "clang", "CMakeCache.txt") }
            .AsValueEnumerable()
            .Concat(Directory.EnumerateFiles(native, "CMakeCache.txt", SearchOption.AllDirectories))
            .Where(File.Exists);
        var llvm =
            caches
                .SelectMany(static cache => File.ReadLines(cache))
                .Where(line => line.StartsWith("LOUM_LLVM_DIR:", StringComparison.Ordinal))
                .Select(line => line.Split('=', 2)[1])
                .FirstOrDefault(Directory.Exists)
            ?? throw new InvalidOperationException(
                "No native build names an LLVM that exists: run `dotnet build` first."
            );
        var info = new ProcessStartInfo(Path.Combine(llvm, "bin", OperatingSystem.IsWindows() ? "clang.exe" : "clang"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (
            var argument in arguments
                .AsValueEnumerable()
                .Prepend("-I" + Path.Combine(Repository.Root, "Loum", "Native", "include"))
        )
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!; // !: null only when UseShellExecute reuses a process, which is off here
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, process.ExitCode == 0 ? output.Result : errors);
    }
}

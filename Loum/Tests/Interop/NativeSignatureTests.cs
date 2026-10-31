using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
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
        problems.AddRange(imports.Values.Where(import => !import.IsPrivate && import.GetParameters().Any(IsSpan))
            .Select(import => $"{import.Name}: takes a span but isn't private behind a wrapper"));

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void The_tests_raw_mirror_matches_the_headers()
    {
        var problems = Compare(Imports(typeof(RawNative)), Raw);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void The_shared_structs_have_the_layout_of_C()
    {
        // Each C# offset becomes a C static assert: clang compiles them or names the one that differs.
        string Checks(Type type, string c, (string CSharp, string C)[] fields) =>
            $"_Static_assert(sizeof({c}) == {Marshal.SizeOf(type)}, \"{c}: size\");\n" + string.Concat(fields.Select(field =>
                $"_Static_assert(offsetof({c}, {field.C}) == {Marshal.OffsetOf(type, field.CSharp)}, \"{c}.{field.C}\");\n"));

        var source = "#include <stddef.h>\n#include \"loum_ecs.h\"\n"
            + Checks(typeof(LoumTerm), "loum_term", [("First", "first"), ("Second", "second"), ("SecondVar", "second_var"),
                ("InOut", "inout"), ("Oper", "oper"), ("Source", "source")])
            + Checks(typeof(LoumChunk), "loum_chunk", [("Count", "count"), ("SetMask", "set_mask"), ("SelfMask", "self_mask"),
                ("_reserved", "reserved"), ("Entities", "entities"), ("Fields", "fields"), ("Vars", "vars")]);

        var (exit, errors) = Clang(["-x", "c", "-std=c11", "-fsyntax-only", "-"], source);

        Assert.True(exit == 0, errors);
    }

    // C type -> what a safe import may declare for it.
    private static readonly Dictionary<string, Func<ParameterInfo, bool>> Safe = new()
    {
        ["uint64_t"] = p => p.ParameterType == typeof(ulong),
        ["loum_world"] = p => p.ParameterType == typeof(ulong),
        ["int32_t"] = p => p.ParameterType == typeof(int),
        ["uint64_t *"] = p => IsOut(p, typeof(ulong)) || (p.ParameterType == typeof(Span<Entity>) && p.Member.Name == "loum_ecs_spawn"),
        ["loum_world *"] = p => IsOut(p, typeof(ulong)),
        ["int64_t *"] = p => IsOut(p, typeof(long)),
        ["int32_t *"] = p => IsOut(p, typeof(int)),
        ["_Bool *"] = p => IsOut(p, typeof(bool)) && p.GetCustomAttribute<MarshalAsAttribute>()?.Value == UnmanagedType.U1,
        ["const char *"] = p => p.ParameterType == typeof(ReadOnlySpan<byte>),
        ["char *"] = p => p.ParameterType == typeof(Span<byte>),
        ["const void *"] = p => p.ParameterType == typeof(ReadOnlySpan<byte>),
        ["void *"] = p => p.ParameterType == typeof(Span<byte>),
        ["const loum_term *"] = p => p.ParameterType == typeof(ReadOnlySpan<LoumTerm>),
        ["loum_chunk *"] = p => p.ParameterType == typeof(LoumChunk).MakeByRefType() && !p.IsOut,
    };

    // C type -> the raw mirror's pointer type.
    private static readonly Dictionary<string, Func<ParameterInfo, bool>> Raw = new()
    {
        ["uint64_t"] = p => p.ParameterType == typeof(ulong),
        ["loum_world"] = p => p.ParameterType == typeof(ulong),
        ["int32_t"] = p => p.ParameterType == typeof(int),
        ["uint64_t *"] = p => p.ParameterType == typeof(ulong).MakePointerType(),
        ["loum_world *"] = p => p.ParameterType == typeof(ulong).MakePointerType(),
        ["int64_t *"] = p => p.ParameterType == typeof(long).MakePointerType(),
        ["int32_t *"] = p => p.ParameterType == typeof(int).MakePointerType(),
        ["_Bool *"] = p => p.ParameterType == typeof(byte).MakePointerType(),
        ["const char *"] = p => p.ParameterType == typeof(byte).MakePointerType(),
        ["char *"] = p => p.ParameterType == typeof(byte).MakePointerType(),
        ["const void *"] = p => p.ParameterType == typeof(void).MakePointerType(),
        ["void *"] = p => p.ParameterType == typeof(void).MakePointerType(),
        ["const loum_term *"] = p => p.ParameterType == typeof(LoumTerm).MakePointerType(),
        ["loum_chunk *"] = p => p.ParameterType == typeof(LoumChunk).MakePointerType(),
    };

    private static readonly Dictionary<string, Type> Returns = new() { ["loum_status"] = typeof(LoumStatus), ["int32_t"] = typeof(int) };

    private static List<string> Compare(Dictionary<string, MethodInfo> imports, Dictionary<string, Func<ParameterInfo, bool>> mapping)
    {
        var header = Header.Value;
        var problems = new List<string>();
        problems.AddRange(header.Keys.Except(imports.Keys).Select(name => $"{name}: in the headers, not imported"));
        problems.AddRange(imports.Keys.Except(header.Keys).Select(name => $"{name}: imported, not in the headers"));
        foreach (var (name, function) in header)
        {
            if (!imports.TryGetValue(name, out var import)) continue;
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
                    problems.Add($"{name}: C parameter {cName} has type {cType}, which has no C# mapping yet");
                else if (!allowed(parameters[i]))
                    problems.Add($"{name}: parameter {i} ({cName}) is {parameters[i].ParameterType} in C#, {cType} in C");
                if (!SameName(cName, parameters[i].Name))
                    problems.Add($"{name}: parameter {i} is '{parameters[i].Name}' in C#, '{cName}' in C (swapped?)");
            }
        }
        return problems;
    }

    // C's snake_case against C#'s camelCase, so two parameters of one type can't be swapped
    // unnoticed. C's `out` (C#'s keyword) may have any C# name.
    private static bool SameName(string c, string? csharp) =>
        c == "out" || string.Concat(c.Split('_').Select((part, i) => i == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..])) == csharp;

    private static bool IsSpan(ParameterInfo parameter) =>
        parameter.ParameterType.IsGenericType
        && parameter.ParameterType.GetGenericTypeDefinition() is var generic && (generic == typeof(Span<>) || generic == typeof(ReadOnlySpan<>));

    private static bool IsOut(ParameterInfo parameter, Type type) =>
        parameter.IsOut && parameter.ParameterType == type.MakeByRefType();

    private static Dictionary<string, MethodInfo> Imports(Type type) =>
        type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => method.GetCustomAttribute<LibraryImportAttribute>() is not null)
            .ToDictionary(method => method.GetCustomAttribute<LibraryImportAttribute>()!.EntryPoint ?? method.Name);   // !: just filtered

    private sealed record CFunction(string Return, (string Name, string Type)[] Parameters);

    // Every loum_* function the headers declare, as clang sees it.
    private static Dictionary<string, CFunction> ReadHeaders()
    {
        var (exit, output) = Clang(["-x", "c", "-std=c11", "-fsyntax-only", "-Xclang", "-ast-dump=json", "-"],
            "#include \"loum_ecs.h\"\n");
        Assert.True(exit == 0, output);
        using var dump = JsonDocument.Parse(output);
        var functions = new Dictionary<string, CFunction>();
        foreach (var declaration in dump.RootElement.GetProperty("inner").EnumerateArray())
        {
            if (declaration.GetProperty("kind").GetString() != "FunctionDecl") continue;
            var name = declaration.GetProperty("name").GetString()!;
            if (!name.StartsWith("loum_", StringComparison.Ordinal)) continue;
            var type = declaration.GetProperty("type").GetProperty("qualType").GetString()!;
            var parameters = declaration.TryGetProperty("inner", out var inner)
                ? inner.EnumerateArray().Where(p => p.GetProperty("kind").GetString() == "ParmVarDecl")
                    .Select(p => (p.GetProperty("name").GetString()!, p.GetProperty("type").GetProperty("qualType").GetString()!)).ToArray()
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
        if (!Directory.Exists(native)) throw new InvalidOperationException($"No native build in {native}: run `dotnet build` first.");
        var caches = new[] { Path.Combine(native, "clang", "CMakeCache.txt") }
            .Concat(Directory.EnumerateFiles(native, "CMakeCache.txt", SearchOption.AllDirectories)).Where(File.Exists);
        var llvm = caches.SelectMany(File.ReadLines).Where(line => line.StartsWith("LOUM_LLVM_DIR:", StringComparison.Ordinal))
            .Select(line => line.Split('=', 2)[1]).FirstOrDefault(Directory.Exists)
            ?? throw new InvalidOperationException("No native build names an LLVM that exists: run `dotnet build` first.");
        var info = new ProcessStartInfo(Path.Combine(llvm, "bin", OperatingSystem.IsWindows() ? "clang.exe" : "clang"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments.Prepend("-I" + Path.Combine(Repository.Root, "Loum", "Native", "include")))
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;   // !: null only when UseShellExecute reuses a process, which is off here
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, process.ExitCode == 0 ? output.Result : errors);
    }
}

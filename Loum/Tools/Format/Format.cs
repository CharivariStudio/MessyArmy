// Lays out our C++ (Loum/Native/src and tests, Loum/Tools/Tracy) with the pinned clang-format and
// Loum/Native/.clang-format (CppRules.md S5). Run from anywhere, after `dotnet build` has fetched the
// toolchain:
//
//   dotnet run --file Loum/Tools/Format/Format.cs               formats the files in place
//   dotnet run --file Loum/Tools/Format/Format.cs -- --check    changes nothing, fails if any file
//                                                               isn't formatted (CI runs this)
//
// Only the pinned clang-format is used, never one found on PATH: another version lays code out
// slightly differently, and the check would fail for the next person. CLion and Rider read
// .clang-format too, so formatting on save gives the same result, but for Loum/Tools/Tracy: none
// sits above that folder, so run this after changing what's in it.

using System.Diagnostics;

var root = FindRoot();
var check = args.Contains("--check");
var native = Path.Combine(root, "Loum", "Native");

var llvm = Capture(
        "dotnet",
        $"msbuild \"{Path.Combine(root, "Loum", "Loum.csproj")}\" -getProperty:LoumLlvmDir -nologo"
    )
    .Trim();
var exe = Path.Combine(llvm, "bin", OperatingSystem.IsWindows() ? "clang-format.exe" : "clang-format");
if (!File.Exists(exe))
{
    Console.Error.WriteLine(
        $"No pinned clang-format at {exe}: run `dotnet build` first. (On Windows, llvm-mingw may "
            + "not ship one: CLion's built-in formatter reads the same .clang-format, and CI checks on Linux.)"
    );
    return 1;
}

// Our sources, the native tests (decision 128) and the header Tracy's viewer is built with on
// Windows (decision 370), which lays out by the same .clang-format from outside its folder.
string[] folders =
[
    Path.Combine(native, "src"),
    Path.Combine(native, "tests"),
    Path.Combine(root, "Loum", "Tools", "Tracy"),
];
var files = folders
    .AsValueEnumerable()
    .SelectMany(folder => Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories))
    .Where(f => f.EndsWith(".cpp", StringComparison.Ordinal) || f.EndsWith(".hpp", StringComparison.Ordinal))
    .Order(StringComparer.Ordinal)
    .ToArray();
var list = files.AsValueEnumerable().Select(f => $"\"{f}\"").JoinToString(" ");

using var process = Process.Start(
    new ProcessStartInfo(exe, "--style=file:.clang-format " + (check ? "--dry-run --Werror " : "-i ") + list)
    {
        WorkingDirectory = native,
    }
)!; // !: null only when an existing process is reused, never for a new file
process.WaitForExit();
if (process.ExitCode != 0)
{
    Console.Error.WriteLine(
        check
            ? "Some files aren't formatted (see above): run `dotnet run --file Loum/Tools/Format/Format.cs`."
            : $"clang-format failed with exit code {process.ExitCode}."
    );
    return 1;
}
Console.WriteLine(check ? $"{files.Length} files are formatted." : $"Formatted {files.Length} files.");
return 0;

static string FindRoot()
{
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "Messy.slnx")))
            return dir.FullName;
    }

    throw new InvalidOperationException("Run from inside the Messy repo (no Messy.slnx found above).");
}

static string Capture(string file, string arguments)
{
    using var process = Process.Start(new ProcessStartInfo(file, arguments) { RedirectStandardOutput = true })!; // !: as above
    var text = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"{file} {arguments} failed.");
    return text;
}

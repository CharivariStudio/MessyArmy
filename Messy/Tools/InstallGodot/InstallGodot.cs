// Installs the Godot that Godot.props pins into .godot-bin/ (#426), for ./godot and godot.ps1 to run. setup.sh and
// setup.ps1 run it; by hand, from anywhere in the repo:
//
//   dotnet run --file Messy/Tools/InstallGodot/InstallGodot.cs
//
// This machine's archive is downloaded from the pinned release, checked against its pinned SHA-512 and extracted into
// .godot-bin/, which a stamp, .godot-bin/installed, marks done: its first line is the archive's hash. A run whose stamp
// holds the pinned hash and whose executables are there does nothing, so only a changed pin downloads again; the
// Godot installed before is then removed. A failed download, or an archive whose hash isn't the pinned one, is deleted
// and fails the run, the Godot installed before left as it was: nothing is ever fetched from another source. One
// program for both OSes, rather than a step in each script: Linux has no unzip on every machine (the CI runner's
// hasn't), and the SDK setup installs first is all it needs. macOS and processors other than x64 have no pin: the run
// says so and succeeds, Godot then being the developer's own (GODOT, or godot-mono on PATH).

using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Xml.Linq;

var root = FindRoot();
var pin = XDocument.Load(Path.Combine(root, "Godot.props"));
var version = Pinned("GodotVersion");

var platform =
    RuntimeInformation.OSArchitecture != Architecture.X64 ? null
    : OperatingSystem.IsWindows() ? "Windows"
    : OperatingSystem.IsLinux() ? "Linux"
    : null;
if (platform is null)
{
    Console.WriteLine(
        $"Godot {version} is pinned for Windows and Linux on x64 alone: install its .NET build yourself and set GODOT "
            + "to its executable."
    );
    return 0;
}

var archiveName = Pinned($"Godot{platform}Archive");
var sha512 = Pinned($"Godot{platform}Sha512"); // lowercase, as GodotPinTests holds it: the launchers compare its text
string[] executables = [Pinned($"Godot{platform}Editor"), Pinned($"Godot{platform}Console")];
var url = $"{Pinned("GodotRelease").TrimEnd('/')}/{archiveName}";

var bin = Path.Combine(root, ".godot-bin");
var stamp = Path.Combine(bin, "installed");
if (Installed())
{
    Console.WriteLine($"Godot {version} is installed in {bin}.");
    return 0;
}

// Two runs at once (a launcher clicked twice, or beside a setup): one installs while the other waits, then finds it
// done. Its file stays in .godot-bin/, which a reinstall empties of folders only.
Directory.CreateDirectory(bin);
using (var gate = WaitForGate(Path.Combine(bin, "install.lock")))
{
    if (Installed())
    {
        Console.WriteLine($"Godot {version} is installed in {bin}.");
        return 0;
    }

    // One name whatever the pin, so a download cut short by a kill is overwritten by the next, never left behind.
    var archive = Path.Combine(bin, "download.zip");
    try
    {
        if (!await Download(archive))
            return 1;
        var got = Hash(archive);
        if (got != sha512)
        {
            Console.Error.WriteLine(
                $"{archiveName} doesn't match its pinned SHA-512 (Godot.props), so it's deleted and nothing was "
                    + $"installed: the download is corrupt, or the file was changed on the server.\n  pinned: {sha512}\n"
                    + $"  got:    {got}"
            );
            return 1;
        }
        return Install(archive) ? 0 : 1;
    }
    finally
    {
        try
        {
            File.Delete(archive);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Windows' scanner may still hold the archive it saw written: the install stands, the next run overwrites it.
            Console.Error.WriteLine($"Couldn't delete {archive} ({e.Message}); the next run overwrites it.");
        }
    }
}

// The archive, with a line every 10 %: a hundred megabytes and more, on a console a teammate watches.
async Task<bool> Download(string archive)
{
    Console.WriteLine($"Downloading Godot {version}: {url}");
    // HttpClient's timeout ends with the headers; a transfer stalled after them would hang setup for good, so each
    // read gets two minutes too.
    using var stalled = new CancellationTokenSource();
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = File.Create(archive);
        var buffer = new byte[1 << 20];
        long done = 0;
        var next = total / 10;
        while (true)
        {
            stalled.CancelAfter(TimeSpan.FromMinutes(2));
            var read = await input.ReadAsync(buffer, stalled.Token);
            if (read == 0)
                break;
            await output.WriteAsync(buffer.AsMemory(0, read));
            done += read;
            if (total > 0 && done >= next)
            {
                Console.WriteLine(
                    string.Create(CultureInfo.InvariantCulture, $"  {100 * done / total} % of {total >> 20} MB")
                );
                next += total / 10;
            }
        }
        return true;
    }
    catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
    {
        var why = stalled.IsCancellationRequested ? "no data came for two minutes" : e.Message;
        Console.Error.WriteLine(
            $"Couldn't download Godot {version} from {url}: {why}\nCheck the network connection and run setup again. "
                + "Godot is only ever fetched from the release Godot.props pins."
        );
        return false;
    }
}

// Over the old install, once the archive is known good: the stamp goes first and comes back last, so a run cut short
// anywhere in between leaves no stamp, and the next one installs again.
bool Install(string archive)
{
    try
    {
        File.Delete(stamp);
        foreach (var old in Directory.GetDirectories(bin))
            Directory.Delete(old, recursive: true);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine(
            $"Couldn't remove the Godot installed before ({e.Message}): is it running? Close it and run setup again."
        );
        return false;
    }

    Console.WriteLine($"Extracting Godot {version} into {bin}.");
    try
    {
        ZipFile.ExtractToDirectory(archive, bin);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
    {
        Console.Error.WriteLine($"Couldn't extract {archiveName} ({e.Message}): run setup again once that's fixed.");
        return false;
    }
    foreach (var executable in executables)
    {
        var path = Path.Combine(bin, executable);
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"Godot.props names {executable}, which {archiveName} doesn't hold.");
            return false;
        }
        // .NET extracts a zip entry's Unix mode, which the release gives its executables; set anyway, should a
        // release ever drop it.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
    }
    File.WriteAllText(stamp, $"{sha512}\nGodot {version}, {archiveName}\n");
    Console.WriteLine($"Godot {version} is installed in {bin}.");
    return true;
}

// Done when the stamp holds the pinned hash and the executables are there. The launchers in Messy/Tools/GodotEditor/,
// Linux's godot-editor.sh and Windows' GodotEditor.ps1, check the same, but for the editor's executable alone; ./godot
// and godot.ps1 look for the executable alone.
bool Installed()
{
    if (!File.Exists(stamp) || File.ReadAllLines(stamp) is not [var installed, ..] || installed != sha512)
        return false;
    foreach (var executable in executables)
    {
        if (!File.Exists(Path.Combine(bin, executable)))
            return false;
    }
    return true;
}

string Pinned(string name)
{
    foreach (var element in pin.Descendants(name))
    {
        if (element.Value.Trim() is { Length: > 0 } value)
            return value;
    }
    throw new InvalidOperationException($"Godot.props has no {name}.");
}

// The file held open alone: an exclusive open is a lock on both OSes, gone with its process however that ends. Only
// another holder is worth waiting for (Windows' sharing violation, Linux's EWOULDBLOCK).
static FileStream WaitForGate(string path)
{
    var told = false;
    while (true)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e) when (e.HResult == (OperatingSystem.IsWindows() ? unchecked((int)0x80070020) : 11))
        {
            if (!told)
                Console.WriteLine("Another run is installing Godot in this clone: waiting for it.");
            told = true;
            Thread.Sleep(1000);
        }
    }
}

static string Hash(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexStringLower(SHA512.HashData(stream));
}

static string FindRoot()
{
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "Godot.props")))
            return dir.FullName;
    }

    throw new InvalidOperationException("Run from inside the Messy repo (no Godot.props found above).");
}

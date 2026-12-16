using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Loum.Authoring;

namespace Loum.Presentation.Looks;

/// <summary>
/// The <c>looks &lt;data folder&gt;</c> command: writes, from the game's data, the looks its Godot project shows each
/// entry with (a resource per entry, the classes they're of, and the service that reads them), and is their one
/// writer. A game's program offers it, run from the project's folder; the editor's Write looks runs that program. It
/// writes nothing while the data has an error. What it writes is the same on every machine: commit it with the data.
/// </summary>
/// <remarks>
/// Decision 504. For each section whose entries show something (a <c>look_schema</c>, its own or an entry's), into the
/// game's looks folder (<see cref="LookTarget"/>):
/// <list type="bullet">
/// <item>its class, a <c>[GlobalClass]</c> <c>Resource</c> with a typed property per slot, and a class deriving it for each
/// entry adding slots of its own (decision 97), in <c>Generated/</c>; a class per block of its schema (decision 518),
/// blocks of the same key and slots sharing one, and one deriving it for each entry adding slots to it;</item>
/// <item>a <c>.tres</c> per entry, <c>buildings/warehouse.tres</c>: each value the data writes set, and listed as the
/// data's with its source (<see cref="LookSources"/>, decision 100); each asset slot the data leaves out as the artist
/// set it in Godot, kept across a rewrite, or the artist's to-do when unset (decision 101); each block a sub-resource of
/// it, its id the same in every rewrite (<c>warehouse_badge</c>), its own values and the artist's kept alike;</item>
/// <item>the service, a class the game binds as the kit's <c>ILooks</c>, with each section's typed <c>Of</c>.</item>
/// </list>
/// A file whose text doesn't change isn't written; an entry gone from the data has its <c>.tres</c> removed, a class no
/// section or entry has any more its file, each said. It reads the data as <c>check</c> does and writes nothing when the
/// data has an error, or when one look can't be made (all or nothing, as <c>footprints</c>): one file failing to write
/// leaves the others written, said.
/// </remarks>
// D7: a tool's text, never the sim's.
public static class LookCommand
{
    /// <summary>The command's line in a program's usage: <c>looks &lt;data folder&gt;</c>.</summary>
    public const string Usage = "looks <data folder>";

    /// <summary>
    /// Runs the command: writes the looks of the data folder <paramref name="args"/> names into the game's looks
    /// folder, the working directory being the project's folder. What it writes, removes, warns of and refuses, and
    /// the artist's to-do, go to <paramref name="output"/>.
    /// </summary>
    /// <remarks><paramref name="assets"/> is the data's assets root: decision 102.</remarks>
    /// <param name="args">The command's arguments after its name: the data folder alone.</param>
    /// <param name="game">The game's <c>LoumGame.Definition</c>: what the data is read with.</param>
    /// <param name="assets">
    /// The data's assets root, from the project's folder: <c>Messy/Art</c>, <c>res://Messy/Art/</c> in Godot.
    /// </param>
    /// <param name="target">Where the game's looks go, and what its code names them.</param>
    /// <param name="output">Where the command says what it did.</param>
    /// <returns>
    /// 0 when every look was written or was already so; 1 when the arguments or the data are wrong, a look can't be
    /// made (then nothing is written), or a file couldn't be written or removed.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static int Run(
        IReadOnlyList<string> args,
        GameDefinition game,
        string assets,
        LookTarget target,
        TextWriter output
    ) =>
        Run(
            args,
            game,
            assets,
            target,
            Directory.GetCurrentDirectory(),
            output,
            stale: !SourceStamp.ServerIsCurrent(AppContext.BaseDirectory),
            replace: null
        );

    /// <summary>
    /// <see cref="Run(IReadOnlyList{string}, GameDefinition, string, LookTarget, TextWriter)"/> from the project's folder
    /// <paramref name="project"/>, told whether the program is stale (decision 233's stamp), with a test's hand on how a
    /// written file replaces the old one.
    /// </summary>
    internal static int Run(
        IReadOnlyList<string> args,
        GameDefinition game,
        string assets,
        LookTarget target,
        string project,
        TextWriter output,
        bool stale,
        Action<string, string>? replace
    )
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(output);
        if (args is not [var folder])
        {
            output.WriteLine($"usage: {Usage}");
            return 1;
        }
        if (stale)
        {
            output.WriteLine(
                "warning: this program was built from other sources than this repository's: build the project again, and write again, or what it writes may not be what the build compiles."
            );
        }
        if (!Directory.Exists(folder))
        {
            output.WriteLine($"`{folder}` isn't a folder: {Usage}");
            return 1;
        }
        var load = GameData.LoadFolder(folder, game, Path.Combine(project, assets));
        if (load.Data is not { } data)
        {
            output.WriteLine("The data has errors, so no look was written: fix them first (`check`).");
            foreach (var error in load.Diagnostics.AsValueEnumerable().Where(static d => d.Severity == Severity.Error))
                output.WriteLine($"  {error}");
            return 1;
        }

        var sections = Sections(data);
        var notes = new List<string>();
        var refused = new List<string>();
        var plan = GodotLookFiles.Plan(sections, target, notes, refused);
        Refuse(sections, refused);

        var looks = Path.Combine(project, target.Folder);
        var res = $"res://{target.Folder.Trim('/')}";
        var assetsRes = $"res://{assets.Trim('/')}/";
        var files = new List<(string Path, string Shown, string Text)>();
        var toDo = new List<string>();
        var resources = 0;
        if (refused.Count == 0)
        {
            foreach (var section in sections)
            {
                var type = plan.Sections[section.Key];
                files.Add(Class(looks, target, type, GodotLookFiles.ClassText(type, section, null, target)));
                foreach (var entry in section.Entries)
                {
                    if (plan.Entries.TryGetValue((section.Key, entry.Key), out var own))
                    {
                        files.Add(Class(looks, target, own, GodotLookFiles.ClassText(own, section, entry.Key, target)));
                    }
                }
            }
            foreach (var (type, places) in plan.Blocks)
                files.Add(Class(looks, target, type, GodotLookFiles.BlockText(type, places, target)));
            foreach (var ((section, entry, at), type) in plan.EntryBlocks)
            {
                files.Add(Class(looks, target, type, GodotLookFiles.EntryBlockText(type, section, entry, at, target)));
            }
            files.Add(
                (
                    Path.Combine(looks, GodotLookFiles.Classes, GodotLookFiles.ServiceFile(target)),
                    $"{target.Folder}/{GodotLookFiles.Classes}/{GodotLookFiles.ServiceFile(target)}",
                    GodotLookFiles.ServiceText(sections, plan.Sections, target)
                )
            );
            foreach (var section in sections)
            {
                foreach (var entry in section.Entries)
                {
                    if (GodotLookFiles.Look(plan, section, entry, refused) is not { } look)
                        continue;
                    var (path, shown) = ResourceFile(looks, target, section, entry);
                    var dropped = new List<string>();
                    try
                    {
                        var existing = File.Exists(path) ? GodotResourceText.Parse(File.ReadAllText(path)) : null;
                        // The query's rule on the file merged (decision 505): what `check` says, from this same parse.
                        if (ToDoLine(section, entry, GodotLookFiles.Unset(look, entry.Values, existing)) is { } line)
                            toDo.Add(line);
                        var text = GodotLookFiles.ResourceText(
                            look,
                            entry.Values,
                            type => $"{res}/{GodotLookFiles.Classes}/{GodotLookFiles.ClassFile(type)}",
                            assetsRes,
                            existing,
                            dropped
                        );
                        files.Add((path, shown, text));
                        resources++;
                    }
                    catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
                    {
                        refused.Add(Unreadable(shown, e));
                        continue;
                    }
                    foreach (var note in dropped)
                        notes.Add($"{shown}: {note}");
                }
            }
        }
        if (refused.Count > 0)
        {
            foreach (var line in refused)
                output.WriteLine(line);
            output.WriteLine("Nothing was written.");
            return 1;
        }
        foreach (var note in notes)
            output.WriteLine($"warning: {note}");
        var failed = false;
        var written = 0;
        foreach (var (path, shown, text) in files)
        {
            var (why, wrote) = ToolFiles.Write(path, text, shown, replace ?? ToolFiles.Replace);
            if (why is not null)
            {
                output.WriteLine(why);
                failed = true;
            }
            else if (wrote)
            {
                output.WriteLine($"{shown}: written");
                written++;
            }
        }
        var removed = 0;
        var unread = new List<string>();
        var gone = Stale(looks, target, files, unread);
        foreach (var line in unread)
        {
            output.WriteLine(line);
            failed = true;
        }
        foreach (var (path, shown, why) in gone)
        {
            try
            {
                File.Delete(path);
                if (path.EndsWith(".cs", StringComparison.Ordinal))
                    File.Delete(path + ".uid"); // Godot's id of the script, beside it
                output.WriteLine($"{shown}: removed, {why}");
                removed++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                output.WriteLine($"`{shown}` couldn't be removed ({ToolFiles.Said(e)}): delete it.");
                failed = true;
            }
        }
        RemoveEmpty(looks);

        if (toDo.Count > 0)
        {
            output.WriteLine($"The artist's to-do ({toDo.Count}), asset slots set neither in the data nor in Godot:");
            foreach (var line in toDo)
                output.WriteLine($"  {line}");
        }
        output.WriteLine(
            $"{sections.Count} section(s), {resources} look(s): {written} file(s) written, {files.Count - written} unchanged"
                + (removed > 0 ? $", {removed} removed" : "")
                + (failed ? "; some couldn't be, said above." : ".")
        );
        return failed ? 1 : 0;
    }

    /// <summary>
    /// The artist's to-do: each look with an asset slot set neither in the data nor in Godot, as a line,
    /// <c>buildings.warehouse: icon, prefab</c>. What the game's program gives the data's <c>check</c> to list after
    /// its errors and warnings. It writes nothing.
    /// </summary>
    /// <remarks>
    /// Decision 505. Read from the game's looks folder as a run of the command reads it: a <c>.tres</c> not written yet
    /// has every asset slot the data leaves out. It takes no lock: what it can't read (a <c>.tres</c> Godot's text
    /// reader refuses, a section whose looks can't be written) is a note. Given to
    /// <see cref="DataCommands.Run(string[], GameDefinition, string, Func{string, ArtistToDo?}?, string[])"/>.
    /// </remarks>
    /// <param name="folder">The data folder.</param>
    /// <param name="game">The game's <c>LoumGame.Definition</c>: what the data is read with.</param>
    /// <param name="assets">The data's assets root, from <paramref name="project"/>.</param>
    /// <param name="target">Where the game's looks are.</param>
    /// <param name="project">The project's folder, which the looks' and the assets' paths are from.</param>
    /// <returns>
    /// The lines and the notes; null when there's nothing to read: the folder isn't one, the data has an error, or no
    /// look was written yet.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static ArtistToDo? ToDo(string folder, GameDefinition game, string assets, LookTarget target, string project)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(project);
        var looks = Path.Combine(project, target.Folder);
        if (!Directory.Exists(folder) || !Directory.Exists(looks)) // decision 505: no looks written yet, nothing said
            return null;
        if (GameData.LoadFolder(folder, game, Path.Combine(project, assets)).Data is not { } data)
            return null;
        var sections = Sections(data);
        // What Write looks refuses is a note: a section whose class it refuses is left out of the lines.
        var notes = new List<string>();
        var plan = GodotLookFiles.Plan(sections, target, notes: [], refused: notes); // its own notes: the command's
        Refuse(sections, notes);
        var lines = new List<string>();
        foreach (var section in sections)
        {
            if (!plan.Sections.ContainsKey(section.Key))
                continue;
            foreach (var entry in section.Entries)
            {
                if (GodotLookFiles.Look(plan, section, entry, notes) is not { } look)
                    continue;
                var (path, shown) = ResourceFile(looks, target, section, entry);
                List<string> unset;
                try
                {
                    var existing = File.Exists(path) ? GodotResourceText.Parse(File.ReadAllText(path)) : null;
                    unset = GodotLookFiles.Unset(look, entry.Values, existing);
                }
                catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
                {
                    notes.Add(Unreadable(shown, e));
                    continue;
                }
                if (ToDoLine(section, entry, unset) is { } line)
                    lines.Add(line);
            }
        }
        return new ArtistToDo(lines, notes);
    }

    // What the command refuses besides the classes: a section's folder named as the classes', a value its slot can't
    // take (a sound written in the data, an asset of another kind).
    private static void Refuse(List<LookSection> sections, List<string> refused)
    {
        foreach (var section in sections)
        {
            if (GodotLookFiles.FolderRefusal(section.Key) is { } refusal)
                refused.Add(refusal);
            foreach (var entry in section.Entries)
            {
                foreach (var value in entry.Values)
                {
                    if (GodotLookFiles.Refusal(value.Type, value.Value) is { } why)
                        refused.Add($"`{section.Key}.{entry.Key}.look.{value.Field}` (at {value.At.Place}) is {why}.");
                }
            }
        }
    }

    // A look's line of the artist's to-do, `buildings.warehouse: icon, prefab`, a block's slot by its path
    // (`units.goblin: badge.icon`); null when nothing is unset.
    private static string? ToDoLine(LookSection section, LookEntry entry, List<string> unset) =>
        unset.Count == 0 ? null : $"{section.Key}.{entry.Key}: {string.Join(", ", unset)}";

    // An entry's `.tres`, its path and as it's said.
    private static (string Path, string Shown) ResourceFile(
        string looks,
        LookTarget target,
        LookSection section,
        LookEntry entry
    ) => (Path.Combine(looks, section.Key, $"{entry.Key}.tres"), $"{target.Folder}/{section.Key}/{entry.Key}.tres");

    // A `.tres` Godot's text reader refuses, said.
    private static string Unreadable(string shown, Exception e) =>
        $"`{shown}` can't be read ({ToolFiles.Said(e)}): fix it in Godot, or delete it to write it anew.";

    /// <summary>
    /// Deletes the files a run of the command left half-written, when it was stopped at its time limit: what an editor
    /// running it calls after stopping it.
    /// </summary>
    /// <remarks>
    /// Decision 448: the files a run writes beside the looks before it replaces them, in the looks' folder and every
    /// folder below it.
    /// </remarks>
    /// <param name="folder">The looks' folder.</param>
    /// <param name="since">When the run started: only files written since are deleted.</param>
    /// <returns>How many were deleted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="folder"/> is null.</exception>
    public static int DeleteLeftovers(string folder, DateTime since) =>
        ToolFiles.DeleteLeftovers(folder, null, since, deep: true);

    /// <summary>
    /// A stamp of what a run of the command writes from, the data and the program: an editor runs the command again
    /// after a build only when it differs from the stamp of the last run that wrote, since the looks can only have
    /// changed with it.
    /// </summary>
    /// <remarks>
    /// Decision 504. Every <c>*.yaml</c> of the data folder, by its path from it and its bytes, and the program, by its
    /// path, size and time. The same files give the same stamp, in any order of finding them.
    /// </remarks>
    /// <param name="data">The data folder.</param>
    /// <param name="program">The game's program that runs the command.</param>
    /// <returns>The stamp, a SHA-256 in lowercase hexadecimal.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static string Stamp(string data, string program)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(program);
        var files = Directory.Exists(data) ? Directory.GetFiles(data, "*.yaml", SearchOption.AllDirectories) : [];
        var named = new List<(string Name, string Path)>(files.Length);
        foreach (var file in files)
        {
            if (file.EndsWith(".yaml", StringComparison.Ordinal)) // Windows' pattern also matches `.yamlx`
                named.Add((Path.GetRelativePath(data, file).Replace('\\', '/'), file));
        }
        named.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (name, path) in named)
        {
            hash.AppendData(Encoding.UTF8.GetBytes($"{name}\n"));
            hash.AppendData(File.ReadAllBytes(path));
            hash.AppendData([0]);
        }
        var built = File.Exists(program) ? new FileInfo(program) : null;
        hash.AppendData(
            Encoding.UTF8.GetBytes(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{program}\n{built?.Length ?? -1}\n{built?.LastWriteTimeUtc.Ticks ?? -1}"
                )
            )
        );
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Every section whose entries show something, each with its schema and its entries, in the data's order.</summary>
    private static List<LookSection> Sections(GameData data)
    {
        var sections = new List<LookSection>();
        foreach (var table in data.Tables)
        {
            if (table.Shape.Single)
                continue;
            var key = table.Shape.Key;
            var schema = data.Looks.Schema(key);
            var entries = new List<LookEntry>(table.Keys.Count);
            var adds = false;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                var added = data.Looks.Added(key, i);
                adds |= added.Count > 0;
                entries.Add(new LookEntry(table.Keys[i], added, data.Looks.Of(key, i)));
            }
            if (schema is not null || adds)
                sections.Add(new LookSection(key, table.Shape.Type, schema ?? [], entries));
        }
        return sections;
    }

    private static (string Path, string Shown, string Text) Class(
        string looks,
        LookTarget target,
        GodotClass type,
        string text
    ) =>
        (
            Path.Combine(looks, GodotLookFiles.Classes, GodotLookFiles.ClassFile(type)),
            $"{target.Folder}/{GodotLookFiles.Classes}/{GodotLookFiles.ClassFile(type)}",
            text
        );

    // What the looks' folder holds that this run wrote before and not now: a look of a section's folder (a `.tres`
    // holding the data's sources, which every look this writes holds), its entry gone; a class or a service of the
    // classes' folder no section or entry has any more. Nothing else of the folder is touched: an artist's own resource
    // beside the looks (a SpriteFrames a look names) is the artist's. What can't be read is said in `unread`.
    private static List<(string Path, string Shown, string Why)> Stale(
        string looks,
        LookTarget target,
        List<(string Path, string Shown, string Text)> files,
        List<string> unread
    )
    {
        var stale = new List<(string, string, string)>();
        if (!Directory.Exists(looks))
            return stale;
        var kept = new HashSet<string>(StringComparer.Ordinal); // looked up only
        foreach (var (path, _, _) in files)
            _ = kept.Add(Path.GetFullPath(path));
        try
        {
            var folders = Directory.GetDirectories(looks);
            Array.Sort(folders, StringComparer.Ordinal);
            foreach (var folder in folders)
            {
                var name = Path.GetFileName(folder);
                var classes = name == GodotLookFiles.Classes;
                var found = Directory.GetFiles(folder, classes ? "*.cs" : "*.tres");
                Array.Sort(found, StringComparer.Ordinal);
                foreach (var file in found)
                {
                    if (kept.Contains(Path.GetFullPath(file)) || (!classes && !Written(file)))
                        continue;
                    var shown = $"{target.Folder}/{name}/{Path.GetFileName(file)}";
                    stale.Add(
                        (
                            file,
                            shown,
                            classes
                                ? "no section or entry has that class any more"
                                : $"`{name}.{Path.GetFileNameWithoutExtension(file)}` is in the data's looks no more"
                        )
                    );
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stale.Clear(); // none removed, as it says: never some of the looks gone and not others
            unread.Add(
                $"`{target.Folder}` couldn't be read for the looks gone ({ToolFiles.Said(e)}): none was removed."
            );
        }
        return stale;

        // A look this command wrote: what it writes always holds the data's sources, even none.
        static bool Written(string file) =>
            File.ReadAllText(file).Contains($"\nmetadata/{LookSources.Metadata} = ", StringComparison.Ordinal);
    }

    // A section's folder left empty by its removals, gone with them; one that can't be read or deleted, left.
    private static void RemoveEmpty(string looks)
    {
        try
        {
            if (!Directory.Exists(looks))
                return;
            foreach (var folder in Directory.GetDirectories(looks))
            {
                if (Directory.GetFileSystemEntries(folder).Length == 0)
                    Directory.Delete(folder);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // an empty folder left is harmless
    }
}

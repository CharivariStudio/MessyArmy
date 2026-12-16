// Messy's commands: Loum's data commands with Messy's declarations and its assets root (decision 93),
// the folder Messy.Content's bake also watches (`LoumBakeAssets`): the two name the same folder; and
// Messy's own `run` (decision 157), `save replay`, a save played again from its command log (decision 414), and
// `checksums`, which compares what `run --checksums` wrote (decision 384);
// `footprints`, Loum's door for an editor tool's shapes (#143), writing Messy's `footprints:` section into its own
// generated file (decision 441); `wait-for-writes`, which the bake runs before it reads the data, waiting for the
// editor's (decision 448); `points`, a copy of the data whose units have no body, for JPSW's runs on it (#213);
// `mosaic-maps`, Messy's maps for the Mosaic library's tests, with the Mosaic's tables hashes (#217, decision 478);
// `looks`, Loum's writer of the looks for Godot's project (decision 504), where Messy.Cli.LooksTarget says, which
// gives `check` the artist's to-do too (decision 505).
const string Assets = "Messy/Art";
if (args is ["looks", .. var data])
{
    // From Godot's project, which the looks' paths are from: the working directory when Write looks runs it, MessyArmy/
    // when run by hand from the repo's root (decision 519).
    var looksData = data is [{ Length: > 0 }] ? [Path.GetFullPath(data[0])] : data; // else the command says its usage
    Directory.SetCurrentDirectory(Messy.Cli.LooksTarget.Project(Directory.GetCurrentDirectory()));
    return Loum.Presentation.Looks.LookCommand.Run(
        looksData,
        Messy.Game.LoumGame.Definition,
        Assets,
        Messy.Cli.LooksTarget.Messy,
        Console.Out
    );
}
if (args is ["footprints", .. var shapes])
{
    return Loum.Presentation.FootprintCommand.Run(
        shapes,
        Messy.Game.LoumGame.Definition,
        "map_objects",
        "footprints",
        ("map", "sub_tiles"),
        Console.In,
        Console.Out
    );
}
if (args is ["wait-for-writes", .. var held])
    return Loum.Presentation.WriteLock.Run(held, Console.Out);
if (args is ["save", "replay", .. var replay])
    return Messy.Cli.ReplayCommand.Run(replay, Assets, Console.Out);
if (args is ["save", .. var save])
    return Loum.Core.SaveCommand.Run(save, Messy.Game.LoumGame.Definition, Assets, Console.Out, Console.Error);
if (args is ["checksums", .. var files])
    return Messy.Cli.ChecksumsCommand.Run(files, Console.Out);
if (args is ["points", .. var folders])
    return Messy.Cli.PointsCommand.Run(folders, Assets, Console.Out);
if (args is ["mosaic-maps", .. var maps])
    return Messy.Cli.MosaicMapsCommand.Run(maps, Assets, Console.Out);
if (args is not ["run", .. var rest])
{
    return Loum.Authoring.DataCommands.Run(
        args,
        Messy.Game.LoumGame.Definition,
        Assets,
        // `check`'s artist's to-do (decision 505), from Godot's project
        Messy.Cli.LooksTarget.ToDo(Assets, Messy.Cli.LooksTarget.Project(Directory.GetCurrentDirectory())),
        Messy.Cli.RunCommand.Command,
        Loum.Core.SaveCommand.Command,
        Messy.Cli.ReplayCommand.Command,
        Messy.Cli.ChecksumsCommand.Command,
        Messy.Cli.PointsCommand.Command,
        Messy.Cli.MosaicMapsCommand.Command,
        Loum.Presentation.FootprintCommand.Usage,
        Loum.Presentation.Looks.LookCommand.Usage,
        Loum.Presentation.WriteLock.Usage
    );
}

// `run` stops after its tick on the first Ctrl+C, closing the Explorer it serves (decision 357); a
// second ends it at once.
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += OnCancel;
try
{
    return Messy.Cli.RunCommand.Run(rest, Assets, Console.Out, stop.Token);
}
finally
{
    Console.CancelKeyPress -= OnCancel; // before `stop` is disposed
}

void OnCancel(object? sender, ConsoleCancelEventArgs press)
{
    press.Cancel = !stop.IsCancellationRequested;
    stop.Cancel();
}

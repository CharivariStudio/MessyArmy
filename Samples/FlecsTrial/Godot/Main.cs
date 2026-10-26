using Godot;
using Messy.FlecsTrial;

/// <summary>Runs the Flecs trial inside Godot and quits with 0 if every check passed.</summary>
public partial class Main : Node
{
    public override void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();
        if (args.Length == 0)
        {
            GD.PrintErr("pass the GD.yaml path after `--`");
            GetTree().Quit(2);
            return;
        }

        var ok = Trial.RunAll(Trial.Bake(args[0]), line => GD.Print(line));
        GD.Print($"Godot {Engine.GetVersionInfo()["string"]}");
        GetTree().Quit(ok ? 0 : 1);
    }
}

using System.Runtime.InteropServices;
using Godot;
using Messy.BindingTrial;

/// <summary>Runs the binding trial inside Godot and quits with 0 if every check passed.</summary>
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

        // Godot only resolves native libraries listed in deps.json, and Assembly.Location is empty.
        var dir = ProjectSettings.GlobalizePath("res://.godot/mono/temp/bin/Debug");
        NativeLibrary.SetDllImportResolver(typeof(Messy.Ecs.World).Assembly, (name, _, _) =>
            name == "messy_native" ? NativeLibrary.Load(Path.Combine(dir, "messy_native.dll")) : IntPtr.Zero);

        try
        {
            var ok = Trial.RunAll(Trial.Bake(args[0]), line => GD.Print(line));
            GD.Print($"Godot {Engine.GetVersionInfo()["string"]}");
            GetTree().Quit(ok ? 0 : 1);
        }
        catch (Exception e)
        {
            GD.PrintErr(e.ToString());
            GetTree().Quit(1);
        }
    }
}

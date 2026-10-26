using System;
using System.IO;
using System.Runtime.InteropServices;
using Godot;
using Messy.CppTrial;

/// <summary>Runs the native trial through the C ABI and quits with 0 if every check passed.</summary>
public partial class Main : Node
{
    public override void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();
        if (args.Length == 0)
        {
            GD.PrintErr("pass the trial_defs.txt path after `--`");
            GetTree().Quit(2);
            return;
        }

        // Godot loads assemblies in its own load context, which only resolves native libraries
        // listed in deps.json. The adapter says where ours is; the binding stays engine-free.
        // Assemblies are loaded from memory (Assembly.Location is empty), so the folder comes from
        // the project's build output here; an exported game would use the executable's folder.
        var dir = ProjectSettings.GlobalizePath("res://.godot/mono/temp/bin/Debug");
        NativeLibrary.SetDllImportResolver(typeof(TrialNative).Assembly, (name, _, _) =>
            name == "cpptrial_native" ? NativeLibrary.Load(Path.Combine(dir, "cpptrial_native.dll")) : IntPtr.Zero);

        try
        {
            var result = TrialNative.Run(args[0]);
            GD.Print(result.Log);
            GD.Print($"through the C ABI in Godot {Engine.GetVersionInfo()["string"]} ({TrialNative.Compiler()}): " +
                     $"Flecs {result.FlecsChecksum:X16}, EnTT {result.EnttChecksum:X16}");
            GetTree().Quit(result.Status == 1 ? 0 : 1);
        }
        catch (Exception e)
        {
            GD.PrintErr(e.ToString());
            GetTree().Quit(1);
        }
    }
}

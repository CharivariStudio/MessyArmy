using Messy.CppTrial;

// Check 5 from .NET: the native trial through the C ABI and the netstandard2.1 binding.
if (args is not [var defs])
{
    Console.Error.WriteLine("usage: CppTrial.Native <trial_defs.txt>");
    return 2;
}

var result = TrialNative.Run(defs);
Console.Write(result.Log);
Console.WriteLine($"through the C ABI ({TrialNative.Compiler()}, {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}): " +
                  $"Flecs {result.FlecsChecksum:X16}, EnTT {result.EnttChecksum:X16}");
return result.Status == 1 ? 0 : 1;

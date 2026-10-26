using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Messy.CppTrial
{
    /// <summary>
    /// P/Invoke over the trial's C ABI. Plain types only and no callbacks into managed code, so it
    /// also works under Unity's IL2CPP.
    /// </summary>
    public static class TrialNative
    {
        private const string Lib = "cpptrial_native";

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        private static extern int trial_run(byte[] defsPath, byte[] log, int capacity, out ulong flecsSum, out ulong enttSum);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr trial_compiler();

        public readonly struct Result
        {
            public Result(int status, string log, ulong flecs, ulong entt)
            {
                Status = status;
                Log = log;
                FlecsChecksum = flecs;
                EnttChecksum = entt;
            }

            /// <summary>1: every check passed, 0: a check failed, -1: error.</summary>
            public int Status { get; }
            public string Log { get; }
            public ulong FlecsChecksum { get; }
            public ulong EnttChecksum { get; }
        }

        public static Result Run(string defsPath)
        {
            var path = Encoding.UTF8.GetBytes(defsPath + "\0");
            var log = new byte[1 << 16];
            var status = trial_run(path, log, log.Length, out var flecs, out var entt);
            var length = Array.IndexOf(log, (byte)0);
            return new Result(status, Encoding.UTF8.GetString(log, 0, length < 0 ? log.Length : length), flecs, entt);
        }

        public static string Compiler() => Marshal.PtrToStringAnsi(trial_compiler()) ?? "";
    }
}

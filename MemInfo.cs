using System;
using System.Runtime.InteropServices;
using UnityEngine.Profiling;

namespace YetAnotherOptimizationNobodyAskedFor
{
    // Process.WorkingSet64 is always 0 under Unity's Mono, so ask Windows directly.
    internal static class MemInfo
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Counters
        {
            public uint cb, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
        }

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("psapi.dll", SetLastError = true)] private static extern bool GetProcessMemoryInfo(IntPtr process, out Counters counters, uint size);

        // private = committed RAM that is ours alone, the number that matters for the 92% RAM problem
        internal static string Process()
        {
            try
            {
                var c = new Counters { cb = (uint)Marshal.SizeOf(typeof(Counters)) };
                if (!GetProcessMemoryInfo(GetCurrentProcess(), out c, c.cb)) return "ws ? MB";
                return $"ws {(long)c.WorkingSetSize.ToUInt64() >> 20} MB, private {(long)c.PrivateUsage.ToUInt64() >> 20} MB";
            }
            catch { return "ws ? MB"; }
        }

        internal static long PrivateMb()
        {
            try
            {
                var c = new Counters { cb = (uint)Marshal.SizeOf(typeof(Counters)) };
                return GetProcessMemoryInfo(GetCurrentProcess(), out c, c.cb) ? (long)c.PrivateUsage.ToUInt64() >> 20 : -1;
            }
            catch { return -1; }
        }

        internal static string Unity() =>
            $"unity {Profiler.GetTotalAllocatedMemoryLong() >> 20}/{Profiler.GetTotalReservedMemoryLong() >> 20} MB, mono {Profiler.GetMonoUsedSizeLong() >> 20}/{Profiler.GetMonoHeapSizeLong() >> 20} MB";
    }
}

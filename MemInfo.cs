using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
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

        private static readonly string[] RecorderNames =
        {
            "System Used Memory", "Total Used Memory", "GC Used Memory", "Audio Used Memory", "Gfx Used Memory", "Video Used Memory", "Profiler Used Memory",
        };
        private static List<(string name, ProfilerRecorder rec)> _recorders;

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

        // release players only expose the coarse memory counters, which still split audio/gfx/system from the rest
        internal static string Recorders()
        {
            if (_recorders == null)
            {
                _recorders = new List<(string, ProfilerRecorder)>();
                foreach (var n in RecorderNames)
                {
                    try
                    {
                        var r = ProfilerRecorder.StartNew(ProfilerCategory.Memory, n);
                        if (r.Valid) _recorders.Add((n, r));
                    }
                    catch { }
                }
            }
            var sb = new StringBuilder();
            foreach (var (n, r) in _recorders) sb.Append($"{n.Replace(" Memory", "").ToLowerInvariant()} {r.CurrentValue >> 20} MB, ");
            return sb.Length == 0 ? "no recorders" : sb.ToString(0, sb.Length - 2);
        }

        // one-off, so the next census knows which native counters this build actually has
        internal static string AvailableMemoryCounters()
        {
            try
            {
                var handles = new List<ProfilerRecorderHandle>();
                ProfilerRecorderHandle.GetAvailable(handles);
                var names = new List<string>();
                foreach (var h in handles)
                {
                    var d = ProfilerRecorderHandle.GetDescription(h);
                    if (d.Category == ProfilerCategory.Memory) names.Add(d.Name);
                }
                names.Sort(StringComparer.Ordinal);
                return $"{names.Count} memory counters: " + string.Join(", ", names);
            }
            catch (Exception ex) { return "counter list failed: " + ex.Message; }
        }
    }
}

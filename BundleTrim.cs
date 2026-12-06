using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Comfort.Common;
using Diz.DependencyManager;
using Diz.Resources;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Profiling;

namespace YetAnotherOptimizationNobodyAskedFor
{
    // EasyBundle loads every asset of a bundle up front (LoadAllAssetsAsync) and then keeps the AssetBundle open for
    // the rest of the process. On the headless a raid opens ~2,000 of them. Unload(false) closes the file and its
    // native bookkeeping but keeps every loaded asset alive.
    // A dependency bundle must be open while a dependent loads its assets, or their references into it break.
    // So dependencies are only closed while nothing is loading, and reopened in a prefix on the dependent's Load.
    // A reopened bundle hands out fresh copies to the new dependent, so it stays open from then on.
    internal static class BundleTrim
    {
        private const int PerFrame = 20;

        private static HashSet<string> _needed;
        private static EasyBundle[] _bundles;
        private static Dictionary<string, EasyBundle> _byKey;
        private static readonly HashSet<EasyBundle> Closed = new HashSet<EasyBundle>();
        private static readonly HashSet<EasyBundle> Hot = new HashSet<EasyBundle>();
        private static long _closedTotal, _freed, _reopened, _reopenCost;

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(EasyBundle), nameof(EasyBundle.Load)), prefix: new HarmonyMethod(typeof(BundleTrim), nameof(LoadPrefix)));
        }

        internal static IEnumerator Run(Func<bool> enabled, Func<bool> deps)
        {
            var wait = new WaitForSecondsRealtime(3f);
            while (true)
            {
                yield return wait;
                if (!enabled() || !Prepare()) continue;

                int leaves = 0, shared = 0, inFrame = 0;
                long freed = 0;
                var watch = Stopwatch.StartNew();
                var loading = deps() && AnyLoading();
                foreach (var b in _bundles)
                {
                    if (b == null || b._bundle == null || b.LoadState == null || b.LoadState.Value != ELoadState.Loaded || Hot.Contains(b)) continue;
                    var isDep = _needed.Contains(b.Key);
                    if (isDep && (!deps() || loading)) continue;

                    var before = Profiler.GetTotalAllocatedMemoryLong();
                    b._bundle.Unload(false);
                    b._bundle = null;
                    freed += before - Profiler.GetTotalAllocatedMemoryLong();
                    if (isDep) { Closed.Add(b); shared++; } else leaves++;
                    if (++inFrame >= PerFrame) { inFrame = 0; yield return null; loading = deps() && AnyLoading(); }
                }
                if (leaves + shared == 0) continue;
                _closedTotal += leaves + shared;
                _freed += freed;
                Plugin.Out($"bundle trim: closed {leaves} + {shared} shared, unity -{freed >> 20} MB in {watch.ElapsedMilliseconds} ms | total {_closedTotal}, -{_freed >> 20} MB, reopened {_reopened} (+{_reopenCost >> 20} MB) | {MemInfo.Process()}, {MemInfo.Unity()}");
            }
        }

        // rarely true for long; sweeps run every 3 s, so dependencies get their quiet moment
        private static bool AnyLoading()
        {
            foreach (var b in _bundles)
                if (b != null && b.LoadState != null && (b.LoadState.Value == ELoadState.Loading || b.LoadState.Value == ELoadState.Unloading)) return true;
            return false;
        }

        private static void LoadPrefix(EasyBundle __instance)
        {
            if (Closed.Count == 0 || __instance.DependencyKeys == null) return;
            foreach (var key in __instance.DependencyKeys)
            {
                if (!_byKey.TryGetValue(key, out var dep) || !Closed.Remove(dep)) continue;
                Hot.Add(dep);
                if (dep._bundle != null) continue;
                var before = Profiler.GetTotalAllocatedMemoryLong();
                dep._bundle = AssetBundle.LoadFromFile(dep._path);
                _reopenCost += Profiler.GetTotalAllocatedMemoryLong() - before;
                _reopened++;
                if (dep._bundle == null) Plugin.Out($"bundle trim: could not reopen {key} for {__instance.Key}");
            }
        }

        private static bool Prepare()
        {
            if (_bundles != null) return true;
            if (!Singleton<IEasyAssets>.Instantiated || !(Singleton<IEasyAssets>.Instance is EasyAssets ea) || ea._bundles == null) return false;
            _bundles = ea._bundles;
            _needed = new HashSet<string>();
            _byKey = new Dictionary<string, EasyBundle>();
            foreach (var b in _bundles)
            {
                if (b == null) continue;
                _byKey[b.Key] = b;
                if (b.DependencyKeys != null)
                    foreach (var d in b.DependencyKeys) _needed.Add(d);
            }
            Plugin.Out($"bundle trim: {_bundles.Length} bundles known, {_needed.Count} are dependencies");
            return true;
        }
    }
}

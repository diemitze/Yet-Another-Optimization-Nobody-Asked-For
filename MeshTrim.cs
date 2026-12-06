using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using Object = UnityEngine.Object;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace YetAnotherOptimizationNobodyAskedFor
{
    // Fika.Headless destroys every map renderer after a scene loads but leaves ~700k MeshFilters behind on Streets.
    // Freeing their meshes saved nothing (mesh sizes on the null gfx device are not real RAM), but every Unity object
    // costs native bookkeeping, so the dead filters themselves go. Done in a prefix on HeadlessGame.Init, before the raid runs.
    internal static class MeshTrim
    {
        private static readonly List<MeshFilter> Rendered = new List<MeshFilter>();
        private static Func<bool> _enabled;
        private static MonoBehaviour _host;
        private static bool _initSeen;
        private static int _lateScenes;

        // these read their own filter's mesh at runtime
        private static readonly Type[] Keep =
        {
            typeof(HighLightMesh), typeof(MuzzleJet), typeof(CustomItem), typeof(AbsolutDecals.DecalProjector), typeof(EFT.Interactive.WindowBreaker),
        };

        internal static void Install(Harmony harmony, MonoBehaviour host, Func<bool> enabled)
        {
            _host = host;
            _enabled = enabled;
            var init = AccessTools.Method("Fika.Headless.Classes.GameMode.HeadlessGame:Init");
            if (init == null) { Plugin.Out("filter trim: HeadlessGame.Init not found, off"); return; }
            harmony.Patch(init, prefix: new HarmonyMethod(typeof(MeshTrim), nameof(InitPrefix)));
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        // Fika removes renderers only after the load finishes, so here they all still exist
        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!_enabled()) return;
            if (_initSeen) _lateScenes++;
            foreach (var root in scene.GetRootGameObjects())
                foreach (var f in root.GetComponentsInChildren<MeshFilter>(true))
                    if (f.sharedMesh != null && f.GetComponent<Renderer>() != null) Rendered.Add(f);
        }

        private static void InitPrefix()
        {
            _initSeen = true;
            if (!_enabled()) { Rendered.Clear(); return; }
            try { Trim(); }
            catch (Exception ex) { Plugin.Out("filter trim failed: " + ex); }
            Rendered.Clear();
        }

        private static void Trim()
        {
            var before = $"{MemInfo.Process()}, {MemInfo.Unity()}";
            var unity = Profiler.GetTotalAllocatedMemoryLong();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int cleared = 0, kept = 0;
            foreach (var f in Rendered)
            {
                if (f == null) continue;
                var m = f.sharedMesh;
                if (m == null) continue;
                if (f.GetComponent<Renderer>() != null || HasKeep(f.gameObject)) { kept++; continue; }
                Object.DestroyImmediate(f);
                cleared++;
            }
            var freed = (unity - Profiler.GetTotalAllocatedMemoryLong()) >> 20;
            Plugin.Out($"filter trim: destroyed {cleared} dead filters, kept {kept}, unity -{freed} MB in {watch.ElapsedMilliseconds} ms | before: {before}");
            _host.StartCoroutine(After());
        }

        private static bool HasKeep(GameObject go)
        {
            foreach (var t in Keep) if (go.GetComponent(t) != null) return true;
            return false;
        }

        // Init awaits the unload, so a few seconds later its effect shows
        private static IEnumerator After()
        {
            yield return new WaitForSecondsRealtime(15f);
            Plugin.Out($"filter trim: 15 s later: {MemInfo.Process()}, {MemInfo.Unity()}, late scene loads {_lateScenes}");
        }

        internal static void RaidOver()
        {
            _initSeen = false;
            _lateScenes = 0;
            Rendered.Clear();
        }
    }
}

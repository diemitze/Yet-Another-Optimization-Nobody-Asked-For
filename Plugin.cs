using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Scripting;

namespace YetAnotherOptimizationNobodyAskedFor
{
    // The game never removes a finished offline raid's world from GlobalEventDispatcher.OnFlareDelegate
    // (ClientGameWorld.RegisterPlayer only ever does +=). The destroyed world keeps its players, bots and
    // loot reachable until the process exits. This removes only handlers whose target is a destroyed Unity object.
    [BepInDependency("com.fika.headless", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInPlugin("com.20fpsguy.yetanotheroptimizationnobodyaskedfor", "Yet Another Optimization Nobody Asked For", "0.4.0")]
    public class Plugin : BaseUnityPlugin
    {
        private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly float[] PassAfter = { 15f, 90f };

        private static ManualLogSource _log;
        private ConfigEntry<bool> _enabled, _exactHeap, _census, _pace, _meshReport, _meshTrim, _bundleTrim, _depTrim;
        private ConfigEntry<int> _paceSeconds;
        // own append-only file: the headless restarts after each raid and BepInEx overwrites LogOutput.log
        internal static void Out(string m)
        {
            _log.LogInfo(m);
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "YetAnotherOptimizationNobodyAskedFor.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m + Environment.NewLine); } catch { }
        }

        private void Awake()
        {
            _log = Logger;
            _enabled = Config.Bind("General", "Enabled", true, "Release finished raids' event links after each raid.");
            _meshReport = Config.Bind("Census", "Mesh report", false, "Once per raid, 7 minutes in: who holds the mesh memory (colliders, render meshes, bodies).");
            _exactHeap = Config.Bind("Census", "Exact heap after raid", false, "After each raid, run full GCs around the cleanup and log what it freed. Short hitches in the menu.");
            _census = Config.Bind("Census", "Enabled", false, "Log where memory sits (textures, audio, meshes...) at raid start, every 4 min in raid and after the raid.");
            _pace = Config.Bind("InRaidGC", "Enabled", false, "Headless only: collect garbage in small slices during a raid (the headless keeps the GC off and the heap grows by GBs).");
            _paceSeconds = Config.Bind("InRaidGC", "Seconds between collections", 60, new ConfigDescription("Gap between two collections.", new AcceptableValueRange<int>(15, 600)));
            _meshTrim = Config.Bind("Trim", "Dead mesh filters", false, "Headless only: remove the map's mesh filters whose renderer Fika already destroyed. Takes effect from the next raid.");
            _bundleTrim = Config.Bind("Trim", "Close loaded bundles", false, "Headless only: close asset bundle files once all their assets are loaded (assets stay). Bundles other bundles depend on stay open.");
            _depTrim = Config.Bind("Trim", "Close shared bundles", false, "Headless only: also close bundles that other bundles depend on, while nothing is loading. Reopened automatically when a new bundle needs one.");
            if (IsHeadless())
            {
                var harmony = new Harmony("com.20fpsguy.yetanotheroptimizationnobodyaskedfor");
                MeshTrim.Install(harmony, this, () => _meshTrim.Value);
                BundleTrim.Install(harmony);
                StartCoroutine(BundleTrim.Run(() => _bundleTrim.Value, () => _depTrim.Value));
            }
            StartCoroutine(Run());
            StartCoroutine(Pace());
            _log.LogInfo("Yet Another Optimization Nobody Asked For 0.4.0 loaded");
        }

        // The headless runs with the GC off, so a long raid piles up garbage (10+ GB seen). One full collection
        // spread over many frames (2 ms each) keeps the heap small without a long pause.
        private IEnumerator Pace()
        {
            var gap = new WaitForSecondsRealtime(1f);
            var last = Time.realtimeSinceStartup;
            while (true)
            {
                yield return gap;
                if (!_pace.Value || !IsHeadless() || !RaidWorld() || Time.realtimeSinceStartup - last < _paceSeconds.Value) continue;
                var before = GC.GetTotalMemory(false) / 1048576;
                var watch = Stopwatch.StartNew();
                var frames = 0;
                var restore = GarbageCollector.GCMode;
                try
                {
                    bool more;
                    do
                    {
                        GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
                        more = GarbageCollector.CollectIncremental(2000000UL);
                        GarbageCollector.GCMode = restore;
                        frames++;
                        if (more) yield return null;
                    } while (more && frames < 600 && RaidWorld());
                }
                finally { GarbageCollector.GCMode = restore; }
                last = Time.realtimeSinceStartup;
                Out($"in-raid gc: managed {before} -> {GC.GetTotalMemory(false) / 1048576} MB in {frames} frame(s), {watch.ElapsedMilliseconds} ms, private {MemInfo.PrivateMb()} MB");
            }
        }

        private static bool IsHeadless() => BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("com.fika.headless");

        private static bool RaidWorld()
        {
            try { return Singleton<GameWorld>.Instantiated && !(Singleton<GameWorld>.Instance is HideoutGameWorld); }
            catch { return true; }
        }

        private IEnumerator Run()
        {
            var wait = new WaitForSecondsRealtime(5f);
            var seen = false;
            var goneAt = -1f;
            var pass = 0;
            var raids = 0;
            var lastCensus = 0f;
            var raidStart = 0f;
            var reported = false;
            while (true)
            {
                yield return wait;
                if (RaidWorld())
                {
                    if (!seen || Time.realtimeSinceStartup - lastCensus > 240f) { lastCensus = Time.realtimeSinceStartup; if (_census.Value) Census.Log(seen ? "in raid" : "raid start"); }
                    if (!seen) raidStart = Time.realtimeSinceStartup;
                    if (_meshReport.Value && !reported && Time.realtimeSinceStartup - raidStart > 420f)
                    {
                        reported = true;
                        try { MeshReport.Log(); } catch (Exception ex) { _log.LogWarning("mesh report failed: " + ex.Message); }
                    }
                    seen = true; goneAt = -1f; pass = 0; continue;
                }
                if (!seen) continue;
                if (goneAt < 0f) { goneAt = Time.realtimeSinceStartup; MeshTrim.RaidOver(); continue; }
                if (Time.realtimeSinceStartup - goneAt < PassAfter[pass]) continue;

                try
                {
                    // with exact on, full GCs around the first cleanup show what it frees directly (short menu hitch)
                    var exact = _exactHeap.Value;
                    var mode = GarbageCollector.GCMode;
                    // Disabled mode ignores GC.Collect
                    if (exact) GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
                    var held = exact && pass == 0 ? GC.GetTotalMemory(true) / 1048576 : -1;
                    var n = _enabled.Value ? CleanEvents() : -1;
                    var heap = GC.GetTotalMemory(exact) / 1048576;
                    if (exact) GarbageCollector.GCMode = mode;
                    Out($"raid {raids + 1} pass {pass + 1}: " + (n < 0 ? "cleanup off" : $"removed {n} dead handler(s)") +
                        (held >= 0 ? $", heap {held} -> {heap} MB after full GC" : $", managed heap {heap} MB{(exact ? " after full GC" : "")}") + $", {MemInfo.Process()}");
                }
                catch (Exception ex) { _log.LogWarning("clean failed: " + ex.Message); }
                if (_census.Value) Census.Log("after raid pass " + (pass + 1));

                if (++pass >= PassAfter.Length) { seen = false; pass = 0; reported = false; raids++; }
            }
        }

        private static int CleanEvents()
        {
            if (!Singleton<GlobalEventDispatcher>.Instantiated) return 0;
            var d = Singleton<GlobalEventDispatcher>.Instance;
            var n = 0;
            foreach (var f in typeof(GlobalEventDispatcher).GetFields(Inst))
            {
                if (!typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;
                if (!(f.GetValue(d) is Delegate del)) continue;
                var list = del.GetInvocationList();
                var keep = list.Where(x => !Dead(x.Target)).ToArray();
                if (keep.Length == list.Length) continue;
                n += list.Length - keep.Length;
                f.SetValue(d, keep.Length == 0 ? null : Delegate.Combine(keep));
            }
            return n;
        }

        // destroyed Unity object: only the managed shell is left
        private static bool Dead(object t) => t is UnityEngine.Object u && u == null;
    }
}

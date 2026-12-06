using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using Object = UnityEngine.Object;

namespace YetAnotherOptimizationNobodyAskedFor
{
    // Log-only memory census: where the native memory of a process actually sits. Reads sizes, changes nothing.
    internal static class Census
    {
        private static readonly Type[] Kinds =
        {
            typeof(Texture2D), typeof(Cubemap), typeof(RenderTexture), typeof(Mesh), typeof(AudioClip), typeof(TerrainData), typeof(AnimationClip),
        };

        private static Dictionary<string, int> _lastCounts;

        internal static void Log(string tag)
        {
            var sb = new StringBuilder();
            sb.Append($"census {tag}: {MemInfo.Process()}, {MemInfo.Unity()} | {MemInfo.Recorders()} | ");
            foreach (var t in Kinds)
            {
                var all = Resources.FindObjectsOfTypeAll(t);
                long bytes = 0;
                foreach (var o in all) bytes += Profiler.GetRuntimeMemorySizeLong(o);
                sb.Append($"{t.Name} {all.Length} ({bytes >> 20} MB) ");
            }
            sb.Append($"| bundles {AssetBundle.GetAllLoadedAssetBundles().Count()}");
            Plugin.Out(sb.ToString());
            Growth();
        }

        // Runtime sizes are 0 for most types in a release player, so counts are the only per-type signal left.
        // The types that grow between two censuses point at what eats the native memory.
        private static void Growth()
        {
            var counts = new Dictionary<string, int>();
            foreach (var o in Resources.FindObjectsOfTypeAll<Object>())
            {
                var n = o.GetType().Name;
                counts.TryGetValue(n, out var c);
                counts[n] = c + 1;
            }
            var total = counts.Values.Sum();
            string line;
            if (_lastCounts == null)
                line = string.Join(", ", counts.OrderByDescending(kv => kv.Value).Take(15).Select(kv => $"{kv.Key} {kv.Value}"));
            else
                line = string.Join(", ", counts
                    .Select(kv => (kv.Key, kv.Value, d: kv.Value - (_lastCounts.TryGetValue(kv.Key, out var p) ? p : 0)))
                    .Where(x => x.d != 0).OrderByDescending(x => Math.Abs(x.d)).Take(15)
                    .Select(x => $"{x.Key} {x.Value} ({(x.d > 0 ? "+" : "")}{x.d})"));
            Plugin.Out($"  objects {total}: {line}");
            _lastCounts = counts;
        }
    }

    // Once per raid: who holds the mesh memory (physics colliders, render meshes, bodies, nothing).
    internal static class MeshReport
    {
        internal static void Log()
        {
            var col = new HashSet<Mesh>();
            var drawn = new HashSet<Mesh>();
            var bare = new HashSet<Mesh>();
            var skin = new HashSet<Mesh>();
            foreach (var c in Object.FindObjectsOfType<MeshCollider>(true)) if (c.sharedMesh != null) col.Add(c.sharedMesh);
            foreach (var f in Object.FindObjectsOfType<MeshFilter>(true))
                if (f.sharedMesh != null) (f.GetComponent<Renderer>() != null ? drawn : bare).Add(f.sharedMesh);
            foreach (var s in Object.FindObjectsOfType<SkinnedMeshRenderer>(true)) if (s.sharedMesh != null) skin.Add(s.sharedMesh);

            // "filter, no renderer" is what mesh trim targets; it should be near zero with trim on
            var buckets = new[] { "collider", "filter+renderer", "filter, no renderer", "skinned", "unreferenced" };
            var count = new int[5]; var bytes = new long[5]; var readable = new int[5];
            var top = new List<(long b, string n, int v, bool r, string k)>();
            foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>())
            {
                var k = col.Contains(m) ? 0 : drawn.Contains(m) ? 1 : bare.Contains(m) ? 2 : skin.Contains(m) ? 3 : 4;
                var b = Profiler.GetRuntimeMemorySizeLong(m);
                count[k]++; bytes[k] += b; if (m.isReadable) readable[k]++;
                top.Add((b, m.name, m.vertexCount, m.isReadable, buckets[k]));
            }
            var sb = new StringBuilder("meshes: ");
            for (var i = 0; i < 5; i++) sb.Append($"{buckets[i]} {count[i]} ({bytes[i] >> 20} MB, {readable[i]} readable) | ");
            Plugin.Out(sb.ToString());
            top.Sort((a, b) => b.b.CompareTo(a.b));
            foreach (var t in top.Take(12)) Plugin.Out($"  mesh {t.n} {t.b >> 20} MB, {t.v} verts, readable {t.r}, {t.k}");
        }
    }
}

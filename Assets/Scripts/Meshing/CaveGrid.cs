using System.Collections.Generic;
using System.Diagnostics;
using Cora.Shape;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using static Unity.Mathematics.math;

namespace Cora.Meshing
{
    /// <summary>
    /// Дно й стеля печери на квадратній сітці над її сферою — рахується ОДИН раз на форму (Burst, усі ядра,
    /// разом із висотами стовпчиків) і спільна для плану (печерне село) і водоспадів у печері.
    /// Раніше кожен рахував свою сітку повільним керованим кодом: водоспади — на головному потоці (0.1–0.6 с ривку),
    /// план — у фоні (0.1–0.5 с затримки). Скан той самий, що перевірено в sim/cave_grid_scan.py:
    /// згори (0.3 м під поверхнею) донизу перший перехід «камінь → повітря» — стеля, далі «повітря → камінь» — дно
    /// (бісекція по 5 кроків); дно ближче 1 м до поверхні — не печера; склепіння нижче 2 м — стіна (NaN).
    /// </summary>
    public sealed class CaveGrid
    {
        public float[] floor = new float[0], ceil = new float[0];
        public int n;
        public float2 lo;
        public float cell;
        public bool valid;

        public void CopyFrom(CaveGrid o)
        {
            valid = o != null && o.valid;
            if (!valid) return;
            n = o.n; lo = o.lo; cell = o.cell;
            if (floor.Length != o.floor.Length) { floor = new float[o.floor.Length]; ceil = new float[o.ceil.Length]; }
            System.Array.Copy(o.floor, floor, floor.Length);
            System.Array.Copy(o.ceil, ceil, ceil.Length);
        }

        /// <summary>Дно в точці (білінійно; біля стіни — найближча клітинка); NaN — дна немає.</summary>
        public float FloorAt(float2 xz)
        {
            if (!valid) return float.NaN;
            float gx = (xz.x - lo.x) / cell, gz = (xz.y - lo.y) / cell;
            if (gx < 0f || gz < 0f || gx > n - 1.001f || gz > n - 1.001f) return float.NaN;
            int x0 = (int)gx, z0 = (int)gz;
            float fx = gx - x0, fz = gz - z0;
            int i00 = x0 + z0 * n;
            float a = floor[i00], b = floor[i00 + 1], c = floor[i00 + n], d = floor[i00 + n + 1];
            if (float.IsNaN(a) || float.IsNaN(b) || float.IsNaN(c) || float.IsNaN(d))
                return floor[(fx < 0.5f ? x0 : x0 + 1) + (fz < 0.5f ? z0 : z0 + 1) * n];
            return lerp(lerp(a, b, fx), lerp(c, d, fx), fz);
        }

        /// <summary>Стеля над точкою (найближча клітинка): +∞ — відкрито, -∞ — дна немає.</summary>
        public float CeilAt(float2 xz)
        {
            if (!valid) return float.NegativeInfinity;
            int x = (int)round((xz.x - lo.x) / cell), z = (int)round((xz.y - lo.y) / cell);
            if (x < 0 || z < 0 || x >= n || z >= n) return float.NegativeInfinity;
            int i = x + z * n;
            return float.IsNaN(floor[i]) ? float.NegativeInfinity : ceil[i];
        }

        // ---------------------------------------------------------------- збірка
        private NativeArray<float> _f, _c;
        private static readonly ProfilerMarker s_Marker = new ProfilerMarker("Cora.Mesh.CaveGrid");

        /// <summary>Запланувати скан (після нього — <see cref="Finish"/>). false — печери немає.</summary>
        public bool Schedule(in WorldShape s, out JobHandle h)
        {
            h = default;
            valid = false;
            if (s.hallStrength < 0.3f || s.caveBoundRadius < 0.1f) return false;
            float r = s.caveBoundRadius;
            float2 c0 = s.caveBoundCenter.xz;
            float2 a = max(c0 - r, new float2(-s.half + 0.5f)), b = min(c0 + r, new float2(s.half - 0.5f));
            float e = cmax(b - a);
            if (e <= 0.5f) return false;
            cell = clamp(e / 48f, 0.5f, 2.2f);
            n = clamp((int)ceil(e / cell) + 1, 8, 72);
            lo = a;
            int N = n * n;
            if (!_f.IsCreated || _f.Length != N)
            {
                if (_f.IsCreated) { _f.Dispose(); _c.Dispose(); }
                _f = new NativeArray<float>(N, Allocator.Persistent);
                _c = new NativeArray<float>(N, Allocator.Persistent);
            }
            float yBot = min(s.hallFloorY - s.caveBasinRadii.y, s.hallCenter.y - s.hallRadii.y);
            for (int k = 0; k < s.caveCapsules.Length; k++)
            {
                Capsule cp = s.caveCapsules[k];
                yBot = min(yBot, min(cp.a.y, cp.b.y) - cp.r);
            }
            h = new CaveGridJob
            {
                Shape = s, Lo = lo, Cell = cell, N = n, R2 = r * r, Center = c0, Half = s.half,
                YBot = yBot - 2f, Step = clamp(s.hallRefRadius * 0.05f, 0.4f, 1.5f),
                Floor = _f, Ceil = _c,
            }.Schedule(N, 8);
            return true;
        }

        /// <summary>Після завершення джоба — у керовані масиви (їх читають план у фоні й водоспади).</summary>
        public void Finish()
        {
            using (s_Marker.Auto())
            {
                int N = n * n;
                if (floor.Length != N) { floor = new float[N]; ceil = new float[N]; }
                _f.CopyTo(floor);
                _c.CopyTo(ceil);
                int found = 0;
                for (int i = 0; i < N; i++) if (!float.IsNaN(floor[i])) found++;
                valid = found > 4;
            }
        }

        public void Dispose()
        {
            if (_f.IsCreated) _f.Dispose();
            if (_c.IsCreated) _c.Dispose();
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    internal struct CaveGridJob : IJobParallelFor
    {
        public WorldShape Shape;
        public float2 Lo, Center;
        public float Cell, R2, YBot, Step, Half;
        public int N;
        [WriteOnly] public NativeArray<float> Floor, Ceil;

        public void Execute(int i)
        {
            int x = i % N, z = i / N;
            float2 xz = Lo + new float2(x, z) * Cell;
            Floor[i] = float.NaN; Ceil[i] = float.NaN;
            if (lengthsq(xz - Center) > R2 || abs(xz.x) > Half - 0.5f || abs(xz.y) > Half - 0.5f) return;
            float hN = Shape.HeightNoise(xz, out float ch);
            float bg = Shape.BaseGroundHeight(xz, hN, ch);
            float G = Shape.GroundFromBase(xz, bg);
            float yTop = G - 0.3f;
            float prevY = yTop;
            float prev = Shape.Density(new float3(xz.x, prevY, xz.y), hN, bg);
            float ceilY = prev >= 0f ? float.PositiveInfinity : float.NaN;
            for (float y = yTop - Step; y >= YBot; y -= Step)
            {
                float d = Shape.Density(new float3(xz.x, y, xz.y), hN, bg);
                if (prev < 0f && d >= 0f) ceilY = Bisect(xz, hN, bg, y, prevY, false);
                else if (prev >= 0f && d < 0f)
                {
                    float fl = Bisect(xz, hN, bg, y, prevY, true);
                    if (fl < G - 1f && !isnan(ceilY))
                    {
                        if (ceilY - fl >= 2f) { Floor[i] = fl; Ceil[i] = ceilY; }
                        return;
                    }
                    ceilY = float.NaN;                       // це сама поверхня (отвір) — шукаємо далі
                }
                prev = d; prevY = y;
            }
        }

        private float Bisect(float2 xz, float hN, float bg, float lo, float hi, bool solidBelow)
        {
            for (int k = 0; k < 5; k++)
            {
                float mid = 0.5f * (lo + hi);
                bool solid = Shape.Density(new float3(xz.x, mid, xz.y), hN, bg) < 0f;
                if (solid == solidBelow) lo = mid; else hi = mid;
            }
            return 0.5f * (lo + hi);
        }
    }

    /// <summary>
    /// Часи етапів перебудови: маркер профайлера (Window → Analysis → Profiler, CPU → Timeline: «Cora.*») + секундомір.
    /// Якщо <see cref="Log"/> увімкнено, DioramaMeshReactor після кожної повної збірки пише в консоль підсумок
    /// («[Cora] Перебудова …»). Записувати можна з будь-якого потоку (план — у фоні).
    /// </summary>
    public static class CoraTiming
    {
        public static bool Log;
        private static readonly object s_Lock = new object();
        private static readonly List<(string name, double ms)> s_Entries = new List<(string, double)>();
        private static readonly Dictionary<string, ProfilerMarker> s_Markers = new Dictionary<string, ProfilerMarker>();

        public struct Scope : System.IDisposable
        {
            private readonly string _name;
            private readonly long _t0;
            private ProfilerMarker.AutoScope _auto;
            public Scope(string name)
            {
                _name = name;
                ProfilerMarker m;
                lock (s_Lock)
                {
                    if (!s_Markers.TryGetValue(name, out m)) { m = new ProfilerMarker("Cora." + name); s_Markers[name] = m; }
                }
                _auto = m.Auto();
                _t0 = Stopwatch.GetTimestamp();
            }
            public void Dispose()
            {
                _auto.Dispose();
                Add(_name, (Stopwatch.GetTimestamp() - _t0) * 1000.0 / Stopwatch.Frequency);
            }
        }

        public static Scope Measure(string name) => new Scope(name);

        public static void Add(string name, double ms)
        {
            if (!Log) return;
            lock (s_Lock)
            {
                for (int i = 0; i < s_Entries.Count; i++)
                    if (s_Entries[i].name == name) { s_Entries[i] = (name, s_Entries[i].ms + ms); return; }
                if (s_Entries.Count < 96) s_Entries.Add((name, ms));
            }
        }

        /// <summary>Підсумок зібраного з останнього звіту (і очистити).</summary>
        public static string Flush()
        {
            lock (s_Lock)
            {
                if (s_Entries.Count == 0) return null;
                var sb = new System.Text.StringBuilder();
                foreach (var e in s_Entries)
                    sb.Append(e.name.EndsWith("(шт.)") ? $"\n  {e.name,-44} {e.ms,8:F0}" : $"\n  {e.name,-44} {e.ms,8:F1} мс");
                s_Entries.Clear();
                return sb.ToString();
            }
        }
    }
}

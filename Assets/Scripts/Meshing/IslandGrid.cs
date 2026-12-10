using Cora.Shape;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace Cora.Meshing
{
    /// <summary>
    /// Верхи літаючих островів на сітці над ареною (крок ~0.75 м) — рахується ОДИН раз на форму (Burst, усі ядра,
    /// паралельно з висотами стовпчиків). Раніше кожен запит «верх острова тут» рахував шум висот і колонку острова
    /// повільним керованим кодом: план сіл на островах (~8 с на арені 240), пошук водоспадів (~10 с на головному
    /// потоці), карта погоди. Клітинка: x — верх, y — (r − rw) (&lt; 0 — усередині острова), z — індекс острова (−1 — немає),
    /// w — низ. Береться найвищий острів над точкою. Біля острова (у межах 1.3 R), але поза ним — z = −(k + 2) і ті самі
    /// x, y для найближчого острова k: тоді край острова інтерполюється з сітки, а не рахується точно (раніше ~20 тис.
    /// точних запитів шуму висот на кожну перебудову — 3 с плану).
    /// </summary>
    public sealed class IslandGrid
    {
        public float4[] cells = new float4[0];
        public int n;
        public float2 lo;
        public float cell;
        public bool valid;

        private NativeArray<float4> _native;
        /// <summary>Сітка в NativeArray (для Burst-джобів головного потоку; валідна до наступного RunHeights).</summary>
        public NativeArray<float4> Native => _native;

        public void CopyFrom(IslandGrid o)
        {
            valid = o != null && o.valid;
            if (!valid) return;
            n = o.n; lo = o.lo; cell = o.cell;
            if (cells.Length != o.cells.Length) cells = new float4[o.cells.Length];
            System.Array.Copy(o.cells, cells, cells.Length);
        }

        /// <summary>
        /// Верх острова k у точці (білінійно). 1 — усі 4 кути над k (top, edge — білінійно); 0 — жоден кут не над k;
        /// −1 — змішано (край острова): тоді точно рахує той, хто питає.
        /// </summary>
        public int Sample(float2 xz, int k, out float top, out float edge)
        {
            top = 0f; edge = 1f;
            if (!valid) return -1;
            float gx = (xz.x - lo.x) / cell, gz = (xz.y - lo.y) / cell;
            if (gx < 0f || gz < 0f || gx > n - 1.001f || gz > n - 1.001f) return 0;
            int x0 = (int)gx, z0 = (int)gz;
            float fx = gx - x0, fz = gz - z0;
            int i = x0 + z0 * n;
            float4 a = cells[i], b = cells[i + 1], c = cells[i + n], d = cells[i + n + 1];
            int hits = Rel(a.z, k) + Rel(b.z, k) + Rel(c.z, k) + Rel(d.z, k);   // 4 — усі кути: острів k або околиця
            // Інший острів або порожній кут (немає даних) — точно рахує той, хто питає, якщо хоч один кут над k.
            if (hits != 4) return Over(a.z, k) || Over(b.z, k) || Over(c.z, k) || Over(d.z, k) ? -1 : 0;
            // Усі кути — острів k або його околиця: верх і край білінійно (край &gt; 0 — поза островом; рішення за тим, хто питає).
            top = lerp(lerp(a.x, b.x, fx), lerp(c.x, d.x, fx), fz);
            edge = lerp(lerp(a.y, b.y, fx), lerp(c.y, d.y, fx), fz);
            return 1;
        }

        private static bool Over(float z, int k) => z >= 0f && (int)z == k;
        private static bool Near(float z, int k) => z < -1.5f && (int)round(-z) == k + 2;
        /// <summary>Кут для острова k: над ним або в його околиці — 1, порожньо — 0, інший острів — 100.</summary>
        private static int Rel(float z, int k)
        {
            if (Over(z, k)) return 1;
            if (Near(z, k)) return 1;
            if (z == -1f) return 0;
            return 100;
        }

        /// <summary>Верх будь-якого острова над точкою (білінійно, біля краю — найближчий кут); NaN — острова немає.</summary>
        public float TopAt(float2 xz)
        {
            if (!valid) return float.NaN;
            float gx = (xz.x - lo.x) / cell, gz = (xz.y - lo.y) / cell;
            if (gx < 0f || gz < 0f || gx > n - 1.001f || gz > n - 1.001f) return float.NaN;
            int x0 = (int)gx, z0 = (int)gz;
            float fx = gx - x0, fz = gz - z0;
            int i = x0 + z0 * n;
            float4 a = cells[i], b = cells[i + 1], c = cells[i + n], d = cells[i + n + 1];
            if (a.z >= 0f && a.z == b.z && a.z == c.z && a.z == d.z)
                return lerp(lerp(a.x, b.x, fx), lerp(c.x, d.x, fx), fz);
            float4 nn = cells[(fx < 0.5f ? x0 : x0 + 1) + (fz < 0.5f ? z0 : z0 + 1) * n];
            return nn.z >= 0f ? nn.x : float.NaN;
        }

        public bool Schedule(in WorldShape s, out JobHandle h)
        {
            h = default;
            valid = false;
            bool any = false;
            for (int k = 0; k < s.islands.Length; k++) any |= s.islands[k].detach > 1e-3f;
            if (!any) return false;
            float half = s.half;
            n = clamp((int)ceil(2f * half / 0.75f) + 1, 96, 257);   // арена 240 — крок ~0.94 м (похибка верху ~1.5 см у середньому)
            cell = 2f * half / (n - 1);
            lo = new float2(-half, -half);
            int N = n * n;
            if (!_native.IsCreated || _native.Length != N)
            {
                if (_native.IsCreated) _native.Dispose();
                _native = new NativeArray<float4>(N, Allocator.Persistent);
            }
            h = new IslandGridJob { Shape = s, Lo = lo, Cell = cell, N = n, Out = _native }.Schedule(N, 64);
            return true;
        }

        public void Finish()
        {
            int N = n * n;
            if (cells.Length != N) cells = new float4[N];
            _native.CopyTo(cells);
            valid = true;
        }

        public void Dispose()
        {
            if (_native.IsCreated) _native.Dispose();
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    internal struct IslandGridJob : IJobParallelFor
    {
        public WorldShape Shape;
        public float2 Lo;
        public float Cell;
        public int N;
        [WriteOnly] public NativeArray<float4> Out;

        public void Execute(int i)
        {
            float2 xz = Lo + new float2(i % N, i / N) * Cell;
            float4 best = new float4(float.NaN, 1f, -1f, float.NaN);
            float4 near = best;
            float nearEdge = float.MaxValue;
            float hn = float.NaN;
            for (int k = 0; k < Shape.islands.Length; k++)
            {
                IslandData isl = Shape.islands[k];
                if (isl.detach <= 1e-3f || lengthsq(xz - isl.center) > (isl.radius * 1.3f) * (isl.radius * 1.3f)) continue;
                if (isnan(hn)) hn = Shape.HeightNoise(xz);
                float4 col = Shape.IslandColumn(xz, hn, k);
                if (col.w < 0.5f) continue;
                if (col.z < 0f && (best.z < 0f || col.x > best.x))
                    best = new float4(col.x, col.z, k, col.y);
                else if (col.z >= 0f && col.z < nearEdge) { nearEdge = col.z; near = new float4(col.x, col.z, -(k + 2), col.y); }
            }
            Out[i] = best.z >= 0f ? best : near;
        }
    }
}

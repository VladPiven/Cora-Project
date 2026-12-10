using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Карта місцевості для планування поселень: висоти, вода, ухил, придатна земля, відстань до води,
    /// виступ над околом (пагорби). Сітка — arena/96 (0.5…2.5 м), рядки по z: індекс = x + z·n.
    /// </summary>
    internal sealed class SiteMap
    {
        public int n;
        public float cell, half;
        public float[] h, w, slope, wdist, prom;
        /// <summary>Придатна для забудови земля: суходіл (≥ 0.4 м над водою) і не круто.</summary>
        public bool[] land;
        /// <summary>Порожнеча: отвір печери (на землі) або поза островом (на острові). Дорогам — непрохідно.</summary>
        public bool[] hole;
        /// <summary>Відстань до порожнечі, м.</summary>
        public float[] hdist;
        /// <summary>Водойма клітинки (-1 — суходіл) і площа кожної водойми, м².</summary>
        public int[] water;
        public readonly List<float> waterArea = new List<float>();
        /// <summary>Острів, поверхню якого описує карта (-1 — земля).</summary>
        public int island = -1;
        public bool anyHole;

        public void Build(SettlementPlanner c, bool alpine) => Build(c, alpine, -1);

        /// <summary>island ≥ 0 — карта верху літаючого острова (поза ним — порожнеча).</summary>
        public void Build(SettlementPlanner c, bool alpine, int islandIndex)
        {
            island = islandIndex;
            float arena = c._in.arena;
            half = arena * 0.5f;
            cell = Mathf.Clamp(arena / 96f, 0.5f, 2.5f);
            n = Mathf.Max(8, Mathf.CeilToInt(arena / cell));
            cell = arena / n;
            int N = n * n;
            if (h == null || h.Length != N)
            {
                h = new float[N]; w = new float[N]; slope = new float[N]; wdist = new float[N]; prom = new float[N];
                land = new bool[N]; hole = new bool[N]; hdist = new float[N]; water = new int[N];
            }
            ref var shape = ref c._shape;   // поле планувальника — без копії ~9 КБ
            bool cave = island < 0 && shape.hallStrength > 0f && c._in.caveClosed < 0.5f;
            anyHole = false;
            // Острів: верх рахуємо лише в межах острова (+30 %), решта карти — порожнеча. Раніше — по всій арені
            // (~9 тис. клітинок із шумом висот на кожен острів із селом).
            bool islandMap = island >= 0 && island < shape.islands.Length;
            Vector2 ic = default; float ir2 = 0f;
            if (islandMap)
            {
                var isl = shape.islands[island];
                ic = new Vector2(isl.center.x, isl.center.y);
                ir2 = isl.radius * 1.35f * (isl.radius * 1.35f);
            }
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                Vector2 p = Center(x, z);
                int i = x + z * n;
                if (islandMap && (p - ic).sqrMagnitude > ir2)
                {
                    h[i] = -1000f; w[i] = -1e6f; hole[i] = true; anyHole = true;
                    continue;
                }
                h[i] = c.H(p);          // на острові c.H уже віддає верх острова (див. SettlementPlanner._surf)
                w[i] = c.W(p);
                bool hl = false;
                if (island >= 0) hl = h[i] < -900f;
                else
                {
                    // Отвір печери: у висоті землі (GroundFromBase) його немає — перевіряємо порожнину під самою поверхнею.
                    if (cave)
                    {
                        var q = new float3(p.x, h[i] - 0.35f, p.y);
                        if (math.lengthsq(q - shape.caveBoundCenter) < shape.caveBoundRadius * shape.caveBoundRadius
                            && shape.CaveDistance(q, h[i]) < 0.15f) hl = true;
                    }
                }
                hole[i] = hl;
                anyHole |= hl;
            }
            // Ухил: центральні різниці (на краю — однобічні).
            float maxSlope = alpine ? 0.7f : 0.45f;
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                int i = x + z * n;
                int xa = Mathf.Max(x - 1, 0), xb = Mathf.Min(x + 1, n - 1);
                int za = Mathf.Max(z - 1, 0), zb = Mathf.Min(z + 1, n - 1);
                float gx = (h[xb + z * n] - h[xa + z * n]) / ((xb - xa) * cell);
                float gz = (h[x + zb * n] - h[x + za * n]) / ((zb - za) * cell);
                slope[i] = Mathf.Sqrt(gx * gx + gz * gz);
                land[i] = h[i] > w[i] + 0.4f && slope[i] < maxSlope && !hole[i];
            }
            // Земля під літаючими островами — не для забудови (дорогам можна).
            if (island < 0)
                for (int k = 0; k < shape.islands.Length; k++)
                {
                    if (shape.islands[k].detach < 0.3f) continue;
                    for (int i = 0; i < N; i++)
                        if (land[i] && c.IslandTopOver(Center(i), k, out float top) && top > h[i] + 1.5f) land[i] = false;
                }
            Chamfer(hole, hdist);
            for (int i = 0; i < N; i++) if (hdist[i] <= 1f) land[i] = false;   // біля краю провалу теж не будуємо
            WaterBodies();
            // Відстань до води (м).
            var wetMask = new bool[N];
            for (int i = 0; i < N; i++) wetMask[i] = h[i] < w[i];
            Chamfer(wetMask, wdist);
            // Виступ над околом ~8 м.
            int r = Mathf.Max(1, Mathf.RoundToInt(8f / cell));
            var mean = BoxMean(h, r);
            for (int i = 0; i < N; i++) prom[i] = h[i] - mean[i];
        }

        /// <summary>Відстань (м) до найближчої клітинки маски: два проходи, 8 сусідів.</summary>
        private void Chamfer(bool[] mask, float[] d)
        {
            const float INF = 1e9f;
            float c1 = cell, c2 = cell * 1.4142f;
            int N = n * n;
            for (int i = 0; i < N; i++) d[i] = mask[i] ? 0f : INF;
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                int i = x + z * n;
                float v = d[i];
                if (x > 0) v = Mathf.Min(v, d[i - 1] + c1);
                if (z > 0)
                {
                    v = Mathf.Min(v, d[i - n] + c1);
                    if (x > 0) v = Mathf.Min(v, d[i - n - 1] + c2);
                    if (x < n - 1) v = Mathf.Min(v, d[i - n + 1] + c2);
                }
                d[i] = v;
            }
            for (int z = n - 1; z >= 0; z--)
            for (int x = n - 1; x >= 0; x--)
            {
                int i = x + z * n;
                float v = d[i];
                if (x < n - 1) v = Mathf.Min(v, d[i + 1] + c1);
                if (z < n - 1)
                {
                    v = Mathf.Min(v, d[i + n] + c1);
                    if (x < n - 1) v = Mathf.Min(v, d[i + n + 1] + c2);
                    if (x > 0) v = Mathf.Min(v, d[i + n - 1] + c2);
                }
                d[i] = v;
            }
        }

        /// <summary>Водойми: зв'язні області води (4 сусіди) і їхні площі — довжина пірса за розміром водойми.</summary>
        private void WaterBodies()
        {
            int N = n * n;
            waterArea.Clear();
            for (int i = 0; i < N; i++) water[i] = -1;
            var stack = new Stack<int>();
            float ca = cell * cell;
            for (int i0 = 0; i0 < N; i0++)
            {
                if (water[i0] >= 0 || !(h[i0] < w[i0])) continue;
                int label = waterArea.Count;
                float area = 0f;
                water[i0] = label;
                stack.Push(i0);
                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    area += ca;
                    int cx = cur % n, cz = cur / n;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), nz = cz + (k == 2 ? 1 : k == 3 ? -1 : 0);
                        if (nx < 0 || nz < 0 || nx >= n || nz >= n) continue;
                        int nb = nx + nz * n;
                        if (water[nb] >= 0 || !(h[nb] < w[nb])) continue;
                        water[nb] = label;
                        stack.Push(nb);
                    }
                }
                waterArea.Add(area);
            }
        }

        /// <summary>Площа водойми біля точки (найближча вода в радіусі r), 0 — води немає.</summary>
        public float WaterAreaNear(Vector2 p, float r)
        {
            if (!Idx(p, out int x0, out int z0)) return 0f;
            int rr = Mathf.CeilToInt(r / cell);
            float best = 0f, bd = float.MaxValue;
            for (int z = Mathf.Max(0, z0 - rr); z <= Mathf.Min(n - 1, z0 + rr); z++)
            for (int x = Mathf.Max(0, x0 - rr); x <= Mathf.Min(n - 1, x0 + rr); x++)
            {
                int l = water[x + z * n];
                if (l < 0) continue;
                float d = (x - x0) * (x - x0) + (z - z0) * (z - z0);
                if (d < bd) { bd = d; best = waterArea[l]; }
            }
            return best;
        }

        /// <summary>Середнє по квадрату (2r+1)² через інтегральне зображення.</summary>
        public float[] BoxMean(float[] a, int r)
        {
            int s = n + 1;
            var I = new double[s * s];
            for (int z = 0; z < n; z++)
            {
                double row = 0;
                for (int x = 0; x < n; x++)
                {
                    row += a[x + z * n];
                    I[(x + 1) + (z + 1) * s] = I[(x + 1) + z * s] + row;
                }
            }
            var o = new float[n * n];
            for (int z = 0; z < n; z++)
            {
                int z0 = Mathf.Max(0, z - r), z1 = Mathf.Min(n, z + r + 1);
                for (int x = 0; x < n; x++)
                {
                    int x0 = Mathf.Max(0, x - r), x1 = Mathf.Min(n, x + r + 1);
                    double sum = I[x1 + z1 * s] - I[x1 + z0 * s] - I[x0 + z1 * s] + I[x0 + z0 * s];
                    o[x + z * n] = (float)(sum / ((z1 - z0) * (x1 - x0)));
                }
            }
            return o;
        }

        public float[] LandFraction(int r)
        {
            var a = new float[n * n];
            for (int i = 0; i < a.Length; i++) a[i] = land[i] ? 1f : 0f;
            return BoxMean(a, r);
        }

        public bool Idx(Vector2 p, out int x, out int z)
        {
            x = Mathf.FloorToInt((p.x + half) / cell);
            z = Mathf.FloorToInt((p.y + half) / cell);
            return x >= 0 && z >= 0 && x < n && z < n;
        }

        /// <summary>Індекс клітинки або -1 за межами.</summary>
        public int Index(Vector2 p) => Idx(p, out int x, out int z) ? x + z * n : -1;

        public Vector2 Center(int x, int z) => new Vector2(-half + (x + 0.5f) * cell, -half + (z + 0.5f) * cell);
        public Vector2 Center(int i) => Center(i % n, i / n);
    }
}

using Cora.Shape;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace Cora.Meshing
{
    // Прапорці вершин.
    internal static class VertexFlags
    {
        public const uint Has = 1u;
        public const uint Wall = 2u;
        public const uint Bottom = 4u;
    }

    /// <summary>
    /// 1. 2D-кеш стовпчиків: "сира" висота рельєфу, базова висота землі з кліматом і льодом,
    /// фінальна висота землі (з островами й зануренням) і частини островів, що не залежать від висоти.
    /// Усе, що залежить лише від xz, рахується один раз на стовпчик, а не на кожен вузол по Y.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct HeightJob : IJobParallelFor
    {
        public WorldShape Shape;
        public GridInfo Grid;
        public int IslandStride;   // = Shape.islands.Length
        [WriteOnly] public NativeArray<float> Heights;
        [WriteOnly] public NativeArray<float> Grounds;
        [WriteOnly] public NativeArray<float> Channels;
        [WriteOnly] public NativeArray<float> FinalGrounds;
        [WriteOnly, NativeDisableParallelForRestriction] public NativeArray<float4> IslandCols;   // nx·nz·IslandStride

        public void Execute(int i)
        {
            int x = i % Grid.nx;
            int z = i / Grid.nx;
            float2 xz = new float2(Grid.origin.x + x * Grid.cell, Grid.origin.z + z * Grid.cell);
            float h = Shape.HeightNoise(xz, out float channel);
            Heights[i] = h;
            Channels[i] = channel;
            float g = Shape.BaseGroundHeight(xz, h, channel);
            Grounds[i] = g;
            FinalGrounds[i] = Shape.GroundFromBase(xz, g);
            for (int k = 0; k < IslandStride; k++)
                IslandCols[i * IslandStride + k] = Shape.IslandColumn(xz, h, k);
        }
    }

    /// <summary>2. Значення поля в кожному вузлі сітки (xz-частини — з кешу HeightJob).</summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct DensityJob : IJobParallelFor
    {
        public WorldShape Shape;
        public GridInfo Grid;
        public int IslandStride;
        [ReadOnly] public NativeArray<float> FinalGrounds;
        [ReadOnly] public NativeArray<float4> IslandCols;
        /// <summary>Подушки під двори (острови, печера) — див. TerraformPad; PadCount = 0 — немає.</summary>
        [ReadOnly] public NativeArray<TerraformPad> Pads;
        /// <summary>Індекс подушок по стовпчиках: для стовпчика c — PadIdx[PadCols[c].x … +PadCols[c].y).</summary>
        [ReadOnly] public NativeArray<int2> PadCols;
        [ReadOnly] public NativeArray<int> PadIdx;
        public int PadCount;
        [WriteOnly] public NativeArray<float> Density;

        public void Execute(int i)
        {
            int x = i % Grid.nx;
            int t = i / Grid.nx;
            int y = t % Grid.ny;
            int z = t / Grid.ny;
            int c = x + Grid.nx * z;
            float3 p = Grid.SamplePos(x, y, z);
            float d = Shape.DensityFromColumn(p, FinalGrounds[c], IslandCols, c * IslandStride, CanSkipCave(p.y, x, z, c));
            if (PadCount > 0)
            {
                int2 r = PadCols[c];
                for (int k = r.x; k < r.x + r.y; k++) d = TerraformPad.ApplyOne(d, p, Pads[PadIdx[k]]);
            }
            Density[i] = d;
        }

        /// <summary>
        /// Печеру можна не рахувати у вузлі, якщо і він, і всі 6 його сусідів по осях гарантовано в повітрі:
        /// тоді знак не змінюється, а значення вузла не потрапляє в жодне ребро, що перетинає поверхню,
        /// тож меш виходить тим самим. Над землею печера (SMax) поле лише збільшує; зменшити його можуть
        /// тільки колони — на це запас caveMargin і перевірка верху колон (див. ShapeBuilder).
        /// </summary>
        private bool CanSkipCave(float y, int x, int z, int c)
        {
            float yd = y - Grid.cellY;                      // найнижчий із сусідів — вузол під цим
            if (yd <= Shape.caveColumnsTop) return false;   // float.MaxValue — пропуск вимкнено
            float g = FinalGrounds[c];
            if (x > 0) g = max(g, FinalGrounds[c - 1]);
            if (x < Grid.nx - 1) g = max(g, FinalGrounds[c + 1]);
            if (z > 0) g = max(g, FinalGrounds[c - Grid.nx]);
            if (z < Grid.nz - 1) g = max(g, FinalGrounds[c + Grid.nx]);
            return yd > g + Shape.caveMargin;
        }
    }

    /// <summary>
    /// 3. Surface Nets: для кожної комірки, яку перетинає поверхня, — одна вершина в середньому
    /// з точок перетину ребер. Позиція всередині комірки квантується в 3 байти, щоб економити пам'ять.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct CellVertexJob : IJobParallelFor
    {
        public GridInfo Grid;
        [ReadOnly] public NativeArray<float> Density;
        [WriteOnly] public NativeArray<uint> CellData;

        public void Execute(int c)
        {
            int cnx = Grid.nx - 1, cny = Grid.ny - 1;
            int x = c % cnx;
            int t = c / cnx;
            int y = t % cny;
            int z = t / cny;

            float4 dLo = new float4(
                Density[Grid.Index(x,     y,     z)],
                Density[Grid.Index(x + 1, y,     z)],
                Density[Grid.Index(x,     y + 1, z)],
                Density[Grid.Index(x + 1, y + 1, z)]);
            float4 dHi = new float4(
                Density[Grid.Index(x,     y,     z + 1)],
                Density[Grid.Index(x + 1, y,     z + 1)],
                Density[Grid.Index(x,     y + 1, z + 1)],
                Density[Grid.Index(x + 1, y + 1, z + 1)]);

            int mask = 0;
            for (int k = 0; k < 8; k++)
                if (Corner(dLo, dHi, k) < 0f) mask |= 1 << k;

            if (mask == 0 || mask == 255)
            {
                CellData[c] = 0u;
                return;
            }

            float3 sum = 0f;
            int count = 0;
            for (int k = 0; k < 8; k++)
            {
                for (int b = 1; b <= 4; b <<= 1)
                {
                    if ((k & b) != 0) continue;
                    int k2 = k | b;
                    bool inA = ((mask >> k) & 1) != 0;
                    bool inB = ((mask >> k2) & 1) != 0;
                    if (inA == inB) continue;

                    float da = Corner(dLo, dHi, k), db = Corner(dLo, dHi, k2);
                    float tt = da / (da - db);
                    sum += lerp(CornerPos(k), CornerPos(k2), tt);
                    count++;
                }
            }

            float3 local = saturate(sum / max(count, 1));
            uint3 q = new uint3(round(local * 255f));
            CellData[c] = VertexFlags.Has | (q.x << 8) | (q.y << 16) | (q.z << 24);
        }

        private static float Corner(float4 lo, float4 hi, int k) => k < 4 ? lo[k] : hi[k - 4];
        private static float3 CornerPos(int k) => new float3(k & 1, (k >> 1) & 1, (k >> 2) & 1);
    }

    /// <summary>
    /// 4. Послідовне ущільнення: нумерує вершини, "прилипає" їх до площин куба (чіткі ребра зрізу)
    /// і будує квади для кожного ребра сітки, яке перетинає поверхня.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct CompactJob : IJob
    {
        public GridInfo Grid;
        public bool FlipWinding;
        [ReadOnly] public NativeArray<float> Density;
        [ReadOnly] public NativeArray<uint> CellData;
        public NativeArray<int> CellIndex;

        public NativeList<float3> Vertices;
        public NativeList<uint> Flags;
        public NativeList<int> VertexCells;
        public NativeList<int> Indices;
        public NativeList<float3> Normals;
        public NativeList<Color32> Colors;
        public NativeList<float4> Masks;

        public void Execute()
        {
            Vertices.Clear();
            Flags.Clear();
            VertexCells.Clear();
            Indices.Clear();

            int cnx = Grid.nx - 1, cny = Grid.ny - 1;
            float tolXZ = Grid.cell * 0.5f;
            float tolY = Grid.cellY * 0.5f;
            float3 spacing = Grid.Spacing;

            // ---- Вершини ----
            for (int c = 0; c < CellData.Length; c++)
            {
                uint data = CellData[c];
                if ((data & VertexFlags.Has) == 0)
                {
                    CellIndex[c] = -1;
                    continue;
                }

                int x = c % cnx;
                int t = c / cnx;
                int y = t % cny;
                int z = t / cny;

                float3 local = new float3((data >> 8) & 255u, (data >> 16) & 255u, (data >> 24) & 255u) / 255f;
                float3 p = Grid.origin + (new float3(x, y, z) + local) * spacing;
                uint flags = VertexFlags.Has;

                // Прилипання до площин куба → рівні стінки та чітке ребро зрізу.
                if (abs(p.x + Grid.half) < tolXZ) { p.x = -Grid.half; flags |= VertexFlags.Wall; }
                else if (abs(p.x - Grid.half) < tolXZ) { p.x = Grid.half; flags |= VertexFlags.Wall; }
                if (abs(p.z + Grid.half) < tolXZ) { p.z = -Grid.half; flags |= VertexFlags.Wall; }
                else if (abs(p.z - Grid.half) < tolXZ) { p.z = Grid.half; flags |= VertexFlags.Wall; }
                if (abs(p.y - Grid.baseY) < tolY) { p.y = Grid.baseY; flags |= VertexFlags.Bottom; }

                CellIndex[c] = Vertices.Length;
                Vertices.Add(p);
                Flags.Add(flags);
                VertexCells.Add(c);
            }

            // ---- Квади ----
            for (int v = 0; v < VertexCells.Length; v++)
            {
                int c = VertexCells[v];
                int x = c % cnx;
                int t = c / cnx;
                int y = t % cny;
                int z = t / cny;

                bool in0 = Density[Grid.Index(x, y, z)] < 0f;

                // Ребро вздовж X.
                if (y > 0 && z > 0 && (Density[Grid.Index(x + 1, y, z)] < 0f) != in0)
                    Quad(c, Cell(x, y - 1, z, cnx, cny), Cell(x, y - 1, z - 1, cnx, cny), Cell(x, y, z - 1, cnx, cny), in0);

                // Ребро вздовж Y.
                if (x > 0 && z > 0 && (Density[Grid.Index(x, y + 1, z)] < 0f) != in0)
                    Quad(c, Cell(x - 1, y, z, cnx, cny), Cell(x - 1, y, z - 1, cnx, cny), Cell(x, y, z - 1, cnx, cny), !in0);

                // Ребро вздовж Z.
                if (x > 0 && y > 0 && (Density[Grid.Index(x, y, z + 1)] < 0f) != in0)
                    Quad(c, Cell(x - 1, y, z, cnx, cny), Cell(x - 1, y - 1, z, cnx, cny), Cell(x, y - 1, z, cnx, cny), in0);
            }

            Normals.ResizeUninitialized(Vertices.Length);
            Colors.ResizeUninitialized(Vertices.Length);
            Masks.ResizeUninitialized(Vertices.Length);
        }

        private static int Cell(int x, int y, int z, int cnx, int cny) => x + cnx * (y + cny * z);

        private void Quad(int ca, int cb, int cc, int cd, bool forward)
        {
            int a = CellIndex[ca], b = CellIndex[cb], c = CellIndex[cc], d = CellIndex[cd];
            if (a < 0 || b < 0 || c < 0 || d < 0) return;

            if (forward != FlipWinding)
            {
                Indices.Add(a); Indices.Add(b); Indices.Add(c);
                Indices.Add(a); Indices.Add(c); Indices.Add(d);
            }
            else
            {
                Indices.Add(a); Indices.Add(d); Indices.Add(c);
                Indices.Add(a); Indices.Add(c); Indices.Add(b);
            }
        }
    }

    /// <summary>
    /// 5. Для кожної вершини: гладка нормаль з градієнта поля, ambient occlusion з поля
    /// та маски для шейдера у vertex color:
    /// Color: R — AO, G — стінка зрізу, B — поверхня над закритою печерою, A — острів.
    /// UV1: x — лід, y — пісок, z — лава, w — резерв (для нових станів світу).
    /// Висоти беруться з 2D-кешу (білінійно) — повний шум тут був би надто дорогим.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct VertexAttributesJob : IJobParallelForDefer
    {
        public WorldShape Shape;
        public GridInfo Grid;
        public float AoDistance;
        [ReadOnly] public NativeArray<float> Heights;
        [ReadOnly] public NativeArray<float> Grounds;
        [ReadOnly] public NativeArray<float> Channels;
        [ReadOnly] public NativeArray<float3> Vertices;
        [ReadOnly] public NativeArray<uint> Flags;
        [WriteOnly] public NativeArray<float3> Normals;
        [WriteOnly] public NativeArray<Color32> Colors;
        [WriteOnly] public NativeArray<float4> Masks;

        /// <summary>Комірка 2D-кешу й ваги для білінійної вибірки (рахуються раз на точку для всіх кешів).</summary>
        private struct Bilinear
        {
            public int i00;
            public float fx, fz;
        }

        private Bilinear Locate(float2 xz)
        {
            float gx = clamp((xz.x - Grid.origin.x) / Grid.cell, 0f, Grid.nx - 1.001f);
            float gz = clamp((xz.y - Grid.origin.z) / Grid.cell, 0f, Grid.nz - 1.001f);
            int x0 = (int)gx, z0 = (int)gz;
            return new Bilinear { i00 = x0 + Grid.nx * z0, fx = gx - x0, fz = gz - z0 };
        }

        private float Sample(NativeArray<float> cache, in Bilinear b)
        {
            float h00 = cache[b.i00], h10 = cache[b.i00 + 1];
            float h01 = cache[b.i00 + Grid.nx], h11 = cache[b.i00 + Grid.nx + 1];
            return lerp(lerp(h00, h10, b.fx), lerp(h01, h11, b.fx), b.fz);
        }

        private float D(float3 p)
        {
            Bilinear b = Locate(p.xz);
            return Shape.Density(p, Sample(Heights, b), Sample(Grounds, b));
        }

        public void Execute(int i)
        {
            float3 p = Vertices[i];
            uint flags = Flags[i];

            float e = Grid.cell * 0.5f;
            float3 grad = new float3(
                D(p + new float3(e, 0, 0)) - D(p - new float3(e, 0, 0)),
                D(p + new float3(0, e, 0)) - D(p - new float3(0, e, 0)),
                D(p + new float3(0, 0, e)) - D(p - new float3(0, 0, e)));
            float3 n = lengthsq(grad) > 1e-12f ? normalize(grad) : new float3(0, 1, 0);
            if ((flags & VertexFlags.Bottom) != 0) n = new float3(0, -1, 0);
            Normals[i] = n;

            float occ = 0f, w = 0.5f;
            for (int k = 1; k <= 4; k++)
            {
                float h = AoDistance * k;
                float dk = D(p + n * h);
                occ += saturate((h - dk) / h) * w;
                w *= 0.55f;
            }
            float ao = saturate(1f - occ);

            float wall = (flags & VertexFlags.Wall) != 0 ? 1f : 0f;
            float overCave = Shape.OverCaveMask(p);
            Bilinear bHere = Locate(p.xz);
            float hHere = Sample(Heights, bHere);
            // Відстані до островів потрібні і масці острова, і маскам поверхні — рахуємо один раз.
            FixedList64Bytes<float> islandDists = Shape.IslandDistances(p, hHere);
            float island = Shape.IslandMask(p, Sample(Grounds, bHere), islandDists);
            Masks[i] = (flags & VertexFlags.Bottom) != 0
                ? new float4(0f, 0f, 0f, 0f)
                : Shape.SurfaceMasks(p, hHere, Sample(Channels, bHere), n.y, islandDists);

            Colors[i] = new Color32(
                (byte)(ao * 255f),
                (byte)(wall * 255f),
                (byte)(overCave * 255f),
                (byte)(island * 255f));
        }
    }
}

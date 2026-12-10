using System;
using Cora.Shape;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace Cora.Meshing
{
    /// <summary>Розміщення растра тераформу над ареною.</summary>
    public struct TerraformInfo
    {
        public float2 origin;   // xz кута арени
        public float cell;
        public int res;
        public int valid;       // 0 — растр порожній, земля не змінюється
    }

    /// <summary>
    /// «Подушка» під двір там, куди 2D-растр не дістає (верх літаючого острова, дно печери): поле густини в сліді
    /// двору і в смузі висот [y0 − fill … y0 + cut] плавно замінюється на площину y − y0.
    /// d' = d·(1 − w) + (y − y0)·w, w = m(xz)·band(y). Перевірено в sim/cave_pad.py: двір плаский (розкид 0 м),
    /// поза слідом і склепіння печери не змінюються, «полиць» і дір немає.
    /// </summary>
    public struct TerraformPad
    {
        public float4 a;   // x, z центру; cos, sin напрямку переду
        public float4 b;   // півглибина, півширина, ширина м'якого краю, y0
        public float4 c;   // fill (підсипка вниз), cut (вирізка вгору), 0, 0

        public static float Smooth(float e0, float e1, float x)
        {
            float t = saturate((x - e0) / (e1 - e0));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Застосувати одну подушку до значення поля в точці p.</summary>
        public static float ApplyOne(float d, float3 p, in TerraformPad pd)
        {
            float y0 = pd.b.w;
            float yLo = y0 - pd.c.x, yHi = y0 + pd.c.y;
            if (p.y < yLo - 0.4f || p.y > yHi + 0.4f) return d;
            float2 q = p.xz - pd.a.xy;
            float u = abs(q.x * pd.a.z + q.y * pd.a.w);
            float v = abs(-q.x * pd.a.w + q.y * pd.a.z);
            float bl = pd.b.z;
            if (u > pd.b.x + bl || v > pd.b.y + bl) return d;
            float m = (1f - Smooth(pd.b.x, pd.b.x + bl, u)) * (1f - Smooth(pd.b.y, pd.b.y + bl, v));
            float band = Smooth(yLo - 0.4f, yLo, p.y) * (1f - Smooth(yHi, yHi + 0.4f, p.y));
            float w = m * band;
            return d * (1f - w) + (p.y - y0) * w;
        }

        /// <summary>Радіус кола, що вміщує слід подушки разом з м'яким краєм (для індексу по стовпчиках).</summary>
        public float Reach => math.sqrt((b.x + b.z) * (b.x + b.z) + (b.y + b.z) * (b.y + b.z));
    }

    /// <summary>
    /// Растр змін рельєфу від плану сцени (вирівняні подвір'я, дороги, тераси, чаші оаз, замети).
    /// Комірка: x = Σ ціль·вага, y = вага вирівнювання (0..1), z = додаткова висота (замети), w — резерв.
    /// Застосовується до верхньої поверхні землі (кеш FinalGrounds) перед DensityJob, тож меш одразу
    /// будується вже зі зміненим рельєфом. Порядок збірки: План → Тераформ → Меш → Розстановка.
    /// </summary>
    public sealed class TerraformRaster : IDisposable
    {
        public NativeArray<float4> data;
        public TerraformInfo info;
        /// <summary>Подушки під двори на островах і в печері (див. <see cref="TerraformPad"/>); завжди створений масив.</summary>
        public NativeArray<TerraformPad> pads;
        public int padCount;
        public const int MaxPads = 96;
        /// <summary>Будівлі плану (для водоспадів): x, z центру, радіус сліду, y основи; висота — у obstacleH.</summary>
        public readonly System.Collections.Generic.List<float4> obstacles = new System.Collections.Generic.List<float4>();
        public readonly System.Collections.Generic.List<float> obstacleH = new System.Collections.Generic.List<float>();

        public void EnsurePads()
        {
            if (!pads.IsCreated) pads = new NativeArray<TerraformPad>(MaxPads, Allocator.Persistent);
        }

        /// <summary>Скопіювати подушки й перешкоди з іншого растра.</summary>
        public void CopyExtrasFrom(TerraformRaster src)
        {
            EnsurePads();
            padCount = 0;
            obstacles.Clear(); obstacleH.Clear();
            if (src == null) return;
            if (src.pads.IsCreated && src.padCount > 0)
            {
                padCount = min(src.padCount, MaxPads);
                NativeArray<TerraformPad>.Copy(src.pads, pads, padCount);
            }
            obstacles.AddRange(src.obstacles);
            obstacleH.AddRange(src.obstacleH);
        }
        /// <summary>Хеш вмісту: однаковий — меш перебудовувати не треба.</summary>
        public uint hash;

        public bool IsEmpty => info.valid == 0;

        public void Allocate(int res, float arena)
        {
            int n = res * res;
            if (!data.IsCreated || data.Length != n)
            {
                if (data.IsCreated) data.Dispose();
                data = new NativeArray<float4>(n, Allocator.Persistent);
            }
            info = new TerraformInfo
            {
                origin = new float2(-arena * 0.5f, -arena * 0.5f),
                cell = arena / res,
                res = res,
                valid = 0,
            };
            hash = 0u;
        }

        public void Clear()
        {
            info.valid = 0;
            hash = 0u;
            padCount = 0;
            obstacles.Clear(); obstacleH.Clear();
        }

        /// <summary>Хеш квантованого вмісту (1 см / 1 % ваги) — щоб дрібний шум float не викликав перебудову.</summary>
        public void ComputeHash()
        {
            if (info.valid == 0 || !data.IsCreated) { hash = 0u; return; }
            uint h = 2166136261u ^ (uint)info.res * 16777619u;
            for (int k = 0; k < padCount; k++)
            {
                TerraformPad pd = pads[k];
                int4 q0 = (int4)round(pd.a * 100f), q1 = (int4)round(pd.b * 100f), q2 = (int4)round(pd.c * 100f);
                h = (h ^ (uint)(q0.x * 73856093 ^ q0.y * 19349663 ^ q0.z ^ q0.w * 3)) * 16777619u;
                h = (h ^ (uint)(q1.x * 83492791 ^ q1.y * 2654435 ^ q1.z ^ q1.w * 7)) * 16777619u;
                h = (h ^ (uint)(q2.x * 5 ^ q2.y * 11)) * 16777619u;
            }
            for (int i = 0; i < data.Length; i++)
            {
                float4 d = data[i];
                if (d.y <= 1e-4f && abs(d.z) <= 1e-4f) continue;
                int3 q = new int3((int)round(d.x * 100f), (int)round(d.y * 100f), (int)round(d.z * 100f));
                h = (h ^ (uint)i) * 16777619u;
                h = (h ^ (uint)q.x) * 16777619u;
                h = (h ^ (uint)q.y) * 16777619u;
                h = (h ^ (uint)q.z) * 16777619u;
            }
            hash = h == 0u ? 1u : h;
        }

        public void Dispose()
        {
            if (data.IsCreated) data.Dispose();
            if (pads.IsCreated) pads.Dispose();
        }

        /// <summary>Земля після тераформу (білінійна вибірка; спільна для Burst і головного потоку).</summary>
        public static float Apply(in TerraformInfo info, NativeArray<float4> data, float2 xz, float ground)
        {
            if (info.valid == 0) return ground;
            float2 g = (xz - info.origin) / info.cell - 0.5f;
            if (g.x < -0.5f || g.y < -0.5f || g.x > info.res - 0.5f || g.y > info.res - 0.5f) return ground;
            g = clamp(g, 0f, info.res - 1.001f);
            int x0 = (int)g.x, z0 = (int)g.y;
            float fx = g.x - x0, fz = g.y - z0;
            int x1 = min(x0 + 1, info.res - 1), z1 = min(z0 + 1, info.res - 1);
            float4 a = data[x0 + z0 * info.res], b = data[x1 + z0 * info.res];
            float4 c = data[x0 + z1 * info.res], d = data[x1 + z1 * info.res];
            float4 s = lerp(lerp(a, b, fx), lerp(c, d, fx), fz);
            if (s.y > 1e-3f) ground = lerp(ground, s.x / s.y, saturate(s.y));
            return ground + s.z;
        }
    }

    /// <summary>
    /// Той, хто планує сцену до побудови мешу (поселення, споруди, оази, тераси, замети).
    /// Викликається з <see cref="DioramaMeshReactor"/> після розрахунку висот стовпчиків і до побудови поля:
    /// план бачить незмінений рельєф, а його зміни (тераформ) потрапляють у меш тієї ж збірки.
    /// </summary>
    public interface ITerrainPlanner
    {
        /// <param name="grounds">Базові висоти землі (nx·nz) цієї збірки — для <see cref="GroundCache.SampleBase"/>.</param>
        /// <param name="output">Сюди писати тераформ (Allocate + data + info.valid = 1) або Clear().</param>
        void PlanTerrain(in WorldShape shape, GridInfo grid, NativeArray<float> grounds, TerraformRaster output);

        /// <summary>
        /// Почати план у фоновому потоці (grounds не змінюватимуться до <see cref="TryEndPlanTerrain"/>).
        /// false — фоновий план неможливий: викликай <see cref="PlanTerrain"/>.
        /// </summary>
        bool BeginPlanTerrain(in WorldShape shape, GridInfo grid, NativeArray<float> grounds);

        /// <summary>Фоновий план готовий — записати тераформ у output і повернути true; ще рахує — false.</summary>
        bool TryEndPlanTerrain(TerraformRaster output);
    }

    /// <summary>Застосовує растр тераформу до верхньої поверхні землі (кешу стовпчиків).</summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct TerraformJob : IJobParallelFor
    {
        public GridInfo Grid;
        public TerraformInfo Info;
        [ReadOnly] public NativeArray<float4> Data;
        public NativeArray<float> FinalGrounds;

        public void Execute(int i)
        {
            int x = i % Grid.nx;
            int z = i / Grid.nx;
            float2 xz = new float2(Grid.origin.x + x * Grid.cell, Grid.origin.z + z * Grid.cell);
            FinalGrounds[i] = TerraformRaster.Apply(Info, Data, xz, FinalGrounds[i]);
        }
    }
}

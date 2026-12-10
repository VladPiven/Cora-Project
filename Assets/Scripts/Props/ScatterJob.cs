using Cora.Meshing;
using Cora.Shape;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Color32 = UnityEngine.Color32;
using Random = Unity.Mathematics.Random;
using Quat = Unity.Mathematics.quaternion;
using static Unity.Mathematics.math;

namespace Cora.Props
{
    /// <summary>Один розставлений екземпляр (і природа, і заплановане поселенням).</summary>
    public struct PropInstance
    {
        public int prop;          // індекс у PropCatalog.entries
        public float3 position;
        public quaternion rotation;
        public float scale;
        /// <summary>Множник ширини (X/Z), напр. пеньки під тонкі дерева. 0 = 1.</summary>
        public float width;
    }

    /// <summary>Правило у вигляді для Burst.</summary>
    public struct ScatterRuleData
    {
        public int prop;
        public int layer;
        public int where;
        public int surfaces;
        public int cave;
        public int human;
        public int seaWater;
        public int scalesWithNature;
        public int widthFromTrees;
        public float vigor;
        public float density;
        public float4 climate;
        public float4 humidity;
        public float2 nature;
        public float2 population;
        public float2 slopeCos;     // x = cos(max), y = cos(min)
        public float2 aboveWater;
        public float2 heightRange;
        public float shoreBoost;
        public float clusterScale;
        public float clusterCover;
        public float ruinBoost;
        public float2 scale;
        public float align;
        public float spacing;
        public float propRadius;    // горизонтальний радіус моделі (м, без масштабу)
        public float baseRadius;
        public uint hash;
    }

    /// <summary>Глобальні умови для розсіювання.</summary>
    public struct ScatterGlobals
    {
        public uint seed;
        public float climate, humidity, nature, population;
        public float procSnow, inland, caveClosed;
        public float propScale;
        public float densityMul;
        public int maxInstances;
        public float natureDensity;   // множник за Nature (крива)
        /// <summary>Максимум об'єктів вирубки (свіжі пеньки) на все поселення; -1 — без обмеження.</summary>
        public int clearingBudget;
        /// <summary>Аномалія: море висохло / замерзло (0..1).</summary>
        public float seaDry, seaFrozen;
    }

    /// <summary>Растр поселення над ареною (від SettlementPlanner).</summary>
    public struct SettlementRasterInfo
    {
        public float2 origin;   // xz кута
        public float cell;
        public int res;
        public int valid;
    }

    /// <summary>Середовище точки-кандидата.</summary>
    public struct ScatterEnv
    {
        public float3 p;
        public float3 n;
        public float slopeCos;      // n.y
        public int surface;
        public int inCave;
        public float aboveWater;    // м (+ над водою)
        public float waterY;
        public int seaWater;
        public float height01;
        public float trample, clearing, ruin, field, built;
    }

    /// <summary>Кандидат, що пройшов відбір правил (ще без перевірки зайнятості).</summary>
    public struct ScatterCand
    {
        public float3 p;
        public float3 n;
        public float waterY;
        public float s;
        public float radius;
        public float width;
        public int rule;            // індекс у Rules
        public uint seed;           // для повороту
        public uint prio;           // «жереб» кандидата: порядок зайнятості й лімітів (стабільний, не залежить від мешу)
    }

    /// <summary>
    /// Спільні дані розсіювання (лише читання) і функції середовища / придатності.
    /// Ті самі правила, що були в одному ScatterJob, — тепер їх ділять кілька джобів.
    /// </summary>
    public struct ScatterCore
    {
        [ReadOnly] public NativeArray<float3> Vertices;
        [ReadOnly] public NativeArray<float3> Normals;
        [ReadOnly] public NativeArray<float4> Masks;      // лід, пісок, лава
        [ReadOnly] public NativeArray<Color32> Colors;    // AO, стінка зрізу, над печерою, острів
        [ReadOnly] public NativeArray<int> Indices;
        [ReadOnly] public NativeArray<float> Grounds;
        public GridInfo Grid;
        public WorldShape Shape;

        [ReadOnly] public NativeArray<ScatterRuleData> Rules;
        [ReadOnly] public NativeArray<int2> LayerRanges;   // (start, count) для кожного ScatterLayer
        [ReadOnly] public NativeArray<float> LayerCaps;     // максимальна густина шару, шт/м²

        [ReadOnly] public NativeArray<float4> RasterA;     // trample, clearing, ruin, field
        [ReadOnly] public NativeArray<float2> RasterB;     // built, planY
        public SettlementRasterInfo Raster;

        public ScatterGlobals G;

        public bool BuildEnv(int t, float r0, float r1, float r2, out ScatterEnv e)
        {
            e = default;
            int ia = Indices[t], ib = Indices[t + 1], ic = Indices[t + 2];
            float3 p = Vertices[ia] * r0 + Vertices[ib] * r1 + Vertices[ic] * r2;
            float3 n = Normals[ia] * r0 + Normals[ib] * r1 + Normals[ic] * r2;
            float nl = length(n);
            if (nl < 1e-5f) return false;
            n /= nl;
            float4 m = Masks[ia] * r0 + Masks[ib] * r1 + Masks[ic] * r2;
            float overCave = (Colors[ia].b * r0 + Colors[ib].b * r1 + Colors[ic].b * r2) / 255f;
            if (G.caveClosed > 0.5f && overCave > 0.5f) return false;   // ця поверхня розчинена
            if (abs(p.x) > Grid.half - 0.05f || abs(p.z) > Grid.half - 0.05f) return false;

            e.p = p;
            e.n = n;
            e.slopeCos = n.y;

            // ---- Печера: під верхньою поверхнею землі й усередині обмежувальної сфери ----
            bool insideBound = Shape.hallStrength > 0.05f && Shape.caveBoundRadius > 0.1f &&
                               lengthsq(p - Shape.caveBoundCenter) < Shape.caveBoundRadius * Shape.caveBoundRadius;
            e.inCave = 0;
            if (insideBound)
            {
                float top = Shape.GroundFromBase(p.xz, GroundCache.SampleBase(Grid, Grounds, p.xz));
                e.inCave = p.y < top - 1.2f ? 1 : 0;
            }

            // ---- Вода ----
            float waterY;
            int sea;
            if (e.inCave != 0)
            {
                // У печері — лише її власна вода (підземне озеро або вода, що затекла ззовні).
                bool lake = Shape.caveLake > 0.01f && Shape.caveLakeLevel > -1e5f;
                waterY = lake ? Shape.caveLakeLevel : -1e6f;
                sea = lake && Shape.sea > 0.5f && abs(Shape.caveLakeLevel - Shape.waterLevel) < 1e-3f ? 1 : -1;   // грот — морська
            }
            else
            {
                waterY = Shape.hasWater > 0.5f ? Shape.waterLevel : -1e6f;
                sea = Shape.sea > 0.5f ? 1 : -1;
                // Річка в каньйоні: рівень вищий за море й вода прісна (без коралів).
                float river = Shape.RiverLevel(p.xz);
                if (river > waterY + 0.05f) { waterY = river; sea = -1; }
            }
            e.waterY = waterY;
            // Без води — «дуже високо над водою», але в межах діапазонів правил (до 1e4 м).
            e.aboveWater = min(p.y - waterY, 5000f);
            e.seaWater = sea;

            float range = max(Shape.terrainMax - Shape.terrainMin, 0.5f);
            e.height01 = saturate((p.y - Shape.terrainMin) / range);

            // ---- Тип поверхні (так само, як у шейдері рельєфу) ----
            int surface;
            if (m.z > 0.3f) surface = (int)ScatterSurface.Lava;
            else if (m.x > 0.5f) surface = (int)ScatterSurface.Ice;
            else if (m.y > 0.5f) surface = (int)ScatterSurface.Sand;
            else if (SnowAt(e.height01, n.y) > 0.5f && e.inCave == 0) surface = (int)ScatterSurface.Snow;
            else
            {
                float rockEdge = lerp(0.42f, 0.28f, smoothstep(0f, 0.8f, -G.humidity));
                surface = (1f - n.y) > rockEdge ? (int)ScatterSurface.Rock : (int)ScatterSurface.Soil;
            }
            e.surface = surface;

            // ---- Поселення ----
            if (Raster.valid != 0)
            {
                int2 c = (int2)floor((p.xz - Raster.origin) / Raster.cell);
                if (all(c >= 0) && all(c < Raster.res))
                {
                    int idx = c.x + c.y * Raster.res;
                    float2 b = RasterB[idx];
                    // Растр стосується лише поверхні на висоті плану (не дна печери під селом).
                    if (abs(p.y - b.y) < 3f)
                    {
                        float4 a = RasterA[idx];
                        e.trample = a.x; e.clearing = a.y; e.ruin = a.z; e.field = a.w; e.built = b.x;
                    }
                }
            }
            return true;
        }

        private float SnowAt(float height01, float ny)
        {
            float snowAmt = G.procSnow;
            if (snowAmt <= 0.001f) return 0f;
            float snowLine = lerp(1.05f, -0.1f, snowAmt) - 0.2f * G.inland;
            float snowH = smoothstep(snowLine - 0.05f, snowLine + 0.1f, height01);
            float snowS = smoothstep(lerp(0.95f, 0.55f, snowAmt), lerp(1f, 0.7f, snowAmt), ny);
            return snowH * snowS * smoothstep(0f, 0.15f, snowAmt);
        }

        public float Suitability(in ScatterRuleData r, in ScatterEnv e, bool ignoreHuman = false)
        {
            if ((r.surfaces & e.surface) == 0) return 0f;
            if (r.cave == (int)ScatterCave.Outside && e.inCave != 0) return 0f;
            if (r.cave == (int)ScatterCave.Inside && e.inCave == 0) return 0f;

            // Нахил: cos(кута) у межах.
            float c = r.where == (int)ScatterWhere.Ceiling ? -e.slopeCos : e.slopeCos;
            if (r.where != (int)ScatterWhere.Ceiling && (c < r.slopeCos.x || c > r.slopeCos.y + 1e-4f)) return 0f;

            if (r.where != (int)ScatterWhere.Ceiling && r.where != (int)ScatterWhere.Wall)
            {
                if (e.aboveWater < r.aboveWater.x || e.aboveWater > r.aboveWater.y) return 0f;
                if (r.seaWater != 0 && e.aboveWater < 0f && r.seaWater != e.seaWater) return 0f;
            }
            if (e.height01 < r.heightRange.x || e.height01 > r.heightRange.y) return 0f;
            // Висохле море: ні плаваючих, ні підводних об'єктів поза печерою.
            if (G.seaDry > 0.5f && e.inCave == 0 &&
                (r.where == (int)ScatterWhere.WaterSurface || r.where == (int)ScatterWhere.Underwater)) return 0f;

            float w = r.density;
            w *= Trap(G.climate, r.climate) * Trap(G.humidity, r.humidity);
            if (w <= 0f) return 0f;
            w *= smoothstep(r.nature.x - 0.1f, r.nature.x + 0.1f, G.nature) * (1f - smoothstep(r.nature.y - 0.1f, r.nature.y + 0.1f, G.nature));
            if (G.population < r.population.x || G.population > r.population.y) return 0f;
            if (r.scalesWithNature != 0) w *= G.natureDensity;
            if (w <= 0f) return 0f;

            if (r.shoreBoost > 0f && e.aboveWater > -0.3f && e.aboveWater < 2f && e.waterY > -1e5f)
                w *= 1f + r.shoreBoost * (1f - saturate(e.aboveWater / 2f));
            if (r.ruinBoost > 0f) w *= 1f + r.ruinBoost * e.ruin;

            // Люди.
            if (!ignoreHuman && e.built > 0.5f) return 0f;
            if (!ignoreHuman)
            switch (r.human)
            {
                case (int)ScatterHuman.Wild:
                    w *= (1f - e.clearing) * (1f - saturate(e.trample * 1.6f)) * (1f - e.field);
                    break;
                case (int)ScatterHuman.Cover:
                    w *= (1f - saturate(e.trample * 1.15f)) * (1f - e.field);
                    break;
                case (int)ScatterHuman.Clearing:
                    w *= saturate(e.clearing * 4f * (1f - e.clearing) + e.clearing * 0.3f) * (1f - saturate(e.trample * 2f)) * (1f - e.field);
                    break;
                default:
                    w *= 1f - saturate(e.trample * 1.5f - 0.3f);
                    break;
            }
            if (w <= 0f) return 0f;

            // Плями (гаї, квіти, грибниці).
            if (r.clusterScale > 0f)
            {
                float2 q = e.p.xz / r.clusterScale + new float2((r.hash & 1023u) * 0.37f, ((r.hash >> 10) & 1023u) * 0.53f);
                float nz = noise.snoise(q) * 0.5f + 0.5f;
                float thr = 1f - r.clusterCover;
                w *= smoothstep(thr - 0.08f, thr + 0.08f, nz) / max(r.clusterCover, 0.05f);
            }
            return w;
        }

        /// <summary>
        /// «Сила росту»: у найкращих для виду умовах — повний розмір, на межі ареалу, високо в горах
        /// і на крутому — нижчі й менші; біля води — трохи більші.
        /// </summary>
        public float Vigor(in ScatterRuleData r, in ScatterEnv e)
        {
            if (r.vigor <= 0f) return 1f;
            float fit = Trap(G.climate, r.climate) * Trap(G.humidity, r.humidity);
            float v = lerp(1f - 0.35f * r.vigor, 1f + 0.08f * r.vigor, fit);
            v *= lerp(1f, 0.72f, smoothstep(0.75f, 1f, e.height01) * r.vigor);
            v *= lerp(1f, 0.85f, saturate((1f - e.slopeCos) * 3f) * r.vigor);
            if (e.waterY > -1e5f && e.aboveWater > 0f && e.aboveWater < 3f) v *= 1f + 0.1f * r.vigor;
            return v;
        }

        /// <summary>
        /// Ширина пенька під дерева, що могли б тут рости: зважений радіус основи деревних правил
        /// відносно радіуса самого пенька (тонкі хвойні → вузькі пеньки).
        /// </summary>
        public float TrunkWidth(in ScatterRuleData stump, in ScatterEnv e)
        {
            int2 trees = LayerRanges[(int)ScatterLayer.Tree];
            float sumW = 0f, sumR = 0f;
            for (int i = 0; i < trees.y; i++)
            {
                ScatterRuleData t = Rules[trees.x + i];
                float w = Suitability(t, e, true);
                if (w <= 0f) continue;
                sumW += w;
                sumR += w * t.baseRadius;
            }
            if (sumW <= 1e-6f) return -1f;                 // дерев тут не буває — пенька теж
            if (stump.baseRadius <= 0.01f) return 0.6f;
            return clamp(sumR / sumW / stump.baseRadius, 0.25f, 0.85f);
        }

        public static float Trap(float x, float4 t)
        {
            float up = t.y > t.x ? saturate((x - t.x) / (t.y - t.x)) : (x >= t.x ? 1f : 0f);
            float down = t.w > t.z ? saturate((t.w - x) / (t.w - t.z)) : (x <= t.w ? 1f : 0f);
            return min(up, down);
        }

        public PropInstance Place(in ScatterRuleData rule, in ScatterCand c, ref Random rng)
        {
            float s = c.s;
            float yaw = rng.NextFloat(0f, 2f * PI);
            float3 pos = c.p;
            quaternion rot;
            float3 up = new float3(0f, 1f, 0f);
            float slopeCos = c.n.y;

            if (rule.where == (int)ScatterWhere.Ceiling)
            {
                // Звисає від origin вниз: вертикально, лише поворот навколо Y; трохи вгору в породу.
                rot = Quat.AxisAngle(up, yaw);
                pos.y += 0.05f * s;
            }
            else if (rule.where == (int)ScatterWhere.Wall)
            {
                rot = mul(ScatterMath.FromTo(up, c.n), Quat.AxisAngle(up, yaw));
                pos += c.n * 0.02f;
            }
            else if (rule.where == (int)ScatterWhere.WaterSurface)
            {
                rot = Quat.AxisAngle(up, yaw);
                pos.y = c.waterY + 0.02f;
            }
            else
            {
                float3 dir = normalize(lerp(up, c.n, rule.align));
                rot = mul(ScatterMath.FromTo(up, dir), Quat.AxisAngle(up, yaw));
                // Заглиблення на схилі: нижній бік основи не повинен висіти.
                float slopeTan = sqrt(max(1f - slopeCos * slopeCos, 0f)) / max(slopeCos, 0.2f);
                pos.y -= min(rule.baseRadius * s * slopeTan * (1f - rule.align), 1.5f * s);
            }
            return new PropInstance { prop = rule.prop, position = pos, rotation = rot, scale = s, width = c.width };
        }
    }

    public static class ScatterMath
    {
        public const int Chunks = 32;          // частин на шар для паралельної генерації
        public const float OccCell = 2f;

        public static quaternion FromTo(float3 a, float3 b)
        {
            float d = dot(a, b);
            if (d > 0.9999f) return Quat.identity;
            if (d < -0.9999f) return Quat.AxisAngle(new float3(1f, 0f, 0f), PI);
            float3 c = cross(a, b);
            float s = sqrt((1f + d) * 2f);
            return normalize(new Quat(c.x / s, c.y / s, c.z / s, s * 0.5f));
        }

        public static int LowerBound(NativeArray<float> cum, float value)
        {
            int lo = 0, hi = cum.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (cum[mid] < value) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        public static int Key(int2 c) => c.x * 73856093 ^ c.y * 19349663;

        /// <summary>Клітинка кандидатів землі й індексу трикутників, м: кандидати прив'язані до місця, а не до мешу.</summary>
        public const float BinCell = 2f;
        public static int BinCount(float half) => max(1, (int)ceil(2f * half / BinCell));
        public static int2 BinOf(float2 xz, float half, int nb) => clamp((int2)floor((xz + half) / BinCell), 0, nb - 1);
        /// <summary>Скільки кандидатів землі на одиницю площі в плані: запас на схили (до ~65°, ny ≥ 0.42) — далі відсів 1/ny.</summary>
        public const float SlopeOversample = 2.4f;
    }

    /// <summary>
    /// Крок 1 (один потік, швидко): трикутники мешу за типом поверхні — земля, стелі (звисає), стіни — з накопиченою площею.
    /// </summary>
    [BurstCompile]
    public struct ScatterClassifyJob : IJob
    {
        [ReadOnly] public NativeArray<float3> Vertices;
        [ReadOnly] public NativeArray<float3> Normals;
        [ReadOnly] public NativeArray<Color32> Colors;
        [ReadOnly] public NativeArray<int> Indices;
        public float MinY;
        public NativeList<float> CumGround, CumCeil, CumWall;
        public NativeList<int> TriGround, TriCeil, TriWall;
        /// <summary>Індекс трикутників землі по клітинках xz (BinCell м): BinStart[b]…BinStart[b+1] у BinTris.</summary>
        public NativeList<int> BinStart, BinTris;
        public float Half;

        public void Execute()
        {
            ClassifyAll();
            BuildBins();
        }

        private void BuildBins()
        {
            int nb = ScatterMath.BinCount(Half);
            BinStart.Clear(); BinStart.Resize(nb * nb + 1, NativeArrayOptions.ClearMemory);
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    int acc = 0;
                    for (int b = 0; b < nb * nb; b++) { int c = BinStart[b]; BinStart[b] = acc; acc += c; }
                    BinStart[nb * nb] = acc;
                    BinTris.Clear(); BinTris.Resize(acc, NativeArrayOptions.UninitializedMemory);
                }
                var fill = pass == 1 ? new NativeArray<int>(nb * nb, Allocator.Temp, NativeArrayOptions.ClearMemory) : default;
                for (int g = 0; g < TriGround.Length; g++)
                {
                    int t = TriGround[g];
                    float3 a = Vertices[Indices[t]], b = Vertices[Indices[t + 1]], c = Vertices[Indices[t + 2]];
                    float2 lo = min(min(a.xz, b.xz), c.xz), hi = max(max(a.xz, b.xz), c.xz);
                    int2 i0 = ScatterMath.BinOf(lo, Half, nb), i1 = ScatterMath.BinOf(hi, Half, nb);
                    for (int z = i0.y; z <= i1.y; z++)
                    for (int x = i0.x; x <= i1.x; x++)
                    {
                        int bi = x + z * nb;
                        if (pass == 0) BinStart[bi] = BinStart[bi] + 1;
                        else { BinTris[BinStart[bi] + fill[bi]] = t; fill[bi] = fill[bi] + 1; }
                    }
                }
                if (fill.IsCreated) fill.Dispose();
            }
        }

        private void ClassifyAll()
        {
            CumGround.Clear(); CumCeil.Clear(); CumWall.Clear();
            TriGround.Clear(); TriCeil.Clear(); TriWall.Clear();
            float gAcc = 0f, cAcc = 0f, wAcc = 0f;
            for (int t = 0; t + 2 < Indices.Length; t += 3)
            {
                int ia = Indices[t], ib = Indices[t + 1], ic = Indices[t + 2];
                float3 a = Vertices[ia], b = Vertices[ib], c = Vertices[ic];
                if (a.y < MinY && b.y < MinY && c.y < MinY) continue;
                // Стінки зрізу діорами (G = 1) — не для природи.
                int wall = Colors[ia].g + Colors[ib].g + Colors[ic].g;
                if (wall > 3 * 128) continue;
                float area = 0.5f * length(cross(b - a, c - a));
                if (area < 1e-5f) continue;
                float3 n = Normals[ia] + Normals[ib] + Normals[ic];
                float len = length(n);
                if (len < 1e-5f) continue;
                n /= len;
                if (n.y > 0.42f) { gAcc += area; CumGround.Add(gAcc); TriGround.Add(t); }
                else if (n.y < -0.5f) { cAcc += area; CumCeil.Add(cAcc); TriCeil.Add(t); }
                else { wAcc += area; CumWall.Add(wAcc); TriWall.Add(t); }
            }
        }
    }

    /// <summary>
    /// Крок 2 (усі ядра): кандидати. Кожен шар ділиться на <see cref="ScatterMath.Chunks"/> частин із власним
    /// генератором; у частині — те саме, що раніше: трикутник за площею → середовище → вага правил → вибір правила,
    /// розмір, ширина пенька. Зайнятість тут не перевіряється (це крок 3), тож частини не залежать одна від одної.
    /// </summary>
    [BurstCompile]
    public struct ScatterGenJob : IJobParallelFor
    {
        public ScatterCore C;
        [ReadOnly] public NativeArray<float> CumGround, CumCeil, CumWall;
        [ReadOnly] public NativeArray<int> TriGround, TriCeil, TriWall;
        [ReadOnly] public NativeArray<int> BinStart, BinTris;
        public NativeStream.Writer Writer;

        public void Execute(int index)
        {
            Writer.BeginForEachIndex(index);
            int layer = index / ScatterMath.Chunks, chunk = index % ScatterMath.Chunks;
            if (layer < C.LayerRanges.Length) Generate(layer, chunk);
            Writer.EndForEachIndex();
        }

        private void Generate(int layer, int chunk)
        {
            int2 range = C.LayerRanges[layer];
            if (range.y <= 0) return;
            int where = C.Rules[range.x].where;
            bool ceil = where == (int)ScatterWhere.Ceiling;
            bool wallLayer = where == (int)ScatterWhere.Wall;
            NativeArray<float> cum = ceil ? CumCeil : wallLayer ? CumWall : CumGround;
            NativeArray<int> tris = ceil ? TriCeil : wallLayer ? TriWall : TriGround;
            if (cum.Length == 0) return;

            float totalArea = cum[cum.Length - 1];
            bool natureLayer = false;
            for (int i = 0; i < range.y; i++) natureLayer |= C.Rules[range.x + i].scalesWithNature != 0;
            float natureMul = natureLayer ? C.G.natureDensity : 1f;
            float scale2 = max(C.G.propScale * C.G.propScale, 0.05f);
            float cap = C.LayerCaps[layer] * C.G.densityMul * max(natureMul, 1f) / scale2;
            if (cap <= 0f) return;

            uint layerSeed = hash(new uint2(C.G.seed * 7919u + 17u, (uint)layer * 104729u + 3u));
            if (!ceil && !wallLayer && BinStart.Length > 1) { GenerateGround(layer, chunk, range, cap, scale2, layerSeed); return; }

            int count = (int)min(totalArea * cap, 400000f);
            int per = (count + ScatterMath.Chunks - 1) / ScatterMath.Chunks;
            int k0 = chunk * per, k1 = min(count, k0 + per);
            if (k1 <= k0) return;
            // Стелі й стіни (печера): трикутник за площею — як раніше (від Pop вони не залежать).
            for (int k = k0; k < k1; k++)
            {
                uint h0 = hash(new uint2(layerSeed, (uint)k * 2654435761u + 0x68E31DA4u)) | 1u;
                var rng = new Random(h0);
                float pick = rng.NextFloat(0f, totalArea);
                int ti = ScatterMath.LowerBound(cum, pick);
                int t = tris[ti];
                float r1 = rng.NextFloat(), r2 = rng.NextFloat();
                if (r1 + r2 > 1f) { r1 = 1f - r1; r2 = 1f - r2; }
                float r0 = 1f - r1 - r2;
                if (!C.BuildEnv(t, r0, r1, r2, out ScatterEnv e)) continue;
                Emit(range, cap, scale2, ref rng, e, hash(new uint2(h0, 0x5BD1E995u)));
            }
        }

        /// <summary>
        /// Земля: кандидати прив'язані до клітинок xz (свій сід у кожної), трикутник — під точкою (індекс по клітинках).
        /// Двір чи дорога змінюють меш лише локально — і природа змінюється лише там (sim/nature_stable.py: 95–99 % на місці
        /// замість 3–24 % при виборі трикутника за накопиченою площею). Кілька поверхонь над точкою (земля, верх острова,
        /// дно печери) — кожна свій кандидат (порядок — згори). Густина на схилах — як за площею: запас + відсів 1/ny.
        /// </summary>
        private void GenerateGround(int layer, int chunk, int2 range, float cap, float scale2, uint layerSeed)
        {
            float half = C.Grid.half;
            int nb = ScatterMath.BinCount(half);
            int rowsPer = (nb + ScatterMath.Chunks - 1) / ScatterMath.Chunks;
            int z0 = chunk * rowsPer, z1 = min(nb, z0 + rowsPer);
            float cs = ScatterMath.BinCell;
            float lambda = cap * cs * cs * ScatterMath.SlopeOversample;
            FixedList128Bytes<int> hitT = default;
            FixedList128Bytes<float> hitY = default;
            FixedList128Bytes<float3> hitW = default;
            for (int z = z0; z < z1; z++)
            for (int x = 0; x < nb; x++)
            {
                uint cellSeed = hash(new uint3(layerSeed, (uint)x * 73856093u, (uint)z * 19349663u)) | 1u;
                var cr = new Random(cellSeed);
                int K = (int)lambda;
                if (cr.NextFloat() < lambda - K) K++;
                int b0 = BinStart[x + z * nb], b1 = BinStart[x + z * nb + 1];
                if (b1 <= b0) continue;
                for (int k = 0; k < K; k++)
                {
                    float2 xz = new float2(-half + (x + cr.NextFloat()) * cs, -half + (z + cr.NextFloat()) * cs);
                    // Усі трикутники землі під точкою (у порядку згори вниз).
                    hitT.Clear(); hitY.Clear(); hitW.Clear();
                    for (int bi = b0; bi < b1 && hitT.Length < 8; bi++)
                    {
                        int t = BinTris[bi];
                        float3 a = C.Vertices[C.Indices[t]], b = C.Vertices[C.Indices[t + 1]], c = C.Vertices[C.Indices[t + 2]];
                        if (!Bary(xz, a.xz, b.xz, c.xz, out float3 w)) continue;
                        float y = a.y * w.x + b.y * w.y + c.y * w.z;
                        // Вставка за висотою (згори вниз): додати в кінець і зсунути.
                        hitT.Add(t); hitY.Add(y); hitW.Add(w);
                        for (int at = hitT.Length - 1; at > 0 && hitY[at - 1] < hitY[at]; at--)
                        {
                            (hitT[at], hitT[at - 1]) = (hitT[at - 1], hitT[at]);
                            (hitY[at], hitY[at - 1]) = (hitY[at - 1], hitY[at]);
                            (hitW[at], hitW[at - 1]) = (hitW[at - 1], hitW[at]);
                        }
                    }
                    for (int o = 0; o < hitT.Length; o++)
                    {
                        // Два трикутники з одним ребром дають ту саму точку — лишаємо одну.
                        if (o > 0 && abs(hitY[o] - hitY[o - 1]) < 0.05f) continue;
                        uint h0 = hash(new uint3(cellSeed, (uint)k * 2654435761u + 0x68E31DA4u, (uint)o * 0x9E3779B9u + 7u)) | 1u;
                        var rng = new Random(h0);
                        int t = hitT[o];
                        float3 a = C.Vertices[C.Indices[t]], b = C.Vertices[C.Indices[t + 1]], c = C.Vertices[C.Indices[t + 2]];
                        float3 fn = cross(b - a, c - a);
                        float ny = abs(fn.y) / max(length(fn), 1e-6f);
                        if (rng.NextFloat() * ScatterMath.SlopeOversample * max(ny, 0.05f) > 1f) continue;   // густина — на площу схилу
                        float3 w = hitW[o];
                        if (!C.BuildEnv(t, w.x, w.y, w.z, out ScatterEnv e)) continue;
                        Emit(range, cap, scale2, ref rng, e, hash(new uint2(h0, 0x5BD1E995u)));
                    }
                }
            }
        }

        private static bool Bary(float2 p, float2 a, float2 b, float2 c, out float3 w)
        {
            float2 v0 = b - a, v1 = c - a, v2 = p - a;
            float den = v0.x * v1.y - v1.x * v0.y;
            w = default;
            if (abs(den) < 1e-9f) return false;
            float v = (v2.x * v1.y - v1.x * v2.y) / den;
            float u = (v0.x * v2.y - v2.x * v0.y) / den;
            if (v < -1e-4f || u < -1e-4f || u + v > 1f + 1e-4f) return false;
            w = new float3(1f - u - v, v, u);
            return true;
        }

        /// <summary>Середовище → вага правил → вибір правила, розмір, ширина пенька — і в потік кандидатів.</summary>
        private void Emit(int2 range, float cap, float scale2, ref Random rng, in ScatterEnv e, uint prio)
        {
            float total = 0f;
            FixedList512Bytes<float> weights = default;
            for (int i = 0; i < range.y && i < 120; i++)
            {
                float w = C.Suitability(C.Rules[range.x + i], e) / scale2;
                weights.Add(w);
                total += w;
            }
            if (total <= 0f) return;
            if (rng.NextFloat() * cap > total) return;
            float sel = rng.NextFloat() * total;
            int chosen = 0;
            for (int i = 0; i < weights.Length; i++)
            {
                sel -= weights[i];
                if (sel <= 0f) { chosen = i; break; }
                chosen = i;
            }
            ScatterRuleData rule = C.Rules[range.x + chosen];
            float width = 1f;
            if (rule.widthFromTrees != 0)
            {
                width = C.TrunkWidth(rule, e);
                if (width <= 0f) return;
            }
            float s = lerp(rule.scale.x, rule.scale.y, rng.NextFloat()) * C.G.propScale * C.Vigor(rule, e);
            Writer.Write(new ScatterCand
            {
                p = e.p, n = e.n, waterY = e.waterY, s = s,
                radius = rule.propRadius * s * rule.spacing * width,
                width = width,
                rule = range.x + chosen,
                seed = rng.NextUInt() | 1u,
                prio = prio,
            });
        }
    }

    /// <summary>
    /// Крок 3 (один потік, швидко): зайнятість. Шари по черзі (великі → дрібні: дрібні оминають великі),
    /// у шарі — частини по порядку, тож результат той самий за тих самих умов. Ліміти екземплярів і пеньків — тут.
    /// </summary>
    [BurstCompile]
    public struct ScatterResolveJob : IJob
    {
        public ScatterCore C;
        public NativeStream.Reader Reader;
        public NativeParallelMultiHashMap<int, float3> Occupied;
        public NativeList<PropInstance> Output;

        public void Execute()
        {
            Occupied.Clear();
            float maxRadius = 0f;
            int clearingCount = 0;
            // Шар читається цілком і сортується за «жеребом» кандидата: хто кого витісняє і хто випадає за ліміт —
            // вирішує стабільний жереб, а не порядок трикутників у меші. Тож локальна зміна мешу (двір, дорога)
            // не перетасовує природу по всій арені.
            var layerCands = new NativeList<ScatterCand>(4096, Allocator.Temp);
            for (int layer = 0; layer < C.LayerRanges.Length; layer++)
            {
                bool isCover = layer == (int)ScatterLayer.Cover;
                layerCands.Clear();
                for (int chunk = 0; chunk < ScatterMath.Chunks; chunk++)
                {
                    int n = Reader.BeginForEachIndex(layer * ScatterMath.Chunks + chunk);
                    for (int i = 0; i < n; i++) layerCands.Add(Reader.Read<ScatterCand>());
                    Reader.EndForEachIndex();
                }
                layerCands.Sort(new PrioOrder());
                {
                    for (int i = 0; i < layerCands.Length; i++)
                    {
                        ScatterCand c = layerCands[i];
                        if (Output.Length >= C.G.maxInstances) break;
                        ScatterRuleData rule = C.Rules[c.rule];
                        bool clearingRule = rule.human == (int)ScatterHuman.Clearing;
                        if (clearingRule && C.G.clearingBudget >= 0 && clearingCount >= C.G.clearingBudget) continue;
                        if (rule.spacing > 0f && IsOccupied(c.p.xz, c.radius, maxRadius)) continue;
                        if (!isCover && rule.spacing > 0f && c.radius > 0f)
                        {
                            maxRadius = max(maxRadius, c.radius);
                            Occupied.Add(ScatterMath.Key((int2)floor(c.p.xz / ScatterMath.OccCell)), new float3(c.p.xz, c.radius));
                        }
                        var rng = new Random(c.seed);
                        Output.Add(C.Place(rule, c, ref rng));
                        if (clearingRule) clearingCount++;
                    }
                }
            }
            layerCands.Dispose();
        }

        private struct PrioOrder : System.Collections.Generic.IComparer<ScatterCand>
        {
            public int Compare(ScatterCand x, ScatterCand y) => x.prio.CompareTo(y.prio);
        }

        private bool IsOccupied(float2 xz, float radius, float maxRadius)
        {
            if (radius <= 0f) return false;
            float reach = radius + maxRadius;
            int2 lo = (int2)floor((xz - reach) / ScatterMath.OccCell);
            int2 hi = (int2)floor((xz + reach) / ScatterMath.OccCell);
            for (int y = lo.y; y <= hi.y; y++)
            for (int x = lo.x; x <= hi.x; x++)
            {
                if (Occupied.TryGetFirstValue(ScatterMath.Key(new int2(x, y)), out float3 o, out var it))
                {
                    do
                    {
                        float rr = radius + o.z;
                        if (lengthsq(o.xy - xz) < rr * rr) return true;
                    } while (Occupied.TryGetNextValue(out o, ref it));
                }
            }
            return false;
        }
    }
}

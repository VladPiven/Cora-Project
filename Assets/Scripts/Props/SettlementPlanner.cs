using System;
using System.Collections.Generic;
using Cora.Meshing;
using Cora.Shape;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Cora.Props
{
    public enum SettlementStyle { European, North, Alpine, Arctic, Desert, Tropic }

    /// <summary>Розставлений об'єкт поселення (будівля або дрібний предмет — окремий GameObject).</summary>
    public struct PlacedObject
    {
        public string id;
        public Vector3 position;
        /// <summary>Куди дивиться перед моделі (градуси навколо Y, 0 = +Z).</summary>
        public float yaw;
        public float scale;
        /// <summary>Множник масштабу по висоті (0 або 1 — як по горизонталі). Збільшений кам'яний міст — трохи вищий.</summary>
        public float scaleY;
        /// <summary>Нахил: нормаль площини, на якій стоїть модель (нуль = вертикально). Модуль входу в печеру лягає на підлогу.</summary>
        public Vector3 up;
    }

    /// <summary>Рослина / покрив, що його ставить поселення (сади, грядки, поля, дрова) — малюється інстансингом.</summary>
    public struct PlannedNature
    {
        public string id;
        public Vector3 position;
        public float yaw;
        public float scale;
        /// <summary>Висоту задано явно (на воді, на терасі) — не перераховувати після тераформу.</summary>
        public bool keepY;
    }

    /// <summary>Процедурна заглушка (моделі ще немає): мотузяний міст, ліфт, вода оази й терас.</summary>
    public enum StubKind { RopeBridge, LiftCable, LiftCabin, LiftBottom, WaterSheet, Pond, StonePier }

    public struct PlacedStub
    {
        public StubKind kind;
        /// <summary>RopeBridge/LiftCable/LiftCabin — кінці; WaterSheet/Pond/LiftBottom — центр у a.</summary>
        public Vector3 a, b;
        /// <summary>RopeBridge — ширина настилу; WaterSheet — довжина (уздовж yaw); Pond — радіус.</summary>
        public float size;
        /// <summary>RopeBridge — провисання; WaterSheet — ширина.</summary>
        public float param;
        public float yaw;
        public int seed;
        /// <summary>Поселення живе (кабіна ліфта їздить).</summary>
        public bool lit;
    }

    /// <summary>Результат планування поселення: об'єкти + растр (витоптаність, вирубка, руїни, поля).</summary>
    public sealed class SettlementPlan
    {
        public SettlementStyle style;
        public bool ruins;
        public bool active;
        public Vector2 center;
        public readonly List<PlacedObject> objects = new List<PlacedObject>();
        public readonly List<PlannedNature> nature = new List<PlannedNature>();
        public readonly List<PlacedStub> stubs = new List<PlacedStub>();
        /// <summary>Назви фіч плану (для діагностики): «pier», «bridge_stone», «oasis»…</summary>
        public readonly List<string> features = new List<string>();
        /// <summary>Розмітка для налагоджувального оверлею: відрізки (споруди, дороги).</summary>
        public readonly List<(Vector3 a, Vector3 b, Color c)> debugLines = new List<(Vector3, Vector3, Color)>();
        /// <summary>Села: xz майдану + радіус (x, y, z).</summary>
        public readonly List<Vector3> villages = new List<Vector3>();
        /// <summary>Нотатки планувальника (діагностика: чого не вдалося поставити й чому).</summary>
        public readonly List<string> notes = new List<string>();

        /// <summary>Є хоч щось у растрі (поселення або природні фічі) — шейдер і розсіювання його читають.</summary>
        public bool hasRaster;
        /// <summary>Є зміни рельєфу.</summary>
        public bool hasTerraform;

        // ---- Растр над ареною ----
        public int res;
        public float cell;
        public Vector2 origin;
        public float[] trample, clearing, ruin, field, fieldDir, built, planY;
        /// <summary>Тераформ: Σ ціль·вага, Σ вага, максимальна вага; додаткова висота (замети).</summary>
        public float[] flatSum, flatWsum, flatW, add;
        /// <summary>Клас дороги (0.25 стежка, 0.6 дорога, 1 бруківка), соковита трава біля води оази, замет (0..1), тип замету (0 пісок, 1 сніг).</summary>
        public float[] road, lush, drift, driftSnow;
        /// <summary>Культура поля для шейдера: 0.25 рілля, 0.5 сходи, 0.75 стигле збіжжя, 1 сінокіс (0 — не поле).</summary>
        public float[] crop;

        // ---- Печерне село: власний растр тієї ж сітки (дно печери під тими самими xz, що й поверхня) ----
        public float[] caveTrample, caveRoad, caveBuilt, caveY, caveClearing, caveRuin;
        /// <summary>У печері є село / руїни (свій растр стежок для шейдера).</summary>
        public bool hasCave;
        /// <summary>Подушки під двори на островах і в печері (тераформ поля, а не 2D-растру).</summary>
        public readonly List<TerraformPad> pads = new List<TerraformPad>();
        /// <summary>Будівлі: x, z центру, радіус сліду, y основи (w) — і висоти (для водоспадів).</summary>
        public readonly List<Vector4> obstacles = new List<Vector4>();
        public readonly List<float> obstacleH = new List<float>();

        /// <summary>Поміняти місцями растри поверхні й печери: малювання стежок і слідів піде в печерний растр.</summary>
        public void SwapCave()
        {
            (trample, caveTrample) = (caveTrample, trample);
            (road, caveRoad) = (caveRoad, road);
            (built, caveBuilt) = (caveBuilt, built);
            (planY, caveY) = (caveY, planY);
            (clearing, caveClearing) = (caveClearing, clearing);
            (ruin, caveRuin) = (caveRuin, ruin);
        }

        public void Allocate(int r, float arena)
        {
            res = r;
            cell = arena / r;
            origin = new Vector2(-arena * 0.5f, -arena * 0.5f);
            int n = r * r;
            if (trample == null || trample.Length != n)
            {
                trample = new float[n]; clearing = new float[n]; ruin = new float[n]; field = new float[n];
                fieldDir = new float[n]; built = new float[n]; planY = new float[n];
                flatSum = new float[n]; flatWsum = new float[n]; flatW = new float[n]; add = new float[n];
                road = new float[n]; lush = new float[n]; drift = new float[n]; driftSnow = new float[n];
                crop = new float[n];
                caveTrample = new float[n]; caveRoad = new float[n]; caveBuilt = new float[n]; caveY = new float[n];
                caveClearing = new float[n]; caveRuin = new float[n];
            }
            else
            {
                foreach (var a in new[] { trample, clearing, ruin, field, fieldDir, built, flatSum, flatWsum, flatW, add, road, lush, drift, driftSnow, crop,
                                          caveTrample, caveRoad, caveBuilt, caveClearing, caveRuin })
                    Array.Clear(a, 0, n);
            }
            for (int i = 0; i < n; i++) { planY[i] = float.NaN; caveY[i] = float.NaN; }
            hasCave = false;
            pads.Clear();
            obstacles.Clear();
            obstacleH.Clear();
            objects.Clear();
            nature.Clear();
            stubs.Clear();
            features.Clear();
            debugLines.Clear();
            villages.Clear();
            notes.Clear();
            active = false;
            ruins = false;
            hasRaster = false;
            hasTerraform = false;
        }

        /// <summary>Записати тераформ плану в растр для мешу (той самий растр і та сама сітка).</summary>
        public void WriteTerraform(TerraformRaster r, float arena)
        {
            r.Clear();
            if (trample == null || (!hasTerraform && pads.Count == 0 && obstacles.Count == 0)) return;
            r.Allocate(res, arena);
            var data = r.data;
            for (int i = 0; i < res * res; i++)
            {
                float w = hasTerraform ? Mathf.Clamp01(flatW[i]) : 0f;
                float t = flatWsum[i] > 1e-5f ? flatSum[i] / flatWsum[i] : 0f;
                data[i] = new float4(t * w, w, hasTerraform ? add[i] : 0f, 0f);
            }
            r.info.valid = 1;
            r.EnsurePads();
            r.padCount = Mathf.Min(pads.Count, TerraformRaster.MaxPads);
            for (int k = 0; k < r.padCount; k++) r.pads[k] = pads[k];
            for (int k = 0; k < obstacles.Count; k++)
            {
                Vector4 o = obstacles[k];
                r.obstacles.Add(new float4(o.x, o.y, o.z, o.w));
                r.obstacleH.Add(obstacleH[k]);
            }
        }
    }

    /// <summary>Вхідні дані для планувальника (форма й висоти стовпчиків збірки, до тераформу).</summary>
    public struct SettlementInput
    {
        public int seed;
        public float arena;
        public float climate, humidity, terrain, population, nature, procSnow;
        public float procAeolian;
        public float caveClosed;
        /// <summary>Вісь Verticality (−1..1): печерне село з −0.4.</summary>
        public float verticality;
        public float propScale;
        public float groundSink;
        /// <summary>Аномалія (−1..1) і справжній клімат форми (без аномалії).</summary>
        public float anomaly, trueClimate, trueHumidity;
        /// <summary>Море висохло / замерзло (0..1).</summary>
        public float seaDry, seaFrozen;
        /// <summary>Чорні вулканічні пляжі (0..1, за сідом).</summary>
        public float blackSand;
        /// <summary>Калюжі, ставки оаз і рисові чеки висохли (0..1).</summary>
        public float pondDry;
    }

    /// <summary>
    /// Планує поселення за профілями розстановки (аркуш «Розстановка»):
    /// пустеля — щільне ядро навколо колодязя; помірний — вуличне село; північ і гори — хутори;
    /// арктика — чуми дугою або іглу купкою; тропіки — ряд уздовж води. Population задає розмір,
    /// Population &lt; 0 — те саме планування, але з руїнами й заростанням.
    /// Працює на знімку форми (без Burst, ~мілісекунди).
    /// </summary>
    public sealed partial class SettlementPlanner
    {
        // Поля відкриті шарам плану (IPlanLayer): форма читається напряму, без копіювання struct.
        internal WorldShape _shape;
        internal GridInfo _grid;
        internal NativeArray<float> _grounds;
        internal SettlementInput _in;
        internal PropCatalog _catalog;
        internal SettlementPlan _plan;
        private System.Random _rng;
        internal float _half, _k, _waterY;
        internal bool _hasSea;
        private List<Vector3> _occupied = new List<Vector3>();   // xz + радіус (у z)
        private readonly List<Vector2> _waterSamples = new List<Vector2>();
        /// <summary>Ставки оаз: xz центру, радіус води (z), рівень (w).</summary>
        internal readonly List<Vector4> _ponds = new List<Vector4>();
        private readonly List<IPlanLayer> _layers = new List<IPlanLayer>();

        /// <summary>Радіус забудови поселення від центру, м (0 — поселення немає).</summary>
        internal float Extent { get; private set; }
        /// <summary>Скільки кам'яних мостів уже збудовано в цьому плані.</summary>
        internal int _stoneBridges;
        internal float Population => _in.population;
        /// <summary>
        /// |Pop| для рішень плану. Під час розкладки сіл — рівень поточної стадії росту (каркас — 1): у межах стадії
        /// від Pop залежить лише кількість хат, тож усе інше (майдан, вулиці, ключові об'єкти) стоїть на місці.
        /// </summary>
        internal float Abs => _absOverride >= 0f ? _absOverride : Mathf.Abs(_in.population);
        private float _absOverride = -1f;
        /// <summary>|Pop| для вибору типу мосту: рівень стадії, до якої виросте поселення (міст «доростає» з селом).</summary>
        internal float BridgeAbs => _absOverride >= 0f ? StageA[_stage] : Mathf.Abs(_in.population);

        // ---- Стадії росту поселення: хутір → село → велике село → містечко (пороги HouseCount).
        private static readonly float[] StageA = { 0.2f, 0.4f, 0.7f, 0.9f };
        private static int StageOf(float a) => a >= 0.9f ? 3 : a >= 0.7f ? 2 : a >= 0.4f ? 1 : 0;
        private static float StageTop(int k) => k < 3 ? StageA[k + 1] - 1e-3f : 1f;
        /// <summary>Стадія, з якої з'являється ключовий об'єкт із порогом amin (найбільша стадія з порогом ≤ amin).</summary>
        private static int KeyStage(float amin)
        {
            int k = 0;
            for (int i = 0; i < 4; i++) if (StageA[i] <= amin + 1e-4f) k = i;
            return k;
        }
        private static readonly int[] StageExits = { 1, 2, 2, 3 };

        /// <summary>Поточна стадія плану (за |Pop|) і цілі кількості хат на кожну пройдену стадію.</summary>
        private int _stage;
        private readonly int[] _stageT = new int[4];
        private int _tmax;
        private float _sizeF = 1f;
        private int _capHouses = 1;
        private int TargetAt(float a) => Mathf.Max(1, Mathf.Min(Mathf.RoundToInt(HouseCount(a) * _sizeF), Mathf.Max(_capHouses, 1)));

        /// <summary>
        /// Запис про хату/ключовий об'єкт: рання модель (до доростання) і стадія доростання; вид — для руїн.
        /// Двір і ділянка теж відкладені сюди: їх малюємо після всіх хат (з остаточною моделлю).
        /// </summary>
        private struct GrowRec
        {
            public int obj;
            public string early;
            public int up;
            public byte kind;       // 0 хата, 1 на палях, 2 комора, 3 ключовий об'єкт, 4 чум/іглу
            public Vector2 pos, front;
            public int plot;        // номер для Plot (0 — без ділянки)
        }
        private readonly List<GrowRec> _grow = new List<GrowRec>();
        private const byte GrowHouse = 0, GrowStilt = 1, GrowBarn = 2, GrowKey = 3, GrowArctic = 4;

        // Груба карта висот і води (крок ~1 м) — для швидкого пошуку місць (береги, перетини, схили).
        private float[] _hmap, _wmap;
        private int _hres;
        private float _hcell;

        public SettlementPlanner()
        {
            _layers.Add(new OasisLayer());
            _layers.Add(new CanyonBeachLayer());
            _layers.Add(new AssemblyPlanner());
            _layers.Add(new RiceTerraceLayer());
            _layers.Add(new DetailsLayer());     // дрібні деталі (Пакет 2): після збірних споруд, до аномалії й заметів
            _layers.Add(new AnomalyLayer());   // до заметів — табір теж замітає
            _layers.Add(new DriftLayer());
        }

        /// <summary>Додати шар плану (етап 3: погодні накладки тощо).</summary>
        public void AddLayer(IPlanLayer layer)
        {
            if (layer != null && !_layers.Contains(layer)) _layers.Add(layer);
        }

        private sealed class StyleDef
        {
            public string[] small, mid, large, ruins, fences, landmarks;
            public string barn, extra;
            public float spacing = 15f, setback = 5f, gap = 3f, yardMul = 1f, maxStep = 1.4f;
            /// <summary>Площа на одну хату з подвір'ям, м² (місткість арени) і найбільше хат в одному селі.</summary>
            public float plot = 110f;
            public int maxv = 30;
        }

        // ------------------------------------------------------------------
        public void Plan(in WorldShape shape, GridInfo grid, NativeArray<float> grounds, SettlementInput input,
                         PropCatalog catalog, SettlementPlan plan)
        {
            _shape = shape;
            _grid = grid;
            _grounds = grounds;
            _in = input;
            _catalog = catalog;
            _plan = plan;
            _half = input.arena * 0.5f;
            _k = Mathf.Clamp(input.arena / 60f, 0.3f, 1f);
            _rng = PlanRng.Stream(input.seed, "settlement");
            _occupied.Clear();
            _boxes.Clear();
            _ponds.Clear();
            _waterY = shape.hasWater > 0.5f ? shape.waterLevel : -1e6f;
            ResetLayout();
            _absOverride = -1f;
            _grow.Clear();
            _stoneBridges = 0;
            _hasHarbor = false;
            _hasSea = shape.sea > 0.5f;
            Extent = 0f;

            int res = Mathf.Clamp(Mathf.CeilToInt(input.arena / 0.5f), 32, 256);
            using (s_MAlloc.Auto()) plan.Allocate(res, input.arena);
            using (CoraTiming.Measure("Plan.HeightMap")) BuildHeightMap();

            RunLayers(PlanStage.BeforeSettlement);
            using (CoraTiming.Measure("Plan.Settlement (усі села)")) PlanSettlement();
            RunLayers(PlanStage.AfterSettlement);
            using (CoraTiming.Measure("Plan.PaintRoads")) PaintRoads();
            using (CoraTiming.Measure("Plan.SettleProps")) SettleProps();
            using (CoraTiming.Measure("Plan.Finish")) Finish();
        }

        // Мітки профайлера (Window → Analysis → Profiler, CPU → Timeline): скільки коштує кожен етап плану.
        private static readonly ProfilerMarker s_MAlloc = new ProfilerMarker("Cora.Plan.Allocate");
        private static readonly Dictionary<Type, ProfilerMarker> s_LayerMarkers = new Dictionary<Type, ProfilerMarker>();

        private void RunLayers(PlanStage stage)
        {
            if (_in.caveClosed > 0.5f) return;   // закрита печера: поверхні немає
            foreach (var l in _layers)
            {
                if (l.Stage != stage) continue;
                var t = l.GetType();
                if (!s_LayerMarkers.TryGetValue(t, out var m)) { m = new ProfilerMarker("Cora.Plan." + t.Name); s_LayerMarkers[t] = m; }
                using (m.Auto())
                using (CoraTiming.Measure("Plan.Layer." + t.Name))
                {
                    try { l.Apply(this); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
        }

        // ================================================================== вибір стилю й місця
        private static SettlementStyle PickStyle(in SettlementInput i)
        {
            float c = i.climate, m = i.humidity;
            if (c < -0.6f) return SettlementStyle.Arctic;
            if (i.terrain > 0.45f && c < 0.35f && c > -0.6f) return SettlementStyle.Alpine;
            if (c < -0.25f) return SettlementStyle.North;
            if (c > 0.4f && m < -0.15f) return SettlementStyle.Desert;
            if (c > 0.12f && m > -0.15f) return SettlementStyle.Tropic;
            return SettlementStyle.European;
        }

        private static int HouseCount(float a)
        {
            if (a < 0.4f) return Mathf.RoundToInt(Mathf.Lerp(1f, 3f, Mathf.InverseLerp(0.2f, 0.4f, a)));
            if (a < 0.7f) return Mathf.RoundToInt(Mathf.Lerp(4f, 10f, Mathf.InverseLerp(0.4f, 0.7f, a)));
            if (a < 0.9f) return Mathf.RoundToInt(Mathf.Lerp(10f, 20f, Mathf.InverseLerp(0.7f, 0.9f, a)));
            return Mathf.RoundToInt(Mathf.Lerp(20f, 35f, Mathf.InverseLerp(0.9f, 1f, a)));
        }

        private StyleDef Style(SettlementStyle s)
        {
            switch (s)
            {
                case SettlementStyle.North:
                    return new StyleDef
                    {
                        small = new[] { "bld_north_house_s" }, mid = new[] { "bld_north_house_s" }, large = new[] { "bld_north_house_l" },
                        ruins = new[] { "bld_north_ruin_a" }, fences = new[] { "bld_north_fence" }, landmarks = new[] { "lm_belfry", "lm_watchtower" },
                        barn = "bld_north_barn", extra = "woodpile", spacing = 50f, setback = 4f, gap = 4f, yardMul = 1.5f, maxStep = 1.6f, plot = 200f, maxv = 18,
                    };
                case SettlementStyle.Alpine:
                    return new StyleDef
                    {
                        small = new[] { "bld_north_house_s" }, mid = new[] { "bld_alpine_house_s" }, large = new[] { "bld_alpine_house_l" },
                        ruins = new[] { "bld_alpine_ruin_a", "bld_north_ruin_a" }, fences = new[] { "bld_eu_fence_b" },
                        landmarks = new[] { "lm_watchtower", "lm_belfry" }, barn = "bld_alpine_barn", extra = "woodpile",
                        spacing = 30f, setback = 4f, gap = 3f, yardMul = 0.7f, maxStep = 3.5f, plot = 120f, maxv = 20,
                    };
                case SettlementStyle.Arctic:
                    return new StyleDef
                    {
                        small = new[] { "bld_arctic_house_l" }, mid = new[] { "bld_arctic_house_l" }, large = new[] { "bld_arctic_house_l" },
                        ruins = new[] { "bld_arctic_ruin_a" }, fences = new string[0], landmarks = new[] { "lm_totem", "lm_stone_circle" },
                        barn = "bld_arctic_barn", extra = "prop_campfire", spacing = 15f, setback = 3f, gap = 4f, yardMul = 0.6f, maxStep = 1.0f, plot = 70f, maxv = 12,
                    };
                case SettlementStyle.Desert:
                    return new StyleDef
                    {
                        small = new[] { "bld_desert_house_s" }, mid = new[] { "bld_desert_house_s" }, large = new[] { "bld_desert_house_l" },
                        ruins = new[] { "bld_desert_ruin_a" }, fences = new[] { "bld_desert_fence" }, landmarks = new[] { "lm_desert_tower", "lm_market" },
                        barn = "bld_desert_barn", extra = "prop_crates", spacing = 6f, setback = 1.5f, gap = 1.2f, yardMul = 0.3f, maxStep = 1.2f, plot = 55f, maxv = 40,
                    };
                case SettlementStyle.Tropic:
                    return new StyleDef
                    {
                        small = new[] { "bld_tropic_house_s" }, mid = new[] { "bld_tropic_house_s" }, large = new[] { "bld_tropic_house_l" },
                        ruins = new[] { "bld_tropic_ruin_a" }, fences = new[] { "bld_tropic_fence" }, landmarks = new[] { "lm_tropic_temple" },
                        barn = "bld_tropic_barn", extra = "prop_crates", spacing = 11f, setback = 4f, gap = 3f, yardMul = 0.8f, maxStep = 2.2f, plot = 110f, maxv = 24,
                    };
                default:
                    return new StyleDef
                    {
                        small = new[] { "bld_eu_house_s" }, mid = new[] { "bld_eu_house_s" }, large = new[] { "bld_eu_house_l" },
                        ruins = new[] { "bld_eu_ruin_a", "bld_eu_ruin_b" }, fences = new[] { "bld_eu_fence_a", "bld_eu_fence_b" },
                        landmarks = new[] { "lm_chapel", "lm_windmill", "lm_watchtower" }, barn = "bld_eu_barn", extra = "woodpile",
                        spacing = 15f, setback = 5f, gap = 3f, yardMul = 1f, maxStep = 1.4f, plot = 110f, maxv = 30,
                    };
            }
        }

        private void CollectWater()
        {
            _waterSamples.Clear();
            foreach (var pd in _ponds)
                for (int i = 0; i < 8; i++)
                    _waterSamples.Add(new Vector2(pd.x, pd.y) + Rot(Vector2.up, i * 45f) * (pd.z * 0.6f));
            if (_waterY < -1e5f) return;
            const int n = 32;
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                var xz = new Vector2(-_half + (x + 0.5f) * _in.arena / n, -_half + (z + 0.5f) * _in.arena / n);
                if (H(xz) < W(xz)) _waterSamples.Add(xz);
            }
        }

        internal float WaterDistance(Vector2 xz, out Vector2 toWater)
        {
            toWater = Vector2.zero;
            float best = float.MaxValue;
            foreach (var w in _waterSamples)
            {
                float d = (w - xz).sqrMagnitude;
                if (d < best) { best = d; toWater = w - xz; }
            }
            if (best == float.MaxValue) return float.MaxValue;
            if (toWater.sqrMagnitude > 1e-4f) toWater.Normalize();
            return Mathf.Sqrt(best);
        }

        // ================================================================== візерунки
        /// <summary>
        /// Арктика: чуми дугою (одна сім'я — один чум) або іглу купкою на снігу. Місця від кількості не залежать
        /// (дуга росте від середини в обидва боки, іглу — спіраллю від центру), тож при зміні Pop стоять на місці.
        /// Руїни — та сама розкладка; частина чумів за хешем місця — руїни (див. FinishSurface).
        /// </summary>
        private float Arctic(Vector2 site, int houses, StyleDef st)
        {
            bool igloo = _in.procSnow > 0.5f || _in.climate < -0.78f;
            Vector2 wind = new Vector2(_shape.windDir.x, _shape.windDir.y);
            if (wind.sqrMagnitude < 1e-4f) wind = Vector2.right;
            wind.Normalize();
            int placed = 0;
            float extent = 0f;
            string house = igloo ? "bld_arctic_house_s" : "bld_arctic_house_l";
            var rng = PlanRng.Stream(_in.seed, "arctic");
            int nMax = Mathf.Max(houses, _tmax);
            int rec0 = _grow.Count;

            if (igloo)
            {
                float r = (4f + nMax * 0.6f) * _k + 2f;
                for (int i = 0; i < nMax * 3 && placed < houses; i++)
                {
                    float ang = i * 137.5f + rng.Range(0f, 20f);
                    float rr = r * Mathf.Sqrt((i + 0.5f) / (nMax * 3f)) + 2f * _k;
                    Vector2 pos = site + Rot(Vector2.up, ang) * rr;
                    Vector2 front = (site - pos).normalized;
                    if (!TryPlace(house, pos, Yaw(front), 1.2f * _k)) continue;
                    Record(GrowArctic, null, 0, pos, front, 0);
                    placed++;
                    extent = Mathf.Max(extent, rr);
                    if (!_plan.ruins) Path(pos, site, 0.9f * _k, 0.5f);
                }
            }
            else
            {
                Vector2 axis = Rot(-wind, 90f);
                float span = Mathf.Max(nMax - 1, 1) * 12f * _k;
                for (int i = 0; i < nMax * 2 && placed < houses; i++)
                {
                    int j = (i + 1) / 2 * (i % 2 == 1 ? 1 : -1);          // 0, +1, −1, +2, −2…
                    float x = j * 12f * _k;
                    float bow = 0.35f * (x * x / span - 0.25f * span);
                    Vector2 pos = site + axis * x + wind * bow;
                    if (!TryPlace(house, pos, Yaw(-wind), 2f * _k)) continue;
                    Record(GrowArctic, null, 0, pos, -wind, 0);
                    placed++;
                    extent = Mathf.Max(extent, (pos - site).magnitude);
                    PaintDisk(_plan.trample, pos, 4f * _k, _plan.ruins ? 0.05f : 0.35f, 0.6f);
                }
            }
            if (!_plan.ruins)
            {
                TryPlace("prop_campfire", site + wind * (4f * _k), 0f, 0.3f);
                for (int i = 0; i < Mathf.Max(1, houses / 3); i++) Near(st.barn, site, -wind, (8f + i * 3f) * _k);
                if (_in.population > 0.4f) TryPlace("lm_totem", site - wind * (3f * _k), Yaw(-wind), 0.5f);
            }
            else ArcticMarble(site, wind, ref extent);
            FinishSurface(rec0);
            PaintDisk(_plan.trample, site, extent + 3f * _k, _plan.ruins ? 0.05f : 0.3f, 0.6f);
            return Mathf.Max(extent, 6f * _k);
        }

        /// <summary>Арктичні руїни (Pop &lt; −0.7, ~55 % сідів): мармур — арка або колонади й уламки — під снігом біля стійбища.</summary>
        private void ArcticMarble(Vector2 site, Vector2 wind, ref float extent)
        {
            var rng = PlanRng.Stream(_in.seed, "arctic_ruins");
            bool marble = _in.population < -0.7f && rng.NextDouble() < 0.55;
            if (!marble) return;
            Vector2 axis = Rot(wind, (float)rng.NextDouble() * 360f);
            string main = rng.NextDouble() < 0.4 ? "gr_arch" : "gr_colonnade";
            if (TryPlace(main, site, Yaw(axis), 0.5f, 3f, false, PlaceKind.Ruin)) extent = Mathf.Max(extent, 5f);
            if (main == "gr_colonnade")
            {
                Vector2 side = Rot(axis, 90f);
                TryPlace("gr_colonnade", site + side * (3.2f + 1.5f * (float)rng.NextDouble()), Yaw(axis), 0.2f, 3f, false, PlaceKind.Ruin);
            }
            int rub = 2 + rng.Next(3);
            for (int i = 0; i < rub; i++)
            {
                Vector2 q = site + Rot(Vector2.up, (float)rng.NextDouble() * 360f) * (4f + 6f * (float)rng.NextDouble()) * _k;
                if (TryPlace(rng.NextDouble() < 0.5 ? "gr_rubble_a" : "gr_rubble_b", q, (float)rng.NextDouble() * 360f, 0.3f, 3f, false, PlaceKind.Ruin))
                    extent = Mathf.Max(extent, (q - site).magnitude);
            }
            Note("arctic ruins +marble");
        }

        /// <summary>Стоянка (Population 0…+0.2): намети навколо вогнища.</summary>
        private void Camp(Vector2 site, float a)
        {
            TryPlace("prop_campfire", site, 0f, 0.2f);
            int tents = Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(1f, 3f, a / 0.2f)), 1, 3);
            if (_plan.style == SettlementStyle.Arctic) tents = Mathf.Max(1, tents - 1);
            float ang0 = (float)_rng.NextDouble() * 360f;
            for (int i = 0; i < tents; i++)
            {
                Vector2 pos = site + Rot(Vector2.up, ang0 + i * 120f) * (3.2f * _k + 1f);
                string id = _plan.style == SettlementStyle.Arctic ? "bld_arctic_house_l" : "prop_tent";
                TryPlace(id, pos, Yaw(site - pos), 0.3f);
            }
            Near("woodpile", site, Vector2.up, 2.5f * _k + 1f);
            PaintDisk(_plan.trample, site, 5f * _k + 1f, 0.55f, 0.6f);
            PaintRing(_plan.clearing, site, 3f * _k, 10f * _k + 2f);
        }

        // ================================================================== двір, ділянка, огорожі
        private void Yard(Vector2 pos, Vector2 front, string id, StyleDef st, int obj = -1)
        {
            if (obj < 0) obj = _plan.objects.Count - 1;
            float r = (FootRadius(id) + st.setback * _k * 0.6f) * st.yardMul + 1f;
            if (_plan.ruins)
            {
                int stage = RuinStage;
                // Покинуте — заростає (менше), завалене — більше; на −1 — менший радіус і плями.
                PaintRuin(pos, r + 8f * _k, stage == 1 ? 0.6f : 1f);
                PaintDisk(_plan.trample, pos, r * 0.6f, stage == 1 ? 0.15f : 0.08f, 0.5f);
                var rr = PlanRng.Stream(_in.seed, "ruin_stage" + Mathf.RoundToInt(pos.x * 10f) + ":" + Mathf.RoundToInt(pos.y * 10f));
                bool ruinModel = st.ruins != null && System.Array.IndexOf(st.ruins, id) >= 0;   // хата, що ще стоїть, не осідає
                if (stage == 3 && ruinModel)
                {
                    // Фундаменти: модель наполовину в землі, поруч — уламки каміння.
                    float hgt = ModelHeight(id);
                    SinkAt(obj, Mathf.Min(hgt * rr.Range(0.35f, 0.55f), 1.8f), rr.Range(0f, 3f), rr);
                    int nb = 1 + rr.Next(3);
                    for (int i = 0; i < nb; i++)
                    {
                        Vector2 q = pos + Rot(front, rr.Range(0f, 360f)) * (FootRadius(id) + rr.Range(0.5f, 2.5f));
                        if (SpotOk(q, 0.6f)) AddNature(rr.NextDouble() < 0.6 ? "rock_pebbles" : "rock_slab", q, rr.Range(0f, 360f), rr.Range(0.7f, 1.1f));
                    }
                }
                else if (stage == 2 && ruinModel) SinkAt(obj, rr.Range(0.05f, 0.25f), rr.Range(0f, 2f), rr);
                return;
            }
            PaintDisk(_plan.trample, pos + front * (r * 0.2f), r, 0.45f, 0.55f);
        }

        /// <summary>Ділянка за хатою: клуня/комора, грядки, сад, дрова, огорожа, поле.</summary>
        private void Plot(Vector2 pos, Vector2 front, string houseId, StyleDef st, int index, bool barn = true)
        {
            Vector2 back = -front;
            Vector2 side = Rot(front, 90f);
            float depth = FootDepth(houseId);
            bool desert = _plan.style == SettlementStyle.Desert;
            bool tropic = _plan.style == SettlementStyle.Tropic;

            // Пустеля: «комора» — це глиняна піч-купол, вона стоїть у дворику біля хати, а не окремою будівлею позаду.
            if (desert && st.barn != null && _rng.NextDouble() < 0.5)
                Near(st.barn, pos, front, FootRadius(houseId) + 1.6f);
            else if (barn && _rng.NextDouble() < 0.45 && st.barn != null)
                TryPlace(st.barn, pos + back * (depth * 0.5f + 5f * _k) + side * ((float)_rng.NextDouble() - 0.5f) * 4f * _k, Yaw(front), st.gap * _k * 0.5f, 1f, false, PlaceKind.House);
            if (st.extra != null && _rng.NextDouble() < 0.65)
                Near(st.extra, pos, front, FootRadius(houseId) + 1.5f);
            if (_in.population > 0.3f && _rng.NextDouble() < 0.65)
                WallClutter(pos, front, houseId, _rng);

            // Грядки.
            if (!desert && _rng.NextDouble() < 0.6)
            {
                Vector2 g0 = pos + back * (depth * 0.5f + 3f * _k) - side * (3f * _k);
                int beds = 0;
                for (int row = 0; row < 3; row++)
                {
                    Vector2 c = g0 + side * (row * 1.5f) + back * ((float)_rng.NextDouble() * 0.3f);
                    if (!SpotOk(c, 1.2f)) continue;              // немає місця — грядки й не треба
                    AddNature("crop_garden", c, Yaw(side), 1f);
                    Occupy(c, 0.9f);
                    beds++;
                }
                if (beds > 0) PaintDisk(_plan.trample, g0 + side * 1.5f, 3f * _k, 0.25f, 0.5f);
            }
            // Сад.
            if (!desert && _rng.NextDouble() < 0.5)
            {
                int trees = 2 + _rng.Next(3);
                for (int t = 0; t < trees; t++)
                {
                    Vector2 c = pos + back * (depth * 0.5f + (8f + (t % 2) * 4f) * _k) + side * ((t - trees * 0.5f) * 4.5f * _k);
                    if (SpotOk(c, 2f)) { AddNature(tropic ? "tree_palm_b" : "tree_orchard", c, (float)_rng.NextDouble() * 360f, Mathf.Lerp(0.8f, 1.05f, (float)_rng.NextDouble())); Occupy(c, 1.8f); }
                }
            }
            // Огорожа по боках ділянки (помірний, північ, гори; у тропіках і медині — без огорож).
            if (st.fences != null && st.fences.Length > 0 && !tropic && !desert && _rng.NextDouble() < 0.55)
            {
                float halfW = FootRadius(houseId) + 2.5f * _k;
                float run = 10f * _k;
                Vector2 start = pos + front * (depth * 0.5f) + side * halfW;
                FenceLine(start, back, run, st);
                FenceLine(pos + front * (depth * 0.5f) - side * halfW, back, run, st);
            }
            // Поле за ділянкою (село й більше).
            // Поля — окремим поясом за селом (PlanFields), а не латкою за кожною хатою.
        }

        /// <summary>
        /// Чи є місце для дрібниці двору (грядка, садове дерево, дрова): у межах арени, вільно, не на дорозі,
        /// не у воді, не на кручі, не біля отвору печери й не на краю острова.
        /// </summary>
        private bool SpotOk(Vector2 c, float r)
        {
            if (Mathf.Abs(c.x) > _half - r || Mathf.Abs(c.y) > _half - r) return false;
            if (!Free(c, r)) return false;
            if (_roads != null)
                for (int k = 0; k < 5; k++)
                {
                    Vector2 q = k == 4 ? c : c + Rot(Vector2.up, k * 90f) * (r * 0.7f);
                    if (_roads.IsRoad(q)) return false;
                }
            float h = H(c);
            if (h < -900f || h < W(c) + 0.2f) return false;
            if (Slope(c, Mathf.Max(r * 0.6f, 0.6f)) > (_plan.style == SettlementStyle.Alpine ? 0.8f : 0.5f)) return false;
            var m = _map;
            if (m != null && m.anyHole && m.island == _surf)
            {
                int i = m.Index(c);
                if (i >= 0 && m.hdist[i] < r + 0.5f) return false;
            }
            return true;
        }

        private void FenceLine(Vector2 start, Vector2 dir, float run, StyleDef st)
        {
            if (st.fences == null || st.fences.Length == 0) return;
            string id = Pick(st.fences);
            float len = FenceLength(id);
            int segments = Mathf.Clamp(Mathf.RoundToInt(run / len), 2, 8);
            Vector2 front = Rot(dir, 90f);
            for (int i = 0; i < segments; i++)
            {
                if (_plan.ruins && _rng.NextDouble() < 0.6) continue;
                Vector2 c = start + dir * (len * (i + 0.5f));
                TryPlace(id, c, Yaw(front), -0.4f);
            }
        }

        /// <summary>Довжина секції забору — з каталогу (найдовша горизонтальна вісь габариту), без моделі — 2 м.</summary>
        internal float FenceLength(string id)
        {
            var e = (object)_catalog != null ? _catalog.Get(id) : null;
            if (e == null || e.parts.Count == 0) return 2f;
            return Mathf.Clamp(Mathf.Max(e.bounds.size.x, e.bounds.size.z), 0.5f, 8f);
        }

        private void Field(Vector2 center, Vector2 dir, float width, float length, string crop)
        {
            Vector2 side = Rot(dir, 90f);
            float halfW = width * 0.5f, halfL = length * 0.5f;
            // Не в воді й не на крутому.
            if (H(center) < W(center) + 0.3f || Slope(center, 3f) > 0.3f) return;
            if (Mathf.Abs(center.x) + halfL > _half * 0.98f || Mathf.Abs(center.y) + halfL > _half * 0.98f) return;
            if (!Free(center, halfW * 0.8f) || (_roads != null && _roads.IsRoad(center))) return;
            float angle01 = Mathf.Repeat(Mathf.Atan2(dir.y, dir.x), Mathf.PI) / Mathf.PI;
            PaintOriented(center, dir, halfL, halfW, (i, w) => { _plan.field[i] = Mathf.Max(_plan.field[i], w); _plan.fieldDir[i] = angle01; _plan.crop[i] = 0.75f; });

            float rowStep = 0.9f, plantStep = 0.75f;
            int budget = 450;
            for (float v = -halfW + 0.4f; v < halfW && budget > 0; v += rowStep)
            for (float u = -halfL + 0.4f; u < halfL && budget > 0; u += plantStep)
            {
                Vector2 c = center + dir * u + side * v + new Vector2((float)_rng.NextDouble() - 0.5f, (float)_rng.NextDouble() - 0.5f) * 0.15f;
                if (H(c) < W(c) + 0.1f || !Free(c, 0.35f) || (_roads != null && _roads.IsRoad(c))) continue;
                AddNature(crop, c, (float)_rng.NextDouble() * 360f, Mathf.Lerp(0.85f, 1.1f, (float)_rng.NextDouble()));
                budget--;
            }
        }

        private void Near(string id, Vector2 pos, Vector2 front, float dist)
        {
            if (string.IsNullOrEmpty(id)) return;
            for (int i = 0; i < 6; i++)
            {
                Vector2 c = pos + Rot(front, 60f + (float)_rng.NextDouble() * 240f) * dist;
                bool nature = (object)_catalog != null && _catalog.Get(id) is PropEntry e && (e.kind == PropKind.Nature || e.kind == PropKind.Rock);
                if (nature)
                {
                    if (!SpotOk(c, 1f)) continue;
                    AddNature(id, c, Yaw(front) + (float)_rng.NextDouble() * 40f - 20f, 1f);
                    Occupy(c, 1f);
                    return;
                }
                if (TryPlace(id, c, Yaw(front) + (float)_rng.NextDouble() * 60f - 30f, 0.3f)) return;
            }
        }

        // ================================================================== розміщення
        private string PickHouse(StyleDef st, int index)
        {
            double r = _rng.NextDouble();
            if (_plan.style == SettlementStyle.Alpine)
                return r < 0.4 ? Pick(st.small) : r < 0.8 ? Pick(st.mid) : Pick(st.large);
            return r < 0.65 ? Pick(st.small) : Pick(st.large);
        }

        /// <summary>Для руїн — замінити будинок на руїну (або пропустити); для узбережжя — рибальська хатинка.</summary>
        private string Swap(string id, StyleDef st, int index)
        {
            if (_plan.ruins) return _rng.NextDouble() < 0.7 ? Pick(st.ruins) : null;
            return id;
        }

        private string Pick(string[] a) => a == null || a.Length == 0 ? null : a[_rng.Next(a.Length)];

        internal bool TryPlace(string id, Vector2 xz, float yaw, float gap) => TryPlace(id, xz, yaw, gap, 1f, false, PlaceKind.Prop);

        /// <summary>
        /// Поставити будівлю/предмет, якщо місце вільне й достатньо рівне.
        /// relax — у скільки разів м'якший допуск перепаду висот (тераса); waterOk — можна краєм у воду (маяк на мисі);
        /// House — не на майдані й не на дорозі.
        /// </summary>
        internal bool TryPlace(string id, Vector2 xz, float yaw, float gap, float relax, bool waterOk, PlaceKind kind)
        {
            if (string.IsNullOrEmpty(id)) return false;
            GetSize(id, out float w, out float d);
            float r = 0.5f * Mathf.Sqrt(w * w + d * d) * 0.85f;
            if (Mathf.Abs(xz.x) + r * 0.7f > _half - 0.3f || Mathf.Abs(xz.y) + r * 0.7f > _half - 0.3f) return false;
            Vector2 f = Dir(yaw), s = new Vector2(f.y, -f.x);
            bool small = w * d < 3f || gap < 0f;
            // Дрібниці — колом (огорожам дозволено трохи перекриватись); будівлі — повернутим прямокутником,
            // тож хати можуть стояти тісно, як у медині, а не на відстані описаних кіл.
            var box = new Box { c = xz, f = f, hl = d * 0.5f, hw = w * 0.5f };
            if (small ? !Free(xz, r + Mathf.Max(gap, -r * 0.5f)) : !BoxFree(box, Mathf.Max(gap, 0f))) return false;
            if (kind == PlaceKind.House || kind == PlaceKind.Stilt)
            {
                foreach (var q in _reserved)
                    if ((new Vector2(q.x, q.y) - xz).magnitude < q.z + r) return false;
                if (_roads != null && _roads.OnRoad(xz, f, s, d, w)) return false;
            }
            if (NearHole(xz, f, s, d, w)) return false;
            if (kind == PlaceKind.Key)
            {
                // Маяк — окремо від усього ключового: 0.1 арени в обидва боки.
                float clear = LighthouseClear;
                if (id == "lm_lighthouse") { foreach (var q in _keyPts) if ((q - xz).magnitude < clear) return false; }
                else foreach (var q in _lighthouses) if ((q - xz).magnitude < clear) return false;
            }
            if (kind == PlaceKind.Prop && _roads != null && _roads.IsRoad(xz)) return false;   // огорожі, ящики — не на дорозі

            // Висоти кутів сліду.
            float hc = H(xz);
            float minH = hc, maxH = hc, sum = hc;
            for (int i = 0; i < 4; i++)
            {
                Vector2 c = xz + f * (d * 0.5f * ((i & 1) == 0 ? 1f : -1f)) + s * (w * 0.5f * ((i & 2) == 0 ? 1f : -1f));
                float h = H(c);
                minH = Mathf.Min(minH, h); maxH = Mathf.Max(maxH, h); sum += h;
            }
            float wl = W(xz);
            if (kind == PlaceKind.Stilt)
            {
                // Хата на палях: усі опори у воді, не глибше 1.8 м.
                if (wl - maxH < 0.2f || wl - minH > 1.8f) return false;
            }
            else
            {
                if (!waterOk && minH < wl + 0.25f) return false;
                if (waterOk && hc < wl + 0.6f) return false;
                float maxStep = (_st != null ? _st.maxStep : (_plan.style == SettlementStyle.Alpine ? 3.5f : 1.4f)) * relax;
                if (maxH - minH > maxStep * Mathf.Max(1f, Mathf.Max(w, d) / 6f)) return false;
            }

            float mean = sum / 5f;
            float y = Mathf.Lerp(minH, mean, 0.45f);
            if (kind == PlaceKind.Stilt) y = minH;     // палі стоять на дні
            // Печера: над усім слідом стеля вища за будівлю (+0.6 м).
            if (_surf == CaveSurf && !CaveRoomFor(xz, f, s, d, w, y + ModuleHeight(id) + 0.6f)) return false;
            _plan.objects.Add(new PlacedObject { id = id, position = new Vector3(xz.x, y, xz.y), yaw = yaw, scale = 1f });
            if (kind == PlaceKind.Key) _keyPts.Add(xz);
            if (small) Occupy(xz, r); else _boxes.Add(box);
            // Слід будівлі — «забудовано».
            PaintOriented(xz, f, d * 0.5f + 0.3f, w * 0.5f + 0.3f, (i, wgt) => { _plan.built[i] = 1f; _plan.trample[i] = Mathf.Max(_plan.trample[i], 0.3f); });

            // Подвір'я: земля під будівлею вирівнюється до її основи з м'яким укосом (зріз і насип).
            // Не для хат на палях у воді й не для дрібниць (огорожі, ящики).
            bool stilts = minH < wl + 0.25f;
            if (!small)
            {
                if (_roads != null) _roads.BlockRect(xz, f, d * 0.5f, w * 0.5f);
                if (kind != PlaceKind.Prop) _buildings.Add(new Vector3(xz.x, xz.y, 0.5f * Mathf.Max(w, d)));
            }
            if (!stilts && !small && kind != PlaceKind.Prop)   // дрібниці (віз, надгробки) не рівняють землю — лягають за схилом
            {
                float fade = Mathf.Clamp(1.2f + (maxH - minH) * 1.1f, 1.2f, 4.5f) * Mathf.Lerp(0.8f, 1.2f, _k);
                if (_surf >= 0) AddPad(xz, f, d * 0.5f + 0.5f, w * 0.5f + 0.5f, y, fade, y - minH, maxH - y);   // острів / печера
                else PaintFlat(xz, f, d * 0.5f + 0.5f, w * 0.5f + 0.5f, y, fade, _plan.ruins ? 0.55f : 1f);
            }
            if (!small)
            {
                _plan.obstacles.Add(new Vector4(xz.x, xz.y, 0.5f * Mathf.Sqrt(w * w + d * d), y));
                _plan.obstacleH.Add(ModuleHeight(id));
            }
            return true;
        }

        internal void AddNature(string id, Vector2 xz, float yaw, float scale)
        {
            float y = H(xz);
            _plan.nature.Add(new PlannedNature { id = id, position = new Vector3(xz.x, y - 0.03f, xz.y), yaw = yaw, scale = scale * _in.propScale, keepY = _surf >= 0 });
        }

        internal bool Free(Vector2 xz, float r)
        {
            foreach (var o in _occupied)
            {
                float rr = r + o.z;
                if ((new Vector2(o.x, o.y) - xz).sqrMagnitude < rr * rr) return false;
            }
            foreach (var b in _boxes)
                if (b.Distance(xz) < r) return false;
            return true;
        }

        /// <summary>Повернутий прямокутник сліду будівлі (поля теж): центр, напрям переду, півглибина, півширина.</summary>
        internal struct Box
        {
            public Vector2 c, f;
            public float hl, hw;

            public float Distance(Vector2 p)
            {
                Vector2 q = p - c;
                float u = Mathf.Abs(Vector2.Dot(q, f)) - hl;
                float v = Mathf.Abs(q.x * -f.y + q.y * f.x) - hw;
                return new Vector2(Mathf.Max(u, 0f), Mathf.Max(v, 0f)).magnitude + Mathf.Min(Mathf.Max(u, v), 0f);
            }

            /// <summary>Перетин із проміжком gap (теорема про розділювальну вісь).</summary>
            public bool Overlaps(in Box o, float gap)
            {
                Vector2 dlt = o.c - c;
                Vector2 sa = new Vector2(-f.y, f.x), sb = new Vector2(-o.f.y, o.f.x);
                for (int k = 0; k < 4; k++)
                {
                    Vector2 ax = k == 0 ? f : k == 1 ? sa : k == 2 ? o.f : sb;
                    float ra = hl * Mathf.Abs(Vector2.Dot(f, ax)) + hw * Mathf.Abs(Vector2.Dot(sa, ax));
                    float rb = o.hl * Mathf.Abs(Vector2.Dot(o.f, ax)) + o.hw * Mathf.Abs(Vector2.Dot(sb, ax));
                    if (Mathf.Abs(Vector2.Dot(dlt, ax)) > ra + rb + gap) return false;
                }
                return true;
            }
        }

        internal List<Box> _boxes = new List<Box>();

        internal bool BoxFree(in Box box, float gap)
        {
            float R = Mathf.Sqrt(box.hl * box.hl + box.hw * box.hw);
            foreach (var b in _boxes)
            {
                if ((b.c - box.c).magnitude > R + Mathf.Sqrt(b.hl * b.hl + b.hw * b.hw) + gap) continue;
                if (box.Overlaps(b, gap)) return false;
            }
            foreach (var o in _occupied)
                if (box.Distance(new Vector2(o.x, o.y)) < o.z + gap * 0.5f) return false;
            return true;
        }

        /// <summary>Слід будівлі ближче 1 м до порожнечі (отвір печери / край острова).</summary>
        private bool NearHole(Vector2 p, Vector2 f, Vector2 s, float d, float w)
        {
            var m = _map;
            if (m == null || !m.anyHole || m.island != _surf) return false;
            for (int a = -1; a <= 1; a++)
            for (int b = -1; b <= 1; b++)
            {
                int i = m.Index(p + f * (d * 0.5f * a) + s * (w * 0.5f * b));
                if (i >= 0 && m.hdist[i] < 1f) return true;
            }
            return false;
        }

        internal void Occupy(Vector2 xz, float r) => _occupied.Add(new Vector3(xz.x, xz.y, r));

        internal void GetSize(string id, out float w, out float d)
        {
            var e = (object)_catalog != null ? _catalog.Get(id) : null;
            if (e != null && e.parts.Count > 0)
            {
                // Простір імпорту: X — вісь переду (глибина), Z — ширина.
                d = Mathf.Max(e.bounds.size.x, 0.3f);
                w = Mathf.Max(e.bounds.size.z, 0.3f);
            }
            else
            {
                var t = PropDefaults.Get(id);
                w = t.size.x;
                d = t.size.y;
            }
            // Модель повернута на ±90° (yawOffset) — слід теж: ширина й глибина міняються місцями.
            float yo = Mathf.Abs(Mathf.DeltaAngle(0f, PropDefaults.Get(id).yawOffset));
            if (Mathf.Abs(yo - 90f) < 1f) { float tmp = w; w = d; d = tmp; }
        }

        internal float FootRadius(string id) { GetSize(id, out float w, out float d); return 0.5f * Mathf.Max(w, d); }

        /// <summary>Висота моделі, м (з каталогу; без моделі — 4 м).</summary>
        internal float ModuleHeight(string id)
        {
            var e = (object)_catalog != null ? _catalog.Get(id) : null;
            return e != null && e.parts.Count > 0 ? Mathf.Max(e.Height, 0.5f) : 4f;
        }

        /// <summary>
        /// Подушка під двір (острів, печера): слід + м'який край fade; підсипка вниз на fill, вирізка вгору на cut
        /// (із запасом, як у sim/cave_pad.py: fill ≥ 0.6, cut ≥ 0.8).
        /// </summary>
        internal void AddPad(Vector2 c, Vector2 f, float hl, float hw, float y0, float fade, float fill, float cut)
        {
            if (_plan.pads.Count >= TerraformRaster.MaxPads) return;
            _plan.pads.Add(new TerraformPad
            {
                a = new float4(c.x, c.y, f.x, f.y),
                b = new float4(hl, hw, Mathf.Max(fade, 1.2f), y0),
                c = new float4(Mathf.Max(0.6f, fill + 0.3f), Mathf.Max(0.8f, cut + 0.4f), 0f, 0f),
            });
        }
        internal float FootDepth(string id) { GetSize(id, out _, out float d); return d; }

        // ================================================================== рельєф
        /// <summary>Рівень води в точці (у річці каньйону — вищий за море); -1e6 — води немає.</summary>
        internal float W(Vector2 xz)
        {
            if (_surf == CaveSurf) return CaveWater();
            if (_surf >= 0) return -1e6f;   // на острові води немає
            float w = _waterY < -1e5f ? -1e6f : _shape.WaterLevelAt(new float2(xz.x, xz.y));
            foreach (var pd in _ponds)
                if ((new Vector2(pd.x, pd.y) - xz).sqrMagnitude < pd.z * pd.z) w = Mathf.Max(w, pd.w);
            return w;
        }

        internal float H(Vector2 xz)
        {
            if (_surf == CaveSurf) return CaveFloor(xz);
            if (_surf >= 0) return IslandTopOver(xz, _surf, out float top) ? top : -1000f;
            var p = new float2(xz.x, xz.y);
            return _shape.GroundFromBase(p, GroundCache.SampleBase(_grid, _grounds, p));
        }

        /// <summary>Острів, на якому зараз планується (-1 — земля): H() віддає верх острова, W() — без води, тераформ вимкнено.</summary>
        internal int _surf = -1;

        /// <summary>Верх острова k над точкою (false — точка поза островом або біля самого краю).</summary>
        /// <summary>Верхи островів зі спільної сітки форми (Burst; копію кладе PropsDirector перед стартом плану).</summary>
        public IslandGrid islandGridInput;

        internal bool IslandTopOver(Vector2 xz, int k, out float top)
        {
            top = 0f;
            if (k < 0 || k >= _shape.islands.Length) return false;
            // Швидко — зі спільної сітки; точно (шум висот + колонка острова) — лише біля самого краю острова.
            var ig = islandGridInput;
            if (ig != null && ig.valid)
            {
                int r = ig.Sample(new float2(xz.x, xz.y), k, out top, out float edge);
                if (r == 1) return edge <= -0.4f;
                if (r == 0) return false;
            }
            var isl = _shape.islands[k];
            if (isl.detach <= 1e-3f) return false;
            var p = new float2(xz.x, xz.y);
            if (math.lengthsq(p - isl.center) > isl.radius * isl.radius * 1.69f) return false;
            float4 col = _shape.IslandColumn(p, _shape.HeightNoise(p), k);
            if (col.w == 0f || col.z > -0.4f) return false;
            top = col.x;
            return true;
        }

        internal float Slope(Vector2 xz, float d)
        {
            float hx = H(xz + new Vector2(d, 0f)) - H(xz - new Vector2(d, 0f));
            float hz = H(xz + new Vector2(0f, d)) - H(xz - new Vector2(0f, d));
            return Mathf.Sqrt(hx * hx + hz * hz) / (2f * d);
        }

        internal Vector2 Gradient(Vector2 xz)
        {
            float d = 2f;
            return new Vector2(H(xz + new Vector2(d, 0f)) - H(xz - new Vector2(d, 0f)), H(xz + new Vector2(0f, d)) - H(xz - new Vector2(0f, d)));
        }

        /// <summary>Напрямок уздовж горизонталі (дорога по схилу не дереться вгору).</summary>
        internal Vector2 Contour(Vector2 xz)
        {
            Vector2 g = Gradient(xz);
            if (g.sqrMagnitude < 0.04f) return Rot(Vector2.up, (float)_rng.NextDouble() * 180f);
            g.Normalize();
            return new Vector2(-g.y, g.x);
        }

        internal Vector2 Downhill(Vector2 xz)
        {
            Vector2 g = Gradient(xz);
            return g.sqrMagnitude < 1e-4f ? Vector2.down : -g.normalized;
        }

        // ================================================================== растр
        /// <summary>Головна вулиця: витоптана смуга + вирівнювання вздовж + клас дороги (у великому селі — бруківка).</summary>
        internal void Road(Vector2 a, Vector2 b, float width, float value)
        {
            Segment(a, b, width, value, 0.5f);
            float grade = _plan.ruins ? 0f : (Abs >= 0.75f && _plan.style != SettlementStyle.Arctic ? 1f : 0.6f);
            LineFeature(a, b, width, grade, _plan.ruins ? 0.25f : 0.75f);
        }

        internal void Path(Vector2 a, Vector2 b, float width, float value) => Path(a, b, width, value, _rng);

        internal void Path(Vector2 a, Vector2 b, float width, float value, System.Random rng)
        {
            // Є мережа доріг: стежка шукає шлях A* до найближчої дороги (обходить воду, будівлі, кручі).
            if (_roads != null)
            {
                if (_roads.AStar(a, b, _tmpPts, out _, true, 20000)) { _roads.Commit(_tmpPts, RoadClass.Path); return; }
                // Шляху мережею немає (скеля, вода) — прямою не малюємо: стежка через урвище хибніша за її відсутність.
                Note("path: no route");
                return;
            }
            if (_plan.ruins) value *= 0.15f;
            // Легкий вигин посередині.
            Vector2 mid = (a + b) * 0.5f + Rot((b - a).normalized, 90f) * (((float)rng.NextDouble() - 0.5f) * 0.25f * (b - a).magnitude);
            Segment(a, mid, width, value, 0.6f);
            Segment(mid, b, width, value, 0.6f);
            if (value >= 0.3f)
            {
                LineFeature(a, mid, width, 0.25f, 0.3f);
                LineFeature(mid, b, width, 0.25f, 0.3f);
            }
        }

        internal void Segment(Vector2 a, Vector2 b, float width, float value, float soft)
        {
            float half = width * 0.5f;
            Vector2 lo = Vector2.Min(a, b) - Vector2.one * (half + 1f), hi = Vector2.Max(a, b) + Vector2.one * (half + 1f);
            ForCells(lo, hi, (i, c) =>
            {
                float dist = DistToSegment(c, a, b);
                float w = 1f - Mathf.Clamp01((dist - half * (1f - soft)) / (half * soft + 0.25f));
                if (w <= 0f) return;
                // Шум по краю стежки.
                _plan.trample[i] = Mathf.Max(_plan.trample[i], value * w);
            });
        }

        // ================================================================== стадії руїн
        /// <summary>
        /// Стадія руїн за Population: 1 — недавно покинуте (до −0.4: хати майже цілі, заросло),
        /// 2 — завалені руїни (−0.4…−0.7), 3 — фундаменти й уламки (нижче −0.7). 0 — живе.
        /// </summary>
        internal int RuinStage => !_plan.ruins ? 0 : _in.population > -0.4f ? 1 : _in.population > -0.7f ? 2 : 3;

        /// <summary>Радіус «руїнного» покриття землі (заростання, уламки) відносно звичайного: при −1 — удвічі менший.</summary>
        internal float RuinCover => RuinStage == 3 ? Mathf.Lerp(0.7f, 0.5f, Mathf.InverseLerp(-0.7f, -1f, _in.population)) : RuinStage == 2 ? 0.8f : 0.9f;

        /// <summary>Наскільки плямисте покриття: 0 — суцільне коло, 1 — окремі плями.</summary>
        internal float RuinPatchiness => RuinStage == 3 ? 0.85f : RuinStage == 2 ? 0.6f : 0.35f;

        /// <summary>«Руїнне» покриття: коло з шумом і плямами (а не суцільний диск), менше на глибших стадіях.</summary>
        internal void PaintRuin(Vector2 c, float r, float value)
        {
            r *= RuinCover;
            float patchy = RuinPatchiness;
            float ox = (_in.seed % 997) * 0.731f + 17.3f, oz = (_in.seed % 641) * 0.517f + 3.1f;
            ForCells(c - Vector2.one * r, c + Vector2.one * r, (i, p) =>
            {
                float d = (p - c).magnitude / Mathf.Max(r, 0.01f);
                // Край — нерівний: радіус «дихає» шумом.
                float edgeN = Mathf.PerlinNoise(p.x * 0.09f + ox, p.y * 0.09f + oz);
                float w = 1f - Mathf.Clamp01((d - (0.55f + 0.35f * edgeN)) / 0.35f);
                if (w <= 0f) return;
                float spot = Mathf.PerlinNoise(p.x * 0.17f + oz, p.y * 0.17f + ox);
                float patch = Mathf.SmoothStep(0f, 1f, (spot - 0.38f) / 0.25f);
                w *= Mathf.Lerp(1f, patch, patchy);
                if (w > 0f) _plan.ruin[i] = Mathf.Max(_plan.ruin[i], value * w);
            });
        }

        /// <summary>Висота моделі, м (з каталогу; без моделі — з таблиці).</summary>
        internal float ModelHeight(string id)
        {
            var e = (object)_catalog != null ? _catalog.Get(id) : null;
            if (e != null && e.parts.Count > 0) return Mathf.Max(e.bounds.size.y, 0.3f);
            return Mathf.Max(PropDefaults.Get(id).size.z, 0.3f);
        }

        /// <summary>Опустити щойно поставлений об'єкт у землю (фундамент, храм, що «вріс»), з легким нахилом.</summary>
        /// <summary>
        /// Слід не звисає з кручі: під усім слідом (із запасом margin) земля не нижча за основу y більш ніж на maxDrop,
        /// не вища за y + maxRise і не скеля. Для хат рибалок над морем / каньйоном і подібного.
        /// </summary>
        internal bool FootSolid(Vector2 c, Vector2 f, float hl, float hw, float y, float margin, float maxDrop, float maxRise)
        {
            Vector2 sd = new Vector2(f.y, -f.x);
            bool cliffs = _shape.cliffHeight > 0.01f;
            for (int i = -2; i <= 2; i++)
            for (int j = -2; j <= 2; j++)
            {
                Vector2 q = c + f * ((hl + margin) * i * 0.5f) + sd * ((hw + margin) * j * 0.5f);
                float h = H(q);
                if (h < y - maxDrop || h > y + maxRise) return false;
                if (cliffs && _shape.CliffMask(new float2(q.x, q.y)) > 0.35f) return false;
            }
            return true;
        }

        internal void SinkLast(float depth, float tiltDeg, System.Random rng) => SinkAt(_plan.objects.Count - 1, depth, tiltDeg, rng);

        internal void SinkAt(int k, float depth, float tiltDeg, System.Random rng)
        {
            if (k < 0 || k >= _plan.objects.Count) return;
            var o = _plan.objects[k];
            o.position.y -= depth;
            if (tiltDeg > 0.01f)
            {
                Vector2 d = Rot(Vector2.up, (float)rng.NextDouble() * 360f);
                float t = tiltDeg * Mathf.Deg2Rad;
                o.up = new Vector3(d.x * Mathf.Sin(t), Mathf.Cos(t), d.y * Mathf.Sin(t));
            }
            _plan.objects[k] = o;
        }

        /// <summary>
        /// Повалена деталь (колонада, тотем, статуя): лежить на землі, основа в basePos, верх — у напрямку fall.
        /// Модель ставиться передом поперек падіння (ряд колон лягає «плиттям»), потім нахиляється навколо основи на ~84°.
        /// Слід — прямокутник довжиною у висоту моделі й шириною в її глибину; трохи вросла в ґрунт.
        /// </summary>
        internal bool Fallen(string id, Vector2 basePos, Vector2 fall, float yawJitter, float sinkFrac = 0.25f)
        {
            if (fall.sqrMagnitude < 1e-4f) return false;
            fall.Normalize();
            float len = ModelHeight(id);
            GetSize(id, out float w, out float d);
            Vector2 side = new Vector2(fall.y, -fall.x);
            var box = new Box { c = basePos + fall * (len * 0.5f), f = fall, hl = len * 0.5f, hw = Mathf.Max(d, 0.4f) * 0.5f };
            float minH = float.MaxValue, maxH = float.MinValue;
            for (int i = 0; i < 6; i++)
            {
                Vector2 q = basePos + fall * (len * (i / 2) * 0.5f) + side * (box.hw * ((i & 1) == 0 ? 1f : -1f));
                if (Mathf.Abs(q.x) > _half - 0.5f || Mathf.Abs(q.y) > _half - 0.5f) return false;
                float h = H(q);
                minH = Mathf.Min(minH, h); maxH = Mathf.Max(maxH, h);
            }
            if (maxH - minH > 0.8f + len * 0.12f) return false;
            if (minH < W(basePos) + 0.2f) return false;
            if (!BoxFree(box, 0.2f)) return false;
            if (NearHole(box.c, fall, side, len, box.hw * 2f)) return false;
            const float tilt = 84f;
            float t = tilt * Mathf.Deg2Rad;
            var up = new Vector3(fall.x * Mathf.Sin(t), Mathf.Cos(t), fall.y * Mathf.Sin(t));
            float thick = Mathf.Max(w, 0.3f);
            float y = minH + thick * (0.5f - sinkFrac);
            _plan.objects.Add(new PlacedObject { id = id, position = new Vector3(basePos.x, y, basePos.y), yaw = Yaw(fall) + 90f + yawJitter, scale = 1f, up = up });
            _boxes.Add(box);
            return true;
        }

        internal void PaintDisk(float[] ch, Vector2 c, float r, float value, float soft = 0.4f)
        {
            ForCells(c - Vector2.one * r, c + Vector2.one * r, (i, p) =>
            {
                float d = (p - c).magnitude / Mathf.Max(r, 0.01f);
                float w = 1f - Mathf.Clamp01((d - (1f - soft)) / soft);
                if (w > 0f) ch[i] = Mathf.Max(ch[i], value * w);
            });
        }

        /// <summary>1 усередині r0, плавно до 0 на r1 (вирубка).</summary>
        internal void PaintRing(float[] ch, Vector2 c, float r0, float r1)
        {
            ForCells(c - Vector2.one * r1, c + Vector2.one * r1, (i, p) =>
            {
                float d = (p - c).magnitude;
                float w = 1f - Mathf.Clamp01((d - r0) / Mathf.Max(r1 - r0, 0.01f));
                if (w > 0f) ch[i] = Mathf.Max(ch[i], w);
            });
        }

        internal void PaintOriented(Vector2 c, Vector2 dir, float halfL, float halfW, Action<int, float> paint)
        {
            Vector2 side = new Vector2(-dir.y, dir.x);
            float r = Mathf.Sqrt(halfL * halfL + halfW * halfW);
            ForCells(c - Vector2.one * r, c + Vector2.one * r, (i, p) =>
            {
                Vector2 q = p - c;
                if (Mathf.Abs(Vector2.Dot(q, dir)) <= halfL && Mathf.Abs(Vector2.Dot(q, side)) <= halfW) paint(i, 1f);
            });
        }

        internal void ForCells(Vector2 lo, Vector2 hi, Action<int, Vector2> f)
        {
            int res = _plan.res;
            float cell = _plan.cell;
            int x0 = Mathf.Clamp(Mathf.FloorToInt((lo.x - _plan.origin.x) / cell), 0, res - 1);
            int x1 = Mathf.Clamp(Mathf.FloorToInt((hi.x - _plan.origin.x) / cell), 0, res - 1);
            int z0 = Mathf.Clamp(Mathf.FloorToInt((lo.y - _plan.origin.y) / cell), 0, res - 1);
            int z1 = Mathf.Clamp(Mathf.FloorToInt((hi.y - _plan.origin.y) / cell), 0, res - 1);
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                int i = x + z * res;
                var p = new Vector2(_plan.origin.x + (x + 0.5f) * cell, _plan.origin.y + (z + 0.5f) * cell);
                if (float.IsNaN(_plan.planY[i])) _plan.planY[i] = H(p);
                f(i, p);
            }
        }

        internal static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
            return (a + ab * t - p).magnitude;
        }

        // ================================================================== тераформ і растр (для шарів)
        /// <summary>Додати ціль вирівнювання в комірку (кілька цілей усереднюються за вагою, вага — максимальна).</summary>
        internal void AddFlat(int i, float target, float w)
        {
            if (_surf >= 0) return;   // тераформ — лише для землі (верх острова в растр не потрапляє)
            if (w <= 0.002f || float.IsNaN(target)) return;
            w = Mathf.Min(w, 1f);
            _plan.flatSum[i] += target * w;
            _plan.flatWsum[i] += w;
            _plan.flatW[i] = Mathf.Max(_plan.flatW[i], w);
            _plan.hasTerraform = true;
        }

        /// <summary>Вирівняти орієнтований прямокутник до висоти target з м'яким укосом шириною fade.</summary>
        internal void PaintFlat(Vector2 c, Vector2 dir, float halfL, float halfW, float target, float fade, float strength)
        {
            Vector2 side = new Vector2(-dir.y, dir.x);
            fade = Mathf.Max(fade, 0.3f);
            float r = Mathf.Sqrt((halfL + fade) * (halfL + fade) + (halfW + fade) * (halfW + fade));
            ForCells(c - Vector2.one * r, c + Vector2.one * r, (i, p) =>
            {
                Vector2 q = p - c;
                float du = Mathf.Max(Mathf.Abs(Vector2.Dot(q, dir)) - halfL, 0f);
                float dv = Mathf.Max(Mathf.Abs(Vector2.Dot(q, side)) - halfW, 0f);
                float dist = Mathf.Sqrt(du * du + dv * dv);
                if (dist >= fade) return;
                AddFlat(i, target, strength * (1f - Mathf.SmoothStep(0f, 1f, dist / fade)));
            });
        }

        /// <summary>
        /// Пандус a → b: ціль висоти лінійно (з плавними кінцями) від ya до yb, поперек — рівно, укіс fade.
        /// На відміну від доріг, без обмеження перепаду: це навмисна виїмка або насип.
        /// </summary>
        internal void PaintRamp(Vector2 a, Vector2 b, float ya, float yb, float halfW, float fade, float strength)
        {
            Vector2 ab = b - a;
            float len2 = ab.sqrMagnitude;
            if (len2 < 0.25f) return;
            float reach = halfW + fade;
            ForCells(Vector2.Min(a, b) - Vector2.one * reach, Vector2.Max(a, b) + Vector2.one * reach, (i, p) =>
            {
                float t = Vector2.Dot(p - a, ab) / len2;
                if (t < -0.05f || t > 1.05f) return;
                t = Mathf.Clamp01(t);
                float dist = (a + ab * t - p).magnitude;
                if (dist > reach) return;
                float target = Mathf.Lerp(ya, yb, Mathf.SmoothStep(0f, 1f, t));
                float wAcross = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(halfW, reach, dist));
                float wAlong = 1f - Mathf.SmoothStep(0.75f, 1.05f, t);      // далекий кінець зливається із землею
                AddFlat(i, target, strength * wAcross * wAlong);
            });
        }

        /// <summary>Вирівняти коло (майданчик) до висоти target.</summary>
        internal void PaintFlatDisk(Vector2 c, float r, float target, float fade, float strength)
        {
            float R = r + Mathf.Max(fade, 0.3f);
            ForCells(c - Vector2.one * R, c + Vector2.one * R, (i, p) =>
            {
                float dist = Mathf.Max((p - c).magnitude - r, 0f);
                if (dist >= fade) return;
                AddFlat(i, target, strength * (1f - Mathf.SmoothStep(0f, 1f, dist / Mathf.Max(fade, 0.3f))));
            });
        }

        /// <summary>
        /// Дорога / стежка: висота вздовж осі згладжується (~2.5 м), поперечний профіль — рівний;
        /// grade &gt; 0 — клас покриття для шейдера (0.25 стежка, 0.6 дорога, 1 бруківка).
        /// </summary>
        internal void LineFeature(Vector2 a, Vector2 b, float width, float grade, float flat)
        {
            Vector2 ab = b - a;
            float len = ab.magnitude;
            if (len < 0.5f) return;
            int n = Mathf.Clamp(Mathf.CeilToInt(len / 0.75f) + 1, 2, 256);
            var hs = new float[n];
            for (int i = 0; i < n; i++) hs[i] = H(Vector2.Lerp(a, b, i / (float)(n - 1)));
            int win = Mathf.Max(1, Mathf.RoundToInt(2.5f / (len / (n - 1))));
            Smooth(hs, win);
            Smooth(hs, win);

            float half = width * 0.5f;
            float reach = half + 1.2f;
            Vector2 lo = Vector2.Min(a, b) - Vector2.one * reach, hi = Vector2.Max(a, b) + Vector2.one * reach;
            float inv = 1f / ab.sqrMagnitude;
            ForCells(lo, hi, (i, c) =>
            {
                float t = Mathf.Clamp01(Vector2.Dot(c - a, ab) * inv);
                float dist = (a + ab * t - c).magnitude;
                if (dist > reach) return;
                float prof = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(half * 0.6f, reach, dist));
                if (flat > 0f)
                {
                    float ft = t * (n - 1);
                    int i0 = Mathf.Min((int)ft, n - 2);
                    float target = Mathf.Lerp(hs[i0], hs[i0 + 1], ft - i0);
                    float h0 = _plan.planY[i];
                    // Лише невеликі зміни й не біля води (дорога не насипає дамбу в озеро).
                    if (Mathf.Abs(target - h0) < 1.5f && target > W(c) + 0.15f) AddFlat(i, target, flat * prof);
                }
                if (grade > 0f) _plan.road[i] = Mathf.Max(_plan.road[i], grade * Mathf.Clamp01(prof * 1.3f));
            });
        }

        private static void Smooth(float[] a, int r)
        {
            int n = a.Length;
            if (n < 3 || r < 1) return;
            var tmp = (float[])a.Clone();
            for (int i = 0; i < n; i++)
            {
                float sum = 0f; int cnt = 0;
                for (int j = Mathf.Max(0, i - r); j <= Mathf.Min(n - 1, i + r); j++) { sum += tmp[j]; cnt++; }
                a[i] = sum / cnt;
            }
        }

        /// <summary>Індекс комірки растра або -1 за межами арени.</summary>
        internal int CellIndex(Vector2 xz)
        {
            int x = Mathf.FloorToInt((xz.x - _plan.origin.x) / _plan.cell);
            int z = Mathf.FloorToInt((xz.y - _plan.origin.y) / _plan.cell);
            if (x < 0 || z < 0 || x >= _plan.res || z >= _plan.res) return -1;
            return x + z * _plan.res;
        }

        internal float TerraformedCell(int i, float h)
        {
            float w = _plan.flatW[i];
            if (w > 1e-3f && _plan.flatWsum[i] > 1e-5f) h = Mathf.Lerp(h, _plan.flatSum[i] / _plan.flatWsum[i], Mathf.Clamp01(w));
            return h + _plan.add[i];
        }

        /// <summary>Висота землі в точці після тераформу, який план уже накопичив.</summary>
        internal float Terraformed(Vector2 xz)
        {
            int i = CellIndex(xz);
            float h = H(xz);
            return i < 0 ? h : TerraformedCell(i, h);
        }

        /// <summary>Поставити модуль збірної споруди (пірс, міст, ліфт) без перевірок сліду.</summary>
        internal void PlaceModule(string id, Vector3 pos, float yaw, float scale = 1f, float occupyR = 0f) => PlaceModule(id, pos, yaw, scale, occupyR, Vector3.zero);

        internal void PlaceModule(string id, Vector3 pos, float yaw, float scale, float occupyR, Vector3 up, float scaleY = 1f)
        {
            if (string.IsNullOrEmpty(id)) return;
            _plan.objects.Add(new PlacedObject { id = id, position = pos, yaw = yaw, scale = scale, up = up, scaleY = scaleY });
            if (occupyR > 0f) Occupy(new Vector2(pos.x, pos.z), occupyR);
        }

        internal void AddNatureAt(string id, Vector3 pos, float yaw, float scale, bool keepY)
        {
            _plan.nature.Add(new PlannedNature { id = id, position = pos, yaw = yaw, scale = scale * _in.propScale, keepY = keepY });
        }

        internal void AddStub(PlacedStub stub) => _plan.stubs.Add(stub);

        internal void Feature(string name)
        {
            if (!_plan.features.Contains(name)) _plan.features.Add(name);
        }

        internal void DebugLine(Vector3 a, Vector3 b, Color c) => _plan.debugLines.Add((a, b, c));
        internal void Note(string text) { if (_plan.notes.Count < 64) _plan.notes.Add(text); }

        /// <summary>
        /// Довжина модуля (уздовж осі X простору імпорту) і в який бік від pivot він тягнеться (±1) — з габаритів у каталозі;
        /// без моделі — заміряні з FBX значення.
        /// </summary>
        internal void ModuleSpan(string id, float fallbackLen, float fallbackSign, out float len, out float sign)
        {
            var e = (object)_catalog != null ? _catalog.Get(id) : null;
            if (e != null && e.parts.Count > 0)
            {
                len = Mathf.Max(e.bounds.size.x, 0.5f);
                sign = e.bounds.center.x >= 0f ? 1f : -1f;
                return;
            }
            len = fallbackLen;
            sign = fallbackSign;
        }

        /// <summary>Глибина моделі під її півотом (−bounds.min.y у просторі імпорту), м; fallback — якщо моделі немає.</summary>
        internal float ModuleDepth(string id, float fallback)
        {
            var e = (object)_catalog != null ? _catalog.Get(id) : null;
            if (e != null && e.parts.Count > 0) return Mathf.Max(-e.bounds.min.y, 1f);
            return fallback;
        }

        /// <summary>Кут Y для PlacedObject, за якого вісь sign·X моделі (простір імпорту) дивиться у напрямку dir.</summary>
        internal float AxisYaw(Vector2 dir, float sign)
        {
            float fwd = (object)_catalog != null ? _catalog.forwardYaw : -90f;
            Vector3 v = Quaternion.Euler(0f, fwd, 0f) * new Vector3(sign, 0f, 0f);
            return Vector3.SignedAngle(v, new Vector3(dir.x, 0f, dir.y), Vector3.up);
        }

        /// <summary>Верх острова k у точці xz.</summary>
        internal float IslandTopAt(Vector2 xz, int k)
        {
            var p = new float2(xz.x, xz.y);
            return _shape.IslandTop(p, _shape.HeightNoise(p), _shape.islands[k]);
        }

        // ---- Груба карта висот і води (вузли сітки з кроком _hcell) ----
        private void BuildHeightMap()
        {
            _hres = Mathf.Clamp(Mathf.CeilToInt(_in.arena / 1f), 24, 80);
            _hcell = _in.arena / _hres;
            int n = (_hres + 1) * (_hres + 1);
            if (_hmap == null || _hmap.Length != n) { _hmap = new float[n]; _wmap = new float[n]; }
            for (int z = 0; z <= _hres; z++)
            for (int x = 0; x <= _hres; x++)
            {
                var xz = new Vector2(-_half + x * _hcell, -_half + z * _hcell);
                int i = x + z * (_hres + 1);
                _hmap[i] = H(xz);
                _wmap[i] = _waterY < -1e5f ? -1e6f : _shape.WaterLevelAt(new float2(xz.x, xz.y));
            }
        }

        private float SampleMap(float[] map, Vector2 xz)
        {
            float gx = Mathf.Clamp((xz.x + _half) / _hcell, 0f, _hres - 0.001f);
            float gz = Mathf.Clamp((xz.y + _half) / _hcell, 0f, _hres - 0.001f);
            int x0 = (int)gx, z0 = (int)gz;
            float fx = gx - x0, fz = gz - z0;
            int s = _hres + 1, i = x0 + z0 * s;
            return Mathf.Lerp(Mathf.Lerp(map[i], map[i + 1], fx), Mathf.Lerp(map[i + s], map[i + s + 1], fx), fz);
        }

        /// <summary>Швидка висота землі (груба карта, ~1 м) — для пошуку місць.</summary>
        internal float HFast(Vector2 xz) => SampleMap(_hmap, xz);
        /// <summary>Швидкий рівень води (без ставків оаз); -1e6 — води немає.</summary>
        internal float WFast(Vector2 xz) => SampleMap(_wmap, xz);
        internal float HeightMapCell => _hcell;

        // ---- Підсумок плану ----
        private void Finish()
        {
            var plan = _plan;
            int n = plan.res * plan.res;
            bool any = false;
            for (int i = 0; i < n && !any; i++) any = plan.flatW[i] > 1e-3f || Mathf.Abs(plan.add[i]) > 1e-3f;
            plan.hasTerraform = any;
            if (any)
            {
                // Рослини поселення — на землю після тераформу.
                for (int j = 0; j < plan.nature.Count; j++)
                {
                    var pn = plan.nature[j];
                    if (pn.keepY) continue;
                    pn.position.y = Terraformed(new Vector2(pn.position.x, pn.position.z)) - 0.03f;
                    plan.nature[j] = pn;
                }
                // Висота плану в растрі — після тераформу (розсіювання й шейдер порівнюють її з мешем).
                for (int i = 0; i < n; i++)
                    if (!float.IsNaN(plan.planY[i])) plan.planY[i] = TerraformedCell(i, plan.planY[i]);
            }
            plan.hasRaster = plan.active || plan.features.Count > 0 || any;
        }

        // ================================================================== вектори
        internal static Vector2 Rot(Vector2 v, float deg)
        {
            float r = deg * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
        }

        /// <summary>Кут Y (градуси), за якого перед (+Z) дивиться у напрямку dir (x, z).</summary>
        internal static float Yaw(Vector2 dir) => Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
        internal static Vector2 Dir(float yaw) { float r = yaw * Mathf.Deg2Rad; return new Vector2(Mathf.Sin(r), Mathf.Cos(r)); }
    }
}

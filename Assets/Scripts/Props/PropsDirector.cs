using System.Collections.Generic;
using Cora.Meshing;
using Cora.Shape;
using Cora.World;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Наповнює діораму. Порядок: <b>план</b> (поселення, споруди, оази, тераси, замети — до мешу, на незміненому
    /// рельєфі; його викликає DioramaMeshReactor через <see cref="ITerrainPlanner"/>) → <b>тераформ</b> (вирівняні
    /// подвір'я, дороги, тераси — у тому ж мешi) → <b>розстановка</b> (будівлі, заглушки, природа Burst-джобом
    /// по готовому мешу). План, з яким зібрано меш на екрані, береться в обробнику SceneUpdated.
    /// Додай на об'єкт діорами (поруч із DioramaMeshReactor) і признач каталог та правила.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class PropsDirector : MonoBehaviour, ITerrainPlanner
    {
        [SerializeField] private DioramaMeshReactor diorama;
        [SerializeField] private PropCatalog catalog;
        [SerializeField] private ScatterRules rules;

        [Header("LOD (частка висоти екрана)")]
        [SerializeField] private Vector3 lodThresholds = new Vector3(0.3f, 0.1f, 0.006f);
        [Tooltip("Поріг зникнення трави й квітів.")]
        [SerializeField, Range(0f, 0.05f)] private float coverCull = 0.004f;
        [SerializeField] private bool castShadows = true;
        [Tooltip("Тіні від трави й дрібного покриву. Їх найбільше (мільйони вершин), а тінь від них майже не видно — вимкнено заради FPS.")]
        [SerializeField] private bool coverShadows = false;

        [Header("Оновлення")]
        [Tooltip("Під час переходу (слайдер рухається) — не частіше, ніж раз на стільки секунд.")]
        [SerializeField, Min(0f)] private float evolvingInterval = 0.12f;
        [Tooltip("Показувати поселення під час переходу (вимкни, якщо гальмує).")]
        [SerializeField] private bool settlementsWhileEvolving = true;
        [Tooltip("Рахувати план поселення у фоновому потоці (кадр не чекає). Вимкни для налагодження плану.")]
        [SerializeField] private bool backgroundPlanning = true;
        [Tooltip("Плавна поява (Ф-33): нове виростає, зникле зменшується, незмінне стоїть на місці.")]
        [SerializeField] private bool smoothAppear = true;
        [Tooltip("Під час переходу Nature — природа досаджується поступово (на тому самому рельєфі й плані).")]
        [SerializeField] private bool natureWhileEvolving = true;

        [Header("Світло (заготовка етапу 3)")]
        [Tooltip("Глобальний множник емісії вікон (_Cora_NightFactor). Етап 3: день ≈ 0.3, ніч / печера = 1.")]
        [SerializeField, Range(0f, 1f)] private float nightFactor = 0.35f;

        [Header("Діагностика")]
        [SerializeField] private bool logStats;
        [Tooltip("Gizmos плану (виділи об'єкт): тераформ, споруди, дороги.")]
        [SerializeField] private bool planGizmos = true;

        private WorldEvaluationManager _world;
        private readonly PropInstanceRenderer _renderer = new PropInstanceRenderer();
        private BuildingSpawner _spawner;
        private StubSpawner _stubs;
        private readonly SettlementPlanner _planner = new SettlementPlanner();
        // Подвійний буфер плану: _next — щойно сплановане для збірки, що йде; _plan — для мешу на екрані.
        private SettlementPlan _plan = new SettlementPlan();
        private SettlementPlan _next = new SettlementPlan();
        private bool _nextReady;
        private bool _nextLit;
        private readonly List<PropInstance> _plannedInstances = new List<PropInstance>();
        private Material _waterMat;

        // Знімки поверхні мешу — подвійний буфер: джоб читає один, новий меш копіюється в інший,
        // тож новий меш ніколи не чекає, поки розсіювання добіжить (раніше — фриз на весь ScatterJob).
        private sealed class SurfaceSnapshot
        {
            public NativeList<float3> vertices, normals;
            public NativeList<float4> masks;
            public NativeList<Color32> colors;
            public NativeList<int> indices;
            public NativeList<float> grounds;
            public WorldShape shape;
            public GridInfo grid;

            public SurfaceSnapshot()
            {
                vertices = new NativeList<float3>(16384, Allocator.Persistent);
                normals = new NativeList<float3>(16384, Allocator.Persistent);
                masks = new NativeList<float4>(16384, Allocator.Persistent);
                colors = new NativeList<Color32>(16384, Allocator.Persistent);
                indices = new NativeList<int>(65536, Allocator.Persistent);
                grounds = new NativeList<float>(16384, Allocator.Persistent);
            }

            public void Dispose()
            {
                if (vertices.IsCreated) vertices.Dispose();
                if (normals.IsCreated) normals.Dispose();
                if (masks.IsCreated) masks.Dispose();
                if (colors.IsCreated) colors.Dispose();
                if (indices.IsCreated) indices.Dispose();
                if (grounds.IsCreated) grounds.Dispose();
            }
        }
        private SurfaceSnapshot _snapA, _snapB;
        private SurfaceSnapshot _latest;    // найновіший знімок (для наступного запуску)
        private SurfaceSnapshot _jobSnap;   // знімок, який читає джоб, що виконується
        private bool _hasSnapshot;
        private bool _jobStale;             // поки джоб рахував, прийшов новий меш

        // Буфери розсіювання (між запусками не перевиділяються).
        private NativeList<float> _cumGround, _cumCeil, _cumWall;
        private NativeList<int> _triGround, _triCeil, _triWall;
        private NativeList<int> _binStart, _binTris;
        private NativeParallelMultiHashMap<int, float3> _occupied;
        private NativeStream _cands;

        // Джоб.
        private JobHandle _handle;
        private bool _running;
        private NativeList<PropInstance> _output;
        private NativeArray<ScatterRuleData> _rules;
        private NativeArray<int2> _layerRanges;
        private NativeArray<float> _layerCaps;
        private NativeArray<float4> _rasterA;
        private NativeArray<float2> _rasterB;
        private bool _rulesDirty = true;
        private int _rulesCatalogVersion = -1;

        private bool _dirty = true;
        private float _lastRun = -10f;
        private float _arena = 40f;
        private float _jobStart;

        // Растр поселення для шейдера рельєфу.
        private Texture2D _settlementTex;
        private static readonly int SettlementTexId = Shader.PropertyToID("_Cora_SettlementTex");
        private static readonly int SettlementRectId = Shader.PropertyToID("_Cora_SettlementRect");
        private static readonly int SettlementOnId = Shader.PropertyToID("_Cora_SettlementOn");
        private Texture2D _settlementTex2;
        private static readonly int SettlementTex2Id = Shader.PropertyToID("_Cora_SettlementTex2");
        // Печерне село: свій растр стежок (R — витоптаність, G — клас дороги, A — висота дна печери).
        private Texture2D _caveSettleTex;
        private static readonly int CaveSettleTexId = Shader.PropertyToID("_Cora_CaveSettleTex");
        private static readonly int CaveSettleOnId = Shader.PropertyToID("_Cora_CaveSettleOn");
        private static readonly int NightFactorId = Shader.PropertyToID("_Cora_NightFactor");

        private static readonly ProfilerMarker s_PlanMarker = new ProfilerMarker("Cora.Props.Plan");
        private static readonly ProfilerMarker s_ApplyMarker = new ProfilerMarker("Cora.Props.Apply");
        private static readonly ProfilerMarker s_ApplyNature = new ProfilerMarker("Cora.Apply.NatureInstances");
        private static readonly ProfilerMarker s_ScatterPrep = new ProfilerMarker("Cora.Props.ScatterPrepare");
        private static readonly ProfilerMarker s_WriteTerraform = new ProfilerMarker("Cora.Props.WriteTerraform");

        /// <summary>Кількість екземплярів природи на екрані.</summary>
        public int InstanceCount => _renderer.InstanceCount;
        public SettlementPlan Plan => _plan;
        /// <summary>Живі будівлі й предмети поселення (для LightScheduler).</summary>
        public void CollectLive(List<BuildingSpawner.LiveInfo> into) => _spawner.CollectLive(into);
        /// <summary>_Cora_NightFactor задає LightScheduler (Етап 2) — тоді тут не перезаписуємо.</summary>
        public static bool NightFactorExternal;
        /// <summary>Каталог моделей (розміри будівель для ефектів погоди).</summary>
        public PropCatalog Catalog => catalog;
        /// <summary>План застосовано (будівлі розставлені) — для диму й бурульок (Cora.Weather).</summary>
        public event System.Action PlanApplied;

        private void Awake()
        {
            _spawner = new BuildingSpawner(transform);
            _stubs = new StubSpawner(transform);
            _snapA = new SurfaceSnapshot();
            _snapB = new SurfaceSnapshot();
            _output = new NativeList<PropInstance>(16384, Allocator.Persistent);
            _cumGround = new NativeList<float>(16384, Allocator.Persistent);
            _cumCeil = new NativeList<float>(2048, Allocator.Persistent);
            _cumWall = new NativeList<float>(4096, Allocator.Persistent);
            _triGround = new NativeList<int>(16384, Allocator.Persistent);
            _triCeil = new NativeList<int>(2048, Allocator.Persistent);
            _triWall = new NativeList<int>(4096, Allocator.Persistent);
            _binStart = new NativeList<int>(16384, Allocator.Persistent);
            _binTris = new NativeList<int>(65536, Allocator.Persistent);
            _occupied = new NativeParallelMultiHashMap<int, float3>(16384, Allocator.Persistent);
        }

        private void OnEnable()
        {
            if (diorama == null) diorama = DioramaMeshReactor.Instance;
            if (diorama == null) diorama = FindAnyObjectByType<DioramaMeshReactor>();
            _world = WorldEvaluationManager.Instance;
            if (diorama != null)
            {
                diorama.Planner = this;
                diorama.SceneUpdated += OnSceneUpdated;
                diorama.RequestReplan();   // план і тераформ — з наступною збіркою
            }
            ScatterRules.Changed += OnRulesChanged;
            _dirty = true;
        }

        private void OnDisable()
        {
            if (diorama != null)
            {
                diorama.SceneUpdated -= OnSceneUpdated;
                if (ReferenceEquals(diorama.Planner, this)) diorama.Planner = null;
            }
            ScatterRules.Changed -= OnRulesChanged;
            if (_subscribed != null) { _subscribed.VariablesChanged -= OnWorldVars; _subscribed = null; }
            CompleteJob(apply: false);
            WaitPlan();
        }

        private void WaitPlan()
        {
            if (_planTask == null) return;
            try { _planTask.Wait(); } catch (System.Exception) { }
            _planTask = null;
        }

        private void OnDestroy()
        {
            CompleteJob(apply: false);
            WaitPlan();
            _spawner?.Clear();
            _stubs?.Clear();
            if (_treeTex != null) Destroy(_treeTex);
            _snapA?.Dispose(); _snapB?.Dispose();
            Dispose(ref _output);
            Dispose(ref _cumGround); Dispose(ref _cumCeil); Dispose(ref _cumWall);
            Dispose(ref _triGround); Dispose(ref _triCeil); Dispose(ref _triWall);
            Dispose(ref _binStart); Dispose(ref _binTris);
            if (_occupied.IsCreated) _occupied.Dispose();
            if (_cands.IsCreated) _cands.Dispose();
            if (_rules.IsCreated) _rules.Dispose();
            if (_layerRanges.IsCreated) _layerRanges.Dispose();
            if (_layerCaps.IsCreated) _layerCaps.Dispose();
            if (_rasterA.IsCreated) _rasterA.Dispose();
            if (_rasterB.IsCreated) _rasterB.Dispose();
            if (_settlementTex != null) Destroy(_settlementTex);
            if (_settlementTex2 != null) Destroy(_settlementTex2);
            if (_caveSettleTex != null) Destroy(_caveSettleTex);
            Shader.SetGlobalFloat(CaveSettleOnId, 0f);
            _renderer.Dispose();
            Shader.SetGlobalFloat(SettlementOnId, 0f);
        }

        private static void Dispose<T>(ref NativeList<T> list) where T : unmanaged
        {
            if (list.IsCreated) list.Dispose();
        }

        // ------------------------------------------------------------------ план (до мешу)
        /// <summary>
        /// Викликає DioramaMeshReactor перед побудовою поля: план на незміненому рельєфі цієї збірки,
        /// його тераформ іде в той самий меш. Сам план застосовується в <see cref="OnSceneUpdated"/>.
        /// </summary>
        public void PlanTerrain(in WorldShape shape, GridInfo grid, NativeArray<float> grounds, TerraformRaster output)
        {
            if (!MakeInput(out SettlementInput input))
            {
                _next.Allocate(32, 40f);
                _nextReady = true;
                output.Clear();
                return;
            }
            using (s_PlanMarker.Auto())
            {
                // Джоб розсіювання читає власні копії (знімок, растри в NativeArray) — план у _next йому не заважає.
                try
                {
                    PrepareCaveGrid();
                    using (CoraTiming.Measure("Plan (sync)")) _planner.Plan(shape, grid, grounds, input, catalog, _next);
                    using (s_WriteTerraform.Auto()) _next.WriteTerraform(output, input.arena);
                }
                catch (System.Exception e)
                {
                    // План не має зупиняти збірку мешу: показуємо рельєф без плану.
                    Debug.LogException(e, this);
                    _next.Allocate(32, input.arena);
                    output.Clear();
                }
            }
            _nextReady = true;
            _nextLit = input.population > 0f;
        }

        // ---- фоновий план ----
        private System.Threading.Tasks.Task _planTask;
        private SettlementInput _planInput;

        /// <summary>
        /// План у фоновому потоці: головний потік не стоїть, поки рахується поселення (на екрані — попередня сцена).
        /// Усе, що потребує Unity API (змінні світу, текстури, тераформ-растр), — тут і в <see cref="TryEndPlanTerrain"/>.
        /// </summary>
        public bool BeginPlanTerrain(in WorldShape shape, GridInfo grid, NativeArray<float> grounds)
        {
            if (!backgroundPlanning || _planTask != null) return false;
            if (!MakeInput(out SettlementInput input)) return false;
            // Ліниві таблиці — будуємо тут, на головному потоці, щоб потік їх лише читав.
            catalog.IndexOf("__warmup__");
            PropDefaults.Get("__warmup__");
            var planner = _planner;
            var next = _next;
            var cat = catalog;
            WorldShape sh = shape;
            _planInput = input;
            PrepareCaveGrid();
            _planTask = System.Threading.Tasks.Task.Run(() =>
            {
                using (s_PlanMarker.Auto())
                using (CoraTiming.Measure("Plan (background)"))
                    planner.Plan(sh, grid, grounds, input, cat, next);
            });
            return true;
        }

        // Копія спільної сітки печери для плану: план іде у фоні, а сітку в збирачі мешу може переписати наступна збірка.
        private readonly CaveGrid _planCave = new CaveGrid();
        private readonly IslandGrid _planIslands = new IslandGrid();
        private void PrepareCaveGrid()
        {
            _planCave.CopyFrom(diorama != null ? diorama.CaveGrid : null);
            _planner.caveGridInput = _planCave;
            _planIslands.CopyFrom(diorama != null ? diorama.IslandGrid : null);
            _planner.islandGridInput = _planIslands;
        }

        public bool TryEndPlanTerrain(TerraformRaster output)
        {
            if (_planTask == null) { output.Clear(); return true; }
            if (!_planTask.IsCompleted) return false;
            var t = _planTask;
            _planTask = null;
            if (t.IsFaulted)
            {
                Debug.LogException(t.Exception != null ? (System.Exception)t.Exception.GetBaseException() : new System.Exception("plan failed"), this);
                _next.Allocate(32, _planInput.arena);
                output.Clear();
            }
            else
            {
                using (s_WriteTerraform.Auto()) _next.WriteTerraform(output, _planInput.arena);
            }
            _nextReady = true;
            _nextLit = _planInput.population > 0f;
            return true;
        }

        private bool MakeInput(out SettlementInput input)
        {
            input = default;
            if (_world == null) _world = WorldEvaluationManager.Instance;
            if (_world == null || catalog == null) return false;
            WorldVariables v = _world.Variables;
            float arena = v[WorldVars.ArenaSize];
            input = new SettlementInput
            {
                seed = Mathf.RoundToInt(v[WorldVars.Seed]),
                arena = arena,
                climate = v[ClimateVars.SurfClimate],
                humidity = v[ClimateVars.SurfHumidity],
                terrain = v[WorldVars.Terrain],
                population = v[WorldVars.Population],
                nature = v[WorldVars.Nature],
                procSnow = v[ClimateVars.SurfSnow],
                procAeolian = v[ClimateVars.SurfAeolian],
                anomaly = v[WorldVars.Anomaly],
                trueClimate = v[WorldVars.Climate],
                trueHumidity = v[WorldVars.Humidity],
                seaDry = v[ClimateVars.SeaDry],
                seaFrozen = v[ClimateVars.SeaFrozen],
                pondDry = v[ClimateVars.PondDry],
                blackSand = v[ClimateVars.BlackSand],
                caveClosed = v[ShapeVars.CaveClosed],
                verticality = v[WorldVars.Verticality],
                groundSink = v[ShapeVars.GroundSink],
                propScale = rules != null ? rules.PropScale(arena) : 1f,
            };
            if (!settlementsWhileEvolving && _world.IsEvolving) input.population = 0f;
            return true;
        }

        // ------------------------------------------------------------------ події
        /// <summary>Меш на екрані оновився (або лише план без зміни рельєфу): беремо його план і розставляємо.</summary>
        private void OnSceneUpdated()
        {
            // Не чекаємо джоб: якщо він ще рахує, новий знімок іде в інший буфер, а результат джоба
            // покажемо, щойно він добіжить (на кілька кадрів пізніше), і одразу перерахуємо під новий меш.
            if (_nextReady)
            {
                (_plan, _next) = (_next, _plan);
                _nextReady = false;
                ApplyPlan(_nextLit);
            }
            var dst = _running && ReferenceEquals(_jobSnap, _snapA) ? _snapB : _snapA;
            using (CoraTiming.Measure("Props.SurfaceSnapshot"))
            {
                if (!diorama.TryCopySurface(dst.vertices, dst.normals, dst.masks, dst.colors, dst.indices, dst.grounds)) return;
            }
            dst.shape = diorama.CurrentShape;
            dst.grid = diorama.CurrentGrid;
            _latest = dst;
            _hasSnapshot = true;
            if (_running) _jobStale = true;
            _dirty = true;
        }

        /// <summary>Будівлі, заглушки, растри для шейдера — одразу разом із мешем (природа — у Run).</summary>
        private void ApplyPlan(bool lit)
        {
            using (s_ApplyMarker.Auto())
            {
                if (catalog != null)
                {
                    _spawner.lod0 = lodThresholds.x;
                    _spawner.lod1 = lodThresholds.y;
                    using (CoraTiming.Measure("Props.Buildings")) _spawner.Apply(catalog, _plan.objects, lit);
                    using (CoraTiming.Measure("Props.Stubs")) _stubs.Apply(_plan.stubs, StubMaterial(), WaterMaterial(), catalog);
                }
                using (CoraTiming.Measure("Props.SettlementTex")) UploadSettlementTexture();
                using (CoraTiming.Measure("Props.PlannedNature")) BuildPlannedInstances();
            }
            using (CoraTiming.Measure("Props.PlanApplied (світло, бурульки)")) PlanApplied?.Invoke();
        }

        // ---------- Карта листяних дерев (для листопаду: листя падає лише біля лісу й дерев) ----------
        private const int TreeRes = 64;
        private Texture2D _treeTex;
        private float[] _treeAcc;
        private bool[] _leafyProp;
        private int _leafyCatalogCount = -1;
        private static readonly int TreeMapId = Shader.PropertyToID("_Wx_TreeMap");
        private static readonly int TreeParamsId = Shader.PropertyToID("_Wx_TreeParams");

        private bool IsLeafy(int prop)
        {
            if (catalog == null || prop < 0 || prop >= catalog.entries.Count) return false;
            if (_leafyCatalogCount != catalog.entries.Count)
            {
                _leafyCatalogCount = catalog.entries.Count;
                _leafyProp = new bool[_leafyCatalogCount];
                for (int i = 0; i < _leafyCatalogCount; i++)
                {
                    string id = catalog.entries[i].id;
                    _leafyProp[i] = id != null && id.StartsWith("tree_") && PropDefaults.Get(id).tone == ToneGroup.Leaves;
                }
            }
            return _leafyProp[prop];
        }

        private void SplatTree(Vector3 p, float half, float cellSize)
        {
            float fx = (p.x + half) / cellSize - 0.5f, fz = (p.z + half) / cellSize - 0.5f;
            int cx = Mathf.RoundToInt(fx), cz = Mathf.RoundToInt(fz);
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = cx + dx, z = cz + dz;
                if (x < 0 || z < 0 || x >= TreeRes || z >= TreeRes) continue;
                _treeAcc[x + z * TreeRes] += dx == 0 && dz == 0 ? 1f : 0.35f;
            }
        }

        /// <summary>Густота листяних дерев на сітці 64×64 (з розмиттям 3×3) — у глобальну текстуру для шейдера частинок.</summary>
        private void BakeTreeMap()
        {
            if (catalog == null) return;
            if (_treeTex == null)
            {
                _treeTex = new Texture2D(TreeRes, TreeRes, TextureFormat.RHalf, false, true)
                { name = "Cora Tree Map", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                _treeAcc = new float[TreeRes * TreeRes];
            }
            System.Array.Clear(_treeAcc, 0, _treeAcc.Length);
            float half = 0.5f * Mathf.Max(_arena, 4f), cellSize = 2f * half / TreeRes;
            for (int i = 0; i < _output.Length; i++) if (IsLeafy(_output[i].prop)) SplatTree(_output[i].position, half, cellSize);
            foreach (var pi in _plannedInstances) if (IsLeafy(pi.prop)) SplatTree(pi.position, half, cellSize);
            // Нормування: одне дерево на клітинку ≈ 0.5; ліс — 1.
            float k = Mathf.Clamp(1.2f / Mathf.Max(cellSize * cellSize, 0.01f), 0.25f, 2f);
            int covered = 0;
            var raw = _treeTex.GetPixelData<ushort>(0);
            for (int i = 0; i < _treeAcc.Length; i++)
            {
                float v = Mathf.Clamp01(_treeAcc[i] * 0.5f * k);
                if (v > 0.15f) covered++;
                raw[i] = Mathf.FloatToHalf(v);
            }
            _treeTex.Apply(false, false);
            Shader.SetGlobalTexture(TreeMapId, _treeTex);
            Shader.SetGlobalVector(TreeParamsId, new Vector4(half, 1f, covered / (float)_treeAcc.Length, 0f));
        }

        private Material StubMaterial()
        {
            if (catalog == null) return null;
            return catalog.placeholderMaterial != null ? catalog.placeholderMaterial : catalog.MaterialFor(PropKind.Building);
        }

        private Material WaterMaterial()
        {
            if (catalog != null && catalog.waterMaterial != null) return catalog.waterMaterial;
            if (_waterMat == null)
            {
                var wr = FindAnyObjectByType<WaterReactor>();
                var mr = wr != null ? wr.GetComponent<MeshRenderer>() : null;
                if (mr != null) _waterMat = mr.sharedMaterial;
            }
            return _waterMat;
        }

        private void OnRulesChanged(ScatterRules r)
        {
            if (r == rules) { _rulesDirty = true; _dirty = true; }
        }

        /// <summary>Перерахувати все (напр., після оновлення каталогу).</summary>
        [ContextMenu("Rebuild props")]
        public void Rebuild()
        {
            _rulesDirty = true;
            _spawner?.Invalidate();
            _renderer.Clear();   // каталог міг змінитись — набори інстансів створимо заново
            _dirty = true;
            if (diorama != null) diorama.RequestReplan();
        }

        // ------------------------------------------------------------------ цикл
        private static readonly WorldVar[] s_NatureVars = { WorldVars.Nature };
        private WorldEvaluationManager _subscribed;

        private void OnWorldVars(WorldVariables vars)
        {
            // Nature під час переходу: план і рельєф ті самі — досаджуємо природу на поточному знімку (кілька разів на секунду).
            if (natureWhileEvolving && _hasSnapshot && vars.AnyChanged(s_NatureVars)) _dirty = true;
        }

        private void Update()
        {
            if (_world == null) _world = WorldEvaluationManager.Instance;
            if (_world != _subscribed)
            {
                if (_subscribed != null) _subscribed.VariablesChanged -= OnWorldVars;
                _subscribed = _world;
                if (_subscribed != null) _subscribed.VariablesChanged += OnWorldVars;
            }
            if (diorama != null && diorama.Planner == null) { diorama.Planner = this; diorama.RequestReplan(); }

            if (_running && _handle.IsCompleted) CompleteJob(apply: true);

            if (!_dirty || _running) return;
            string block = BlockReason();
            if (block != null) { Warn(block); return; }
            if (_world.IsEvolving && Time.unscaledTime - _lastRun < evolvingInterval) return;
            Run();
        }

        private string _lastWarning;

        /// <summary>Чому розсіювання не може запуститися (null — може).</summary>
        private string BlockReason()
        {
            if (catalog == null) return "не призначено PropCatalog.";
            if (rules == null) return "не призначено ScatterRules.";
            if (rules.rules == null || rules.rules.Count == 0) return "ScatterRules порожні — ⋮ → Reset to defaults (або меню Cora → Create Scatter Rules).";
            if (catalog.entries.Count == 0) return "PropCatalog порожній — меню Cora → Rebuild Prop Catalog.";
            if (catalog.natureMaterial == null) return "у PropCatalog не призначено Nature Material.";
            if (_world == null) return "немає WorldEvaluationManager.";
            if (diorama == null) return "не знайдено DioramaMeshReactor.";
            if (!_hasSnapshot) return "ще немає знімка мешу (чекаю першої збірки рельєфу).";
            return null;
        }

        private void Warn(string reason)
        {
            if (reason == _lastWarning) return;
            _lastWarning = reason;
            Debug.LogWarning("[Cora] PropsDirector: " + reason, this);
        }

        private void LateUpdate()
        {
            if (!NightFactorExternal) Shader.SetGlobalFloat(NightFactorId, nightFactor);   // з Етапу 2 — LightScheduler
            float now = Time.unscaledTime;
            _spawner.animate = smoothAppear;
            _renderer.animate = smoothAppear;
            _spawner.Tick(now);
            _renderer.Tick(now);
            _renderer.thresholds = lodThresholds;
            _renderer.coverCull = coverCull;
            _renderer.castShadows = castShadows;
            _renderer.coverShadows = coverShadows;
            _renderer.layer = gameObject.layer;
            Camera cam = Camera.main;
            if (cam == null) { Warn("немає камери з тегом MainCamera — природа не малюється."); return; }
            _renderer.Draw(cam);
        }

        private void Run()
        {
            _dirty = false;
            _lastRun = Time.unscaledTime;
            WorldVariables v = _world.Variables;
            _arena = v[WorldVars.ArenaSize];
            float propScale = rules.PropScale(_arena);

            // План і будівлі вже застосовано разом із мешем (OnSceneUpdated) — тут лише природа.
            // ---------- 2. Природа (Burst, асинхронно, на всіх ядрах) ----------
            var snap = _latest;
            ScatterGlobals g;
            using (s_ScatterPrep.Auto())
            {
                PrepareRules();
                PrepareRaster();
                _output.Clear();
                g = new ScatterGlobals
                {
                    seed = (uint)Mathf.RoundToInt(v[WorldVars.Seed]) + 1u,
                    climate = v[ClimateVars.SurfClimate],
                    humidity = v[ClimateVars.SurfHumidity],
                    nature = v[WorldVars.Nature],
                    population = v[WorldVars.Population],
                    procSnow = v[ClimateVars.SurfSnow],
                    inland = v[ClimateVars.Inland],
                    caveClosed = v[ShapeVars.CaveClosed],
                    propScale = propScale,
                    densityMul = rules.densityMultiplier,
                    maxInstances = Mathf.Max(1000, rules.maxInstances - _plannedInstances.Count),
                    natureDensity = Mathf.Max(0f, rules.natureDensity.Evaluate(v[WorldVars.Nature])),
                    clearingBudget = _plan.active ? rules.StumpBudget(CountDwellings(), v[WorldVars.Nature]) : 0,
                    seaDry = v[ClimateVars.SeaDry],
                    seaFrozen = v[ClimateVars.SeaFrozen],
                };
            }
            var core = new ScatterCore
            {
                Vertices = snap.vertices.AsArray(),
                Normals = snap.normals.AsArray(),
                Masks = snap.masks.AsArray(),
                Colors = snap.colors.AsArray(),
                Indices = snap.indices.AsArray(),
                Grounds = snap.grounds.AsArray(),
                Grid = snap.grid,
                Shape = snap.shape,
                Rules = _rules,
                LayerRanges = _layerRanges,
                LayerCaps = _layerCaps,
                RasterA = _rasterA,
                RasterB = _rasterB,
                Raster = new SettlementRasterInfo
                {
                    origin = new float2(_plan.origin.x, _plan.origin.y),
                    cell = _plan.cell,
                    res = _plan.res,
                    valid = _plan.hasRaster ? 1 : 0,
                },
                G = g,
            };
            int items = _layerRanges.Length * ScatterMath.Chunks;
            if (_cands.IsCreated) _cands.Dispose();
            _cands = new NativeStream(items, Allocator.Persistent);

            JobHandle h = new ScatterClassifyJob
            {
                Vertices = core.Vertices, Normals = core.Normals, Colors = core.Colors, Indices = core.Indices,
                MinY = snap.shape.baseY + 0.3f,
                CumGround = _cumGround, CumCeil = _cumCeil, CumWall = _cumWall,
                TriGround = _triGround, TriCeil = _triCeil, TriWall = _triWall,
                BinStart = _binStart, BinTris = _binTris, Half = snap.grid.half,
            }.Schedule();
            h = new ScatterGenJob
            {
                C = core,
                CumGround = _cumGround.AsDeferredJobArray(), CumCeil = _cumCeil.AsDeferredJobArray(), CumWall = _cumWall.AsDeferredJobArray(),
                TriGround = _triGround.AsDeferredJobArray(), TriCeil = _triCeil.AsDeferredJobArray(), TriWall = _triWall.AsDeferredJobArray(),
                BinStart = _binStart.AsDeferredJobArray(), BinTris = _binTris.AsDeferredJobArray(),
                Writer = _cands.AsWriter(),
            }.Schedule(items, 1, h);
            h = new ScatterResolveJob
            {
                C = core,
                Reader = _cands.AsReader(),
                Occupied = _occupied,
                Output = _output,
            }.Schedule(h);
            _handle = h;
            _jobSnap = snap;
            _jobStale = false;
            _running = true;
            _jobStart = Time.realtimeSinceStartup;
            JobHandle.ScheduleBatchedJobs();
        }

        private void CompleteJob(bool apply)
        {
            if (!_running) return;
            using (CoraTiming.Measure("Props.ScatterJob (очікування)")) _handle.Complete();
            CoraTiming.Add("Props.ScatterJob (від запуску)", (Time.realtimeSinceStartup - _jobStart) * 1000.0);
            _running = false;
            _jobSnap = null;
            if (_cands.IsCreated) _cands.Dispose();
            // Результат для попереднього мешу теж показуємо: перехід плавний, різниця — кілька кадрів,
            // а новий запуск (уже під свіжий знімок) стартує одразу (_dirty виставив OnSceneUpdated).
            if (apply) ApplyJobResult();
            _jobStale = false;
        }

        private void ApplyJobResult()
        {
            using (s_ApplyMarker.Auto())
            {
                using (s_ApplyNature.Auto())
                using (CoraTiming.Measure("Props.NatureInstances")) _renderer.SetInstances(catalog, _output.AsArray(), _plannedInstances, _arena);
                using (CoraTiming.Measure("Props.TreeMap")) BakeTreeMap();
            }
            _lastWarning = null;
            if (logStats)
            {
                var counts = new Dictionary<int, int>();
                for (int i = 0; i < _output.Length; i++)
                {
                    int p = _output[i].prop;
                    counts.TryGetValue(p, out int c);
                    counts[p] = c + 1;
                }
                var sb = new System.Text.StringBuilder();
                foreach (var kv in counts)
                    if (kv.Key >= 0 && kv.Key < catalog.entries.Count) sb.Append(catalog.entries[kv.Key].id).Append(' ').Append(kv.Value).Append(", ");
                float nat = _world != null ? _world.Get(WorldVars.Nature) : 0f;
                Debug.Log($"[Cora] {(_jobStale ? "(для попереднього мешу) " : "")}Nature {nat:+0.00;-0.00} → природа: {_output.Length} + {_plannedInstances.Count} (поселення), будівель {_spawner.Count}, " +
                          $"{(Time.realtimeSinceStartup - _jobStart) * 1000f:F1} мс; правил {(_rules.IsCreated ? _rules.Length : 0)}; " +
                          $"стиль {_plan.style}, поселення: {_plan.active}, заглушок {_stubs.Count}, " +
                          $"фічі: {string.Join(", ", _plan.features)}; тераформ: {_plan.hasTerraform}\n" +
                          (_plan.notes.Count > 0 ? "план: " + string.Join("; ", _plan.notes) + "\n" : "") + sb);
            }
        }

        /// <summary>Житло поселення (будинки, намети, чуми) — для ліміту пеньків.</summary>
        private int CountDwellings()
        {
            int n = 0;
            foreach (var o in _plan.objects)
                if (o.id != null && (o.id.Contains("_house") || o.id == "prop_tent")) n++;
            return n;
        }

        // ------------------------------------------------------------------ підготовка даних
        private void PrepareRules()
        {
            int catalogVersion = catalog.entries.Count;
            if (!_rulesDirty && _rules.IsCreated && _rulesCatalogVersion == catalogVersion) return;
            _rulesDirty = false;
            _rulesCatalogVersion = catalogVersion;

            var sorted = new List<ScatterRuleData>();
            int layerCount = System.Enum.GetValues(typeof(ScatterLayer)).Length;
            var ranges = new int2[layerCount];
            for (int layer = 0; layer < layerCount; layer++)
            {
                int start = sorted.Count;
                foreach (var r in rules.rules)
                {
                    if (r == null || (int)r.layer != layer) continue;
                    int prop = catalog.IndexOf(r.id);
                    if (prop < 0 || catalog.entries[prop].parts.Count == 0) continue;   // моделі ще немає
                    ScatterRuleData d = ToData(r, prop, catalog.entries[prop]);
                    d.hash ^= (uint)(sorted.Count + 1) * 0x9E3779B9u;   // дублікати правил — різні плями
                    sorted.Add(d);
                }
                ranges[layer] = new int2(start, sorted.Count - start);
            }

            if (_rules.IsCreated) _rules.Dispose();
            if (_layerRanges.IsCreated) _layerRanges.Dispose();
            if (_layerCaps.IsCreated) _layerCaps.Dispose();
            _rules = new NativeArray<ScatterRuleData>(Mathf.Max(sorted.Count, 1), Allocator.Persistent);
            for (int i = 0; i < sorted.Count; i++) _rules[i] = sorted[i];
            _layerRanges = new NativeArray<int2>(ranges, Allocator.Persistent);
            _layerCaps = new NativeArray<float>(layerCount, Allocator.Persistent);
            for (int layer = 0; layer < layerCount; layer++)
            {
                // Ємність шару = сума густин його правил (усі одночасно ідеальні не бувають, тож із запасом).
                float sum = 0f;
                for (int i = 0; i < ranges[layer].y; i++) sum = Mathf.Max(sum, sorted[ranges[layer].x + i].density);
                float total = 0f;
                for (int i = 0; i < ranges[layer].y; i++) total += sorted[ranges[layer].x + i].density;
                _layerCaps[layer] = Mathf.Max(sum * 2.5f, total * 0.6f);
            }
        }

        private static ScatterRuleData ToData(ScatterRule r, int prop, PropEntry e)
        {
            float cosMax = Mathf.Cos(Mathf.Clamp(r.slope.y, 0f, 180f) * Mathf.Deg2Rad);
            float cosMin = Mathf.Cos(Mathf.Clamp(r.slope.x, 0f, 180f) * Mathf.Deg2Rad);
            return new ScatterRuleData
            {
                prop = prop,
                layer = (int)r.layer,
                where = (int)r.where,
                surfaces = (int)r.surfaces,
                cave = (int)r.cave,
                human = (int)r.human,
                seaWater = r.seaWater,
                scalesWithNature = r.scalesWithNature ? 1 : 0,
                widthFromTrees = r.widthFromTrees ? 1 : 0,
                vigor = r.vigor,
                density = r.density,
                climate = r.climate,
                humidity = r.humidity,
                nature = r.nature,
                population = r.population,
                slopeCos = new float2(Mathf.Min(cosMax, cosMin), Mathf.Max(cosMax, cosMin)),
                aboveWater = r.aboveWater,
                heightRange = r.heightRange,
                shoreBoost = r.shoreBoost,
                clusterScale = r.clusterScale,
                clusterCover = r.clusterCover,
                ruinBoost = r.ruinBoost,
                scale = r.scale,
                align = r.align,
                spacing = r.spacing,
                propRadius = e.HorizontalRadius,
                baseRadius = e.baseRadius,
                hash = (uint)(r.id.GetHashCode() * 2654435761u + (uint)r.layer),
            };
        }

        private void PrepareRaster()
        {
            int n = Mathf.Max(1, _plan.res * _plan.res);
            if (!_rasterA.IsCreated || _rasterA.Length != n)
            {
                if (_rasterA.IsCreated) _rasterA.Dispose();
                if (_rasterB.IsCreated) _rasterB.Dispose();
                _rasterA = new NativeArray<float4>(n, Allocator.Persistent);
                _rasterB = new NativeArray<float2>(n, Allocator.Persistent);
            }
            if (!_plan.hasRaster || _plan.trample == null) return;
            for (int i = 0; i < n; i++)
            {
                float py = float.IsNaN(_plan.planY[i]) ? -1e6f : _plan.planY[i];
                _rasterA[i] = new float4(_plan.trample[i], _plan.clearing[i], _plan.ruin[i], _plan.field[i]);
                _rasterB[i] = new float2(_plan.built[i], py);
            }
        }

        private void BuildPlannedInstances()
        {
            _plannedInstances.Clear();
            foreach (var p in _plan.nature)
            {
                int idx = catalog.IndexOf(p.id);
                if (idx < 0 || catalog.entries[idx].parts.Count == 0) continue;
                _plannedInstances.Add(new PropInstance
                {
                    prop = idx,
                    position = p.position,
                    rotation = quaternion.AxisAngle(new float3(0f, 1f, 0f), math.radians(p.yaw)),
                    scale = p.scale,
                    width = 1f,
                });
            }
        }

        private static byte B(float v) => (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);

        private void UploadSettlementTexture()
        {
            if (!_plan.hasRaster || _plan.trample == null)
            {
                Shader.SetGlobalFloat(SettlementOnId, 0f);
                Shader.SetGlobalFloat(CaveSettleOnId, 0f);
                return;
            }
            int res = _plan.res;
            if (_settlementTex == null || _settlementTex.width != res)
            {
                if (_settlementTex != null) Destroy(_settlementTex);
                if (_settlementTex2 != null) Destroy(_settlementTex2);
                _settlementTex = new Texture2D(res, res, TextureFormat.RGBAFloat, false, true)
                {
                    name = "Cora Settlement",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
                _settlementTex2 = new Texture2D(res, res, TextureFormat.RGBA32, false, true)
                {
                    name = "Cora Settlement 2",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
            }
            // Прямо в пам'ять текстур (без масивів Color і конвертації SetPixels).
            var raw = _settlementTex.GetPixelData<float4>(0);
            var raw2 = _settlementTex2.GetPixelData<Color32>(0);
            int n = res * res;
            for (int i = 0; i < n; i++)
            {
                float py = float.IsNaN(_plan.planY[i]) ? -1e4f : _plan.planY[i];
                // G — культура поля (код, 0 — не поле), B — напрям борозен.
                raw[i] = new float4(_plan.trample[i], _plan.field[i] > 0.5f ? _plan.crop[i] : 0f, _plan.fieldDir[i], py);
                // R — клас дороги, G — соковита трава біля води оази, B — замет, A — замет сніговий (1) / піщаний (0).
                raw2[i] = new Color32(B(_plan.road[i]), B(_plan.lush[i]), B(_plan.drift[i]), B(_plan.driftSnow[i]));
            }
            _settlementTex.Apply(false, false);
            _settlementTex2.Apply(false, false);
            Shader.SetGlobalTexture(SettlementTexId, _settlementTex);
            Shader.SetGlobalTexture(SettlementTex2Id, _settlementTex2);
            float size = _plan.cell * res;
            Shader.SetGlobalVector(SettlementRectId, new Vector4(_plan.origin.x, _plan.origin.y, 1f / size, 1f / size));
            Shader.SetGlobalFloat(SettlementOnId, 1f);
            UploadCaveTexture(res);
        }

        private void UploadCaveTexture(int res)
        {
            if (!_plan.hasCave || _plan.caveY == null)
            {
                Shader.SetGlobalFloat(CaveSettleOnId, 0f);
                return;
            }
            if (_caveSettleTex == null || _caveSettleTex.width != res)
            {
                if (_caveSettleTex != null) Destroy(_caveSettleTex);
                _caveSettleTex = new Texture2D(res, res, TextureFormat.RGBAHalf, false, true)
                {
                    name = "Cora Cave Settlement",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
            }
            var raw = _caveSettleTex.GetPixelData<ushort>(0);
            int n = res * res;
            for (int i = 0; i < n; i++)
            {
                float cy = float.IsNaN(_plan.caveY[i]) ? -1e4f : _plan.caveY[i];
                raw[i * 4 + 0] = Mathf.FloatToHalf(_plan.caveTrample[i]);
                raw[i * 4 + 1] = Mathf.FloatToHalf(_plan.caveRoad[i]);
                raw[i * 4 + 2] = Mathf.FloatToHalf(_plan.caveBuilt[i]);
                raw[i * 4 + 3] = Mathf.FloatToHalf(cy);
            }
            _caveSettleTex.Apply(false, false);
            Shader.SetGlobalTexture(CaveSettleTexId, _caveSettleTex);
            Shader.SetGlobalFloat(CaveSettleOnId, 1f);
        }

        // ------------------------------------------------------------------ налагодження
        private void OnDrawGizmosSelected()
        {
            if (!planGizmos || _plan == null || _plan.trample == null || _plan.res == 0) return;
            int res = _plan.res;
            float cell = _plan.cell;
            int stride = Mathf.Max(1, res / 96);
            for (int z = 0; z < res; z += stride)
            for (int x = 0; x < res; x += stride)
            {
                int i = x + z * res;
                if (float.IsNaN(_plan.planY[i])) continue;
                float w = _plan.flatW[i], add = _plan.add[i], road = _plan.road[i];
                if (w < 0.15f && add < 0.05f && road < 0.2f) continue;
                Gizmos.color = add >= 0.05f ? new Color(0.6f, 0.9f, 1f, 0.8f)
                             : road >= 0.2f ? new Color(1f, 0.85f, 0.3f, 0.8f)
                             : new Color(1f, 0.3f, 0.8f, Mathf.Lerp(0.2f, 0.9f, w));
                var c = new Vector3(_plan.origin.x + (x + 0.5f) * cell, _plan.planY[i] + 0.05f, _plan.origin.y + (z + 0.5f) * cell);
                Gizmos.DrawWireCube(c, new Vector3(cell * stride * 0.8f, 0.02f, cell * stride * 0.8f));
            }
            foreach (var (a, b, col) in _plan.debugLines)
            {
                Gizmos.color = col;
                Gizmos.DrawLine(a, b);
                Gizmos.DrawWireSphere(a, 0.3f);
            }
        }
    }
}

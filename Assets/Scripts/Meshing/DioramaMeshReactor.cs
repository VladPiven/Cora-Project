using System;
using Cora.Shape;
using Cora.World;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Cora.Meshing
{
    /// <summary>
    /// Генерує й оновлює меш діорами. Порядок збірки: форма → висоти стовпчиків → <b>план сцени</b>
    /// (<see cref="ITerrainPlanner"/>: поселення, споруди, оази, тераси, замети) → <b>тераформ</b> → поле → меш.
    /// Реагує на змінні форми (<see cref="ShapeVars.Geometry"/>) і на змінні плану (Population, Nature):
    /// якщо змінився лише план і його тераформ той самий — меш не перебудовується, лише <see cref="SceneUpdated"/>.
    /// Під час переходу будує меш зі зниженою роздільністю щокадрово, після — один раз у повній якості.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class DioramaMeshReactor : WorldReactor
    {
        [Header("Роздільність (комірок на сторону арени)")]
        [SerializeField, Range(32, 256)] private int fullResolution = 128;
        [SerializeField, Range(16, 128)] private int previewResolution = 64;
        [Tooltip("Обмеження кількості шарів по вертикалі (щоб висока гора на маленькій арені не роздувала сітку).")]
        [SerializeField, Range(32, 256)] private int maxVerticalSamples = 192;

        [Header("Вигляд")]
        [Tooltip("Відстань кроку для ambient occlusion у комірках.")]
        [SerializeField, Range(0.5f, 4f)] private float aoDistanceInCells = 2f;
        [Tooltip("Якщо меш виглядає 'вивернутим' (видно внутрішні грані) — увімкни.")]
        [SerializeField] private bool flipWinding;

        [Header("Плавність")]
        [Tooltip("Під час переходу, що змінює лише план (Population / Nature / Anomaly), — перепланувати не частіше, ніж раз на стільки секунд.")]
        [SerializeField, Min(0f)] private float planIntervalWhileEvolving = 0.2f;
        [Tooltip("Перепланувати поселення під час такого переходу. Вимкнено: поселення змінюється один раз у кінці — " +
                 "з плавною появою нового й зникненням старого (без «кипіння» проміжних планів).")]
        [SerializeField] private bool replanWhileEvolving = false;
        [Tooltip("Новий план змінив рельєф (подвір'я, дороги, тераси) — рельєф перетікає плавно за стільки секунд, " +
                 "а вже потім стають / зникають об'єкти. 0 — одразу.")]
        [SerializeField, Min(0f)] private float terraformMorphTime = 0.5f;

        [Header("Діагностика")]
        [SerializeField] private bool logBuildStats;

        /// <summary>Останній побудований меш діорами.</summary>
        public static DioramaMeshReactor Instance { get; private set; }

        /// <summary>
        /// Форма, що відповідає мешу на екрані (для пошуку поверхні, спавну тощо).
        /// Повертається за посиланням: для читання полів копія не потрібна. Щоб викликати методи форми багато разів,
        /// скопіюй її один раз у змінну (виклик методу через ref readonly мовчки копіює struct щоразу).
        /// </summary>
        public ref readonly WorldShape CurrentShape => ref _currentShape;

        /// <summary>Сітка, з якої побудовано меш.</summary>
        public GridInfo CurrentGrid { get; private set; }

        /// <summary>Чи є хоч один побудований меш.</summary>
        public bool HasMesh { get; private set; }
        /// <summary>Остання збірка — проміжна (кадр перетікання рельєфу або попередня якість під час зміни повзунків).</summary>
        public bool LastBuildPreview { get; private set; }

        /// <summary>
        /// Номер форми мешу на екрані: росте лише коли змінилась сама форма (змінні рельєфу), а не тераформ плану
        /// (Pop / Nature / Anomaly, перетікання). Вода й карта погоди залежать лише від форми — за ним пропускають перебудову.
        /// </summary>
        public int ShapeVersion { get; private set; }
        private int _shapeCounter, _buildShapeVersion;
        /// <summary>Друкувати в консоль часи етапів після кожної повної перебудови (для замірів; маркери профайлера — завжди).</summary>
        [Tooltip("Друкувати в консоль часи етапів перебудови (для замірів). Маркери Cora.* у профайлері є завжди.")]
        [SerializeField] private bool logTimings = false;

        /// <summary>Меш оновлено на екрані.</summary>
        public event Action MeshRebuilt;

        /// <summary>
        /// Сцена оновлена: після кожного нового мешу (одразу після <see cref="MeshRebuilt"/>) і після нового плану,
        /// що не змінив рельєф. Тут розстановка бере план, з яким зібрано меш на екрані.
        /// </summary>
        public event Action SceneUpdated;

        /// <summary>Хто планує сцену перед мешем (PropsDirector). null — без плану й тераформу.</summary>
        public ITerrainPlanner Planner { get; set; }

        private DioramaMeshBuilder _builder;
        private WorldShape _currentShape;
        private NativeReference<WorldShape> _shapeOut;   // результат BuildShapeJob
        private NativeReference<GridInfo> _gridOut;

        private static readonly ProfilerMarker s_ShapeBuildMarker = new ProfilerMarker("Cora.ShapeBuilder.Build");
        private static readonly ProfilerMarker s_UploadMarker = new ProfilerMarker("Cora.Mesh.Upload");
        private static readonly ProfilerMarker s_HeightsMarker = new ProfilerMarker("Cora.Mesh.Heights");
        private static readonly ProfilerMarker s_PlanTerrainMarker = new ProfilerMarker("Cora.Mesh.PlanTerrain");
        private static readonly ProfilerMarker s_SceneEventMarker = new ProfilerMarker("Cora.Mesh.SceneUpdatedEvent");
        private float _lastPlanTime = -10f;

        // План сцени рахується у фоновому потоці; поки він іде, на екрані — попередній меш.
        private enum PendingPlan { None, Surface, PlanOnly }
        private PendingPlan _pending;
        private GridInfo _pendingGrid;

        // Плавний перехід тераформу: старий → новий растр кількома збірками (як перехід форми), об'єкти — у кінці.
        private bool _morph;
        private float _morphStart;
        private TerraformRaster _morphFrom, _morphTo;
        private bool _buildSilent;     // збірка, що йде, — проміжна: без SceneUpdated (розстановка чекає кінця)
        private Mesh _mesh;
        private WorldEvaluationManager _world;
        private ShapeLayout _layout;
        private bool _layoutValid;
        private bool _dirty = true;
        private bool _geometryDirty = true;
        private TerraformRaster _terraform;          // растр збірки, що виконується / на екрані
        private TerraformRaster _terraformNext;      // для нового плану (подвійний буфер — поки джоби читають попередній)
        private uint _shownTerraformHash;
        private int _lastResolution;
        private float _buildStartTime;

        private static WorldVar[] s_Watched;
        protected override WorldVar[] WatchedVariables
        {
            get
            {
                if (s_Watched == null)
                {
                    s_Watched = new WorldVar[ShapeVars.Geometry.Length + 3];
                    ShapeVars.Geometry.CopyTo(s_Watched, 0);
                    s_Watched[ShapeVars.Geometry.Length] = WorldVars.Population;
                    s_Watched[ShapeVars.Geometry.Length + 1] = WorldVars.Nature;
                    s_Watched[ShapeVars.Geometry.Length + 2] = WorldVars.Anomaly;   // лише план (вигляд поверхні, AnomalyLayer)
                }
                return s_Watched;
            }
        }

        private static readonly int WaterLevelId = Shader.PropertyToID("_Cora_WaterLevel");
        private static readonly int TerrainMinId = Shader.PropertyToID("_Cora_TerrainMin");
        private static readonly int TerrainMaxId = Shader.PropertyToID("_Cora_TerrainMax");
        private static readonly int HasWaterId = Shader.PropertyToID("_Cora_HasWater");
        private static readonly int WindDirId = Shader.PropertyToID("_Cora_WindDir");
        private static readonly int WaterMapId = Shader.PropertyToID("_Cora_WaterMap");
        private static readonly int WaterMapParamsId = Shader.PropertyToID("_Cora_WaterMapParams");
        private static readonly int CaveLakeLevelId = Shader.PropertyToID("_Cora_CaveLakeLevel");
        private static readonly int CaveOpenAId = Shader.PropertyToID("_Cora_CaveOpenA");
        private static readonly int CaveOpenBId = Shader.PropertyToID("_Cora_CaveOpenB");
        private static readonly int CaveOpenCountId = Shader.PropertyToID("_Cora_CaveOpenCount");
        private static readonly Vector4[] s_OpenA = new Vector4[4], s_OpenB = new Vector4[4];
        private static readonly int CaveBoundId = Shader.PropertyToID("_Cora_CaveBound");
        private static readonly int CaveCeilId = Shader.PropertyToID("_Cora_CaveCeilY");
        private const int WaterMapSize = 64;
        private Texture2D _waterMap;
        private float[] _waterMapPixels;

        private void Awake()
        {
            Instance = this;
            _builder = new DioramaMeshBuilder();
            _shapeOut = new NativeReference<WorldShape>(Allocator.Persistent);
            _gridOut = new NativeReference<GridInfo>(Allocator.Persistent);
            _terraform = new TerraformRaster();
            _terraformNext = new TerraformRaster();
            _morphFrom = new TerraformRaster();
            _morphTo = new TerraformRaster();
            _mesh = new Mesh { name = "Cora Diorama" };
            _mesh.MarkDynamic();
            GetComponent<MeshFilter>().sharedMesh = _mesh;
        }

        protected override void OnEnable()
        {
            _world = WorldEvaluationManager.Instance;
            base.OnEnable();
            _dirty = true;
        }

        protected override void OnDisable()
        {
            // Матеріал спільний (ассет) — повертаємо звичайне відсікання, щоб «розріз» не лишився в ассеті після Play.
            if (_mr != null && _mr.sharedMaterial != null && _mr.sharedMaterial.HasProperty(CullId)) _mr.sharedMaterial.SetFloat(CullId, 2f);
            _cullSet = -1f;
            base.OnDisable();
            // Фоновий план читає висоти збірки — дочекаймося його, перш ніж їх звільняти.
            if (_pending != PendingPlan.None && Planner != null)
                while (!Planner.TryEndPlanTerrain(_terraformNext)) System.Threading.Thread.Sleep(1);
            _pending = PendingPlan.None;
            _morph = false;
            _buildSilent = false;
            _builder?.CompleteImmediately();
        }

        private void OnDestroy()
        {
            _builder?.Dispose();
            _terraform?.Dispose();
            _terraformNext?.Dispose();
            _morphFrom?.Dispose();
            _morphTo?.Dispose();
            if (_shapeOut.IsCreated) _shapeOut.Dispose();
            if (_gridOut.IsCreated) _gridOut.Dispose();
            if (_mesh != null) Destroy(_mesh);
            if (_waterMap != null) Destroy(_waterMap);
            if (Instance == this) Instance = null;
        }

        protected override void OnWorldChanged(WorldVariables vars)
        {
            _dirty = true;
            if (vars.AnyChanged(ShapeVars.Geometry)) _geometryDirty = true;
        }

        /// <summary>Перепланувати сцену (напр., оновився каталог моделей). Меш — лише якщо зміниться тераформ.</summary>
        public void RequestReplan() => _dirty = true;

        private void Update()
        {
            if (_world == null) _world = WorldEvaluationManager.Instance;
            if (_world == null) return;
            UpdateCutaway();
            CoraTiming.Log = logTimings;

            TryApplyFinishedBuild();
            if (_pending != PendingPlan.None) { PollPlan(); return; }
            if (_morph) { if (!_builder.IsRunning) MorphStep(); return; }
            if (_builder.IsRunning || !_dirty) return;

            ScheduleBuild();
        }

        // Печера в розрізі (V → −1, зовнішня поверхня розчиняється): терену потрібні й зворотні грані —
        // шейдер малює з них лише «зріз» стінок печери біля силуету (кільця жеоди), решту відкидає.
        private static readonly int CullId = Shader.PropertyToID("_Cull");
        private MeshRenderer _mr;
        private float _cullSet = -1f;

        private void UpdateCutaway()
        {
            if (_mr == null) _mr = GetComponent<MeshRenderer>();
            var mat = _mr != null ? _mr.sharedMaterial : null;
            if (mat == null || !mat.HasProperty(CullId)) return;
            float v = _world.Get(WorldVars.Verticality);
            float want = -v > 0.79f ? 0f : 2f;   // Off / Back (UnityEngine.Rendering.CullMode)
            if (Mathf.Approximately(want, _cullSet)) return;
            _cullSet = want;
            mat.SetFloat(CullId, want);
        }

        private void LateUpdate()
        {
            // Дрібні (preview) збірки часто встигають за кадр — показуємо їх без затримки.
            if (_pending != PendingPlan.None) PollPlan();
            TryApplyFinishedBuild();
        }

        /// <summary>Фоновий план готовий — далі як раніше: тераформ → поле → меш (або лише розстановка).</summary>
        private void PollPlan()
        {
            if (Planner == null) { _pending = PendingPlan.None; _terraformNext.Clear(); }
            else if (!Planner.TryEndPlanTerrain(_terraformNext)) return;
            var kind = _pending;
            _pending = PendingPlan.None;
            _terraformNext.ComputeHash();
            if (kind == PendingPlan.PlanOnly)
            {
                if (_terraformNext.hash == _shownTerraformHash)
                {
                    SwapTerraform();
                    using (s_SceneEventMarker.Auto()) SceneUpdated?.Invoke();   // рельєф той самий — лише розстановка
                    return;
                }
                if (terraformMorphTime > 0.01f && HasMesh && BeginMorph())
                {
                    MorphStep();
                    return;
                }
                SwapTerraform();
                _buildStartTime = Time.realtimeSinceStartup;
                using (s_HeightsMarker.Auto()) _builder.RunHeights(_currentShape, _pendingGrid, false);
                _builder.ScheduleSurface(flipWinding, _pendingGrid.cell * aoDistanceInCells, _terraform);
                return;
            }
            SwapTerraform();
            _builder.ScheduleSurface(flipWinding, _pendingGrid.cell * aoDistanceInCells, _terraform);
        }

        private void TryApplyFinishedBuild()
        {
            using (s_UploadMarker.Auto())
            {
                if (!_builder.TryComplete(_mesh)) return;
            }

            _currentShape = _builder.Shape;
            CurrentGrid = _builder.Grid;
            HasMesh = true;
            ShapeVersion = _buildShapeVersion;

            if (logBuildStats)
            {
                Debug.Log($"[Cora] Меш {_lastResolution}: {_builder.VertexCount} верш., {_builder.TriangleCount} трик., " +
                          $"сітка {CurrentGrid.nx}×{CurrentGrid.ny}×{CurrentGrid.nz}, " +
                          $"{(Time.realtimeSinceStartup - _buildStartTime) * 1000f:F1} мс (з урахуванням кадрів очікування)");
            }

            // Глобальні параметри, яких немає серед змінних світу (бо їх рахує форма, а не evaluator).
            Shader.SetGlobalFloat(WaterLevelId, _currentShape.waterLevel);
            Shader.SetGlobalFloat(TerrainMinId, _currentShape.terrainMin);
            Shader.SetGlobalFloat(TerrainMaxId, _currentShape.terrainMax);
            Shader.SetGlobalFloat(HasWaterId, _currentShape.hasWater);   // озера або море
            Shader.SetGlobalVector(WindDirId, new Vector4(_currentShape.windDir.x, _currentShape.windDir.y, 0f, 0f));
            UpdateWaterMap();
            // Печера має власну воду: підводний відтінок у ній — за рівнем підземного озера, а не зовнішнього.
            bool cave = _currentShape.hallStrength > 0.05f && _currentShape.caveBoundRadius > 0.1f;
            bool caveWater = cave && _currentShape.caveLake > 0.01f && _currentShape.caveLakeLevel > -1e5f;
            Shader.SetGlobalFloat(CaveLakeLevelId, caveWater ? _currentShape.caveLakeLevel : -1e6f);
            float3 cb = _currentShape.caveBoundCenter;
            Shader.SetGlobalVector(CaveBoundId, cave ? new Vector4(cb.x, cb.y, cb.z, _currentShape.caveBoundRadius) : Vector4.zero);
            Shader.SetGlobalFloat(CaveCeilId, cave ? _currentShape.hallCenter.y + _currentShape.hallRadii.y : -1e6f);
            // Навмисні отвори печери (вхід, шахта) — лише крізь них у печеру заходить світло ззовні (CoraCaveLight).
            int no = 0;
            if (cave)
                for (int k = 0; k < _currentShape.caveOpenings.Length && no < 4; k++)
                {
                    var c = _currentShape.caveOpenings[k];
                    s_OpenA[no] = new Vector4(c.a.x, c.a.y, c.a.z, c.r);
                    s_OpenB[no] = new Vector4(c.b.x, c.b.y, c.b.z, 0f);
                    no++;
                }
            Shader.SetGlobalVectorArray(CaveOpenAId, s_OpenA);
            Shader.SetGlobalVectorArray(CaveOpenBId, s_OpenB);
            Shader.SetGlobalFloat(CaveOpenCountId, no);

            _shownTerraformHash = _terraform.hash;
            bool silent = _buildSilent;
            _buildSilent = false;
            LastBuildPreview = silent || _lastResolution != fullResolution;
            using (s_SceneEventMarker.Auto())
            {
                using (CoraTiming.Measure("Event.MeshRebuilt (вода, водоспади…)")) MeshRebuilt?.Invoke();
                if (!silent) using (CoraTiming.Measure("Event.SceneUpdated (розстановка, погода…)")) SceneUpdated?.Invoke();
            }
            CoraTiming.Add("Mesh.Jobs (від запуску до готовності)", (Time.realtimeSinceStartup - _buildStartTime) * 1000.0);
            if (!silent && _lastResolution == fullResolution && logTimings)
            {
                string rep = CoraTiming.Flush();
                if (rep != null)
                    Debug.Log($"[Cora] Перебудова (меш {_builder.VertexCount} верш., сітка {CurrentGrid.nx}×{CurrentGrid.ny}×{CurrentGrid.nz}, " +
                              $"подушок {(_terraform != null ? _terraform.padCount : 0)}, печера {(CaveGrid != null && CaveGrid.valid ? CaveGrid.n + "²" : "—")}):{rep}");
            }
            if (silent) return;   // проміжний кадр перетікання тераформу

            // Перехід завершився, а на екрані попередня якість — добудовуємо повну.
            if (!_world.IsEvolving && _lastResolution != fullResolution) _dirty = true;
        }

        private void ScheduleBuild()
        {
            _dirty = false;
            WorldVariables vars = _world.Variables;
            int resolution = _world.IsEvolving ? previewResolution : fullResolution;
            // Змінився лише план (Pop / Nature / Anomaly) — рельєф той самий, тож і роздільність та сама.
            // (Раніше перехід Pop опускав роздільність до попередньої: меш і план перебудовувались на грубішій сітці —
            //  села й природа «стрибали», ніби інший сід, а в кінці поверталися.)
            if (!_geometryDirty && HasMesh) resolution = _lastResolution;

            // ---- Змінився лише план (Population / Nature / Anomaly), форма та сама: план на висотах мешу, що на екрані ----
            if (!_geometryDirty && HasMesh && resolution == _lastResolution && Planner != null &&
                _builder.TryGetGroundCache(out NativeArray<float> shownGrounds, out GridInfo shownGrid))
            {
                // Плавний перехід лише плану: не щокадру, а кілька разів на секунду (у кінці переходу — обов'язково).
                if (_world.IsEvolving && (!replanWhileEvolving || Time.unscaledTime - _lastPlanTime < planIntervalWhileEvolving))
                {
                    _dirty = true;
                    return;
                }
                _lastPlanTime = Time.unscaledTime;
                if (Planner.BeginPlanTerrain(_currentShape, shownGrid, shownGrounds))
                {
                    _pending = PendingPlan.PlanOnly;
                    _pendingGrid = shownGrid;
                    return;
                }
                using (s_PlanTerrainMarker.Auto()) Planner.PlanTerrain(_currentShape, shownGrid, shownGrounds, _terraformNext);
                _terraformNext.ComputeHash();
                if (_terraformNext.hash == _shownTerraformHash)
                {
                    SwapTerraform();
                    SceneUpdated?.Invoke();   // рельєф той самий — лише розстановка
                    return;
                }
                // Тераформ інший — збираємо меш заново з тією ж формою.
                SwapTerraform();
                _buildStartTime = Time.realtimeSinceStartup;
                using (s_HeightsMarker.Auto()) _builder.RunHeights(_currentShape, shownGrid, false);
                _builder.ScheduleSurface(flipWinding, shownGrid.cell * aoDistanceInCells, _terraform);
                return;
            }
            _geometryDirty = false;
            _buildShapeVersion = ++_shapeCounter;   // нова форма (вода, карта погоди — перебудувати)

            int seed = Mathf.RoundToInt(vars[WorldVars.Seed]);
            if (!_layoutValid || _layout.seed != seed)
            {
                _layout = ShapeLayout.Generate(seed);
                _layoutValid = true;
            }

            // Збірка форми в Burst (синхронно, на цьому ж потоці).
            WorldShape shape;
            GridInfo grid;
            using (s_ShapeBuildMarker.Auto())
            {
                new BuildShapeJob
                {
                    Inputs = ShapeInputs.From(vars),
                    Layout = _layout,
                    Resolution = resolution,
                    MaxVerticalSamples = maxVerticalSamples,
                    Shape = _shapeOut,
                    Grid = _gridOut,
                }.Run();
                shape = _shapeOut.Value;
                grid = _gridOut.Value;
            }

            _lastResolution = resolution;
            _buildStartTime = Time.realtimeSinceStartup;

            // Висоти стовпчиків → план сцени (на незміненому рельєфі) → тераформ і меш.
            using (s_HeightsMarker.Auto()) _builder.RunHeights(shape, grid, resolution == fullResolution);   // сітки печери й островів — лише для повної збірки (план і водоспади прев'ю не беруть)
            if (Planner != null && _builder.TryGetGroundCache(out NativeArray<float> grounds, out GridInfo g2))
            {
                _lastPlanTime = Time.unscaledTime;
                if (Planner.BeginPlanTerrain(shape, g2, grounds))
                {
                    _pending = PendingPlan.Surface;
                    _pendingGrid = grid;
                    return;
                }
                using (s_PlanTerrainMarker.Auto()) Planner.PlanTerrain(shape, g2, grounds, _terraformNext);
                _terraformNext.ComputeHash();
            }
            else _terraformNext.Clear();
            SwapTerraform();
            _builder.ScheduleSurface(flipWinding, grid.cell * aoDistanceInCells, _terraform);
        }

        /// <summary>Запам'ятати старий (на екрані) і новий растри для перетікання. false — перетікати нічого / різні сітки.</summary>
        private WorldShape _morphShape;
        private GridInfo _morphGrid;
        private bool _morphShapeOk;

        private bool BeginMorph()
        {
            _morphShapeOk = false;
            bool fromOk = !_terraform.IsEmpty && _terraform.data.IsCreated;
            bool toOk = !_terraformNext.IsEmpty && _terraformNext.data.IsCreated;
            if (!fromOk && !toOk) return false;
            if (fromOk && toOk && _terraform.info.res != _terraformNext.info.res) return false;
            CopyRaster(_terraform, _morphFrom);
            CopyRaster(_terraformNext, _morphTo);
            _morph = true;
            _morphStart = Time.unscaledTime;
            return true;
        }

        private static void CopyRaster(TerraformRaster src, TerraformRaster dst)
        {
            if (src.IsEmpty || !src.data.IsCreated) { dst.Clear(); dst.CopyExtrasFrom(src); return; }
            float arena = src.info.cell * src.info.res;
            dst.Allocate(src.info.res, arena);
            NativeArray<float4>.Copy(src.data, dst.data, src.info.res * src.info.res);
            dst.info = src.info;
            dst.hash = src.hash;
            dst.CopyExtrasFrom(src);
        }

        /// <summary>Одна збірка перетікання: растр = lerp(старий, новий, k); остання — у повній якості й з SceneUpdated.</summary>
        private void MorphStep()
        {
            float k = Mathf.Clamp01((Time.unscaledTime - _morphStart) / Mathf.Max(terraformMorphTime, 0.01f));
            bool final = k >= 1f;
            var a = _morphFrom; var b = _morphTo;
            var refR = !b.IsEmpty ? b : a;
            int res = refR.info.res;
            if (final)
            {
                CopyRaster(_morphTo, _terraformNext);
                _terraformNext.ComputeHash();
            }
            else
            {
                float arena = refR.info.cell * res;
                _terraformNext.Allocate(res, arena);
                float kk = Mathf.SmoothStep(0f, 1f, k);
                var d = _terraformNext.data;
                for (int i = 0; i < res * res; i++)
                {
                    float4 va = a.IsEmpty ? float4.zero : a.data[i];
                    float4 vb = b.IsEmpty ? float4.zero : b.data[i];
                    d[i] = math.lerp(va, vb, kk);
                }
                _terraformNext.info = refR.info;
                _terraformNext.info.valid = 1;
                _terraformNext.CopyExtrasFrom(b);   // подушки під двори — одразу нові (їх не перетікаємо)
                _terraformNext.ComputeHash();
            }
            SwapTerraform();
            int resolution = final ? fullResolution : previewResolution;
            // Форма під час перетікання та сама (змінюється лише тераформ): прев'ю-форму будуємо раз на перетікання.
            WorldShape shape; GridInfo grid;
            if (!final && _morphShapeOk) { shape = _morphShape; grid = _morphGrid; }
            else
            {
                using (CoraTiming.Measure("Mesh.ShapeBuild"))
                    if (!BuildShape(resolution, out shape, out grid)) { _morph = false; return; }
                if (!final) { _morphShape = shape; _morphGrid = grid; _morphShapeOk = true; }
            }
            _lastResolution = resolution;
            _buildStartTime = Time.realtimeSinceStartup;
            using (s_HeightsMarker.Auto()) _builder.RunHeights(shape, grid, false);   // сітка печери — та сама
            _buildSilent = !final;
            _builder.ScheduleSurface(flipWinding, grid.cell * aoDistanceInCells, _terraform);
            if (final) _morph = false;
        }

        /// <summary>Форма для поточних змінних світу в заданій роздільності (Burst, синхронно).</summary>
        private bool BuildShape(int resolution, out WorldShape shape, out GridInfo grid)
        {
            WorldVariables vars = _world.Variables;
            int seed = Mathf.RoundToInt(vars[WorldVars.Seed]);
            if (!_layoutValid || _layout.seed != seed)
            {
                _layout = ShapeLayout.Generate(seed);
                _layoutValid = true;
            }
            using (s_ShapeBuildMarker.Auto())
            {
                new BuildShapeJob
                {
                    Inputs = ShapeInputs.From(vars),
                    Layout = _layout,
                    Resolution = resolution,
                    MaxVerticalSamples = maxVerticalSamples,
                    Shape = _shapeOut,
                    Grid = _gridOut,
                }.Run();
                shape = _shapeOut.Value;
                grid = _gridOut.Value;
            }
            return true;
        }

        private void SwapTerraform()
        {
            (_terraform, _terraformNext) = (_terraformNext, _terraform);
        }

        /// <summary>Тераформ мешу на екрані (для розстановки: висота землі після змін).</summary>
        public TerraformRaster CurrentTerraform => _terraform;

        /// <summary>Дно й стеля печери форми останньої збірки висот (спільні для плану й водоспадів; головний потік).</summary>
        public CaveGrid CaveGrid => _builder != null ? _builder.Cave : null;
        /// <summary>Верхи літаючих островів форми останньої збірки висот (головний потік).</summary>
        public IslandGrid IslandGrid => _builder != null ? _builder.Islands : null;

        /// <summary>
        /// Карта рівня води для шейдерів (_Cora_WaterMap): у річці каньйону вода похила, тож один _Cora_WaterLevel
        /// не підходить — підводний відтінок і мокрий берег беруть рівень у точці. Без річки карта вимкнена (y = 0).
        /// </summary>
        private void UpdateWaterMap()
        {
            float half = _currentShape.half;
            if (_currentShape.riverActive < 0.5f)
            {
                if (_waterMap == null) Shader.SetGlobalTexture(WaterMapId, Texture2D.blackTexture);
                Shader.SetGlobalVector(WaterMapParamsId, new Vector4(half, 0f, 0f, 0f));
                return;
            }
            if (_waterMap == null)
            {
                _waterMap = new Texture2D(WaterMapSize, WaterMapSize, TextureFormat.RFloat, false, true)
                {
                    name = "Cora Water Map",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
                _waterMapPixels = new float[WaterMapSize * WaterMapSize];
            }
            for (int z = 0; z < WaterMapSize; z++)
            for (int x = 0; x < WaterMapSize; x++)
            {
                // Центри текселів: uv = xz / (2·half) + 0.5.
                float2 xz = (new float2(x, z) + 0.5f) / WaterMapSize * (2f * half) - half;
                _waterMapPixels[x + z * WaterMapSize] = _currentShape.WaterLevelAt(xz);
            }
            _waterMap.SetPixelData(_waterMapPixels, 0);
            _waterMap.Apply(false);
            Shader.SetGlobalTexture(WaterMapId, _waterMap);
            Shader.SetGlobalVector(WaterMapParamsId, new Vector4(half, 1f, 0f, 0f));
        }

        /// <summary>Висота поверхні в точці xz з останньої збірки (валідно в обробнику <see cref="MeshRebuilt"/>).</summary>
        public bool TrySampleGround(float2 xz, out float height) => _builder.TrySampleGround(xz, out height);

        /// <summary>Висота землі як на меші — з тераформом плану (валідно в обробнику <see cref="MeshRebuilt"/>).</summary>
        public bool TrySampleSurfaceGround(float2 xz, out float height) => _builder.TrySampleSurfaceGround(xz, out height);

        /// <summary>Базові висоти землі з останньої збірки — для Burst-джобів (валідно в обробнику <see cref="MeshRebuilt"/>).</summary>
        public bool TryGetGroundCache(out NativeArray<float> grounds, out GridInfo grid) => _builder.TryGetGroundCache(out grounds, out grid);
        public bool TryGetSurfaceGrounds(out NativeArray<float> grounds, out GridInfo grid) => _builder.TryGetSurfaceGrounds(out grounds, out grid);

        /// <summary>
        /// Копія поверхні останнього мешу та базових висот землі (валідно в обробнику <see cref="MeshRebuilt"/>).
        /// Використовує PropsDirector для розсіювання природи.
        /// </summary>
        public bool TryCopySurface(NativeList<float3> vertices, NativeList<float3> normals, NativeList<float4> masks,
                                   NativeList<Color32> colors, NativeList<int> indices, NativeList<float> grounds) =>
            _builder.TryCopySurface(vertices, normals, masks, colors, indices, grounds);

        /// <summary>Примусово перебудувати меш у повній якості.</summary>
        [ContextMenu("Rebuild")]
        public void Rebuild() => _dirty = true;
    }
}

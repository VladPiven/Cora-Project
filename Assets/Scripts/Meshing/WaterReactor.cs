using System.Collections.Generic;
using Cora.Shape;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Cora.Meshing
{
    /// <summary>
    /// Будує воду діорами після кожної перебудови рельєфу:
    /// • поверхню води (озеро / море / океан — рівно; річка в каньйоні — похило, за дном);
    /// • бічні грані на стінках зрізу — у розрізі видно товщу води над дном;
    /// • поверхню підземного озера в печері. Печера, з'єднана з морем (грот), — одна поверхня з морем.
    /// UV0.x: 0 — поверхня, 1 / 2 — верхній / нижній край бічної грані, 3 — бічна грань печерного озера (для шейдера Cora/Water).
    /// Найдорожче (поле печери для підземного озера) рахують Burst-джоби на робочих потоках.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class WaterReactor : MonoBehaviour
    {
        [SerializeField] private DioramaMeshReactor diorama;
        [Tooltip("Бажаний крок сітки поверхні, м (густа сітка — для похилої річки й майбутніх хвиль).")]
        [SerializeField, Range(0.25f, 4f)] private float surfaceCell = 0.6f;
        [Tooltip("Межі кількості клітинок сітки поверхні вздовж сторони арени.")]
        [SerializeField] private Vector2Int surfaceResolutionRange = new Vector2Int(48, 192);
        [Tooltip("Точок уздовж кожної стінки зрізу.")]
        [SerializeField, Range(16, 160)] private int edgeSamples = 96;
        [Tooltip("Сітка підземного озера (чим більше — тим точніше край води під стінки печери).")]
        [SerializeField, Range(16, 160)] private int caveLakeResolution = 96;

        private Mesh _mesh;
        private MeshRenderer _renderer;
        private readonly List<Vector3> _vertices = new List<Vector3>(4096);
        private readonly List<Vector3> _normals = new List<Vector3>(4096);
        private readonly List<Vector2> _uvs = new List<Vector2>(4096);
        private readonly List<int> _indices = new List<int>(8192);
        /// <summary>UV1 вершин: відстань до берега, напрям від берега, вага накату (шейдер Cora/Water).</summary>
        private readonly List<Vector4> _shore = new List<Vector4>(4096);
        /// <summary>
        /// UV2: xy — напрям × швидкість течії річки, м/с (шейдер Cora/Water; 0 — стояча вода);
        /// zw — координати вздовж русла (м, униз за течією) і поперек (м від осі) для смуг течії.
        /// </summary>
        private readonly List<Vector4> _flow = new List<Vector4>(4096);
        private int _surfStart = -1, _surfCount;

        // Одна копія форми на перебудову (звертання до CurrentShape у кожній точці копіювало б ~6.7 КБ щоразу).
        private WorldShape _s;

        private static readonly ProfilerMarker s_RebuildMarker = new ProfilerMarker("Cora.Water.Rebuild");

        private void Awake()
        {
            _renderer = GetComponent<MeshRenderer>();
            _mesh = new Mesh { name = "Cora Water" };
            _mesh.MarkDynamic();
            GetComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer.enabled = false;
            // Водоспади (Пакет 3, Етап 3) — окремий меш і шейдер; дочірній об'єкт у світових координатах.
            if (GetComponentInChildren<WaterfallBuilder>(true) == null)
            {
                var go = new GameObject("Cora Waterfalls");
                go.transform.SetParent(transform, false);
                go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                go.AddComponent<MeshFilter>();
                go.AddComponent<MeshRenderer>();
                go.AddComponent<WaterfallBuilder>();
            }
        }

        private void OnEnable()
        {
            if (diorama == null) diorama = DioramaMeshReactor.Instance;
            if (diorama == null) diorama = FindAnyObjectByType<DioramaMeshReactor>();
            if (diorama == null) return;
            diorama.MeshRebuilt += Rebuild;
            if (diorama.HasMesh) Rebuild();
        }

        private void OnDisable()
        {
            if (diorama != null) diorama.MeshRebuilt -= Rebuild;
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
            if (_shoreTex != null) Destroy(_shoreTex);
            if (_sprayMesh != null) Destroy(_sprayMesh);
            if (_sprayMat != null) Destroy(_sprayMat);
        }

        private int _builtShape = -1;

        private void Rebuild()
        {
            // Вода залежить лише від форми: зміна плану (Pop / Nature / Anomaly) і перетікання тераформу її не змінюють.
            if (diorama.ShapeVersion == _builtShape && _builtShape >= 0) return;
            _builtShape = diorama.ShapeVersion;
            using (CoraTiming.Measure("Water"))
            using (s_RebuildMarker.Auto())
            {
                _s = diorama.CurrentShape;
                bool sea = _s.hasWater > 0.01f;
                bool caveLake = _s.caveLake > 0.01f && _s.hallStrength > 0.3f && _s.caveLakeLevel > -1e5f;   // озеро від вологості або затоплення морем

                _vertices.Clear(); _normals.Clear(); _uvs.Clear(); _indices.Clear(); _shore.Clear(); _flow.Clear();
                _surfStart = -1; _surfCount = 0;
                Shader.SetGlobalVector(ShoreParamsId, Vector4.zero);   // поле накату — заново (якщо моря немає — без накату)
                _cliffs.Clear(); _cliffDir.Clear(); _cliffProp.Clear(); _cliffRun.Clear();

                // Печера з'єднана з морем (ShapeBuilder ставить рівень озера рівно на рівень моря) — вода в ній
                // стає частиною поверхні моря; окрема площина лише для замкненого озера.
                bool merged = _s.hasWater > 0.01f && caveLake && Mathf.Abs(_s.caveLakeLevel - _s.waterLevel) < 1e-3f;
                if (sea)
                {
                    using (CoraTiming.Measure("Water.Surface")) BuildSurface(merged);
                    using (CoraTiming.Measure("Water.Sides")) BuildSides();
                }
                using (CoraTiming.Measure("Water.CaveLake+Stream"))
                {
                    if (caveLake) BuildCaveLake(!merged);
                    if (_s.caveStream > 0.5f && _s.caveStreamPath.Length >= 2) BuildCaveStream();
                }

                _renderer.enabled = _vertices.Count > 0;
                _mesh.Clear();
                if (_vertices.Count == 0) return;

                using (CoraTiming.Measure("Water.RiverFlow (Burst)")) RiverFlow();
                using (CoraTiming.Measure("Water.MeshUpload"))
                {
                    _mesh.indexFormat = _vertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                    _mesh.SetVertices(_vertices);
                    _mesh.SetNormals(_normals);
                    _mesh.SetUVs(0, _uvs);
                    while (_shore.Count < _vertices.Count) _shore.Add(Vector4.zero);   // решта вершин — без накату
                    _mesh.SetUVs(1, _shore);
                    _mesh.SetUVs(2, _flow);
                    _mesh.SetTriangles(_indices, 0, false);
                    float hb = _s.half + 1f;
                    _mesh.bounds = new Bounds(Vector3.zero, new Vector3(2f * hb, 600f, 2f * hb));   // межі відомі: не перебирати вершини
                }
            }
        }

        // ---------- Поверхня ----------

        private void BuildSurface(bool merged)
        {
            // Поверхня — сітка, у кожному вузлі свій рівень (у річці каньйону вода похила, море — рівне).
            // Клітинка потрібна там, де під нею вода: хоч один кут над землею, що нижче рівня (край ховається
            // під берегом). Під горами (і в печерах під ними) площини немає — інакше вона просвічує крізь порожнини.
            float half = _s.half;
            float sea = _s.waterLevel;
            int n = Mathf.Clamp(Mathf.CeilToInt(2f * half / surfaceCell), surfaceResolutionRange.x, surfaceResolutionRange.y);
            float cell = 2f * half / n;
            int stride = n + 1;
            int count = stride * stride;
            // Землі ще немає (меш не готовий) — воду будуємо, коли з'явиться (WaterReactor слухає MeshRebuilt).
            bool hasGround = diorama.TryGetGroundCache(out NativeArray<float> grounds, out GridInfo grid);
            if (!hasGround) return;
            // Рівень і "чи під водою" у кожному вузлі — у Burst на робочих потоках (вузлів до ~37 тис.).
            var levels = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var under = new NativeArray<byte>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var groundAt = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            new SeaSurfaceJob
            {
                Shape = _s, Grid = grid, Grounds = grounds, HasGround = hasGround,
                Lo = new float2(-half, -half), Step = new float2(cell, cell), Stride = stride,
                Levels = levels, Under = under, Ground = groundAt,
            }.Schedule(count, 128).Complete();

            // Печера біля берега на рівні моря: dist < 0 — порожнина під сушею.
            // Замкнене озеро (інший рівень) — клітинки моря, що заходять у порожнину, прибираємо (там своя вода);
            // з'єднана з морем — навпаки, порожнина теж стає морем.
            NativeArray<float> cave = default;
            NativeArray<float> drape = default;
            float tol = cell * 0.6f;
            bool hasCave = _s.hallStrength > 0.05f && _s.caveBoundRadius > 0.1f
                           && math.abs(_s.caveBoundCenter.y - sea) < _s.caveBoundRadius;
            if (hasCave)
            {
                float2 c = _s.caveBoundCenter.xz;
                float r = _s.caveBoundRadius;
                cave = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                drape = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                new SeaCaveJob
                {
                    Shape = _s, Grid = grid, Grounds = grounds,
                    Lo = new float2(-half, -half), Step = new float2(cell, cell), Stride = stride, Level = sea, Tol = tol,
                    BoundLo = c - r, BoundHi = c + r, Merged = merged,
                    Dist = cave, Drape = drape,
                }.Schedule(count, 64).Complete();
            }

            int start = _vertices.Count;
            _surfStart = start; _surfCount = stride * stride;
            var tV = CoraTiming.Measure("Water.Surface.Verts+Tris");
            if (_vertices.Capacity < start + count + 4096) { _vertices.Capacity = start + count + 4096; _normals.Capacity = _vertices.Capacity; _uvs.Capacity = _vertices.Capacity; }
            for (int z = 0; z <= n; z++)
            for (int x = 0; x <= n; x++)
            {
                _vertices.Add(new Vector3(-half + cell * x, levels[x + stride * z], -half + cell * z));
                _normals.Add(Vector3.up);
                _uvs.Add(new Vector2(0f, 0f));
            }
            tV.Dispose();
            ShoreField(start, n, cell, sea, levels, groundAt);
            using (CoraTiming.Measure("Water.ShoreTexture")) BakeShoreTexture(start, n, half);
            groundAt.Dispose();
            tV = CoraTiming.Measure("Water.Surface.Verts+Tris");
            var wet = new NativeArray<byte>(n * n, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                int i00 = x + stride * z;
                int i10 = i00 + 1, i01 = i00 + stride, i11 = i01 + 1;
                bool water = (under[i00] | under[i10] | under[i01] | under[i11]) != 0;
                if (cave.IsCreated && merged)
                {
                    float dmin = min(min(cave[i00], cave[i10]), min(cave[i01], cave[i11]));
                    water |= dmin <= tol;                      // грот: море заходить у печеру
                }
                if (!water) continue;
                wet[x + n * z] = 1;
                int a = start + i00;
                int b = a + stride;
                // Сітка в плані: порядок (a, b, b+1) і (a, b+1, a+1) завжди дивиться догори (y-компонента векторного
                // добутку = cell² > 0 за будь-яких рівнів) — без перевірки через AddTriangle.
                _indices.Add(a); _indices.Add(b); _indices.Add(b + 1);
                _indices.Add(a); _indices.Add(b + 1); _indices.Add(a + 1);
            }
            tV.Dispose();

            // Край води над провалом печери (вхід, що виходить до озера): там, де поруч із водою під її рівнем
            // порожнина, — завіса води від поверхні до дна печери. Вода переливається через край усередину,
            // замість обірваної поверхні з порожнечею під нею.
            if (cave.IsCreated && !merged)
            {
                // 1) Ребра краю над провалом і напрям "назовні" для кожної вершини (сума нормалей її ребер) —
                //    тоді сусідні ребра діляться вершинами переливу, і вийде суцільна поверхня, а не окремі плашки.
                _spillEdges.Clear();
                _spillOut.Clear();
                for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    if (wet[x + n * z] == 0) continue;
                    for (int e = 0; e < 4; e++)
                    {
                        int nx = x + (e == 0 ? 1 : e == 1 ? -1 : 0), nz = z + (e == 2 ? 1 : e == 3 ? -1 : 0);
                        if (nx < 0 || nz < 0 || nx >= n || nz >= n) continue;   // стінки зрізу — там свої грані
                        if (wet[nx + n * nz] != 0) continue;
                        int va, vb;
                        if (e == 0) { va = (x + 1) + stride * z; vb = va + stride; }
                        else if (e == 1) { va = x + stride * z; vb = va + stride; }
                        else if (e == 2) { va = x + stride * (z + 1); vb = va + 1; }
                        else { va = x + stride * z; vb = va + 1; }
                        if (cave[va] >= 0f && cave[vb] >= 0f) continue;   // під краєм камінь — звичайний берег
                        Vector3 o = new Vector3(nx - x, 0f, nz - z);
                        _spillEdges.Add(new Vector3Int(va, vb, 0));
                        _spillOut[va] = (_spillOut.TryGetValue(va, out Vector3 oa) ? oa : Vector3.zero) + o;
                        _spillOut[vb] = (_spillOut.TryGetValue(vb, out Vector3 ob) ? ob : Vector3.zero) + o;
                    }
                }

                // 2) Ряди переливу для кожної вершини краю — один раз.
                _spillBase.Clear();
                _qTop.Clear(); _qOut.Clear(); _qDrop.Clear();
                var keys = new List<int>(_spillOut.Count);
                foreach (var kv in _spillOut)
                {
                    int v = kv.Key;
                    Vector3 o = kv.Value.sqrMagnitude > 1e-6f ? kv.Value.normalized : Vector3.forward;
                    Vector3 top = _vertices[start + v];
                    float drop = cave[v] < 0f ? math.max(top.y - (drape[v] + 0.04f), 0f) : 0f;
                    keys.Add(v); _qTop.Add(top); _qOut.Add(o); _qDrop.Add(drop);
                }
                float[] floors = EndFloors();
                for (int q = 0; q < keys.Count; q++) _spillBase[keys[q]] = AddSpillColumn(_qTop[q], _qDrop[q], _qOut[q], 0f, floors[q]);

                // 3) Суцільна поверхня між сусідніми вершинами краю.
                foreach (var edge in _spillEdges)
                {
                    int ba = _spillBase[edge.x], bb = _spillBase[edge.y];
                    for (int r = 0; r < SpillRows - 1; r++)
                    {
                        int a0 = ba + r, a1 = ba + r + 1, b0 = bb + r, b1 = bb + r + 1;
                        Vector3 facing = (_normals[a0] + _normals[b1]).normalized;
                        AddTriangle(a0, b0, b1, facing);
                        AddTriangle(a0, b1, a1, facing);
                    }
                }
            }
            wet.Dispose();
            if (cave.IsCreated) cave.Dispose();
            if (drape.IsCreated) drape.Dispose();
            levels.Dispose();
            under.Dispose();
        }

        // Перелив через край: вода сходить із поверхні полого й загинається вниз (як струмінь через поріг),
        // а не прямовисною стіною. Вигляд — як у поверхні (UV0.x = 0). Низ — на дні печери під кінцем переливу.
        private const int SpillRows = 6;
        private const float SpillReach = 1.2f;   // скільки метрів уперед на метр спуску (≈ 40°)
        private readonly List<Vector3Int> _spillEdges = new List<Vector3Int>();
        private readonly Dictionary<int, Vector3> _spillOut = new Dictionary<int, Vector3>();
        private readonly Dictionary<int, int> _spillBase = new Dictionary<int, int>();

        // ---- Пакетні запити до форми (Burst): раніше Density / FindSurfaceY рахувались по одному на головному потоці
        //      (перелив печерного озера — ~90 мс на збірку).
        private readonly List<Vector3> _qTop = new List<Vector3>();
        private readonly List<Vector3> _qOut = new List<Vector3>();
        private readonly List<float> _qDrop = new List<float>();

        /// <summary>Дно під кінцем кожного переливу (для SpillPoint при t = 1), пакетом.</summary>
        private float[] EndFloors()
        {
            int n = _qTop.Count;
            var res = new float[n];
            if (n == 0) return res;
            var P = new NativeArray<float3>(n, Allocator.TempJob);
            var A = new NativeArray<float3>(n, Allocator.TempJob);
            var R = new NativeArray<float>(n, Allocator.TempJob);
            for (int i = 0; i < n; i++)
            {
                Vector3 top = _qTop[i];
                float drop = _qDrop[i];
                Vector3 e = top + _qOut[i] * (SpillReach * drop) + Vector3.down * drop;
                P[i] = new float3(e.x, e.y, e.z);
                A[i] = drop > 0.05f ? new float3(top.y - 0.25f, top.y - drop - 4f, 0.1f) : new float3(0f, 1f, 0f);   // yEnd > yStart — пропуск
            }
            new ShapeQueryJob { Shape = _s, Mode = 1, P = P, A = A, R = R }.Schedule(n, 8).Complete();
            for (int i = 0; i < n; i++) res[i] = R[i];
            P.Dispose(); A.Dispose(); R.Dispose();
            return res;
        }

        /// <summary>Ряд вершин переливу від точки краю вниз; повертає індекс першої.</summary>
        private int AddSpillColumn(Vector3 top, float drop, Vector3 outward, float uvY, float endFloor)
        {
            int first = _vertices.Count;
            for (int r = 0; r < SpillRows; r++)
            {
                float t = r / (SpillRows - 1f);
                Vector3 p = SpillPoint(top, drop, outward, t, SpillReach, endFloor, out Vector3 n);
                _vertices.Add(p);
                _normals.Add(n);
                _uvs.Add(new Vector2(0f, uvY));
            }
            return first;
        }

        /// <summary>Точка переливу: уперед на reach·drop·t, униз на drop·t² (опукла крива), низ — не нижче дна.</summary>
        private Vector3 SpillPoint(Vector3 top, float drop, Vector3 outward, float t, float reach, float endFloor, out Vector3 normal)
        {
            float h = reach * drop;
            Vector3 p = top + outward * (h * t) + Vector3.down * (drop * t * t);
            // Дно під кінцем (endFloor) пораховане наперед пакетом у Burst (ShapeQueryJob); NaN — дна не знайдено.
            if (t >= 1f && drop > 0.05f && !float.IsNaN(endFloor))
                p.y = Mathf.Min(p.y, endFloor + 0.04f);   // дно під кінцем глибше — дотягуємо до нього (вище — кінець ховається в камені)
            // Нормаль перпендикулярна до кривої: дотична (h, −2·drop·t) уздовж outward.
            normal = (outward * (2f * drop * t) + Vector3.up * Mathf.Max(h, 1e-3f)).normalized;
            return p;
        }

        // ---------- Течія річки ----------

        /// <summary>
        /// Напрям течії на поверхні в коридорі річки: уздовж осі русла (з урахуванням вигинів) у бік гирла — туди, де
        /// море, а якщо моря на арені немає — туди, звідки воно з'явилося б (canyonFlow). Швидкість — від ухилу рівня
        /// (0.4…2.5·√k м/с), біля берегів і в морі біля гирла — слабша. Решта вершин — 0.
        /// </summary>
        private void RiverFlow()
        {
            while (_flow.Count < _vertices.Count) _flow.Add(Vector4.zero);
            if (_surfStart < 0 || _s.riverActive < 0.5f || _s.riverLevels.Length < 2) return;
            int stride = Mathf.RoundToInt(Mathf.Sqrt(_surfCount));
            if (stride * stride != _surfCount || stride < 2) return;
            float cell = 2f * _s.half / (stride - 1);
            var outF = new NativeArray<float4>(_surfCount, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            new RiverFlowJob
            {
                Shape = _s, Lo = new float2(-_s.half, -_s.half), Cell = cell, Stride = stride, Flow = outF,
            }.Schedule(_surfCount, 256).Complete();
            for (int i = 0; i < _surfCount; i++)
            {
                float4 f = outF[i];
                _flow[_surfStart + i] = new Vector4(f.x, f.y, f.z, f.w);
            }
            outF.Dispose();
        }

        // ---------- Бічні грані на стінках зрізу: лише там, де під водою є глибина ----------

        /// <summary>
        /// Відстань до берега у вузлах сітки поверхні (двопрохідна фаска 3×3) і її напрям — для накату хвиль.
        /// Річка (рівень вище моря) і вузли без суші поруч — без накату. Перевірено в sim/shore_swell.py.
        /// </summary>
        /// <summary>
        /// Поле накату: відстань до берега, море (з'єднане з краєм) / озера / річка, шлях хвилі від краю моря, напрям.
        /// Один Burst-джоб (раніше — ~10 проходів по сітці до 37 тис. вузлів керованим кодом на головному потоці, ~70 мс).
        /// Алгоритм той самий, по кроку (фаски, хвиля з навітряних країв, 3 проходи, продовження на низьку сушу).
        /// </summary>
        private void ShoreField(int start, int n, float cell, float sea, NativeArray<float> levels, NativeArray<float> ground)
        {
            int stride = n + 1, count = stride * stride;
            while (_shore.Count < start) _shore.Add(Vector4.zero);
            int seed = Cora.World.WorldEvaluationManager.Instance != null ? Cora.World.WorldEvaluationManager.Instance.Seed : 0;
            uint h = math.hash(new int2(seed, 0x3AFE));
            float jitter = ((h & 0xFFFF) / 65535f - 0.5f) * 30f * Mathf.Deg2Rad;
            var shore = new NativeArray<float4>(count, Allocator.TempJob);
            var prop = new NativeArray<float>(count, Allocator.TempJob);
            var seaMask = new NativeArray<byte>(count, Allocator.TempJob);
            using (CoraTiming.Measure("Water.ShoreField (Burst)"))
            {
                new ShoreFieldJob
                {
                    Levels = levels, Ground = ground, N = n, Cell = cell, Sea = sea, SeaOn = _s.sea > 0.5f ? 1 : 0,
                    Wind = new float2(_s.windDir.x, _s.windDir.y), JitterCos = math.cos(jitter), JitterSin = math.sin(jitter),
                    LowLand = Cora.Weather.WeatherDirector.MaxRise + 0.8f,
                    Shore = shore, Prop = prop, SeaMask = seaMask,
                    Dist = new NativeArray<float>(count, Allocator.TempJob), River = new NativeArray<byte>(count, Allocator.TempJob),
                    Queue = new NativeArray<int>(count, Allocator.TempJob),
                }.Schedule().Complete();
            }
            for (int i = 0; i < count; i++) _shore.Add(shore[i]);
            CollectCliffs(n, cell, sea, levels, ground, seaMask, prop);
            shore.Dispose(); prop.Dispose(); seaMask.Dispose();
        }

        // ---------- Бризки біля скель (шейдер Cora/Spray) ----------
        // Точки, де море впирається в кручу: мокрий морський вузол поруч із сухим, що здіймається над водою.
        // Сам сплеск шейдер синхронізує з приходом гребеня (WxShoreHit) — процесор нічого не анімує.
        private readonly List<Vector4> _cliffs = new List<Vector4>(256);       // xyz — точка, w — крутизна 0..1
        private readonly List<Vector2> _cliffDir = new List<Vector2>(256);     // напрям у бік суші
        private readonly HashSet<long> _cliffCells = new HashSet<long>();
        private readonly List<float> _cliffProp = new List<float>(256);      // шлях хвилі від краю моря (фаза удару)
        private readonly List<float> _cliffRun = new List<float>(256);       // зсув підніжжя на метр підйому води
        private Mesh _sprayMesh;
        private Material _sprayMat;
        private const int SprayPuffs = 12, MaxCliffPoints = 500;

        private void CollectCliffs(int n, float cell, float sea, NativeArray<float> levels, NativeArray<float> ground,
                                   NativeArray<byte> seaMask, NativeArray<float> prop)
        {
            _cliffs.Clear(); _cliffDir.Clear(); _cliffCells.Clear(); _cliffProp.Clear(); _cliffRun.Clear();
            int stride = n + 1;
            float half = n * cell * 0.5f;
            float kA = Mathf.Pow(Mathf.Max(2f * half, 4f) / 40f, 0.6f);
            float minH = 0.9f * kA, spacing = 1.4f * kA;
            for (int z = 0; z <= n && _cliffs.Count < MaxCliffPoints; z++)
            for (int x = 0; x <= n && _cliffs.Count < MaxCliffPoints; x++)
            {
                int i = x + stride * z;
                if (seaMask[i] == 0) continue;
                float best = 0f; int bi = -1;
                for (int k = 0; k < 4; k++)
                {
                    int xx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), zz = z + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (xx < 0 || zz < 0 || xx > n || zz > n) continue;
                    int j = xx + stride * zz;
                    float rise = ground[j] - levels[i];
                    if (ground[j] > -1e5f && rise > best) { best = rise; bi = j; }
                }
                if (bi < 0 || best < minH) continue;
                var p = new Vector3(-half + cell * x, levels[i], -half + cell * z);
                var q = new Vector3(-half + cell * (bi % stride), levels[i], -half + cell * (bi / stride));
                Vector3 mid = Vector3.Lerp(p, q, 0.35f);
                long key = ((long)Mathf.FloorToInt(mid.x / spacing) << 32) ^ (uint)Mathf.FloorToInt(mid.z / spacing);
                if (!_cliffCells.Add(key)) continue;
                _cliffs.Add(new Vector4(mid.x, mid.y, mid.z, Mathf.Clamp01(best / (3f * kA))));
                var dir = new Vector2(q.x - p.x, q.z - p.z).normalized;
                _cliffDir.Add(dir);
                _cliffProp.Add(prop[i] < 1e5f ? prop[i] + 0.35f * cell : 0f);
                // Скільки метрів углиб суші зсувається підніжжя кручі на метр підйому води (дощ) — шейдер зсуває бризки.
                _cliffRun.Add(Mathf.Clamp(cell / Mathf.Max(best, 0.05f), 0f, 6f));
            }
            BuildSprayMesh();
        }

        private void BuildSprayMesh()
        {
            if (_sprayMesh == null) _sprayMesh = new Mesh { name = "Cora Spray", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            _sprayMesh.Clear();
            int q = _cliffs.Count * SprayPuffs;
            if (q == 0) return;
            var pos = new Vector3[q * 4];
            var corner = new Vector2[q * 4];
            var id = new Vector2[q * 4];
            var info = new Vector4[q * 4];
            var run = new Vector2[q * 4];
            var idx = new int[q * 6];
            var rng = new System.Random(_cliffs.Count * 31 + 7);
            int c = 0;
            for (int p = 0; p < _cliffs.Count; p++)
                for (int k = 0; k < SprayPuffs; k++, c++)
                {
                    int v = c * 4;
                    var cp = new Vector3(_cliffs[p].x, _cliffs[p].y, _cliffs[p].z);
                    var pid = new Vector2(k / (float)SprayPuffs, (float)rng.NextDouble());
                    var inf = new Vector4(_cliffDir[p].x, _cliffDir[p].y, _cliffs[p].w, _cliffProp[p]);
                    var rr = new Vector2(_cliffRun[p], 0f);
                    for (int t = 0; t < 4; t++) { pos[v + t] = cp; id[v + t] = pid; info[v + t] = inf; run[v + t] = rr; }
                    corner[v] = new Vector2(-1, -1); corner[v + 1] = new Vector2(1, -1);
                    corner[v + 2] = new Vector2(1, 1); corner[v + 3] = new Vector2(-1, 1);
                    int ti = c * 6;
                    idx[ti] = v; idx[ti + 1] = v + 1; idx[ti + 2] = v + 2;
                    idx[ti + 3] = v; idx[ti + 4] = v + 2; idx[ti + 5] = v + 3;
                }
            _sprayMesh.vertices = pos;
            _sprayMesh.uv = corner;
            _sprayMesh.uv2 = id;
            _sprayMesh.SetUVs(2, new List<Vector4>(info));
            _sprayMesh.SetUVs(3, new List<Vector2>(run));
            _sprayMesh.SetIndices(idx, MeshTopology.Triangles, 0, false);
            _sprayMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2000f);
        }

        private void LateUpdate()
        {
            if (_sprayMesh == null || _cliffs.Count == 0) return;
            if (_sprayMat == null)
            {
                var sh = Shader.Find("Cora/Spray");
                if (sh == null) return;
                _sprayMat = new Material(sh) { name = "Cora Spray" };
            }
            var rp = new RenderParams(_sprayMat)
            {
                worldBounds = new Bounds(Vector3.zero, Vector3.one * 2000f),
                shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
                receiveShadows = false,
                layer = gameObject.layer,
            };
            Graphics.RenderMesh(rp, _sprayMesh, 0, Matrix4x4.identity);
        }

        // Те саме поле накату — текстурою для шейдера моделей: човни йдуть по тих самих хвилях, що й вода.
        private Texture2D _shoreTex;
        private static readonly int ShoreTexId = Shader.PropertyToID("_Wx_ShoreTex");
        private static readonly int ShoreParamsId = Shader.PropertyToID("_Wx_ShoreParams");

        private void BakeShoreTexture(int start, int n, float half)
        {
            int stride = n + 1;
            if (_shoreTex == null || _shoreTex.width != stride)
            {
                if (_shoreTex != null) Destroy(_shoreTex);
                _shoreTex = new Texture2D(stride, stride, TextureFormat.RGBAFloat, false, true)
                { name = "Cora Shore Field", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            }
            var raw = _shoreTex.GetPixelData<Vector4>(0);
            for (int i = 0; i < stride * stride; i++) raw[i] = start + i < _shore.Count ? _shore[start + i] : Vector4.zero;
            _shoreTex.Apply(false, false);
            Shader.SetGlobalTexture(ShoreTexId, _shoreTex);
            // Вузли сітки — від −half до +half включно: півтекселя на краях, тож межа текстури — half + cell / 2.
            Shader.SetGlobalVector(ShoreParamsId, new Vector4(half * (stride / (float)n), 1f, 0f, 0f));
        }

        private void BuildSides()
        {
            float h = _s.half;
            BuildSide(new float2(-h, -h), new float2(-h, h), Vector3.left);
            BuildSide(new float2(h, -h), new float2(h, h), Vector3.right);
            BuildSide(new float2(-h, -h), new float2(h, -h), Vector3.back);
            BuildSide(new float2(-h, h), new float2(h, h), Vector3.forward);
        }

        private void BuildSide(float2 from, float2 to, Vector3 outward)
        {
            int n = edgeSamples;
            float prevGround = 0f, prevDepthUv = 0f;
            Vector3 prevTop = default, prevBot = default;
            bool hasPrev = false;

            for (int i = 0; i <= n; i++)
            {
                float2 xz = math.lerp(from, to, i / (float)n);
                if (!diorama.TrySampleGround(xz, out float g)) return;
                float level = math.max(_s.WaterLevelAt(xz), _s.waterLevel);   // річка біля стінки — свій рівень

                // Ґрунт вище рівня (до запасу на підйом води) — нижній край на рівні води, а в UV0.y — на скільки ґрунт вище
                // (від'ємна «глибина»): шейдер піднімає верхній край на _Wx_Rise, а нижній — лише до ґрунту. Поки води не
                // додалось, така грань нульової висоти й не видна.
                float gEdge = Mathf.Max(g, _s.baseY);
                float bottom = Mathf.Clamp(gEdge, _s.baseY, level);
                float depthUv = gEdge > level ? level - gEdge : level - bottom;
                Vector3 top = new Vector3(xz.x, level, xz.y) + outward * 0.002f;   // трохи назовні, щоб не "битися" з ґрунтом
                Vector3 bot = new Vector3(xz.x, bottom, xz.y) + outward * 0.002f;
                float limit = level + Cora.Weather.WeatherDirector.MaxRise;

                if (hasPrev && (prevGround < limit - 0.01f || gEdge < limit - 0.01f))
                {
                    int a = AddVertex(prevBot, outward, prevDepthUv, 2f);
                    int b = AddVertex(prevTop, outward, 0f, 1f);
                    int c = AddVertex(top, outward, 0f, 1f);
                    int d = AddVertex(bot, outward, depthUv, 2f);
                    // Напрям обходу — як у грані з низом під верхом (нульова грань інакше могла б розвернутись).
                    Vector3 nrm = Vector3.Cross(prevTop - (prevTop + Vector3.down), top - (prevTop + Vector3.down));
                    if (Vector3.Dot(nrm, outward) >= 0f) { _indices.Add(a); _indices.Add(b); _indices.Add(c); _indices.Add(a); _indices.Add(c); _indices.Add(d); }
                    else { _indices.Add(a); _indices.Add(c); _indices.Add(b); _indices.Add(a); _indices.Add(d); _indices.Add(c); }
                }

                prevTop = top; prevBot = bot; prevGround = gEdge; prevDepthUv = depthUv; hasPrev = true;
            }
        }

        // ---------- Підземне озеро ----------
        // Сітка на рівні озера, лише там, де на цій висоті порожнина печери (край трохи заходить у камінь
        // і ховається в ньому). На стінках зрізу діорами — бічна грань від поверхні до дна чаші.

        private void BuildCaveLake(bool surface)
        {
            float level = _s.caveLakeLevel;
            float half = _s.half;
            // Уся печера (зала + ходи), а не лише зала: вода заходить у кожен хід, що нижче рівня.
            float extent = _s.caveBoundRadius;
            float2 c = _s.caveBoundCenter.xz;
            float2 lo = math.max(c - extent, new float2(-half, -half));
            float2 hi = math.min(c + extent, new float2(half, half));
            if (hi.x <= lo.x || hi.y <= lo.y) return;
            if (!surface)
            {
                // Поверхню вже дало море (грот) — лишаються бічні грані на стінках зрізу.
                CaveLakeSides(lo, hi, level);
                return;
            }

            // Крок сітки — не грубіший за ~6% радіуса зали, щоб вузькі ходи теж мали воду.
            float target = math.max(0.1f, _s.hallRefRadius * 0.06f);
            int n = math.clamp((int)math.ceil(math.cmax(hi - lo) / target), 8, caveLakeResolution);
            float2 step = (hi - lo) / n;
            float tol = math.cmax(step) * 0.6f;

            int count = (n + 1) * (n + 1);
            var dist = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            if (diorama.TryGetGroundCache(out NativeArray<float> grounds, out GridInfo grid))
            {
                new CaveLakeDistanceJob
                {
                    Shape = _s, Grid = grid, Grounds = grounds,
                    Lo = lo, Step = step, Stride = n + 1, Level = level, Tol = tol,
                    Dist = dist,
                }.Schedule(count, 32).Complete();
            }
            else
            {
                for (int i = 0; i < count; i++) dist[i] = 1e6f;   // землі ще немає — як і раніше, води в печері немає
            }

            int start = _vertices.Count;
            for (int z = 0; z <= n; z++)
            for (int x = 0; x <= n; x++)
            {
                float2 xz = lo + step * new float2(x, z);
                _vertices.Add(new Vector3(xz.x, level, xz.y));
                _normals.Add(Vector3.up);
                _uvs.Add(new Vector2(0f, 0.25f));   // uv.y = 0.25 — печерне озеро (аномалія його не заморожує й не висушує)
            }
            var wetC = new NativeArray<byte>(n * n, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                int i00 = x + (n + 1) * z;
                float dmin = min(min(dist[i00], dist[i00 + 1]), min(dist[i00 + n + 1], dist[i00 + n + 2]));
                if (dmin > tol) continue;
                wetC[x + n * z] = 1;
                int a = start + i00, b = a + (n + 1);
                AddTriangle(a, b, b + 1, Vector3.up);
                AddTriangle(a, b + 1, a + 1, Vector3.up);
            }
            dist.Dispose();
            CaveLakeSpillOut(start, n, lo, step, level, wetC);
            wetC.Dispose();

            CaveLakeSides(lo, hi, level);
        }

        /// <summary>
        /// Перелив печерного озера НАЗОВНІ (дзеркально до переливу моря в печеру): де край поверхні озера виходить
        /// у відкрите повітря (за краєм — не камінь), а земля чи вода ззовні нижче рівня озера, — вода загинається
        /// через поріг і стікає вниз до землі / до поверхні зовнішньої води. Раніше там висів обрізаний край вище озерця.
        /// Перевірено в sim/cave_spill.py (ребра краю, напрям назовні, висота переливу).
        /// </summary>
        private void CaveLakeSpillOut(int start, int n, float2 lo, float2 step, float level, NativeArray<byte> wet)
        {
            int stride = n + 1;
            _spillEdges.Clear();
            _spillOut.Clear();
            // 1) Кандидати — ребра краю вода/суша; «за краєм повітря?» — одним пакетом у Burst.
            var cand = new List<Vector4>();          // x, z, e, nx + nz·n (упаковано)
            var mids = new List<float3>();
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                if (wet[x + n * z] == 0) continue;
                for (int e = 0; e < 4; e++)
                {
                    int nx = x + (e == 0 ? 1 : e == 1 ? -1 : 0), nz = z + (e == 2 ? 1 : e == 3 ? -1 : 0);
                    if (nx < 0 || nz < 0 || nx >= n || nz >= n) continue;
                    if (wet[nx + n * nz] != 0) continue;
                    float2 mid = lo + step * new float2(nx + 0.5f, nz + 0.5f);
                    cand.Add(new Vector4(x, z, e, 0f));
                    mids.Add(new float3(mid.x, level - 0.05f, mid.y));
                }
            }
            if (cand.Count == 0) return;
            var P = new NativeArray<float3>(mids.Count, Allocator.TempJob);
            var A = new NativeArray<float3>(mids.Count, Allocator.TempJob);
            var R = new NativeArray<float>(mids.Count, Allocator.TempJob);
            for (int i = 0; i < mids.Count; i++) P[i] = mids[i];
            new ShapeQueryJob { Shape = _s, Mode = 0, P = P, A = A, R = R }.Schedule(mids.Count, 16).Complete();
            for (int c = 0; c < cand.Count; c++)
            {
                if (R[c] <= 0f) continue;            // за краєм камінь печери
                int x = (int)cand[c].x, z = (int)cand[c].y, e = (int)cand[c].z;
                int nx = x + (e == 0 ? 1 : e == 1 ? -1 : 0), nz = z + (e == 2 ? 1 : e == 3 ? -1 : 0);
                int va, vb;
                if (e == 0) { va = (x + 1) + stride * z; vb = va + stride; }
                else if (e == 1) { va = x + stride * z; vb = va + stride; }
                else if (e == 2) { va = x + stride * (z + 1); vb = va + 1; }
                else { va = x + stride * z; vb = va + 1; }
                Vector3 o = new Vector3(nx - x, 0f, nz - z);
                _spillEdges.Add(new Vector3Int(va, vb, 0));
                _spillOut[va] = (_spillOut.TryGetValue(va, out Vector3 oa) ? oa : Vector3.zero) + o;
                _spillOut[vb] = (_spillOut.TryGetValue(vb, out Vector3 ob) ? ob : Vector3.zero) + o;
            }
            P.Dispose(); A.Dispose(); R.Dispose();
            if (_spillEdges.Count == 0) return;

            // 2) Дно ззовні під порогом — пакетом; рівень зовнішньої води — дешево тут.
            float searchDepth = math.max(4f, _s.hallRadii.y * 2f + 4f);
            var keys = new List<int>(_spillOut.Count);
            var outs = new List<Vector3>(_spillOut.Count);
            foreach (var kv in _spillOut)
            {
                keys.Add(kv.Key);
                outs.Add(kv.Value.sqrMagnitude > 1e-6f ? kv.Value.normalized : Vector3.forward);
            }
            int nk = keys.Count;
            P = new NativeArray<float3>(nk, Allocator.TempJob);
            A = new NativeArray<float3>(nk, Allocator.TempJob);
            R = new NativeArray<float>(nk, Allocator.TempJob);
            for (int q = 0; q < nk; q++)
            {
                Vector3 top = _vertices[start + keys[q]];
                Vector3 o = outs[q];
                P[q] = new float3(top.x + o.x * step.x * 0.7f, 0f, top.z + o.z * step.y * 0.7f);
                A[q] = new float3(level - 0.05f, level - searchDepth, 0.15f);
            }
            new ShapeQueryJob { Shape = _s, Mode = 1, P = P, A = A, R = R }.Schedule(nk, 8).Complete();
            _qTop.Clear(); _qOut.Clear(); _qDrop.Clear();
            for (int q = 0; q < nk; q++)
            {
                Vector3 top = _vertices[start + keys[q]];
                float drop = 0f;
                float floorY = R[q];
                if (!float.IsNaN(floorY))
                {
                    float wl = _s.WaterLevelAt(new float2(P[q].x, P[q].z));
                    float bottom = math.max(floorY, wl > -1e5f ? wl : floorY);
                    drop = math.max(top.y - (bottom + 0.02f), 0f);
                }
                _qTop.Add(top); _qOut.Add(outs[q]); _qDrop.Add(drop);
            }
            P.Dispose(); A.Dispose(); R.Dispose();
            float[] floors = EndFloors();
            _spillBase.Clear();
            for (int q = 0; q < nk; q++)
                _spillBase[keys[q]] = AddSpillColumn(_qTop[q], _qDrop[q], _qOut[q], 0.25f, floors[q]);   // uv.y = 0.25 — вода печери
            foreach (var edge in _spillEdges)
            {
                int ba = _spillBase[edge.x], bb = _spillBase[edge.y];
                for (int r = 0; r < SpillRows - 1; r++)
                {
                    int a0 = ba + r, a1 = ba + r + 1, b0 = bb + r, b1 = bb + r + 1;
                    Vector3 facing = (_normals[a0] + _normals[b1]).normalized;
                    AddTriangle(a0, b0, b1, facing);
                    AddTriangle(a0, b1, a1, facing);
                }
            }
        }

        /// <summary>Бічні грані: лише якщо озеро перетинає стінку зрізу.</summary>
        private void CaveLakeSides(float2 lo, float2 hi, float level)
        {
            float half = _s.half;
            if (lo.x <= -half + 1e-3f) CaveLakeSide(new float2(-half, lo.y), new float2(-half, hi.y), Vector3.left, level);
            if (hi.x >= half - 1e-3f) CaveLakeSide(new float2(half, lo.y), new float2(half, hi.y), Vector3.right, level);
            if (lo.y <= -half + 1e-3f) CaveLakeSide(new float2(lo.x, -half), new float2(hi.x, -half), Vector3.back, level);
            if (hi.y >= half - 1e-3f) CaveLakeSide(new float2(lo.x, half), new float2(hi.x, half), Vector3.forward, level);
        }

        private void CaveLakeSide(float2 from, float2 to, Vector3 outward, float level)
        {
            int n = edgeSamples;
            float maxDepth = _s.caveBoundRadius * 2f;
            float stepY = math.max(0.03f, maxDepth / 120f);

            // Для кожної точки вздовж стінки: x, z, дно води, w = 1 — тут вода (порожнина на рівні озера).
            var samples = new NativeArray<float4>(n + 1, Allocator.TempJob, NativeArrayOptions.ClearMemory);
            if (diorama.TryGetGroundCache(out NativeArray<float> grounds, out GridInfo grid))
            {
                new CaveLakeSideJob
                {
                    Shape = _s, Grid = grid, Grounds = grounds,
                    From = from, To = to, Count = n, Level = level, MaxDepth = maxDepth, StepY = stepY,
                    Samples = samples,
                }.Schedule(n + 1, 8).Complete();
            }

            bool hasPrev = false;
            Vector3 prevTop = default, prevBot = default;
            float prevDepth = 0f;

            for (int i = 0; i <= n; i++)
            {
                float4 sample = samples[i];
                if (sample.w == 0f) { hasPrev = false; continue; }

                float2 xz = sample.xy;
                float y = sample.z;
                float depth = level - y;

                Vector3 top = new Vector3(xz.x, level, xz.y) + outward * 0.002f;
                Vector3 bot = new Vector3(xz.x, y - stepY * 0.5f, xz.y) + outward * 0.002f;   // трохи в камінь — без щілини
                if (hasPrev)
                {
                    int a = AddVertex(prevBot, outward, prevDepth, 3f);   // 3 — бічна грань печерного озера (погода не піднімає)
                    int b = AddVertex(prevTop, outward, 0f, 3f);
                    int c = AddVertex(top, outward, 0f, 3f);
                    int d = AddVertex(bot, outward, depth, 3f);
                    AddTriangle(a, b, c, outward);
                    AddTriangle(a, c, d, outward);
                }
                prevTop = top; prevBot = bot; prevDepth = depth; hasPrev = true;
            }
            samples.Dispose();
        }

        // ---------- Струмок у печеру ----------
        // Мала вода ззовні (озеро, річка) біля входу не заповнює печеру, а стікає по дну отвору вглиб:
        // стрічка води на дні, що завжди йде вниз (де дно вище — ховається під каменем).

        private void BuildCaveStream()
        {
            float halfW = math.max(_s.caveStreamWidth, 0.15f);
            const float step = 0.35f;
            var path = _s.caveStreamPath;
            float total = 0f;
            for (int i = 1; i < path.Length; i++) total += math.distance(path[i - 1].xz, path[i].xz) + math.abs(path[i].y - path[i - 1].y);
            if (total < 0.5f) return;

            // Точки осі й пошук дна під кожною — спершу зібрати, дно — одним пакетом у Burst (раніше по одному
            // FindSurfaceY на головному потоці кожні 0.35 м).
            var qs = new List<float3>();
            var seglen = new List<float>();
            var dirs = new List<float2>();
            float y0 = path[0].y;          // починається на рівні води ззовні
            for (int seg = 1; seg < path.Length; seg++)
            {
                float3 a = path[seg - 1], b = path[seg];
                float len = math.distance(a, b);
                int n = math.max(1, (int)math.ceil(len / step));
                float2 dir = math.normalizesafe(b.xz - a.xz, new float2(1f, 0f));
                for (int k = seg == 1 ? 0 : 1; k <= n; k++)
                {
                    float3 q = math.lerp(a, b, k / (float)n);
                    if (seg == 1 && k == 0) q.y = y0 + 0.5f;    // перша точка — над водою, дно шукаємо нижче
                    qs.Add(q); seglen.Add(len / n); dirs.Add(dir);
                }
            }
            int nq = qs.Count;
            var P = new NativeArray<float3>(nq, Allocator.TempJob);
            var A = new NativeArray<float3>(nq, Allocator.TempJob);
            var R = new NativeArray<float>(nq, Allocator.TempJob);
            for (int i = 0; i < nq; i++) { P[i] = qs[i]; A[i] = new float3(qs[i].y, qs[i].y - 4f * halfW - 3f, 0.12f); }
            new ShapeQueryJob { Shape = _s, Mode = 1, P = P, A = A, R = R }.Schedule(nq, 8).Complete();

            int prevL = -1, prevR = -1;
            float y = y0;
            float along = 0f;
            for (int i = 0; i < nq; i++)
            {
                float3 q = qs[i];
                if (!float.IsNaN(R[i])) y = math.min(y, R[i] + 0.04f);   // вода лише стікає вниз
                along += seglen[i];
                float2 side = new float2(-dirs[i].y, dirs[i].x);
                // Ширина: звужується на початку й наприкінці.
                float w = halfW * math.saturate(along / 0.8f) * math.saturate((total - along) / 0.8f + 0.25f);
                w = math.max(w, 0.05f);
                // uv.y = 0.25 — вода печери (не піднімається від дощу, аномалія не заморожує)
                int l = AddVertex(new Vector3(q.x - side.x * w, y, q.z - side.y * w), Vector3.up, 0.25f, 0f);
                int r = AddVertex(new Vector3(q.x + side.x * w, y, q.z + side.y * w), Vector3.up, 0.25f, 0f);
                if (prevL >= 0)
                {
                    AddTriangle(prevL, l, r, Vector3.up);
                    AddTriangle(prevL, r, prevR, Vector3.up);
                }
                prevL = l; prevR = r;
            }
            P.Dispose(); A.Dispose(); R.Dispose();
        }

        private static float min(float a, float b) => a < b ? a : b;

        // ---------- Утиліти ----------

        private int AddVertex(Vector3 p, Vector3 normal, float depthBelowSurface, float kind = 1f)
        {
            _vertices.Add(p);
            _normals.Add(normal);
            _uvs.Add(new Vector2(kind, depthBelowSurface));
            return _vertices.Count - 1;
        }

        /// <summary>Додає трикутник так, щоб лицьовий бік дивився в напрямку facing.</summary>
        private void AddTriangle(int a, int b, int c, Vector3 facing)
        {
            Vector3 n = Vector3.Cross(_vertices[b] - _vertices[a], _vertices[c] - _vertices[a]);
            if (Vector3.Dot(n, facing) >= 0f) { _indices.Add(a); _indices.Add(b); _indices.Add(c); }
            else { _indices.Add(a); _indices.Add(c); _indices.Add(b); }
        }
    }

    /// <summary>
    /// Пакетні запити до форми для води: Mode 0 — Density(P) (&gt; 0 — повітря); Mode 1 — FindSurfaceY(P.xz, A.x, A.y, крок A.z)
    /// (NaN — не знайдено або A.y ≥ A.x — пропуск).
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct ShapeQueryJob : IJobParallelFor
    {
        public WorldShape Shape;
        public int Mode;
        [ReadOnly] public NativeArray<float3> P;
        [ReadOnly] public NativeArray<float3> A;
        [WriteOnly] public NativeArray<float> R;

        public void Execute(int i)
        {
            if (Mode == 0) { R[i] = Shape.Density(P[i]); return; }
            float3 a = A[i];
            if (a.y >= a.x) { R[i] = float.NaN; return; }
            R[i] = Shape.FindSurfaceY(P[i].xz, a.x, a.y, a.z, out float y) ? y : float.NaN;
        }
    }

    /// <summary>
    /// Течія річки у вузлах поверхні: xy — напрям × швидкість (уздовж осі русла з вигинами, до гирла; слабше біля
    /// берегів і в морі біля гирла), zw — координати русла (уздовж униз за течією, поперек) для смуг у шейдері.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct RiverFlowJob : IJobParallelFor
    {
        public WorldShape Shape;
        public float2 Lo;
        public float Cell;
        public int Stride;
        [WriteOnly] public NativeArray<float4> Flow;

        public void Execute(int i)
        {
            float2 xz = Lo + new float2(i % Stride, i / Stride) * Cell;
            float sk = math.sqrt(math.max(2f * Shape.half, 4f) / 40f);
            float2 dir = Shape.canyonDir, perp = new float2(-dir.y, dir.x);
            float flowSign = Shape.canyonFlow > 0f ? 1f : -1f;
            float stepM = math.max(Shape.riverDu * Shape.canyonScaleXY, 0.01f);
            float2 cq = (xz - Shape.canyonOffset) / Shape.canyonScaleXY;
            float u = math.dot(cq, dir), w = math.dot(cq, perp);
            float wSigned = (w - Shape.Cline(u)) * Shape.canyonScaleXY;
            float dv = math.abs(wSigned);
            float along = u * Shape.canyonScaleXY * flowSign;
            // Координати русла — і трохи за коридором (щоб на стику з берегом не було стрибка до нуля).
            if (dv > Shape.riverHalfWidth * 1.6f) { Flow[i] = float4.zero; return; }
            if (dv > Shape.riverHalfWidth) { Flow[i] = new float4(0f, 0f, along, wSigned * flowSign); return; }
            int nl = Shape.riverLevels.Length;
            float t = math.clamp((u - Shape.riverU0) / Shape.riverDu, 0f, nl - 1.001f);
            int kk = (int)t;
            float lvl = math.lerp(Shape.riverLevels[kk], Shape.riverLevels[kk + 1], t - kk);
            float slope = math.abs(Shape.riverLevels[kk] - Shape.riverLevels[kk + 1]) / stepM;
            float dc = Shape.Cline(u + 0.25f) - Shape.Cline(u - 0.25f);
            float2 tan = math.normalizesafe(dir + perp * (dc * 2f)) * flowSign;
            float speed = math.clamp(0.4f + 6f * slope, 0.4f, 2.5f) * sk;
            float bank = 1f - math.smoothstep(Shape.riverChannel, Shape.riverHalfWidth, dv);
            float sea = math.lerp(0.35f, 1f, math.smoothstep(0f, 0.3f, lvl - Shape.waterLevel));   // у морі біля гирла — слабше
            float2 fl = tan * speed * bank * sea;
            Flow[i] = new float4(fl.x, fl.y, along, wSigned * flowSign);
        }
    }

    /// <summary>
    /// Поле печери на рівні підземного озера у вузлах сітки: &lt; 0 — тут може лежати вода.
    /// Те саме, що раніше WaterDistance на головному потоці.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct CaveLakeDistanceJob : IJobParallelFor
    {
        public WorldShape Shape;
        public GridInfo Grid;
        [ReadOnly] public NativeArray<float> Grounds;
        public float2 Lo, Step;
        public int Stride;
        public float Level, Tol;
        [WriteOnly] public NativeArray<float> Dist;

        public void Execute(int i)
        {
            int x = i % Stride, z = i / Stride;
            float2 xz = Lo + Step * new float2(x, z);
            float ground = Shape.GroundFromBase(xz, GroundCache.SampleBase(Grid, Grounds, xz));
            if (ground < Level + 0.3f) { Dist[i] = 1e6f; return; }   // не виливаємося назовні крізь вхід

            // Над водою має лишатися повітря: там, де склепіння/хід нижчі за ~0.35 м над рівнем,
            // площина торкалася б стелі й "билася" з нею — таку клітинку пропускаємо.
            float atLevel = Shape.CaveDistance(new float3(xz.x, Level + 0.02f, xz.y), ground);
            // Результат використовується лише в порівнянні "мінімум із 4 кутів > Tol". Якщо atLevel > Tol,
            // то й max(atLevel, above) > Tol — друге поле рахувати не треба, рішення буде тим самим.
            if (atLevel > Tol) { Dist[i] = atLevel; return; }
            float above = Shape.CaveDistance(new float3(xz.x, Level + 0.35f, xz.y), ground);
            Dist[i] = math.max(atLevel, above);
        }
    }

    /// <summary>
    /// Вузли сітки поверхні води: рівень (море/озеро або річка — вищий) і чи земля під вузлом нижча за нього.
    /// Без кешу землі (меш ще не готовий) — усе вважається водою, як і раніше.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct SeaSurfaceJob : IJobParallelFor
    {
        public WorldShape Shape;
        public GridInfo Grid;
        [ReadOnly] public NativeArray<float> Grounds;
        public bool HasGround;
        public float2 Lo, Step;
        public int Stride;
        [WriteOnly] public NativeArray<float> Levels;
        [WriteOnly] public NativeArray<byte> Under;
        /// <summary>Висота ґрунту у вузлі (для відстані до берега — накат хвиль).</summary>
        [WriteOnly] public NativeArray<float> Ground;

        public void Execute(int i)
        {
            int x = i % Stride, z = i / Stride;
            float2 xz = Lo + Step * new float2(x, z);
            float level = math.max(Shape.WaterLevelAt(xz), Shape.waterLevel);
            Levels[i] = level;
            bool under = true;
            Ground[i] = -1e6f;
            if (HasGround)
            {
                float g = Shape.GroundFromBase(xz, GroundCache.SampleBase(Grid, Grounds, xz));
                Ground[i] = g;
                // Із запасом на підйом води від дощу (WeatherDirector): клітинки над низьким берегом лежать під землею,
                // поки вода не підніметься, — тоді край води не «висить» над пологим берегом.
                under = g < level + Cora.Weather.WeatherDirector.MaxRise + 0.05f;
            }
            Under[i] = (byte)(under ? 1 : 0);
        }
    }

    /// <summary>
    /// Поле печери на рівні моря у вузлах сітки поверхні моря: &lt; 0 — порожнина під сушею (вода там своя
    /// або, для гроту, — та сама, що в морі). Поза обмежувальним квадратом печери — 1e6 (нічого не рахуємо).
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct SeaCaveJob : IJobParallelFor
    {
        public WorldShape Shape;
        public GridInfo Grid;
        [ReadOnly] public NativeArray<float> Grounds;
        public float2 Lo, Step, BoundLo, BoundHi;
        public int Stride;
        public float Level, Tol;
        public bool Merged;
        [WriteOnly] public NativeArray<float> Dist;
        [WriteOnly] public NativeArray<float> Drape;   // висота дна печери під вузлом (для переливу через край)

        public void Execute(int i)
        {
            int x = i % Stride, z = i / Stride;
            float2 xz = Lo + Step * new float2(x, z);
            Drape[i] = Level;
            if (math.any(xz < BoundLo) || math.any(xz > BoundHi)) { Dist[i] = 1e6f; return; }
            float ground = Shape.GroundFromBase(xz, GroundCache.SampleBase(Grid, Grounds, xz));
            if (!Merged)
            {
                // Під рівнем води тут порожнина печери (не мілкий поріг) — шукаємо її дно: до нього спускається
                // завіса води з краю озера.
                float d = Shape.CaveDistance(new float3(xz.x, Level - 0.3f, xz.y), ground);
                Dist[i] = d;
                if (d < 0f)
                    Drape[i] = Shape.FindSurfaceY(xz, Level - 0.25f, Level - 12f, 0.1f, out float fy) ? fy : Level - 3f;
                return;
            }
            if (ground < Level + 0.3f) { Dist[i] = 1e6f; return; }   // відкрита вода — її дає звичайна умова
            float atLevel = Shape.CaveDistance(new float3(xz.x, Level + 0.02f, xz.y), ground);
            if (atLevel > Tol) { Dist[i] = atLevel; return; }
            float above = Shape.CaveDistance(new float3(xz.x, Level + 0.35f, xz.y), ground);
            Dist[i] = math.max(atLevel, above);
        }
    }

    /// <summary>
    /// Точки вздовж стінки зрізу для бічної грані підземного озера: x, z, висота дна (спуск до каменю), w = 1 — вода є.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct CaveLakeSideJob : IJobParallelFor
    {
        public WorldShape Shape;
        public GridInfo Grid;
        [ReadOnly] public NativeArray<float> Grounds;
        public float2 From, To;
        public int Count;
        public float Level, MaxDepth, StepY;
        [WriteOnly] public NativeArray<float4> Samples;

        public void Execute(int i)
        {
            float2 xz = math.lerp(From, To, i / (float)Count);
            float ground = Shape.GroundFromBase(xz, GroundCache.SampleBase(Grid, Grounds, xz));
            bool wet = ground > Level + 0.3f
                       && Shape.CaveDistance(new float3(xz.x, Level - 0.02f, xz.y), ground) < 0f;
            if (!wet)
            {
                Samples[i] = new float4(xz.x, xz.y, 0f, 0f);
                return;
            }

            // Дно: спускаємося, доки не впремося в камінь.
            float y = Level;
            while (y > Level - MaxDepth && y > Shape.baseY
                   && Shape.CaveDistance(new float3(xz.x, y - StepY, xz.y), ground) < 0f)
                y -= StepY;
            Samples[i] = new float4(xz.x, xz.y, y, 1f);
        }
    }
    /// <summary>
    /// Поле накату (WaterReactor.ShoreField) — той самий алгоритм у Burst: x — відстань до берега (−1 — озеро),
    /// yz — напрям, у якому росте фаза, w — 1 + шлях хвилі від краю моря (0 — накату немає).
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal struct ShoreFieldJob : IJob
    {
        [ReadOnly] public NativeArray<float> Levels, Ground;
        public int N, SeaOn;
        public float Cell, Sea, JitterCos, JitterSin, LowLand;
        public float2 Wind;
        public NativeArray<float4> Shore;
        public NativeArray<float> Prop;
        public NativeArray<byte> SeaMask;
        [DeallocateOnJobCompletion] public NativeArray<float> Dist;
        [DeallocateOnJobCompletion] public NativeArray<byte> River;
        [DeallocateOnJobCompletion] public NativeArray<int> Queue;

        private const float Inf = 1e6f;

        public void Execute()
        {
            int n = N, stride = n + 1, count = stride * stride;
            bool anyDry = false;
            for (int i = 0; i < count; i++)
            {
                bool dry = Ground[i] > -1e5f && Ground[i] >= Levels[i];
                Dist[i] = dry ? 0f : Inf;
                anyDry |= dry;
                SeaMask[i] = 0;
                Prop[i] = Inf;
            }
            if (!anyDry)
            {
                for (int i = 0; i < count; i++) Shore[i] = float4.zero;
                return;
            }
            float d1 = Cell, d2 = Cell * 1.41421356f;
            Chamfer(Dist, n, d1, d2, false);
            for (int i = 0; i < count; i++) River[i] = (byte)(Levels[i] > Sea + 0.01f ? 1 : 0);
            if (SeaOn != 0)
            {
                int head = 0, tail = 0;
                for (int z = 0; z <= n; z++)
                for (int x = 0; x <= n; x++)
                {
                    if (x != 0 && z != 0 && x != n && z != n) continue;
                    int i = x + stride * z;
                    if (Dist[i] > 0f && River[i] == 0 && SeaMask[i] == 0) { SeaMask[i] = 1; Queue[tail++] = i; }
                }
                while (head < tail)
                {
                    int i = Queue[head++];
                    int x = i % stride, z = i / stride;
                    if (x > 0) TrySea(i - 1, ref tail);
                    if (x < n) TrySea(i + 1, ref tail);
                    if (z > 0) TrySea(i - stride, ref tail);
                    if (z < n) TrySea(i + stride, ref tail);
                }
            }
            float2 travel = Travel(n, stride);
            float minDot = float.MaxValue;
            bool anySource = false;
            for (int pass = 0; pass < 2 && !anySource; pass++)
            {
                for (int z = 0; z <= n; z++)
                for (int x = 0; x <= n; x++)
                {
                    if (x != 0 && z != 0 && x != n && z != n) continue;
                    int i = x + stride * z;
                    if (SeaMask[i] == 0) continue;
                    var nside = new float2(x == 0 ? -1f : x == n ? 1f : 0f, z == 0 ? -1f : z == n ? 1f : 0f);
                    if (pass == 0 && math.dot(nside, travel) > -0.05f) continue;
                    float dp = math.dot(new float2(x, z) * Cell, travel);
                    Prop[i] = dp;
                    minDot = math.min(minDot, dp);
                    anySource = true;
                }
            }
            if (anySource)
                for (int i = 0; i < count; i++) if (Prop[i] < Inf * 0.5f) Prop[i] -= minDot;
            for (int pass = 0; pass < 3; pass++) Chamfer(Prop, n, d1, d2, true);

            for (int z = 0; z <= n; z++)
            for (int x = 0; x <= n; x++)
            {
                int i = x + stride * z;
                if (SeaMask[i] == 0 && River[i] == 0 && Dist[i] > 0f) { Shore[i] = new float4(-1f, 0f, 0f, 0f); continue; }
                float d = Dist[i];
                if (SeaMask[i] != 0 && Prop[i] < Inf * 0.5f)
                {
                    float pc = Prop[i];
                    float2 g = Grad(x, z, i, n, stride, pc);
                    Shore[i] = new float4(math.min(d, 500f), -g.x, -g.y, 1f + math.min(pc, 2000f));
                    continue;
                }
                if (d <= 0f && Ground[i] < Levels[i] + LowLand && NearSea(x, z, n, 4))
                {
                    float sum = 0f; int cnt = 0;
                    for (int dz = -4; dz <= 4; dz++)
                    for (int dx = -4; dx <= 4; dx++)
                    {
                        int xx = x + dx, zz = z + dz;
                        if (xx < 0 || zz < 0 || xx > n || zz > n) continue;
                        int j = xx + stride * zz;
                        if (SeaMask[j] == 0 || Prop[j] >= Inf * 0.5f) continue;
                        sum += Prop[j]; cnt++;
                    }
                    if (cnt == 0) { Shore[i] = float4.zero; continue; }
                    float pc = sum / cnt;
                    float2 g = Grad(x, z, i, n, stride, pc);
                    Shore[i] = new float4(0f, -g.x, -g.y, 1f + pc);
                    continue;
                }
                Shore[i] = float4.zero;
            }
        }

        private void TrySea(int j, ref int tail)
        {
            if (SeaMask[j] != 0 || River[j] != 0 || Dist[j] <= 0f) return;
            SeaMask[j] = 1;
            Queue[tail++] = j;
        }

        private float PropAt(int j, float fallback) => SeaMask[j] != 0 && Prop[j] < Inf * 0.5f ? Prop[j] : fallback;

        private float2 Grad(int x, int z, int i, int n, int stride, float pc)
        {
            float gx = (PropAt(x < n ? i + 1 : i, pc) - PropAt(x > 0 ? i - 1 : i, pc)) / (2f * Cell);
            float gz = (PropAt(z < n ? i + stride : i, pc) - PropAt(z > 0 ? i - stride : i, pc)) / (2f * Cell);
            float2 g = new float2(gx, gz);
            return math.lengthsq(g) > 1e-8f ? math.normalize(g) : g;
        }

        private bool NearSea(int x, int z, int n, int r)
        {
            int stride = n + 1;
            for (int dz = -r; dz <= r; dz++)
            for (int dx = -r; dx <= r; dx++)
            {
                int xx = x + dx, zz = z + dz;
                if (xx < 0 || zz < 0 || xx > n || zz > n) continue;
                if (SeaMask[xx + stride * zz] != 0) return true;
            }
            return false;
        }

        private float2 Travel(int n, int stride)
        {
            float l = 0f, r = 0f, b = 0f, f = 0f;
            for (int k = 0; k <= n; k++)
            {
                if (SeaMask[0 + stride * k] != 0) l++;
                if (SeaMask[n + stride * k] != 0) r++;
                if (SeaMask[k] != 0) b++;
                if (SeaMask[k + stride * n] != 0) f++;
            }
            float inv = 1f / (n + 1);
            var fromSea = new float2((r - l) * inv, (f - b) * inv);
            float2 wind = math.lengthsq(Wind) < 1e-6f ? new float2(1f, 0f) : math.normalize(Wind);
            float2 travel = -fromSea * 1.5f + wind * 0.6f;
            if (math.lengthsq(travel) < 1e-6f) travel = wind;
            travel = math.normalize(travel);
            return new float2(travel.x * JitterCos - travel.y * JitterSin, travel.x * JitterSin + travel.y * JitterCos);
        }

        // Фаска 3×3 (два проходи); seaOnly — лише по морських вузлах (шлях хвилі).
        private void Chamfer(NativeArray<float> a, int n, float d1, float d2, bool seaOnly)
        {
            int stride = n + 1;
            for (int z = 0; z <= n; z++)
            for (int x = 0; x <= n; x++)
            {
                int i = x + stride * z;
                if (seaOnly && SeaMask[i] == 0) continue;
                float d = a[i];
                if (x > 0) d = math.min(d, a[i - 1] + d1);
                if (z > 0)
                {
                    d = math.min(d, a[i - stride] + d1);
                    if (x > 0) d = math.min(d, a[i - stride - 1] + d2);
                    if (x < n) d = math.min(d, a[i - stride + 1] + d2);
                }
                a[i] = d;
            }
            for (int z = n; z >= 0; z--)
            for (int x = n; x >= 0; x--)
            {
                int i = x + stride * z;
                if (seaOnly && SeaMask[i] == 0) continue;
                float d = a[i];
                if (x < n) d = math.min(d, a[i + 1] + d1);
                if (z < n)
                {
                    d = math.min(d, a[i + stride] + d1);
                    if (x < n) d = math.min(d, a[i + stride + 1] + d2);
                    if (x > 0) d = math.min(d, a[i + stride - 1] + d2);
                }
                a[i] = d;
            }
        }
    }
}

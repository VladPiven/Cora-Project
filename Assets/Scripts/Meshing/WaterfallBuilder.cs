using System.Collections;
using System.Collections.Generic;
using Cora.Shape;
using Cora.World;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace Cora.Meshing
{
    /// <summary>
    /// Водоспади (Пакет 3, Етап 3). Після кожної перебудови рельєфу шукає місця й будує стрічки води:
    /// • уступи й кручі рельєфу (зокрема краї островів і скелі над морем) — бровка, під якою земля різко падає;
    ///   траєкторія — струмінь, що зривається з бровки й падає (там, де скеля — стікає по ній);
    /// • пороги річки в каньйоні — де рівень води круто спадає (біла вода поверх похилої поверхні річки);
    /// • шахта печери — вода падає з отвору в залу (в озеро чи на дно).
    /// Кількість — від вологості, розміру арени й кількості придатних місць (seed). Частина — широкі завіси,
    /// частина — кілька струменів. У холоді — замерзлі (шейдер плавно «замерзає / тане», коли клімат змінюється).
    /// Внизу — кільце піни й туман бризок. Усе — один меш (сотні вершин), шейдер Cora/Waterfall.
    /// Перевірено в sim/waterfalls.py (пошук бровок, траєкторія, кількість).
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class WaterfallBuilder : MonoBehaviour
    {
        [SerializeField] private Shader shader;
        [Tooltip("Сітка пошуку місць по арені (вузлів уздовж сторони).")]
        [SerializeField, Range(48, 160)] private int detectResolution = 96;
        [Tooltip("Найбільше водоспадів у сцені.")]
        [SerializeField, Range(0, 16)] private int maxFalls = 9;
        [Tooltip("Скільки водоспадів при повній вологості на арені 40 м (на більших — більше, ∝ √розміру).")]
        [SerializeField, Range(0.5f, 8f)] private float fallsAtFullHumidity = 4f;

        private DioramaMeshReactor _diorama;
        private Mesh _mesh;
        private Material _mat;
        private MeshRenderer _renderer;
        private WorldShape _s;
        private float _frozen, _frozenTarget;

        private readonly List<Vector3> _v = new List<Vector3>(2048);
        private readonly List<Vector3> _n = new List<Vector3>(2048);
        private readonly List<Vector4> _t = new List<Vector4>(2048);
        private readonly List<Vector4> _uv0 = new List<Vector4>(2048);
        private readonly List<Vector4> _uv1 = new List<Vector4>(2048);
        private readonly List<int> _idx = new List<int>(6144);
        private float _extra;   // наскільки вершинний шейдер виходить за меш (білборди бризок, ширшання) — для меж

        private static readonly int FrozenId = Shader.PropertyToID("_Frozen");

        /// <summary>Скільки водоспадів у поточній сцені (для налагодження / UI).</summary>
        public static int Count { get; private set; }

        private enum Kind { Cliff, River, Shaft, Cave }

        private struct Fall
        {
            public Kind kind;
            public float score;
            public Vector3 lip;
            public List<Vector3> rows;   // центр стрічки по рядах (від бровки донизу)
            public List<Vector3> sides;  // горизонтальний напрям «поперек» у кожному ряду
            public float halfWidth;
            public float drop;
            public bool baseWater;
            public bool island;          // з відірваного острова
        }

        private void Awake()
        {
            _renderer = GetComponent<MeshRenderer>();
            _mesh = new Mesh { name = "Cora Waterfalls" };
            GetComponent<MeshFilter>().sharedMesh = _mesh;
            if (shader == null) shader = Shader.Find("Cora/Waterfall");
            if (shader != null) _mat = new Material(shader) { name = "Cora Waterfall (runtime)" };
            _renderer.sharedMaterial = _mat;
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.enabled = false;
        }

        private void OnEnable()
        {
            _diorama = DioramaMeshReactor.Instance != null ? DioramaMeshReactor.Instance : FindAnyObjectByType<DioramaMeshReactor>();
            if (_diorama == null) return;
            _diorama.MeshRebuilt += Rebuild;
            if (_diorama.HasMesh) Rebuild();
        }

        private void OnDisable()
        {
            if (_diorama != null) _diorama.MeshRebuilt -= Rebuild;
            if (_job != null) { StopCoroutine(_job); _job = null; }
            _caveMode = false;
            _notchCount = 0;
            PushNotches();                      // рельєф без улоговин, коли водоспадів немає
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
            if (_mat != null) Destroy(_mat);
        }

        private void Update()
        {
            if (_mat == null) return;
            var m = WorldEvaluationManager.Instance;
            if (m != null)
                _frozenTarget = m.Get(ClimateVars.SurfClimate) <= -0.5f || m.Get(ClimateVars.SeaFrozen) >= 0.5f ? 1f : 0f;
            _frozen = Mathf.MoveTowards(_frozen, _frozenTarget, Time.deltaTime / 2.5f);   // замерзає / тане за ~2.5 с
            _mat.SetFloat(FrozenId, _frozen);
        }

        // =====================================================================

        // Земля як на меші — з тераформом плану (дворики, дороги, пляжики в каньйоні): інакше водоспад ставав туди,
        // де земля була б без тераформу.
        // Знімок висот поверхні мешу (з тераформом) на момент перебудови: пошук розтягнуто на кілька кадрів, а збирач
        // мешу тим часом може почати нову збірку.
        private float[] _gSnap = new float[0];
        private GridInfo _gGrid;
        private bool _gOk;
        private readonly IslandGrid _islSnap = new IslandGrid();
        private readonly CaveGrid _caveSnap = new CaveGrid();
        private readonly List<float4> _obst = new List<float4>();
        private readonly List<float> _obstH = new List<float>();

        private float Ground(float x, float z)
        {
            if (!_gOk) return -1e4f;
            var g = _gGrid;
            float gx = Mathf.Clamp((x - g.origin.x) / g.cell, 0f, g.nx - 1.001f);
            float gz = Mathf.Clamp((z - g.origin.z) / g.cell, 0f, g.nz - 1.001f);
            int x0 = (int)gx, z0 = (int)gz;
            float fx = gx - x0, fz = gz - z0;
            int i = x0 + g.nx * z0;
            return Mathf.Lerp(Mathf.Lerp(_gSnap[i], _gSnap[i + 1], fx), Mathf.Lerp(_gSnap[i + g.nx], _gSnap[i + g.nx + 1], fx), fz);
        }

        private bool Snapshot()
        {
            _gOk = false;
            if (!_diorama.TryGetSurfaceGrounds(out NativeArray<float> fg, out GridInfo grid)) return false;
            if (_gSnap.Length != fg.Length) _gSnap = new float[fg.Length];
            fg.CopyTo(_gSnap);
            _gGrid = grid;
            _gOk = true;
            _islSnap.CopyFrom(_diorama.IslandGrid);
            _caveSnap.CopyFrom(_diorama.CaveGrid);
            _obst.Clear(); _obstH.Clear();
            var tf = _diorama.CurrentTerraform;
            if (tf != null) { _obst.AddRange(tf.obstacles); _obstH.AddRange(tf.obstacleH); }
            return true;
        }

        // Пошук розтягнуто на кадри: не більше ~3 мс підряд на головному потоці.
        private readonly System.Diagnostics.Stopwatch _slice = new System.Diagnostics.Stopwatch();
        private double _activeMs;
        private const double SliceMs = 3.0;
        private bool SliceDue()
        {
            if (_slice.Elapsed.TotalMilliseconds < SliceMs) return false;
            _activeMs += _slice.Elapsed.TotalMilliseconds;
            return true;
        }
        private Coroutine _job;

        // Режим печери: «земля» — дно печери (сітка, порахована FindSurfaceY з порожнини), вода — печерне озеро.
        private bool _caveMode;
        private float[] _caveH;
        private int _caveN;
        private float2 _caveLo;
        private float _caveCell;

        private float CaveFloor(float x, float z)
        {
            float gx = (x - _caveLo.x) / _caveCell, gz = (z - _caveLo.y) / _caveCell;
            if (gx < 0f || gz < 0f || gx > _caveN - 1.001f || gz > _caveN - 1.001f) return 1e4f;   // поза сіткою — «стіна»
            int x0 = (int)gx, z0 = (int)gz;
            float fx = gx - x0, fz = gz - z0;
            float a = _caveH[x0 + _caveN * z0], b = _caveH[x0 + 1 + _caveN * z0];
            float c = _caveH[x0 + _caveN * (z0 + 1)], d = _caveH[x0 + 1 + _caveN * (z0 + 1)];
            if (a > 1e3f || b > 1e3f || c > 1e3f || d > 1e3f) return 1e4f;                          // поруч камінь — «стіна»
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
        }

        /// <summary>
        /// Верхня поверхня під висотою yMax: земля (TrySampleGround її дає без відірваних островів) або верх острова,
        /// якщо точка над островом і він нижче yMax. Так видно бровки островів і струмінь не «бачить» острів над собою.
        /// </summary>
        private float Top(float x, float z, float yMax = float.MaxValue)
        {
            if (_caveMode) return CaveFloor(x, z);
            float g = Ground(x, z);
            if (_s.islands.Length == 0) return g;
            float2 xz = new float2(x, z);
            // Спільна сітка верхів островів (Burst, раз на форму) — замість шуму висот у кожному кроці траєкторії.
            var ig = _islSnap;
            if (ig.valid)
            {
                float t = ig.TopAt(xz);
                return !float.IsNaN(t) && t <= yMax + 0.1f ? Mathf.Max(g, t) : g;
            }
            float hn = float.NaN;
            for (int i = 0; i < _s.islands.Length; i++)
            {
                var isl = _s.islands[i];
                if (isl.detach <= 1e-3f || math.lengthsq(xz - isl.center) > (isl.radius * 1.3f) * (isl.radius * 1.3f)) continue;
                if (float.IsNaN(hn)) hn = _s.HeightNoise(xz);
                float4 col = _s.IslandColumn(xz, hn, i);
                if (col.w > 0.5f && col.z < 0f && col.x <= yMax + 0.1f) g = Mathf.Max(g, col.x);
            }
            return g;
        }
        private float WaterAt(float x, float z) =>
            _caveMode ? (_s.caveLake > 0.01f ? _s.caveLakeLevel : -1e6f) : _s.WaterLevelAt(new float2(x, z));

        private static float Hash01(int seed, int a, int b)
        {
            uint h = math.hash(new int3(seed, a, b));
            return (h & 0xFFFFFF) / 16777215f;
        }

        private void Rebuild()
        {
            if (_job != null) { StopCoroutine(_job); _job = null; }
            _caveMode = false;
            if (!isActiveAndEnabled) return;
            _job = StartCoroutine(RebuildRoutine());
        }

        private IEnumerator RebuildRoutine()
        {
            _slice.Restart();
            _activeMs = 0;
            {
                _v.Clear(); _n.Clear(); _t.Clear(); _uv0.Clear(); _uv1.Clear(); _idx.Clear();
                Count = 0;
                _extra = 1f;
                _notchCount = 0;
                var m = WorldEvaluationManager.Instance;
                if (m == null || _mat == null) { Apply(); _job = null; yield break; }
                // Проміжні збірки (перетікання рельєфу, перетягування повзунків) — водоспади ховаємо й не шукаємо:
                // і дешевше, і не «стрибають»; на фінальній збірці — заново.
                if (_diorama.LastBuildPreview) { Apply(); _job = null; yield break; }
                if (!Snapshot()) { Apply(); _job = null; yield break; }
                Apply();                                  // старі водоспади ховаємо, поки шукаємо нові (кілька кадрів)
                _s = _diorama.CurrentShape;
                float arena = Mathf.Max(m.Get(WorldVars.ArenaSize), 4f);
                float humidity = m.Get(WorldVars.Humidity);
                int seed = m.Seed;
                _frozenTarget = m.Get(ClimateVars.SurfClimate) <= -0.5f || m.Get(ClimateVars.SeaFrozen) >= 0.5f ? 1f : 0f;
                _frozen = _frozenTarget;   // після перебудови — одразу в правильному стані

                // Скільки: вологість (smoothstep −0.3…0.8) × (1.5 + 2.5·√(арена/40)) / 4 × налаштування; округлення — за seed.
                float hf = Smooth(-0.3f, 0.8f, humidity);
                if (m.Get(ClimateVars.SeaDry) >= 0.5f || m.Get(ClimateVars.SurfVolcanic) >= 0.6f) hf = 0f;
                float want = hf * (1.5f + 2.5f * Mathf.Sqrt(arena / 40f)) * (fallsAtFullHumidity / 4f);
                int n = Mathf.Min(maxFalls, Mathf.FloorToInt(want + Hash01(seed, 71, 3)));
                if (n <= 0) { Apply(); _job = null; yield break; }

                float k = arena / 40f;
                // Земля пішла в хмари (Verticality → +1): водоспади з островів закінчуються в морі хмар, а не летять
                // сотні метрів до опущеної землі (раніше — тисячі кроків траєкторії на кожного кандидата).
                float vert = m.Get(WorldVars.Verticality);
                float voidIsle = Smooth(0.78f, 1f, vert);
                _voidFloor = voidIsle > 0.3f
                    ? _s.terrainMin + 0.1f * Mathf.Max(_s.terrainMax - _s.terrainMin, 0.5f) + 0.15f * arena
                    : float.NegativeInfinity;
                var cands = new List<Fall>();
                var it = FindCliffFalls(arena, k, seed, cands);
                while (it.MoveNext()) { yield return null; _slice.Restart(); }
                FindRiverFalls(k, seed, cands);
                FindShaftFalls(k, seed, cands);
                FindCaveFalls(k, seed, cands);
                // Будівлі плану (хати, ключові споруди, мости островів): водоспад не тече крізь них (sim/wf_obstacles.py).
                cands.RemoveAll(HitsBuilding);

                // Вибір: жадібно за оцінкою, з мінімальною відстанню; поруч із уже вибраним (до ~3 відстаней) оцінка
                // нижча — щоб не ставало кілька однакових водоспадів уздовж однієї кручі.
                float spacing = Mathf.Max(6f, 0.12f * arena);
                var chosen = new List<Fall>();
                var used = new bool[cands.Count];
                bool haveCave = false, haveIsland = false;
                while (chosen.Count < n)
                {
                    int bi = -1; float bs = 0f;
                    for (int ci = 0; ci < cands.Count; ci++)
                    {
                        if (used[ci]) continue;
                        var c = cands[ci];
                        float sc = c.score;
                        // Печера й острови — щоб водоспад там був, якщо місце є: перший такий — з перевагою ×3.
                        if (!haveCave && (c.kind == Kind.Cave || c.kind == Kind.Shaft)) sc *= 3f;
                        if (!haveIsland && c.island) sc *= 3f;
                        bool ok = true;
                        foreach (var o in chosen)
                        {
                            float dd = Vector2.Distance(new Vector2(c.lip.x, c.lip.z), new Vector2(o.lip.x, o.lip.z));
                            if (dd < spacing) { ok = false; break; }
                            float q = dd / (3f * spacing);
                            sc *= 1f - 0.5f * Mathf.Exp(-q * q);
                        }
                        if (!ok) { used[ci] = true; continue; }
                        if (sc > bs) { bs = sc; bi = ci; }
                    }
                    if (bi < 0) break;
                    used[bi] = true;
                    chosen.Add(cands[bi]);
                    haveCave |= cands[bi].kind == Kind.Cave || cands[bi].kind == Kind.Shaft;
                    haveIsland |= cands[bi].island;
                }
                for (int i = 0; i < chosen.Count; i++) BuildFall(chosen[i], seed, i, k);
                Count = chosen.Count;
                Apply();
                _activeMs += _slice.Elapsed.TotalMilliseconds;
                CoraTiming.Add("Waterfalls (сумарно по кадрах)", _activeMs);
                _job = null;
            }
        }

        private void Apply()
        {
            PushNotches();                      // без водоспадів — без улоговин (рахунок 0)
            _mesh.Clear();
            _renderer.enabled = _v.Count > 0;
            if (_v.Count == 0) return;
            _mesh.indexFormat = _v.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            _mesh.SetVertices(_v);
            _mesh.SetNormals(_n);
            _mesh.SetTangents(_t);
            _mesh.SetUVs(0, _uv0);
            _mesh.SetUVs(1, _uv1);
            _mesh.SetTriangles(_idx, 0, true);
            var b = _mesh.bounds;
            b.Expand(2f * _extra + 1f);         // ширшання від дощу, туман бризок — у вершинному шейдері
            _mesh.bounds = b;
        }

        private static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        // ===================================================================== 1. Кручі й уступи

        private static readonly Vector2Int[] s_Dirs =
        {
            new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1),
            new Vector2Int(1, 1), new Vector2Int(1, -1), new Vector2Int(-1, 1), new Vector2Int(-1, -1),
        };

        /// <summary>
        /// Бровка або будь-який ряд стрічки — у циліндрі будівлі: радіус сліду + півширина + 0.6 м,
        /// по висоті від основи − 1.5 до верху + 1.5 м.
        /// </summary>
        private bool HitsBuilding(Fall f)
        {
            if (_obst.Count == 0 || f.rows == null) return false;
            for (int k = 0; k < _obst.Count; k++)
            {
                float4 o = _obst[k];
                float h = _obstH[k];
                float rr = o.z + f.halfWidth + 0.6f;
                if (Near(f.lip, o, rr, h)) return true;
                foreach (var p in f.rows) if (Near(p, o, rr, h)) return true;
            }
            return false;
        }

        private static bool Near(Vector3 p, float4 o, float rr, float h)
        {
            float dx = p.x - o.x, dz = p.z - o.y;
            return dx * dx + dz * dz < rr * rr && p.y > o.w - 1.5f && p.y < o.w + h + 1.5f;
        }

        private IEnumerator FindCliffFalls(float arena, float k, int seed, List<Fall> outList)
        {
            int G = detectResolution;
            float half = _s.half > 1f ? _s.half : 0.5f * arena;     // півсторона арени — як у форми світу
            float cell = 2f * half / G;
            var H = new float[G * G];
            for (int j = 0; j < G; j++)
            {
                for (int i = 0; i < G; i++)
                    H[i + j * G] = Top(-half + (i + 0.5f) * cell, -half + (j + 0.5f) * cell);
                if (SliceDue()) yield return null;
            }

            // Мінімальний перепад: 1.8 м на арені 40 м, ∝ арені на великих; на малих — менший (до 0.5 м на 4-метровій).
            float minDrop = Mathf.Max(0.5f, Mathf.Max(1.8f * Mathf.Min(k, 1f), 1.6f * k));
            const int L = 3;
            var pre = new List<(float s, int i, int j, Vector2Int d)>();
            int R = Mathf.Max(3, Mathf.RoundToInt(0.12f * G));   // «водозбір» позаду бровки
            for (int j = L; j < G - L; j++)
            for (int i = L; i < G - L; i++)
            {
                float h0 = H[i + j * G];
                float x = -half + (i + 0.5f) * cell, z = -half + (j + 0.5f) * cell;
                if (h0 < -1e3f || h0 < WaterAt(x, z) + 0.3f) continue;
                float best = 0f; Vector2Int bd = default;
                foreach (var d in s_Dirs)
                {
                    float drop = h0 - H[(i + d.x * L) + (j + d.y * L) * G];
                    float up = H[(i - d.x) + (j - d.y) * G];
                    if (drop >= minDrop && up >= h0 - 0.3f && drop > best) { best = drop; bd = d; }
                }
                if (best <= 0f) continue;
                // Звідки вода: вища земля позаду бровки (гора над уступом) — бонус; острів / плато без гори — теж можна.
                int bi = Mathf.Clamp(i - bd.x * R, 0, G - 1), bj = Mathf.Clamp(j - bd.y * R, 0, G - 1);
                float catchment = Mathf.Clamp01((H[bi + bj * G] - h0) / (4f * k));
                pre.Add((Mathf.Pow(best, 0.7f) * (1f + 0.8f * catchment) * (0.75f + 0.5f * Hash01(seed, i, j)), i, j, bd));
            }
            // Попередній відбір (без трасування) — до ~2× найбільшої кількості, рознесених у просторі.
            pre.Sort((a, b) => b.s.CompareTo(a.s));
            float spacing = Mathf.Max(5f, 0.1f * arena);
            var keep = new List<(float s, int i, int j, Vector2Int d)>();
            foreach (var p in pre)
            {
                if (keep.Count >= 2 * maxFalls + 2) break;
                float x = (p.i + 0.5f) * cell, z = (p.j + 0.5f) * cell;
                bool ok = true;
                foreach (var q in keep)
                    if (Mathf.Abs((q.i + 0.5f) * cell - x) < spacing && Mathf.Abs((q.j + 0.5f) * cell - z) < spacing) { ok = false; break; }
                if (ok) keep.Add(p);
            }
            foreach (var p in keep)
            {
                if (SliceDue()) yield return null;
                // Точна бровка: від центру клітинки вперед, доки земля ще на висоті (не далі за клітинку).
                Vector2 d = new Vector2(p.d.x, p.d.y).normalized;
                float x = -half + (p.i + 0.5f) * cell, z = -half + (p.j + 0.5f) * cell;
                float h0 = Top(x, z);
                for (int s = 0; s < 8; s++)
                {
                    float nx = x + d.x * cell * 0.15f, nz = z + d.y * cell * 0.15f;
                    float nh = Top(nx, nz);
                    if (nh < h0 - 0.25f) break;
                    x = nx; z = nz; h0 = Mathf.Max(h0, nh);
                }
                bool fromIsland = h0 > Ground(x, z) + 0.5f;
                if (fromIsland) { x += d.x * cell * 0.15f; z += d.y * cell * 0.15f; }   // крок за край — далі прямовисно
                if (!Trace(new Vector3(x, h0, z), d, k, half, minDrop, out var rows, out var sides, out bool water, fromIsland)) continue;
                float drop = h0 - rows[rows.Count - 1].y;
                if (drop < minDrop * 0.8f) continue;
                // Круте саме падіння біля бровки (далі вода може довго стікати схилом до справжнього низу).
                float steep = 0f;
                for (int r = 1; r < rows.Count; r++)
                {
                    float dy = h0 - rows[r].y;
                    if (dy < minDrop * 0.8f) continue;
                    float run = Vector2.Distance(new Vector2(rows[r].x, rows[r].z), new Vector2(x, z));
                    steep = dy / Mathf.Max(run, 0.1f);
                    break;
                }
                if (steep < 0.8f) continue;                                   // полого — це схил, а не водоспад
                float hw = Mathf.Lerp(0.3f, 0.9f, Hash01(seed, p.i * 7, p.j * 3)) * Mathf.Pow(k, 0.45f);
                if (Hash01(seed, p.i, p.j * 11) < 0.4f) hw *= Mathf.Lerp(2f, 3.5f, Hash01(seed, p.j, p.i));   // частина — широкі завіси
                outList.Add(new Fall
                {
                    kind = Kind.Cliff, lip = new Vector3(x, h0, z), rows = rows, sides = sides, halfWidth = hw, drop = drop, baseWater = water,
                    island = fromIsland,
                    score = p.s * (0.5f + Mathf.Min(steep, 3f)) * (water ? 1.4f : 1f),
                });
            }
        }

        /// <summary>
        /// Траєкторія від бровки до справжнього низу. Спершу — вільне падіння (горизонтальна швидкість уздовж d);
        /// на землі — стікання за рельєфом: напрям униз за градієнтом (з інерцією), зі сходинки — знову падіння.
        /// На рівному, у ямці чи перед підйомом — пошук нижчої землі довкола (кільця 0.6 / 1.5 / 3·√k м): полиця на схилі
        /// чи дрібна западина не зупиняє воду. Кінець — вода або улоговина (нижчої землі довкола немає).
        /// Край діорами — не водоспад. Перевірено в sim/waterfall_trace3.py (гора з полицею, чаша, схил до краю).
        /// </summary>
        private float _voidFloor = float.NegativeInfinity;

        private bool Trace(Vector3 lip, Vector2 d, float k, float half, float minDrop,
                           out List<Vector3> rows, out List<Vector3> sides, out bool water, bool vertical = false)
        {
            rows = new List<Vector3>(64);
            sides = new List<Vector3>(64);
            water = false;
            float sk = Mathf.Sqrt(k);
            float vh = 1.2f * sk, vy = 0f;
            const float g = 9.81f;
            float ds = 0.3f * sk, stepAir = 0.08f * sk, stepGr = 0.2f * sk, e = 0.35f * sk;
            float margin = Mathf.Min(0.5f, 0.03f * half * 2f);
            Vector2 dir = d.normalized;
            Vector3 p = lip + Vector3.up * 0.06f;                    // та сама висота над землею, що й під час стікання
            rows.Add(p); sides.Add(new Vector3(-dir.y, 0f, dir.x));
            bool onGround = false;
            float lowest = p.y;
            int noDesc = 0;
            for (int it = 0; it < 1500; it++)
            {
                Vector3 q;
                float gr, slope = 1f;
                if (onGround)
                {
                    float gx = (Top(p.x + e, p.z, p.y) - Top(p.x - e, p.z, p.y)) / (2f * e);
                    float gz = (Top(p.x, p.z + e, p.y) - Top(p.x, p.z - e, p.y)) / (2f * e);
                    slope = Mathf.Sqrt(gx * gx + gz * gz);
                    if (slope > 0.08f) dir = (dir * 0.55f + new Vector2(-gx, -gz) / slope * 0.45f).normalized;
                    q = p + new Vector3(dir.x * stepGr, 0f, dir.y * stepGr);
                    gr = Top(q.x, q.z, p.y + 0.3f);
                    if (gr + 0.06f > p.y + 0.03f)
                    {
                        // Попереду вище — вгору вода не тече: шукаємо нижчий прохід довкола, інакше тут кінець.
                        if (noDesc < 40 && FindLower(p, 0.05f, dir, sk, out Vector2 nd)) { dir = nd; noDesc++; continue; }
                        if (lip.y - p.y > minDrop * 0.8f) { rows.Add(p); sides.Add(new Vector3(-dir.y, 0f, dir.x)); return rows.Count >= 3; }
                        return false;
                    }
                    if (gr + 0.06f < p.y - stepGr * 1.3f) { onGround = false; vy = -0.3f * vh; q.y = p.y - 0.01f; }   // зі сходинки — падає
                    else q.y = gr + 0.06f;
                }
                else
                {
                    // З літаючого острова: щойно вода зірвалася з краю — падає прямовисно (вітер зносить її в шейдері).
                    if (vertical && it > 0) vh = Mathf.Min(vh, 0.05f * sk);
                    float speed = Mathf.Sqrt(vh * vh + vy * vy);
                    float dt = Mathf.Clamp(stepAir / Mathf.Max(speed, 0.1f), 0.004f, 0.06f);
                    vy -= g * dt;
                    q = p + new Vector3(dir.x * vh * dt, vy * dt, dir.y * vh * dt);
                    gr = Top(q.x, q.z, p.y);
                    if (gr > p.y - 0.03f)
                    {
                        // Попереду стіна (вища за струмінь) — вода не «вистрибує» на неї, а падає вздовж неї.
                        vh = 0f;
                        q = p + new Vector3(0f, vy * dt, 0f);
                        gr = Top(q.x, q.z, p.y);
                    }
                    if (q.y < gr + 0.06f) { q.y = gr + 0.06f; onGround = true; vy = 0f; vh = Mathf.Max(vh, 1.6f * sk); }
                }
                if (Mathf.Abs(q.x) > half - margin || Mathf.Abs(q.z) > half - margin) return false;   // не за край діорами
                if (q.y < _voidFloor && lip.y - q.y > minDrop)
                {
                    rows.Add(q); sides.Add(new Vector3(-dir.y, 0f, dir.x));                         // зникає в морі хмар
                    return rows.Count >= 3;
                }
                float wl = WaterAt(q.x, q.z);
                if (wl > -1e5f && gr < wl && q.y <= wl + 0.01f)
                {
                    q.y = wl; rows.Add(q); sides.Add(new Vector3(-dir.y, 0f, dir.x));
                    water = true;
                    return rows.Count >= 3;
                }
                if (onGround)
                {
                    if (q.y < lowest - 0.02f) { lowest = q.y; noDesc = 0; } else noDesc++;
                    if (slope < 0.08f || noDesc >= 6)
                    {
                        // Рівно чи ямка: нижча земля поруч (полиця, мілка западина) — вода тече туди.
                        if (noDesc < 40 && FindLower(q, 0.15f, dir, sk, out Vector2 nd)) { dir = nd; lowest = q.y; }
                        else if (lip.y - q.y > minDrop * 0.8f) { rows.Add(q); sides.Add(new Vector3(-dir.y, 0f, dir.x)); return rows.Count >= 3; }
                        else return false;
                    }
                }
                if (Vector3.Distance(q, rows[rows.Count - 1]) >= ds) { rows.Add(q); sides.Add(new Vector3(-dir.y, 0f, dir.x)); }
                if (rows.Count > 260) return false;
                p = q;
            }
            return false;
        }

        /// <summary>Нижча земля довкола p (на ≥ need м нижче рівня води): кільця 0.6 / 1.5 / 3·√k м, 12 напрямків; перевага — уперед.</summary>
        private bool FindLower(Vector3 p, float need, Vector2 fwd, float sk, out Vector2 dir)
        {
            dir = fwd;
            float best = float.MaxValue;
            bool found = false;
            for (int ring = 0; ring < 3 && !found; ring++)
            {
                float R = (ring == 0 ? 0.6f : ring == 1 ? 1.5f : 3f) * sk;
                for (int i = 0; i < 12; i++)
                {
                    float a = i * Mathf.PI / 6f;
                    Vector2 dd = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    float h = Top(p.x + dd.x * R, p.z + dd.y * R, p.y);
                    if (h >= p.y - 0.06f - need) continue;
                    float sc = h - 0.3f * Vector2.Dot(dd, fwd);
                    if (sc < best) { best = sc; dir = dd; found = true; }
                }
            }
            return found;
        }

        // ===================================================================== 2. Пороги річки

        private void FindRiverFalls(float k, int seed, List<Fall> outList)
        {
            if (_s.riverActive < 0.5f || _s.riverLevels.Length < 4) return;
            int N = _s.riverLevels.Length;
            float2 perp = new float2(-_s.canyonDir.y, _s.canyonDir.x);
            float stepM = _s.riverDu * _s.canyonScaleXY;
            int flow = _s.canyonFlow > 0f ? 1 : -1;      // униз за течією — у бік гирла
            float minDrop = Mathf.Max(0.9f, 0.8f * Mathf.Sqrt(k));
            int i = 0;
            while (i < N - 1)
            {
                // Крутий відрізок: ухил ≥ 0.18 між сусідніми зразками.
                float g0 = Grad(i, flow, stepM);
                if (g0 < 0.18f) { i++; continue; }
                int a = i, b = i;
                while (b < N - 1 && Grad(b, flow, stepM) >= 0.12f) b++;
                i = b + 1;
                int top = flow > 0 ? a : b, bot = flow > 0 ? b : a;   // зразки: менший індекс — вище за течією, якщо flow > 0
                float drop = Mathf.Abs(_s.riverLevels[top] - _s.riverLevels[bot]);
                if (drop < minDrop) continue;
                var rows = new List<Vector3>();
                var sides = new List<Vector3>();
                int dir = bot > top ? 1 : -1;
                for (int s = top; ; s += dir)
                {
                    // Між зразками — по 3 проміжні ряди (русло звивається).
                    for (int sub = 0; sub < 3; sub++)
                    {
                        float fu = s + dir * sub / 3f;
                        if ((dir > 0 && fu > bot) || (dir < 0 && fu < bot)) break;
                        float u = _s.riverU0 + fu * _s.riverDu;
                        float2 axis = _s.canyonOffset + _s.canyonScaleXY * (u * _s.canyonDir + _s.Cline(u) * perp);
                        if (math.abs(axis.x) > _s.half - 1f || math.abs(axis.y) > _s.half - 1f) continue;
                        float lv = _s.RiverLevel(axis);
                        if (lv < -1e5f) continue;
                        float dc = _s.Cline(u + 0.25f) - _s.Cline(u - 0.25f);
                        float2 cr = math.normalize(perp - dc * 2f * _s.canyonDir);
                        rows.Add(new Vector3(axis.x, lv + 0.04f, axis.y));
                        sides.Add(new Vector3(cr.x, 0f, cr.y));
                    }
                    if (s == bot) break;
                }
                if (rows.Count < 3) continue;
                float hw = _s.riverChannel * 0.7f;                       // вужче за русло — не налазить на береги
                outList.Add(new Fall
                {
                    kind = Kind.River, lip = rows[0], rows = rows, sides = sides, halfWidth = hw, drop = drop, baseWater = true,
                    score = Mathf.Pow(drop, 0.7f) * 6f * (0.8f + 0.4f * Hash01(seed, a, 17)),   // річка — справжня вода: пріоритет
                });
            }
        }

        private float Grad(int i, int flow, float stepM)
        {
            if (i < 0 || i >= _s.riverLevels.Length - 1) return 0f;
            float d = (_s.riverLevels[i] - _s.riverLevels[i + 1]) * flow;   // спад у бік течії
            return d / Mathf.Max(stepM, 0.01f);
        }

        // ===================================================================== 4. Уступи всередині печери

        /// <summary>
        /// Водоспади в залі печери: дно печери — сітка 28×28 у межах сфери печери (FindSurfaceY з порожнини донизу);
        /// на ній — ті самі бровки й та сама траєкторія, що й назовні (вода — печерне озеро). Пріоритет ×1.5, щоб у
        /// печері, де є уступи, водоспад таки з'являвся.
        /// </summary>
        private void FindCaveFalls(float k, int seed, List<Fall> outList)
        {
            if (_s.hallStrength < 0.3f || _s.caveBoundRadius < 1f) return;
            const int N = 28;
            float half = _s.half;
            float r = _s.caveBoundRadius;
            float2 lo = math.max(_s.caveBoundCenter.xz - r, new float2(-half + 0.5f, -half + 0.5f));
            float2 hi = math.min(_s.caveBoundCenter.xz + r, new float2(half - 0.5f, half - 0.5f));
            float cell = math.cmax(hi - lo) / (N - 1);
            if (cell <= 0.05f) return;
            // Дно — зі спільної сітки печери (Burst, рахується раз разом із висотами стовпчиків); раніше тут був скан
            // FindSurfaceY по 784 стовпчиках на головному потоці — 0.1–0.6 с ривку в печерних сценах.
            var cg = _caveSnap;
            if (!cg.valid) return;
            if (_caveH == null || _caveH.Length != N * N) _caveH = new float[N * N];
            int found = 0;
            for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                float2 xz = lo + cell * new float2(i, j);
                float h = 1e4f;
                float y = cg.FloorAt(xz);
                // Лише всередині печери: дно нижче зовнішньої землі.
                if (!float.IsNaN(y) && y < Ground(xz.x, xz.y) - 0.6f
                    && math.lengthsq(new float3(xz.x, y, xz.y) - _s.caveBoundCenter) < r * r)
                { h = y; found++; }
                _caveH[i + N * j] = h;
            }
            if (found < 8) return;
            _caveN = N; _caveLo = lo; _caveCell = cell;
            _caveMode = true;
            try
            {
                float minDrop = Mathf.Max(0.8f, 0.9f * Mathf.Min(k, 1f) + 0.5f * Mathf.Max(k - 1f, 0f));
                var pre = new List<(float s, int i, int j, Vector2Int d)>();
                for (int j = 2; j < N - 2; j++)
                for (int i = 2; i < N - 2; i++)
                {
                    float h0 = _caveH[i + N * j];
                    if (h0 > 1e3f) continue;
                    float wl = WaterAt(0f, 0f);
                    if (h0 < wl + 0.3f) continue;
                    float best = 0f; Vector2Int bd = default;
                    foreach (var d in s_Dirs)
                    {
                        float hn = _caveH[(i + d.x * 2) + N * (j + d.y * 2)];
                        float up = _caveH[(i - d.x) + N * (j - d.y)];
                        if (hn > 1e3f || up > 1e3f) continue;
                        float drop = h0 - hn;
                        if (drop >= minDrop && up >= h0 - 0.3f && drop > best) { best = drop; bd = d; }
                    }
                    if (best > 0f) pre.Add((Mathf.Pow(best, 0.7f) * (0.75f + 0.5f * Hash01(seed, i + 500, j)), i, j, bd));
                }
                pre.Sort((a, b) => b.s.CompareTo(a.s));
                int tries = 0;
                foreach (var p in pre)
                {
                    if (++tries > 8) break;
                    Vector2 d = new Vector2(p.d.x, p.d.y).normalized;
                    float x = lo.x + cell * p.i, z = lo.y + cell * p.j, h0 = _caveH[p.i + N * p.j];
                    if (!Trace(new Vector3(x, h0, z), d, k, half, minDrop, out var rows, out var sides, out bool water)) continue;
                    float drop = h0 - rows[rows.Count - 1].y;
                    if (drop < minDrop * 0.8f) continue;
                    float hw = Mathf.Lerp(0.2f, 0.6f, Hash01(seed, p.i * 5, p.j * 9)) * Mathf.Pow(k, 0.45f);
                    outList.Add(new Fall
                    {
                        kind = Kind.Cave, lip = new Vector3(x, h0, z), rows = rows, sides = sides, halfWidth = hw, drop = drop, baseWater = water,
                        score = p.s * 1.5f * (water ? 1.4f : 1f),
                    });
                }
            }
            finally { _caveMode = false; }
        }

        // ===================================================================== 3. Шахта печери

        private void FindShaftFalls(float k, int seed, List<Fall> outList)
        {
            if (_s.hallStrength < 0.3f) return;
            for (int c = 0; c < _s.caveOpenings.Length; c++)
            {
                var cap = _s.caveOpenings[c];
                float3 hi = cap.a.y > cap.b.y ? cap.a : cap.b, lo = cap.a.y > cap.b.y ? cap.b : cap.a;
                if (hi.y - lo.y < 2f || math.distance(hi.xz, lo.xz) > (hi.y - lo.y) * 0.7f) continue;   // не вертикальний — не шахта
                float a = Hash01(seed, c, 5) * Mathf.PI * 2f;
                Vector2 off = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * cap.r * 0.55f;
                float x = hi.x + off.x, z = hi.z + off.y;
                float top = Ground(x, z);
                if (top < hi.y - cap.r * 2f) top = hi.y;                       // отвір: верх — на краю шахти
                // Дно під струменем; озеро — лише якщо його рівень вище дна саме тут (чаша може бути вбік).
                if (!_s.FindSurfaceY(new float2(x, z), lo.y + 0.5f, lo.y - 30f, 0.1f, out float floorY)) continue;
                bool water = _s.caveLake > 0.01f && _s.caveLakeLevel > floorY;
                float bottom = water ? _s.caveLakeLevel : floorY;
                if (top - bottom < 2f) continue;
                var rows = new List<Vector3>();
                var sides = new List<Vector3>();
                int nr = Mathf.Clamp(Mathf.CeilToInt((top - bottom) / (0.35f * Mathf.Sqrt(k))), 4, 120);
                Vector3 side = new Vector3(-off.y, 0f, off.x).normalized;
                for (int r = 0; r <= nr; r++)
                {
                    float t = r / (float)nr;
                    float y = Mathf.Lerp(top, bottom, t);
                    // Трохи від стіни шахти до центру, униз — пряма.
                    Vector2 o = off * (1f - 0.35f * Mathf.Sqrt(t));
                    rows.Add(new Vector3(hi.x + o.x, y, hi.z + o.y));
                    sides.Add(side);
                }
                outList.Add(new Fall
                {
                    kind = Kind.Shaft, lip = rows[0], rows = rows, sides = sides,
                    halfWidth = Mathf.Min(cap.r * 0.35f, 0.6f * Mathf.Pow(k, 0.45f)), drop = top - bottom, baseWater = water,
                    score = Mathf.Pow(top - bottom, 0.7f) * 3f,
                });
            }
        }

        // ===================================================================== Улоговина біля бровки (спільна з шейдером рельєфу)

        // Улоговина: жолоб уздовж напрямку стоку, найглибший на самій бровці, сходить нанівець угору на L м,
        // за бровкою — на 0.5·w; діє лише біля висоти бровки (стіна кручі нижче не деформується).
        // Ті самі формули — у CoraTerrainDisplace (CoraTerrainPreview.shader): рельєф і вода в жолобі збігаються.
        public const int MaxNotches = 16;
        private static readonly int NotchId = Shader.PropertyToID("_Cora_Notch");        // xyz — бровка, w — глибина D
        private static readonly int NotchDirId = Shader.PropertyToID("_Cora_NotchDir");  // xy — напрям стоку, z — напівширина w, w — довжина L
        private static readonly int NotchCountId = Shader.PropertyToID("_Cora_NotchCount");
        private readonly Vector4[] _notch = new Vector4[MaxNotches];
        private readonly Vector4[] _notchDir = new Vector4[MaxNotches];
        private int _notchCount;

        private static float SmoothF(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        public static float NotchDepth(Vector4 nt, Vector4 nd, Vector3 p)
        {
            float D = nt.w, w = nd.z, L = nd.w;
            float dx = p.x - nt.x, dz = p.z - nt.z;
            float a = dx * nd.x + dz * nd.y, c = -dx * nd.y + dz * nd.x;
            float vert = SmoothF(nt.y - 3f * D - 0.5f, nt.y - 0.5f * D, p.y);
            float shape = Mathf.Exp(-2f * (c / w) * (c / w)) * SmoothF(-L, -0.15f * L, a) * (1f - SmoothF(0f, 0.5f * w, a));
            return D * shape * vert;
        }

        private float NotchAt(Vector3 p)
        {
            float off = 0f;
            for (int i = 0; i < _notchCount; i++) off += NotchDepth(_notch[i], _notchDir[i], p);
            return off;
        }

        private void PushNotches()
        {
            for (int i = _notchCount; i < MaxNotches; i++) { _notch[i] = Vector4.zero; _notchDir[i] = new Vector4(1f, 0f, 1f, 1f); }
            Shader.SetGlobalVectorArray(NotchId, _notch);
            Shader.SetGlobalVectorArray(NotchDirId, _notchDir);
            Shader.SetGlobalFloat(NotchCountId, _notchCount);
        }

        // ===================================================================== Меш

        private const int Cols = 6;   // поперечний переріз: 7 вершин спереду (−1…1) + 5 ззаду — «лінза» з округлими краями

        private void BuildFall(Fall f, int seed, int index, float k)
        {
            float sk = Mathf.Sqrt(k);
            var rows = new List<Vector3>(f.rows);
            var sides = new List<Vector3>(f.sides);

            // Бровка кручі: улоговина в рельєфі (шейдер) і вода, що збігає в неї жолобом зверху.
            if (f.kind == Kind.Cliff && _notchCount < MaxNotches && rows.Count >= 2)
            {
                Vector2 d = new Vector2(rows[1].x - rows[0].x, rows[1].z - rows[0].z);
                if (d.sqrMagnitude < 1e-6f) d = new Vector2(-sides[0].z, sides[0].x);
                d.Normalize();
                float D = Mathf.Min(0.3f * sk, 0.5f * f.halfWidth);
                float w = f.halfWidth * 1.1f + 0.2f * sk;
                float L = Mathf.Max(1.2f * sk, 2.5f * f.halfWidth);
                var nt = new Vector4(f.lip.x, f.lip.y, f.lip.z, D);
                var nd = new Vector4(d.x, d.y, w, L);
                _notch[_notchCount] = nt; _notchDir[_notchCount] = nd; _notchCount++;
                // Ряди падіння біля бровки — опускаємо разом із рельєфом.
                for (int r = 0; r < rows.Count; r++) rows[r] -= Vector3.up * NotchDepth(nt, nd, rows[r] - Vector3.up * 0.06f);
                // Жолоб угору від бровки: вода на дні улоговини. Від джерела вода тече ЛИШЕ вниз: жолоб починається
                // з найвищої точки (горбик між джерелом і бровкою — джерело за ним не ставимо); якщо вище за бровку
                // нічого немає (бровка на горбику) — без жолоба, вода починається на бровці.
                var up = new List<Vector3>();
                float ds = 0.3f * sk;
                for (float s = L; s > ds * 0.5f; s -= ds)
                {
                    Vector3 q = new Vector3(f.lip.x - d.x * s, 0f, f.lip.z - d.y * s);
                    float gr = Top(q.x, q.z, f.lip.y + 0.5f);
                    q.y = gr - NotchDepth(nt, nd, new Vector3(q.x, gr, q.z)) + 0.05f;
                    up.Add(q);
                }
                int top = -1; float topY = rows[0].y + 0.02f;
                for (int u = 0; u < up.Count; u++) if (up[u].y > topY) { topY = up[u].y; top = u; }
                if (top >= 0)
                {
                    up.RemoveRange(0, top);
                    Vector3 sd = new Vector3(-d.y, 0f, d.x);
                    rows.InsertRange(0, up);
                    for (int u = 0; u < up.Count; u++) sides.Insert(0, sd);
                }
            }
            // Вода не тече вгору ніде (траєкторія й так лише спадає; тут — після опускання в улоговину).
            for (int r = 1; r < rows.Count; r++)
                if (rows[r].y > rows[r - 1].y) rows[r] = new Vector3(rows[r].x, rows[r - 1].y, rows[r].z);

            const int strands = 1;                                  // завжди один суцільний потік (нитки виглядали погано)
            float total = 0f;
            var dist = new float[rows.Count];
            for (int r = 1; r < rows.Count; r++) { total += Vector3.Distance(rows[r], rows[r - 1]); dist[r] = total; }
            if (total < 0.3f) return;
            float seed01 = Hash01(seed, index, 93);
            _extra = Mathf.Max(_extra, f.halfWidth * 1.3f);   // ширшання стрічки від дощу (до +0.9 напівширини)
            float spread = f.kind == Kind.River ? 0.05f : 0.3f;     // розширення донизу (річка тримає ширину русла)
            int ring = 2 * Cols;                                    // вершин у перерізі

            // Поверхня під кожним рядом (земля / дно печери / вода річки): де струмінь лежить на ній — він наполовину
            // «в меші» (над поверхнею лише верх), а початок стрічки — повністю в меші й виринає плавно.
            var below = new float[rows.Count];
            _caveMode = f.kind == Kind.Cave;
            try
            {
                for (int r = 0; r < rows.Count; r++)
                    below[r] = f.kind == Kind.River ? rows[r].y - 0.04f
                             : f.kind == Kind.Shaft ? -1e4f
                             : Top(rows[r].x, rows[r].z, rows[r].y + 0.3f);
            }
            finally { _caveMode = false; }

            for (int st = 0; st < strands; st++)
            {
                const float c0 = 0f;
                float hwS = f.halfWidth;
                float sSeed = Mathf.Repeat(seed01 + st * 0.37f, 1f);
                int baseV = _v.Count;
                for (int r = 0; r < rows.Count; r++)
                {
                    float t01 = dist[r] / total;
                    Vector3 c = rows[r] + sides[r] * (c0 * f.halfWidth);
                    float hw = hwS * (1f + spread * t01);
                    // Товща: річка — тонкий шар поверх води; струмінь — лінза до ~0.3·√k м; з початку стрічки товщає плавно.
                    float th = f.kind == Kind.River ? 0.05f * sk : Mathf.Clamp(hw * 0.35f, 0.08f, 0.45f * sk);
                    th *= Mathf.Lerp(0.35f, 1f, SmoothF(0f, 0.6f * sk, dist[r]));
                    float gap = rows[r].y - below[r];
                    float contact = 1f - SmoothF(th + 0.1f, 2f * th + 0.4f, gap);
                    float sink = th * 0.85f * contact;
                    float startK = 1f - SmoothF(0f, 0.9f * sk, dist[r]);
                    sink = Mathf.Max(sink, (th + 0.12f) * startK);
                    c.y -= sink;
                    Vector3 tan = r + 1 < rows.Count ? rows[r + 1] - rows[r] : rows[r] - rows[r - 1];
                    Vector3 nrm = Vector3.Cross(sides[r], tan.normalized).normalized;
                    if (nrm.sqrMagnitude < 1e-6f) nrm = Vector3.up;
                    if (nrm.y < 0f && Mathf.Abs(nrm.y) > 0.2f) nrm = -nrm;           // «перед» — догори / назовні
                    for (int q = 0; q < ring; q++)
                    {
                        // q = 0…Cols — перед (u від −1 до 1), далі — зад (u від 1 до −1, без крайніх).
                        bool front = q <= Cols;
                        float u = front ? q / (float)Cols * 2f - 1f : 1f - (q - Cols) / (float)Cols * 2f;
                        // Суперееліпс (|u|⁴ + |y|⁴ = 1): плаский перед і зад, круті закриті боки — «брусок» води з округлими ребрами.
                        float u4 = u * u * u * u;
                        float prof = Mathf.Pow(Mathf.Max(1f - u4, 0f), 0.25f);
                        float sgn = front ? 1f : -1f;
                        Vector3 pos = c + sides[r] * (u * hw) + nrm * (sgn * th * prof);
                        Vector3 n = (nrm * (sgn * prof * prof * prof / Mathf.Max(th, 1e-3f)) + sides[r] * (u * u * u / Mathf.Max(hw, 1e-3f))).normalized;
                        _v.Add(pos);
                        _n.Add(n);
                        _t.Add(new Vector4(sides[r].x * hw, sides[r].y * hw, sides[r].z * hw, 0f));
                        _uv0.Add(new Vector4(u, dist[r], t01, total));
                        _uv1.Add(new Vector4(f.kind == Kind.River ? 0.25f : 0f, sSeed, f.drop, hw));   // x: 0.25 — поріг річки
                    }
                    if (r > 0)
                    {
                        int a0 = baseV + (r - 1) * ring, b0 = baseV + r * ring;
                        for (int q = 0; q < ring; q++)
                        {
                            int q1 = (q + 1) % ring;
                            _idx.Add(a0 + q); _idx.Add(b0 + q); _idx.Add(b0 + q1);
                            _idx.Add(a0 + q); _idx.Add(b0 + q1); _idx.Add(a0 + q1);
                        }
                    }
                }
            }

            // Кільце піни внизу (на воді чи на камінні).
            Vector3 bottom = rows[rows.Count - 1];
            float R = Mathf.Max(f.halfWidth * 1.6f, 0.5f * sk) + 0.12f * Mathf.Pow(f.drop, 0.6f);
            if (f.kind == Kind.River) R = f.halfWidth * 1.2f;
            AddFoamDisc(bottom + Vector3.up * 0.03f, R, seed01, f.drop, f.baseWater && f.kind != Kind.Cave);
            // Туман бризок: кілька м'яких «хмаринок» (білборди) біля підніжжя — більше на високих.
            int puffs = f.kind == Kind.River ? 2 : Mathf.Clamp(Mathf.RoundToInt(2f + f.drop / (2.5f * sk)), 2, 7);
            for (int p = 0; p < puffs; p++)
            {
                float a = Hash01(seed, index * 31 + p, 95) * Mathf.PI * 2f;
                float rr = R * Mathf.Lerp(0.2f, 0.9f, Hash01(seed, index * 31 + p, 96));
                Vector3 c = bottom + new Vector3(Mathf.Cos(a) * rr, 0.15f + Hash01(seed, index * 31 + p, 97) * 0.4f * R, Mathf.Sin(a) * rr);
                float size = R * Mathf.Lerp(0.6f, 1.1f, Hash01(seed, index * 31 + p, 98));
                AddPuff(c, size, Hash01(seed, index * 31 + p, 99), f.drop, f.baseWater && f.kind != Kind.Cave);
            }
        }

        private void AddFoamDisc(Vector3 c, float R, float seed01, float drop, bool onWater)
        {
            _extra = Mathf.Max(_extra, R * 0.8f);
            const int seg = 16;
            int baseV = _v.Count;
            _v.Add(c); _n.Add(Vector3.up); _t.Add(new Vector4(c.x, c.y, c.z, R));
            _uv0.Add(new Vector4(0f, 0f, 0f, R)); _uv1.Add(new Vector4(1f, seed01, drop, onWater ? 1f : 0f));   // w — на воді: піднімається з дощем
            for (int i = 0; i <= seg; i++)
            {
                float a = i / (float)seg * Mathf.PI * 2f;
                _v.Add(c + new Vector3(Mathf.Cos(a) * R, 0f, Mathf.Sin(a) * R));
                _n.Add(Vector3.up);
                _t.Add(new Vector4(c.x, c.y, c.z, R));
                _uv0.Add(new Vector4(1f, i / (float)seg, 0f, R));
                _uv1.Add(new Vector4(1f, seed01, drop, onWater ? 1f : 0f));   // w — на воді: піднімається з дощем
            }
            for (int i = 0; i < seg; i++) { _idx.Add(baseV); _idx.Add(baseV + 2 + i); _idx.Add(baseV + 1 + i); }
        }

        private void AddPuff(Vector3 c, float size, float seed01, float drop, bool onWater)
        {
            _extra = Mathf.Max(_extra, size * 3.3f);   // білборд: ×1.3 цикл × 1.4 буря × ~1.45 дощ + підйом 0.6
            int baseV = _v.Count;
            for (int i = 0; i < 4; i++)
            {
                Vector2 corner = new Vector2((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f);
                _v.Add(c);                      // білборд розгортає вершинний шейдер
                _n.Add(Vector3.up);
                _t.Add(new Vector4(c.x, c.y, c.z, size));
                _uv0.Add(new Vector4(corner.x, corner.y, size, seed01));
                _uv1.Add(new Vector4(2f, seed01, drop, onWater ? 1f : 0f));
            }
            _idx.Add(baseV); _idx.Add(baseV + 2); _idx.Add(baseV + 3);
            _idx.Add(baseV); _idx.Add(baseV + 3); _idx.Add(baseV + 1);
        }
    }
}

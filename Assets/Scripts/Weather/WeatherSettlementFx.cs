using System.Collections.Generic;
using Cora.Props;
using UnityEngine;
using UnityEngine.Rendering;

namespace Cora.Weather
{
    /// <summary>
    /// Погода на будинках поселення (Пакет 3, Етап 1):
    /// • бурульки зліва й справа під найширшим місцем моделі (звис даху) — розставляються, коли план застосовано (PropsDirector.PlanApplied),
    ///   а довжину задає шейдер за погодою (_Wx_Icicle: холод вигляду + свіжий сніг; у теплі — тануть до нуля);
    /// • дим із димарів — стовпом у штиль (і шаром вище), шлейфом за вітром (шейдер Cora/Smoke).
    /// Нічого не перебудовує, лише два виклики малювання. Висоту карниза (частка висоти будинку) можна підкрутити.
    /// </summary>
    [DisallowMultipleComponent]
    public class WeatherSettlementFx : MonoBehaviour
    {
        [SerializeField] private Shader propShader;
        [SerializeField] private Shader smokeShader;
        [Tooltip("На скільки нижче найширшого місця моделі (звису даху) висять бурульки, м.")]
        [SerializeField, Range(0f, 0.5f)] private float eaveDrop = 0.04f;
        [Tooltip("На скільки ближче до центру від краю звису, м.")]
        [SerializeField, Range(0f, 0.5f)] private float eaveIn = 0.06f;
        [Tooltip("Крок бурульок уздовж карниза, м.")]
        [SerializeField, Range(0.12f, 1f)] private float icicleSpacing = 0.28f;
        [Tooltip("Дим починається трохи вище найвищої точки моделі (верх димаря), м.")]
        [SerializeField, Range(0f, 0.5f)] private float chimneyLift = 0.05f;
        [SerializeField, Range(4, 32)] private int puffsPerChimney = 14;

        private PropsDirector _props;
        private Mesh _icicleMesh, _smokeMesh;
        private Material _iceMat, _smokeMat;
        private MaterialPropertyBlock _iceMpb;
        private readonly List<Matrix4x4> _icicles = new List<Matrix4x4>(1024);
        private readonly List<Vector4> _chimneys = new List<Vector4>(64);
        /// <summary>Верх димаря кожної моделі — найвища точка мешів LOD0 у просторі імпорту (кеш за ID).</summary>
        private readonly Dictionary<string, Vector3> _topCache = new Dictionary<string, Vector3>();

        /// <summary>
        /// Карнизи з чотирьох боків (простір імпорту: X — вісь переду, Z — ширина): [0] +Z (ліворуч), [1] −Z (праворуч),
        /// [2] +X (перед), [3] −X (зад). Кожен: y, край по своїй осі, t0..t1 — уздовж карниза. Кеш за ID.
        /// </summary>
        private readonly Dictionary<string, Vector4[]> _eaveCache = new Dictionary<string, Vector4[]>();

        [Tooltip("Якщо бурульки «ліворуч / праворуч» опинились не з того боку — поміняти сторони місцями.")]
        [SerializeField] private bool swapLeftRight;

        /// <summary>
        /// Де висять бурульки в окремих моделей: сторона → на скільки нижче карниза опустити (м); відсутня сторона — без бурульок.
        /// Решта будинків — ліворуч і праворуч без зсуву. Сторони: 0 ліворуч, 1 праворуч, 2 перед, 3 зад.
        /// </summary>
        // side, drop — наскільки нижче карниза (м), inset — наскільки глибше в будівлю (м).
        private static readonly Dictionary<string, (int side, float drop, float inset)[]> s_IcicleSides = new Dictionary<string, (int, float, float)[]>
        {
            { "bld_alpine_house_s", new[] { (0, 0f, 0f), (2, 0.35f, 0.07f) } },    // ліворуч + перед (опущено на 0.35 м, утоплено на 7 см)
            { "bld_alpine_house_l", new[] { (1, 0f, 0f), (0, 0.5f, 0.2f) } },      // праворуч + ліворуч (опущено на 0.5 м, утоплено на 20 см)
            { "bld_alpine_barn", new[] { (2, 0f, 0f), (3, 0f, 0f) } },             // дах схилами вперед і назад — карнизи спереду й ззаду
        };
        private static readonly (int side, float drop, float inset)[] s_DefaultSides = { (0, 0f, 0f), (1, 0f, 0f) };

        /// <summary>
        /// Бурульки — по найширшому місцю моделі зліва й справа (вісь ширини Z простору імпорту): там, де вершини
        /// найдалі від центру (звис даху). Пояс вершин у межах 4 см від краю дає висоту (середня y) і довжину карниза (x0..x1).
        /// </summary>
        private Vector4[] Eaves(PropEntry e)
        {
            if (_eaveCache.TryGetValue(e.id, out var r)) return r;
            Bounds b = e.bounds;
            float h = Mathf.Max(b.max.y, 0.5f);
            var all = new List<Vector3>();
            var verts = new List<Vector3>();
            foreach (var part in e.parts)
            {
                if (part.mesh == null || part.lod != 0 || !part.mesh.isReadable) continue;
                part.mesh.GetVertices(verts);
                foreach (var v in verts)
                {
                    Vector3 w = part.local.MultiplyPoint3x4(v);
                    if (w.y < 0.25f * h) continue;                     // низ (ґанок, фундамент) — не карниз
                    all.Add(w);
                }
            }
            // axis 2 — Z (бічні карнизи, уздовж X), axis 0 — X (перед / зад, уздовж Z).
            Vector4 Side(int axis, float sign)
            {
                int along = axis == 2 ? 0 : 2;
                float edge = sign > 0f ? b.max[axis] : b.min[axis];
                Vector4 fall = new Vector4(h * 0.55f, edge, b.min[along], b.max[along]);
                if (all.Count == 0) return fall;
                edge = sign > 0f ? float.MinValue : float.MaxValue;
                foreach (var w in all) edge = sign > 0f ? Mathf.Max(edge, w[axis]) : Mathf.Min(edge, w[axis]);
                float ySum = 0f, t0 = float.MaxValue, t1 = float.MinValue; int n = 0;
                foreach (var w in all)
                {
                    if ((w[axis] - edge) * sign < -0.04f) continue;
                    ySum += w.y; n++;
                    t0 = Mathf.Min(t0, w[along]); t1 = Mathf.Max(t1, w[along]);
                }
                if (n == 0) return fall;
                if (t1 - t0 < 0.3f * b.size[along]) { t0 = b.min[along]; t1 = b.max[along]; }   // край — одна точка: на всю довжину
                return new Vector4(ySum / n, edge, t0, t1);
            }
            r = new[] { Side(2, 1f), Side(2, -1f), Side(0, 1f), Side(0, -1f) };
            _eaveCache[e.id] = r;
            return r;
        }

        /// <summary>
        /// Найвища точка моделі: середнє вершин у межах 3 см від максимуму (вершина димаря, а не одна з її вершин).
        /// Меші каталогу читабельні (PropCatalogBuilder вмикає isReadable).
        /// </summary>
        private Vector3 TopPoint(PropEntry e)
        {
            if (_topCache.TryGetValue(e.id, out var top)) return top;
            top = new Vector3(e.bounds.center.x, e.bounds.max.y, e.bounds.center.z);
            float maxY = float.MinValue;
            var verts = new List<Vector3>();
            foreach (var part in e.parts)
            {
                if (part.mesh == null || part.lod != 0 || !part.mesh.isReadable) continue;
                part.mesh.GetVertices(verts);
                foreach (var v in verts) maxY = Mathf.Max(maxY, part.local.MultiplyPoint3x4(v).y);
            }
            if (maxY > float.MinValue)
            {
                Vector3 sum = Vector3.zero; int n = 0;
                foreach (var part in e.parts)
                {
                    if (part.mesh == null || part.lod != 0 || !part.mesh.isReadable) continue;
                    part.mesh.GetVertices(verts);
                    foreach (var v in verts)
                    {
                        Vector3 w = part.local.MultiplyPoint3x4(v);
                        if (w.y >= maxY - 0.03f) { sum += w; n++; }
                    }
                }
                if (n > 0) top = sum / n;
            }
            _topCache[e.id] = top;
            return top;
        }

        private void OnEnable()
        {
            if (propShader == null) propShader = Shader.Find("Cora/Prop");
            if (smokeShader == null) smokeShader = Shader.Find("Cora/Smoke");
            if (propShader != null)
            {
                _iceMat = new Material(propShader) { name = "Cora Icicles", hideFlags = HideFlags.DontSave, enableInstancing = true };
                _iceMpb = new MaterialPropertyBlock();
                _iceMpb.SetFloat(PropMaterialProps.ToneGroupId, 10f);          // лід
                _iceMpb.SetFloat(Shader.PropertyToID("_Icicle"), 1f);
                _iceMpb.SetFloat(Shader.PropertyToID("_SnowCover"), 0f);
                _iceMpb.SetFloat(PropMaterialProps.BurialId, 0f);
                _iceMpb.SetFloat(PropMaterialProps.WindAmountId, 0f);
                _iceMpb.SetFloat(PropMaterialProps.PropHeightId, 1f);
                _iceMpb.SetFloat(PropMaterialProps.LightsOnId, 0f);
            }
            if (smokeShader != null) _smokeMat = new Material(smokeShader) { name = "Cora Smoke", hideFlags = HideFlags.DontSave };
            _icicleMesh = BuildIcicleMesh();
        }

        private void Start()
        {
            _props = FindAnyObjectByType<PropsDirector>();
            if (_props == null) return;
            _props.PlanApplied += Rebuild;
            Rebuild();
        }

        private void OnDisable()
        {
            if (_iceMat != null) Destroy(_iceMat);
            if (_smokeMat != null) Destroy(_smokeMat);
            if (_icicleMesh != null) Destroy(_icicleMesh);
            if (_smokeMesh != null) Destroy(_smokeMesh);
        }

        private void OnDestroy()
        {
            if (_props != null) _props.PlanApplied -= Rebuild;
        }

        /// <summary>Конус-бурулька: верх (y = 0) радіус 1, вістря на y = −1; шейдер розтягує його за погодою.</summary>
        private static Mesh BuildIcicleMesh()
        {
            const int sides = 6;
            var v = new List<Vector3>(); var n = new List<Vector3>(); var t = new List<int>();
            float[] ringY = { 0f, -0.45f };
            float[] ringR = { 1f, 0.55f };
            for (int r = 0; r < 2; r++)
                for (int s = 0; s < sides; s++)
                {
                    float a = s * Mathf.PI * 2f / sides;
                    v.Add(new Vector3(Mathf.Cos(a) * ringR[r], ringY[r], Mathf.Sin(a) * ringR[r]));
                    n.Add(new Vector3(Mathf.Cos(a), 0.25f, Mathf.Sin(a)).normalized);
                }
            int tip = v.Count; v.Add(new Vector3(0, -1f, 0)); n.Add(Vector3.down);
            for (int s = 0; s < sides; s++)
            {
                int s1 = (s + 1) % sides;
                t.Add(s); t.Add(s1); t.Add(sides + s1);
                t.Add(s); t.Add(sides + s1); t.Add(sides + s);
                t.Add(sides + s); t.Add(sides + s1); t.Add(tip);
            }
            var m = new Mesh { name = "Cora Icicle", hideFlags = HideFlags.DontSave };
            m.SetVertices(v); m.SetNormals(n); m.SetTriangles(t, 0);
            m.bounds = new Bounds(new Vector3(0, -0.5f, 0), new Vector3(2, 1, 2));
            return m;
        }

        private static bool InCave(Vector3 p)
        {
            var dm = Cora.Meshing.DioramaMeshReactor.Instance;
            if (dm == null || !dm.HasMesh) return false;
            ref readonly var sh = ref dm.CurrentShape;
            if (sh.hallStrength < 0.05f || sh.caveBoundRadius < 0.1f) return false;
            Vector3 c = new Vector3(sh.caveBoundCenter.x, sh.caveBoundCenter.y, sh.caveBoundCenter.z);
            return (p - c).sqrMagnitude < sh.caveBoundRadius * sh.caveBoundRadius && p.y < sh.hallCenter.y + sh.hallRadii.y;
        }

        private static bool IsHouse(string id) =>
            id != null && id.StartsWith("bld_") && (id.Contains("_house") || id.Contains("_barn")) && !id.Contains("_ruin")
            && id != "bld_arctic_house_s" && id != "bld_desert_barn";

        private void Rebuild()
        {
            _icicles.Clear();
            _chimneys.Clear();
            var plan = _props != null ? _props.Plan : null;
            var catalog = _props != null ? _props.Catalog : null;
            if (plan == null || catalog == null || !plan.active) { BuildSmokeMesh(); return; }

            var rng = new System.Random(plan.objects.Count * 7919 + 17);
            foreach (var o in plan.objects)
            {
                if (!IsHouse(o.id)) continue;
                var e = catalog.Get(o.id);
                if (e == null) continue;
                // Та сама трансформація, що в BuildingSpawner: поворот (yaw + поправка моделі) × «перед» каталогу, масштаб.
                float sXZ = Mathf.Max(o.scale, 0.01f);
                var scale = new Vector3(sXZ, sXZ * (o.scaleY > 0.01f ? o.scaleY : 1f), sXZ);
                Quaternion rot = Quaternion.Euler(0f, o.yaw + PropDefaults.Get(o.id).yawOffset, 0f) * Quaternion.Euler(0f, catalog.forwardYaw, 0f);
                if (o.up.sqrMagnitude > 1e-4f) rot = Quaternion.FromToRotation(Vector3.up, o.up.normalized) * rot;
                Vector3 ToWorld(Vector3 local) => o.position + rot * Vector3.Scale(scale, local);
                Bounds b = e.bounds;
                float h = Mathf.Max(b.max.y, 0.5f);

                // Бурульки — зліва й справа, трохи нижче найширшого місця й трохи ближче до центру; частина місць порожня.
                var eaves = Eaves(e);
                Quaternion yawOnly = Quaternion.Euler(0f, rot.eulerAngles.y, 0f);
                var sides = s_IcicleSides.TryGetValue(o.id, out var custom) ? custom : s_DefaultSides;
                bool caveHouse = InCave(o.position);                            // у печері сніг не лягає — бурульок немає
                foreach (var (sideRaw, extraDrop, inset) in sides)
                {
                    if (caveHouse) break;
                    int side = swapLeftRight && sideRaw < 2 ? 1 - sideRaw : sideRaw;
                    Vector4 ev = eaves[side];
                    float sign = (side & 1) == 0 ? 1f : -1f;
                    bool front = side >= 2;                                      // перед / зад: карниз уздовж ширини (Z)
                    float x0 = ev.z + 0.1f / sXZ, x1 = ev.w - 0.1f / sXZ;
                    float span = Mathf.Max(x1 - x0, 0.1f);
                    int count = Mathf.Max(1, Mathf.FloorToInt(span * sXZ / icicleSpacing));
                    for (int j = 0; j < count; j++)
                    {
                        if (rng.NextDouble() < 0.3) continue;
                        float along = x0 + (j + 0.5f) * span / count + ((float)rng.NextDouble() - 0.5f) * icicleSpacing * 0.5f / sXZ;
                        float y = ev.x - (eaveDrop + extraDrop) / scale.y;
                        float edgeIn = ev.y - sign * (eaveIn + inset) / sXZ;
                        var local = front ? new Vector3(edgeIn, y, along) : new Vector3(along, y, edgeIn);
                        float len = h * scale.y * (0.04f + 0.11f * (float)rng.NextDouble());
                        float rad = Mathf.Max(len * 0.11f, 0.02f);
                        _icicles.Add(Matrix4x4.TRS(ToWorld(local), yawOnly, new Vector3(rad, len, rad)));
                    }
                }

                // Дим — з найвищої точки моделі (там у всіх моделей димар); з комор і руїн — ні.
                // У теплому кліматі (пустеля, тропіки) димарів у моделей немає — і диму теж.
                bool warmStyle = plan.style == SettlementStyle.Desert || plan.style == SettlementStyle.Tropic
                                 || o.id.Contains("desert") || o.id.Contains("tropic");
                if (!plan.ruins && !warmStyle && o.id.Contains("_house"))
                {
                    Vector3 ch = ToWorld(TopPoint(e)) + Vector3.up * chimneyLift;
                    _chimneys.Add(new Vector4(ch.x, ch.y, ch.z, (float)rng.NextDouble()));
                }
            }
            BuildSmokeMesh();
        }

        private void BuildSmokeMesh()
        {
            if (_smokeMesh == null) _smokeMesh = new Mesh { name = "Cora Smoke", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.DontSave };
            _smokeMesh.Clear();
            int k = puffsPerChimney, n = _chimneys.Count * k;
            if (n == 0) return;
            var pos = new Vector3[n * 4];
            var corner = new Vector2[n * 4];
            var id = new Vector2[n * 4];
            var idx = new int[n * 6];
            int q = 0;
            foreach (var c in _chimneys)
                for (int i = 0; i < k; i++, q++)
                {
                    int v = q * 4;
                    var p = new Vector3(c.x, c.y, c.z);
                    pos[v] = pos[v + 1] = pos[v + 2] = pos[v + 3] = p;
                    corner[v] = new Vector2(-1, -1); corner[v + 1] = new Vector2(1, -1);
                    corner[v + 2] = new Vector2(1, 1); corner[v + 3] = new Vector2(-1, 1);
                    var pid = new Vector2(i / (float)k, c.w);
                    id[v] = id[v + 1] = id[v + 2] = id[v + 3] = pid;
                    int t = q * 6;
                    idx[t] = v; idx[t + 1] = v + 1; idx[t + 2] = v + 2;
                    idx[t + 3] = v; idx[t + 4] = v + 2; idx[t + 5] = v + 3;
                }
            _smokeMesh.vertices = pos;
            _smokeMesh.uv = corner;
            _smokeMesh.uv2 = id;
            _smokeMesh.SetIndices(idx, MeshTopology.Triangles, 0, false);
            _smokeMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2000f);   // клубки летять — межі з запасом
        }

        private void LateUpdate()
        {
            var d = WeatherDirector.Instance;
            if (d == null) return;
            if (_iceMat != null && _icicles.Count > 0 && d.IcicleLength > 0.01f)
            {
                var rp = new RenderParams(_iceMat)
                {
                    matProps = _iceMpb,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = true,
                    layer = gameObject.layer,
                };
                for (int start = 0; start < _icicles.Count; start += 1023)
                    Graphics.RenderMeshInstanced(rp, _icicleMesh, 0, _icicles, Mathf.Min(1023, _icicles.Count - start), start);
            }
            if (_smokeMat != null && _chimneys.Count > 0 && d.SmokeShare > 0.01f)
            {
                var rp = new RenderParams(_smokeMat)
                {
                    worldBounds = new Bounds(Vector3.zero, Vector3.one * 2000f),
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    layer = gameObject.layer,
                };
                Graphics.RenderMesh(rp, _smokeMesh, 0, Matrix4x4.identity);
            }
        }
    }
}

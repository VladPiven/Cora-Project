using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Cora.Props
{
    /// <summary>
    /// Ставить будівлі й дрібні об'єкти поселення як GameObject-и (їх десятки, тож LOD Group і _spin — звичайні).
    /// Об'єкти перевикористовуються між перебудовами (пул за ID). Якщо моделі ще немає в каталозі — заглушка
    /// потрібного розміру з позначеними дверима (перед).
    /// </summary>
    public sealed class BuildingSpawner
    {
        private readonly Transform _root;
        private readonly Dictionary<string, Stack<GameObject>> _pool = new Dictionary<string, Stack<GameObject>>();
        private readonly Dictionary<string, Mesh> _placeholderMeshes = new Dictionary<string, Mesh>();

        public float lod0 = 0.3f, lod1 = 0.1f, cull = 0.006f;
        /// <summary>Плавна поява (Ф-33): нове виростає, зникле зменшується; те, що лишилось на місці, не чіпаємо.</summary>
        public bool animate = true;
        public float appearTime = 0.6f, vanishTime = 0.4f;

        private sealed class Live
        {
            public string id;
            public long key;
            public GameObject go;
            public Vector3 scale;     // повний масштаб
            public float start;
            public int state;         // 0 — стоїть, 1 — росте, 2 — зникає
            public bool matched;
            // Зсув на нове місце (той самий об'єкт став трохи інакше): плавно, без зникнення.
            public bool moving;
            public Vector3 fromPos, toPos;
            public Quaternion fromRot, toRot;
            public float moveStart;
            /// <summary>Поселення живе (або об'єкт світить завжди) — LightScheduler може вмикати світло.</summary>
            public bool alive;
            /// <summary>Що вже виставлено (біт 0 — маяк світить, біт 1 — вікна); −1 — ще нічого. Без зміни — не чіпаємо
            /// рендерери (GetComponentsInChildren + блоки властивостей на кожен об'єкт щоперебудови — ~30 мс).</summary>
            public int litState = -1;
        }

        /// <summary>Об'єкт на сцені для LightScheduler (Cora.Weather).</summary>
        public struct LiveInfo { public string id; public GameObject go; public bool alive; }

        /// <summary>Усі живі об'єкти (без тих, що зникають).</summary>
        public void CollectLive(List<LiveInfo> into)
        {
            into.Clear();
            foreach (var l in _live)
                if (l.state != 2 && l.go != null) into.Add(new LiveInfo { id = l.id, go = l.go, alive = l.alive });
        }

        /// <summary>Наскільки далеко об'єкт може «переїхати» й лишитись тим самим (м) і повернутись (°).</summary>
        public float matchDistance = 1.6f, matchAngle = 25f, moveTime = 0.35f;
        private const float MatchCell = 2f;

        private readonly List<Live> _live = new List<Live>();
        private readonly Dictionary<long, List<Live>> _byCell = new Dictionary<long, List<Live>>();
        private readonly List<Live> _next = new List<Live>();
        private float _now;

        public BuildingSpawner(Transform root) => _root = root;

        public int Count { get { int n = 0; foreach (var l in _live) if (l.state != 2) n++; return n; } }

        /// <summary>Той самий об'єкт плану: модель + місце (10 см) + поворот (1°) + масштаб.</summary>
        private static long Key(in PlacedObject o)
        {
            unchecked
            {
                long h = (o.id != null ? StableHash(o.id) : 0) * 1000003L;
                h = (h ^ Mathf.RoundToInt(o.position.x * 10f)) * 1000003L;
                h = (h ^ Mathf.RoundToInt(o.position.z * 10f)) * 1000003L;
                h = (h ^ Mathf.RoundToInt(Mathf.Repeat(o.yaw, 360f))) * 1000003L;
                h = (h ^ Mathf.RoundToInt(o.scale * 100f)) * 1000003L;
                h ^= Mathf.RoundToInt(o.scaleY * 100f);
                return h;
            }
        }

        private static long StableHash(string s)
        {
            unchecked
            {
                long h = 1469598103934665603L;
                foreach (char c in s) h = (h ^ c) * 1099511628211L;
                return h;
            }
        }

        /// <param name="lit">Поселення живе (Pop &gt; 0): маяк світить і ліхтар крутиться, у вікнах світло; інакше погасле.</param>
        public void Apply(PropCatalog catalog, List<PlacedObject> objects, bool lit = true)
        {
            _now = Time.unscaledTime;
            if (catalog == null)
            {
                foreach (var l in _live) Release(l);
                _live.Clear();
                return;
            }
            // Попередні об'єкти — у сітці за моделлю й клітинкою (зникаючі теж: якщо знову потрібні, «відростають» назад).
            _byCell.Clear();
            foreach (var l in _live)
            {
                l.matched = false;
                if (l.go == null) continue;
                Vector3 lp = l.moving ? l.toPos : l.go.transform.position;
                long ck = CellKey(l.id, lp);
                if (!_byCell.TryGetValue(ck, out var list)) _byCell[ck] = list = new List<Live>(2);
                list.Add(l);
            }
            bool first = _live.Count == 0;
            _next.Clear();

            Quaternion fwd = Quaternion.Euler(0f, catalog.forwardYaw, 0f);
            foreach (var o in objects)
            {
                long key = Key(o);
                PropTraits traits = PropDefaults.Get(o.id);
                Quaternion rot = Quaternion.Euler(0f, o.yaw + traits.yawOffset, 0f) * fwd;
                // Нахил під підлогу (модулі входу в печеру): найменший поворот осі Y у нормаль площини; обертаємо навколо півота.
                if (o.up.sqrMagnitude > 1e-4f) rot = Quaternion.FromToRotation(Vector3.up, o.up.normalized) * rot;
                Live l = FindNearest(o.id, o.position, rot);
                bool isNew = l == null;
                if (isNew)
                {
                    GameObject g = Take(catalog, o.id);
                    if (g == null) continue;
                    l = new Live { id = o.id, key = key, go = g };
                }
                l.matched = true;
                l.key = key;

                if (isNew || !animate)
                {
                    l.moving = false;
                    l.go.transform.SetPositionAndRotation(o.position, rot);
                }
                else
                {
                    // Той самий об'єкт: стоїть — і стоїть; зсунувся трохи — плавно переїжджає (без зменшення).
                    Transform tr = l.go.transform;
                    bool shift = (tr.position - o.position).sqrMagnitude > 0.0004f || Quaternion.Angle(tr.rotation, rot) > 0.5f;
                    if (shift)
                    {
                        l.moving = true;
                        l.fromPos = tr.position; l.fromRot = tr.rotation;
                        l.toPos = o.position; l.toRot = rot;
                        l.moveStart = _now;
                    }
                    else { l.moving = false; tr.SetPositionAndRotation(o.position, rot); }
                }
                float sXZ = Mathf.Max(o.scale, 0.01f);
                float sY = sXZ * (o.scaleY > 0.01f ? o.scaleY : 1f);
                l.scale = new Vector3(sXZ, sY, sXZ);
                // Світиться все, що має емісію в масці (B), поки поселення живе; хати — частка вікон (windowsLit < 1);
                // кристали — завжди (і в покинутому світі).
                bool always = o.id == "cave_crystals";
                bool share = traits.windowsLit <= 0f || traits.windowsLit >= 1f || WindowHash(o.position) < traits.windowsLit;
                bool win = (lit || always) && share;
                int ls = (lit ? 1 : 0) | (win ? 2 : 0);
                if (ls != l.litState)
                {
                    if (l.litState < 0 || ((ls ^ l.litState) & 1) != 0) SetLit(l.go, lit);
                    if (l.litState < 0 || ((ls ^ l.litState) & 2) != 0) SetWindows(l.go, win);
                    l.litState = ls;
                }
                l.alive = lit || always;

                if (isNew)
                {
                    if (animate)
                    {
                        l.state = 1;
                        l.start = _now + (first ? WindowHash(o.position) * 0.5f : WindowHash(o.position) * 0.2f);
                        l.go.transform.localScale = Vector3.zero;
                    }
                    else { l.state = 0; l.go.transform.localScale = l.scale; }
                    l.go.SetActive(true);
                }
                else if (l.state == 2)
                {
                    // Зникав, але знову потрібен — росте з поточного розміру.
                    float t = Mathf.Clamp01((_now - l.start) / Mathf.Max(vanishTime, 0.01f));
                    float cur = 1f - t * t;
                    l.state = 1;
                    l.start = _now - InverseGrow(cur) * appearTime;
                }
                else if (l.state == 0) l.go.transform.localScale = l.scale;   // масштаб у плані змінився — без анімації росту
                _next.Add(l);
            }
            // Що лишилось без пари — зникає (або одразу в пул).
            foreach (var l in _live)
            {
                if (l.matched) continue;
                if (animate && l.state != 2 && l.go.activeSelf)
                {
                    l.state = 2;
                    l.start = _now;
                    _next.Add(l);
                }
                else if (animate && l.state == 2) _next.Add(l);
                else Release(l);
            }
            _live.Clear();
            _live.AddRange(_next);
            _next.Clear();
            Tick(_now);
        }

        /// <summary>Анімація появи / зникнення (щокадру).</summary>
        public void Tick(float now)
        {
            _now = now;
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                Live l = _live[i];
                if (l.go == null) { _live.RemoveAt(i); continue; }
                if (l.moving)
                {
                    float tm = Mathf.Clamp01((now - l.moveStart) / Mathf.Max(moveTime, 0.01f));
                    float e = tm * tm * (3f - 2f * tm);
                    l.go.transform.SetPositionAndRotation(Vector3.Lerp(l.fromPos, l.toPos, e), Quaternion.Slerp(l.fromRot, l.toRot, e));
                    if (tm >= 1f) l.moving = false;
                }
                if (l.state == 0) continue;
                if (l.state == 1)
                {
                    float t = Mathf.Clamp01((now - l.start) / Mathf.Max(appearTime, 0.01f));
                    l.go.transform.localScale = l.scale * Grow(t);
                    if (t >= 1f) { l.state = 0; l.go.transform.localScale = l.scale; }
                }
                else
                {
                    float t = Mathf.Clamp01((now - l.start) / Mathf.Max(vanishTime, 0.01f));
                    l.go.transform.localScale = l.scale * (1f - t * t);
                    if (t >= 1f) { Release(l); _live.RemoveAt(i); }
                }
            }
        }

        private static long CellKey(string id, Vector3 p) => CellKey(id, Mathf.FloorToInt(p.x / MatchCell), Mathf.FloorToInt(p.z / MatchCell));

        private static long CellKey(string id, int cx, int cz)
        {
            unchecked { return StableHash(id) * 31L ^ ((long)cx * 73856093L) ^ ((long)cz * 19349663L); }
        }

        /// <summary>Найближчий ще не зайнятий об'єкт тієї ж моделі в межах matchDistance і з поворотом не більше matchAngle.</summary>
        private Live FindNearest(string id, Vector3 p, Quaternion rot)
        {
            int cx = Mathf.FloorToInt(p.x / MatchCell), cz = Mathf.FloorToInt(p.z / MatchCell);
            int reach = Mathf.CeilToInt(matchDistance / MatchCell);
            Live best = null;
            float bd = matchDistance * matchDistance;
            for (int dz = -reach; dz <= reach; dz++)
            for (int dx = -reach; dx <= reach; dx++)
            {
                if (!_byCell.TryGetValue(CellKey(id, cx + dx, cz + dz), out var list)) continue;
                foreach (var l in list)
                {
                    if (l.matched || l.id != id || l.go == null) continue;
                    Vector3 lp = l.moving ? l.toPos : l.go.transform.position;
                    Quaternion lr = l.moving ? l.toRot : l.go.transform.rotation;
                    float d = (new Vector2(lp.x - p.x, lp.z - p.z)).sqrMagnitude;
                    if (d > bd) continue;
                    if (Quaternion.Angle(lr, rot) > matchAngle) continue;
                    bd = d; best = l;
                }
            }
            return best;
        }

        // Ріст із легким «перерослом» (як іграшка, що вискакує), без від'ємних значень.
        private static float Grow(float t)
        {
            if (t <= 0f) return 0f;
            const float c1 = 1.2f, c3 = c1 + 1f;
            float u = t - 1f;
            return 1f + c3 * u * u * u + c1 * u * u;
        }

        private static float InverseGrow(float v)
        {
            // Грубо: t, при якому Grow(t) ≈ v (монотонна ділянка до перерослу).
            float lo = 0f, hi = 0.75f;
            for (int k = 0; k < 12; k++) { float m = (lo + hi) * 0.5f; if (Grow(m) < v) lo = m; else hi = m; }
            return lo;
        }

        private void Release(Live l)
        {
            if (l.go == null) return;
            l.go.SetActive(false);
            l.go.transform.localScale = Vector3.one;
            if (!_pool.TryGetValue(l.id, out var stack)) _pool[l.id] = stack = new Stack<GameObject>();
            stack.Push(l.go);
        }

        public void Clear()
        {
            foreach (var l in _live) if (l.go != null) Object.Destroy(l.go);
            foreach (var s in _pool.Values) foreach (var go in s) if (go != null) Object.Destroy(go);
            _live.Clear();
            _pool.Clear();
            foreach (var m in _placeholderMeshes.Values) if (m != null) Object.Destroy(m);
            _placeholderMeshes.Clear();
        }

        /// <summary>Скинути пул (після оновлення каталогу — моделі могли змінитись).</summary>
        public void Invalidate()
        {
            foreach (var l in _live) if (l.go != null) Object.Destroy(l.go);
            _live.Clear();
            foreach (var s in _pool.Values) foreach (var go in s) if (go != null) Object.Destroy(go);
            _pool.Clear();
        }

        private GameObject Take(PropCatalog catalog, string id)
        {
            if (_pool.TryGetValue(id, out var stack) && stack.Count > 0) return stack.Pop();
            return Create(catalog, id);
        }

        private GameObject Create(PropCatalog catalog, string id)
        {
            var go = new GameObject(id);
            go.transform.SetParent(_root, false);
            go.SetActive(false);
            PropEntry entry = catalog.Get(id);
            PropTraits traits = PropDefaults.Get(id);

            if (entry != null && entry.parts.Count > 0)
                BuildReal(go, catalog, entry, traits);
            else
                BuildPlaceholder(go, catalog, id, traits);

            if (traits.beacon)
            {
                var b = new GameObject("beacon");
                b.transform.SetParent(go.transform, false);
                b.transform.localPosition = new Vector3(0f, LampHeight(entry, traits), 0f);
                var beacon = b.AddComponent<LighthouseBeacon>();
                beacon.degreesPerSecond = traits.spinSpeed != 0f ? traits.spinSpeed : 60f;
            }
            return go;
        }

        /// <summary>Висота ліхтаря: центр деталі _spin (лінза / заслінка), інакше ~90 % висоти моделі.</summary>
        private static float LampHeight(PropEntry entry, PropTraits traits)
        {
            if (entry != null && entry.parts.Count > 0)
            {
                foreach (var p in entry.parts)
                    if (p.spin && p.lod == 0 && p.mesh != null)
                        return p.local.MultiplyPoint3x4(p.mesh.bounds.center).y;
                return entry.Height * 0.9f;
            }
            return traits.size.z * 0.9f;
        }

        private static readonly List<SpinPart> s_Spins = new List<SpinPart>();
        private static readonly List<Renderer> s_Renderers = new List<Renderer>();
        private static MaterialPropertyBlock s_Mpb;

        /// <summary>Стабільне «випадкове» 0..1 за позицією — які хати світяться.</summary>
        public static float WindowHash(Vector3 p)
        {
            uint h = (uint)Mathf.RoundToInt(p.x * 10f) * 73856093u ^ (uint)Mathf.RoundToInt(p.z * 10f) * 19349663u;
            h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
            return (h & 0xFFFF) / 65535f;
        }

        /// <summary>Світло у вікнах (емісія маски B, шейдер Cora/Prop): властивість _LightsOn на всіх рендерерах об'єкта.</summary>
        private static void SetWindows(GameObject go, bool on)
        {
            if (s_Mpb == null) s_Mpb = new MaterialPropertyBlock();
            go.GetComponentsInChildren(true, s_Renderers);
            foreach (var r in s_Renderers)
            {
                if (r is LineRenderer || r.GetComponentInParent<LighthouseBeacon>() != null) continue;
                r.GetPropertyBlock(s_Mpb);
                s_Mpb.SetFloat(PropMaterialProps.LightsOnId, on ? 1f : 0f);
                r.SetPropertyBlock(s_Mpb);
            }
        }

        private static void SetLit(GameObject go, bool lit)
        {
            var beacon = go.GetComponentInChildren<LighthouseBeacon>(true);
            if (beacon == null) return;
            beacon.Lit = lit;
            // Погаслий маяк і не крутиться.
            go.GetComponentsInChildren(true, s_Spins);
            foreach (var s in s_Spins) s.enabled = lit;
        }

        private void BuildReal(GameObject go, PropCatalog catalog, PropEntry entry, PropTraits traits)
        {
            Material mat = catalog.MaterialFor(entry);
            int lodCount = Mathf.Max(1, entry.lodCount);
            var renderersPerLod = new List<Renderer>[lodCount];
            for (int i = 0; i < lodCount; i++) renderersPerLod[i] = new List<Renderer>();
            var mpb = new MaterialPropertyBlock();
            bool vc = false;
            foreach (var p in entry.parts) vc |= p.hasVertexColors;
            PropMaterialProps.Fill(mpb, entry, traits, vc);

            foreach (var part in entry.parts)
            {
                if (part.mesh == null) continue;
                var child = new GameObject(part.mesh.name);
                child.transform.SetParent(go.transform, false);
                child.transform.localPosition = part.local.GetColumn(3);
                child.transform.localRotation = part.local.rotation;
                child.transform.localScale = part.local.lossyScale;
                child.AddComponent<MeshFilter>().sharedMesh = part.mesh;
                var mr = child.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.SetPropertyBlock(mpb);
                if (part.spin && traits.spinSpeed != 0f)
                {
                    var spin = child.AddComponent<SpinPart>();
                    spin.axis = traits.spinAxis == Vector3.zero ? Vector3.right : traits.spinAxis;
                    spin.degreesPerSecond = traits.spinSpeed;
                }
                int lod = Mathf.Clamp(part.lod, 0, lodCount - 1);
                renderersPerLod[lod].Add(mr);
                // Деталь, що крутиться, без власного LOD1 — показуємо й на LOD1.
                if (part.spin && lod == 0 && lodCount > 1 && !HasSpinLod(entry, 1)) renderersPerLod[1].Add(mr);
            }

            if (lodCount > 1)
            {
                var group = go.AddComponent<LODGroup>();
                var lods = new LOD[lodCount];
                for (int i = 0; i < lodCount; i++)
                {
                    float h = i == lodCount - 1 ? cull : i == 0 ? lod0 : lod1;
                    lods[i] = new LOD(h, renderersPerLod[i].ToArray());
                }
                group.SetLODs(lods);
                group.fadeMode = LODFadeMode.None;
                group.RecalculateBounds();
            }
        }

        private static bool HasSpinLod(PropEntry e, int lod)
        {
            foreach (var p in e.parts) if (p.spin && p.lod == lod) return true;
            return false;
        }

        private void BuildPlaceholder(GameObject go, PropCatalog catalog, string id, PropTraits traits)
        {
            if (!_placeholderMeshes.TryGetValue(id, out Mesh mesh))
            {
                mesh = PlaceholderMesh.Build(traits.shape, traits.size, traits.color);
                mesh.name = id + "_placeholder";
                _placeholderMeshes[id] = mesh;
            }
            var child = new GameObject("placeholder");
            child.transform.SetParent(go.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = child.AddComponent<MeshRenderer>();
            mr.sharedMaterial = catalog.placeholderMaterial != null ? catalog.placeholderMaterial : catalog.MaterialFor(PropKind.Building);
            var mpb = new MaterialPropertyBlock();
            PropMaterialProps.Fill(mpb, null, traits, false);
            mpb.SetFloat(PropMaterialProps.VertexAlbedoId, 1f);
            mpb.SetFloat(PropMaterialProps.PropHeightId, traits.size.z);
            mr.SetPropertyBlock(mpb);
        }
    }

    /// <summary>Обертає деталь (крила вітряка, колесо млина, ліхтар маяка) навколо локальної осі.</summary>
    public class SpinPart : MonoBehaviour
    {
        public Vector3 axis = Vector3.right;
        public float degreesPerSecond = 40f;
        private Quaternion _base;
        private float _phase;

        private void Awake()
        {
            _base = transform.localRotation;
            _phase = Mathf.Abs(transform.position.x * 13.1f + transform.position.z * 7.7f) % 360f;
        }

        private void Update()
        {
            _phase += degreesPerSecond * Time.deltaTime;
            transform.localRotation = _base * Quaternion.AngleAxis(_phase, axis);
        }
    }

    /// <summary>Генерує прості меші-заглушки. Простір як у імпортованих моделей: перед — +X, ширина — уздовж Z.</summary>
    public static class PlaceholderMesh
    {
        private static readonly Color Roof = new Color(0.55f, 0.33f, 0.26f);
        private static readonly Color DoorColor = new Color(0.25f, 0.18f, 0.14f);

        public static Mesh Build(PlaceholderShape shape, Vector3 size, Color color)
        {
            var b = new Builder();
            float w = size.x, d = size.y, h = size.z;
            switch (shape)
            {
                case PlaceholderShape.House:
                {
                    float wall = h * 0.55f;
                    b.Box(new Vector3(0f, wall * 0.5f - 0.3f, 0f), new Vector3(d, wall + 0.6f, w), color);
                    b.Gable(wall - 0.3f, h - 0.3f, d * 1.08f, w * 1.1f, Roof);
                    b.Door(d, Mathf.Min(1.9f, wall * 0.8f), Mathf.Min(1.1f, w * 0.3f));
                    break;
                }
                case PlaceholderShape.FlatHouse:
                    b.Box(new Vector3(0f, h * 0.5f - 0.3f, 0f), new Vector3(d, h + 0.6f, w), color);
                    b.Door(d, Mathf.Min(1.9f, h * 0.6f), Mathf.Min(1f, w * 0.3f));
                    break;
                case PlaceholderShape.Ruin:
                {
                    float t = 0.4f;
                    b.Box(new Vector3(d * 0.5f - t * 0.5f, h * 0.35f, 0f), new Vector3(t, h * 0.7f + 0.6f, w), color);
                    b.Box(new Vector3(0f, h * 0.5f - 0.3f, w * 0.5f - t * 0.5f), new Vector3(d, h + 0.6f, t), color);
                    b.Box(new Vector3(-d * 0.5f + t * 0.5f, h * 0.25f, -w * 0.15f), new Vector3(t, h * 0.5f + 0.6f, w * 0.7f), color);
                    b.Box(new Vector3(0f, 0.05f, 0f), new Vector3(d, 0.4f, w), color * 0.85f);
                    break;
                }
                case PlaceholderShape.Tower:
                    b.Prism(8, Mathf.Max(w, d) * 0.5f, Mathf.Max(w, d) * 0.42f, -0.3f, h * 0.8f, color);
                    b.Cone(8, Mathf.Max(w, d) * 0.58f, h * 0.8f, h, Roof);
                    b.Door(Mathf.Max(w, d) * 0.85f, Mathf.Min(1.9f, h * 0.2f), 0.9f);
                    break;
                case PlaceholderShape.Dome:
                    b.Dome(10, 5, Mathf.Max(w, d) * 0.5f, h, color);
                    b.Door(Mathf.Max(w, d) * 0.95f, Mathf.Min(1.1f, h * 0.55f), 0.8f);
                    break;
                case PlaceholderShape.Cone:
                    b.Cone(10, Mathf.Max(w, d) * 0.5f, -0.2f, h, color);
                    b.Door(Mathf.Max(w, d) * 0.6f, Mathf.Min(1.3f, h * 0.3f), 0.7f);
                    break;
                case PlaceholderShape.Cylinder:
                    b.Prism(10, Mathf.Max(w, d) * 0.5f, Mathf.Max(w, d) * 0.5f, -0.1f, h, color);
                    break;
                default:
                    b.Box(new Vector3(0f, h * 0.5f - 0.1f, 0f), new Vector3(d, h + 0.2f, w), color);
                    break;
            }
            return b.ToMesh();
        }

        private sealed class Builder
        {
            private readonly List<Vector3> _v = new List<Vector3>();
            private readonly List<Vector3> _n = new List<Vector3>();
            private readonly List<Color> _c = new List<Color>();
            private readonly List<int> _i = new List<int>();

            private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col)
            {
                Vector3 n = Vector3.Cross(b - a, c - a).normalized;
                int s = _v.Count;
                _v.Add(a); _v.Add(b); _v.Add(c); _v.Add(d);
                for (int k = 0; k < 4; k++) { _n.Add(n); _c.Add(col); }
                _i.Add(s); _i.Add(s + 1); _i.Add(s + 2);
                _i.Add(s); _i.Add(s + 2); _i.Add(s + 3);
            }

            private void Tri(Vector3 a, Vector3 b, Vector3 c, Color col)
            {
                Vector3 n = Vector3.Cross(b - a, c - a).normalized;
                int s = _v.Count;
                _v.Add(a); _v.Add(b); _v.Add(c);
                for (int k = 0; k < 3; k++) { _n.Add(n); _c.Add(col); }
                _i.Add(s); _i.Add(s + 1); _i.Add(s + 2);
            }

            public void Box(Vector3 center, Vector3 size, Color col)
            {
                Vector3 h = size * 0.5f;
                Vector3 P(float x, float y, float z) => center + new Vector3(x * h.x, y * h.y, z * h.z);
                Quad(P(-1, -1, -1), P(-1, 1, -1), P(1, 1, -1), P(1, -1, -1), col);   // -Z
                Quad(P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1), P(-1, -1, 1), col);       // +Z
                Quad(P(-1, -1, 1), P(-1, 1, 1), P(-1, 1, -1), P(-1, -1, -1), col);   // -X
                Quad(P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), P(1, -1, 1), col);       // +X
                Quad(P(-1, 1, -1), P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), col);       // +Y
                Quad(P(-1, -1, 1), P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), col);   // -Y
            }

            /// <summary>Двосхилий дах: гребінь уздовж X (перед—зад), схили на ±Z.</summary>
            public void Gable(float y0, float y1, float len, float width, Color col)
            {
                float hx = len * 0.5f, hz = width * 0.5f;
                var a = new Vector3(-hx, y0, -hz); var b = new Vector3(hx, y0, -hz);
                var c = new Vector3(hx, y1, 0f); var d = new Vector3(-hx, y1, 0f);
                var e = new Vector3(-hx, y0, hz); var f = new Vector3(hx, y0, hz);
                Quad(a, d, c, b, col);
                Quad(f, c, d, e, col);
                Tri(b, c, f, col);
                Tri(e, d, a, col);
            }

            public void Door(float depth, float height, float width)
            {
                Box(new Vector3(depth * 0.5f + 0.02f, height * 0.5f, 0f), new Vector3(0.1f, height, width), DoorColor);
            }

            public void Prism(int sides, float r0, float r1, float y0, float y1, Color col)
            {
                for (int i = 0; i < sides; i++)
                {
                    float a0 = i * Mathf.PI * 2f / sides, a1 = (i + 1) * Mathf.PI * 2f / sides;
                    var p0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0));
                    var p1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
                    Quad(p1 * r0 + Vector3.up * y0, p1 * r1 + Vector3.up * y1, p0 * r1 + Vector3.up * y1, p0 * r0 + Vector3.up * y0, col);
                    Tri(Vector3.up * y1, p0 * r1 + Vector3.up * y1, p1 * r1 + Vector3.up * y1, col);
                }
            }

            public void Cone(int sides, float r, float y0, float y1, Color col)
            {
                for (int i = 0; i < sides; i++)
                {
                    float a0 = i * Mathf.PI * 2f / sides, a1 = (i + 1) * Mathf.PI * 2f / sides;
                    var p0 = new Vector3(Mathf.Cos(a0) * r, y0, Mathf.Sin(a0) * r);
                    var p1 = new Vector3(Mathf.Cos(a1) * r, y0, Mathf.Sin(a1) * r);
                    Tri(p1, new Vector3(0f, y1, 0f), p0, col);
                }
            }

            public void Dome(int sides, int rings, float r, float h, Color col)
            {
                for (int j = 0; j < rings; j++)
                {
                    float t0 = j / (float)rings * Mathf.PI * 0.5f, t1 = (j + 1) / (float)rings * Mathf.PI * 0.5f;
                    for (int i = 0; i < sides; i++)
                    {
                        float a0 = i * Mathf.PI * 2f / sides, a1 = (i + 1) * Mathf.PI * 2f / sides;
                        Vector3 P(float a, float t) => new Vector3(Mathf.Cos(a) * Mathf.Cos(t) * r, Mathf.Sin(t) * h - 0.15f, Mathf.Sin(a) * Mathf.Cos(t) * r);
                        Quad(P(a1, t0), P(a1, t1), P(a0, t1), P(a0, t0), col);
                    }
                }
            }

            public Mesh ToMesh()
            {
                var m = new Mesh();
                m.SetVertices(_v);
                m.SetNormals(_n);
                m.SetColors(_c);
                m.SetTriangles(_i, 0);
                m.RecalculateBounds();
                return m;
            }
        }
    }
}

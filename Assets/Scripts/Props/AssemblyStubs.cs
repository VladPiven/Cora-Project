using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Cora.Props
{
    /// <summary>
    /// Процедурні заглушки споруд, моделей яких ще немає: мотузяний міст, трос і кабіна ліфта, нижня станція,
    /// вода оаз і рисових терас. Кожна — один GameObject з власним мешем (будуються заново при кожному плані —
    /// їх одиниці). Коли з'являться моделі, планувальник ставитиме їх за id замість заглушок.
    /// </summary>
    public sealed class StubSpawner
    {
        private readonly Transform _root;
        private readonly List<GameObject> _objects = new List<GameObject>();
        private readonly List<Mesh> _meshes = new List<Mesh>();

        private static readonly Color Wood = new Color(0.50f, 0.37f, 0.25f);
        private static readonly Color WoodDark = new Color(0.36f, 0.26f, 0.18f);
        private static readonly Color Rope = new Color(0.72f, 0.62f, 0.44f);
        private static readonly Color Metal = new Color(0.35f, 0.36f, 0.38f);
        private static readonly Color Paint = new Color(0.72f, 0.28f, 0.22f);
        private static readonly Color Stone = new Color(0.56f, 0.54f, 0.50f);
        private static readonly Color StoneDark = new Color(0.44f, 0.42f, 0.39f);

        public StubSpawner(Transform root) => _root = root;

        public int Count => _objects.Count;

        public void Apply(List<PlacedStub> stubs, Material solid, Material water, PropCatalog catalog = null)
        {
            Clear();
            if (stubs == null) return;
            foreach (var s in stubs)
            {
                bool isWater = s.kind == StubKind.WaterSheet || s.kind == StubKind.Pond;
                if ((isWater ? water : solid) == null) continue;   // матеріалу немає — краще нічого, ніж рожеве
                switch (s.kind)
                {
                    case StubKind.RopeBridge: Solid("stub_rope_bridge", RopeBridge(s), solid, Vector3.zero); break;
                    case StubKind.LiftCable: Solid("stub_lift_cable", Cable(s), solid, Vector3.zero); break;
                    case StubKind.LiftBottom: Solid("stub_lift_bottom", Bottom(s), solid, s.a); break;
                    case StubKind.LiftCabin:
                    {
                        // Є модель кабіни — їздить вона (s.a — верх: дах кабіни під кінчиком консолі; s.b — низ: на платформі).
                        PropEntry ce = catalog != null ? catalog.Get("island_lift_cabin") : null;
                        if (ce != null && ce.parts.Count > 0)
                        {
                            var cgo = ModelObject("lift_cabin", catalog, ce, s.b, s.yaw, s.lit);
                            var cm = cgo.AddComponent<LiftCabin>();
                            cm.top = s.a + Vector3.down * Mathf.Max(ce.bounds.max.y, 0.5f);
                            cm.bottom = s.b;
                            cm.running = s.lit;
                            cm.phase = (s.seed & 0xFFFF) / 65535f;
                            break;
                        }
                        var go = Solid("stub_lift_cabin", Cabin(), solid, s.b);
                        var mover = go.AddComponent<LiftCabin>();
                        mover.top = s.a + Vector3.down * 1.9f;
                        mover.bottom = s.b;
                        mover.running = s.lit;
                        mover.phase = (s.seed & 0xFFFF) / 65535f;
                        break;
                    }
                    case StubKind.StonePier: Solid("stub_stone_pier", StonePier(s), solid, Vector3.zero); break;
                    case StubKind.WaterSheet: Water("stub_paddy_water", Sheet(s), water, s.a); break;
                    case StubKind.Pond: Water("stub_oasis_pond", Pond(s), water, s.a); break;
                }
            }
        }

        public void Clear()
        {
            foreach (var go in _objects) if (go != null) Object.Destroy(go);
            foreach (var m in _meshes) if (m != null) Object.Destroy(m);
            _objects.Clear();
            _meshes.Clear();
        }

        private GameObject Solid(string name, Mesh mesh, Material mat, Vector3 pos)
        {
            var go = Make(name, mesh, mat, pos);
            var mr = go.GetComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.On;
            var mpb = new MaterialPropertyBlock();
            PropMaterialProps.Fill(mpb, null, new PropTraits { tone = ToneGroup.None, burial = 0f, size = new Vector3(1f, 1f, 2f) }, false);
            mpb.SetFloat(PropMaterialProps.VertexAlbedoId, 1f);
            mpb.SetFloat(PropMaterialProps.LightsOnId, 0f);
            mr.SetPropertyBlock(mpb);
            return go;
        }

        /// <summary>Об'єкт із моделі каталогу (LOD0) — для того, що рухається скриптом (кабіна ліфта).</summary>
        private GameObject ModelObject(string name, PropCatalog catalog, PropEntry entry, Vector3 pos, float yaw, bool lit)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_root, false);
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(0f, catalog.forwardYaw, 0f));
            _objects.Add(go);
            Material mat = catalog.MaterialFor(entry);
            var traits = PropDefaults.Get(entry.id);
            bool vc = false;
            foreach (var p in entry.parts) vc |= p.hasVertexColors;
            var mpb = new MaterialPropertyBlock();
            PropMaterialProps.Fill(mpb, entry, traits, vc);
            mpb.SetFloat(PropMaterialProps.LightsOnId, lit ? 1f : 0f);
            foreach (var part in entry.parts)
            {
                if (part.mesh == null || part.lod != 0) continue;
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
            }
            return go;
        }

        private GameObject Water(string name, Mesh mesh, Material mat, Vector3 pos)
        {
            var go = Make(name, mesh, mat, pos);
            var mr = go.GetComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            return go;
        }

        private GameObject Make(string name, Mesh mesh, Material mat, Vector3 pos)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_root, false);
            go.transform.position = pos;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            _objects.Add(go);
            _meshes.Add(mesh);
            return go;
        }

        // ------------------------------------------------------------------ мотузяний міст
        private static Mesh RopeBridge(PlacedStub s)
        {
            var b = new MeshBuilder();
            var rnd = new System.Random(s.seed);
            Vector3 a = s.a, e = s.b;
            Vector3 flat = e - a; flat.y = 0f;
            float S = flat.magnitude;
            if (S < 0.5f) return b.ToMesh("rope_bridge");
            Vector3 dir = flat / S;
            Vector3 side = Vector3.Cross(Vector3.up, dir).normalized;
            float hw = s.size * 0.5f;
            float sag = s.param;
            Vector3 Deck(float t) => Vector3.Lerp(a, e, t) + Vector3.down * (sag * 4f * t * (1f - t));
            Vector3 Rail(float t, float sgn) => Vector3.Lerp(a, e, t) + side * (hw * sgn) + Vector3.up * 0.95f
                                               + Vector3.down * (sag * 0.7f * 4f * t * (1f - t));

            // Дошки.
            int planks = Mathf.Max(2, Mathf.RoundToInt(S / 0.42f));
            for (int i = 0; i < planks; i++)
            {
                if (!s.lit && rnd.NextDouble() < 0.3) continue;   // покинутий — дірки
                float t = (i + 0.5f) / planks;
                Vector3 p = Deck(t);
                Vector3 tan = (Deck(Mathf.Min(t + 0.01f, 1f)) - Deck(Mathf.Max(t - 0.01f, 0f))).normalized;
                float jitter = (float)(rnd.NextDouble() - 0.5) * 0.08f;
                b.Box(p + side * jitter, tan, Vector3.up, new Vector3(0.3f, 0.05f, s.size), i % 3 == 0 ? WoodDark : Wood);
            }
            // Несучі канати під дошками й поручні.
            int seg = Mathf.Max(6, Mathf.RoundToInt(S / 0.8f));
            for (int sgn = -1; sgn <= 1; sgn += 2)
            {
                for (int i = 0; i < seg; i++)
                {
                    float t0 = i / (float)seg, t1 = (i + 1) / (float)seg;
                    b.Beam(Deck(t0) + side * (hw * sgn) + Vector3.down * 0.04f, Deck(t1) + side * (hw * sgn) + Vector3.down * 0.04f, 0.04f, Rope);
                    b.Beam(Rail(t0, sgn), Rail(t1, sgn), 0.035f, Rope);
                    // Підвіски від поручня до настилу.
                    if (i % 2 == 0) b.Beam(Rail(t0, sgn), Deck(t0) + side * (hw * sgn), 0.015f, Rope);
                }
                // Стовпи на кінцях.
                b.Beam(a + side * (hw * sgn + 0.1f) + Vector3.down * 0.6f, a + side * (hw * sgn + 0.1f) + Vector3.up * 1.25f, 0.09f, WoodDark);
                b.Beam(e + side * (hw * sgn + 0.1f) + Vector3.down * 0.6f, e + side * (hw * sgn + 0.1f) + Vector3.up * 1.25f, 0.09f, WoodDark);
            }
            return b.ToMesh("rope_bridge");
        }

        // ------------------------------------------------------------------ подовження опори кам'яного мосту
        /// <summary>Кладка під опорою модуля: від низу модуля (a) до дна (b), ширина size, вздовж yaw — param.</summary>
        private static Mesh StonePier(PlacedStub s)
        {
            var b = new MeshBuilder();
            Quaternion r = Quaternion.Euler(0f, s.yaw, 0f);
            Vector3 f = r * Vector3.forward;
            float top = s.a.y, bottom = s.b.y - 0.6f;
            if (top - bottom < 0.3f) return b.ToMesh("stone_pier");
            // Ряди кладки ~0.8 м, донизу трохи ширше (контрфорс).
            int rows = Mathf.Max(1, Mathf.CeilToInt((top - bottom) / 0.8f));
            float hRow = (top - bottom) / rows;
            for (int i = 0; i < rows; i++)
            {
                float y = top - (i + 0.5f) * hRow;
                float grow = 1f + 0.25f * (i + 0.5f) / rows;
                b.Box(new Vector3(s.a.x, y, s.a.z), f, Vector3.up, new Vector3(s.size * grow, hRow * 0.98f, s.param * grow), i % 2 == 0 ? Stone : StoneDark);
            }
            return b.ToMesh("stone_pier");
        }

        // ------------------------------------------------------------------ ліфт
        private static Mesh Cable(PlacedStub s)
        {
            var b = new MeshBuilder();
            Vector3 dirSide = Vector3.right * 0.22f;
            b.Beam(s.a + dirSide, s.b + dirSide, 0.025f, Metal);
            b.Beam(s.a - dirSide, s.b - dirSide, 0.025f, Metal);
            return b.ToMesh("lift_cable");
        }

        private static Mesh Cabin()
        {
            var b = new MeshBuilder();
            // pivot — низ кабіни.
            b.Box(new Vector3(0f, 0.9f, 0f), Vector3.forward, Vector3.up, new Vector3(1.5f, 1.8f, 1.5f), Paint);
            b.Box(new Vector3(0f, 1.9f, 0f), Vector3.forward, Vector3.up, new Vector3(1.75f, 0.18f, 1.75f), WoodDark);
            b.Box(new Vector3(0f, 1.15f, 0.76f), Vector3.forward, Vector3.up, new Vector3(1.0f, 0.55f, 0.04f), new Color(0.75f, 0.85f, 0.9f));
            b.Beam(new Vector3(0f, 2f, 0f), new Vector3(0f, 2.6f, 0f), 0.05f, Metal);
            b.Box(new Vector3(0f, 2.62f, 0f), Vector3.forward, Vector3.up, new Vector3(0.6f, 0.12f, 0.2f), Metal);
            return b.ToMesh("lift_cabin");
        }

        private static Mesh Bottom(PlacedStub s)
        {
            var b = new MeshBuilder();
            Quaternion r = Quaternion.Euler(0f, s.yaw, 0f);
            Vector3 f = r * Vector3.forward, sd = r * Vector3.right;
            b.Box(new Vector3(0f, 0.15f, 0f), f, Vector3.up, new Vector3(3.2f, 0.3f, 3.2f), WoodDark);
            for (int i = 0; i < 4; i++)
            {
                Vector3 c = (i & 1) == 0 ? sd : -sd;
                c += (i & 2) == 0 ? f : -f;
                c *= 1.4f;
                b.Beam(c + Vector3.up * 0.2f, c + Vector3.up * 3.1f, 0.09f, Wood);
            }
            b.Box(new Vector3(0f, 3.2f, 0f), f, Vector3.up, new Vector3(3.6f, 0.15f, 3.6f), Paint * 0.85f);
            b.Box(new Vector3(0f, 2.75f, 0f), f, Vector3.up, new Vector3(0.9f, 0.9f, 0.25f), Metal);   // колесо-барабан
            return b.ToMesh("lift_bottom");
        }

        // ------------------------------------------------------------------ вода
        /// <summary>Пласка вода терас (uv.x = 0 — поверхня в шейдері Cora/Water, uv.y = 2 — режим рисового чека).</summary>
        private static Mesh Sheet(PlacedStub s)
        {
            Quaternion r = Quaternion.Euler(0f, s.yaw, 0f);
            Vector3 u = r * Vector3.forward * (s.size * 0.5f), v = r * Vector3.right * (s.param * 0.5f);
            var m = new Mesh { name = "paddy_water" };
            m.vertices = new[] { -u - v, -u + v, u + v, u - v };
            m.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            m.uv = new[] { new Vector2(0f, 2f), new Vector2(0f, 2f), new Vector2(0f, 2f), new Vector2(0f, 2f) };   // uv.y = 2 — рисовий чек (спокійна вода без піни)
            m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            FixWinding(m);
            m.RecalculateBounds();
            return m;
        }

        /// <summary>Ставок оази: нерівне коло (віяло трикутників).</summary>
        private static Mesh Pond(PlacedStub s)
        {
            const int seg = 28;
            var rnd = new System.Random(s.seed);
            float p1 = (float)rnd.NextDouble() * 6.28f, p2 = (float)rnd.NextDouble() * 6.28f;
            var v = new Vector3[seg + 1];
            var n = new Vector3[seg + 1];
            var uv = new Vector2[seg + 1];
            for (int i = 0; i <= seg; i++) uv[i] = new Vector2(0f, 1f);   // uv.y = 1 — спокійний ставок (без піни й білого на мілині)
            var tri = new List<int>();
            v[0] = Vector3.zero;
            n[0] = Vector3.up;
            for (int i = 0; i < seg; i++)
            {
                float a = i / (float)seg * Mathf.PI * 2f;
                float rr = s.size * (1f + 0.09f * Mathf.Sin(a * 3f + p1) + 0.05f * Mathf.Sin(a * 5f + p2));
                v[i + 1] = new Vector3(Mathf.Cos(a) * rr, 0f, Mathf.Sin(a) * rr);
                n[i + 1] = Vector3.up;
                int i1 = i + 1, i2 = (i + 1) % seg + 1;
                tri.Add(0); tri.Add(i2); tri.Add(i1);
            }
            var m = new Mesh { name = "oasis_pond", vertices = v, normals = n, uv = uv };
            m.SetTriangles(tri, 0);
            FixWinding(m);
            m.RecalculateBounds();
            return m;
        }

        /// <summary>Трикутники мають дивитися вгору (нормаль трикутника з +Y).</summary>
        private static void FixWinding(Mesh m)
        {
            var v = m.vertices;
            var t = m.triangles;
            if (t.Length < 3) return;
            Vector3 nrm = Vector3.Cross(v[t[1]] - v[t[0]], v[t[2]] - v[t[0]]);
            if (nrm.y >= 0f) return;
            for (int i = 0; i < t.Length; i += 3) (t[i + 1], t[i + 2]) = (t[i + 2], t[i + 1]);
            m.triangles = t;
        }

        // ------------------------------------------------------------------ побудова мешу
        private sealed class MeshBuilder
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

            /// <summary>Брус: центр, вісь довжини (fwd), верх (up), розміри (довжина, висота, ширина).</summary>
            public void Box(Vector3 center, Vector3 fwd, Vector3 up, Vector3 size, Color col)
            {
                fwd = fwd.normalized;
                Vector3 side = Vector3.Cross(up, fwd).normalized;
                up = Vector3.Cross(fwd, side).normalized;
                Vector3 X = fwd * (size.x * 0.5f), Y = up * (size.y * 0.5f), Z = side * (size.z * 0.5f);
                Vector3 P(float x, float y, float z) => center + X * x + Y * y + Z * z;
                Quad(P(-1, -1, -1), P(-1, 1, -1), P(1, 1, -1), P(1, -1, -1), col);
                Quad(P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1), P(-1, -1, 1), col);
                Quad(P(-1, -1, 1), P(-1, 1, 1), P(-1, 1, -1), P(-1, -1, -1), col);
                Quad(P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), P(1, -1, 1), col);
                Quad(P(-1, 1, -1), P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), col);
                Quad(P(-1, -1, 1), P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), col);
            }

            /// <summary>Тонкий брус між двома точками (канат, стовп, трос).</summary>
            public void Beam(Vector3 a, Vector3 b, float radius, Color col)
            {
                Vector3 d = b - a;
                float len = d.magnitude;
                if (len < 1e-4f) return;
                Vector3 up = Mathf.Abs(Vector3.Dot(d / len, Vector3.up)) > 0.9f ? Vector3.forward : Vector3.up;
                Box((a + b) * 0.5f, d / len, up, new Vector3(len, radius * 2f, radius * 2f), col);
            }

            public Mesh ToMesh(string name)
            {
                var m = new Mesh { name = name };
                if (_v.Count > 65000) m.indexFormat = IndexFormat.UInt32;
                m.SetVertices(_v);
                m.SetNormals(_n);
                m.SetColors(_c);
                m.SetTriangles(_i, 0);
                m.RecalculateBounds();
                return m;
            }
        }
    }

    /// <summary>Кабіна ліфта острова: їздить тросом угору-вниз (поки поселення живе).</summary>
    public sealed class LiftCabin : MonoBehaviour
    {
        public Vector3 top, bottom;
        public bool running = true;
        public float phase;
        private bool _tilted;
        [Tooltip("Секунд на один рейс.")]
        public float tripSeconds = 9f;

        private void Update()
        {
            // Покинутий ліфт — кабіна застрягла посередині, трохи перекошена.
            if (!running)
            {
                transform.position = Vector3.Lerp(bottom, top, 0.45f + 0.1f * phase);
                if (!_tilted) { transform.rotation = Quaternion.AngleAxis(6f + 6f * phase, transform.right) * transform.rotation; _tilted = true; }
                return;
            }
            float t = Mathf.Repeat(Time.time / Mathf.Max(tripSeconds, 1f) + phase, 2f);
            float k = t < 1f ? t : 2f - t;
            // Пауза на станціях: згладжена ступінька.
            k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((k - 0.12f) / 0.76f));
            transform.position = Vector3.Lerp(bottom, top, k);
        }
    }
}

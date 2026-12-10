using UnityEngine;
using UnityEngine.Rendering;

namespace Cora.Props
{
    /// <summary>
    /// Світло маяка: два протилежні промені (видимий конус + прожектор), що обертаються разом із ліхтарем,
    /// тепле світло й ореол навколо лампи. Ставить BuildingSpawner на висоті ліхтаря (центр деталі _spin).
    /// Погаслий маяк (Pop ≤ 0) — усе вимкнено. Розміри й дальність — у метрах моделі, множаться на масштаб об'єкта.
    /// </summary>
    public sealed class LighthouseBeacon : MonoBehaviour
    {
        [Tooltip("Швидкість обертання, °/с (як у деталі _spin, щоб промені йшли разом із лінзою).")]
        public float degreesPerSecond = 60f;
        [Tooltip("Зсув променів відносно лінзи, ° — якщо отвори заслінки дивляться в інший бік.")]
        public float yawOffset;
        public Color color = new Color(1f, 0.86f, 0.58f);
        [Tooltip("Довжина видимого променя, м.")]
        public float beamLength = 24f;
        [Tooltip("Радіус променя на кінці, м.")]
        public float beamRadius = 2.4f;
        [Tooltip("Яскравість видимого променя.")]
        public float beamIntensity = 0.55f;
        [Tooltip("Нахил променів униз, °.")]
        public float beamPitch = 4f;
        [Tooltip("Сила прожекторів (те, що освітлює воду й берег).")]
        public float spotIntensity = 8f;
        [Tooltip("Сила теплого світла лампи.")]
        public float glowIntensity = 3f;

        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int IntensityId = Shader.PropertyToID("_Intensity");
        private static readonly int ModeId = Shader.PropertyToID("_Mode");
        private static Mesh s_Cone, s_Quad;
        private static Material s_BeamMat, s_HaloMat;

        private Transform _pivot, _halo;
        private readonly Light[] _spots = new Light[2];
        private Light _glow;
        private Renderer _haloRenderer;
        private readonly Renderer[] _beams = new Renderer[2];
        private float _phase;
        private bool _lit = true;
        private bool _built;

        public bool Lit
        {
            get => _lit;
            set
            {
                _lit = value;
                if (_built) ApplyLit();
            }
        }

        private void Awake()
        {
            Build();
            // Та сама фаза, що в SpinPart (за позицією), — промені синхронні з лінзою.
            _phase = Mathf.Abs(transform.position.x * 13.1f + transform.position.z * 7.7f) % 360f;
        }

        private void Build()
        {
            if (_built) return;
            EnsureShared();

            _pivot = new GameObject("rotor").transform;
            _pivot.SetParent(transform, false);
            for (int i = 0; i < 2; i++)
            {
                var arm = new GameObject(i == 0 ? "beam_a" : "beam_b").transform;
                arm.SetParent(_pivot, false);
                arm.localRotation = Quaternion.Euler(beamPitch, i * 180f, 0f);

                if (s_BeamMat != null)
                {
                    var cone = new GameObject("cone");
                    cone.transform.SetParent(arm, false);
                    cone.transform.localScale = new Vector3(beamRadius, beamRadius, beamLength);
                    cone.AddComponent<MeshFilter>().sharedMesh = s_Cone;
                    var mr = cone.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = s_BeamMat;
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    _beams[i] = mr;
                }

                var spot = arm.gameObject.AddComponent<Light>();
                spot.type = LightType.Spot;
                spot.color = color;
                spot.spotAngle = 2f * Mathf.Atan(beamRadius / beamLength) * Mathf.Rad2Deg * 1.4f;
                spot.innerSpotAngle = spot.spotAngle * 0.4f;
                spot.shadows = LightShadows.None;
                _spots[i] = spot;
            }

            _glow = gameObject.AddComponent<Light>();
            _glow.type = LightType.Point;
            _glow.color = color;
            _glow.shadows = LightShadows.None;

            if (s_HaloMat != null)
            {
                var halo = new GameObject("halo");
                halo.transform.SetParent(transform, false);
                halo.AddComponent<MeshFilter>().sharedMesh = s_Quad;
                var mr = halo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = s_HaloMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                _halo = halo.transform;
                _haloRenderer = mr;
            }

            var mpb = new MaterialPropertyBlock();
            mpb.SetColor(ColorId, color);
            mpb.SetFloat(IntensityId, beamIntensity);
            foreach (var b in _beams) if (b != null) b.SetPropertyBlock(mpb);
            if (_haloRenderer != null)
            {
                var hb = new MaterialPropertyBlock();
                hb.SetColor(ColorId, color);
                hb.SetFloat(IntensityId, 1.2f);
                _haloRenderer.SetPropertyBlock(hb);
            }

            _built = true;
            ApplyLit();
        }

        private void ApplyLit()
        {
            foreach (var s in _spots) if (s != null) s.enabled = _lit;
            if (_glow != null) _glow.enabled = _lit;
            foreach (var b in _beams) if (b != null) b.enabled = _lit;
            if (_haloRenderer != null) _haloRenderer.enabled = _lit;
        }

        private void Update()
        {
            if (!_lit) return;
            _phase += degreesPerSecond * Time.deltaTime;
            _pivot.localRotation = Quaternion.Euler(0f, _phase + yawOffset, 0f);

            // Дальність світла не масштабується разом з об'єктом — рахуємо від масштабу самі.
            float s = transform.lossyScale.y;
            foreach (var sp in _spots)
            {
                if (sp == null) continue;
                sp.range = beamLength * 1.6f * s;
                sp.intensity = spotIntensity;
            }
            _glow.range = 7f * s;
            _glow.intensity = glowIntensity;

            if (_halo != null)
            {
                Camera cam = Camera.main;
                if (cam != null) _halo.rotation = Quaternion.LookRotation(_halo.position - cam.transform.position, cam.transform.up);
                float size = 3.2f;
                _halo.localScale = new Vector3(size, size, size);
            }
        }

        // ---------- Спільні меш і матеріали ----------

        private static void EnsureShared()
        {
            if (s_Cone == null) s_Cone = BuildCone(20);
            if (s_Quad == null) s_Quad = BuildQuad();
            if (s_BeamMat == null || s_HaloMat == null)
            {
                Shader sh = Shader.Find("Cora/LightBeam");
                if (sh == null)
                {
                    Debug.LogWarning("[Cora] Шейдер Cora/LightBeam не знайдено — промені маяка без видимого конуса " +
                                     "(додай його в Project Settings → Graphics → Always Included Shaders для збірки).");
                    return;
                }
                s_BeamMat = new Material(sh) { name = "Cora Beam" };
                s_BeamMat.SetFloat(ModeId, 0f);
                s_HaloMat = new Material(sh) { name = "Cora Beam Halo" };
                s_HaloMat.SetFloat(ModeId, 1f);
            }
        }

        /// <summary>Відкритий конус уздовж +Z довжиною 1, радіус від 0.08 біля лампи до 1 на кінці; uv.y — уздовж.</summary>
        private static Mesh BuildCone(int seg)
        {
            var v = new Vector3[(seg + 1) * 2];
            var n = new Vector3[v.Length];
            var uv = new Vector2[v.Length];
            var tri = new int[seg * 6];
            const float r0 = 0.08f;
            for (int i = 0; i <= seg; i++)
            {
                float a = i / (float)seg * Mathf.PI * 2f;
                var d = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                v[i * 2] = d * r0;
                v[i * 2 + 1] = d + Vector3.forward;
                n[i * 2] = n[i * 2 + 1] = (d - Vector3.forward * (1f - r0)).normalized;
                uv[i * 2] = new Vector2(i / (float)seg, 0f);
                uv[i * 2 + 1] = new Vector2(i / (float)seg, 1f);
            }
            for (int i = 0; i < seg; i++)
            {
                int a = i * 2, b = a + 1, c = a + 2, d2 = a + 3;
                tri[i * 6 + 0] = a; tri[i * 6 + 1] = c; tri[i * 6 + 2] = b;
                tri[i * 6 + 3] = b; tri[i * 6 + 4] = c; tri[i * 6 + 5] = d2;
            }
            var m = new Mesh { name = "Cora Beam Cone", vertices = v, normals = n, uv = uv, triangles = tri };
            m.bounds = new Bounds(new Vector3(0f, 0f, 0.5f), new Vector3(2f, 2f, 1.2f));
            return m;
        }

        private static Mesh BuildQuad()
        {
            var m = new Mesh
            {
                name = "Cora Beam Halo",
                vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f) },
                uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) },
                normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back },
                triangles = new[] { 0, 2, 1, 1, 2, 3 },
            };
            return m;
        }
    }
}

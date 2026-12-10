using Cora.Meshing;
using Cora.World;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Cora.Weather
{
    /// <summary>
    /// Блискавки в бурю (Пакет 3, Етап 1): лінія з неба до землі з гілками (шейдер Cora/Lightning).
    /// Інтервал між ударами — нормальний розподіл ~4 ± 3 с у найсильнішу бурю. Чим вища видима погода — тим частіше б'є і тим більше повторних ударів у те саме місце (до 4, кожен —
    /// з іншим зламом лінії). Лише в дощ / сніг або попіл; у піщану бурю — ні. Процесор лише розкладає удари в часі
    /// (до 4 слотів), лінію будує шейдер. Світло від спалаху — Етап 2 (подія <see cref="Flash"/> уже є).
    /// </summary>
    [DisallowMultipleComponent]
    public class WeatherLightning : MonoBehaviour
    {
        [SerializeField] private Shader shader;
        [Tooltip("Середній інтервал між ударами в найсильнішу бурю, с (нормальний розподіл).")]
        [SerializeField, Range(0.5f, 20f)] private float meanInterval = 4f;
        [Tooltip("Розкид інтервалу: ±3 с ≈ 3σ, тобто σ = 1 с; результат обрізається до середнє ± 3σ.")]
        [SerializeField, Range(0f, 5f)] private float intervalSigma = 1f;
        [Tooltip("Тривалість одного спалаху, с.")]
        [SerializeField, Range(0.05f, 0.6f)] private float flashTime = 0.22f;

        /// <summary>Спалах почався: точка удару й сила (для світла в Етапі 2).</summary>
        public event System.Action<Vector3, float> Flash;

        private const int Slots = 4, MainSegs = 44, BranchSegs = 14;
        private struct Bolt { public float start, dur, seed, top; public Vector3 at; public bool on; }
        private readonly Bolt[] _bolts = new Bolt[Slots];
        private readonly Vector4[] _a = new Vector4[Slots];
        private readonly Vector4[] _b = new Vector4[Slots];
        private Mesh _mesh;
        private Material _mat;
        private float _next = 1f, _time;
        private System.Random _rng = new System.Random(4242);
        private DioramaMeshReactor _diorama;

        private static readonly int BoltAId = Shader.PropertyToID("_Wx_BoltA");
        private static readonly int BoltBId = Shader.PropertyToID("_Wx_BoltB");
        private static readonly int TerrainMinId = Shader.PropertyToID("_Cora_TerrainMin");
        private static readonly int TerrainMaxId = Shader.PropertyToID("_Cora_TerrainMax");
        private static readonly int WaterLevelId = Shader.PropertyToID("_Cora_WaterLevel");
        private static readonly int HasWaterId = Shader.PropertyToID("_Cora_HasWater");
        private static readonly int RiseId = Shader.PropertyToID("_Wx_Rise");

        private void OnEnable()
        {
            if (shader == null) shader = Shader.Find("Cora/Lightning");
            if (shader != null) _mat = new Material(shader) { name = "Cora Lightning", hideFlags = HideFlags.DontSave };
            _mesh = BuildMesh();
            Shader.SetGlobalVectorArray(BoltAId, _a);
            Shader.SetGlobalVectorArray(BoltBId, _b);
        }

        private void OnDisable()
        {
            if (_mat != null) Destroy(_mat);
            if (_mesh != null) Destroy(_mesh);
            for (int i = 0; i < Slots; i++) { _a[i] = Vector4.zero; _bolts[i].on = false; }
            Shader.SetGlobalVectorArray(BoltAId, _a);
        }

        private static Mesh BuildMesh()
        {
            int perSlot = MainSegs + 2 * BranchSegs, q = Slots * perSlot;
            var pos = new Vector3[q * 4];
            var corner = new Vector2[q * 4];
            var id = new Vector2[q * 4];
            var data = new Vector2[q * 4];
            var idx = new int[q * 6];
            int c = 0;
            for (int s = 0; s < Slots; s++)
                for (int b = 0; b < 3; b++)
                {
                    int segs = b == 0 ? MainSegs : BranchSegs;
                    for (int k = 0; k < segs; k++, c++)
                    {
                        int v = c * 4;
                        corner[v] = new Vector2(-1, 0); corner[v + 1] = new Vector2(1, 0);
                        corner[v + 2] = new Vector2(1, 1); corner[v + 3] = new Vector2(-1, 1);
                        for (int t = 0; t < 4; t++) { id[v + t] = new Vector2(s, k); data[v + t] = new Vector2(b, segs); }
                        int ti = c * 6;
                        idx[ti] = v; idx[ti + 1] = v + 1; idx[ti + 2] = v + 2;
                        idx[ti + 3] = v; idx[ti + 4] = v + 2; idx[ti + 5] = v + 3;
                    }
                }
            var m = new Mesh { name = "Cora Lightning", hideFlags = HideFlags.DontSave };
            m.vertices = pos; m.uv = corner; m.uv2 = id; m.uv3 = data;
            m.SetIndices(idx, MeshTopology.Triangles, 0, false);
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 2000f);
            return m;
        }

        private float R() => (float)_rng.NextDouble();

        /// <summary>Нормальний розподіл (Бокса — Мюллера), обрізаний до середнє ± 3σ (і не менше 0.3 с).</summary>
        private float NextInterval()
        {
            float u1 = Mathf.Max(R(), 1e-6f), u2 = R();
            float z = Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
            return Mathf.Max(0.3f, meanInterval + Mathf.Clamp(z, -3f, 3f) * intervalSigma);
        }

        private float NextIntervalMax() => meanInterval + 3f * intervalSigma;

        private void Strike(float storm, float arena)
        {
            if (_diorama == null) _diorama = DioramaMeshReactor.Instance != null ? DioramaMeshReactor.Instance : FindAnyObjectByType<DioramaMeshReactor>();
            float half = arena * 0.45f;
            var xz = new Vector2((R() * 2f - 1f) * half, (R() * 2f - 1f) * half);
            float tMax = Shader.GetGlobalFloat(TerrainMaxId), tMin = Shader.GetGlobalFloat(TerrainMinId);
            float y = tMin;
            if (_diorama != null && _diorama.TrySampleGround(new float2(xz.x, xz.y), out float g)) y = g;
            if (Shader.GetGlobalFloat(HasWaterId) > 0.5f) y = Mathf.Max(y, Shader.GetGlobalFloat(WaterLevelId) + Shader.GetGlobalFloat(RiseId));
            float top = tMax + 0.45f * arena + 3f;
            // Повторні удари в те саме місце: до 4 — тим більше, чим сильніша буря.
            int extra = Mathf.RoundToInt(R() * 3f * Mathf.Clamp01((storm - 0.6f) / 0.4f));
            float when = _time;
            for (int k = 0; k <= extra; k++)
            {
                int slot = -1;
                for (int i = 0; i < Slots; i++) if (!_bolts[i].on) { slot = i; break; }
                if (slot < 0) break;
                _bolts[slot] = new Bolt
                {
                    on = true, start = when, dur = flashTime * (0.8f + 0.4f * R()), seed = R() * 1000f,
                    top = top * (0.92f + 0.08f * R()), at = new Vector3(xz.x, y, xz.y),
                };
                when += 0.1f + 0.25f * R();
            }
        }

        private void Update()
        {
            var d = WeatherDirector.Instance;
            var m = WorldEvaluationManager.Instance;
            if (d == null || m == null || _mat == null) return;
            float dt = Time.deltaTime;
            _time += dt;
            float arena = Mathf.Max(m.Get(WorldVars.ArenaSize), 4f);

            // Інтервал ~ N(4 с, 1 с), обрізаний до 1…7 с; слабша буря — довші паузи (ділимо на частоту 0..1).
            float rate = d.LightningRate;
            if (rate > 0.02f)
            {
                _next -= dt;
                if (_next <= 0f)
                {
                    Strike(Mathf.Clamp01(d.VisibleWeather), arena);
                    _next = NextInterval() / rate;
                }
                else _next = Mathf.Min(_next, NextIntervalMax() / rate);   // буря посилилась — не чекати старої довгої паузи
            }
            else _next = NextInterval();

            bool any = false;
            for (int i = 0; i < Slots; i++)
            {
                ref var b = ref _bolts[i];
                float k = 0f;
                if (b.on)
                {
                    float t = _time - b.start;
                    if (t >= b.dur) b.on = false;
                    else if (t >= 0f)
                    {
                        if (t < dt + 1e-4f) Flash?.Invoke(b.at, 1f);
                        // Спалах: різкий початок, мерехтіння, згасання.
                        k = (t < 0.04f ? 1f : 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(t * 70f + b.seed))) * (1f - t / b.dur);
                    }
                }
                _a[i] = new Vector4(b.at.x, b.at.y, b.at.z, k);
                _b[i] = new Vector4(b.top, b.seed, 0f, 0f);
                any |= k > 0.01f;
            }
            Shader.SetGlobalVectorArray(BoltAId, _a);
            Shader.SetGlobalVectorArray(BoltBId, _b);
            if (!any) return;
            var rp = new RenderParams(_mat)
            {
                worldBounds = new Bounds(Vector3.zero, Vector3.one * 2000f),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                layer = gameObject.layer,
            };
            Graphics.RenderMesh(rp, _mesh, 0, Matrix4x4.identity);
        }
    }
}

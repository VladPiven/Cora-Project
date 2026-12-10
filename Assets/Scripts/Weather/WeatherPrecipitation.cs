using UnityEngine;
using UnityEngine.Rendering;

namespace Cora.Weather
{
    /// <summary>
    /// Малює частинки погоди двома викликами: опади (дощ, сніг, пісок, попіл) і життя в тиху погоду (пилок,
    /// світлячки, метелики). Меш — N квадратів у нулі, усе положення й рух — у шейдері Cora/Precipitation
    /// (без стану частинок, процесор не рахує нічого). Скільки частинок видно — вирішує шейдер за глобальними _Wx_*
    /// і розміром арени; коли нічого немає, виклик пропускається.
    /// </summary>
    [DisallowMultipleComponent]
    public class WeatherPrecipitation : MonoBehaviour
    {
        [Tooltip("Шейдер Cora/Precipitation (у збірці — обов'язково вказати тут або додати в Always Included Shaders).")]
        [SerializeField] private Shader shader;
        [Tooltip("Бюджет опадів — на великій арені в найсильнішу бурю.")]
        [SerializeField, Range(1000, 120000)] private int maxParticles = 50000;
        [Tooltip("Бюджет пилку, світлячків, метеликів і листя — на найбільшій арені (120 м); на меншій — пропорційно площі.")]
        [SerializeField, Range(100, 40000)] private int maxLife = 20000;

        private Mesh _weatherMesh, _lifeMesh;
        private Material _weatherMat, _lifeMat;
        private int _weatherCount, _lifeCount;
        private static readonly int ModeId = Shader.PropertyToID("_Mode");

        private void OnEnable()
        {
            if (shader == null) shader = Shader.Find("Cora/Precipitation");
            if (shader == null)
            {
                Debug.LogWarning("[Cora] Шейдер Cora/Precipitation не знайдено — частинок погоди не буде.", this);
                enabled = false;
                return;
            }
            _weatherMat = new Material(shader) { name = "Cora Precipitation", hideFlags = HideFlags.DontSave };
            _weatherMat.SetFloat(ModeId, 0f);
            _lifeMat = new Material(shader) { name = "Cora Life", hideFlags = HideFlags.DontSave };
            _lifeMat.SetFloat(ModeId, 1f);
        }

        private void OnDisable()
        {
            if (_weatherMat != null) Destroy(_weatherMat);
            if (_lifeMat != null) Destroy(_lifeMat);
            if (_weatherMesh != null) Destroy(_weatherMesh);
            if (_lifeMesh != null) Destroy(_lifeMesh);
            _weatherMat = _lifeMat = null; _weatherMesh = _lifeMesh = null; _weatherCount = _lifeCount = 0;
        }

        private static Mesh BuildMesh(Mesh mesh, int n, int seed, string name)
        {
            if (mesh == null) mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.DontSave };
            mesh.Clear();
            var verts = new Vector3[n * 4];
            var corner = new Vector2[n * 4];
            var id = new Vector2[n * 4];
            var idx = new int[n * 6];
            var rng = new System.Random(seed);
            for (int i = 0; i < n; i++)
            {
                int v = i * 4;
                corner[v] = new Vector2(-1, -1); corner[v + 1] = new Vector2(1, -1);
                corner[v + 2] = new Vector2(1, 1); corner[v + 3] = new Vector2(-1, 1);
                var pid = new Vector2(i / (float)n, (float)rng.NextDouble());
                id[v] = id[v + 1] = id[v + 2] = id[v + 3] = pid;
                int t = i * 6;
                idx[t] = v; idx[t + 1] = v + 1; idx[t + 2] = v + 2;
                idx[t + 3] = v; idx[t + 4] = v + 2; idx[t + 5] = v + 3;
            }
            mesh.vertices = verts;
            mesh.uv = corner;
            mesh.uv2 = id;
            mesh.SetIndices(idx, MeshTopology.Triangles, 0, false);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2000f);   // реальне положення — у шейдері
            return mesh;
        }

        private static readonly int ArenaId = Shader.PropertyToID("_World_ArenaSize");
        private int _weatherDrawn = -1, _lifeDrawn = -1;

        /// <summary>
        /// Малює лише активну частину мешу: шейдер вмикає частинки за індексом (перші saturate(total)·densityK),
        /// тож решту квадратів (до ~200 тис. вершин у мряку) GPU більше не перебирає.
        /// </summary>
        private void Draw(Material mat, Mesh mesh, int total, float share, ref int drawn)
        {
            int want = Mathf.Clamp(Mathf.CeilToInt(total * Mathf.Clamp01(share) / 256f) * 256 + 256, 256, total);
            if (want != drawn)
            {
                mesh.SetSubMesh(0, new SubMeshDescriptor(0, want * 6, MeshTopology.Triangles),
                    MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers);
                drawn = want;
            }
            var rp = new RenderParams(mat)
            {
                worldBounds = new Bounds(Vector3.zero, Vector3.one * 2000f),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                layer = gameObject.layer,
            };
            Graphics.RenderMesh(rp, mesh, 0, Matrix4x4.identity);
        }

        private void LateUpdate()
        {
            var d = WeatherDirector.Instance;
            if (d == null || _weatherMat == null) return;
            float arena = Mathf.Max(Shader.GetGlobalFloat(ArenaId), 4f);
            float wTotal = d.Precip + d.Sand + d.Ash;
            if (wTotal > 0.001f)
            {
                if (_weatherCount != maxParticles) { _weatherMesh = BuildMesh(_weatherMesh, maxParticles, 12345, "Cora Precipitation"); _weatherCount = maxParticles; _weatherDrawn = -1; }
                float densityK = Mathf.Clamp(Mathf.Pow(arena / 60f, 1.2f), 0.15f, 1f);     // як у шейдері
                Draw(_weatherMat, _weatherMesh, maxParticles, Mathf.Clamp01(wTotal) * densityK, ref _weatherDrawn);
            }
            if (d.Life > 0.001f)
            {
                if (_lifeCount != maxLife) { _lifeMesh = BuildMesh(_lifeMesh, maxLife, 777, "Cora Life"); _lifeCount = maxLife; _lifeDrawn = -1; }
                float densityK = Mathf.Clamp((arena / 120f) * (arena / 120f), 0.03f, 1f);    // як у шейдері
                Draw(_lifeMat, _lifeMesh, maxLife, Mathf.Clamp01(d.Life) * densityK, ref _lifeDrawn);
            }
        }
    }
}

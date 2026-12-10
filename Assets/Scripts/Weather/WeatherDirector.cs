using Cora.Meshing;
using Cora.Shape;
using Cora.World;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Cora.Weather
{
    /// <summary>
    /// Погода діорами (Пакет 3, Етап 1). Щокадру рахує з повзунка Weather і кнопки «Струс» глобальні змінні
    /// шейдерів <c>_Wx_*</c> (CoraWeather.hlsl) — меш і план НЕ перебудовуються.
    ///
    /// Дві групи змінних:
    /// • видима погода — повзунок + Shake: опади в повітрі, бризки, вітер, хвилі, туман штилю;
    /// • накопичення — лише повзунок (з плавним наростанням / таненням): мокрість, калюжі, підйом води,
    ///   сніговий шар і замети, пил, попіл, роса, іній. Shake їх не змінює.
    ///
    /// Тип опадів — від клімату вигляду (Surf*): біля лави — попіл, у пустелі — пісок, інакше вода,
    /// а дощ чи сніг — за висотою (снігова лінія, у бурю — нижче). Модель перевірено в sim/weather_model.py.
    /// Якщо в сцені компонента немає — створюється сам.
    /// </summary>
    [DefaultExecutionOrder(-150)]
    [DisallowMultipleComponent]
    public class WeatherDirector : MonoBehaviour
    {
        /// <summary>Найбільший підйом води від дощу, м (запас сітки води в WaterReactor).</summary>
        public const float MaxRise = 0.55f;

        public static WeatherDirector Instance { get; private set; }

        [Header("Струс (Shake)")]
        [Tooltip("Наростання бурі після натискання, с.")]
        [SerializeField, Min(0.1f)] private float shakeRise = 3f;
        [Tooltip("Повернення до значення повзунка, с.")]
        [SerializeField, Min(0.1f)] private float shakeFall = 10f;

        [Header("Накопичення: час наростання / танення, с")]
        [SerializeField] private Vector2 wetTime = new Vector2(1.5f, 6f);
        [SerializeField] private Vector2 puddleTime = new Vector2(4f, 10f);
        [SerializeField] private Vector2 riseTime = new Vector2(4f, 8f);
        [Tooltip("Сніговий шар і замети: ~7 с до стану поточної погоди (3τ ≈ 7 с) — і коли росте, і коли тане.")]
        [SerializeField] private Vector2 snowTime = new Vector2(2.3f, 2.3f);
        [SerializeField] private Vector2 dustTime = new Vector2(4f, 8f);
        [SerializeField] private Vector2 dewTime = new Vector2(3f, 5f);

        [Header("Сила")]
        [Tooltip("Товщина свіжого снігового шару на арені 40 м, м (на більших — трохи товща, щоб було видно).")]
        [SerializeField, Range(0f, 0.5f)] private float snowDepth = 0.25f;
        [Tooltip("Підйом води в зливу на арені 40 м, м.")]
        [SerializeField, Range(0f, 0.5f)] private float waterRise = 0.3f;
        [Tooltip("Множник вітру для гойдання рослин і тканин (_Cora_WindStrength).")]
        [SerializeField, Range(0f, 4f)] private float windToShader = 2f;

        // ---------- Стан ----------
        private float _shakeT = -1f, _shakeEnv, _shakeFrom;
        private bool _hasAcc;
        private float _wet, _puddle, _rise, _snow, _dust, _ash, _dew, _frost;
        private float _time, _windRun, _wavePhase, _rainbow, _leafRun;
        private Vector2 _cloudOffset;

        /// <summary>Видима погода (повзунок + Shake), −1…+1.</summary>
        public float VisibleWeather { get; private set; }
        /// <summary>Чи триває «струс».</summary>
        public bool IsShaking => _shakeT >= 0f;
        /// <summary>Сила «струсу» 0..1 (для анімації кнопки).</summary>
        public float ShakeAmount => _shakeEnv;
        /// <summary>Інтенсивності видимих опадів (для WeatherPrecipitation).</summary>
        public float Precip { get; private set; }
        public float Sand { get; private set; }
        public float Ash { get; private set; }
        /// <summary>Сума пилку, світлячків і метеликів (для WeatherPrecipitation).</summary>
        public float Life { get; private set; }
        /// <summary>Довжина бурульок 0..1 (для WeatherSettlementFx).</summary>
        public float IcicleLength { get; private set; }
        /// <summary>Частка хат із димом 0..1.</summary>
        public float SmokeShare { get; private set; }
        /// <summary>Тип водних опадів сцени: 0 — дощ, 1 — сніг (один на сцену).</summary>
        public float SnowType { get; private set; }
        /// <summary>Частота блискавок 0..1.</summary>
        public float LightningRate { get; private set; }

        private static class Ids
        {
            public static readonly int Storm = Shader.PropertyToID("_Wx_Storm");
            public static readonly int Calm = Shader.PropertyToID("_Wx_Calm");
            public static readonly int Precip = Shader.PropertyToID("_Wx_Precip");
            public static readonly int Sand = Shader.PropertyToID("_Wx_Sand");
            public static readonly int Ash = Shader.PropertyToID("_Wx_Ash");
            public static readonly int Wind = Shader.PropertyToID("_Wx_Wind");
            public static readonly int Fog = Shader.PropertyToID("_Wx_Fog");
            public static readonly int SnowBoostVis = Shader.PropertyToID("_Wx_SnowBoostVis");
            public static readonly int Wet = Shader.PropertyToID("_Wx_Wet");
            public static readonly int Puddle = Shader.PropertyToID("_Wx_Puddle");
            public static readonly int Rise = Shader.PropertyToID("_Wx_Rise");
            public static readonly int SnowAcc = Shader.PropertyToID("_Wx_SnowAcc");
            public static readonly int SnowBoost = Shader.PropertyToID("_Wx_SnowBoost");
            public static readonly int SnowDepth = Shader.PropertyToID("_Wx_SnowDepth");
            public static readonly int Dust = Shader.PropertyToID("_Wx_Dust");
            public static readonly int AshAcc = Shader.PropertyToID("_Wx_AshAcc");
            public static readonly int Dew = Shader.PropertyToID("_Wx_Dew");
            public static readonly int Frost = Shader.PropertyToID("_Wx_Frost");
            public static readonly int Time = Shader.PropertyToID("_Wx_Time");
            public static readonly int WindRun = Shader.PropertyToID("_Wx_WindRun");
            public static readonly int WavePhase = Shader.PropertyToID("_Wx_WavePhase");
            public static readonly int WindStrength = Shader.PropertyToID("_Cora_WindStrength");
            public static readonly int Icicle = Shader.PropertyToID("_Wx_Icicle");
            public static readonly int SmokeShare = Shader.PropertyToID("_Wx_SmokeShare");
            public static readonly int Mirage = Shader.PropertyToID("_Wx_Mirage");
            public static readonly int Pollen = Shader.PropertyToID("_Wx_Pollen");
            public static readonly int Fireflies = Shader.PropertyToID("_Wx_Fireflies");
            public static readonly int Butterflies = Shader.PropertyToID("_Wx_Butterflies");
            public static readonly int Ground = Shader.PropertyToID("_Wx_Ground");
            public static readonly int GroundParams = Shader.PropertyToID("_Wx_GroundParams");
            public static readonly int TerrainMin = Shader.PropertyToID("_Cora_TerrainMin");
            public static readonly int TerrainMax = Shader.PropertyToID("_Cora_TerrainMax");
            public static readonly int SunColor = Shader.PropertyToID("_Wx_SunColor");
            public static readonly int SunDir = Shader.PropertyToID("_Wx_SunDir");
            public static readonly int SkyColor = Shader.PropertyToID("_Wx_SkyColor");
            public static readonly int WaveParams = Shader.PropertyToID("_Wx_WaveParams");
            public static readonly int Leaves = Shader.PropertyToID("_Wx_Leaves");
            public static readonly int SnowType = Shader.PropertyToID("_Wx_SnowType");
            public static readonly int LeafRun = Shader.PropertyToID("_Wx_LeafRun");
            public static readonly int TreeParams = Shader.PropertyToID("_Wx_TreeParams");
            public static readonly int Rainbow = Shader.PropertyToID("_Wx_Rainbow");
            public static readonly int Clouds = Shader.PropertyToID("_Wx_Clouds");
            public static readonly int WindDir = Shader.PropertyToID("_Cora_WindDir");
            public static readonly int WaveScale = Shader.PropertyToID("_WaveScale");
            public static readonly int WaveSpeed = Shader.PropertyToID("_WaveSpeed");
            public static readonly int WaveHeight = Shader.PropertyToID("_WaveHeight");
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoCreate()
        {
            if (FindAnyObjectByType<WeatherDirector>() != null) return;
            var go = new GameObject("Cora Weather");
            go.AddComponent<WeatherDirector>();
        }

        /// <summary>Кнопка «Струс»: буря наростає ~3 с, потім повертається до повзунка ~10 с. Накопичення не змінює.</summary>
        public void Shake()
        {
            _shakeFrom = _shakeEnv;
            _shakeT = 0f;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this) { enabled = false; return; }
            Instance = this;
            if (GetComponent<WeatherPrecipitation>() == null) gameObject.AddComponent<WeatherPrecipitation>();
            if (GetComponent<WeatherSettlementFx>() == null) gameObject.AddComponent<WeatherSettlementFx>();
            if (GetComponent<WeatherLightning>() == null) gameObject.AddComponent<WeatherLightning>();
            if (GetComponent<AtmosphereDirector>() == null) gameObject.AddComponent<AtmosphereDirector>();
            if (GetComponent<LightScheduler>() == null) gameObject.AddComponent<LightScheduler>();
            BakeCloudTexture();
        }

        // ---------- Текстура плям тіней хмар ----------
        private Texture2D _cloudTex;
        private static readonly int CloudTexId = Shader.PropertyToID("_Wx_CloudTex");

        /// <summary>
        /// Безшовний шум плям хмар (той самий вигляд, що й два шуми в шейдері: 0.65 + 0.35 на частоті ×2.25),
        /// 256² на період 16 одиниць шуму. Печеться раз; WxCloudShadow робить одну вибірку замість двох шумів.
        /// </summary>
        private void BakeCloudTexture()
        {
            const int N = 256, P = 16;
            if (_cloudTex == null)
                _cloudTex = new Texture2D(N, N, TextureFormat.R8, false, true)
                { name = "Cora Cloud Noise", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
            var px = _cloudTex.GetPixelData<byte>(0);
            for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float qx = x * (float)P / N, qy = y * (float)P / N;
                float n = PeriodicNoise(qx, qy, P, 11) * 0.65f + PeriodicNoise(qx * 2.25f + 4f, qy * 2.25f + 4f, P * 9 / 4, 29) * 0.35f;
                px[x + y * N] = (byte)Mathf.Clamp(Mathf.RoundToInt(n * 255f), 0, 255);
            }
            _cloudTex.Apply(false, true);
            Shader.SetGlobalTexture(CloudTexId, _cloudTex);
        }

        private static float PeriodicNoise(float x, float y, int period, int salt)
        {
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            float a = Hash01(ix, iy, period, salt), b = Hash01(ix + 1, iy, period, salt);
            float c = Hash01(ix, iy + 1, period, salt), d = Hash01(ix + 1, iy + 1, period, salt);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        private static float Hash01(int x, int y, int period, int salt)
        {
            x = ((x % period) + period) % period; y = ((y % period) + period) % period;
            unchecked
            {
                uint h = (uint)x * 0x8DA6B343u ^ (uint)y * 0xD8163841u ^ (uint)salt * 0xCB1AB31Fu;
                h ^= h >> 13; h *= 0x5BD1E995u; h ^= h >> 15;
                return (h & 0xFFFF) / 65535f;
            }
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_diorama != null) _diorama.SceneUpdated -= BuildGroundMap;
            if (_groundTex != null) Destroy(_groundTex);
            if (_cloudTex != null) Destroy(_cloudTex);
            if (_noIsl.IsCreated) _noIsl.Dispose();
        }

        // ---------- Світло для частинок і туману ----------
        private Light _sun;
        private float _sunSearch;
        private readonly Vector3[] _skyDir = { Vector3.up };
        private readonly Color[] _skyCol = new Color[1];

        /// <summary>
        /// Колір сонця й неба — у глобальні _Wx_Sun* / _Wx_SkyColor: у повноекранному проході туману й у процедурних
        /// мешах частинок вбудовані SampleSH / _MainLightColor не гарантовані (туман виходив чорним і мерехтів).
        /// </summary>
        private void PushLight(float dt)
        {
            if (_sun == null || !_sun.isActiveAndEnabled)
            {
                _sun = RenderSettings.sun;
                _sunSearch -= dt;
                if (_sun == null && _sunSearch <= 0f)
                {
                    _sunSearch = 2f;
                    float best = -1f;
                    foreach (var l in FindObjectsByType<Light>())
                        if (l.type == LightType.Directional && l.isActiveAndEnabled && l.intensity > best) { best = l.intensity; _sun = l; }
                }
            }
            Color sc = _sun != null ? _sun.color.linear * _sun.intensity : new Color(1f, 0.97f, 0.92f);
            Vector3 fwd = _sun != null ? _sun.transform.forward : Vector3.down;
            Shader.SetGlobalVector(Ids.SunColor, new Vector4(sc.r, sc.g, sc.b, 1f));
            Shader.SetGlobalVector(Ids.SunDir, new Vector4(fwd.x, fwd.y, fwd.z, _sun != null ? 1f : 0f));
            RenderSettings.ambientProbe.Evaluate(_skyDir, _skyCol);
            Shader.SetGlobalVector(Ids.SkyColor, new Vector4(_skyCol[0].r, _skyCol[0].g, _skyCol[0].b, 1f));
        }

        // ---------- Параметри хвиль із матеріалу води — човни йдуть по тих самих хвилях ----------
        private Renderer _waterRenderer;
        private float _waterSearch;

        private void PushWaveParams(float dt)
        {
            if (_waterRenderer == null)
            {
                _waterSearch -= dt;
                if (_waterSearch > 0f) return;
                _waterSearch = 2f;
                var wr = FindAnyObjectByType<WaterReactor>();
                if (wr != null) _waterRenderer = wr.GetComponent<MeshRenderer>();
                if (_waterRenderer == null) return;
            }
            var mat = _waterRenderer.sharedMaterial;
            if (mat == null || !mat.HasProperty(Ids.WaveScale)) return;
            Shader.SetGlobalVector(Ids.WaveParams, new Vector4(mat.GetFloat(Ids.WaveScale), mat.GetFloat(Ids.WaveSpeed), mat.GetFloat(Ids.WaveHeight), 0f));
        }

        // ---------- Карта висот для частинок життя (над землею) ----------
        private const int GroundRes = 96;
        private DioramaMeshReactor _diorama;
        private Texture2D _groundTex;

        private void Start()
        {
            _diorama = DioramaMeshReactor.Instance != null ? DioramaMeshReactor.Instance : FindAnyObjectByType<DioramaMeshReactor>();
            if (_diorama == null) return;
            _diorama.SceneUpdated += BuildGroundMap;
            if (_diorama.HasMesh) BuildGroundMap();
        }

        /// <summary>Лише на остаточній перебудові (SceneUpdated), не на кожному кадрі переходу: ~9 тис. вибірок.</summary>
        private int _groundShape = -1;

        private void BuildGroundMap()
        {
            var m = WorldEvaluationManager.Instance;
            if (_diorama == null || m == null) return;
            // Карта залежить лише від форми (земля без тераформу + острови) — зміна плану її не змінює.
            if (_diorama.ShapeVersion == _groundShape && _groundShape >= 0 && _groundTex != null) return;
            _groundShape = _diorama.ShapeVersion;
            using var _t = CoraTiming.Measure("Weather.GroundMap");
            // R — земля (без островів), G — верх літаючого острова над точкою (-1e4 — острова немає):
            // опади під островом не йдуть (укриття), туман штилю лягає й на острови, життя літає й над ними.
            if (_groundTex == null)
                _groundTex = new Texture2D(GroundRes, GroundRes, TextureFormat.RGFloat, false, true)
                { name = "Cora Weather Ground", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            float half = 0.5f * Mathf.Max(m.Get(WorldVars.ArenaSize), 4f);
            if (!_diorama.TryGetGroundCache(out NativeArray<float> grounds, out GridInfo grid)) { _groundShape = -1; return; }
            var raw = _groundTex.GetPixelData<Vector2>(0);
            var ig = _diorama.IslandGrid;
            bool hasIsl = ig != null && ig.valid && ig.Native.IsCreated;
            if (!_noIsl.IsCreated) _noIsl = new NativeArray<float4>(1, Allocator.Persistent);
            // Burst, усі ядра: земля з кешу стовпчиків мешу, верх острова — зі спільної сітки (раніше — 9 тис. вибірок
            // керованим кодом на головному потоці, ~0.2–0.7 с у редакторі).
            new WxGroundJob
            {
                Shape = _diorama.CurrentShape, Grid = grid, Grounds = grounds,
                Isl = hasIsl ? ig.Native : _noIsl, HasIsl = hasIsl ? 1 : 0,
                IslN = hasIsl ? ig.n : 0, IslLo = hasIsl ? ig.lo : float2.zero, IslCell = hasIsl ? ig.cell : 1f,
                Half = half, Res = GroundRes, Out = raw,
            }.Schedule(GroundRes * GroundRes, 64).Complete();
            bool anyIsl = false;
            if (hasIsl)
                for (int i = 0; i < raw.Length && !anyIsl; i++) anyIsl = raw[i].y > -1e3f;
            _groundTex.Apply(false, false);
            Shader.SetGlobalTexture(Ids.Ground, _groundTex);
            Shader.SetGlobalVector(Ids.GroundParams, new Vector4(half, 1f, anyIsl ? 1f : 0f, 0f));   // z — є острови (туман на них)
        }

        private static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private NativeArray<float4> _noIsl;

        [BurstCompile(CompileSynchronously = true)]
        private struct WxGroundJob : IJobParallelFor
        {
            public WorldShape Shape;
            public GridInfo Grid;
            [ReadOnly] public NativeArray<float> Grounds;
            [ReadOnly] public NativeArray<float4> Isl;
            public int HasIsl, IslN, Res;
            public float2 IslLo;
            public float IslCell, Half;
            [WriteOnly] public NativeArray<Vector2> Out;

            public void Execute(int i)
            {
                int x = i % Res, z = i / Res;
                var xz = new float2(-Half + (x + 0.5f) / Res * 2f * Half, -Half + (z + 0.5f) / Res * 2f * Half);
                float ground = Shape.GroundFromBase(xz, GroundCache.SampleBase(Grid, Grounds, xz));
                float isl = -1e4f;
                if (HasIsl != 0)
                {
                    int ix = (int)math.round((xz.x - IslLo.x) / IslCell), iz = (int)math.round((xz.y - IslLo.y) / IslCell);
                    if (ix >= 0 && iz >= 0 && ix < IslN && iz < IslN)
                    {
                        float4 c = Isl[ix + iz * IslN];
                        if (c.z >= 0f && c.x > ground + 1f) isl = c.x;
                    }
                }
                Out[i] = new Vector2(ground, isl);
            }
        }

        private float Envelope(float dt)
        {
            if (_shakeT < 0f) { _shakeEnv = 0f; return 0f; }
            _shakeT += dt;
            if (_shakeT < shakeRise) _shakeEnv = Mathf.Lerp(_shakeFrom, 1f, Smooth(0f, 1f, _shakeT / shakeRise));
            else if (_shakeT < shakeRise + shakeFall) _shakeEnv = 1f - Smooth(0f, 1f, (_shakeT - shakeRise) / shakeFall);
            else { _shakeEnv = 0f; _shakeT = -1f; }
            return _shakeEnv;
        }

        private static float Approach(float cur, float target, Vector2 times, float dt)
        {
            float tau = Mathf.Max(target > cur ? times.x : times.y, 0.01f);
            return cur + (target - cur) * (1f - Mathf.Exp(-dt / tau));
        }

        private void Update()
        {
            var m = WorldEvaluationManager.Instance;
            if (m == null) return;
            float dt = Time.deltaTime;
            _time += dt;
            PushLight(dt);
            PushWaveParams(dt);

            float w = m.CurrentState.weather;                     // повзунок (уже плавно анімований менеджером)
            float sc = m.Get(ClimateVars.SurfClimate);
            float surfVolc = m.Get(ClimateVars.SurfVolcanic), surfAeol = m.Get(ClimateVars.SurfAeolian);
            float frozen = m.Get(ClimateVars.SeaFrozen), dry = m.Get(ClimateVars.SeaDry);
            float arena = Mathf.Max(m.Get(WorldVars.ArenaSize), 4f);

            // Тип опадів за кліматом вигляду.
            // Пилова буря — лише в пустелі й лише при вологості вигляду нижче −0.1; разом із дощем не буває
            // (або пісок, або дощ — перемикання м'яке, у вузькій смузі).
            float shType = m.Get(ClimateVars.SurfHumidity);
            float wAsh = Mathf.Clamp01(surfVolc * 1.5f);
            float sandRaw = Mathf.Clamp01(surfAeol * 2.5f) * (1f - Smooth(-0.15f, -0.08f, shType));
            float sandWin = Smooth(0.3f, 0.4f, sandRaw);
            float wSand = sandWin * (1f - wAsh);
            float wWater = (1f - sandWin) * (1f - wAsh);
            // Свіжий сніг у помірному кліматі — лише на справжніх горах (на пласкій діорамі «верх 35 % висоти» — це
            // кілька метрів, і сніг ішов би скрізь). У теплі не випадає взагалі.
            float tMin = Shader.GetGlobalFloat(Ids.TerrainMin), tMax = Shader.GetGlobalFloat(Ids.TerrainMax);
            float mountains = Smooth(0.1f, 0.3f, (tMax - tMin) / arena);
            // Один тип водних опадів на сцену — дощ АБО сніг (без суміші за висотою): той, що з'являється першим, коли
            // погода зростає, тобто переважає за висотою вже на початку (снігова лінія без бурі нижче половини рельєфу).
            float surfSnow0 = m.Get(ClimateVars.SurfSnow);
            float snowType = Smooth(0.4f, 0.56f, surfSnow0);
            SnowType = snowType;
            // Сніг — то свіжий сніг лягає скрізь (лінія опускається до низу в міру накопичення); дощ — свіжого снігу немає.
            float snowClimate = snowType * (1f - surfSnow0);
            _ = mountains;

            // ---------- Видима погода (повзунок + Shake) ----------
            float env = Envelope(dt);
            float visW = Mathf.Lerp(w, 1f, env);
            VisibleWeather = visW;
            float storm = Mathf.Clamp01(visW), calm = Mathf.Clamp01(-visW);
            float p = Smooth(0.12f, 0.85f, storm);
            Precip = p * wWater;
            Sand = p * wSand;
            Ash = Mathf.Max(p, 0.15f) * wAsh;                     // біля лави попіл сиплеться й у тиху погоду
            float wind = Mathf.Clamp01(0.08f + 0.92f * Smooth(0.05f, 0.95f, storm)) * (1f - calm);

            // Шляхи, що накопичуються (знесення частинок, фаза хвиль): швидкість змінюється — позиції не стрибають.
            _windRun += wind * dt;
            _wavePhase += (1f + 1.5f * wind) * dt;
            if (_windRun > 1e5f) _windRun -= 1e5f;
            if (_wavePhase > 1e5f) _wavePhase -= 1e5f;

            // ---------- Накопичення (лише повзунок) ----------
            float a = Mathf.Clamp01(w), cm = Mathf.Clamp01(-w);
            float aP = Smooth(0.12f, 0.85f, a);
            float scale = Mathf.Sqrt(Mathf.Clamp(arena / 40f, 0.25f, 3f));
            float rainK = wWater * (1f - snowType), snowK = wWater * snowType;
            float tWet = aP * (rainK + 0.2f * snowK);
            float tPuddle = Smooth(0.3f, 1f, a) * rainK;
            float tRise = Mathf.Min(waterRise * scale, MaxRise) * Smooth(0.45f, 1f, a) * rainK * (1f - frozen) * (1f - dry);
            float tSnow = aP * snowK;
            float tDust = aP * wSand;
            float tAsh = aP * wAsh;
            float tDew = Smooth(0.2f, 0.8f, cm) * Smooth(-0.25f, 0f, sc) * (1f - 0.7f * wSand);
            float tFrost = Smooth(0.2f, 0.8f, cm) * (1f - Smooth(-0.25f, 0f, sc));

            if (!_hasAcc)
            {
                _wet = tWet; _puddle = tPuddle; _rise = tRise; _snow = tSnow; _dust = tDust; _ash = tAsh; _dew = tDew; _frost = tFrost;
                _hasAcc = true;
            }
            else
            {
                _wet = Approach(_wet, tWet, wetTime, dt);
                _puddle = Approach(_puddle, tPuddle, puddleTime, dt);
                _rise = Approach(_rise, tRise, riseTime, dt);
                _snow = Approach(_snow, tSnow, snowTime, dt);
                _dust = Approach(_dust, tDust, dustTime, dt);
                _ash = Approach(_ash, tAsh, dustTime, dt);
                _dew = Approach(_dew, tDew, dewTime, dt);
                _frost = Approach(_frost, tFrost, dewTime, dt);
            }

            // ---------- Життя, дим, бурульки, марево ----------
            float nature = m.Get(WorldVars.Nature), pop = m.Get(WorldVars.Population);
            float sh = m.Get(ClimateVars.SurfHumidity), surfSnow = m.Get(ClimateVars.SurfSnow);
            // Метелики, світлячки, пилок — лише при видимій погоді < 0.2 (у дощ і бурю не літають).
            float lifeK = Smooth(-0.2f, 0.4f, nature) * (1f - Smooth(0.1f, 0.2f, visW)) * (1f - wSand) * (1f - wAsh) * (1f - Smooth(0.3f, 0.7f, surfSnow));
            // Кількість: пилок ×0.8, світлячки й метелики ×0.35 від першої версії.
            float pollen = lifeK * Smooth(-0.25f, 0.1f, sc) * (1f - Smooth(0.6f, 0.9f, sc)) * (0.35f + 0.65f * calm) * 0.4f;
            float fireflies = lifeK * Smooth(-0.15f, 0.25f, sc) * Smooth(-0.3f, 0.2f, sh) * Smooth(0.1f, 0.6f, calm) * 0.35f;
            float butterflies = lifeK * Smooth(-0.1f, 0.25f, sc) * Smooth(-0.5f, 0f, sh) * (1f - 0.5f * calm) * 0.21f;
            Life = pollen + fireflies + butterflies;
            IcicleLength = Smooth(0.3f, 0.7f, surfSnow) * Mathf.Clamp01(0.45f + 0.55f * _snow + 0.25f * _frost);
            SmokeShare = Mathf.Clamp01(Mathf.Lerp(0.45f, 0.85f, Smooth(0f, 0.6f, -sc)) - 0.3f * Smooth(0.2f, 0.7f, sc))
                         * (1f - 0.5f * storm) * Smooth(-0.1f, 0.3f, pop);
            float mirage = Mathf.Clamp01(surfAeol * 2f) * Smooth(0.3f, 0.7f, sc) * (1f - storm);

            // Листопад (помірний клімат з природою; у пустелі, холоді, спеці й біля лави — ні). Кількість від видимої погоди
            // (×1 — найбільше в першій версії): −0.5 → 0, −0.4 → 0.1, далі майже по параболі (спершу повільно) до 1.3 на +0.25,
            // 1.3 до +0.4, потім спадає до 0.4 на +1. Поведінка — у шейдері: ≤ 0 падає просто вниз, > 0 — за вітром,
            // від +0.4 поступово як у шторм.
            float leafX;
            if (visW <= -0.5f) leafX = 0f;
            else if (visW < -0.4f) leafX = 0.1f * (visW + 0.5f) / 0.1f;
            else if (visW < 0.25f) { float u = (visW + 0.4f) / 0.65f; leafX = 0.1f + 1.2f * u * u; }
            else if (visW < 0.4f) leafX = 1.3f;
            else leafX = Mathf.Lerp(1.3f, 0.4f, Smooth(0.4f, 1f, visW));
            // Листя — лише якщо в сцені є листяні дерева (карту густоти пече PropsDirector).
            Vector4 treeP = Shader.GetGlobalVector(Ids.TreeParams);
            // Шейдер пропускає лише листки біля дерев (≈ частка арени під лісом) — запускаємо більше, щоб біля дерев
            // густота лишалась як була.
            float trees = treeP.y > 0.5f ? Smooth(0f, 0.04f, treeP.z) * Mathf.Clamp(1f / (treeP.z + 0.15f), 1f, 3.5f) : 0f;
            float leaves = Smooth(-0.2f, 0.4f, nature) * leafX * 0.5f * trees
                           * (1f - wSand) * (1f - wAsh) * (1f - Smooth(0.4f, 0.8f, surfSnow)) * (1f - Smooth(0.45f, 0.75f, sc));
            // Знесення листя вітром — лише при погоді > 0 (при ≤ 0 падає вниз); шлях накопичується, щоб не було стрибків.
            float leafDrift = Smooth(0f, 0.1f, visW);
            _leafRun += leafDrift * (0.4f + 3f * wind) * dt;
            if (_leafRun > 1e5f) _leafRun -= 1e5f;
            Life += leaves;

            // Блискавки: від Weather ≈ +0.5, частіше з бурею; лише дощ / сніг або попіл.
            LightningRate = Smooth(0.5f, 1f, storm) * Mathf.Clamp01(wWater + wAsh);

            // Веселка: видима погода в (0; 0.2] — після дощу, не в кожному світі (seed), лише з водними опадами.
            uint hr = Unity.Mathematics.math.hash(new int2(m.Seed, 0x7A1B));
            float seedOk = (hr & 0xFFFF) / 65535f < 0.6f ? 1f : 0f;
            float rbTarget = Smooth(0f, 0.04f, visW) * (1f - Smooth(0.16f, 0.2f, visW)) * seedOk * wWater * (1f - Smooth(0.3f, 0.7f, surfSnow));
            _rainbow = Approach(_rainbow, rbTarget, new Vector2(1.5f, 1.0f), dt);

            // Тіні хмар: покриття росте з бурею, у пустелі — ясніше; пливуть за вітром.
            Vector4 wd4 = Shader.GetGlobalVector(Ids.WindDir);
            var wdir = new Vector2(wd4.x, wd4.y);
            if (wdir.sqrMagnitude < 1e-4f) wdir = Vector2.right;
            _cloudOffset -= wdir.normalized * (0.012f + 0.05f * wind) * dt;
            if (_cloudOffset.sqrMagnitude > 1e6f) _cloudOffset = Vector2.zero;
            float cover = Mathf.Clamp01(0.25f + 0.55f * storm + 0.1f * calm - 0.18f * wSand);
            float cloudK = 0.42f * (1f - 0.6f * calm);

            // ---------- У шейдери ----------
            Shader.SetGlobalFloat(Ids.Icicle, IcicleLength);
            Shader.SetGlobalFloat(Ids.SmokeShare, SmokeShare);
            Shader.SetGlobalFloat(Ids.Mirage, mirage);
            Shader.SetGlobalFloat(Ids.Leaves, leaves);
            Shader.SetGlobalFloat(Ids.SnowType, snowType);
            Shader.SetGlobalFloat(Ids.LeafRun, _leafRun);
            Shader.SetGlobalFloat(Ids.Rainbow, _rainbow);
            Shader.SetGlobalVector(Ids.Clouds, new Vector4(_cloudOffset.x, _cloudOffset.y, cover, cloudK));
            Shader.SetGlobalFloat(Ids.Pollen, pollen);
            Shader.SetGlobalFloat(Ids.Fireflies, fireflies);
            Shader.SetGlobalFloat(Ids.Butterflies, butterflies);
            Shader.SetGlobalFloat(Ids.Storm, storm);
            Shader.SetGlobalFloat(Ids.Calm, calm);
            Shader.SetGlobalFloat(Ids.Precip, Precip);
            Shader.SetGlobalFloat(Ids.Sand, Sand);
            Shader.SetGlobalFloat(Ids.Ash, Ash);
            Shader.SetGlobalFloat(Ids.Wind, wind);
            Shader.SetGlobalFloat(Ids.Fog, Smooth(0.15f, 0.85f, calm));
            Shader.SetGlobalFloat(Ids.SnowBoostVis, Precip * snowClimate);
            Shader.SetGlobalFloat(Ids.Wet, _wet);
            Shader.SetGlobalFloat(Ids.Puddle, _puddle);
            Shader.SetGlobalFloat(Ids.Rise, _rise);
            Shader.SetGlobalFloat(Ids.SnowAcc, _snow);
            Shader.SetGlobalFloat(Ids.SnowBoost, _snow * snowClimate);
            Shader.SetGlobalFloat(Ids.SnowDepth, snowDepth * scale);
            Shader.SetGlobalFloat(Ids.Dust, _dust);
            Shader.SetGlobalFloat(Ids.AshAcc, _ash);
            Shader.SetGlobalFloat(Ids.Dew, _dew);
            Shader.SetGlobalFloat(Ids.Frost, _frost);
            Shader.SetGlobalFloat(Ids.Time, _time);
            Shader.SetGlobalFloat(Ids.WindRun, _windRun);
            Shader.SetGlobalFloat(Ids.WavePhase, Mathf.Max(_wavePhase, 0.001f));
            Shader.SetGlobalFloat(Ids.WindStrength, wind * windToShader);
        }

        private void OnDisable()
        {
            // Без директора — ясна погода (нічого не мокне, не засипає й не піднімається).
            foreach (int id in new[] { Ids.Storm, Ids.Calm, Ids.Precip, Ids.Sand, Ids.Ash, Ids.Wind, Ids.Fog, Ids.SnowBoostVis,
                                       Ids.Wet, Ids.Puddle, Ids.Rise, Ids.SnowAcc, Ids.SnowBoost, Ids.Dust, Ids.AshAcc,
                                       Ids.Dew, Ids.Frost, Ids.WindStrength, Ids.Icicle, Ids.SmokeShare, Ids.Mirage,
                                       Ids.Pollen, Ids.Fireflies, Ids.Butterflies, Ids.Leaves, Ids.Rainbow })
                Shader.SetGlobalFloat(id, 0f);
            Shader.SetGlobalVector(Ids.Clouds, Vector4.zero);
        }
    }
}

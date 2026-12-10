using Cora.CameraControl;
using Cora.Shape;
using Cora.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Cora.Weather
{
    /// <summary>
    /// Світло й атмосфера (Пакет 3, Етап 2). Час доби — від осі Weather (повзунок, без Shake):
    /// −1 — схід сонця (сонце на горизонті на сході), 0 — полудень, +1 — захід (на горизонті на заході).
    /// • Сонце (Directional Light) іде по дузі: азимут схід → південь → захід, висота — найбільша опівдні;
    ///   рух плавний (згладжування — і під час перебудови / завантаження).
    /// • Небо — градієнт Cora/Sky (фон), той самий — у дзеркалі води й тумані; навколишнє світло — Trilight.
    /// • Буря (видима погода, з Shake): сонце слабшає, небо затягує, «грозовий» тон — у Volume.
    /// • Постобробка (свій глобальний Volume): Bloom, кольорокорекція за часом і кліматом, Bokeh DOF з фокусом
    ///   на кубі, навколо якого обертається камера, віньєтка, зерно.
    /// • Блискавка: спалах неба й навколишнього світла + точковий світильник у місці удару.
    /// Усі кольори й сили — в <see cref="AtmosphereSettings"/>.
    /// </summary>
    [DefaultExecutionOrder(-160)]
    [DisallowMultipleComponent]
    public class AtmosphereDirector : MonoBehaviour
    {
        [SerializeField] private AtmosphereSettings settings;
        [Tooltip("Directional Light сонця. Порожньо — RenderSettings.sun або найяскравіший Directional Light.")]
        [SerializeField] private Light sun;
        [SerializeField] private Shader skyShader;
        [Tooltip("Пріоритет власного глобального Volume (вище — перекриває інші профілі в цих параметрах).")]
        [SerializeField] private float volumePriority = 50f;

        public static AtmosphereDirector Instance { get; private set; }
        /// <summary>Згладжений час доби −1…+1 (для LightScheduler).</summary>
        public float TimeOfDay => _tau;
        public AtmosphereSettings Settings => settings;

        // ---- Ручні зміни з UI (годинник і компас): поверх автоматичного; клік по крутилці — назад до автоматичного.
        /// <summary>Час доби задано вручну годинником (24 год, і ніч теж).</summary>
        public bool TimeManual { get; private set; }
        /// <summary>Напрям світла задано вручну компасом — сталий азимут, незалежно від часу.</summary>
        public bool SunManual { get; private set; }
        /// <summary>Поточний (згладжений) час доби, год [0, 24).</summary>
        public float Hours => Mathf.Repeat(_hourDeg / 15f, 24f);
        /// <summary>Заданий годинником час (ціль, до згладжування), год.</summary>
        public float HoursTarget => _hourManual;
        /// <summary>0 — день, 1 — глибока ніч (сутінки ~1.5 год після заходу / перед сходом).</summary>
        public float Night01 { get; private set; }
        /// <summary>Азимут джерела світла зараз (сонце вдень, місяць уночі), ° (0 — +Z, 90 — +X).</summary>
        public float SunAzimuth { get; private set; }
        private float _hourManual = 12f, _hourDeg, _hourVel;
        private float _azManual, _manK, _manKVel;

        public void SetHoursManual(float hours) { _hourManual = Mathf.Repeat(hours, 24f); TimeManual = true; }
        public void ClearTimeManual() => TimeManual = false;
        /// <summary>Задати азимут світла (сталий, поки не скинути): тягнуть — без затримки.</summary>
        public void SetSunAzimuth(float azimuth)
        {
            _azManual = Mathf.Repeat(azimuth, 360f);
            SunManual = true;
            _manK = 1f; _manKVel = 0f;
        }
        public void ClearSunManual() => SunManual = false;

        private float _tau;
        private bool _hasTau;
        private Material _skyMat;
        private Volume _volume;
        private VolumeProfile _profile;
        private Bloom _bloom;
        private ColorAdjustments _color;
        private WhiteBalance _white;
        private Vignette _vignette;
        private FilmGrain _grain;
        private DepthOfField _dof;
        private float _flash;
        private Light _flashLight;
        private Vector3 _flashAt;
        private WeatherLightning _lightning;
        private OrbitCameraController _orbit;

        private static readonly int SkyZenithId = Shader.PropertyToID("_Wx_SkyZenith");
        private static readonly int SkyHorizonId = Shader.PropertyToID("_Wx_SkyHorizon");
        private static readonly int SkyGroundId = Shader.PropertyToID("_Wx_SkyGround");
        private static readonly int SunGlowId = Shader.PropertyToID("_Wx_SunGlow");
        private static readonly int FlashId = Shader.PropertyToID("_Wx_Flash");
        private static readonly int OvercastId = Shader.PropertyToID("_Wx_Overcast");
        private static readonly int StormDarkId = Shader.PropertyToID("_Cora_StormDark");
        private static readonly int PrecipId = Shader.PropertyToID("_Wx_Precip");
        private static readonly int SandId = Shader.PropertyToID("_Wx_Sand");
        private static readonly int AshId = Shader.PropertyToID("_Wx_Ash");
        private static readonly int SkySunId = Shader.PropertyToID("_Wx_SkySun");
        private static readonly int SkyMoonId = Shader.PropertyToID("_Wx_SkyMoon");
        private static readonly int SunDiscId = Shader.PropertyToID("_Wx_SunDisc");
        private static readonly int MoonDiscId = Shader.PropertyToID("_Wx_MoonDisc");
        private static readonly int MoonHaloId = Shader.PropertyToID("_Wx_MoonHalo");

        /// <summary>Напрям НА світило (азимут від +Z за годинниковою, висота) і видимість у w.</summary>
        private static Vector4 SkyDir(float azDeg, float elevDeg, float vis)
        {
            float a = azDeg * Mathf.Deg2Rad, e = elevDeg * Mathf.Deg2Rad;
            return new Vector4(Mathf.Sin(a) * Mathf.Cos(e), Mathf.Sin(e), Mathf.Cos(a) * Mathf.Cos(e), vis);
        }

        // Початкові налаштування тіней URP Asset — повертаємо при виході (зміни ассета в Play інакше лишились би у файлі).
        private UniversalRenderPipelineAsset _urp;
        private bool _shadowSaved;
        private float _savedDistance, _savedBorder;
        private int _savedCascades;
        private Vector3 _savedSplit4;
        private bool _sunCreated;
        private float _sunSearch;

        private void Awake()
        {
            Instance = this;
            if (settings == null) settings = AtmosphereSettings.CreateDefault();
            else settings.FillMissing();
        }

        private void OnEnable()
        {
            if (skyShader == null) skyShader = Shader.Find("Cora/Sky");
            if (skyShader != null)
            {
                _skyMat = new Material(skyShader) { name = "Cora Sky", hideFlags = HideFlags.DontSave };
                RenderSettings.skybox = _skyMat;
            }
            RenderSettings.ambientMode = AmbientMode.Trilight;
            BuildVolume();
        }

        private void OnDisable()
        {
            if (_lightning != null) _lightning.Flash -= OnFlash;
            _lightning = null;
            if (_volume != null) Destroy(_volume.gameObject);
            if (_profile != null) Destroy(_profile);
            if (_skyMat != null) Destroy(_skyMat);
            if (_flashLight != null) Destroy(_flashLight.gameObject);
            RestoreShadows();
            if (_sunCreated && sun != null) Destroy(sun.gameObject);
            _sunCreated = false;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void BuildVolume()
        {
            var go = new GameObject("Cora Atmosphere Volume");
            go.transform.SetParent(transform, false);
            _volume = go.AddComponent<Volume>();
            _volume.isGlobal = true;
            _volume.priority = volumePriority;
            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.name = "Cora Atmosphere (runtime)";
            _volume.sharedProfile = _profile;
            _bloom = _profile.Add<Bloom>(true);
            _color = _profile.Add<ColorAdjustments>(true);
            _white = _profile.Add<WhiteBalance>(true);
            _vignette = _profile.Add<Vignette>(true);
            _grain = _profile.Add<FilmGrain>(true);
            _dof = _profile.Add<DepthOfField>(true);
            _dof.mode.Override(DepthOfFieldMode.Bokeh);
            _grain.type.Override(FilmGrainLookup.Thin1);
            _color.hueShift.Override(0f);
            _color.colorFilter.Override(Color.white);
        }

        private static bool IsSun(Light l) => l != null && l.isActiveAndEnabled && l.type == LightType.Directional;

        // Сонце: вказане в полі → RenderSettings.sun → найяскравіше УВІМКНЕНЕ Directional Light → якщо немає жодного,
        // створюємо своє («Cora Sun», м'які тіні). Вимкнене / видалене сонце більше не «з'їдає» освітлення.
        private void FindSun()
        {
            if (IsSun(sun)) return;
            sun = null;
            if (IsSun(RenderSettings.sun)) sun = RenderSettings.sun;
            else
            {
                _sunSearch -= Time.unscaledDeltaTime;
                if (_sunSearch > 0f) return;
                _sunSearch = 1f;
                float best = -1f;
                foreach (var l in FindObjectsByType<Light>())
                    if (IsSun(l) && l.intensity > best) { best = l.intensity; sun = l; }
                if (sun == null)
                {
                    var go = new GameObject("Cora Sun");
                    go.transform.SetParent(transform, false);
                    sun = go.AddComponent<Light>();
                    sun.type = LightType.Directional;
                    sun.shadows = LightShadows.Soft;
                    sun.shadowStrength = 1f;
                    sun.shadowBias = 0.05f;
                    sun.shadowNormalBias = 0.4f;
                    _sunCreated = true;
                    Debug.Log("[Cora] У сцені немає увімкненого Directional Light — створено «Cora Sun».");
                }
            }
            RenderSettings.sun = sun;
        }

        private void OnFlash(Vector3 at, float k)
        {
            _flash = Mathf.Max(_flash, k);
            _flashAt = at;
        }

        private static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private void Update()
        {
            var m = WorldEvaluationManager.Instance;
            if (m == null) return;
            var s = settings;
            float dt = Time.deltaTime;

            if (_lightning == null)
            {
                _lightning = GetComponent<WeatherLightning>();
                if (_lightning != null) _lightning.Flash += OnFlash;
            }

            // ---------- Час доби (повзунок, плавно) ----------
            // Година доби по колу (0…24): автоматично — від повзунка (6…18), вручну — годинником, і вночі теж.
            // Згладжування — по колу, тож 23 → 1 год іде через північ, а не через полудень.
            float targetDeg = (TimeManual ? _hourManual : 12f + 6f * m.CurrentState.weather) * 15f;
            if (!_hasTau) { _hourDeg = targetDeg; _hasTau = true; }
            else _hourDeg = Mathf.SmoothDampAngle(_hourDeg, targetDeg, ref _hourVel, Mathf.Max(s.sunSmoothTime, 0.01f), Mathf.Infinity, dt);
            float hour = Hours;
            _tau = Mathf.Clamp((hour - 12f) / 6f, -1f, 1f);                     // уночі — край дня (захід / схід)
            // Справжні висоти сонця й місяця по колу доби (сонце заходить під горизонт, місяць сходить навпроти).
            // Світло сонця згасає довго — від ~16:50 (16° над горизонтом) до ~18:25 (−6°), місяць розгоряється з ~18:20
            // до ~19:45; перемикання світильника — коли обидва ≈ 0. Ніч на небі — від висоти сонця (сутінки до −14°).
            // Перевірено в sim/twilight.py.
            float sunE = s.horizonElevation + (s.noonElevation - s.horizonElevation) * Mathf.Sin(Mathf.PI * (hour - 6f) / 12f);
            float moonE = s.horizonElevation + (s.moonElevation - s.horizonElevation) * Mathf.Sin(Mathf.PI * (hour - 18f) / 12f);
            float sunW = Smooth(-6f, 16f, sunE);
            float moonW = Smooth(4f, 20f, moonE) * (1f - sunW);
            Night01 = 1f - Smooth(-14f, 2f, sunE);
            float night = Night01;
            float t01 = Mathf.Clamp01(_tau * 0.5f + 0.5f);

            var wd = WeatherDirector.Instance;
            float storm = wd != null ? Mathf.Clamp01(wd.VisibleWeather) : 0f;
            float overcast = Smooth(0.2f, 0.9f, storm);
            // Затемнення бурею: дощ / сніг — 0.7×, піщана буря й попіл — 0.6× (від першої версії).
            float wPrecip = Shader.GetGlobalFloat(PrecipId), wSand = Shader.GetGlobalFloat(SandId) + Shader.GetGlobalFloat(AshId);
            float sandShare = wSand / Mathf.Max(wPrecip + wSand, 1e-4f);
            float darkK = Mathf.Clamp01(Mathf.Lerp(s.precipDarkness, s.sandDarkness, sandShare));
            float dark = overcast * darkK;
            Shader.SetGlobalFloat(StormDarkId, darkK);

            // ---------- Сонце / місяць ----------
            // Сонце — по дузі схід → південь → захід; уночі світить місяць навпроти (схід о 18, вгорі опівночі, захід о 6).
            // Перемикання — на середині сутінок, коли обидва ледь світять (стрибка напряму не видно).
            // Компас: сталий азимут поверх (плавно вмикається / вимикається).
            float sunArcAz = s.sunriseAzimuth + (hour - 6f) * 15f;
            bool moon = moonW > sunW;
            float autoAz = moon ? sunArcAz + 180f : sunArcAz;
            _manK = Mathf.SmoothDamp(_manK, SunManual ? 1f : 0f, ref _manKVel, Mathf.Max(s.sunSmoothTime, 0.01f), Mathf.Infinity, dt);
            float az = _manK > 0.999f ? _azManual : Mathf.LerpAngle(autoAz, _azManual, _manK);
            SunAzimuth = Mathf.Repeat(az, 360f);
            float elev = moon ? moonE : sunE;
            float lightElev = Mathf.Max(elev, s.minLightElevation);
            Color sunCol = moon ? s.moonColor : s.sunColor.Evaluate(t01);
            float srcInt = moon ? s.moonIntensity * moonW : s.sunIntensity.Evaluate(t01) * sunW;
            // Диски на небі — за справжніми висотами (заходять за горизонт), повернуті разом зі світлом, якщо компас вручну.
            float rot = Mathf.DeltaAngle(autoAz, az);
            Shader.SetGlobalVector(SkySunId, SkyDir(sunArcAz + rot, sunE, Smooth(-4f, 2f, sunE)));
            Shader.SetGlobalVector(SkyMoonId, SkyDir(sunArcAz + 180f + rot, moonE, Smooth(-2f, 4f, moonE) * Mathf.Lerp(0.3f, 1f, night)));
            Color sd = s.sunColor.Evaluate(t01) * Mathf.Max(s.sunIntensity.Evaluate(t01), 0.6f);
            Shader.SetGlobalVector(SunDiscId, new Vector4(sd.r, sd.g, sd.b, 1f));
            Shader.SetGlobalVector(MoonDiscId, new Vector4(s.moonColor.r * 0.95f, s.moonColor.g * 0.95f, s.moonColor.b * 0.95f, 1f));
            Shader.SetGlobalVector(MoonHaloId, new Vector4(s.moonHalo.r, s.moonHalo.g, s.moonHalo.b, 1f));
            float sunInt = srcInt * (1f - s.stormSunDim * dark);
            Color stormSun = new Color(0.78f, 0.82f, 0.9f);
            sunCol = Color.Lerp(sunCol, stormSun, overcast * 0.7f);
            FindSun();
            if (sun != null)
            {
                sun.transform.rotation = Quaternion.Euler(lightElev, az + 180f, 0f);   // світло летить від джерела
                sun.useColorTemperature = false;
                sun.color = sunCol;
                sun.intensity = sunInt + _flash * 1.5f;
                sun.shadowStrength = Mathf.Lerp(1f, 0.55f, Mathf.Max(overcast, night * 0.5f));
            }

            // ---------- Небо й навколишнє світло ----------
            Color zen = Color.Lerp(s.skyZenith.Evaluate(t01), s.nightZenith, night);
            Color hor = Color.Lerp(s.skyHorizon.Evaluate(t01), s.nightHorizon, night);
            Color gnd = Color.Lerp(s.skyGround.Evaluate(t01), s.nightGround, night);
            Color glow = s.sunGlow.Evaluate(t01);                               // сяйво сонця (ореол місяця — окремо)
            Shader.SetGlobalVector(SkyZenithId, zen);
            Shader.SetGlobalVector(SkyHorizonId, new Vector4(hor.r, hor.g, hor.b, s.horizonBand));
            Shader.SetGlobalVector(SkyGroundId, gnd);
            Shader.SetGlobalVector(SunGlowId, new Vector4(glow.r, glow.g, glow.b, s.sunGlowStrength.Evaluate(t01) * (1f - overcast) * (1f - night)));
            Shader.SetGlobalFloat(OvercastId, overcast);
            Shader.SetGlobalFloat(FlashId, _flash);
            float amb = Mathf.Lerp(s.ambientIntensity.Evaluate(t01), s.nightAmbient, night) * (1f - s.stormAmbientDim * dark) * (1f + _flash * 1.2f);
            Color grey(Color c) { float l = c.grayscale; return Color.Lerp(c, new Color(l, l, l) * 0.9f, overcast * 0.6f); }
            // Навколишнє світло — лише коли змінилось (запис у RenderSettings щокадру перераховує ambient-проб).
            Color aSky = grey(zen) * amb, aEq = grey(hor) * amb, aGnd = grey(gnd) * amb * 0.6f;
            if (RenderSettings.ambientMode != AmbientMode.Trilight) RenderSettings.ambientMode = AmbientMode.Trilight;
            if (Differs(aSky, _ambSky) || Differs(aEq, _ambEq) || Differs(aGnd, _ambGnd))
            {
                _ambSky = aSky; _ambEq = aEq; _ambGnd = aGnd;
                RenderSettings.ambientSkyColor = aSky;
                RenderSettings.ambientEquatorColor = aEq;
                RenderSettings.ambientGroundColor = aGnd;
            }

            // ---------- Постобробка ----------
            float sc = m.Get(ClimateVars.SurfClimate), sh = m.Get(ClimateVars.SurfHumidity);
            if (_bloom != null)
            {
                _bloom.intensity.Override(s.bloomIntensity + _flash * 1.5f);
                _bloom.threshold.Override(s.bloomThreshold);
                _bloom.scatter.Override(s.bloomScatter);
                _color.postExposure.Override(s.stormExposure * dark + s.nightExposure * night + _flash * 0.8f);
                _color.contrast.Override(s.contrast);
                _color.saturation.Override(s.humiditySaturation.Evaluate(Mathf.Clamp01(sh * 0.5f + 0.5f)) + s.stormSaturation * overcast);
                _white.temperature.Override(s.timeTemperature.Evaluate(t01) + s.climateTemperature.Evaluate(Mathf.Clamp01(sc * 0.5f + 0.5f)) + s.stormTemperature * overcast + s.nightTemperature * night);
                _white.tint.Override(0f);
                _vignette.intensity.Override(s.vignette);
                _vignette.smoothness.Override(0.45f);
                _grain.intensity.Override(s.filmGrain);
                _grain.response.Override(0.8f);
                UpdateDof(s);
            }

            // ---------- Тіні: уся діорама в межах дальності, далі — грубіші каскади ----------
            UpdateShadows(s, m.Get(WorldVars.ArenaSize));

            // ---------- Блискавка ----------
            UpdateFlash(dt, m.Get(WorldVars.ArenaSize));
        }

        private Color _ambSky = new Color(-1, -1, -1), _ambEq, _ambGnd;
        private static bool Differs(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) > 0.002f || Mathf.Abs(a.g - b.g) > 0.002f || Mathf.Abs(a.b - b.b) > 0.002f;

        private void UpdateShadows(AtmosphereSettings s, float arena)
        {
            if (!s.adaptiveShadows) { RestoreShadows(); return; }
            var cam = Camera.main;
            if (cam == null) return;
            if (_urp == null) _urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (_urp == null) return;
            if (!_shadowSaved)
            {
                _savedDistance = _urp.shadowDistance;
                _savedCascades = _urp.shadowCascadeCount;
                _savedSplit4 = _urp.cascade4Split;
                _savedBorder = _urp.cascadeBorder;
                _shadowSaved = true;
            }
            // Найдальша точка арени від камери: відстань до центру + півдіагональ (з висотою) + запас.
            float a = Mathf.Max(arena, 4f);
            float need = cam.transform.position.magnitude + a * (0.75f + s.shadowMargin);
            need = Mathf.Clamp(need, 10f, cam.farClipPlane);
            if (Mathf.Abs(_urp.shadowDistance - need) > need * 0.04f) _urp.shadowDistance = need;   // без смикання щокадру
            if (_urp.shadowCascadeCount != 4) _urp.shadowCascadeCount = 4;
            Vector3 sp = new Vector3(Mathf.Clamp01(s.cascadeSplits.x), Mathf.Clamp01(s.cascadeSplits.y), Mathf.Clamp01(s.cascadeSplits.z));
            if (_urp.cascade4Split != sp) _urp.cascade4Split = sp;
            if (!Mathf.Approximately(_urp.cascadeBorder, s.cascadeBorder)) _urp.cascadeBorder = s.cascadeBorder;
        }

        private void RestoreShadows()
        {
            if (!_shadowSaved || _urp == null) return;
            _urp.shadowDistance = _savedDistance;
            _urp.shadowCascadeCount = _savedCascades;
            _urp.cascade4Split = _savedSplit4;
            _urp.cascadeBorder = _savedBorder;
            _shadowSaved = false;
        }

        private void UpdateDof(AtmosphereSettings s)
        {
            var cam = Camera.main;
            _dof.active = s.depthOfField && cam != null;
            if (cam == null) return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data != null && !data.renderPostProcessing) data.renderPostProcessing = true;
            if (_orbit == null) _orbit = cam.GetComponent<OrbitCameraController>();
            Vector3 focus = _orbit != null ? _orbit.FocusPoint : Vector3.zero;
            float d = Mathf.Max(Vector3.Distance(cam.transform.position, focus), 0.5f);
            _dof.focusDistance.Override(d);
            _dof.focalLength.Override(Mathf.Clamp(s.focalPerMeter * d, 1f, 300f));
            _dof.aperture.Override(s.aperture);
        }

        private void UpdateFlash(float dt, float arena)
        {
            if (_flash > 0.001f)
            {
                if (_flashLight == null)
                {
                    var go = new GameObject("Cora Lightning Light");
                    go.transform.SetParent(transform, false);
                    _flashLight = go.AddComponent<Light>();
                    _flashLight.type = LightType.Point;
                    _flashLight.shadows = LightShadows.None;
                }
                _flashLight.enabled = true;
                _flashLight.color = settings.flashColor;
                _flashLight.range = Mathf.Max(arena, 4f) * 0.6f;
                _flashLight.intensity = settings.flashLightIntensity * _flash;
                _flashLight.transform.position = _flashAt + Vector3.up * Mathf.Max(arena, 4f) * 0.12f;
                _flash = Mathf.Max(0f, _flash - dt / 0.25f);
            }
            else if (_flashLight != null && _flashLight.enabled) _flashLight.enabled = false;
        }
    }
}

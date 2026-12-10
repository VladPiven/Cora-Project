using System.Collections.Generic;
using Cora.Props;
using Cora.World;
using UnityEngine;

namespace Cora.Weather
{
    /// <summary>
    /// Почергове ввімкнення світла (Пакет 3, Етап 2).
    /// Попит на світло D — від часу доби (Weather: ранок / вечір — так, полудень — ні) і видимої бурі.
    /// Кожен об'єкт зі світлом має поріг на D (від пріоритету й хешу позиції): Завжди (вогнище, маяк, шахта, ліфт,
    /// кристали) / Рано (каплиця, храм, вежі, ліхтарі) / Звичайно (житло) / Пізно (млин). Вмикається третинами
    /// у вікні 0.06 (малі) … 0.12 (великі) по D, кожна третина — ~0.3 с; після різкої зміни — каскадом (затримка за хешем).
    /// Хати: вранці світиться ~65 %, увечері / в бурю ~90 %.
    /// Справжні точкові світильники (пул, без тіней) — лише там, де емісії мало: вогнища, шахти, кристали, ліхтарі
    /// й паперові ліхтарики, найближчі до фокуса камери. Вікна — емісією, як і було.
    /// </summary>
    [DefaultExecutionOrder(-140)]
    [DisallowMultipleComponent]
    public class LightScheduler : MonoBehaviour
    {
        [Tooltip("Найбільше справжніх точкових світильників одночасно (Forward+, без тіней).")]
        [SerializeField, Range(0, 32)] private int maxLights = 16;
        [Tooltip("Час одного кроку (третини) ввімкнення / вимкнення, с.")]
        [SerializeField, Range(0.05f, 1f)] private float stepTime = 0.3f;

        private enum Prio { Always, Early, Normal, Late }
        private enum Kind { None, Fire, Mine, Crystal, Lamp, Lantern }

        private sealed class Src
        {
            public GameObject go;
            public string id;
            public Renderer[] rends;
            public Prio prio;
            public Kind kind;
            public bool house, alive;
            public float theta, window, hash, delay;
            public float cur, target, written = -1f, waitUntil;
            public float height;
            public Light light;
            public float lightK;
        }

        private readonly List<Src> _srcs = new List<Src>();
        private readonly Dictionary<GameObject, Src> _byGo = new Dictionary<GameObject, Src>();
        private readonly List<BuildingSpawner.LiveInfo> _live = new List<BuildingSpawner.LiveInfo>();
        private readonly List<Light> _pool = new List<Light>();
        private readonly List<Src> _ranked = new List<Src>();
        private PropsDirector _props;
        private MaterialPropertyBlock _mpb;
        private float _nextPick, _nextRefresh;
        private float _demand;

        private static readonly int NightFactorId = Shader.PropertyToID("_Cora_NightFactor");
        private static readonly int DarkId = Shader.PropertyToID("_Wx_Dark");

        public float Demand => _demand;

        private void Start()
        {
            _props = FindAnyObjectByType<PropsDirector>();
            if (_props != null) _props.PlanApplied += OnPlanApplied;
            PropsDirector.NightFactorExternal = true;
            Rebuild(true);
        }

        private void OnDestroy()
        {
            if (_props != null) _props.PlanApplied -= OnPlanApplied;
            PropsDirector.NightFactorExternal = false;
            foreach (var l in _pool) if (l != null) Destroy(l.gameObject);
        }

        private static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private static bool Classify(string id, out Prio prio, out Kind kind, out bool house)
        {
            prio = Prio.Normal; kind = Kind.None; house = false;
            if (id == null) return false;
            if (id == "prop_campfire") { prio = Prio.Always; kind = Kind.Fire; return true; }
            if (id == "cave_crystals") { prio = Prio.Always; kind = Kind.Crystal; return true; }
            if (id.StartsWith("mine_entrance")) { prio = Prio.Always; kind = Kind.Mine; return true; }
            if (id.StartsWith("island_lift") || id == "lm_lighthouse") { prio = Prio.Always; return true; }
            if (id == "prop_lamp") { prio = Prio.Early; kind = Kind.Lamp; return true; }
            if (id == "prop_paper_lanterns") { prio = Prio.Early; kind = Kind.Lantern; return true; }
            if (id.StartsWith("lm_chapel") || id.StartsWith("lm_belfry") || id.StartsWith("lm_tropic_temple") || id.StartsWith("gr_temple")
                || id.StartsWith("lm_watchtower") || id.StartsWith("lm_desert_tower")) { prio = Prio.Early; return true; }
            if (id.StartsWith("lm_watermill")) { prio = Prio.Late; return true; }
            if (id.StartsWith("bld_") && id.Contains("_house") && !id.Contains("_ruin")) { prio = Prio.Normal; house = true; return true; }
            return false;
        }

        private void OnPlanApplied() => Rebuild(true);

        /// <summary>Точка в залі печери (під склепінням, у сфері печери) — як inCave у шейдерах.</summary>
        private static bool InCave(Vector3 p)
        {
            var dm = Cora.Meshing.DioramaMeshReactor.Instance;
            if (dm == null || !dm.HasMesh) return false;
            ref readonly var sh = ref dm.CurrentShape;
            if (sh.hallStrength < 0.05f || sh.caveBoundRadius < 0.1f) return false;
            Vector3 c = new Vector3(sh.caveBoundCenter.x, sh.caveBoundCenter.y, sh.caveBoundCenter.z);
            return (p - c).sqrMagnitude < sh.caveBoundRadius * sh.caveBoundRadius && p.y < sh.hallCenter.y + sh.hallRadii.y;
        }

        /// <param name="force">План щойно застосовано: спавнер переписав _LightsOn — записати всім наново.</param>
        private void Rebuild(bool force)
        {
            if (_props == null) return;
            _props.CollectLive(_live);
            var catalog = _props.Catalog;
            var keep = new HashSet<GameObject>();
            foreach (var li in _live)
            {
                if (!Classify(li.id, out var prio, out var kind, out bool house)) continue;
                keep.Add(li.go);
                if (!_byGo.TryGetValue(li.go, out var s))
                {
                    s = new Src { go = li.go, id = li.id };
                    _byGo[li.go] = s;
                    _srcs.Add(s);
                }
                if (s.id != li.id || s.rends == null)
                {
                    s.id = li.id;
                    s.rends = li.go.GetComponentsInChildren<Renderer>(true);
                }
                Vector3 p = li.go.transform.position;
                if (InCave(p) && prio != Prio.Late) prio = Prio.Always;   // печерне село: світло горить і вдень
                s.prio = prio; s.kind = kind; s.house = house; s.alive = li.alive;
                s.hash = BuildingSpawner.WindowHash(p);
                float h2 = Mathf.Repeat(s.hash * 7.31f + 0.37f, 1f);
                bool small = kind == Kind.Lamp || kind == Kind.Lantern;
                s.window = small ? 0.06f : 0.12f;
                s.theta = prio == Prio.Early ? 0.1f + 0.2f * h2 : prio == Prio.Normal ? 0.3f + 0.4f * h2 : prio == Prio.Late ? 0.6f + 0.25f * h2 : -1f;
                s.delay = 0.35f * Mathf.Repeat(s.hash * 3.7f, 1f);
                var e = catalog != null ? catalog.Get(li.id) : null;
                s.height = (e != null ? e.Height : 1f) * li.go.transform.lossyScale.y;
                if (force) s.written = -1f;
            }
            for (int i = _srcs.Count - 1; i >= 0; i--)
            {
                var s = _srcs[i];
                if (s.go != null && keep.Contains(s.go)) continue;
                if (s.light != null) s.light.enabled = false;
                _byGo.Remove(s.go);
                _srcs.RemoveAt(i);
            }
        }

        private void Write(Src s)
        {
            if (Mathf.Abs(s.cur - s.written) < 0.01f) return;
            s.written = s.cur;
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            foreach (var r in s.rends)
            {
                if (r == null || r is LineRenderer || r.GetComponentInParent<LighthouseBeacon>() != null) continue;
                r.GetPropertyBlock(_mpb);
                _mpb.SetFloat(PropMaterialProps.LightsOnId, s.cur);
                r.SetPropertyBlock(_mpb);
            }
        }

        private void Update()
        {
            var m = WorldEvaluationManager.Instance;
            if (m == null) return;
            float dt = Time.deltaTime, now = Time.time;
            var atm = AtmosphereDirector.Instance;
            float tau = atm != null ? atm.TimeOfDay : m.CurrentState.weather;
            var wd = WeatherDirector.Instance;
            float storm = wd != null ? Mathf.Clamp01(wd.VisibleWeather) : 0f;

            _demand = Mathf.Clamp01(Smooth(0.25f, 0.85f, Mathf.Abs(tau)) + 0.7f * Smooth(0.4f, 1f, storm));
            Shader.SetGlobalFloat(NightFactorId, Mathf.Lerp(0.45f, 1f, _demand));
            Shader.SetGlobalFloat(DarkId, _demand);
            float houseShare = Mathf.Lerp(0.65f, 0.9f, Smooth(-0.2f, 0.2f, tau + storm));

            if (now >= _nextRefresh) { _nextRefresh = now + 2f; Rebuild(false); }   // підстраховка: об'єкти могли зникнути / з'явитись

            float rate = (1f / 3f) / Mathf.Max(stepTime, 0.01f);
            foreach (var s in _srcs)
            {
                if (s.go == null) continue;
                float target;
                if (!s.alive) target = 0f;
                else if (s.prio == Prio.Always) target = 1f;
                else
                {
                    target = Mathf.Floor(3f * Mathf.Clamp01((_demand - s.theta) / s.window) + 1e-4f) / 3f;
                    if (s.house && s.hash >= houseShare) target = 0f;
                }
                if (!Mathf.Approximately(target, s.target)) { s.target = target; s.waitUntil = now + s.delay; }   // каскад
                if (now >= s.waitUntil) s.cur = Mathf.MoveTowards(s.cur, s.target, rate * dt);
                Write(s);
            }

            UpdateLights(dt, now, m.Get(WorldVars.ArenaSize));
        }

        // ---------- Справжні точкові світильники ----------
        private static float Weight(Kind k) => k == Kind.Fire ? 1f : k == Kind.Mine ? 0.8f : k == Kind.Crystal ? 0.75f : k == Kind.Lamp ? 0.45f : k == Kind.Lantern ? 0.4f : 0f;

        private void UpdateLights(float dt, float now, float arena)
        {
            if (now >= _nextPick)
            {
                _nextPick = now + 0.25f;
                var cam = Camera.main;
                var orbit = cam != null ? cam.GetComponent<Cora.CameraControl.OrbitCameraController>() : null;
                Vector3 focus = orbit != null ? orbit.FocusPoint : Vector3.zero;
                float reach = Mathf.Max(arena, 4f) * 0.5f;
                _ranked.Clear();
                foreach (var s in _srcs)
                {
                    if (s.go == null || s.kind == Kind.None || s.cur < 0.05f) { s.lightK = 0f; continue; }
                    float d = Vector3.Distance(focus, s.go.transform.position);
                    s.lightK = Weight(s.kind) * s.cur / (1f + d / reach);
                    _ranked.Add(s);
                }
                _ranked.Sort((a, b) => b.lightK.CompareTo(a.lightK));
                var chosen = new HashSet<Src>();
                for (int i = 0; i < _ranked.Count && i < maxLights; i++) chosen.Add(_ranked[i]);
                // Хто випав — віддає світильник (гасне плавно нижче); новим — вільні світильники з пулу.
                foreach (var s in _srcs)
                    if (s.light != null && !chosen.Contains(s)) { s.light.enabled = false; s.light = null; }
                foreach (var s in chosen)
                {
                    if (s.light != null) continue;
                    s.light = TakeLight();
                    if (s.light != null) s.light.intensity = 0f;
                }
            }

            float k = Mathf.Sqrt(Mathf.Max(arena, 4f) / 40f);
            foreach (var s in _srcs)
            {
                if (s.light == null || s.go == null) continue;
                var l = s.light;
                l.enabled = true;
                float up, range, inten; Color col;
                switch (s.kind)
                {
                    case Kind.Fire:
                        up = 0.35f; range = 5f; col = new Color(1f, 0.6f, 0.28f);
                        inten = 6f * Mathf.Lerp(0.5f, 1f, _demand) * (0.85f + 0.15f * Mathf.PerlinNoise(now * 7f, s.hash * 50f) + 0.05f * Mathf.Sin(now * 23f + s.hash * 9f));
                        break;
                    case Kind.Mine: up = 0.5f; range = 4.5f; col = new Color(1f, 0.72f, 0.42f); inten = 4.5f; break;
                    case Kind.Crystal: up = 0.5f; range = 4f; col = new Color(0.5f, 0.75f, 1f); inten = 3.5f * Mathf.Lerp(0.6f, 1f, _demand); break;
                    case Kind.Lamp: up = 0.92f; range = 3.5f; col = new Color(1f, 0.8f, 0.5f); inten = 3.5f; break;
                    default: up = 0.85f; range = 3f; col = new Color(1f, 0.55f, 0.3f); inten = 2.5f; break;
                }
                l.transform.position = s.go.transform.position + Vector3.up * (s.height * up);
                l.range = Mathf.Clamp(range * k, 2f, 14f);
                l.color = col;
                float want = inten * s.cur * k * k;                              // більша арена — далі світить, той самий вигляд
                l.intensity = Mathf.MoveTowards(l.intensity, want, dt * Mathf.Max(want, 1f) / 0.3f);
            }
        }

        private Light TakeLight()
        {
            foreach (var l in _pool)
            {
                bool used = false;
                foreach (var s in _srcs) if (s.light == l) { used = true; break; }
                if (!used) return l;
            }
            if (_pool.Count >= maxLights) return null;
            var go = new GameObject("Cora Point Light " + _pool.Count);
            go.transform.SetParent(transform, false);
            var nl = go.AddComponent<Light>();
            nl.type = LightType.Point;
            nl.shadows = LightShadows.None;
            nl.renderMode = LightRenderMode.ForcePixel;
            _pool.Add(nl);
            return nl;
        }
    }
}

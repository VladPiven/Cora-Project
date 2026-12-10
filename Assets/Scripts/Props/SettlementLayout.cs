using System.Collections.Generic;
using Cora.Meshing;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>Що ставиться: впливає на перевірки (майдани й дороги — лише для хат).</summary>
    internal enum PlaceKind { Prop, House, Key, Ruin, Stilt }

    /// <summary>
    /// Розміщення поселень (кроки 1–3 аналізу):
    /// 1) місцевість і місткість — скільки хат вміщує арена, одне чи кілька сіл (і по різні боки каньйону/хребта);
    /// 2) ядро: майдан, герой (церква/дзвіниця/храм) на вищому боці майдану, маяк, решта ключових об'єктів за правилами місця;
    /// 3) мережа доріг: виходи за край, магістралі між селами, провулки до ключових об'єктів; міст — лише коли обхід
    ///    задовгий для такого села; хати — рядами вздовж доріг від майдану назовні, бракує фасаду — нова вулиця.
    /// </summary>
    public sealed partial class SettlementPlanner
    {
        private sealed class Village
        {
            public Vector2 site, plaza;
            public float rv, plazaR;
            public int houses, placed, want;
            public bool main;
            /// <summary>Другий квартал того самого села (з'єднаний вулицею, а не магістраллю).</summary>
            public bool quarter;
            public readonly List<RoadLine> branches = new List<RoadLine>();
            // ---- ріст стадіями
            /// <summary>Хат на повний розмір (Pop 1) — для рішень каркаса (ключові об'єкти, поля).</summary>
            public int hmax;
            /// <summary>Хат на кінці поточної стадії (сталий у межах стадії: від нього — робочий радіус, провулки).</summary>
            public int top;
            /// <summary>Радіус села повного розміру (місце, відстані між селами).</summary>
            public float rvMax;
            /// <summary>Частка загальної кількості хат і стадія, з якої село з'являється.</summary>
            public float w = 1f;
            public int act;
            public bool active;
            public readonly HashSet<string> keys = new HashSet<string>();
            public int spokes;
            public float spokeA0;
            /// <summary>Для полів: хат на початку поточної стадії і межа забудови (0 — рахувати за фактом).</summary>
            public int fieldHouses;
            public float fieldExt;
        }

        /// <summary>Два великі поселення по обидва боки (для збільшеного кам'яного мосту через глибокий каньйон).</summary>
        private bool BigPair(Village x, Village y) => Abs >= 0.7f && x.hmax >= 8 && y.hmax >= 8;

        private struct KeyDef
        {
            public string id; public float amin; public string rule; public string scope;
            public KeyDef(string id, float amin, string rule, string scope) { this.id = id; this.amin = amin; this.rule = rule; this.scope = scope; }
        }

        private static readonly HashSet<string> Tall = new HashSet<string>
            { "lm_windmill", "lm_watchtower", "lm_belfry", "lm_desert_tower", "lm_lighthouse", "lm_tropic_temple" };

        private static KeyDef[] KeysFor(SettlementStyle s)
        {
            switch (s)
            {
                case SettlementStyle.North: return new[] { new KeyDef("lm_belfry", 0.45f, "hero", "each"), new KeyDef("lm_watermill", 0.6f, "river", "global"), new KeyDef("lm_watchtower", 0.75f, "overlook", "global") };
                case SettlementStyle.Alpine: return new[] { new KeyDef("lm_belfry", 0.45f, "hero", "each"), new KeyDef("lm_watermill", 0.6f, "river", "global"), new KeyDef("lm_watchtower", 0.8f, "overlook", "global") };
                case SettlementStyle.Desert: return new[] { new KeyDef("prop_well", 0.3f, "hero", "each"), new KeyDef("lm_market", 0.6f, "plaza2", "main"), new KeyDef("lm_desert_tower", 0.75f, "edge", "global") };
                case SettlementStyle.Tropic: return new[] { new KeyDef("lm_tropic_temple", 0.5f, "hero", "each") };
                case SettlementStyle.Arctic: return new KeyDef[0];
                default:
                    return new[]
                    {
                        new KeyDef("lm_chapel", 0.45f, "hero", "each"), new KeyDef("prop_well", 0.3f, "plaza", "each"), new KeyDef("lm_windmill", 0.7f, "hill", "each"),
                        new KeyDef("lm_watermill", 0.6f, "river", "global"), new KeyDef("lm_watchtower", 0.8f, "overlook", "global"), new KeyDef("lm_market", 0.9f, "plaza2", "main"),
                    };
            }
        }

        internal SiteMap _map;
        internal RoadNetwork _roads;
        private StyleDef _st;
        private List<Village> _villages = new List<Village>();
        private List<Vector3> _reserved = new List<Vector3>();        // майдани: xz + радіус
        private List<Vector2> _tall = new List<Vector2>();
        private readonly List<Vector2> _tallSpacingOnly = new List<Vector2>();   // маяк
        private readonly List<Vector2> _keyPts = new List<Vector2>();            // центри ключових об'єктів
        private readonly List<Vector2> _lighthouses = new List<Vector2>();
        /// <summary>Маяк — окрема унікальна споруда: інші ключові об'єкти не ближче 0.1 арени від нього.</summary>
        private float LighthouseClear => 0.1f * _in.arena;
        private HashSet<string> _placedGlobal = new HashSet<string>();
        private List<Vector3> _buildings = new List<Vector3>();       // для вирубки: xz + радіус
        // Ділянки за хатами (грядки, сад, огорожі, поле) — після всіх хат, щоб не забирали землю під забудову.
        private readonly List<(Vector2 pos, Vector2 front, string id, int index)> _plotRequests = new List<(Vector2, Vector2, string, int)>();
        private readonly List<Vector2> _tmpPts = new List<Vector2>();
        private List<int> _bigComps = new List<int>();
        private List<Vector3> _exclude = new List<Vector3>();         // зайняті комплекси (великі руїни): центр + радіус

        // ================================================================== головний план
        /// <summary>
        /// Поселення росте стадіями (хутір → село → велике село → містечко). Каркас від Pop не залежить: місце
        /// головного села (ще й однакове для всіх стилів), майдан на повний розмір, які села/квартал/ключові об'єкти
        /// з'являються на якій стадії. Кожна стадія планується поверх попередньої зі своїм генератором; у межах стадії
        /// від Pop залежить лише кількість хат (префікс). Руїни — той самий план, що й живе село на |Pop|: частина хат
        /// за хешем місця — руїни (FinishSurface). sim/planner_growth.py: на кроці Pop +0.05 на місці 98–100 % хат
        /// (було 33–79 %), центр не зсувається; живе село і руїни — однакова розкладка.
        /// </summary>
        private void PlanSettlement()
        {
            SettlementPlan plan = _plan;
            float p = _in.population;
            if (Mathf.Abs(p) < 0.03f) return;

            plan.style = PickStyle(_in);
            plan.ruins = p < 0f;
            CollectWater();
            float a = Mathf.Abs(p);
            _st = Style(plan.style);
            _stage = StageOf(a);
            _sizeF = Mathf.Clamp(_in.arena / 100f, 0.33f, 2.4f);
            _capHouses = 1 << 20;
            // Закрита печера: поверхні немає — лише печерне село (зі стежками до ходів на краях).
            if (_in.caveClosed > 0.5f)
            {
                FillStageTargets(a);
                PlanCave(WantAt);
                if (_caveNet != null) { plan.active = true; plan.center = _caveNet.plaza; Extent = 6f * _k; }
                _absOverride = -1f;
                return;
            }

            _map = _map ?? new SiteMap();
            _map.Build(this, plan.style == SettlementStyle.Alpine);
            _roads = new RoadNetwork(this, _map);
            _roads.buildBridge = cr => BridgeBuilder.Build(this, cr, PlanRng.Stream(_in.seed, "bridge" + _roads.bridges.Count));
            _roads.bridgeKind = cr => BridgeBuilder.Kind(this, cr, out _, out _);
            _roads.buildCaveBridge = cr => BridgeBuilder.BuildCaveRope(this, cr, PlanRng.Stream(_in.seed, "cave_bridge_build"));
            // Міст через отвір печери — лише на частині сідів (~20 %), і то за підхожих умов (див. RoadNetwork.TryCaveBridge).
            _roads.caveBridgeOk = PlanRng.Stream(_in.seed, "cave_bridge").NextDouble() < 0.2;

            // ---- 1. місткість (на повний розмір: ключові об'єкти теж)
            float landArea = LandArea();
            _capHouses = Mathf.Max(1, Mathf.FloorToInt(Mathf.Max(0f, landArea * 0.5f - 260f) / _st.plot));
            FillStageTargets(a);

            // Стоянка — там, де згодом стане хутір.
            if (!plan.ruins && a < 0.2f)
            {
                if (!MainSite(out Vector2 c0)) { _absOverride = -1f; return; }
                plan.center = c0; plan.active = true; _groundActive = true;
                Camp(c0, a);
                Extent = 5f * _k + 1f;
                _absOverride = -1f;
                return;
            }

            // Земля видима (не пішла в хмари й не розчинилась) — села на ній; інакше поселення лише на островах.
            bool groundOk = _in.groundSink < 0.4f;
            if (groundOk && plan.style == SettlementStyle.Arctic)
            {
                if (MainSite(out Vector2 c0))
                {
                    _absOverride = StageA[_stage];
                    plan.center = c0; plan.active = true;
                    Extent = Arctic(c0, TargetAt(a), _st);
                }
            }
            else if (groundOk) using (CoraTiming.Measure("Plan.GroundVillages")) PlanGroundVillages(a);

            // Острови (мости — до сіл: супутник із мостом може мати хутір), потім печера — окремо від поверхні.
            bool groundVillage = plan.active;
            _groundActive = groundVillage;
            using (CoraTiming.Measure("Plan.Islands+Bridges"))
            {
                ChooseIslandBridges();
                PlanIslands(groundVillage);
                BuildIslandBridges();
            }
            using (CoraTiming.Measure("Plan.CaveVillage")) PlanCave(groundVillage ? (System.Func<float, int>)TargetAt : WantAt);
            _absOverride = -1f;
            ClearAroundBuildings(a);
        }

        /// <summary>Хат без обмеження місткістю землі (острови й печера, коли землі вже немає).</summary>
        private int WantAt(float a) => Mathf.Max(1, Mathf.RoundToInt(HouseCount(a) * _sizeF));

        private void FillStageTargets(float a)
        {
            for (int k = 0; k < 4; k++) _stageT[k] = k < _stage ? TargetAt(StageTop(k)) : TargetAt(a);
            _tmax = TargetAt(1f);
        }

        private float LandArea()
        {
            float landArea = 0f;
            for (int i = 0; i < _map.land.Length; i++) if (_map.land[i]) landArea += 1f;
            return landArea * _map.cell * _map.cell;
        }

        private float RvFor(int houses) => Mathf.Sqrt(Mathf.Max(houses, 3) * _st.plot / Mathf.PI) * 0.9f + 6f;

        /// <summary>
        /// Місце головного села (і стоянки, і стійбища): за радіусом села повного розміру з однаковою для всіх стилів
        /// площею ділянки — тож при зміні Pop і клімату центр поселення лишається на місці.
        /// </summary>
        private bool MainSite(out Vector2 site)
        {
            float save = _absOverride;
            _absOverride = 1f;
            const float plotRef = 110f;
            int capRef = Mathf.Max(1, Mathf.FloorToInt(Mathf.Max(0f, LandArea() * 0.5f - 260f) / plotRef));
            int refT = Mathf.Clamp(Mathf.RoundToInt(HouseCount(1f) * _sizeF), 1, Mathf.Min(capRef, 30));
            float rvs = Mathf.Sqrt(Mathf.Max(refT, 3) * plotRef / Mathf.PI) * 0.9f + 6f;
            bool ok = FindSite(rvs, PlanRng.Stream(_in.seed, "villages"), false, out site);
            _absOverride = save;
            return ok;
        }

        /// <summary>Села на землі: каркас, далі стадії росту — ядра, ключові об'єкти, дороги, хати; поля — у кінці.</summary>
        private void PlanGroundVillages(float a)
        {
            SettlementPlan plan = _plan;
            float p = _in.population;
            int S = _stage;
            int rec0 = _grow.Count;

            // ---- каркас (від Pop не залежить)
            _absOverride = 1f;
            _bigComps = BigComponents();
            int NvFor(int t)
            {
                int nv = 1;
                if (_in.arena >= 90f && t > _st.maxv) nv = Mathf.Min(3, Mathf.CeilToInt(t / (float)_st.maxv));
                if (_bigComps.Count >= 2 && t >= 6 && _in.arena >= 50f) nv = Mathf.Max(nv, 2);
                return nv;
            }
            int nvMax = NvFor(_tmax);
            float[] split = nvMax == 1 ? new[] { 1f } : nvMax == 2 ? new[] { 0.6f, 0.4f } : new[] { 0.45f, 0.3f, 0.25f };
            var rngV = PlanRng.Stream(_in.seed, "villages_more");
            for (int vi = 0; vi < nvMax; vi++)
            {
                int hv = Mathf.RoundToInt(_tmax * split[vi]);
                float rv = RvFor(hv);
                Vector2 site;
                if (vi == 0) { if (!MainSite(out site)) { Note("village 0: no site"); return; } }
                else if (!FindSite(rv, rngV, false, out site)) { Note($"village {vi}: no site"); continue; }
                int act = 9;
                for (int k = 0; k < 4; k++) if (NvFor(TargetAt(StageTop(k))) > vi) { act = k; break; }
                _villages.Add(new Village { site = site, hmax = hv, rv = rv, rvMax = rv, main = vi == 0, w = split[vi], act = act });
            }
            if (_villages.Count == 0) return;
            plan.active = true;
            // Два квартали: лише велике село (≥ 10 хат на повний розмір); другий з'являється на стадії 1 (за сідом) або 2.
            Village v0 = _villages[0];
            if (_villages.Count == 1 && v0.hmax >= 10)
            {
                bool early = PlanRng.Stream(_in.seed, "quarter_early").NextDouble() < 0.5;
                v0.houses = v0.hmax;
                SecondQuarter();
                if (_villages.Count == 2)
                {
                    var q = _villages[1];
                    q.hmax = q.houses; q.houses = 0; q.rvMax = q.rv; q.w = 0.4f; q.act = early ? 1 : 2;
                    v0.hmax = v0.houses; v0.rvMax = v0.rv; v0.w = 0.6f;
                }
                v0.houses = 0;
            }

            // ---- стадії росту
            int exitsDone = 0;
            Village main = _villages[0];
            for (int k = 0; k <= S; k++)
            {
                _absOverride = StageA[k];
                foreach (var v in _villages)
                {
                    if (v.act > k || v.active) continue;
                    Core(v);
                    if (v != main) _roads.Connect(main.plaza, v.plaza, v.quarter ? RoadClass.Lane : RoadClass.Trunk, true, BigPair(main, v));
                }
                int kd0 = _keyDoors.Count;
                // Маяк — першим на своїй стадії: мис біля моря не займе жоден інший ключовий об'єкт.
                if (k == 1 && _hasSea && plan.style != SettlementStyle.Arctic) PlaceLighthouse();
                Keys(true, k);
                Keys(false, k);
                var ex = Exits(main.plaza, StageExits[k]);
                for (int i = exitsDone; i < ex.Count; i++) _roads.Connect(main.plaza, ex[i], RoadClass.Trunk);
                exitsDone = Mathf.Max(exitsDone, ex.Count);
                // Море поруч — дорога до берега й місце під пірс (до хат: вони стануть і вздовж цієї дороги).
                if (k == 0) PlanHarbor(main.plaza, main.rvMax, StageA[0]);
                for (int i = kd0; i < _keyDoors.Count; i++) _roads.Connect(Nearest(_keyDoors[i]).plaza, _keyDoors[i], RoadClass.Lane);

                float sw = 0f;
                foreach (var v in _villages) if (v.active) sw += v.w;
                int topK = TargetAt(StageTop(k));
                foreach (var v in _villages)
                {
                    if (!v.active) continue;
                    v.top = Mathf.RoundToInt(topK * v.w / sw);
                    v.houses = Mathf.Max(v.placed, Mathf.RoundToInt(_stageT[k] * v.w / sw));
                    v.rv = RvFor(v.top);                         // робочий радіус — сталий у межах стадії
                    Houses(v, k);
                }
            }

            // Не влізло — ще квартал на іншій придатній землі (інший берег, інший бік хребта).
            for (int extra = 0; extra < 2; extra++)
            {
                int want = 0, got = 0;
                foreach (var v in _villages) if (v.active) { want += v.want; got += v.placed; }
                int deficit = want - got;
                if (deficit < 3 || _villages.Count >= 3 || _in.arena < 50f) break;
                foreach (var v in _villages) v.houses = v.placed;
                var rng2 = PlanRng.Stream(_in.seed, "overflow" + extra);
                float rv = RvFor(deficit);
                if (!FindSite(rv, rng2, true, out Vector2 site)) break;
                var nvg = new Village { site = site, houses = deficit, hmax = deficit, top = deficit, rv = rv, rvMax = rv, main = false, w = 0f, act = S };
                _villages.Add(nvg);
                Core(nvg);
                if (deficit >= 6)
                    foreach (var kd in KeysFor(plan.style))
                    {
                        if (kd.rule != "hero" || KeyStage(kd.amin) > S) continue;
                        int before = _keyDoors.Count;
                        if (PlaceKeyRec(nvg, kd) && _keyDoors.Count > before)
                            _roads.Connect(nvg.plaza, _keyDoors[_keyDoors.Count - 1], RoadClass.Lane);
                    }
                _roads.Connect(main.plaza, nvg.plaza, RoadClass.Trunk, true, BigPair(main, nvg));
                Houses(nvg, S);
            }

            _villages.RemoveAll(v => !v.active);                    // ще не з'явились на цій стадії (деталі читають список сіл)
            FinishSurface(rec0);
            plan.center = main.plaza;
            float ext = 6f * _k;
            foreach (var b in _buildings)
                if ((new Vector2(b.x, b.y) - main.plaza).magnitude < main.rvMax * 2.5f)
                    ext = Mathf.Max(ext, (new Vector2(b.x, b.y) - main.plaza).magnitude);
            Extent = ext;
            foreach (var v in _villages) if (v.active) plan.villages.Add(new Vector3(v.plaza.x, v.plaza.y, v.rv));

            int total = 0;
            foreach (var v in _villages) total += v.placed;
            Note($"villages {plan.villages.Count}, stage {S}, houses {total}/{_stageT[S]} (cap {_capHouses}), bridges {_roads.bridges.Count}");

            // Поля — після всіх хат; межа й кількість — від розміру села на початку стадії (у межах стадії поля стоять).
            if (S >= 2)
            {
                var pf = Profile();
                int topS = TargetAt(StageA[S]);
                float sw = 0f;
                foreach (var v in _villages) if (v.active) sw += v.w;
                foreach (var v in _villages)
                {
                    if (!v.active || v.w <= 0f) { v.fieldHouses = -1; continue; }
                    v.fieldHouses = Mathf.RoundToInt(topS * v.w / sw);
                    v.fieldExt = RvFor(v.fieldHouses) * Mathf.Min(pf.reach, 1.4f);
                }
                PlanFields();
            }
            // Великі руїни — окремим комплексом поруч (розкладка села та сама, що й у живого).
            if (plan.ruins && p < -0.7f)
            {
                var rg = PlanRng.Stream(_in.seed, "great_ruins_site");
                Vector2 gs = FindSite(14f * _k + 4f, rg, false, out Vector2 g) ? g : main.site;
                GreatRuins(new Village { site = gs, rv = 14f * _k + 4f, main = false });
            }
        }

        // ================================================================== ріст: записи, вибір моделі, завершення
        private void Record(byte kind, string early, int up, Vector2 pos, Vector2 front, int plot)
            => RecordAt(_plan.objects.Count - 1, kind, early, up, pos, front, plot);

        private void RecordAt(int obj, byte kind, string early, int up, Vector2 pos, Vector2 front, int plot)
        {
            if (obj < 0) return;
            _grow.Add(new GrowRec { obj = obj, kind = kind, early = early, up = up, pos = pos, front = front, plot = plot });
        }

        /// <summary>Ключовий об'єкт із записом (у руїнах на глибших стадіях він стає руїною на тому самому місці).</summary>
        private bool PlaceKeyRec(Village v, KeyDef kd)
        {
            int o0 = _plan.objects.Count;
            if (!PlaceKey(v, kd)) return false;
            if (_plan.objects.Count > o0)
            {
                var o = _plan.objects[o0];
                RecordAt(o0, GrowKey, null, 0, new Vector2(o.position.x, o.position.z), Dir(o.yaw), 0);
            }
            return true;
        }

        private static string PickAt(string[] a, int ix) => a == null || a.Length == 0 ? null : a[ix % a.Length];

        /// <summary>
        /// Модель хати: завжди однакова кількість викликів генератора (розкладка руїн = розкладка живого села).
        /// ~30 % малих хат на пізнішій стадії доростають до більшої моделі: слід ставимо одразу під більшу,
        /// а до стадії <paramref name="up"/> показуємо ранню (<paramref name="early"/>).
        /// </summary>
        private string PickHouse(System.Random rng, int stage, out string early, out int up)
        {
            var st = _st;
            double r = rng.NextDouble(), u = rng.NextDouble();
            int ix = rng.Next(1 << 16);
            early = null; up = 0;
            string[] fam, next;
            if (_plan.style == SettlementStyle.Alpine)
            {
                fam = r < 0.4 ? st.small : r < 0.8 ? st.mid : st.large;
                next = r < 0.4 ? st.mid : r < 0.8 ? st.large : null;
            }
            else
            {
                fam = r < 0.65 ? st.small : st.large;
                next = r < 0.65 ? st.large : null;
            }
            string id = PickAt(fam, ix);
            if (next != null && u < 0.3 && stage < 3)
            {
                string big = PickAt(next, ix);
                if (big != null && big != id)
                {
                    early = id;
                    up = stage + 1 + (u < 0.1 && stage < 2 ? 1 : 0);
                    id = big;
                }
            }
            return id;
        }

        /// <summary>Частка хат, що вже руїни: росте з |Pop| (монотонно — зруйнована на −x лишається зруйнованою й далі).</summary>
        private float RuinFrac => Mathf.Min(1f, 0.15f + 0.85f * Mathf.Max(0f, (Mathf.Abs(_in.population) - 0.03f) / 0.92f));

        private float Hash01(Vector2 p, int salt)
        {
            unchecked
            {
                uint h = (uint)_in.seed * 0x9E3779B1u ^ (uint)Mathf.RoundToInt(p.x * 10f) * 0x85EBCA77u
                       ^ (uint)Mathf.RoundToInt(p.y * 10f) * 0xC2B2AE3Du ^ (uint)salt * 0x27D4EB2Fu;
                h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
                return (h & 0xFFFFFF) / 16777216f;
            }
        }

        private string RuinFor(Vector2 pos, bool big)
        {
            var rs = _st.ruins;
            if (rs == null || rs.Length == 0) return null;
            if (big) return rs[rs.Length - 1];
            if (RuinStage == 3 && rs.Length > 1 && Hash01(pos, 3) < 0.6f) return rs[rs.Length - 1];   // фундаменти
            return rs[Mathf.Min(rs.Length - 1, (int)(Hash01(pos, 4) * rs.Length))];
        }

        /// <summary>
        /// Кінець розкладки поверхні (земля / острів / печера): моделі за стадією (доростання), руїни за хешем місця,
        /// двори й ділянки (з остаточною моделлю, уже після всіх хат — на розкладку вони не впливають), майдани.
        /// </summary>
        private void FinishSurface(int rec0)
        {
            int S = _stage;
            bool ruins = _plan.ruins;
            float frac = RuinFrac;
            int rstage = RuinStage;
            float tentShare = 0.15f + 0.2f * Hash01(Vector2.zero, 7);
            for (int i = rec0; i < _grow.Count; i++)
            {
                var g = _grow[i];
                var o = _plan.objects[g.obj];
                string id = o.id;
                if (g.early != null && S < g.up) id = g.early;
                if (ruins)
                {
                    bool gone = Hash01(g.pos, 1) < frac;
                    switch (g.kind)
                    {
                        case GrowStilt: if (rstage >= 2 || gone) id = null; break;                 // палі завалились у воду
                        case GrowBarn: id = null; break;
                        case GrowKey: if (rstage >= 2 && id != "prop_well") id = RuinFor(g.pos, true); break;
                        case GrowArctic:
                            if (gone) id = Hash01(g.pos, 2) < tentShare ? "bld_arctic_ruin_a" : "bld_north_ruin_a";
                            break;
                        default: if (gone) id = RuinFor(g.pos, false) ?? id; break;
                    }
                }
                if (id != o.id) { o.id = id; _plan.objects[g.obj] = o; }
            }
            var save = _rng;
            for (int i = rec0; i < _grow.Count; i++)
            {
                var g = _grow[i];
                string id = _plan.objects[g.obj].id;
                if (id == null) continue;
                if (g.kind == GrowHouse) Yard(g.pos, g.front, id, _st, g.obj);
                else if (g.kind == GrowArctic && ruins)
                {
                    PaintRuin(g.pos, 6f * _k, rstage == 1 ? 0.5f : 0.9f);
                    if (rstage == 3 && id != "bld_arctic_house_l" && id != "bld_arctic_house_s")
                    {
                        var rr = PlanRng.Stream(_in.seed, "arctic_sink" + i);
                        SinkAt(g.obj, Mathf.Min(ModelHeight(id) * 0.4f, 1.2f), rr.Range(0f, 3f), rr);
                    }
                }
                if (!ruins && g.plot > 0 && _surf != CaveSurf)       // городів під землею нема
                {
                    _rng = PlanRng.Stream(_in.seed, "plot" + Mathf.RoundToInt(g.pos.x * 10f) + ":" + Mathf.RoundToInt(g.pos.y * 10f));
                    Plot(g.pos, g.front, id, _st, g.plot, false);
                }
            }
            _rng = save;
            foreach (var v in _villages) if (v.active) PaintPlaza(v);
            // Прибрати те, що зникло (комори руїн, завалені палі). Записи цієї поверхні вже не потрібні.
            if (_grow.Count > rec0) _plan.objects.RemoveAll(ob => ob.id == null);
            _grow.RemoveRange(rec0, _grow.Count - rec0);
        }

        private void PaintPlaza(Village v)
        {
            float g = Mathf.Lerp(0.6f, 1f, _stage / 3f);         // майдан зарезервовано на повний розмір, витоптаний — за стадією
            if (!_plan.ruins) PaintDisk(_plan.trample, v.plaza, v.plazaR * 0.8f * g, 0.55f, 0.5f);
            else
            {
                PaintRuin(v.plaza, v.plazaR * g + 6f * _k, 0.8f);
                if (RuinStage == 1) PaintDisk(_plan.trample, v.plaza, v.plazaR * 0.7f * g, 0.25f, 0.5f);   // майдан ще проглядає
            }
        }

        /// <summary>Поселення стоїть на землі (село, хутори, табір) — для споруд на землі (пірси, спуски, ліфт).</summary>
        internal bool _groundActive;

        private void ResetLayout()
        {
            _groundActive = false;
            _villages.Clear();
            _fieldStrips.Clear();
            _reserved.Clear();
            _tall.Clear();
            _tallSpacingOnly.Clear();
            _keyPts.Clear();
            _lighthouses.Clear();
            _placedGlobal.Clear();
            _buildings.Clear();
            _islandNets.Clear();
            _surf = -1;
            _plotRequests.Clear();
            _keyDoors.Clear();
            _roads = null;
            _st = null;
            _bigComps = new List<int>();
            _exclude.Clear();
        }

        // ================================================================== місцевість
        /// <summary>Великі зв'язні частини землі (не менші за чверть найбільшої й за 6 ділянок).</summary>
        private List<int> BigComponents()
        {
            var comp = _roads.Components();
            var count = new Dictionary<int, int>();
            for (int i = 0; i < comp.Length; i++)
                if (comp[i] >= 0 && _map.land[i]) count[comp[i]] = count.TryGetValue(comp[i], out int c) ? c + 1 : 1;
            float cellA = _map.cell * _map.cell, largest = 0f;
            foreach (var kv in count) largest = Mathf.Max(largest, kv.Value * cellA);
            var big = new List<int>();
            foreach (var kv in count)
                if (kv.Value * cellA >= Mathf.Max(0.25f * largest, _st.plot * 6f)) big.Add(kv.Key);
            return big;
        }

        private bool FindSite(float rv, System.Random rng, bool overflow, out Vector2 best)
        {
            var m = _map;
            best = Vector2.zero;
            float bs = float.MinValue;
            int rr = Mathf.Max(1, Mathf.FloorToInt(rv / m.cell));
            float[] landF = m.LandFraction(rr);
            int step = Mathf.Max(1, m.n / 24);
            var comp = _roads.Components();
            var used = new HashSet<int>();
            foreach (var v in _villages) used.Add(_roads.CompAt(v.site));
            for (int z = 0; z < m.n; z += step)
            for (int x = 0; x < m.n; x += step)
            {
                int i = x + z * m.n;
                if (!m.land[i]) continue;
                Vector2 p = m.Center(x, z);
                if (Mathf.Abs(p.x) > _half * 0.85f || Mathf.Abs(p.y) > _half * 0.85f) continue;
                bool ok = true;
                foreach (var v in _villages)
                    if ((p - v.site).magnitude < (overflow ? Mathf.Max(rv, v.rv) + 4f : rv + v.rv + 6f)) { ok = false; break; }
                foreach (var ex in _exclude)
                    if ((p - new Vector2(ex.x, ex.y)).magnitude < ex.z + rv) { ok = false; break; }
                if (!ok) continue;
                // Майдан — подалі від отвору печери / краю острова.
                // (на землі — однаково для всіх стилів: центр не стрибає при зміні клімату)
                if (m.hdist[i] < (_surf >= 0 ? (2f + 2f * Abs) * _k + 1.5f : (3.5f + 3.5f * Abs) * _k + 3f)) continue;
                float wd = m.wdist[i];
                float fresh = _villages.Count > 0 && _bigComps.Contains(comp[i]) && !used.Contains(comp[i]) ? 1.2f : 0f;
                float sc = fresh + landF[i] * 1.5f - m.slope[i] * 2.5f - p.magnitude / _half * 0.4f;
                if (wd < 30f * _k) sc += 0.6f * (1f - wd / (30f * _k));
                if (wd < 3f * _k) sc -= 1f;
                sc += (float)rng.NextDouble() * 0.2f;
                if (sc > bs) { bs = sc; best = p; }
            }
            return bs > float.MinValue;
        }

        /// <summary>
        /// Два квартали: велике село на одному місці (Pop ≥ 0.6, з 0.45 — за шансом сіду) ділиться на два —
        /// другий квартал (~40 % хат) зі своїм центром поруч, на тій самій землі, з'єднаний із першим вулицею.
        /// </summary>
        private void SecondQuarter()
        {
            if (_villages.Count != 1 || _surf >= 0) return;
            const float a = 1f;                                  // каркас: квартал під село повного розміру
            var rq = PlanRng.Stream(_in.seed, "quarter");
            Village v0 = _villages[0];
            if (v0.houses < 10) return;
            int hq = Mathf.RoundToInt(v0.houses * 0.4f);
            float rvq = Mathf.Sqrt(Mathf.Max(hq, 3) * _st.plot / Mathf.PI) * 0.9f + 6f;
            float rv0 = Mathf.Sqrt(Mathf.Max(v0.houses - hq, 3) * _st.plot / Mathf.PI) * 0.9f + 6f;
            var m = _map;
            int comp0 = _roads.CompAt(v0.site);
            int rr = Mathf.Max(1, Mathf.FloorToInt(rvq * 0.6f / m.cell));
            float[] landF = m.LandFraction(rr);
            float dMin = rv0 * 0.9f + rvq * 0.5f, dMax = rv0 * 1.25f + rvq * 1.3f, dIdeal = (dMin + dMax) * 0.45f;
            float bs = float.MinValue;
            Vector2 best = Vector2.zero;
            float pr = (SmallPlaza ? (2f + 2f * a) * _k + 1.5f : (3.5f + 3.5f * a) * _k + 3f);
            for (int i = 0; i < m.n * m.n; i++)
            {
                if (!m.land[i] || m.hdist[i] < pr) continue;
                Vector2 p = m.Center(i);
                if (Mathf.Abs(p.x) > _half * 0.85f || Mathf.Abs(p.y) > _half * 0.85f) continue;
                float d = (p - v0.site).magnitude;
                if (d < dMin || d > dMax) continue;
                if (_roads.CompAt(p) != comp0) continue;
                bool ok = true;
                foreach (var ex in _exclude) if ((p - new Vector2(ex.x, ex.y)).magnitude < ex.z + rvq * 0.6f) { ok = false; break; }
                foreach (var q in _reserved) if ((p - new Vector2(q.x, q.y)).magnitude < q.z + pr + 2f) { ok = false; break; }
                if (!ok) continue;
                float sc = landF[i] * 1.5f - m.slope[i] * 2.5f - Mathf.Abs(d - dIdeal) * 0.03f + (float)rq.NextDouble() * 0.2f;
                if (sc > bs) { bs = sc; best = p; }
            }
            if (bs == float.MinValue) { Note("quarter: no site"); return; }
            v0.houses -= hq;
            v0.rv = rv0;
            _villages.Add(new Village { site = best, houses = hq, rv = rvq, main = false, quarter = true });
            Feature("two_quarters");
        }

        private Vector2 Uphill(Vector2 p)
        {
            const float e = 2f;
            var g = new Vector2(H(p + new Vector2(e, 0f)) - H(p - new Vector2(e, 0f)), H(p + new Vector2(0f, e)) - H(p - new Vector2(0f, e))) / (2f * e);
            return g.magnitude > 1e-3f ? g.normalized : Vector2.up;
        }

        private Village Nearest(Vector2 p)
        {
            Village best = _villages[0];
            foreach (var v in _villages)
                if (v.active && (!best.active || (v.plaza - p).sqrMagnitude < (best.plaza - p).sqrMagnitude)) best = v;
            return best;
        }

        /// <summary>Тісний майдан: медина (пустеля) і хутір на острові.</summary>
        private bool SmallPlaza => _plan.style == SettlementStyle.Desert || _surf >= 0;

        /// <summary>Майдан — одразу на повний розмір (місце для пізніших стадій); витоптаність малює FinishSurface.</summary>
        private void Core(Village v)
        {
            v.plaza = v.site;
            v.plazaR = (SmallPlaza ? 4f : 7f) * _k + 1f;
            _reserved.Add(new Vector3(v.site.x, v.site.y, v.plazaR));
            v.active = true;
        }

        // ================================================================== ключові об'єкти
        private List<Vector2> _keyDoors = new List<Vector2>();

        /// <summary>
        /// Ключові об'єкти стадії: кожен — з тієї стадії, де його поріг (KeyStage), і на все життя села.
        /// Руїни ставлять їх так само (розкладка та сама), а на глибших стадіях руїн вони стають руїнами (FinishSurface).
        /// </summary>
        private void Keys(bool onlyHero, int stage)
        {
            foreach (var v in _villages)
            foreach (var kd in KeysFor(_plan.style))
            {
                if (!v.active || (kd.rule == "hero") != onlyHero) continue;
                if (KeyStage(kd.amin) > stage || v.keys.Contains(kd.id)) continue;
                if (kd.scope == "global" && _placedGlobal.Contains(kd.id)) continue;
                if (kd.scope == "main" && !v.main) continue;
                if (v.quarter && kd.id != "prop_well" && kd.id != "lm_market") continue;   // другий квартал — без дублів пам'яток
                // Ключові об'єкти не з'їдають землю під хати: мале село — лише криниця / герой.
                int hv = v.hmax;
                if (kd.rule == "hero" && hv < 4 && !v.main) continue;
                if (kd.rule != "hero" && kd.rule != "plaza" && hv < (v.main ? 6 : 8)) continue;
                if (kd.scope == "each" && !v.main && hv < 6) continue;
                if (kd.rule == "river" && _shape.riverActive < 0.5f) continue;
                if (kd.id == "lm_windmill" && hv < 8) continue;
                if (kd.id == "lm_watchtower" && _in.arena < 50f) continue;
                v.keys.Add(kd.id);
                if (PlaceKeyRec(v, kd)) _placedGlobal.Add(kd.id);
                else Note($"{kd.id}: no spot ({kd.rule})");
            }
        }

        private bool TallOk(string id, Vector2 p)
        {
            if (!Tall.Contains(id) || id == "lm_lighthouse") return true;   // маяк — поза лімітом і відстанями
            int lim = (_in.arena < 50f ? 1 : _in.arena < 100f ? 2 : 3) + Mathf.Max(0, _villages.Count - 1);
            if (_tall.Count >= lim) return false;
            float sep = Mathf.Max(12f, 0.25f * _in.arena);
            foreach (var t in _tall) if ((t - p).magnitude <= sep) return false;
            foreach (var t in _tallSpacingOnly) if ((t - p).magnitude <= sep) return false;
            return true;
        }

        private struct Cand { public Vector2 p; public float s; }

        private bool PlaceKey(Village v, KeyDef kd)
        {
            var rng = PlanRng.Stream(_in.seed, "key:" + kd.id + ":" + _villages.IndexOf(v));
            Vector2 site = v.plaza;
            float pr = v.plazaR;
            GetSize(kd.id, out float w, out float d);
            var cands = new List<Cand>();
            var m = _map;
            if (kd.rule == "hero")
            {
                if (kd.id == "prop_well") cands.Add(new Cand { p = site, s = 10f });
                Vector2 up = Uphill(site);
                for (int i = 0; i < 24; i++)
                {
                    float ang = (i / 3) * 45f * (i % 2 == 1 ? 1f : -1f);
                    float rr = pr + d * 0.5f + 0.5f + (i % 3) * 2f;
                    cands.Add(new Cand { p = site + Rot(up, ang) * rr, s = -Mathf.Abs(ang) * 0.01f - (i % 3) * 0.1f });
                }
            }
            else if (kd.rule == "plaza" || kd.rule == "plaza2")
            {
                for (int i = 0; i < 16; i++)
                {
                    float r = pr * (kd.rule == "plaza" ? 0.5f : 1f) + d * 0.5f * (i / 8);
                    cands.Add(new Cand { p = site + Rot(Vector2.up, i * 45f + (float)rng.NextDouble() * 20f) * r, s = -i * 0.01f });
                }
            }
            else
            {
                // Млин у каньйоні — на рівну поличку біля води, вирівняну заздалегідь (CanyonBeaches): найближчу до села.
                if (kd.rule == "river" && _surf < 0 && _millShelves.Count > 0)
                {
                    int bi = -1; float bd = float.MaxValue;
                    for (int i = 0; i < _millShelves.Count; i++)
                    {
                        float dd = (_millShelves[i].c - site).sqrMagnitude;
                        if (dd < bd) { bd = dd; bi = i; }
                    }
                    var sh = _millShelves[bi];
                    if (TallOk(kd.id, sh.c) && PlaceOnShelf(kd.id, sh.c, sh.toWater, sh.y, true))
                    {
                        if (Tall.Contains(kd.id)) _tall.Add(sh.c);
                        _keyDoors.Add(sh.c - sh.toWater * (d * 0.5f + 1f));   // вхід — з боку спуску, не з води
                        _millShelves.RemoveAt(bi);
                        Feature("canyon_mill");
                        return true;
                    }
                }
                float R0 = v.rv;
                int step = Mathf.Max(1, m.n / 32);
                float[] radii = { R0, R0 + 15f * _k, _half * 1.2f };
                foreach (float r in radii)
                {
                    for (int z = 0; z < m.n; z += step)
                    for (int x = 0; x < m.n; x += step)
                    {
                        int i = x + z * m.n;
                        Vector2 q = m.Center(x, z);
                        float dd = (q - site).magnitude;
                        if (dd > r || !m.land[i]) continue;
                        float sc;
                        switch (kd.rule)
                        {
                            case "hill":
                                if (dd < R0 * 0.6f) continue;
                                sc = m.prom[i] + m.h[i] * 0.05f - dd * 0.01f; break;
                            case "overlook":
                                if (dd < R0 * 0.5f) continue;
                                sc = m.prom[i] * 1.2f - dd * 0.015f; break;
                            case "edge":
                                sc = -Mathf.Abs(dd - R0 * 0.8f) * 0.1f; break;
                            case "river":
                                // Біля самої води й невисоко над нею (не на бровці каньйону).
                                if (m.wdist[i] > 4f * _k + 2f || m.wdist[i] < 0.5f || m.h[i] - NearWaterLevel(q) > 2.5f) continue;
                                sc = -dd * 0.02f; break;
                            default: sc = 0f; break;
                        }
                        cands.Add(new Cand { p = q, s = sc + (float)rng.NextDouble() * 0.1f });
                    }
                    if (cands.Count > 0) break;
                }
            }
            cands.Sort((x, y) => y.s.CompareTo(x.s));
            int tries = 0;
            foreach (var c in cands)
            {
                if (++tries > 80) break;
                if (!TallOk(kd.id, c.p)) continue;
                if (kd.rule == "river" && TryMill(kd.id, c.p, out Vector2 millDoor))
                {
                    _keyDoors.Add(millDoor);
                    return true;
                }
                Vector2 face = kd.rule == "river" ? ToWater(c.p)
                             : (site - c.p).magnitude > 0.5f ? (site - c.p).normalized : Vector2.down;
                if (TryPlace(kd.id, c.p, Yaw(face), 1f, 2f, false, PlaceKind.Key))
                {
                    if (Tall.Contains(kd.id)) _tall.Add(c.p);
                    if (kd.id != "prop_well") _keyDoors.Add(c.p + face * (d * 0.5f + 1f));
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Водяний млин біля самої води: оріджин ~1 м від урізу, фасад із колесом — над водою, підлога на 0.6 м над рівнем;
        /// земля рівняється лише під суходільною половиною. Береги — не круча (задня половина не вища за +2.2 м),
        /// перед — не над глибиною понад 2.5 м.
        /// </summary>
        private bool TryMill(string id, Vector2 p, out Vector2 door)
        {
            door = default;
            Vector2 dir = ToWater(p);
            Vector2 s = p;
            bool hit = false;
            for (float t = 0f; t <= 9f; t += 0.25f)
            {
                Vector2 q = p + dir * t;
                if (H(q) < W(q)) { s = q; hit = true; break; }
            }
            if (!hit) return false;
            GetSize(id, out float w, out float d);
            Vector2 c = s - dir * 1f;
            float wl = W(s);
            if (wl < -1e5f) return false;
            float y = wl + 0.6f;
            Vector2 side = new Vector2(dir.y, -dir.x);
            for (int i = 0; i <= 2; i++)
            for (int j = -1; j <= 1; j++)
            {
                Vector2 q = c - dir * (d * 0.5f * i * 0.5f) + side * (w * 0.5f * j);
                float h = H(q);
                if (h > y + 2.2f || (i > 0 && h < wl - 0.2f)) return false;
            }
            Vector2 front = c + dir * (d * 0.5f);
            if (W(front) - H(front) > 2.5f) return false;
            if (!TallOk(id, c) || !PlaceOnShelf(id, c, dir, y, true)) return false;
            PaintFlat(c - dir * (d * 0.25f + 0.35f), dir, d * 0.25f + 0.65f, w * 0.5f + 0.8f, y, 2.5f, 1f);
            _plan.obstacles.Add(new Vector4(c.x, c.y, 0.5f * Mathf.Sqrt(w * w + d * d), y));
            _plan.obstacleH.Add(ModuleHeight(id));
            door = c - dir * (d * 0.5f + 1f);
            Feature("watermill_shore");
            return true;
        }

        private float NearWaterLevel(Vector2 p)
        {
            float best = W(p);
            for (int i = 0; i < 8; i++) best = Mathf.Max(best, W(p + Rot(Vector2.up, i * 45f) * 4f));
            return best;
        }

        private Vector2 ToWater(Vector2 p)
        {
            Vector2 best = Vector2.up;
            float bd = 1e9f;
            for (int i = 0; i < 16; i++)
            {
                Vector2 dd = Rot(Vector2.up, i * 22.5f);
                for (int r = 2; r <= 8; r += 2)
                {
                    Vector2 q = p + dd * r;
                    if (H(q) < W(q)) { if (r < bd) { bd = r; best = dd; } break; }
                }
            }
            return best;
        }

        /// <summary>Маяк: на мисі моря (вода з кількох боків), лише велике приморське село (руїни — погаслий маяк).</summary>
        private void PlaceLighthouse()
        {
            var m = _map;
            var rng = PlanRng.Stream(_in.seed, "lighthouse");
            Vector2 best = Vector2.zero;
            float bs = float.MinValue;
            for (int i = 0; i < m.n * m.n; i++)
            {
                if (!(m.h[i] > m.w[i] + 0.6f) || m.wdist[i] > 6f) continue;
                Vector2 p = m.Center(i);
                if (Mathf.Abs(p.x) > _half - 4f || Mathf.Abs(p.y) > _half - 4f) continue;
                bool nearKey = false;
                foreach (var q in _keyPts) if ((q - p).magnitude < LighthouseClear + 4.5f) { nearKey = true; break; }
                if (nearKey) continue;
                int wet = 0;
                for (int k = 0; k < 8; k++)
                {
                    Vector2 q = p + Rot(Vector2.up, k * 45f) * 7f;
                    if (HFast(q) < WFast(q)) wet++;
                }
                float sc = wet + m.prom[i] * 0.3f + (float)rng.NextDouble() * 0.3f;
                // Скелястий мис: високо над водою, вода поруч з кількох боків.
                float above = m.h[i] - m.w[i];
                if (above >= 2.5f && wet >= 2) sc += 2.5f + Mathf.Min(above, 8f) * 0.15f;
                if (sc > bs && TallOk("lm_lighthouse", p)) { bs = sc; best = p; }
            }
            if (bs == float.MinValue) { Note("lighthouse: no shore"); return; }
            float[] rs = { 0f, 1.5f, 3f, 4.5f, 6f, 8f };   // на скелі край крутий — шукаємо трохи далі від бровки
            foreach (float r in rs)
                for (int k = 0; k < (r > 0f ? 8 : 1); k++)
                {
                    Vector2 p = best + Rot(Vector2.up, k * 45f) * r;
                    Vector2 face = (_villages[0].plaza - p).sqrMagnitude > 1f ? (_villages[0].plaza - p).normalized : Vector2.up;
                    if (TryPlace("lm_lighthouse", p, Yaw(face), 0.5f, 2.5f, true, PlaceKind.Key))
                    {
                        // У ліміт високих споруд маяк не рахується, але інші високі тримаються від нього на відстані.
                        _tallSpacingOnly.Add(p);
                        _lighthouses.Add(p);
                        GetSize("lm_lighthouse", out _, out float d);
                        _keyDoors.Add(p + face * (d * 0.5f + 1f));
                        Feature("lighthouse");
                        return;
                    }
                }
            Note("lighthouse: no spot");
        }

        /// <summary>
        /// Великі руїни (Pop &lt; −0.7): храм (або арка) і уламки комплексу — щоразу інша композиція за сідом:
        /// алея колон до брами, розкид груп колон довкола храму, залишки двору-перистилю, руїни, що сповзли схилом.
        /// Кількість колон, частка повалених, де (і чи взагалі) стоїть арка, кути й відстані — теж за сідом.
        /// Храм і брама частково вросли в землю, уламки — купками біля опор. Село — осторонь комплексу.
        /// </summary>
        private bool GreatRuins(Village v)
        {
            var rng = PlanRng.Stream(_in.seed, "great_ruins");
            float a = Abs;
            Vector2 site = v.site;
            string temple = a >= 0.95f ? "gr_temple_b" : a >= 0.85f ? "gr_temple_a" : null;
            string mainId = temple ?? "gr_arch";
            GetSize(mainId, out float wMain, out float dMain);
            GetSize("gr_colonnade", out _, out float dCol);
            // Композиція: 0 — алея, 1 — розкид груп, 2 — двір, 3 — схилом.
            double roll = rng.NextDouble();
            int layout = roll < 0.25 ? 0 : roll < 0.6 ? 1 : roll < 0.83 ? 2 : 3;
            Vector2 axis = layout == 0 || layout == 2 ? Rot(Uphill(site), rng.Range(-35f, 35f)) : Rot(Vector2.up, rng.Range(0f, 360f));
            float fallP = rng.Range(0.15f, 0.55f);                       // частка повалених — за сідом
            float[] rs = { 0f, 6f, 12f, 18f };
            foreach (float r in rs)
                for (int i = 0; i < (r > 0f ? 8 : 1); i++)
                {
                    Vector2 c = site + Rot(Vector2.up, i * 45f) * r;
                    if (!TryPlace(mainId, c, Yaw(axis) + rng.Range(-6f, 6f), 1f, 2.5f, false, PlaceKind.Key)) continue;
                    SinkLast(rng.Range(0.4f, 1.1f) * (temple != null ? 1f : 0.6f), rng.Range(0.5f, 2.5f), rng);
                    var supports = new List<Vector3>();     // (центр, радіус) — біля них купки уламків
                    Vector2 sideM = new Vector2(axis.y, -axis.x);
                    for (int sgn = -1; sgn <= 1; sgn += 2)
                    {
                        Vector2 sp0 = c + sideM * (sgn * wMain * 0.5f) + axis * rng.Range(-dMain * 0.4f, dMain * 0.4f);
                        supports.Add(new Vector3(sp0.x, sp0.y, 0.5f));
                    }
                    float ext = Mathf.Max(wMain, dMain) * 0.5f;
                    int fallen = 0;
                    bool archDone = temple == null;                      // арка — лише окремо від храму

                    // Колона (колонада): стоїть (злегка збита, осіла) або лежить.
                    bool Column(Vector2 cp, float yaw, Vector2 fallOut)
                    {
                        if (rng.Chance(fallP))
                        {
                            Vector2 fd = Rot(fallOut.sqrMagnitude > 1e-4f ? fallOut.normalized : Rot(Vector2.up, rng.Range(0f, 360f)), rng.Range(-60f, 60f));
                            if (Fallen("gr_colonnade", cp, fd, rng.Range(-10f, 10f)))
                            {
                                fallen++;
                                Vector2 fc = cp + fd * 2.5f;
                                supports.Add(new Vector3(fc.x, fc.y, 2.5f));
                                ext = Mathf.Max(ext, (fc - c).magnitude + 3f);
                                return true;
                            }
                        }
                        if (!TryPlace("gr_colonnade", cp, yaw + rng.Range(-12f, 12f), 0.2f, 3f, false, PlaceKind.Ruin)) return false;
                        SinkLast(rng.Range(0f, 0.4f), rng.Range(0f, 5f), rng);
                        supports.Add(new Vector3(cp.x, cp.y, dCol * 0.5f));
                        ext = Mathf.Max(ext, (cp - c).magnitude + dCol * 0.5f);
                        return true;
                    }
                    bool Arch(Vector2 ap, float yaw)
                    {
                        if (archDone) return false;
                        if (!TryPlace("gr_arch", ap, yaw, 0.5f, 3f, false, PlaceKind.Ruin)) return false;
                        SinkLast(rng.Range(0.2f, 0.7f), rng.Range(0.5f, 4f), rng);
                        GetSize("gr_arch", out float wArch, out _);
                        supports.Add(new Vector3(ap.x, ap.y, wArch * 0.5f));
                        ext = Mathf.Max(ext, (ap - c).magnitude + wArch * 0.5f);
                        archDone = true;
                        return true;
                    }

                    Vector2 villageDir = -axis;
                    float stepA = Mathf.Max(4.5f * _k + 1.5f, dCol + 0.6f);
                    switch (layout)
                    {
                        case 0:
                        {
                            // Алея: від фасаду (або, зрідка, від боку храму), вісь гнеться; колон — скільки збереглося.
                            Vector2 dirA = rng.Chance(0.75) ? -axis : Rot(-axis, rng.Chance(0.5) ? 90f : -90f);
                            Vector2 q = c + dirA * (dMain * 0.5f + 2f);
                            int ncol = 1 + rng.Next(2 + (a >= 0.85f ? 1 : 0) + (a >= 0.95f ? 1 : 0));
                            float drift = rng.Range(-7f, 7f);
                            var alley = new List<Vector2> { q };
                            for (int k = 0; k < ncol; k++)
                            {
                                if (k > 0) { dirA = Rot(dirA, drift + rng.Range(-4f, 4f)); q += dirA * stepA * rng.Range(0.9f, 1.25f); }
                                alley.Add(q);
                                Vector2 sd = new Vector2(-dirA.y, dirA.x);
                                for (int sgn = -1; sgn <= 1; sgn += 2)
                                    if (rng.Chance(0.72))
                                        Column(q + sd * (sgn * rng.Range(2.6f, 4f)) + dirA * rng.Range(-0.8f, 0.8f), Yaw(-dirA), sd * sgn);
                            }
                            Vector2 gate = q + dirA * (stepA + 1f);
                            alley.Add(gate);
                            // Арка: біля брами, збоку від алеї або її немає зовсім.
                            double ar = rng.NextDouble();
                            if (ar < 0.5) Arch(gate, Yaw(-dirA) + rng.Range(-8f, 8f));
                            else if (ar < 0.8) Arch(alley[rng.Next(alley.Count)] + new Vector2(-dirA.y, dirA.x) * (rng.Chance(0.5) ? 7f : -7f), rng.Range(0f, 360f));
                            for (int k = 0; k + 1 < alley.Count; k++) Segment(alley[k], alley[k + 1], 3.2f, 0.25f, 0.6f);
                            villageDir = dirA;
                            break;
                        }
                        case 1:
                        {
                            // Розкид: кілька груп колон на різних відстанях і під різними кутами, кожна — рядком або купкою.
                            int groups = 2 + rng.Next(2) + (a >= 0.95f ? 1 : 0);
                            float ang0 = rng.Range(0f, 360f);
                            for (int g = 0; g < groups; g++)
                            {
                                float ang = ang0 + g * 360f / groups + rng.Range(-40f, 40f);
                                float dist = ext + rng.Range(4f, 16f) * Mathf.Max(_k, 0.6f) + 2f;
                                Vector2 gc = c + Rot(Vector2.up, ang) * dist;
                                Vector2 gd = Rot(Vector2.up, rng.Range(0f, 360f));
                                int cnt = 1 + rng.Next(3);
                                bool row = rng.Chance(0.6);
                                for (int k = 0; k < cnt; k++)
                                {
                                    Vector2 cp = row ? gc + gd * ((k - (cnt - 1) * 0.5f) * (dCol + rng.Range(0.4f, 1.5f)))
                                                     : gc + Rot(Vector2.up, rng.Range(0f, 360f)) * rng.Range(0f, 3.5f);
                                    Column(cp, row ? Yaw(gd) : rng.Range(0f, 360f), gc - c);
                                }
                            }
                            if (rng.Chance(0.75))
                            {
                                Vector2 ap = c + Rot(Vector2.up, rng.Range(0f, 360f)) * (ext + rng.Range(6f, 18f));
                                Arch(ap, Yaw(c - ap) + rng.Range(-45f, 45f));
                            }
                            villageDir = Rot(Vector2.up, rng.Range(0f, 360f));
                            break;
                        }
                        case 2:
                        {
                            // Двір: колонади по периметру навколо храму, багато прогалин; арка — вхід з одного боку.
                            float hx = wMain * 0.5f + rng.Range(2.5f, 5f), hz = dMain * 0.5f + rng.Range(2.5f, 5f);
                            float keep = rng.Range(0.35f, 0.7f);
                            for (int sideI = 0; sideI < 4; sideI++)
                            {
                                Vector2 nrm = sideI == 0 ? axis : sideI == 1 ? -axis : sideI == 2 ? sideM : -sideM;
                                Vector2 tan = new Vector2(-nrm.y, nrm.x);
                                float off = sideI < 2 ? hz : hx, len = sideI < 2 ? hx : hz;
                                int slots = Mathf.Max(1, Mathf.FloorToInt(2f * len / (dCol + 1f)));
                                for (int k = 0; k < slots; k++)
                                {
                                    if (!rng.Chance(keep)) continue;
                                    float t = (k + 0.5f) / slots * 2f - 1f;
                                    Vector2 cp = c + nrm * (off + rng.Range(-0.5f, 0.5f)) + tan * (t * len);
                                    Column(cp, Yaw(tan), nrm);
                                }
                            }
                            int entry = rng.Next(4);
                            Vector2 en = entry == 0 ? -axis : entry == 1 ? axis : entry == 2 ? sideM : -sideM;
                            float eo = (entry < 2 ? hz : hx) + rng.Range(3f, 6f);
                            if (rng.Chance(0.8)) Arch(c + en * eo, Yaw(en) + rng.Range(-10f, 10f));
                            villageDir = Rot(en, rng.Range(-30f, 30f));
                            break;
                        }
                        default:
                        {
                            // Схилом: уламки комплексу «сповзли» вниз ланцюжком — колона, купка, арка, ще колона…
                            Vector2 down = -Uphill(c);
                            Vector2 q = c + down * (dMain * 0.5f + 3f);
                            int steps = 3 + rng.Next(3);
                            int archAt = rng.Next(steps + 2);                // може й не дійти до арки
                            for (int k = 0; k < steps; k++)
                            {
                                Vector2 dir = Rot(down, rng.Range(-55f, 55f));
                                q += dir * rng.Range(5f, 10f) * Mathf.Max(_k, 0.6f);
                                if (k == archAt) { Arch(q, rng.Range(0f, 360f)); continue; }
                                int cnt = 1 + rng.Next(2);
                                for (int j = 0; j < cnt; j++)
                                    Column(q + Rot(Vector2.up, rng.Range(0f, 360f)) * rng.Range(0f, 3f), rng.Range(0f, 360f), dir);
                            }
                            villageDir = Rot(down, rng.Chance(0.5) ? 100f : -100f);
                            break;
                        }
                    }

                    // Статуя — десь поруч, у випадковому місці (модель уже лежить).
                    for (int t = 0; t < 4; t++)
                    {
                        Vector2 sp = c + Rot(Vector2.up, rng.Range(0f, 360f)) * (ext * rng.Range(0.6f, 1.1f) + 3f);
                        if (TryPlace("gr_statue", sp, rng.Range(0f, 360f), 0.3f, 3f, false, PlaceKind.Ruin))
                        {
                            supports.Add(new Vector3(sp.x, sp.y, FootRadius("gr_statue")));
                            break;
                        }
                    }
                    // Уламки купками біля опор: 1–3 у купці, купок — за сідом.
                    int heaps = 2 + rng.Next(4);
                    for (int hpi = 0; hpi < heaps && supports.Count > 0; hpi++)
                    {
                        Vector3 sup = supports[rng.Next(supports.Count)];
                        Vector2 hc = new Vector2(sup.x, sup.y) + Rot(Vector2.up, rng.Range(0f, 360f)) * (sup.z + rng.Range(1f, 2.2f));
                        int cnt = 1 + rng.Next(3);
                        for (int j = 0; j < cnt; j++)
                        {
                            Vector2 qq = hc + Rot(Vector2.up, rng.Range(0f, 360f)) * rng.Range(0f, 1.6f);
                            if (TryPlace(rng.Chance(0.5) ? "gr_rubble_a" : "gr_rubble_b", qq, rng.Range(0f, 360f), 0.05f, 3f, false, PlaceKind.Ruin))
                                SinkLast(rng.Range(0f, 0.25f), rng.Range(0f, 8f), rng);
                        }
                    }

                    // Село — осторонь комплексу: у вибраному напрямку, а як не вийде — у будь-якому з 12.
                    float pr = (3.5f + 3.5f * a) * _k + 1f;
                    float vd = ext + pr + 4f * _k + 3f;
                    bool okSite = false;
                    for (int t = 0; t < 12 && !okSite; t++)
                    {
                        Vector2 vs = c + Rot(villageDir, (t % 2 == 0 ? 1 : -1) * ((t + 1) / 2) * 30f) * vd;
                        if (Mathf.Abs(vs.x) < _half * 0.88f && Mathf.Abs(vs.y) < _half * 0.88f && H(vs) > W(vs) + 0.4f) { v.site = vs; okSite = true; }
                    }
                    if (!okSite) v.site = c + Rot(axis, 90f) * vd;
                    PaintRuin(c, ext + 10f * _k, 1f);
                    _exclude.Add(new Vector3(c.x, c.y, ext + 6f));
                    Feature("great_ruins");
                    Feature(layout == 0 ? "ruins_alley" : layout == 1 ? "ruins_scatter" : layout == 2 ? "ruins_court" : "ruins_slope");
                    if (fallen > 0) Feature("fallen_columns");
                    Note($"great ruins: {(layout == 0 ? "alley" : layout == 1 ? "scatter" : layout == 2 ? "court" : "slope")}, fallen {fallen}, arch {(archDone && temple != null ? "yes" : "no")}");
                    return true;
                }
            Note("great ruins: no spot");
            return false;
        }

        // ================================================================== виходи
        private List<Vector2> Exits(Vector2 plaza, int count)
        {
            var m = _map;
            var cands = new List<(float ang, Vector2 p, float d)>();
            for (int i = 0; i < 48; i++)
            {
                float ang = i * 7.5f;
                Vector2 dd = Rot(Vector2.up, ang);
                float t = (_half - 1f) / Mathf.Max(Mathf.Abs(dd.x), Mathf.Abs(dd.y));
                Vector2 p = dd * t;
                int k = m.Index(p);
                if (k < 0 || !(m.h[k] > m.w[k] + 0.3f && m.slope[k] < 0.4f)) continue;
                cands.Add((ang, p, (p - plaza).magnitude));
            }
            cands.Sort((x, y) => x.d.CompareTo(y.d));
            // Жадібно: найближчий край, далі — з розходом ≥ 70°. Якщо за річкою / каньйоном є земля, другий вихід веде
            // туди (дорога через міст — головна вулиця за водою), а не ще раз у той самий бік. Префікс від count не
            // залежить: стадії додають виходи в кінець.
            var chosen = new List<(float ang, Vector2 p)>();
            int home = _roads.CompAt(plaza);
            while (chosen.Count < count)
            {
                bool across = false;
                foreach (var o in chosen) if (_roads.CompAt(o.p) != home) { across = true; break; }
                int pick = -1, pickOther = -1;
                for (int i = 0; i < cands.Count; i++)
                {
                    var c = cands[i];
                    bool ok = true;
                    foreach (var o in chosen)
                    {
                        float da = Mathf.Abs(c.ang - o.ang);
                        if (Mathf.Min(da, 360f - da) <= 70f) { ok = false; break; }
                    }
                    if (!ok) continue;
                    if (pick < 0) pick = i;
                    if (pickOther < 0 && _roads.CompAt(c.p) != home) pickOther = i;
                    if (pick >= 0 && pickOther >= 0) break;
                }
                if (pick < 0) break;
                if (chosen.Count > 0 && !across && pickOther >= 0) pick = pickOther;
                chosen.Add((cands[pick].ang, cands[pick].p));
            }
            var res = new List<Vector2>();
            foreach (var c in chosen) res.Add(c.p);
            return res;
        }

        // ================================================================== хати
        /// <summary>
        /// Хати стадії <paramref name="stage"/>: до v.houses (накопичено). Свій генератор на кожну стадію, тож у межах
        /// стадії більший Pop лише додає хати в кінець (префікс), а попередні стадії від Pop не залежать.
        /// </summary>
        private void Houses(Village v, int stage)
        {
            int n = v.houses - v.placed;
            if (n <= 0) { v.want = v.houses; return; }
            var rng = PlanRng.Stream(_in.seed, "houses:" + _villages.IndexOf(v) + ":" + stage + (_surf >= 0 ? ":surf" + _surf : ""));
            int placed = 0;
            // Тропіки: частина хат — на палях на мілині, з кладкою до берега.
            if (_plan.style == SettlementStyle.Tropic && _surf < 0) placed += Stilts(v, Mathf.RoundToInt(n * 0.4f), rng, stage);
            // Пустеля: каркас медини — криві провулки від майдану (стежки хутора на острові); ще один — на більшій стадії.
            if (_plan.style == SettlementStyle.Desert || _surf >= 0)
            {
                int baseC = _surf >= 0 ? 2 : 3;
                int wantSp = baseC + ((_surf >= 0 ? v.top >= 5 : stage >= 2) ? 1 : 0);
                if (v.spokes == 0) v.spokeA0 = rng.Range(0f, 360f);
                for (int i = v.spokes; i < wantSp; i++)
                    Spoke(v, rng, i < baseC ? v.spokeA0 + i * 360f / baseC : v.spokeA0 + 180f / baseC);
                v.spokes = Mathf.Max(v.spokes, wantSp);
            }
            using (CoraTiming.Measure("Plan.Houses.AlongRoads")) placed += AlongRoads(v, n - placed, rng, stage);

            // Запасний прохід: тісна долина / круті схили — вільні тераси довкола центру (м'якший допуск висоти).
            if (placed < n)
            {
                var m = _map;
                var cand = new List<Cand>();
                for (int i = 0; i < m.n * m.n; i++)
                {
                    if (m.slope[i] > 0.75f || m.h[i] < m.w[i] + 0.3f || m.hdist[i] < 1.5f) continue;
                    Vector2 q = m.Center(i);
                    float dd = (q - v.plaza).magnitude;
                    if (dd < v.rv * 1.8f) cand.Add(new Cand { p = q, s = dd + rng.Range(0f, 3f) });
                }
                cand.Sort((x, y) => x.s.CompareTo(y.s));
                for (int j = 0; j < cand.Count && placed < n; j += 2)
                {
                    Vector2 q = cand[j].p;
                    Vector2 face = (v.plaza - q).magnitude > 1f ? (v.plaza - q).normalized : Vector2.up;
                    string id = PickHouse(rng, stage, out string early, out int up);
                    if (TryPlace(id, q, Yaw(face) + rng.Range(-10f, 10f), _st.gap * _k * 0.5f, 1.6f, false, PlaceKind.House))
                    {
                        placed++;
                        Record(GrowHouse, early, up, q, face, _plan.ruins ? 0 : v.placed + placed);
                    }
                }
            }
            v.placed += placed;
            v.want = v.houses;

            // Стежки від дверей до мережі.
            using (CoraTiming.Measure("Plan.Houses.DoorPaths"))
                foreach (var hd in _houseDoors)
                {
                    if (_roads.AStar(hd, v.plaza, _tmpPts, out _, true, 4000)) _roads.Commit(_tmpPts, RoadClass.Path);
                }
            _houseDoors.Clear();
        }

        private readonly List<Vector2> _houseDoors = new List<Vector2>();

        private struct StreetProfile
        {
            public float setback, reach, gap, gapR, yaw, jit, newL, barnP, tgap;
            public bool sparse;
        }

        /// <summary>
        /// Візерунок вулиць за стилем: помірний — двори вздовж вулиць; північ і гори — розріджені садиби;
        /// пустеля — медина (хати впритул до кривих провулків, глухі завулки); тропіки — вільно, з розкидом кута.
        /// </summary>
        private StreetProfile Profile()
        {
            float k = _k, gap = _st.gap;
            switch (_plan.style)
            {
                case SettlementStyle.North:
                case SettlementStyle.Alpine:
                    return new StreetProfile { setback = 6f * k + 2f, reach = 2f, gap = 10f * k + 4f, gapR = 8f, yaw = 6f, jit = 4f, newL = 0.6f, barnP = 0.8f, sparse = true, tgap = gap * k * 0.5f };
                case SettlementStyle.Desert:
                    return new StreetProfile { setback = 0.5f, reach = 1.5f, gap = 0.3f, gapR = 0.8f, yaw = 2f, jit = 0.2f, newL = 0.5f, barnP = 0f, tgap = 0.15f };
                case SettlementStyle.Tropic:
                    return new StreetProfile { setback = 3f * k + 2f, reach = 1.7f, gap = 4f * k + 2f, gapR = 4f, yaw = 22f, jit = 3f, newL = 0.6f, barnP = 0.25f, tgap = gap * k * 0.5f };
                default:
                    return new StreetProfile { setback = 1.6f + 1.2f * k, reach = 1.4f, gap = gap * k + 0.8f, gapR = 2.5f, yaw = 6f, jit = 1f, newL = 0.6f, barnP = 0.35f, tgap = gap * k * 0.5f };
            }
        }

        /// <summary>Кривий провулок від майдану (через зміщену проміжну точку): каркас медини, стежка хутора на острові.</summary>
        private void Spoke(Village v, System.Random rng, float ang0)
        {
            float ang = ang0 + rng.Range(-25f, 25f);
            Vector2 d = Rot(Vector2.up, ang);
            float L = v.rv * rng.Range(0.75f, 1f);
            Vector2 mid = v.plaza + d * (L * 0.5f) + new Vector2(-d.y, d.x) * (L * rng.Range(-0.2f, 0.2f));
            Vector2 end = v.plaza + d * L;
            int before = _roads.lines.Count;
            if (_roads.Connect(v.plaza, mid, RoadClass.Lane, false)) _roads.Connect(mid, end, RoadClass.Lane, false);
            for (int j = before; j < _roads.lines.Count; j++) v.branches.Add(_roads.lines[j]);
        }

        /// <summary>Тропіки: хати на палях на мілині (0.4–1.5 м), передом до берега; від кожної — кладка з модулів пірса до суші.</summary>
        private int Stilts(Village v, int want, System.Random rng, int stage)
        {
            if (want <= 0 || _waterY < -1e5f) return 0;
            var m = _map;
            var cand = new List<Cand>();
            for (int i = 0; i < m.n * m.n; i++)
            {
                float dep = m.w[i] - m.h[i];
                if (dep < 0.4f || dep > 1.5f) continue;
                Vector2 q = m.Center(i);
                float dd = (q - v.plaza).magnitude;
                if (dd < v.rv * 1.8f) cand.Add(new Cand { p = q, s = dd + rng.Range(0f, 2f) });
            }
            cand.Sort((x, y) => x.s.CompareTo(y.s));
            int placed = 0;
            foreach (var cd in cand)
            {
                if (placed >= want) break;
                Vector2 p = cd.p;
                // До суші — найкоротший напрямок.
                float bestL = float.MaxValue;
                Vector2 bestD = Vector2.up, shore = p;
                for (int k = 0; k < 16; k++)
                {
                    Vector2 d = Rot(Vector2.up, k * 22.5f);
                    for (int r = 1; r <= 12; r++)
                    {
                        Vector2 q = p + d * r;
                        if (H(q) >= W(q) + 0.3f) { if (r < bestL) { bestL = r; bestD = d; shore = q; } break; }
                    }
                }
                if (bestL > 11f) continue;
                string id = PickHouse(rng, stage, out string early, out int up);
                GetSize(id, out _, out float depth);
                if (bestL < depth * 0.5f + 1.5f) continue;           // надто близько до берега — це не палі
                float yaw = Yaw(bestD) + rng.Range(-8f, 8f);
                if (!TryPlace(id, p, yaw, 1.2f, 1f, false, PlaceKind.Stilt)) continue;
                Record(GrowStilt, early, up, p, bestD, 0);
                Vector2 start = p + bestD * (depth * 0.5f);
                Boardwalk(start, shore, rng);
                placed++;
                _houseDoors.Add(shore + bestD * 1f);
            }
            if (placed > 0) Feature("stilt_houses");
            return placed;
        }

        /// <summary>Кладка від хати на палях до берега: секції пірса на висоті настилу, початок — на березі.</summary>
        private void Boardwalk(Vector2 house, Vector2 shore, System.Random rng)
        {
            Vector2 dir = house - shore;
            float L = dir.magnitude;
            if (L < 0.5f) return;
            dir /= L;
            float wl = W(house);
            float deckY = wl + 0.55f;
            ModuleSpan("pier_section", 3f, -1f, out float lenS, out float signS);
            ModuleSpan("pier_start", 1.9f, 1f, out float lenStart, out float signStart);
            // Стик початку — там, де берег сходить під воду.
            Vector2 j0 = shore;
            for (int i = 0; i < 16 && H(j0 + dir * 0.25f) >= wl; i++) j0 += dir * 0.25f;
            float run = (house - j0).magnitude;
            int n = Mathf.Max(1, Mathf.CeilToInt(run / lenS - 0.15f));
            float yawS = AxisYaw(dir, signS);
            for (int k = 0; k < n; k++)
            {
                Vector2 q = j0 + dir * (k * lenS);
                PlaceModule("pier_section", new Vector3(q.x, deckY, q.y), yawS);
            }
            PlaceModule("pier_start", new Vector3(j0.x, deckY, j0.y), AxisYaw(-dir, signStart));
            Vector2 land = j0 - dir * (lenStart * 0.6f);
            PaintFlat(land, dir, lenStart * 0.6f + 0.3f, 1.1f, deckY - 0.12f, 1.6f, 0.9f);
            for (float t = 0f; t <= run; t += 1.5f) Occupy(j0 + dir * t, 0.9f);
            DebugLine(new Vector3(j0.x, deckY, j0.y), new Vector3(house.x, deckY, house.y), new Color(0.6f, 0.4f, 0.2f));
        }

        private sealed class Row
        {
            public RoadLine line;
            public float[] cum;
            public int side;
            public float s, last;
        }

        /// <summary>
        /// Хати рядами вздовж доріг: кожен бік кожної вулиці пакується від майдану назовні, найближчі до центру
        /// місця заповнюються першими (щільне ядро). Бракує фасаду — нова вулиця туди, де найбільше вільної землі.
        /// Північ і гори — розріджено (садиби з коморою збоку).
        /// </summary>
        private int AlongRoads(Village v, int n, System.Random rng, int stage)
        {
            var st = _st;
            float k = _k;
            Vector2 site = v.plaza;
            float rv = v.rv;
            var pf = Profile();
            bool sparse = pf.sparse;
            float setback = pf.setback;
            float reach = rv * pf.reach;
            float gapAlong = pf.gap;
            var m = _map;
            var rows = new List<Row>();
            var done = new HashSet<RoadLine>();
            int placed = 0;

            void AddRows()
            {
                foreach (var line in _roads.lines)
                {
                    if (line.cls == RoadClass.Path || done.Contains(line)) continue;
                    bool fromPlaza = (line.pts[0] - site).magnitude <= rv * 0.6f;
                    if (!fromPlaza && !v.branches.Contains(line)) continue;
                    done.Add(line);
                    var cum = new float[line.pts.Count];
                    for (int i = 1; i < cum.Length; i++) cum[i] = cum[i - 1] + (line.pts[i] - line.pts[i - 1]).magnitude;
                    for (int side = -1; side <= 1; side += 2)
                        rows.Add(new Row { line = line, cum = cum, side = side, s = fromPlaza ? v.plazaR + 1.5f : 2f, last = 2f });
                }
            }

            bool At(Row row, float sv, out Vector2 q, out Vector2 tg)
            {
                q = tg = Vector2.zero;
                var pts = row.line.pts;
                var cum = row.cum;
                if (sv >= cum[cum.Length - 1]) return false;
                int j = 1;
                while (cum[j] < sv) j++;
                float t = (sv - cum[j - 1]) / Mathf.Max(cum[j] - cum[j - 1], 1e-6f);
                q = Vector2.Lerp(pts[j - 1], pts[j], t);
                // Дотична по ширшому відрізку (крок A* дає «сходинки»).
                Vector2 a2 = pts[Mathf.Max(0, j - 4)], b2 = pts[Mathf.Min(pts.Count - 1, j + 3)];
                tg = (b2 - a2).sqrMagnitude > 1e-6f ? (b2 - a2).normalized : Vector2.up;
                return true;
            }

            int expand = 0, empty = 0, lastPlaced = 0;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                AddRows();
                while (placed < n)
                {
                    Row best = null;
                    float bd = float.MaxValue;
                    Vector2 bq = default, btg = default;
                    foreach (var row in rows)
                    {
                        if (!At(row, row.s, out Vector2 q, out Vector2 tg)) continue;
                        float d = (q - site).magnitude;
                        if (d > reach) { row.last = row.s; row.s = 1e18f; continue; }
                        if (d < bd) { bd = d; best = row; bq = q; btg = tg; }
                    }
                    if (best == null) break;
                    Vector2 perp = new Vector2(-btg.y * best.side, btg.x * best.side);
                    string id = PickHouse(rng, stage, out string early, out int up);
                    GetSize(id, out float w, out float dep);
                    Vector2 pos = bq + perp * (setback + dep * 0.5f + rng.Range(0f, pf.jit));
                    Vector2 front = -perp;
                    float yaw = Yaw(front) + rng.Range(-pf.yaw, pf.yaw);
                    if (TryPlace(id, pos, yaw, pf.tgap, 1f, false, PlaceKind.House))
                    {
                        placed++;
                        best.s += w + gapAlong + rng.Range(0f, pf.gapR);
                        _houseDoors.Add(pos + Dir(yaw) * (dep * 0.5f + 0.8f));
                        Record(GrowHouse, early, up, pos, front, _plan.ruins ? 0 : v.placed + placed);
                        // Комора — і в руїнах (та сама розкладка; у руїнах її потім прибирають).
                        float barnP = pf.barnP * Mathf.Clamp((_in.arena - 30f) / 90f, 0.25f, 1f);
                        if (rng.NextDouble() < barnP)
                        {
                            Vector2 bs = sparse ? Rot(front, rng.NextDouble() < 0.5 ? 90f : -90f) : -front;
                            Vector2 bp = pos + bs * (dep * 0.5f + (sparse ? 4.5f : 3f) * k + 1f);
                            if (TryPlace(st.barn, bp, Yaw(front) + (sparse ? 90f : 0f), st.gap * k * 0.5f, 1f, false, PlaceKind.House))
                                Record(GrowBarn, null, 0, bp, front, 0);
                        }
                    }
                    else best.s += 1.5f;
                }
                if (placed >= n) break;
                // Дві нові вулиці поспіль без жодної хати — далі не тягнути (без «волосся» з порожніх провулків).
                empty = placed == lastPlaced && attempt > 0 ? empty + 1 : 0;
                lastPlaced = placed;
                if (empty >= 2) break;

                // Нова вулиця: з майдану або відгалуженням — туди, де найбільше вільної придатної землі.
                Vector2 bo = default, bdir = default;
                float bl = 0f, bsc = -1f;
                bool any = false;
                var origins = new List<Vector2> { site };
                foreach (var line in _roads.lines)
                    if (line.cls != RoadClass.Path && (line.pts[0] - site).magnitude < rv)
                    {
                        origins.Add(line.pts[line.pts.Count / 4]);
                        origins.Add(line.pts[line.pts.Count / 2]);
                    }
                foreach (var o in origins)
                {
                    if ((o - site).magnitude > reach * 0.8f) continue;
                    for (int i = 0; i < 12; i++)
                    {
                        Vector2 d = Rot(Vector2.up, i * 30f + rng.Range(-10f, 10f));
                        float L = reach * pf.newL;
                        float score = 0f;
                        for (int t = 1; t <= 6; t++)
                        {
                            Vector2 q = o + d * (L * t / 6f);
                            int ci = m.Index(q);
                            if (ci < 0) continue;
                            if (m.land[ci] && !_roads.IsRoad(ci) && !_roads.blocked[ci] && (q - site).magnitude < reach) score += 1f;
                            if (_roads.IsRoad(ci) && t > 1) score -= 2f;
                        }
                        score -= (o - site).magnitude / reach;
                        if (score > bsc) { bsc = score; bo = o; bdir = d; bl = L; any = true; }
                    }
                }
                if (!any || bsc < 2f)
                {
                    if (expand >= 2) break;
                    expand++;
                    reach *= 1.3f;                      // тісно — село розростається ширше
                    foreach (var row in rows) if (row.s >= 1e17f) row.s = row.last;
                    continue;
                }
                Vector2 end = bo + bdir * (bl * (0.7f + 0.3f * (float)rng.NextDouble()));
                int before = _roads.lines.Count;
                if (!_roads.Connect(bo, end, RoadClass.Lane, false)) break;
                for (int i = before; i < _roads.lines.Count; i++) v.branches.Add(_roads.lines[i]);
            }
            return placed;
        }

        // ================================================================== поля й вирубка
        // ================================================================== села на літаючих островах
        private sealed class IslandNet
        {
            public int k;
            public SiteMap map;
            public RoadNetwork roads;
            public Vector2 plaza;
        }

        private readonly List<IslandNet> _islandNets = new List<IslandNet>();

        /// <summary>
        /// Хутір або мале село на кожному великому літаючому острові: окрема карта верху острова й своя мережа стежок,
        /// окрема зайнятість (острів і земля під ним не заважають одне одному). Тераформу на острові немає.
        /// </summary>
        private void PlanIslands(bool groundVillage)
        {
            // Є село на землі — хутори на островах з'являються зі стадії «село»; землі немає — острів і є село (з хутора).
            int start = groundVillage ? 1 : 0;
            if (_shape.islands.Length == 0 || _stage < start) return;
            float aTrue = Mathf.Abs(_in.population);
            for (int k = 0; k < _shape.islands.Length; k++)
            {
                var isl = _shape.islands[k];
                // Супутник із мостом — і малий (від 3.5 м) може мати хутір.
                if (isl.detach < 0.5f || isl.radius < (_bridged.Contains(k) ? 3.5f : 7f)) continue;
                var sMap = _map; var sRoads = _roads; var sOcc = _occupied; var sBoxes = _boxes; var sVil = _villages;
                var sRes = _reserved; var sEx = _exclude; var sTall = _tall; var sPG = _placedGlobal; var sB = _buildings;
                var sKD = _keyDoors; var sBig = _bigComps;
                _surf = k;
                try
                {
                    using var _isT = CoraTiming.Measure("Plan.Island (кожен)");
                    var tMap = CoraTiming.Measure("Plan.Island.Raster+Map");
                    PrepareIslandRaster(k);
                    _map = new SiteMap();
                    _map.Build(this, _plan.style == SettlementStyle.Alpine, k);
                    _roads = new RoadNetwork(this, _map);
                    tMap.Dispose();
                    _occupied = new List<Vector3>(); _boxes = new List<Box>(); _villages = new List<Village>();
                    _reserved = new List<Vector3>(); _exclude = new List<Vector3>(); _tall = new List<Vector2>();
                    _placedGlobal = new HashSet<string>(); _buildings = new List<Vector3>(); _keyDoors = new List<Vector2>();
                    _bigComps = new List<int>();

                    float landArea = 0f;
                    for (int i = 0; i < _map.land.Length; i++) if (_map.land[i]) landArea += 1f;
                    landArea *= _map.cell * _map.cell;
                    int cap = Mathf.FloorToInt(landArea * 0.5f / (_st.plot * 0.7f));          // на острові ділянки тісніші
                    // Землі немає (пішла в хмари) — головний острів бере більшу частину села, супутники — хутори.
                    bool mainIsl = isl.baseLift > 0f;
                    // Велика арена — більші межі (×2 на 200 м).
                    float big = Mathf.Clamp(_in.arena / 100f, 1f, 2f);
                    int HFor(int t) => groundVillage
                        ? Mathf.Min(cap, Mathf.Max(2, Mathf.RoundToInt(t * 0.2f) + 1), Mathf.RoundToInt(12 * big))
                        : mainIsl ? Mathf.Min(cap, Mathf.Max(3, Mathf.RoundToInt(t * 0.7f)), Mathf.RoundToInt(18 * big))
                                  : Mathf.Min(cap, Mathf.Max(2, Mathf.RoundToInt(t * 0.15f) + 1), Mathf.RoundToInt(6 * big));
                    int Tg(float x) => groundVillage ? TargetAt(x) : WantAt(x);
                    float RvH(int hh) => Mathf.Min(Mathf.Sqrt(Mathf.Max(hh, 3) * _st.plot / Mathf.PI) * 0.9f + 4f, isl.radius * 0.8f);
                    int hMax = HFor(Tg(1f));
                    if (hMax < 1) continue;
                    var rng = PlanRng.Stream(_in.seed, "island" + k);
                    _absOverride = 1f;
                    // Місце й майдан — під хутір повного розміру (не рухаються при зміні Pop).
                    bool siteOk;
                    Vector2 site;
                    using (CoraTiming.Measure("Plan.Island.Site")) siteOk = FindSite(Mathf.Min(RvH(hMax), isl.radius * 0.5f), rng, false, out site);
                    if (!siteOk) { Note($"island {k}: no site"); continue; }
                    int rec0 = _grow.Count;
                    var v = new Village { site = site, hmax = hMax, rv = RvH(hMax), rvMax = RvH(hMax), main = true, act = start };
                    _villages.Add(v);
                    Core(v);
                    if (!_plan.ruins) TryPlace("prop_well", site, 0f, 0.3f, 1f, false, PlaceKind.Key);
                    var tHouses = CoraTiming.Measure("Plan.Island.Keys+Houses");
                    for (int st = start; st <= _stage; st++)
                    {
                        _absOverride = StageA[st];
                        v.top = HFor(Tg(StageTop(st)));
                        v.rv = RvH(v.top);
                        if (hMax >= 6)
                            foreach (var kd in KeysFor(_plan.style))
                            {
                                if (kd.rule != "hero" || KeyStage(kd.amin) > st || v.keys.Contains(kd.id)) continue;
                                v.keys.Add(kd.id);
                                int kd0 = _keyDoors.Count;
                                if (PlaceKeyRec(v, kd) && _keyDoors.Count > kd0)
                                    _roads.Connect(v.plaza, _keyDoors[_keyDoors.Count - 1], RoadClass.Lane);
                            }
                        v.houses = Mathf.Max(v.placed, st < _stage ? v.top : HFor(Tg(aTrue)));
                        Houses(v, st);
                    }
                    tHouses.Dispose();
                    using (CoraTiming.Measure("Plan.Island.Finish")) FinishSurface(rec0);
                    _islandNets.Add(new IslandNet { k = k, map = _map, roads = _roads, plaza = v.plaza });
                    _plan.villages.Add(new Vector3(v.plaza.x, v.plaza.y, v.rv));
                    if (!_plan.active || (!groundVillage && mainIsl))
                    {
                        // Землі під островами немає — центр поселення на острові.
                        _plan.active = true; _plan.center = v.plaza; Extent = Mathf.Max(Extent, v.rv);
                    }
                    Feature("island_village");
                    Note($"island {k}: houses {v.placed}/{v.want}");
                }
                finally
                {
                    _map = sMap; _roads = sRoads; _occupied = sOcc; _boxes = sBoxes; _villages = sVil;
                    _reserved = sRes; _exclude = sEx; _tall = sTall; _placedGlobal = sPG; _buildings = sB;
                    _keyDoors = sKD; _bigComps = sBig;
                    _surf = -1;
                }
            }
        }

        /// <summary>Клітинки растра над островом: висота плану — верх острова, наземні сліди під ним стерто.</summary>
        private void PrepareIslandRaster(int k)
        {
            var isl = _shape.islands[k];
            float R = isl.radius * 1.3f;
            Vector2 c = new Vector2(isl.center.x, isl.center.y);
            int res = _plan.res;
            int x0 = Mathf.Clamp(Mathf.FloorToInt((c.x - R - _plan.origin.x) / _plan.cell), 0, res - 1);
            int x1 = Mathf.Clamp(Mathf.FloorToInt((c.x + R - _plan.origin.x) / _plan.cell), 0, res - 1);
            int z0 = Mathf.Clamp(Mathf.FloorToInt((c.y - R - _plan.origin.y) / _plan.cell), 0, res - 1);
            int z1 = Mathf.Clamp(Mathf.FloorToInt((c.y + R - _plan.origin.y) / _plan.cell), 0, res - 1);
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                var p = new Vector2(_plan.origin.x + (x + 0.5f) * _plan.cell, _plan.origin.y + (z + 0.5f) * _plan.cell);
                if (!IslandTopOver(p, k, out float top)) continue;
                int i = x + z * res;
                _plan.planY[i] = top;
                _plan.trample[i] = 0f; _plan.road[i] = 0f; _plan.field[i] = 0f; _plan.crop[i] = 0f;
                _plan.built[i] = 0f; _plan.ruin[i] = 0f; _plan.clearing[i] = 0f;
            }
        }

        /// <summary>Село на острові k (для ліфта): майдан.</summary>
        internal bool IslandVillage(int k, out Vector2 plaza)
        {
            foreach (var n in _islandNets) if (n.k == k) { plaza = n.plaza; return true; }
            plaza = default;
            return false;
        }

        /// <summary>Стежка по острову k від a до найближчої стежки села (або до b).</summary>
        internal void IslandPath(int k, Vector2 a, Vector2 b)
        {
            foreach (var n in _islandNets)
            {
                if (n.k != k) continue;
                int was = _surf;
                _surf = k;
                try
                {
                    if (n.roads.AStar(a, b, _tmpPts, out _, true, 6000)) n.roads.Commit(_tmpPts, RoadClass.Path);
                }
                finally { _surf = was; }
                return;
            }
        }

        /// <summary>
        /// Пояс полів за забудовою великого живого села: смуги вздовж горизонталі кварталами (сусідні смуги — першими),
        /// кожна смуга — своя культура (рілля, сходи, стигле збіжжя, сінокіс). Поля займають місце (Box), ліс туди не росте.
        /// </summary>
        private static readonly float[] s_FieldLen = { 0.75f, 0.55f, 0.4f };

        private void PlanFields()
        {
            if (_plan.ruins) return;
            var style = _plan.style;
            if (style != SettlementStyle.European && style != SettlementStyle.North && style != SettlementStyle.Tropic) return;
            var m = _map;
            float k = _k;
            int instanced = 0;
            for (int vi = 0; vi < _villages.Count; vi++)
            {
                var v = _villages[vi];
                if (!v.active || v.fieldHouses < 0) continue;
                int hv = v.fieldHouses > 0 ? v.fieldHouses : v.placed;
                if (hv < 8) continue;
                var rng = PlanRng.Stream(_in.seed, "fields" + vi);
                Vector2 site = v.plaza;
                float ext = v.rv * 0.6f;
                if (v.fieldExt > 0f) ext = v.fieldExt;              // межа села на початку стадії (поля в межах стадії не рухаються)
                else
                    foreach (var b in _buildings)
                    {
                        float dd = (new Vector2(b.x, b.y) - site).magnitude;
                        if (dd < v.rv * 2.5f) ext = Mathf.Max(ext, dd);
                    }
                Vector2 d = Contour(site);
                Vector2 sd = new Vector2(-d.y, d.x);
                bool paddy = style == SettlementStyle.Tropic;          // тропіки — рисові чеки-тераси
                float Wf = paddy ? 4f * k + 2f : 5f * k + 2f;
                // Nature: +1 — полів мало (природа підступає), 0 — удвічі більше, ніж раніше, −1 — у 3.5 раза; при −1
                // поля сягають далі й заходять у проміжки між садибами.
                float nat = Mathf.Clamp(_in.nature, -1f, 1f);
                float factor = nat >= 0f ? Mathf.Lerp(2f, 0.5f, nat) : Mathf.Lerp(2f, 3.5f, -nat);
                float reachF = (40f + 60f * Mathf.Max(0f, -nat)) * k;
                float inner = 0.75f - 0.4f * Mathf.Max(0f, -nat);
                var cands = new List<(float s, Vector2 c, float hl)>();
                for (int i = -18; i <= 18; i++)
                {
                    float shift = (float)rng.NextDouble();
                    float Lrow = paddy ? rng.Range(10f, 16f) * k + 3f : rng.Range(14f, 22f) * k + 4f;
                    for (int j = -24; j <= 24; j++)          // крок — третина смуги: кандидати перекриваються, зайве відсіє BoxFree
                    {
                        Vector2 c = site + sd * (i * (Wf + 0.7f)) + d * ((j / 3f + shift) * (Lrow + 1.2f));
                        float dd = (c - site).magnitude;
                        if (dd < ext * inner || dd > ext + reachF) continue;
                        cands.Add((dd + rng.Range(0f, 4f), c, Lrow * 0.5f));
                    }
                }
                int want = Mathf.RoundToInt((hv / 2 + 2) * factor), got = 0;
                int shrinkTries = 40;                                         // ліміт спроб зменшення (FieldFits недешевий)
                var acc = new List<(Vector2 c, float hl)>();
                while (got < want && cands.Count > 0)
                {
                    // Спершу — сусідні смуги вже прийнятих (поле росте кварталом), далі — найближчі до села.
                    int bi = 0; float bsc = float.MaxValue;
                    for (int idx = 0; idx < cands.Count; idx++)
                    {
                        var cd = cands[idx];
                        bool adj = false;
                        foreach (var q in acc)
                        {
                            float du = Mathf.Abs(Vector2.Dot(cd.c - q.c, d)), dv = Mathf.Abs(Vector2.Dot(cd.c - q.c, sd));
                            if ((Mathf.Abs(dv - (Wf + 0.7f)) < 0.5f && du < cd.hl + q.hl) || (dv < 0.5f && du < cd.hl + q.hl + 2f)) { adj = true; break; }
                        }
                        float sc = cd.s - (adj ? 25f : 0f);
                        if (sc < bsc) { bsc = sc; bi = idx; }
                    }
                    var pick = cands[bi];
                    cands.RemoveAt(bi);
                    // Смуга масштабується в обидві координати: якщо повна не влазить (край гори, круча, вода, дорога) —
                    // пробуємо коротшу (притиснуту до одного чи другого кінця, щоб ряд лишався рівним), далі — й вужчу.
                    // Рисовий чек на схилі так «обрізається» по межі гори, а не зникає.
                    float wNow = Wf * (paddy ? Mathf.Lerp(0.85f, 1.1f, (float)rng.NextDouble()) : 1f);
                    float hlNow = pick.hl;
                    Vector2 cNow = pick.c;
                    bool fits = FieldFits(cNow, d, sd, hlNow, wNow, paddy);
                    if (!fits && shrinkTries > 0)
                    {
                        shrinkTries--;
                        float minHl = (paddy ? 3f : 4f) * k;
                        foreach (float ls in s_FieldLen)
                        {
                            float hl2 = pick.hl * ls;
                            if (hl2 < minHl) break;
                            for (int sgn = 0; sgn < 3 && !fits; sgn++)
                            {
                                float off = sgn == 0 ? 0f : (sgn == 1 ? 1f : -1f) * (pick.hl - hl2);
                                Vector2 c2 = pick.c + d * off;
                                if (FieldFits(c2, d, sd, hl2, wNow, paddy)) { fits = true; cNow = c2; hlNow = hl2; }
                                else if (paddy && FieldFits(c2, d, sd, hl2, wNow * 0.7f, paddy)) { fits = true; cNow = c2; hlNow = hl2; wNow *= 0.7f; }
                            }
                            if (fits) break;
                        }
                    }
                    if (!fits) continue;
                    var box = new Box { c = cNow, f = d, hl = hlNow, hw = wNow * 0.5f };
                    _boxes.Add(box);
                    acc.Add((cNow, hlNow));
                    got++;
                    if (paddy)
                    {
                        bool plantsR = instanced < 8;
                        if (plantsR) instanced++;
                        Paddy(cNow, d, hlNow, wNow * 0.5f, plantsR, rng);
                        continue;
                    }
                    // Культура смуги.
                    double r = rng.NextDouble();
                    float code = r < 0.25 ? 0.25f : r < 0.5 ? 0.5f : r < 0.85 ? 0.75f : 1f;
                    bool plants = code == 0.75f && instanced < 6;
                    if (plants) instanced++;
                    FieldStrip(cNow, d, hlNow, wNow * 0.5f, code, plants ? "crop_wheat" : null, rng);
                }
                if (got > 0) Feature("fields");
            }
        }

        /// <summary>
        /// Чи влазить смуга поля. Перевіряємо ВЕСЬ слід (з запасом ~1 м) щільною сіткою, а не 15 точками —
        /// інакше отвір печери чи урвище між замірами пропускались, і поле лягало над печерою або на кручу.
        /// Звичайна смуга — лише полого (кожна точка ≤ ~24°, у середньому ≤ ~17°, жодного уступу між сусідніми замірами);
        /// рисовий чек — тераса, тож схил до ~31°, але перепад висот у межах ±1.1 м.
        /// </summary>
        private bool FieldFits(Vector2 c, Vector2 d, Vector2 sd, float hl, float Wf, bool paddy)
        {
            var m = _map;
            float hw = Wf * 0.5f;
            float step = Mathf.Clamp(m.cell, 0.75f, 1.5f);
            float maxSlope = paddy ? 0.6f : 0.45f;
            float maxJump = (paddy ? 0.75f : 0.55f) * step;          // уступ між сусідніми замірами (урвище, край тераси)
            float hmin = float.MaxValue, hmax = float.MinValue, slopeSum = 0f;
            int cnt = 0;
            int nu = Mathf.CeilToInt((hl + 1f) * 2f / step), nv = Mathf.CeilToInt((hw + 1f) * 2f / step);
            float[] prevRow = new float[nu + 1];
            for (int jv = 0; jv <= nv; jv++)
            {
                float v = -hw - 1f + jv * (hw + 1f) * 2f / nv;
                float prevH = 0f;
                for (int iu = 0; iu <= nu; iu++)
                {
                    float u = -hl - 1f + iu * (hl + 1f) * 2f / nu;
                    Vector2 q = c + d * u + sd * v;
                    int i = m.Index(q);
                    if (i < 0 || m.hole[i] || m.hdist[i] < 2.5f) return false;          // печера (отвір) — і поруч теж ні
                    bool core = Mathf.Abs(u) <= hl && Mathf.Abs(v) <= hw;
                    float h = H(q);
                    if (core)
                    {
                        if (_roads.IsRoad(i) || _roads.blocked[i]) return false;
                        if (h < W(q) + 0.4f) return false;
                        if (m.slope[i] > maxSlope) return false;
                        slopeSum += m.slope[i]; cnt++;
                        hmin = Mathf.Min(hmin, h); hmax = Mathf.Max(hmax, h);
                    }
                    if (iu > 0 && Mathf.Abs(h - prevH) > maxJump) return false;
                    if (jv > 0 && Mathf.Abs(h - prevRow[iu]) > maxJump) return false;
                    prevH = h; prevRow[iu] = h;
                }
            }
            if (cnt == 0) return false;
            if (paddy) { if (hmax - hmin > 2.2f) return false; }
            else
            {
                if (slopeSum / cnt > 0.3f) return false;
                if (hmax - hmin > 0.4f * Mathf.Max(hl, hw) + 0.6f) return false;
            }
            return BoxFree(new Box { c = c, f = d, hl = hl, hw = hw }, 0.5f);
        }

        /// <summary>
        /// Рисовий чек: рівна тераса на середній висоті смуги (на схилі — зріз і насип, між сусідніми — сходинка),
        /// вода трохи коротша за терасу (краї — валиком), спокійна, без піни, і, для частини чеків, — рядки рису.
        /// </summary>
        private void Paddy(Vector2 c, Vector2 d, float hl, float hw, bool plants, System.Random rng)
        {
            Vector2 side = new Vector2(-d.y, d.x);
            float sum = 0f; int cnt = 0;
            for (int a = -2; a <= 2; a++)
            for (int b = -1; b <= 1; b++) { sum += H(c + d * (hl * a * 0.5f) + side * (hw * b)); cnt++; }
            float level = sum / cnt;
            // Рівна тераса; вода трохи вище дна — краї чека виходять із води валиком.
            PaintFlat(c, d, hl + 0.3f, hw + 0.3f, level, 1.4f, 1f);
            AddStub(new PlacedStub
            {
                kind = StubKind.WaterSheet, a = new Vector3(c.x, level + 0.07f, c.y),
                size = (hl - 0.25f) * 2f, param = (hw - 0.25f) * 2f, yaw = Yaw(d), seed = rng.Next(),
            });
            float angle01 = Mathf.Repeat(Mathf.Atan2(d.y, d.x), Mathf.PI) / Mathf.PI;
            _fieldStrips.Add((c, d, hl, hw, true));
            PaintOriented(c, d, hl, hw, (i, w) => { _plan.field[i] = 1f; _plan.fieldDir[i] = angle01; _plan.crop[i] = 0.5f; });
            PaintOriented(c, d, hl + 3f * _k, hw + 3f * _k, (i, w) => _plan.clearing[i] = Mathf.Max(_plan.clearing[i], 0.85f));
            if (plants)
            {
                int budget = 300;
                for (float v = -hw + 0.5f; v < hw - 0.3f && budget > 0; v += 0.8f)
                for (float u = -hl + 0.5f; u < hl - 0.3f && budget > 0; u += 0.7f)
                {
                    Vector2 q = c + d * u + side * v + new Vector2((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f) * 0.12f;
                    AddNatureAt("crop_rice", new Vector3(q.x, level + 0.02f, q.y), (float)rng.NextDouble() * 360f, Mathf.Lerp(0.85f, 1.1f, (float)rng.NextDouble()), true);
                    budget--;
                }
            }
            Feature("rice_paddies");
        }

        /// <summary>Смуга поля в растр (культура, напрям борозен, без дерев) і, для частини стиглих смуг, — рослини.</summary>
        private void FieldStrip(Vector2 c, Vector2 d, float hl, float hw, float code, string plant, System.Random rng)
        {
            float angle01 = Mathf.Repeat(Mathf.Atan2(d.y, d.x), Mathf.PI) / Mathf.PI;
            _fieldStrips.Add((c, d, hl, hw, false));
            PaintOriented(c, d, hl, hw, (i, w) => { _plan.field[i] = 1f; _plan.fieldDir[i] = angle01; _plan.crop[i] = code; });
            // Межа довкола — без лісу (лука), ширша за саму смугу.
            PaintOriented(c, d, hl + 3f * _k, hw + 3f * _k, (i, w) => _plan.clearing[i] = Mathf.Max(_plan.clearing[i], 0.85f));
            if (plant == null) return;
            Vector2 side = new Vector2(-d.y, d.x);
            int budget = 360;
            for (float v = -hw + 0.4f; v < hw && budget > 0; v += 0.9f)
            for (float u = -hl + 0.4f; u < hl && budget > 0; u += 0.75f)
            {
                Vector2 q = c + d * u + side * v + new Vector2((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f) * 0.15f;
                AddNature(plant, q, (float)rng.NextDouble() * 360f, Mathf.Lerp(0.85f, 1.1f, (float)rng.NextDouble()));
                budget--;
            }
        }

        /// <summary>Вирубка за формою поселення: навколо кожної будівлі й уздовж доріг, а не одним колом.</summary>
        private void ClearAroundBuildings(float a)
        {
            if (_plan.ruins) return;
            float belt = (8f + 10f * a) * _k;
            foreach (var b in _buildings)
            {
                Vector2 c = new Vector2(b.x, b.y);
                PaintRing(_plan.clearing, c, b.z + 3f * _k, b.z + 3f * _k + belt);
            }
            foreach (var v in _villages) PaintRing(_plan.clearing, v.plaza, v.plazaR + 2f, v.plazaR + 2f + belt);
            Belts(a);
        }

        /// <summary>
        /// Пояси за формою села: за полями — вигони з нерівним узліссям (шум по краю вирубки), «язики» лісу вздовж
        /// круч і берегів струмків (там вирубка слабне), у горах — пасовища вище по схилу від села.
        /// </summary>
        private void Belts(float a)
        {
            var cl = _plan.clearing;
            float ox = (_in.seed % 911) * 0.37f + 5.1f, oz = (_in.seed % 577) * 0.53f + 1.7f;
            // Гірські пасовища: над кожним селом, уздовж схилу вгору.
            var pastures = new List<Vector3>();
            if (_plan.style == SettlementStyle.Alpine)
                foreach (var v in _villages)
                {
                    Vector2 g = Gradient(v.plaza);
                    if (g.sqrMagnitude < 1e-4f) continue;
                    Vector2 up = g.normalized;
                    pastures.Add(new Vector3(v.plaza.x + up.x * (v.rv + 10f * _k), v.plaza.y + up.y * (v.rv + 10f * _k), v.rv * 0.9f + 4f));
                }
            ForCells(new Vector2(-_half, -_half), new Vector2(_half, _half), (i, p) =>
            {
                float c = cl[i];
                foreach (var pa in pastures)
                {
                    float d = (p - new Vector2(pa.x, pa.y)).magnitude / pa.z;
                    if (d < 1f) c = Mathf.Max(c, Mathf.SmoothStep(0f, 1f, 1f - d) * 0.85f);
                }
                if (c <= 0f || c >= 0.97f) { cl[i] = c; return; }
                // Нерівний край узлісся.
                float n = Mathf.PerlinNoise(p.x * 0.06f + ox, p.y * 0.06f + oz) * 0.7f + Mathf.PerlinNoise(p.x * 0.17f + oz, p.y * 0.17f + ox) * 0.3f;
                c = Mathf.Clamp01(c + (n - 0.5f) * 0.7f);
                // «Язики» лісу: у зовнішній частині поясу на кручах і біля води вирубка слабне.
                if (c < 0.85f)
                {
                    float h = HFast(p);
                    float gx = HFast(p + new Vector2(1.5f, 0f)) - HFast(p - new Vector2(1.5f, 0f));
                    float gz = HFast(p + new Vector2(0f, 1.5f)) - HFast(p - new Vector2(0f, 1.5f));
                    float slope = Mathf.Sqrt(gx * gx + gz * gz) / 3f;
                    float w = WFast(p);
                    float bank = w > -1e5f && h > w ? 1f - Mathf.SmoothStep(0f, 1f, (h - w - 0.6f) / 0.8f) : 0f;
                    c *= Mathf.Lerp(1f, 0.4f, Mathf.SmoothStep(0f, 1f, (slope - 0.4f) / 0.2f));   // плавно, без різкої межі
                    c *= Mathf.Lerp(1f, 0.5f, bank);
                }
                cl[i] = c;
            });
        }

        // ================================================================== дороги в растр
        /// <summary>Згладити полілінії мережі (RDP + Chaikin) і намалювати: витоптаність, клас покриття, вирівнювання.</summary>
        private void PaintRoads()
        {
            if (_roads != null) PaintNetwork(_roads, _map);
            foreach (var n in _islandNets)
            {
                _surf = n.k;
                bool cave = n.k == CaveSurf;
                if (cave) _plan.SwapCave();   // печерні стежки — у свій растр
                try { PaintNetwork(n.roads, n.map); }
                finally { if (cave) _plan.SwapCave(); _surf = -1; }
            }
        }

        private void PaintNetwork(RoadNetwork roads, SiteMap map)
        {
            bool ruins = _plan.ruins;
            float a = Abs;
            foreach (var line in roads.lines)
            {
                float width, grade, flat, trample;
                switch (line.cls)
                {
                    case RoadClass.Trunk:
                        width = 3f * _k + 0.6f; grade = a >= 0.75f && _plan.style != SettlementStyle.Arctic ? 1f : 0.6f; flat = 1f; trample = 0.9f; break;
                    case RoadClass.Lane:
                        width = 2.2f * _k + 0.3f; grade = 0.45f; flat = 0.85f; trample = 0.8f; break;
                    default:
                        width = 1.1f * _k + 0.3f; grade = 0.25f; flat = 0.3f; trample = 0.6f; break;
                }
                if (ruins) { trample *= 0.15f; grade = 0f; flat *= 0.35f; }
                var pts = Simplify(line.pts, map.cell * 0.75f);
                pts = Chaikin(Chaikin(pts));
                // Магістраль і вулиця: поверхня по всій ширині — у площину дороги, з укосами; стежка — по рельєфу.
                bool big = line.cls != RoadClass.Path;
                PolylineFeature(pts, width, grade, flat, trample, big ? (line.cls == RoadClass.Trunk ? 2.5f : 1.8f) : 1.5f, big, big ? 4f : 2.5f);
                Color col = line.cls == RoadClass.Trunk ? new Color(0.55f, 0.35f, 0.15f) : line.cls == RoadClass.Lane ? new Color(0.75f, 0.55f, 0.3f) : new Color(0.85f, 0.75f, 0.55f);
                for (int i = 0; i + 1 < pts.Count; i++)
                    DebugLine(new Vector3(pts[i].x, H(pts[i]) + 0.3f, pts[i].y), new Vector3(pts[i + 1].x, H(pts[i + 1]) + 0.3f, pts[i + 1].y), col);
            }
        }

        private static List<Vector2> Simplify(List<Vector2> pts, float eps)
        {
            if (pts.Count < 3) return new List<Vector2>(pts);
            var keep = new bool[pts.Count];
            keep[0] = keep[pts.Count - 1] = true;
            var stack = new Stack<(int, int)>();
            stack.Push((0, pts.Count - 1));
            while (stack.Count > 0)
            {
                var (i0, i1) = stack.Pop();
                float dmax = 0f; int idx = -1;
                for (int i = i0 + 1; i < i1; i++)
                {
                    float d = DistToSegment(pts[i], pts[i0], pts[i1]);
                    if (d > dmax) { dmax = d; idx = i; }
                }
                if (idx >= 0 && dmax > eps) { keep[idx] = true; stack.Push((i0, idx)); stack.Push((idx, i1)); }
            }
            var res = new List<Vector2>();
            for (int i = 0; i < pts.Count; i++) if (keep[i]) res.Add(pts[i]);
            return res;
        }

        private static List<Vector2> Chaikin(List<Vector2> pts)
        {
            if (pts.Count < 3) return pts;
            var res = new List<Vector2>(pts.Count * 2) { pts[0] };
            for (int i = 0; i < pts.Count - 1; i++)
            {
                Vector2 a = pts[i], b = pts[i + 1];
                if (i > 0) res.Add(Vector2.Lerp(a, b, 0.25f));
                if (i < pts.Count - 2) res.Add(Vector2.Lerp(a, b, 0.75f));
            }
            res.Add(pts[pts.Count - 1]);
            return res;
        }

        /// <summary>
        /// Дорога-полілінія: висота вздовж дуги згладжується (~2.5 м), поперечний профіль рівний;
        /// витоптаність і клас покриття — за відстанню до осі.
        /// </summary>
        /// <param name="maxDelta">Найбільший зріз / насип під дорогою, м.</param>
        /// <param name="plane">Повна вага по всій ширині (дорога лежить у своїй площині) і укоси за перепадом.</param>
        /// <param name="window">Згладжування висоти вздовж дороги, м.</param>
        private void PolylineFeature(List<Vector2> pts, float width, float grade, float flat, float trample, float maxDelta, bool plane, float window)
        {
            int n = pts.Count;
            if (n < 2) return;
            // Висоти у вершинах (вершини після Chaikin щільні) і згладжування по довжині дуги.
            var cum = new float[n];
            var hs = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (i > 0) cum[i] = cum[i - 1] + (pts[i] - pts[i - 1]).magnitude;
                hs[i] = H(pts[i]);
            }
            var tmp = new float[n];
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < n; i++)
                {
                    float sum = 0f, wsum = 0f;
                    for (int j = i; j >= 0 && cum[i] - cum[j] <= window; j--) { sum += hs[j]; wsum += 1f; }
                    for (int j = i + 1; j < n && cum[j] - cum[i] <= window; j++) { sum += hs[j]; wsum += 1f; }
                    tmp[i] = sum / wsum;
                }
                System.Array.Copy(tmp, hs, n);
            }

            float half = width * 0.5f;
            float paintReach = half + 1.2f;
            // Укіс тим ширший, чим більший перепад (до ~3.5 м з кожного боку).
            float reach = plane ? half + 0.8f + 1.1f * maxDelta : paintReach;
            const float soft = 0.5f;
            for (int s = 0; s < n - 1; s++)
            {
                Vector2 a = pts[s], b = pts[s + 1];
                Vector2 ab = b - a;
                float len2 = ab.sqrMagnitude;
                if (len2 < 1e-6f) continue;
                Vector2 lo = Vector2.Min(a, b) - Vector2.one * reach, hi = Vector2.Max(a, b) + Vector2.one * reach;
                float ha = hs[s], hb = hs[s + 1];
                ForCells(lo, hi, (i, c) =>
                {
                    float t = Mathf.Clamp01(Vector2.Dot(c - a, ab) / len2);
                    float dist = (a + ab * t - c).magnitude;
                    if (dist > reach) return;
                    float prof = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(half * 0.6f, paintReach, dist));
                    if (dist <= paintReach)
                    {
                        float wTr = 1f - Mathf.Clamp01((dist - half * (1f - soft)) / (half * soft + 0.25f));
                        if (wTr > 0f) _plan.trample[i] = Mathf.Max(_plan.trample[i], trample * wTr);
                        if (grade > 0f) _plan.road[i] = Mathf.Max(_plan.road[i], grade * Mathf.Clamp01(prof * 1.3f));
                    }
                    if (flat > 0f)
                    {
                        float target = Mathf.Lerp(ha, hb, t);
                        float h0 = _plan.planY[i];
                        float dh = Mathf.Abs(target - h0);
                        // Не біля води (дорога не насипає дамбу в озеро) і не більше дозволеного зрізу / насипу.
                        if (dh < maxDelta && target > W(c) + 0.15f)
                        {
                            float w;
                            if (plane)
                            {
                                // По всій ширині — повна вага (поперечного нахилу немає); за краєм — укіс за перепадом.
                                float shoulder = Mathf.Clamp(0.8f + 1.1f * dh, 0.8f, reach - half);
                                w = dist <= half ? 1f : 1f - Mathf.SmoothStep(0f, 1f, (dist - half) / shoulder);
                            }
                            else w = prof;
                            if (w > 0f) AddFlat(i, target, flat * w);
                        }
                    }
                });
            }
        }
    }
}

using System.Collections.Generic;
using Cora.Shape;
using Unity.Mathematics;
using Cora.Meshing;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Збірні споруди з модулів (шар плану після поселення):
    /// пірси (початок → секції → кінець, поки глибина дозволяє палі), ліфт острова,
    /// входи в шахти (у печеру або в скелю). Мости тепер ставить мережа доріг (RoadNetwork + BridgeBuilder),
    /// маяк — планувальник поселення разом з іншими ключовими об'єктами.
    /// Модулі стикуються за габаритами з каталогу: довжина = розмір по X простору імпорту, напрямок — бік,
    /// у який модель тягнеться від pivot. Pivot модуля — стик із сусіднім модулем, на рівні настилу.
    /// Кожна споруда має власний потік випадковості — нові споруди не зсувають інші.
    /// </summary>
    public sealed class AssemblyPlanner : IPlanLayer
    {
        public PlanStage Stage => PlanStage.AfterSettlement;

        // Заміряні з FBX значення — поки моделей немає в каталозі.
        private const float PierPileDepth = 5.5f;    // палі пірса ~5.7 м

        private SettlementPlanner _c;
        private SettlementPlan _plan;
        private int _seed;
        private readonly List<Vector2> _taken = new List<Vector2>();   // місця споруд (щоб не злипались)
        private bool _seaPier;

        public void Apply(SettlementPlanner ctx)
        {
            _c = ctx;
            _plan = ctx._plan;
            _seed = ctx._in.seed;
            _taken.Clear();
            using (CoraTiming.Measure("Plan.Assembly.CaveCrystals")) CaveCrystals();
            if (!_plan.active) return;
            // Пірси, спуски, берег, ліфт, шахта — лише для села на землі. Коли земля пішла в хмари (поселення лише на
            // островах), раніше тут кожен кандидат берега шукав шлях до майдану на острові по всій карті — ~9 с плану.
            if (!_c._groundActive) { using (CoraTiming.Measure("Plan.Assembly.CaveShrine")) CaveShrine(); return; }

            _seaPier = false;
            using (CoraTiming.Measure("Plan.Assembly.Piers")) Piers();
            using (CoraTiming.Measure("Plan.Assembly.Descent")) Descent();
            using (CoraTiming.Measure("Plan.Assembly.Coast")) Coast();
            using (CoraTiming.Measure("Plan.Assembly.Lift")) Lift();
            using (CoraTiming.Measure("Plan.Assembly.Mines")) Mines();
            using (CoraTiming.Measure("Plan.Assembly.CaveShrine")) CaveShrine();
        }

        // ================================================================== пірси
        private void Piers()
        {
            if (_c._waterY < -1e5f) return;
            float a = _c.Abs;
            if (a < 0.2f) return;   // стоянка без пірса
            var rng = PlanRng.Stream(_seed, "piers");
            int want = a < 0.5f ? 1 : a < 0.8f ? 2 : 3;
            if (_plan.ruins) want = a > 0.6f ? 2 : 1;
            if (_plan.style == SettlementStyle.Desert || _plan.style == SettlementStyle.Arctic) want = Mathf.Min(want, 1);

            int built = 0;
            // Гавань села (дорога до неї вже прокладена під час планування доріг) — перший і головний пірс.
            if (_c._hasHarbor && BuildPier(_c._harborShore, _c._harborDir, rng, float.MaxValue, true))
            {
                built++;
                _seaPier = true;
            }
            var cands = ShoreCandidates(0.15f, 1.2f, _c.Extent + 18f * _c._k + 6f, 4f);
            cands.Sort((x, y) => y.score.CompareTo(x.score));
            var usedBodies = new List<float>();
            foreach (var cand in cands)
            {
                if (built >= want) break;
                if (Near(cand.p, 12f * Mathf.Max(_c._k, 0.6f))) continue;
                if (!GentleAccess(cand.p, cand.dir)) continue;          // під скелею / без пологого спуску — пірса не ставимо
                // Мала водойма — один короткий пірс (або жодного для калюжі).
                float area = WaterArea(cand.p + cand.dir * 3f);
                bool sea = _c._shape.sea > 0.5f && area > 0.25f * _c._in.arena * _c._in.arena;
                if (!sea && area < 60f) continue;
                if (!sea && area < 600f && usedBodies.Contains(area)) continue;
                if (BuildPier(cand.p, cand.dir, rng, sea ? float.MaxValue : Mathf.Sqrt(area) * 0.2f)) { built++; usedBodies.Add(area); if (sea) _seaPier = true; }
            }
        }

        /// <summary>
        /// Хоча б один спуск до моря зі стежкою: якщо пірса на морі немає (скелі, руїни, мале село) —
        /// полога ділянка берега (не скеля: ухил ≤ ~0.35), найближча до села, і стежка до неї.
        /// </summary>
        private void Descent()
        {
            if (_seaPier || _c._shape.sea < 0.5f || _c._waterY < -1e5f || _c.Abs < 0.03f) return;
            var cands = ShoreCandidates(0.15f, 1.2f, _c._half * 1.5f, 4f);
            // Найближча до села придатна точка: сортуємо за відстанню й беремо першу, що пройде перевірки
            // (дорога перевірка доступу — після дешевих; невдалі пошуки шляху запам'ятовує мережа доріг).
            cands.Sort((x, y) => (x.p - _plan.center).sqrMagnitude.CompareTo((y.p - _plan.center).sqrMagnitude));
            bool found = false;
            Vector2 bp = Vector2.zero, bd = Vector2.zero;
            foreach (var cd in cands)
            {
                if (Grad(cd.p, 1.5f).magnitude > 0.35f) continue;            // скеля — не спуск
                if (WaterArea(cd.p + cd.dir * 3f) < 0.25f * _c._in.arena * _c._in.arena) continue;   // не калюжа — море
                if (!GentleAccess(cd.p, cd.dir)) continue;
                bp = cd.p; bd = cd.dir; found = true;
                break;
            }
            if (!found) { _c.Note("descent: none"); return; }
            var rng = PlanRng.Stream(_seed, "descent");
            _c.Path(bp, _plan.center, 1.1f * _c._k + 0.3f, 0.5f, rng);
            _c.PaintDisk(_plan.trample, bp + bd * 0.5f, 1.6f, 0.45f, 0.6f);   // витоптаний вихід до води
            _c.Feature("sea_descent");
        }

        /// <summary>
        /// Пологий доступ до води: вглиб суходолу (проти напрямку до води) земля піднімається не крутіше ~1:2.5 і без уступу
        /// на 12 м; це не скелястий берег (маска скель); і від цієї точки стежка справді дістається села мережею доріг.
        /// Так пірси й спуски не з'являються на вузькій смужці під скелею.
        /// </summary>
        private bool GentleAccess(Vector2 p, Vector2 toWater)
        {
            var shape = _c._shape;
            if (shape.cliffHeight > 0.01f && shape.CliffMask(new float2(p.x, p.y)) > 0.3f) return false;
            float h0 = _c.H(p), prev = h0;
            for (float d = 1.5f; d <= 12f; d += 1.5f)
            {
                Vector2 q = p - toWater * d;
                if (!Inside(q, 1f)) break;
                float h = _c.H(q);
                if (h - h0 > 0.4f * d + 0.6f || h - prev > 1.2f) return false;
                prev = h;
            }
            if (_c._roads != null && !_c._roads.AStar(p - toWater * 1.5f, _plan.center, null, out _, true, 20000)) return false;
            return true;
        }

        /// <summary>Площа водойми біля точки, м² (за картою місцевості планувальника).</summary>
        private float WaterArea(Vector2 p)
        {
            var m = _c._map;
            if (m == null) return float.MaxValue;
            return m.WaterAreaNear(p, 4f);
        }

        /// <summary>maxLen — найбільша довжина пірса над водою (за розміром водойми): у малому озері пірс короткий.</summary>
        private bool BuildPier(Vector2 shore, Vector2 dir, System.Random rng, float maxLen, bool harbor = false)
        {
            float wl = _c.WFast(shore + dir * 3f);
            if (wl < -1e5f) return false;
            float deckY = wl + 0.55f;

            // Стик початку з першою секцією — там, де земля сходить під воду.
            Vector2 j0 = shore;
            for (int i = 0; i < 24; i++)
            {
                if (_c.H(j0) < wl) break;
                j0 += dir * 0.25f;
            }
            j0 -= dir * 0.4f;
            if (!harbor && Mathf.Abs(_c.H(j0) - deckY) > 1.3f) return false;   // у гавані високий берег уже зрізано спуском

            _c.ModuleSpan("pier_section", 3f, -1f, out float lenS, out float signS);
            _c.ModuleSpan("pier_end", 3f, -1f, out float lenE, out float signE);
            _c.ModuleSpan("pier_start", 1.9f, 1f, out float lenStart, out float signStart);

            // Мале містечко на морі (Pop ≥ 0.9) — великий пірс: довший, з Т-подібним кінцем, 2–3 човни, вантаж на настилі.
            bool big = !_plan.ruins && _c.Abs >= 0.9f && maxLen == float.MaxValue;
            // Довжина: за розміром села, а якщо там ще мілко — ще до двох секцій, доки човну не стане глибини.
            int maxSec = _plan.ruins ? 2 : big ? 7 : Mathf.RoundToInt(Mathf.Lerp(2f, 5f, _c.Abs));
            if (maxLen < lenE + 0.3f) return false;                       // замала водойма навіть для кінцевого модуля
            int hardCap = maxLen == float.MaxValue ? maxSec + 2 : Mathf.Min(maxSec, Mathf.FloorToInt((maxLen - lenE) / lenS));
            maxSec = Mathf.Min(maxSec, hardCap);
            float needDepth = big ? 2.4f : 1.6f;
            int n = 0;
            while (n < hardCap)
            {
                Vector2 e = j0 + dir * ((n + 1) * lenS + lenE);
                if (!Inside(e, 1.5f) || wl - _c.H(e) > PierPileDepth) break;
                n++;
                if (n >= maxSec && wl - _c.H(e) >= needDepth) break;
            }
            Vector2 tip = j0 + dir * (n * lenS + lenE);
            float dTip = wl - _c.H(tip);
            if (!Inside(tip, 1f) || dTip < 0.5f || dTip > PierPileDepth) return false;

            float yawS = _c.AxisYaw(dir, signS);
            float yawE = _c.AxisYaw(dir, signE);
            float yawStart = _c.AxisYaw(-dir, signStart);   // початок тягнеться назад, на берег

            _c.PlaceModule("pier_start", new Vector3(j0.x, deckY, j0.y), yawStart);
            for (int k = 0; k < n; k++)
            {
                if (_plan.ruins && rng.Chance(0.4)) continue;   // прогнилі секції
                Vector2 p = j0 + dir * (k * lenS);
                _c.PlaceModule("pier_section", new Vector3(p.x, deckY, p.y), yawS);
            }
            if (!_plan.ruins || rng.Chance(0.5))
            {
                Vector2 p = j0 + dir * (n * lenS);
                _c.PlaceModule("pier_end", new Vector3(p.x, deckY, p.y), yawE);
            }
            Vector2 sideN = new Vector2(-dir.y, dir.x);
            int boats = _plan.ruins ? 0 : big ? 3 + rng.Next(2) : _c.Abs >= 0.3f ? 1 + (_c.Abs >= 0.5f ? 1 : 0) + (_c.Abs >= 0.8f ? 1 : 0) : (rng.Chance(0.7) ? 1 : 0);
            if (big && n >= 2)
            {
                // Т-кінець: бічні секції від передостанньої секції в обидва боки.
                Vector2 tj = j0 + dir * ((n - 0.5f) * lenS);
                for (int sg = -1; sg <= 1; sg += 2)
                {
                    Vector2 armStart = tj + sideN * (sg * 0.85f);
                    Vector2 armEnd = armStart + sideN * (sg * lenS);
                    float dEnd = wl - _c.H(armEnd);
                    if (!Inside(armEnd, 1f) || dEnd < 0.4f || dEnd > PierPileDepth) continue;
                    _c.PlaceModule("pier_section", new Vector3(armStart.x, deckY, armStart.y), _c.AxisYaw(sideN * sg, signS));
                    for (float t = 0f; t <= lenS; t += 1.5f) _c.Occupy(armStart + sideN * (sg * t), 1.1f);
                }
                // Ящики й бочки на настилі (верх настилу — bounds.max.y секції).
                var se = (object)_c._catalog != null ? _c._catalog.Get("pier_section") : null;
                float top = deckY + (se != null && se.parts.Count > 0 ? se.bounds.max.y : 0.1f);
                int cargo = 2 + rng.Next(3);
                for (int k = 0; k < cargo; k++)
                {
                    Vector2 cp = j0 + dir * rng.Range(1f, n * lenS - 0.5f) + sideN * rng.Range(-0.45f, 0.45f);
                    string cid = rng.Chance(0.5) ? "prop_barrel" : "prop_crates";
                    float sc = cid == "prop_barrel" ? 0.55f : 0.5f;
                    float lift = (cid == "prop_barrel" ? 0.78f : 0.13f) * sc;   // бочка — півот у центрі (−0.78…0.78)
                    _c.PlaceModule(cid, new Vector3(cp.x, top + lift, cp.y), rng.Range(0f, 360f), sc);
                }
                _c.Feature("pier_big");
            }
            for (int bi = 0; bi < boats; bi++)
            {
                Vector2 side = sideN * ((bi % 2 == 0) ^ rng.Chance(0.5) ? 1.6f : -1.6f);
                Vector2 bp = j0 + dir * (n * lenS * (big ? 0.3f + 0.25f * bi : 0.45f + 0.3f * bi) + 1f) + side;
                // Біля пірса має бути хоч трохи глибини: мілко — до кінця пірса, по інший бік.
                if (_c._in.seaDry <= 0.5f && wl - _c.H(bp) < 0.5f) bp = j0 + dir * (n * lenS + lenE * 0.5f) - side;
                if (_c._in.seaDry <= 0.5f && wl - _c.H(bp) < 0.5f) continue;
                float boatYaw = SettlementPlanner.Yaw(dir) + rng.Range(-15f, 15f);
                if (_c._in.seaDry > 0.5f)
                {
                    // Висохле море: човен лежить на дні, завалений на бік на 12–20°.
                    float yr = boatYaw * Mathf.Deg2Rad;
                    Vector3 sideW = new Vector3(Mathf.Cos(yr), 0f, -Mathf.Sin(yr)) * (rng.Chance(0.5) ? 1f : -1f);
                    float tilt = rng.Range(12f, 20f) * Mathf.Deg2Rad;
                    Vector3 up = Vector3.up * Mathf.Cos(tilt) + sideW * Mathf.Sin(tilt);
                    _c.PlaceModule("boat_small", new Vector3(bp.x, _c.H(bp) + 0.08f, bp.y), boatYaw, 1f, 0f, up);
                }
                else _c.PlaceModule("boat_small", new Vector3(bp.x, wl, bp.y), boatYaw);   // півот моделі — на ватерлінії
            }

            // Берег під початком — на рівні настилу; стежка до села.
            Vector2 land = j0 - dir * (lenStart * 0.6f);
            _c.PaintFlat(land, dir, lenStart * 0.6f + 0.3f, 1.1f, deckY - 0.12f, 1.6f, 0.9f);
            if (!harbor) _c.Path(j0 - dir * (lenStart + 0.5f), _plan.center, 1.1f * _c._k + 0.3f, 0.55f, rng);   // до гавані дорога вже є
            for (float t = 0f; t <= n * lenS + lenE; t += 2f) _c.Occupy(j0 + dir * t, 1.2f);
            Take(j0);
            _c.Feature(harbor ? "pier_harbor" : "pier");
            _c.DebugLine(new Vector3(j0.x, deckY, j0.y), new Vector3(tip.x, deckY, tip.y), Color.cyan);
            return true;
        }

        // ================================================================== узбережжя
        /// <summary>
        /// Накладка «узбережжя» (море або велике озеро біля села): крайній ряд рибальських хат задом до води, сушарки сіток,
        /// човни на березі, вітрильники на воді, корчі. Руїни — перекинуті човни, вітрильник на мілині з нахилом.
        /// Уламок корабля й скелет кита — зрідка в живому світі (подалі від села), часто в руїнах і на висохлому дні.
        /// Прототип — sim/coast.py (coast_test.py).
        /// </summary>
        private void Coast()
        {
            if (_c._waterY < -1e5f) return;
            float a = _c.Abs;
            var rng = PlanRng.Stream(_seed, "coast");
            bool seaWorld = _c._shape.sea > 0.5f;
            float bigArea = 0.1f * _c._in.arena * _c._in.arena;
            Vector2 center = _plan.center;
            // Узбережжя села: довкола гавані (якщо є) — хати рибалок, човни й сушарки тягнуться до причалу.
            Vector2 focus = _c._hasHarbor ? _c._harborShore : center;
            float nearR = _c.Extent + 20f * Mathf.Max(_c._k, 0.6f);
            if (_c._hasHarbor) nearR = Mathf.Max(nearR, (_c._harborShore - center).magnitude + 15f);
            var near = ShoreCandidates(0.3f, 2f, nearR, 4f);
            near.Sort((x, y) => (x.p - focus).sqrMagnitude.CompareTo((y.p - focus).sqrMagnitude));
            bool BigWater(Vector2 p, Vector2 d) => seaWorld || WaterArea(p + d * 3f) >= Mathf.Max(600f, bigArea);
            var mine = new List<Vector2>();
            bool FarFromMine(Vector2 p, float r) { foreach (var t in mine) if ((t - p).sqrMagnitude < r * r) return false; return true; }
            bool dry = _c._in.seaDry > 0.5f;

            if (!_plan.ruins && a >= 0.3f)
            {
                // ---- рибальські хати
                int want = a < 0.5f ? 1 : a < 0.8f ? 2 : 3, got = 0;
                _c.GetSize("bld_coast_house", out float dw, out float dh);
                foreach (var cd in near)
                {
                    if (got >= want) break;
                    if (!BigWater(cd.p, cd.dir)) continue;
                    Vector2 q = cd.p - cd.dir * (dh * 0.5f + 1.5f);
                    if (!FarFromMine(q, 12f)) continue;
                    // Не над кручею: увесь слід (з запасом під стріху) — на землі біля основи, не на скелі.
                    if (!_c.FootSolid(q, -cd.dir, dh * 0.5f, dw * 0.5f, _c.H(q), 0.8f, 0.9f, 1.8f)) continue;
                    if (!_c.TryPlace("bld_coast_house", q, SettlementPlanner.Yaw(-cd.dir), 2f * _c._k, 1.4f, false, PlaceKind.House)) continue;
                    mine.Add(q); got++;
                    // Сушарка сіток поруч, уздовж берега.
                    Vector2 t = new Vector2(-cd.dir.y, cd.dir.x);
                    Vector2 rq = cd.p - cd.dir * 0.5f + t * (rng.Range(3f, 5f) * (rng.Chance(0.5) ? 1f : -1f));
                    if (_c.Free(rq, 1.4f)) _c.TryPlace("net_rack", rq, SettlementPlanner.ZYaw(t), 0.3f);
                }
                if (got > 0) _c.Feature("coast_houses");

                // ---- човни на березі
                int nb = 2 + (a > 0.5f ? 1 : 0) + (a > 0.8f ? 1 : 0); got = 0;
                foreach (var cd in near)
                {
                    if (got >= nb) break;
                    Vector2 q = cd.p - cd.dir * 0.6f;
                    float h = _c.H(q) - _c.W(q);
                    if (h < 0.25f || h > 1.4f || !FarFromMine(q, 5f) || !_c.Free(q, 1.3f)) continue;
                    _c.PlaceModule("boat_small", new Vector3(q.x, _c.H(q) + 0.05f, q.y), SettlementPlanner.Yaw(cd.dir) + rng.Range(-20f, 20f), 1f, 1.3f,
                                   new Vector3(cd.dir.x * 0.07f, 1f, cd.dir.y * 0.07f).normalized);
                    mine.Add(q); got++;
                }
                // ---- вітрильники на воді
                int ns = 1 + (a >= 0.4f ? 1 : 0) + (a >= 0.7f ? 1 : 0) + (a >= 0.9f ? 1 : 0); got = 0;
                for (int i = 0; i < near.Count && got < ns; i += 3)
                {
                    var cd = near[i];
                    if (!BigWater(cd.p, cd.dir) || (!seaWorld && WaterArea(cd.p + cd.dir * 3f) < 1500f)) continue;
                    foreach (float dd in new[] { 8f, 11f, 14f, 6f })
                    {
                        Vector2 q = cd.p + cd.dir * dd;
                        if (!Inside(q, 4f) || !FarFromMine(q, 9f)) continue;
                        float wl = _c.W(q);
                        if (wl - _c.H(q) < 1.4f) continue;
                        Boat("boat_sail", q, SettlementPlanner.Yaw(new Vector2(-cd.dir.y, cd.dir.x)) + rng.Range(-25f, 25f), wl, 0f, rng);   // півот — на ватерлінії
                        mine.Add(q); got++;
                        break;
                    }
                }
                // ---- корчі на березі
                int drift = rng.Next(3);
                for (int i = 0; i < near.Count && drift > 0; i += 2)
                {
                    Vector2 q = near[i].p;
                    if (!_c.Free(q, 1.4f)) continue;
                    _c.AddNature("driftwood", q, rng.Range(0f, 360f), rng.Range(0.8f, 1.1f));
                    drift--;
                }
            }
            if (_plan.ruins)
            {
                // ---- перекинутий човен на березі й вітрильник на мілині
                foreach (var cd in near)
                {
                    Vector2 q = cd.p - cd.dir * 0.4f;
                    float h = _c.H(q) - _c.W(q);
                    if (h < 0.25f || h > 1.4f || !_c.Free(q, 1.3f)) continue;
                    _c.PlaceModule("boat_small", new Vector3(q.x, _c.H(q) + 0.4f, q.y), rng.Range(0f, 360f), 1f, 1.3f, Vector3.down);
                    mine.Add(q);
                    break;
                }
                foreach (var cd in near)
                {
                    Vector2 q = cd.p + cd.dir * rng.Range(3f, 6f);
                    float dpt = _c.W(q) - _c.H(q);
                    if (dpt < 0.3f || dpt > 1.4f || !Inside(q, 4f) || !FarFromMine(q, 6f)) continue;
                    float yaw = rng.Range(0f, 360f);
                    Vector2 tilt = SettlementPlanner.Rot(Vector2.up, rng.Range(0f, 360f));
                    float t = rng.Range(20f, 30f) * Mathf.Deg2Rad;
                    _c.PlaceModule("boat_sail", new Vector3(q.x, _c.H(q) + 0.15f, q.y), yaw, 1f, 2f, new Vector3(tilt.x * Mathf.Sin(t), Mathf.Cos(t), tilt.y * Mathf.Sin(t)));
                    mine.Add(q);
                    break;
                }
            }

            // ---- спуски в каньйоні: рибальська хата (якщо туди є стежка), човен, сушарка; у руїнах — перекинутий човен на пляжику
            foreach (var bch in _c._beaches)
            {
                Vector2 along = new Vector2(-bch.toWater.y, bch.toWater.x);
                Vector2 boatAt = bch.c + bch.toWater * 2.2f + along * (bch.halfL * 0.5f);
                if (_plan.ruins)
                {
                    if (bch.sand)
                        _c.PlaceModule("boat_small", new Vector3(boatAt.x, bch.y + 0.35f, boatAt.y), rng.Range(0f, 360f), 1f, 1.3f, Vector3.down);
                    continue;
                }
                if (a < 0.3f || !bch.hut) continue;
                bool reach = _c._roads != null && _c._roads.AStar(bch.hutC - bch.toWater * 2f, center, null, out _, true, 20000);
                if (reach)
                {
                    // Хата на своєму майданчику в задньому куті полички, фасадом до води; сушарка — перед нею; стежка нагору до села.
                    _c.PlaceModule("bld_coast_house", new Vector3(bch.hutC.x, bch.hutY, bch.hutC.y), SettlementPlanner.Yaw(bch.toWater), 1f, 4f);
                    _c.GetSize("bld_coast_house", out _, out float hdp);
                    Vector2 rq = bch.hutC + new Vector2(-bch.toWater.y, bch.toWater.x) * (hdp * 0.5f + 1.8f);   // збоку від хати (на тому ж майданчику)
                    _c.PlaceModule("net_rack", new Vector3(rq.x, bch.hutY, rq.y), SettlementPlanner.ZYaw(along), 1f, 1.4f);
                    _c.Path(bch.hutC - bch.toWater * (hdp * 0.5f + 1f), center, 1.1f * _c._k + 0.3f, 0.5f, rng);
                    _c.Feature("canyon_fisher");
                }
                if (bch.sand || reach)
                    _c.PlaceModule("boat_small", new Vector3(boatAt.x, bch.y - 0.1f, boatAt.y), SettlementPlanner.Yaw(bch.toWater) + rng.Range(-20f, 20f), 1f, 1.3f,
                                   new Vector3(bch.toWater.x * 0.07f, 1f, bch.toWater.y * 0.07f).normalized);
            }

            // ---- човни й вітрильники на річці в каньйоні
            RiverBoats(rng, a, mine);

            // ---- уламок корабля й скелет кита
            if (!seaWorld) return;
            var far = ShoreCandidates(0.2f, 1.6f, _c._half * 1.4f, 4f);
            far.Sort((x, y) => (x.p - center).sqrMagnitude.CompareTo((y.p - center).sqrMagnitude));
            float keep = _c.Extent + 10f;
            double pw = dry ? 0.85 : _plan.ruins ? 0.7 : 0.2;
            if (rng.NextDouble() < pw)
            {
                bool done = false;
                var pool = new List<ShoreCand>();
                if (_plan.ruins) pool.AddRange(near);
                pool.AddRange(far);
                for (int i = 0; i < pool.Count && !done; i += 2)
                {
                    var cd = pool[i];
                    foreach (float dd in dry ? new[] { 10f, 6f, 4f } : new[] { 3f, 5f, 7f })
                    {
                        Vector2 q = cd.p + cd.dir * dd;
                        float dpt = _c.W(q) - _c.H(q);
                        bool ok = dry ? dpt > 2f && dpt < 7f : dpt > 0.5f && dpt < 2.6f;
                        if (!ok || !Inside(q, 6f) || !FarFromMine(q, 12f)) continue;
                        if (!_plan.ruins && !dry && (q - center).magnitude < keep) continue;
                        Vector2 td = SettlementPlanner.Rot(Vector2.up, rng.Range(0f, 360f));
                        float t = rng.Range(10f, 20f) * Mathf.Deg2Rad;
                        _c.PlaceModule("wreck_ship", new Vector3(q.x, _c.H(q) - 0.45f, q.y), SettlementPlanner.Yaw(new Vector2(-cd.dir.y, cd.dir.x)) + rng.Range(-30f, 30f),
                                       1f, 4f, new Vector3(td.x * Mathf.Sin(t), Mathf.Cos(t), td.y * Mathf.Sin(t)));
                        mine.Add(q); done = true;
                        _c.Feature("wreck");
                        break;
                    }
                }
            }
            double pwh = dry ? 0.5 : _plan.ruins ? 0.4 : 0.15;
            if (rng.NextDouble() < pwh)
            {
                for (int i = 0; i < far.Count; i += 2)
                {
                    var cd = far[i];
                    float h = _c.H(cd.p) - _c.W(cd.p);
                    if (h < 0.2f || h > 1.2f || !FarFromMine(cd.p, 10f) || !_c.Free(cd.p, 2.6f)) continue;
                    if (!_plan.ruins && (cd.p - center).magnitude < _c.Extent + 8f) continue;
                    _c.PlaceModule("whale_skeleton", new Vector3(cd.p.x, _c.H(cd.p) - 0.1f, cd.p.y),
                                   SettlementPlanner.Yaw(new Vector2(-cd.dir.y, cd.dir.x)) + rng.Range(-40f, 40f), 1f, 2.6f);
                    _c.Feature("whale");
                    break;
                }
            }
        }

        /// <summary>
        /// Човни на річці каньйону (або затопленому морем дні): пришвартовані біля берегів уздовж течії,
        /// на широкій воді — вітрильники посередині. Не в руїнах і не на висохлій воді.
        /// </summary>
        private void RiverBoats(System.Random rng, float a, List<Vector2> mine)
        {
            var s = _c._shape;
            if (s.canyonWeight < 0.3f || s.hasWater < 0.5f || _plan.ruins || a < 0.15f || _c._in.seaDry > 0.5f) return;
            int want = 1 + Mathf.RoundToInt(a * 3f) + (_c._in.arena > 120f ? 1 : 0);
            int wantSail = a >= 0.45f ? 1 + (a >= 0.8f ? 1 : 0) : 0;
            float2 perp = new float2(-s.canyonDir.y, s.canyonDir.x);
            var spots = new List<(Vector2 p, Vector2 along, float wl, float l, float r)>();
            float stepU = 3f / Mathf.Max(s.canyonScaleXY, 0.1f);
            for (float u = -s.canyonHalfLocal * 1.4f; u <= s.canyonHalfLocal * 1.4f; u += stepU)
            {
                float2 ax = s.canyonOffset + s.canyonScaleXY * (u * s.canyonDir + s.Cline(u) * perp);
                Vector2 p = new Vector2(ax.x, ax.y);
                if (!Inside(p, 5f)) continue;
                float wl = _c.WFast(p);
                if (wl < -1e5f || wl - _c.HFast(p) < 0.8f) continue;
                float dc = s.Cline(u + 0.5f) - s.Cline(u - 0.5f);
                float2 t2 = math.normalize(s.canyonDir + dc * perp);
                Vector2 along = new Vector2(t2.x, t2.y), side = new Vector2(-t2.y, t2.x);
                spots.Add((p, along, wl, WaterReach(p, side, wl), WaterReach(p, -side, wl)));
            }
            if (spots.Count == 0) return;
            // Перемішати (за сідом), щоб човни не стояли в одному кінці.
            for (int i = spots.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (spots[i], spots[j]) = (spots[j], spots[i]); }
            int got = 0, sails = 0;
            foreach (var sp in spots)
            {
                if (got >= want && sails >= wantSail) break;
                Vector2 side = new Vector2(-sp.along.y, sp.along.x);
                if (sails < wantSail && Mathf.Min(sp.l, sp.r) >= 3f && FarFrom(mine, sp.p, 12f))
                {
                    Boat("boat_sail", sp.p, SettlementPlanner.Yaw(sp.along) + rng.Range(-15f, 15f) + (rng.Chance(0.5) ? 180f : 0f), sp.wl, 0f, rng);
                    mine.Add(sp.p); sails++;
                    continue;
                }
                if (got >= want) continue;
                // Пришвартований біля берегу: з того боку, де вода ширша, за ~1.3 м від краю.
                float sgn = sp.l >= sp.r ? 1f : -1f;
                float reach = Mathf.Max(sp.l, sp.r);
                if (reach < 2.2f) continue;
                Vector2 q = sp.p + side * sgn * (reach - 1.3f);
                if (sp.wl - _c.HFast(q) < 0.35f || !FarFrom(mine, q, 9f)) continue;
                Boat("boat_small", q, SettlementPlanner.Yaw(sp.along) + rng.Range(-12f, 12f) + (rng.Chance(0.5) ? 180f : 0f), sp.wl, 0f, rng);
                mine.Add(q); got++;
            }
            if (got + sails > 0) _c.Feature("river_boats");
        }

        /// <summary>Скільки метрів від точки в напрямку dir ще вода (глибше 0.35 м).</summary>
        private float WaterReach(Vector2 p, Vector2 dir, float wl)
        {
            float d = 0f;
            for (float t = 0.5f; t <= 25f; t += 0.5f)
            {
                Vector2 q = p + dir * t;
                if (!Inside(q, 1f) || wl - _c.HFast(q) < 0.35f) break;
                d = t;
            }
            return d;
        }

        private static bool FarFrom(List<Vector2> list, Vector2 p, float r)
        {
            foreach (var t in list) if ((t - p).sqrMagnitude < r * r) return false;
            return true;
        }

        /// <summary>Човен на воді (осадка draftY відносно рівня), на кризі — вмерзлий, на висохлому дні — завалений на бік.</summary>
        private void Boat(string id, Vector2 p, float yaw, float wl, float draftY, System.Random rng)
        {
            if (_c._in.seaDry > 0.5f)
            {
                float yr = yaw * Mathf.Deg2Rad;
                Vector3 sideW = new Vector3(Mathf.Cos(yr), 0f, -Mathf.Sin(yr)) * (rng.Chance(0.5) ? 1f : -1f);
                float tilt = rng.Range(14f, 24f) * Mathf.Deg2Rad;
                _c.PlaceModule(id, new Vector3(p.x, _c.H(p) + 0.1f, p.y), yaw, 1f, 2f, Vector3.up * Mathf.Cos(tilt) + sideW * Mathf.Sin(tilt));
            }
            else _c.PlaceModule(id, new Vector3(p.x, wl + draftY, p.y), yaw, 1f, 2f);
        }

        // ================================================================== кристали в печері
        /// <summary>Друзи кристалів на долівці й біля стін зали (і без поселення); світять завжди — холодна емісія.</summary>
        private void CaveCrystals()
        {
            var shape = _c._shape;
            if (shape.hallStrength < 0.05f || _c._in.caveClosed > 0.5f) return;
            float3 hc = shape.hallCenter, hr = shape.hallRadii;
            float span = math.max(hr.x, hr.z);
            if (span < 3f) return;
            var rng = PlanRng.Stream(_seed, "cave_crystals");
            int want = Mathf.Clamp(Mathf.RoundToInt(span / 2.5f) + rng.Next(2), 2, 7), got = 0;
            float topY = shape.hallFloorY + Mathf.Min(hr.y * 0.6f, 3.5f);
            for (int t = 0; t < want * 12 && got < want; t++)
            {
                Vector2 p = new Vector2(hc.x + rng.Range(-0.9f, 0.9f) * hr.x, hc.z + rng.Range(-0.9f, 0.9f) * hr.z);
                if (!CaveColumn(p, topY, out float fy, out float clear) || clear < 1.5f) continue;
                if (shape.caveLake > 0f && fy < shape.caveLakeLevel + 0.1f) continue;
                if (shape.volcanic > 0.4f && fy - shape.hallFloorY < 0.8f) continue;
                if (_c.H(p) < fy + 2f) continue;                                   // не під відкритим небом (отвір)
                // Ближче до стіни: хоч один бік за 1.6 м — порода.
                bool wall = false;
                for (int k = 0; k < 8 && !wall; k++)
                {
                    Vector2 q = p + SettlementPlanner.Rot(Vector2.up, k * 45f) * 1.6f;
                    if (SolidAt(q, fy + 0.6f)) wall = true;
                }
                if (!wall && rng.NextDouble() < 0.7) continue;
                int cnt = 1 + rng.Next(3);
                for (int k = 0; k < cnt; k++)
                {
                    Vector2 q = p + SettlementPlanner.Rot(Vector2.up, rng.Range(0f, 360f)) * rng.Range(0f, 0.8f);
                    _c.PlaceModule("cave_crystals", new Vector3(q.x, fy - 0.08f, q.y), rng.Range(0f, 360f), rng.Range(0.7f, 1.5f), 0f,
                                   Tilt(SettlementPlanner.Rot(Vector2.up, rng.Range(0f, 360f)), rng.Range(0f, 20f)));
                }
                got++;
            }
            if (got > 0) _c.Feature("cave_crystals");
        }

        // ================================================================== ліфт острова
        private void Lift()
        {
            var shape = _c._shape;
            if (shape.islands.Length == 0 || _c._in.groundSink > 0.3f) return;
            float a = _c.Abs;
            if (a < 0.35f) return;
            var rng = PlanRng.Stream(_seed, "lift");

            int best = -1;
            float bestScore = float.MinValue;
            for (int k = 0; k < shape.islands.Length; k++)
            {
                IslandData isl = shape.islands[k];
                if (isl.detach < 0.55f || isl.radius < 4f) continue;
                Vector2 ic = new Vector2(isl.center.x, isl.center.y);
                float score = isl.radius * 0.1f - Mathf.Max(0f, (ic - _plan.center).magnitude - isl.radius) * 0.05f;
                if (_c.IslandVillage(k, out _)) score += 10f;     // ліфт веде до села на острові
                if (score > bestScore) { bestScore = score; best = k; }
            }
            if (best < 0) return;

            IslandData il = shape.islands[best];
            Vector2 cen = new Vector2(il.center.x, il.center.y);
            Vector2 outDir = (_plan.center - cen).sqrMagnitude > 1f ? (_plan.center - cen).normalized : SettlementPlanner.Rot(Vector2.up, rng.Range(0f, 360f));
            _c.ModuleSpan("island_lift_top", 7.3f, 1f, out _, out float sign);
            float yaw = _c.AxisYaw(outDir, sign);

            // Кінчик консолі (простір імпорту) — звідти звисає трос.
            var e = (object)_c._catalog != null ? _c._catalog.Get("island_lift_top") : null;
            Vector3 tipLocal = e != null && e.parts.Count > 0
            ? new Vector3(
                sign > 0f ? e.bounds.max.x - 0.35f : e.bounds.min.x + 0.35f,
                e.bounds.max.y - 0.15f,
                e.bounds.center.z + 1f)
            : new Vector3(4.8f * sign, 0.55f, 0.1f);
            float fwd = (object)_c._catalog != null ? _c._catalog.forwardYaw : -90f;
            Quaternion rot = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(0f, fwd, 0f);

            // Від середини краю назовні, доки трос не звисатиме вже за островом.
            for (float rr = il.radius * 0.55f; rr <= il.radius * 0.92f; rr += 0.5f)
            {
                Vector2 o = cen + outDir * rr;
                Vector3 top = new Vector3(o.x, _c.IslandTopAt(o, best), o.y);
                if (!IslandSpotFree(o, top.y, 4.5f)) continue;               // не на хату острівного села
                Vector3 tip = top + rot * tipLocal;
                Vector2 tipXZ = new Vector2(tip.x, tip.z);
                if ((tipXZ - cen).magnitude < il.radius * 1.06f) continue;   // трос ще над островом
                if (!Inside(tipXZ, 2f)) return;
                float gy = _c.H(tipXZ);
                if (gy < _c.W(tipXZ) + 0.2f || tip.y - gy < 3f) return;   // унизу вода або замало висоти

                _c.PlaceModule("island_lift_top", top + rot * new Vector3(0f, 0f, 1.3f), yaw);
                bool alive = !_plan.ruins;
                _c.AddStub(new PlacedStub { kind = StubKind.LiftCable, a = tip, b = new Vector3(tip.x, gy + 2.6f, tip.z), seed = rng.Next(), lit = alive });
                // Нижня станція — модель (платформа), кабіна стає на її верх; без моделі — заглушка.
                var be = (object)_c._catalog != null ? _c._catalog.Get("island_lift_bottom") : null;
                float platTop = 0.2f;
                if (be != null && be.parts.Count > 0)
                {
                    _c.PlaceModule("island_lift_bottom", new Vector3(tip.x, gy, tip.z), _c.AxisYaw(outDir, 1f));
                    platTop = Mathf.Max(be.bounds.max.y - 0.05f, 0.1f);
                }
                else _c.AddStub(new PlacedStub { kind = StubKind.LiftBottom, a = new Vector3(tip.x, gy, tip.z), yaw = SettlementPlanner.Yaw(outDir), seed = rng.Next(), lit = alive });
                _c.AddStub(new PlacedStub { kind = StubKind.LiftCabin, a = tip + Vector3.down * 0.25f, b = new Vector3(tip.x, gy + platTop, tip.z), yaw = yaw, seed = rng.Next(), lit = alive });
                _c.PaintFlatDisk(tipXZ, 2.2f, gy, 1.6f, 0.9f);
                _c.Occupy(tipXZ, 2.5f);
                _c.Path(tipXZ + outDir * 2.4f, _plan.center, 1.2f * _c._k + 0.3f, 0.55f, rng);
                // Нагорі — стежка від станції до майдану острівного села.
                if (_c.IslandVillage(best, out Vector2 iplaza)) _c.IslandPath(best, o - outDir * 2f, iplaza);
                _c.Feature("lift");
                _c.DebugLine(tip, new Vector3(tip.x, gy, tip.z), Color.yellow);
                Take(tipXZ);
                return;
            }
        }

        // ================================================================== шахти
        private void Mines()
        {
            float a = _c.Abs;
            if (a < 0.25f || _plan.style == SettlementStyle.Arctic) return;
            var rng = PlanRng.Stream(_seed, "mines");
            bool cave = CaveMine(rng);
            if (!cave && a >= 0.35f && _c._in.terrain > 0.25f) RockMine(rng);
        }

        /// <summary>Портал шахти в устя бічного входу печери.</summary>
        private bool CaveMine(System.Random rng)
        {
            var shape = _c._shape;
            if (shape.hallStrength < 0.05f || shape.caveOpenings.Length < 2) return false;
            // Дорога вже йде мостом через отвір печери — дерев'яного входу не ставимо.
            if (_c._roads != null && _c._roads.caveBridged) return false;
            Capsule cap = shape.caveOpenings[1];   // [0] зала → середина, [1] середина → назовні
            float3 d3 = cap.a - cap.b;
            float len = math.length(d3);
            if (len < 1f || math.abs(d3.y / len) > 0.75f) return false;   // вертикально — це шахта-воронка
            if (shape.hasWater > 0.5f && cap.b.y < shape.waterLevel + 0.3f) return false;   // грот

            float3 mouth = cap.b;
            float tMouth = 0f;
            bool found = false;
            for (float t = 0f; t <= 1f; t += 0.04f)
            {
                float3 p = math.lerp(cap.b, cap.a, t);
                if (_c.H(new Vector2(p.x, p.z)) - p.y > cap.r * 0.7f) { mouth = p; tMouth = t; found = true; break; }
            }
            if (!found) return false;
            Vector2 inDir = new Vector2(d3.x, d3.z);
            if (inDir.sqrMagnitude < 1e-4f) return false;
            inDir.Normalize();
            Vector2 m2 = new Vector2(mouth.x, mouth.z);

            _c.ModuleSpan("mine_entrance_cave", 4.5f, 1f, out float modLen, out float sign);
            float scale = Mathf.Clamp(cap.r / 1.3f, 0.7f, 1.6f);
            float step = modLen * scale;
            float yaw = _c.AxisYaw(inDir, sign);
            float a = _c.Abs;
            // Рядом углиб тунелю, як прольоти мосту: 1 / 2 / 3 модулі за розміром села.
            int want = a < 0.5f ? 1 : a < 0.8f ? 2 : 3;
            if (_plan.ruins) want = 1;
            float horiz = math.length(new float2(d3.x, d3.z));
            float axisSlope = (cap.a.y - cap.b.y) / math.max(horiz, 0.01f);   // підйом осі отвору на метр углиб
            int placed = 0;
            Vector2 first = m2 - inDir * 0.4f;
            float firstY = 0f;
            Vector3 start = Vector3.zero;
            for (int k = 0; k < want; k++)
            {
                // Перший модуль — від устя; кожен наступний — з кінця попереднього (ламана, як прольоти мосту).
                Vector2 pos = k == 0 ? first : new Vector2(start.x, start.z);
                float distIn = Vector2.Dot(pos - m2, inDir) + step * 0.5f;
                float tt = math.saturate(tMouth + distIn / math.max(horiz, 0.01f) * (1f - tMouth));
                float axisY = math.lerp(cap.b.y, cap.a.y, tt);
                if (!FloorFit(pos, k > 0, start.y, inDir, step, scale, axisY, axisSlope, cap.r, k > 0,
                              out float y, out Vector3 up, out Vector3 end)) break;
                if (k > 0 && y < firstY - 2.5f) break;                       // тунель різко пірнає — далі не тягнемо
                if (y < _c.W(pos) + 0.1f) break;
                _c.PlaceModule("mine_entrance_cave", new Vector3(pos.x, y, pos.y), yaw, scale, k == 0 ? 2f : 0f, up);
                if (k == 0) firstY = y;
                start = end;
                placed++;
            }
            if (placed == 0) return false;
            Vector2 apron = m2 - inDir * 2f;
            if (Mathf.Abs(_c.H(apron) - firstY) < 1.5f)
                _c.PaintFlat(apron, inDir, 1.4f, 1.6f * scale, firstY, 1.5f, 0.8f);
            _c.Path(m2 - inDir * 2.5f, _plan.center, 1.2f * _c._k + 0.3f, 0.55f, rng);
            _c.Feature(placed > 1 ? "mine_cave_x" + placed : "mine_cave");
            Take(m2);
            return true;
        }

        /// <summary>
        /// Посадка модуля на підлогу тунелю (підлогу НЕ вирівнюємо — модуль лягає на неї сам).
        /// Підлогу міряємо справжнім полем густини (з шумом печери) у сітці 4×3 під слідом, підганяємо площину
        /// y = y0 + b·u + c·v (u — углиб, v — поперек), обмежуємо нахил ±20° і опускаємо площину так,
        /// щоб жодна точка підлоги не була під нею — без щілин, модуль сідає на найнижчу точку.
        /// anchored: старт прив'язаний до кінця попереднього модуля (y0 = anchorY), підганяємо лише нахили.
        /// stopIfSteep: підлога крутіша за 20° — модуль не ставимо (для першого — ставимо з нахилом 20°).
        /// </summary>
        private bool FloorFit(Vector2 pos, bool anchored, float anchorY, Vector2 dir, float len, float scale,
                              float axisY, float axisSlope, float r, bool stopIfSteep,
                              out float y, out Vector3 up, out Vector3 end)
        {
            const float MaxTilt = 20f;
            var shape = _c._shape;
            Vector2 side = new Vector2(-dir.y, dir.x);
            float hw = 0.55f * scale;
            var us = new List<float>(12); var vs = new List<float>(12); var ys = new List<float>(12);
            for (int i = 0; i < 4; i++)
            for (int j = -1; j <= 1; j++)
            {
                float u = len * (0.08f + 0.28f * i);
                float v = hw * j;
                Vector2 q = pos + dir * u + side * v;
                float top = axisY + axisSlope * (u - len * 0.5f);
                float yy = float.NaN;
                // Від осі отвору вниз до першої твердої точки. Знак поля: d = y − ґрунт, тобто d &gt; 0 — повітря, d ≤ 0 — порода.
                // (Раніше тут була перевірка «&gt; 0» — вона спрацьовувала одразу на осі, і модуль висів у повітрі.)
                float prevD = shape.Density(new float3(q.x, top, q.y));
                if (prevD <= 0f) continue;                 // вісь у цій точці в породі (шум стіни) — точку пропускаємо
                // Грубо по 0.3 м, потім бісекція (5 кроків, ~1 см): раніше — крок 0.08 м по всій глибині (~290 мс плану).
                for (float dy = 0.3f; dy <= r * 2.2f + 1.6f; dy += 0.3f)
                {
                    float d = shape.Density(new float3(q.x, top - dy, q.y));
                    if (d <= 0f)
                    {
                        float lo = top - dy, hi = top - dy + 0.3f;   // lo — порода, hi — повітря
                        for (int bs = 0; bs < 5; bs++)
                        {
                            float mid = 0.5f * (lo + hi);
                            if (shape.Density(new float3(q.x, mid, q.y)) <= 0f) lo = mid; else hi = mid;
                        }
                        yy = 0.5f * (lo + hi);
                        break;
                    }
                    prevD = d;
                }
                if (float.IsNaN(yy)) continue;
                us.Add(u); vs.Add(v); ys.Add(yy);
            }
            y = 0f; up = Vector3.zero; end = Vector3.zero;
            int n = ys.Count;
            if (n < 6) return false;

            // Найменші квадрати.
            float b, c, a0;
            if (!anchored)
            {
                // y = a + b·u + c·v (v симетричне, тож c окремо).
                float su = 0, sy = 0, suu = 0, suy = 0, svv = 0, svy = 0, sv = 0;
                for (int i = 0; i < n; i++) { su += us[i]; sy += ys[i]; suu += us[i] * us[i]; suy += us[i] * ys[i]; sv += vs[i]; svv += vs[i] * vs[i]; svy += vs[i] * ys[i]; }
                float den = n * suu - su * su;
                b = Mathf.Abs(den) > 1e-5f ? (n * suy - su * sy) / den : 0f;
                float denV = n * svv - sv * sv;
                c = Mathf.Abs(denV) > 1e-5f ? (n * svy - sv * sy) / denV : 0f;
                a0 = (sy - b * su - c * sv) / n;
            }
            else
            {
                // y = anchorY + b·u + c·v.
                float suu = 0, suy = 0, svv = 0, svy = 0;
                for (int i = 0; i < n; i++) { float d = ys[i] - anchorY; suu += us[i] * us[i]; suy += us[i] * d; svv += vs[i] * vs[i]; svy += vs[i] * d; }
                b = suu > 1e-5f ? suy / suu : 0f;
                c = svv > 1e-5f ? svy / svv : 0f;
                a0 = anchorY;
            }

            float lim = Mathf.Tan(MaxTilt * Mathf.Deg2Rad);
            if (stopIfSteep && (Mathf.Abs(b) > lim || Mathf.Abs(c) > lim)) return false;
            b = Mathf.Clamp(b, -lim, lim);
            c = Mathf.Clamp(c, -lim, lim);

            // Без щілин: жодна точка підлоги не нижче площини.
            if (!anchored)
            {
                float minRes = float.MaxValue;
                for (int i = 0; i < n; i++) minRes = Mathf.Min(minRes, ys[i] - (a0 + b * us[i] + c * vs[i]));
                a0 += minRes;
            }
            else
            {
                // Старт зафіксований — опускаємо поздовжній нахил (кінець модуля), а не старт.
                for (int i = 0; i < n; i++)
                {
                    if (us[i] < len * 0.2f) continue;
                    float bMax = (ys[i] - a0 - c * vs[i]) / us[i];
                    if (bMax < b) b = bMax;
                }
                if (b < -lim)
                {
                    if (stopIfSteep) return false;                    // підлога падає крутіше за 20°
                    b = -lim;
                }
            }
            y = a0 - 0.03f;   // трохи «в підлогу»

            // Нормаль площини: ∂y/∂x і ∂y/∂z через напрямки dir/side.
            float gx = b * dir.x + c * side.x, gz = b * dir.y + c * side.y;
            up = new Vector3(-gx, 1f, -gz).normalized;
            Quaternion tilt = Quaternion.FromToRotation(Vector3.up, up);
            Vector3 along = tilt * new Vector3(dir.x, 0f, dir.y) * len;
            end = new Vector3(pos.x, y, pos.y) + along;
            return true;
        }

        // ================================================================== наповнення печери
        private struct CaveCell { public Vector2 p; public float y, clear; public bool ok; }

        /// <summary>
        /// Наповнення зали печери. Pop &gt; 0 — святилище: ідол (тотем) у кам'яному колі, поруч сліди стоянки (вогнище, дрова).
        /// Pop &lt; 0 — старі зарослі руїни: колонада (стоїть або лежить), повалена статуя, повалені ідоли, купки уламків.
        /// Підлогу міряємо справжнім полем густини (сітка стовпчиків: підлога, висота склепіння), об'єкти ставимо лише
        /// на рівних клаптиках під суцільним склепінням, не у воді й не в лаві; окрема зайнятість — печера під землею.
        /// </summary>
        private void CaveShrine()
        {
            var shape = _c._shape;
            float a = _c.Abs;
            if (shape.hallStrength < 0.05f || _c._in.caveClosed > 0.5f || a < 0.03f) return;
            var rng = PlanRng.Stream(_seed, "cave_shrine");
            float3 hc = shape.hallCenter, hr = shape.hallRadii;
            float span = math.max(hr.x, hr.z);
            if (span < 4f) return;
            float step = Mathf.Clamp(span / 8f, 1f, 2.5f);
            int nx = Mathf.CeilToInt(hr.x * 1.8f / step), nz = Mathf.CeilToInt(hr.z * 1.8f / step);
            var cells = new CaveCell[(nx + 1) * (nz + 1)];
            float topY = shape.hallFloorY + Mathf.Min(hr.y * 0.6f, 3.5f);
            int good = 0;
            for (int iz = 0; iz <= nz; iz++)
            for (int ix = 0; ix <= nx; ix++)
            {
                var p = new Vector2(hc.x - hr.x * 0.9f + ix * step, hc.z - hr.z * 0.9f + iz * step);
                var cc = new CaveCell { p = p };
                if (CaveColumn(p, topY, out float fy, out float clear))
                {
                    bool roofed = _c.H(p) > fy + 2.5f;                                   // під суцільним склепінням
                    bool wet = shape.caveLake > 0f && fy < shape.caveLakeLevel + 0.2f;   // не в підземному озері
                    bool lava = shape.volcanic > 0.4f && fy - shape.hallFloorY < 0.8f;    // не в лаві на дні
                    if (roofed && !wet && !lava && clear > 1.6f) { cc.y = fy; cc.clear = clear; cc.ok = true; good++; }
                }
                cells[ix + iz * (nx + 1)] = cc;
            }
            if (good < 4) { _c.Note("cave: no floor"); return; }

            var occ = new List<Vector3>();
            // Найкраще місце радіуса r: усі клітинки в радіусі рівні (±tol), склепіння вище за needClear, вільно.
            bool Spot(float r, float needClear, Vector2 near, float nearR, out Vector2 at, out float y)
            {
                at = Vector2.zero; y = 0f;
                var found = new List<(float sc, Vector2 p, float y)>();
                int rc = Mathf.CeilToInt(r / step);
                for (int iz = 0; iz <= nz; iz++)
                for (int ix = 0; ix <= nx; ix++)
                {
                    var c0 = cells[ix + iz * (nx + 1)];
                    if (!c0.ok || c0.clear < needClear) continue;
                    if (nearR > 0f && ((c0.p - near).magnitude > nearR || (c0.p - near).magnitude < nearR * 0.35f)) continue;
                    bool fit = true; float lo = c0.y;
                    for (int dz = -rc; dz <= rc && fit; dz++)
                    for (int dx = -rc; dx <= rc && fit; dx++)
                    {
                        if (dx * dx + dz * dz > rc * rc) continue;
                        int jx = ix + dx, jz = iz + dz;
                        if (jx < 0 || jz < 0 || jx > nx || jz > nz) { fit = false; break; }
                        var c1 = cells[jx + jz * (nx + 1)];
                        if (!c1.ok || Mathf.Abs(c1.y - c0.y) > 0.3f + 0.12f * r || c1.clear < needClear * 0.7f) { fit = false; break; }
                        lo = Mathf.Min(lo, c1.y);
                    }
                    if (!fit) continue;
                    foreach (var o in occ) if ((new Vector2(o.x, o.y) - c0.p).magnitude < o.z + r) { fit = false; break; }
                    if (!fit) continue;
                    float sc = Mathf.Min(c0.clear, 6f) * 0.3f - (c0.p - new Vector2(hc.x, hc.z)).magnitude * 0.08f + (float)rng.NextDouble() * 0.6f;
                    found.Add((sc, c0.p, lo));
                }
                found.Sort((u, v) => v.sc.CompareTo(u.sc));
                // Колони й виступи стін можуть стояти між вузлами сітки — перевіряємо коло сліду полем густини.
                foreach (var f in found)
                {
                    bool clearRing = true;
                    for (int k = 0; k < 16 && clearRing; k++)
                    {
                        float rr = (k < 8 ? 0.5f : 0.95f) * r;
                        Vector2 q = f.p + SettlementPlanner.Rot(Vector2.up, k * 45f + (k < 8 ? 0f : 22.5f)) * rr;
                        if (shape.Density(new float3(q.x, f.y + 1f, q.y)) <= 0f) clearRing = false;   // точно: колона може бути між вузлами сітки
                    }
                    if (!clearRing) continue;
                    at = f.p; y = f.y;
                    return true;
                }
                return false;
            }
            float Yr() => (float)rng.NextDouble() * 360f;
            int placed = 0;
            Vector2 hub = new Vector2(hc.x, hc.z);

            if (_c.Population > 0f)
            {
                // ---- святилище
                float totemH = _c.ModelHeight("lm_totem");
                Vector2 cp = Vector2.zero; float cy = 0f;
                bool circle = a >= 0.4f && Spot(3.6f, 2.4f, hub, 0f, out cp, out cy);
                Vector2 idolAt; float idolY;
                if (circle)
                {
                    _c.PlaceModule("lm_stone_circle", new Vector3(cp.x, cy - 0.05f, cp.y), Yr());
                    occ.Add(new Vector3(cp.x, cp.y, 3.6f)); placed++;
                    idolAt = cp; idolY = cy;
                }
                else if (!Spot(1.2f, totemH + 0.5f, hub, 0f, out idolAt, out idolY)) { _c.Note("cave: no spot for idol"); return; }
                else occ.Add(new Vector3(idolAt.x, idolAt.y, 1.2f));
                _c.PlaceModule("lm_totem", new Vector3(idolAt.x, idolY - 0.05f, idolAt.y), Yr());
                placed++;
                // Сліди стоянки: вогнище й дрова неподалік.
                if (Spot(1.2f, 2f, idolAt, 9f, out Vector2 fp, out float fy))
                {
                    _c.PlaceModule("prop_campfire", new Vector3(fp.x, fy - 0.03f, fp.y), Yr());
                    occ.Add(new Vector3(fp.x, fp.y, 1.4f)); placed++;
                    if (Spot(0.9f, 1.6f, fp, 4f, out Vector2 wp, out float wy))
                    {
                        _c.AddNatureAt(rng.NextDouble() < 0.5 ? "woodpile" : "log_fallen", new Vector3(wp.x, wy, wp.y), Yr(), 1f, true);
                        occ.Add(new Vector3(wp.x, wp.y, 1f));
                    }
                }
                _c.Feature("cave_shrine");
            }
            else
            {
                // ---- старі руїни, заросле
                int budget = Mathf.Clamp(Mathf.RoundToInt(span / 3f), 2, 7);
                // Колонада: стоїть або лежить.
                float colH = _c.ModelHeight("gr_colonnade");
                float colR = Mathf.Max(3.4f, colH * 0.55f);
                // Стоїть, якщо склепіння дозволяє (і за жеребом), інакше — лежить.
                bool tall = Spot(colR, colH + 0.4f, hub, 0f, out Vector2 kp, out float ky);
                bool lying = !tall || rng.NextDouble() < 0.5;
                if (span >= 7f && (tall || Spot(colR, 2f, hub, 0f, out kp, out ky)))
                {
                    if (lying)
                    {
                        Vector2 fd = SettlementPlanner.Rot(Vector2.up, Yr());
                        Vector2 kb = kp - fd * (colH * 0.5f);   // лежить, центром на знайденому місці
                        _c.PlaceModule("gr_colonnade", new Vector3(kb.x, ky - 0.4f, kb.y), SettlementPlanner.Yaw(fd) + 90f, 1f, 0f, Tilt(fd, 84f));
                    }
                    else _c.PlaceModule("gr_colonnade", new Vector3(kp.x, ky - 0.25f, kp.y), Yr(), 1f, 0f, Tilt(SettlementPlanner.Rot(Vector2.up, Yr()), 3f));
                    occ.Add(new Vector3(kp.x, kp.y, colR)); placed++; budget--;
                }
                // Повалена статуя (модель уже лежить).
                if (budget > 0 && Spot(2.2f, 2f, hub, 0f, out Vector2 sp, out float sy))
                {
                    _c.PlaceModule("gr_statue", new Vector3(sp.x, sy - 0.15f, sp.y), Yr());
                    occ.Add(new Vector3(sp.x, sp.y, 2.2f)); placed++; budget--;
                }
                // Повалені ідоли: тотем лежить на підлозі.
                int idols = 1 + (span > 9f ? 1 : 0);
                for (int k = 0; k < idols && budget > 0; k++)
                {
                    float L = _c.ModelHeight("lm_totem");
                    if (!Spot(L * 0.55f, 1.2f, hub, 0f, out Vector2 tp, out float ty)) break;
                    Vector2 fd = SettlementPlanner.Rot(Vector2.up, Yr());
                    Vector2 basePos = tp - fd * (L * 0.5f);
                    _c.PlaceModule("lm_totem", new Vector3(basePos.x, ty + 0.15f, basePos.y), SettlementPlanner.Yaw(fd) + 90f, 1f, 0f, Tilt(fd, 86f));
                    occ.Add(new Vector3(tp.x, tp.y, L * 0.55f)); placed++; budget--;
                }
                // Кам'яне коло — зрідка (розібране, у моху).
                if (budget > 0 && rng.NextDouble() < 0.35 && Spot(3.6f, 2.2f, hub, 0f, out Vector2 rp, out float ry))
                {
                    _c.PlaceModule("lm_stone_circle", new Vector3(rp.x, ry - 0.2f, rp.y), Yr());
                    occ.Add(new Vector3(rp.x, rp.y, 3.6f)); placed++; budget--;
                }
                // Мала зала, де нічого великого не влізло, — хоч купка уламків.
                if (occ.Count == 0 && Spot(1.3f, 1.4f, hub, 0f, out Vector2 rp0, out float ry0)) occ.Add(new Vector3(rp0.x, rp0.y, 0f));
                // Уламки — купками біля поставленого.
                int heaps = Mathf.Max(1, budget);
                for (int k = 0; k < heaps && occ.Count > 0; k++)
                {
                    var o = occ[rng.Next(occ.Count)];
                    if (!Spot(1.3f, 1.4f, new Vector2(o.x, o.y), o.z + 3f, out Vector2 up, out float uy)) continue;
                    int cnt = 1 + rng.Next(2);
                    for (int j = 0; j < cnt; j++)
                    {
                        Vector2 q = up + SettlementPlanner.Rot(Vector2.up, Yr()) * ((float)rng.NextDouble() * 0.8f);
                        _c.PlaceModule(rng.NextDouble() < 0.5 ? "gr_rubble_a" : "gr_rubble_b", new Vector3(q.x, uy - 0.15f, q.y), Yr(), 1f, 0f,
                                       Tilt(SettlementPlanner.Rot(Vector2.up, Yr()), (float)rng.NextDouble() * 8f));
                        placed++;
                    }
                    occ.Add(new Vector3(up.x, up.y, 1.6f));
                }
                _c.Feature("cave_ruins");
            }
            _c.Note($"cave: {placed} objects ({good} floor cells)");
        }

        /// <summary>Підлога й висота склепіння в стовпчику печери (поле густини: d &gt; 0 — повітря).</summary>
        /// <summary>Порода в точці: зі спільної сітки печери (дно / стеля), без неї — полем густини.</summary>
        private bool SolidAt(Vector2 q, float y)
        {
            var g = _c.caveGridInput;
            if (g != null && g.valid)
            {
                float f = g.FloorAt(new float2(q.x, q.y));
                return float.IsNaN(f) || y < f || y > g.CeilAt(new float2(q.x, q.y));
            }
            return _c._shape.Density(new float3(q.x, y, q.y)) <= 0f;
        }

        private bool CaveColumn(Vector2 p, float topY, out float floorY, out float clear)
        {
            floorY = 0f; clear = 0f;
            // Спільна сітка печери (Burst, раз на форму): раніше тут було ~50 обчислень повного поля на кожен стовпчик
            // (кристали, святилище — сотні мс … секунди плану в редакторі).
            var g = _c.caveGridInput;
            if (g != null && g.valid)
            {
                var xz = new float2(p.x, p.y);
                float f = g.FloorAt(xz);
                if (float.IsNaN(f) || f > topY) return false;
                floorY = f;
                clear = Mathf.Min(8f, g.CeilAt(xz) - f);
                return clear > 0f;
            }
            var shape = _c._shape;
            float d0 = shape.Density(new float3(p.x, topY, p.y));
            if (d0 <= 0f) return false;                       // тут порода (стіна, колона)
            // Униз до підлоги: грубо 0.3 м, потім бісекція.
            float yPrev = topY, y = topY;
            bool hit = false;
            for (int i = 0; i < 30; i++)
            {
                y = topY - 0.3f * (i + 1);
                if (shape.Density(new float3(p.x, y, p.y)) <= 0f) { hit = true; break; }
                yPrev = y;
            }
            if (!hit) return false;
            float lo = y, hi = yPrev;
            for (int i = 0; i < 4; i++)
            {
                float mid = (lo + hi) * 0.5f;
                if (shape.Density(new float3(p.x, mid, p.y)) <= 0f) lo = mid; else hi = mid;
            }
            floorY = (lo + hi) * 0.5f;
            // Угору до склепіння (до 8 м).
            clear = 8f;
            for (int i = 1; i <= 20; i++)
            {
                float yy = floorY + 0.4f * i;
                if (shape.Density(new float3(p.x, yy, p.y)) <= 0f) { clear = 0.4f * i; break; }
            }
            return true;
        }

        private static Vector3 Tilt(Vector2 dir, float deg)
        {
            if (dir.sqrMagnitude < 1e-4f) return Vector3.zero;
            dir.Normalize();
            float t = deg * Mathf.Deg2Rad;
            return new Vector3(dir.x * Mathf.Sin(t), Mathf.Cos(t), dir.y * Mathf.Sin(t));
        }

        /// <summary>Вхід у скелю біля села: біля підніжжя стрімкого схилу.</summary>
        private bool RockMine(System.Random rng)
        {
            Vector2 center = _plan.center;
            float best = float.MinValue;
            Vector2 bestFoot = Vector2.zero, bestUp = Vector2.zero;
            float r0 = _c.Extent + 4f, r1 = _c.Extent + 24f * _c._k + 6f;
            for (int ai = 0; ai < 36; ai++)
            for (int ri = 0; ri < 6; ri++)
            {
                Vector2 f = center + SettlementPlanner.Rot(Vector2.up, ai * 10f + ri * 3f) * Mathf.Lerp(r0, r1, ri / 5f);
                if (!Inside(f, 4f)) continue;
                Vector2 g = Grad(f, 1.5f);
                float slopeFoot = g.magnitude;
                if (slopeFoot > 0.4f || slopeFoot < 1e-3f) continue;
                Vector2 up = g / slopeFoot;
                float wall = (_c.HFast(f + up * 3f) - _c.HFast(f + up * 0.8f)) / 2.2f;
                if (wall < 0.9f) continue;
                if (_c.HFast(f) < _c.WFast(f) + 0.5f || !_c.Free(f, 3f)) continue;
                float score = wall - (f - center).magnitude * 0.02f + rng.Range(0f, 0.2f);
                if (score > best) { best = score; bestFoot = f; bestUp = up; }
            }
            if (best == float.MinValue) return false;

            _c.ModuleSpan("mine_entrance_rock", 7.9f, 1f, out _, out float sign);
            float y = _c.H(bestFoot);
            Vector2 pos = bestFoot + bestUp * 0.4f;
            _c.PlaceModule("mine_entrance_rock", new Vector3(pos.x, y, pos.y), _c.AxisYaw(bestUp, sign), 1f, 3f);
            _c.PaintFlat(bestFoot - bestUp * 2f, bestUp, 2.2f, 1.6f, y, 1.6f, 0.85f);
            _c.Path(bestFoot - bestUp * 3f, center, 1.2f * _c._k + 0.3f, 0.55f, rng);
            _c.Feature("mine_rock");
            Take(bestFoot);
            return true;
        }

        // ================================================================== спільне
        private struct ShoreCand { public Vector2 p, dir; public float score; }

        /// <summary>Точки берега (земля на lo..hi над водою, за кілька метрів — вода) в радіусі R від центру села.</summary>
        private List<ShoreCand> ShoreCandidates(float lo, float hi, float R, float reach)
        {
            var list = new List<ShoreCand>();
            Vector2 center = _plan.center;
            float step = Mathf.Max(_c.HeightMapCell * 1.5f, 1.2f);
            for (float z = -R; z <= R; z += step)
            for (float x = -R; x <= R; x += step)
            {
                Vector2 p = center + new Vector2(x, z);
                if (x * x + z * z > R * R || !Inside(p, 3f)) continue;
                float wl = _c.WFast(p);
                if (wl < -1e5f) continue;
                float dh = _c.HFast(p) - wl;
                if (dh < lo || dh > hi) continue;
                Vector2 g = Grad(p, 1.5f);
                if (g.sqrMagnitude < 1e-5f) continue;
                Vector2 down = -g.normalized;
                Vector2 q = p + down * reach;
                if (_c.HFast(q) > _c.WFast(q) - 0.5f) continue;   // у той бік мілко або суходіл
                float dist = (p - center).magnitude;
                list.Add(new ShoreCand { p = p, dir = down, score = -dist / Mathf.Max(R, 1f) - Mathf.Abs(dh - (lo + hi) * 0.5f) * 0.3f });
            }
            return list;
        }

        private Vector2 Grad(Vector2 p, float d)
        {
            return new Vector2(_c.HFast(p + new Vector2(d, 0f)) - _c.HFast(p - new Vector2(d, 0f)),
                               _c.HFast(p + new Vector2(0f, d)) - _c.HFast(p - new Vector2(0f, d))) / (2f * d);
        }

        /// <summary>Поблизу точки острова (висота top) немає будівель острівного села.</summary>
        private bool IslandSpotFree(Vector2 o, float top, float r)
        {
            foreach (var ob in _plan.objects)
            {
                if (Mathf.Abs(ob.position.y - top) > 3f) continue;
                if ((new Vector2(ob.position.x, ob.position.z) - o).sqrMagnitude < r * r) return false;
            }
            return true;
        }

        private bool Inside(Vector2 p, float margin) => Mathf.Abs(p.x) < _c._half - margin && Mathf.Abs(p.y) < _c._half - margin;

        private bool Near(Vector2 p, float r)
        {
            foreach (var t in _taken) if ((t - p).sqrMagnitude < r * r) return true;
            return false;
        }

        private void Take(Vector2 p) => _taken.Add(p);
    }
}

using System.Collections.Generic;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Дрібні деталі поселення (Пакет 2), шар після поселення й збірних споруд, до аномалії й заметів:
    /// цвинтар, ліхтарі й лавки, вказівники, святині при дорозі, молитовні прапорці, опудала й копиці біля полів,
    /// вози, загони, вулики, білизна й паперові ліхтарики між хатами, мур пустелі з брамою, човни й сушарки біля води,
    /// кристали на поверхні за сильної аномалії. Pop &lt; 0 — що лишилось: нахилене, частково завалене.
    /// Прототип і перевірка — sim/details.py, sim/details_test.py.
    /// </summary>
    public sealed class DetailsLayer : IPlanLayer
    {
        public PlanStage Stage => PlanStage.AfterSettlement;
        public void Apply(SettlementPlanner c) => c.DetailsStage();
    }

    public sealed partial class SettlementPlanner
    {
        /// <summary>Смуги полів (центр, напрям борозен, півдовжина, півширина) — для опудал і копиць.</summary>
        /// <summary>Смуги полів (звичайні й рисові чеки) — для опудал і копиць.</summary>
        internal readonly List<(Vector2 c, Vector2 d, float hl, float hw, bool paddy)> _fieldStrips = new List<(Vector2, Vector2, float, float, bool)>();
        private Vector2 _lastShrine, _lastShrineDir;
        private bool _hasShrine;

        /// <summary>
        /// Спуски до річки в каньйоні: центр полички, напрям до води, висота настилу, півдовжина вздовж стіни,
        /// пісок (пляжик) чи ні, чи ставити хату рибалки.
        /// </summary>
        internal readonly List<(Vector2 c, Vector2 toWater, float y, float halfL, bool sand, bool hut, Vector2 hutC, float hutY)> _beaches =
            new List<(Vector2, Vector2, float, float, bool, bool, Vector2, float)>();

        /// <summary>Рівна поличка під водяний млин: центр, фасад до води, висота основи.</summary>
        internal readonly List<(Vector2 c, Vector2 toWater, float y)> _millShelves = new List<(Vector2, Vector2, float)>();

        private struct Descent
        {
            public Vector2 shore;     // точка у воді біля берега
            public Vector2 bank;      // точка берега
            public Vector2 up;        // від води в берег
            public Vector2 dir;       // напрям спуску вгору (під кутом до берега)
            public float inner, len, topY, wBot, wTop, fade, depthIn, L;
            public Vector2 end;       // верх спуску (на бровці)
            public bool slope;
        }

        internal void CanyonBeaches()
        {
            _beaches.Clear();
            _millShelves.Clear();
            var s = _shape;
            // Вода в каньйоні — річка або затоплене морем дно (тоді riverActive = 0, а спуски все одно потрібні).
            // Глибина — у метрах (canyonDepth — в одиницях рельєфу: на малих від'ємних Terrain ~3, а в метрах ~10).
            if (s.canyonWeight < 0.3f || s.hasWater < 0.5f || s.canyonDepth * s.heightScale < 4f || _waterY < -1e5f || _hmap == null) return;
            var rng = PlanRng.Stream(_in.seed, "canyon_beach");
            // Скільки спусків: більше на великій арені; пляжиків із піском — 1–3.
            int total = Mathf.Clamp(Mathf.RoundToInt(2f + _in.arena / 25f), 3, 10);
            int nSand = Mathf.Clamp(Mathf.RoundToInt(1.5f + _in.arena / 60f), 2, 4);   // пляжиків більше (у холоді — галька/сніг, колір дає шейдер)
            float rim = Mathf.Max(s.canyonRimDist, 6f) + 4f;

            // Кандидати — точки води біля берега (незалежно від крутизни стіни): у колі r = 3 м частина — суша.
            var cands = new List<(double r, Vector2 p, Vector2 up, float inner)>();
            const float st = 1.5f;
            for (float z = -_half + 8f; z <= _half - 8f; z += st)
            for (float x = -_half + 8f; x <= _half - 8f; x += st)
            {
                Vector2 p = new Vector2(x, z);
                if (s.CanyonAxisDistance(new Unity.Mathematics.float2(p.x, p.y)) > rim) continue;      // лише в межах каньйону (по звивистій осі)
                float w = WFast(p);
                if (w < -1e5f || HFast(p) > w - 0.1f) continue;                     // сама точка — у воді
                Vector2 land = Vector2.zero;
                int nl = 0;
                for (int k = 0; k < 16; k++)
                {
                    Vector2 d = Rot(Vector2.up, k * 22.5f);
                    Vector2 q = p + d * 3f;
                    if (HFast(q) > WFast(q) + 0.2f) { land += d; nl++; }
                }
                if (nl == 0 || nl > 10 || land.sqrMagnitude < 1e-4f) continue;     // не берег або вузький мис
                Vector2 up = land.normalized;
                Vector2 bank = p + up * 2f;
                if (!InsideArena(bank, 8f) || OverCave(bank, 4f)) continue;
                // Внутрішній вигин: берег опуклий у воду — довкола точки берега води більше, ніж суші.
                int wet = 0, all = 0;
                for (int k = 0; k < 16; k++)
                    for (int rr = 1; rr <= 2; rr++)
                    {
                        Vector2 q = bank + Rot(Vector2.up, k * 22.5f) * (rr * 6f);
                        all++;
                        if (WFast(q) > HFast(q)) wet++;
                    }
                float inner = wet / (float)all;                                     // ~0.4–0.5 прямий берег, більше — внутрішній вигин
                double score = (inner - 0.45f) * 3f + rng.NextDouble() * 0.6;
                cands.Add((-score, p, up, inner));
            }
            if (cands.Count == 0) { Note("canyon descents: no shore"); return; }
            cands.Sort((u, v) => u.r.CompareTo(v.r));

            // Відбір: найкращі (внутрішні вигини) першими, з відстанню між спусками; спуск має вміститись в арену.
            var picked = new List<Descent>();
            float sp = Mathf.Clamp(_in.arena / (total + 1f), 12f, 22f);
            for (int pass = 0; pass < 2 && picked.Count < total; pass++)
            {
                float spp = pass == 0 ? sp : sp * 0.65f;
                foreach (var cd in cands)
                {
                    if (picked.Count >= total) break;
                    bool far = true;
                    foreach (var q in picked) if ((q.shore - cd.p).sqrMagnitude < spp * spp) { far = false; break; }
                    if (!far || !Free(cd.p + cd.up * 2f, 3f)) continue;
                    if (PlanDescent(cd.p, cd.up, cd.inner, rng, out var dsc)) picked.Add(dsc);
                }
            }
            if (picked.Count == 0) { Note("canyon descents: no room"); return; }

            // Пісок — на найкращих внутрішніх вигинах; поличка під млин — найближчий до центру спуск без піску.
            picked.Sort((u, v) => v.inner.CompareTo(u.inner));
            int mill = -1;
            float best = float.MaxValue;
            for (int i = nSand; i < picked.Count; i++)
                if (picked[i].bank.sqrMagnitude < best) { best = picked[i].bank.sqrMagnitude; mill = i; }

            int nSandDone = 0, nPlain = 0;
            for (int i = 0; i < picked.Count; i++)
            {
                var d = picked[i];
                float w = WFast(d.shore);
                bool sand = i < nSand;
                float shelfY = w + 0.5f;
                Vector2 back;
                if (i == mill)
                {
                    // Рівна поличка під млин: фасад (колесо) до води, основа трохи над рівнем річки.
                    // Оріджин млина — ~1 м від урізу: передня половина з колесом над водою, задня — на поличці.
                    // Поличку рівняємо лише під суходільну частину (від 0.3 м перед оріджином) — русло не засипаємо.
                    GetSize("lm_watermill", out float mw, out float md);
                    Vector2 mc = d.shore + d.up * 1f;
                    shelfY = w + 0.6f;
                    float Lm = Mathf.Max(mw + 4f, 10f);
                    float mLo = -0.3f, mHi = md * 0.5f + 1f;
                    PaintFlat(mc + d.up * ((mLo + mHi) * 0.5f), d.up, (mHi - mLo) * 0.5f, Lm * 0.5f, shelfY, 3f, 1f);
                    back = mc + d.up * (md * 0.5f + 0.5f);
                    _millShelves.Add((mc, -d.up, shelfY));
                    _reserved.Add(new Vector3(mc.x, mc.y, 0.5f * Mathf.Max(mw, md) + 1f));   // хати сюди не лізуть
                }
                else
                {
                    // Поличка біля води з легким ухилом (≈ 0.85 м на всю глибину); піщана — пляжик.
                    // Хата рибалки: на кожному пляжику (якщо є стежка) і на частині звичайних спусків.
                    // Стоїть у задньому куті полички на власному рівному майданчику, фасадом до води, — не в піску й не в схилі.
                    bool hut = sand || rng.NextDouble() < 0.45;
                    GetSize("bld_coast_house", out float hw, out float hd);
                    Vector2 along = new Vector2(-d.up.y, d.up.x) * (rng.NextDouble() < 0.5 ? 1f : -1f);
                    Vector2 hutC;
                    float hutY;
                    if (d.slope)
                    {
                        // Хата — нагорі, біля виходу спуску на бровку (на дні вузького каньйону для неї місця немає):
                        // власний рівний майданчик, фасадом до каньйону; униз до причалу веде сам спуск.
                        hutC = d.end + d.dir * (hd * 0.5f + 1.2f);
                        hutY = d.topY;
                        if (HFast(hutC) < WFast(hutC) + 0.5f || !InsideArena(hutC, hd)) hut = false;
                        // Не звисає з бровки каньйону: під усім слідом земля біля рівня майданчика.
                        else if (!FootSolid(hutC, d.dir, hd * 0.5f, hw * 0.5f, hutY, 0.7f, 1.0f, 1.6f)) hut = false;
                    }
                    else
                    {
                        // Низький берег (дно широке): хата в задньому куті полички.
                        d.depthIn = Mathf.Max(d.depthIn, hd + 3f);
                        hutC = d.bank + d.up * (d.depthIn - hd * 0.5f - 0.6f) + along * Mathf.Max(0f, d.L * 0.5f - hw * 0.5f - 1f);
                        hutY = w + 0.5f;
                    }
                    back = d.bank + d.up * d.depthIn;
                    PaintRamp(d.shore - d.up * 0.5f, back, w - 0.35f, shelfY, d.L * 0.5f, 4.5f, 1f);
                    if (hut) PaintFlat(hutC, d.slope ? d.dir : d.up, hd * 0.5f + 0.9f, hw * 0.5f + 0.9f, hutY, 2.5f, 1f);
                    if (sand)
                    {
                        // Пісок — смуга перед хатами, від води до лінії фасадів.
                        float sandDepth = Mathf.Max(2.5f, d.depthIn - (hut && !d.slope ? hd + 0.8f : 0f));
                        Vector2 mid = d.bank + d.up * (sandDepth * 0.5f - 0.6f);
                        PaintOriented(mid, -d.up, sandDepth * 0.5f + 1.5f, d.L * 0.5f, (k, wt) =>
                        {
                            _plan.drift[k] = Mathf.Max(_plan.drift[k], 0.9f * wt);
                            // У холоді звичайний пісок під снігом; чорний — проглядає.
                            _plan.driftSnow[k] = Mathf.Clamp01(_in.procSnow * (1f - 0.75f * _in.blackSand));
                        });
                    }
                    Vector2 c = d.bank + d.up * (d.depthIn * 0.4f) - along * (d.L * 0.2f);
                    _beaches.Add((c, -d.up, w + 0.4f, d.L * 0.5f, sand, hut, hutC, hutY));
                    Occupy(d.bank + d.up * (d.depthIn * 0.5f), Mathf.Max(d.L * 0.5f, d.depthIn) * (sand ? 1f : 0.7f));
                    if (sand) nSandDone++; else nPlain++;
                }
                // Згладжений схил від полички до бровки: віяло, ширше внизу, з широкими м'якими боками.
                if (d.slope) PaintFan(back - d.dir * 1.5f, d.dir, d.len + 1.5f, shelfY, d.topY, d.wBot, d.wTop, d.fade);
            }
            Feature("canyon_descent");
            if (nSandDone > 0) Feature("canyon_beach");
            Note($"canyon descents {picked.Count}: sand {nSandDone}, plain {nPlain}, mill shelf {_millShelves.Count}");
        }

        /// <summary>
        /// Підібрати спуск від точки берега: напрям (прямо вгору або навскіс уздовж стіни), довжину за ухилом,
        /// висоту бровки. false — спуск не вміщується в арену.
        /// </summary>
        private bool PlanDescent(Vector2 shore, Vector2 up, float inner, System.Random rng, out Descent d)
        {
            d = new Descent { shore = shore, up = up, bank = shore + up * 2f, inner = inner };
            GetSize("bld_coast_house", out float hutW, out float hutD);
            d.L = Mathf.Max(rng.Range(9f, 18f), hutW + 7f);
            // Поличка — лише причал біля води (2.5–4.5 м): каньйон вузький (бровка ~8 м від осі на арені 169 м),
            // і колишні 8–11 м прорізали всю стіну пласкою щілиною аж за бровку, а схил починався вже на плато
            // («пласко, а потім різкий підйом»). Підйом робить віяло-схил одразу від полички (sim/shelf_depth.py).
            d.depthIn = rng.Range(2.5f, 4.5f);
            float w = WFast(shore), shelfY = w + 0.5f;
            Vector2 back = d.bank + up * d.depthIn;
            // Кут спуску від води до бровки — 15…30° (різноманітність), не крутіше за 30°.
            float grade0 = Mathf.Tan(rng.Range(15f, 30f) * Mathf.Deg2Rad);
            float gradeMax = Mathf.Tan(30f * Mathf.Deg2Rad);
            float a0 = rng.Range(40f, 72f) * (rng.NextDouble() < 0.5 ? 1f : -1f);
            float[] tryAng = { a0, -a0, 75f, -75f, 55f, -55f, 30f, -30f, 0f };   // навскіс уздовж стіни — довший пологий пандус
            float rimDist = Mathf.Max(_shape.canyonRimDist, 6f);
            for (int g = 0; g < 2; g++)
            {
                float grade = g == 0 ? grade0 : gradeMax;                         // не вмістився — до межі 30°, не крутіше
                foreach (float ang in tryAng)
                {
                    Vector2 dir = Rot(up, ang);
                    // Бровка — найвища точка, поки не вийдемо за край каньйону (по звивистій осі). Раніше пошук зупинявся
                    // на першій ямці в 0.5 м (осип, яр, шум дна) — «бровка» виходила біля полички, схилу не робилось:
                    // пласка поличка, а за нею одразу стіна.
                    float rimY = shelfY, rimT = 0f;
                    for (float t = 1f; t <= 120f; t += 1f)
                    {
                        Vector2 q = back + dir * t;
                        if (!InsideArena(q, 3f)) break;
                        float h = HFast(q);
                        if (h > rimY) { rimY = h; rimT = t; }
                        bool beyond = _shape.CanyonAxisDistance(new Unity.Mathematics.float2(q.x, q.y)) > rimDist * 1.15f;
                        if (beyond && h < rimY - 1f) break;                           // за бровкою, на плато, — далі вниз
                        if (h < rimY - 4f) break;                                     // провал (інший бік, глибокий яр)
                    }
                    float rise = rimY - shelfY;
                    if (rise < 0.8f) { d.slope = false; d.dir = dir; return true; } // низький берег — вистачить полички
                    float len = Mathf.Max(rise / grade, rimT + 2f);
                    float wTop = rng.Range(4f, 9f);
                    Vector2 end = back + dir * len;
                    if (!InsideArena(end, 3f + wTop * 0.5f) || OverCave(end, 3f)) continue;
                    if (HFast(end) < WFast(end) + 0.5f) continue;                     // кінець — на суші
                    d.slope = true; d.dir = dir; d.len = len; d.end = end;
                    d.topY = Mathf.Max(HFast(end), shelfY);
                    d.wBot = Mathf.Clamp(d.L * 0.9f, 6f, 16f);
                    d.wTop = wTop;
                    d.fade = rng.Range(5f, 9f);                                      // широкі м'які боки — не траншея
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Віяло-схил a → a + dir·len: висота від y0 до y1 (м'який S-профіль), ширина від wBot до wTop,
        /// боки згладжуються на fade, далекий кінець зливається із землею.
        /// </summary>
        internal void PaintFan(Vector2 a, Vector2 dir, float len, float y0, float y1, float wBot, float wTop, float fade)
        {
            Vector2 side = new Vector2(-dir.y, dir.x);
            float reach = Mathf.Max(wBot, wTop) * 0.5f + fade;
            Vector2 b = a + dir * len;
            ForCells(Vector2.Min(a, b) - Vector2.one * reach, Vector2.Max(a, b) + Vector2.one * reach, (i, p) =>
            {
                Vector2 q = p - a;
                float t = Vector2.Dot(q, dir) / len;
                if (t < -0.05f || t > 1.05f) return;
                float tc = Mathf.Clamp01(t);
                float hw = Mathf.Lerp(wBot, wTop, tc) * 0.5f;
                float v = Mathf.Abs(Vector2.Dot(q, side));
                if (v > hw + fade) return;
                float target = Mathf.Lerp(y0, y1, tc);                               // рівний ухил (S-профіль давав посередині ×1.5 крутіше)
                float wAcross = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(hw, hw + fade, v));
                float wAlong = 1f - Mathf.SmoothStep(0.85f, 1.05f, t);
                AddFlat(i, target, wAcross * wAlong);
            });
        }

        /// <summary>
        /// Поставити ключову будівлю на вже вирівняну поличку (TryPlace міряє сирий схил і поличку не бачить).
        /// </summary>
        internal bool PlaceOnShelf(string id, Vector2 xz, Vector2 face, float y, bool key)
        {
            GetSize(id, out float w, out float d);
            if (!InsideArena(xz, 0.5f * Mathf.Max(w, d))) return false;
            var box = new Box { c = xz, f = face, hl = d * 0.5f, hw = w * 0.5f };
            if (!BoxFree(box, 0.5f)) return false;
            _plan.objects.Add(new PlacedObject { id = id, position = new Vector3(xz.x, y, xz.y), yaw = Yaw(face), scale = 1f });
            _boxes.Add(box);
            if (key) _keyPts.Add(xz);
            _buildings.Add(new Vector3(xz.x, xz.y, 0.5f * Mathf.Max(w, d)));
            if (_roads != null) _roads.BlockRect(xz, face, d * 0.5f, w * 0.5f);
            PaintOriented(xz, face, d * 0.5f + 0.3f, w * 0.5f + 0.3f, (i, wgt) => { _plan.built[i] = 1f; _plan.trample[i] = Mathf.Max(_plan.trample[i], 0.3f); });
            return true;
        }

        internal void DetailsStage()
        {
            CrystalsOnSurface();
            if (!_plan.active || _villages.Count == 0) return;
            _hasShrine = false;
            _lampPts.Clear();
            _garlandSegs.Clear();
            System.Random S(string n) => PlanRng.Stream(_in.seed, "details_" + n);
            Graves(S("graves"));
            Lamps(S("lamps"));
            Signposts(S("signs"));
            Shrines(S("shrines"));
            PrayerFlags(S("flags"));
            FieldProps(S("fields"));
            Carts(S("carts"));
            Pens(S("pens"));
            Beehives(S("bees"));
            if (_plan.style != SettlementStyle.Arctic && !_plan.ruins && Abs >= 0.3f)
                Laundry(S("laundry"));
            if (_plan.style == SettlementStyle.Tropic && !_plan.ruins && Abs >= 0.25f)
                PaperLanterns(S("lanterns"));
            DesertWall(S("wall"));
            ShoreProps(S("shore"));
            Cargo(S("cargo"));
        }

        // ================================================================== спільне
        private List<PlacedObject> _housesTmp = new List<PlacedObject>();

        private List<PlacedObject> HouseObjects()
        {
            _housesTmp.Clear();
            foreach (var o in _plan.objects)
                if (o.id != null && (o.id.Contains("_house") || o.id.Contains("_ruin")) && o.id.StartsWith("bld_")) _housesTmp.Add(o);
            return _housesTmp;
        }

        private static Vector2 XZ(Vector3 p) => new Vector2(p.x, p.z);

        /// <summary>Справжня комора / клуня (не піч-купол пустелі й не сушарка риби в арктиці).</summary>
        private static bool IsBarn(string id) => id != null && id.Contains("_barn") && id != "bld_desert_barn" && id != "bld_arctic_barn";

        /// <summary>Від осі дороги вбік, доки не скінчиться дорога, і ще 0.7 м.</summary>
        private bool RoadEdge(Vector2 p, Vector2 perp, out Vector2 e)
        {
            e = p;
            if (_roads == null) return false;
            for (int i = 1; i < 26; i++)
            {
                Vector2 q = p + perp * (i * 0.25f);
                if (!_roads.IsRoad(q)) { e = q + perp * 0.7f; return true; }
            }
            return false;
        }

        /// <summary>Поставити дрібницю (з перевіркою місця) і, для руїн, нахилити.</summary>
        private bool Prop(string id, Vector2 xz, float yaw, float gap, float tiltDeg = 0f, System.Random rng = null)
        {
            if (!TryPlace(id, xz, yaw, gap, 2f, false, PlaceKind.Prop)) return false;
            if (tiltDeg > 0.01f && rng != null) TiltLast(Rot(Vector2.up, (float)rng.NextDouble() * 360f), tiltDeg);
            return true;
        }

        internal void TiltLast(Vector2 dir, float deg)
        {
            int k = _plan.objects.Count - 1;
            if (k < 0 || dir.sqrMagnitude < 1e-6f) return;
            dir.Normalize();
            float t = deg * Mathf.Deg2Rad;
            var o = _plan.objects[k];
            o.up = new Vector3(dir.x * Mathf.Sin(t), Mathf.Cos(t), dir.y * Mathf.Sin(t));
            _plan.objects[k] = o;
        }

        /// <summary>Кут Y для моделі, довгої по осі Z простору імпорту (огорожа, білизна, прапорці): її довжина — уздовж d.</summary>
        internal static float ZYaw(Vector2 d) => Yaw(Rot(d, 90f));

        private Vector2 PlazaOf(Village v) => v.plaza.sqrMagnitude > 0f || v.plazaR > 0f ? v.plaza : v.site;

        // ================================================================== 1. цвинтар
        /// <summary>Цвинтар із Pop ≥ 0.7 (і в руїнах — зарослий): за каплицею/дзвіницею/храмом або на краю села на схилі (непридатна земля).</summary>
        private void Graves(System.Random rng)
        {
            if (Abs < 0.7f || _plan.style == SettlementStyle.Arctic) return;
            int n = 2 + Mathf.RoundToInt(4f * Mathf.InverseLerp(0.7f, 1f, Abs));
            var cands = new List<(Vector2 c, float yaw, float s)>();
            foreach (var o in _plan.objects)
            {
                if (o.id != "lm_chapel" && o.id != "lm_belfry" && o.id != "lm_tropic_temple") continue;
                Vector2 f = Dir(o.yaw);
                GetSize(o.id, out float w, out float d);
                cands.Add((XZ(o.position) - f * (d * 0.5f + 7f * _k), o.yaw, 3f));
                cands.Add((XZ(o.position) + Rot(f, 90f) * (w * 0.5f + 6f * _k), o.yaw, 1f));
            }
            Village v = _villages[0];
            for (int i = 0; i < 16; i++)
            {
                Vector2 dd = Rot(Vector2.up, i * 22.5f + (float)rng.NextDouble() * 10f);
                Vector2 c = PlazaOf(v) + dd * (v.rv * (_plan.style == SettlementStyle.Desert ? 1.35f : 1.15f) + 4f);
                cands.Add((c, Yaw(dd), 1.5f - Mathf.Abs(Slope(c, 2f) - 0.2f) * 3f));
            }
            cands.Sort((x, y) => y.s.CompareTo(x.s));
            var cells = new List<Vector2>();
            foreach (var cand in cands)
            {
                Vector2 f = Dir(cand.yaw), s = Rot(f, 90f);
                int cols = 2, rows = Mathf.CeilToInt(n / 2f);
                cells.Clear();
                for (int r = 0; r < rows; r++)
                for (int q = 0; q < cols && cells.Count < n; q++)
                    cells.Add(cand.c + f * ((r - (rows - 1) * 0.5f) * 2.6f) + s * ((q - (cols - 1) * 0.5f) * 3.4f));
                bool ok = true;
                foreach (var q in cells) if (!SpotOk(q, 1.3f)) { ok = false; break; }
                if (!ok) continue;
                int got = 0;
                foreach (var q in cells)
                {
                    if (!TryPlace("prop_graves", q, cand.yaw + (float)rng.NextDouble() * 8f - 4f, 0.1f, 2f, false, PlaceKind.Prop)) continue;
                    got++;
                    if (_plan.ruins)
                    {
                        SinkLast((float)rng.NextDouble() * 0.15f + 0.1f, 0f, rng);
                        TiltLast(Rot(Vector2.up, (float)rng.NextDouble() * 360f), 3f + (float)rng.NextDouble() * 6f);
                    }
                }
                if (got < 2) continue;
                foreach (var q in cells) Occupy(q, 1.4f);
                if (_plan.ruins) PaintRuin(cand.c, 6f * _k, 0.8f);
                else PaintDisk(_plan.trample, cand.c, 4f * _k, 0.2f, 0.6f);
                Feature("cemetery");
                return;
            }
            Note("cemetery: no spot");
        }

        // ================================================================== 2. ліхтарі й лавки
        /// <summary>Мале містечко (Pop ≥ 0.9): ліхтарі по краю майдану й уздовж вулиць, лавки на майдані обличчям до центру.</summary>
        /// <summary>
        /// Ліхтарі: з Pop ≥ 0.4 (мале село) — довкола майдану й уздовж вулиць; чим більше село, тим густіше
        /// (крок 18 → 11 м, до 6 → 26 шт.); на кінцях мостів — з 0.65; лавки на майдані — з 0.9.
        /// У тропіках частину вуличних ліхтарів замінюють гірлянди паперових ліхтариків поперек дороги.
        /// </summary>
        private void Lamps(System.Random rng)
        {
            if (_plan.ruins || Abs < 0.4f) return;
            float t = Smooth(0.4f, 0.9f, Abs);
            bool tropic = _plan.style == SettlementStyle.Tropic;
            int lamps = 0, benches = 0, garlands = 0;
            foreach (var v in _villages)
            {
                if (v.placed < 4) continue;
                float pr = Mathf.Max(v.plazaR, 3f);
                int m = Abs >= 0.75f ? 5 : (Abs >= 0.55f ? 4 : 3);
                float a0 = (float)rng.NextDouble() * 360f;
                for (int i = 0; i < m; i++)
                {
                    Vector2 q = v.plaza + Rot(Vector2.up, a0 + i * 360f / m) * (pr + 0.9f);
                    if (SpotOk(q, 0.35f) && PlaceLamp(q)) lamps++;
                }
                if (Abs < 0.9f) continue;
                for (int i = 0; i < 3; i++)
                {
                    Vector2 d = Rot(Vector2.up, a0 + (i + 0.5f) * 360f / m);
                    Vector2 q = v.plaza + d * (pr + 0.7f);
                    if (SpotOk(q, 0.5f) && TryPlace("prop_bench", q, Yaw(-d), 0.1f)) benches++;
                }
            }
            if (_roads != null)
            {
                int budget = Mathf.RoundToInt(Mathf.Lerp(6f, 26f, t));
                float step = Mathf.Lerp(18f, 11f, t);
                int slot = 0;
                foreach (var line in _roads.lines)
                {
                    if (line.cls == RoadClass.Path || budget <= 0) continue;
                    float acc = 0f;
                    int side = 1;
                    for (int i = 1; i < line.pts.Count && budget > 0; i++)
                    {
                        Vector2 a = line.pts[i - 1], b = line.pts[i];
                        float L = (b - a).magnitude;
                        if (L < 1e-3f) continue;
                        acc += L;
                        if (acc < step) continue;
                        acc = 0f;
                        Village v = Nearest(b);
                        if ((v.plaza - b).magnitude > v.rv * 1.1f) continue;
                        Vector2 tan = (b - a) / L;
                        // Тропіки: кожне друге місце — гірлянда поперек дороги (якщо влізла), інакше — ліхтар.
                        if (tropic && (slot++ & 1) == 1 && RoadGarland(b, tan, rng, "prop_paper_lanterns", 6.47f, 15f, 35f)) { budget--; garlands++; continue; }
                        Vector2 perp = Rot(tan, 90f * side);
                        side = -side;
                        if (RoadEdge(b, perp, out Vector2 e) && SpotOk(e, 0.35f) && PlaceLamp(e)) { budget--; lamps++; }
                    }
                }
            }
            // Більше село: по ліхтарю з обох боків на кінцях мостів.
            if (_roads != null && Abs >= 0.65f)
                foreach (var b in _roads.bridges)
                    for (int e = 0; e < 2; e++)
                    {
                        Vector2 p = e == 0 ? b.ea : b.eb, q = e == 0 ? b.a : b.b;
                        if ((p - q).sqrMagnitude < 1e-4f) continue;
                        Vector2 tn = (q - p).normalized;
                        for (int sg = 1; sg >= -1; sg -= 2)
                            if (RoadEdge(p, Rot(tn, 90f * sg), out Vector2 le) && SpotOk(le, 0.35f) && PlaceLamp(le)) lamps++;
                    }
            if (lamps > 0) Feature("street_lamps");
            if (garlands > 0) Feature("paper_lanterns");
            Note($"lamps {lamps}, benches {benches}, garlands {garlands}");
        }

        private static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        // Ліхтарі й шнури поперек / уздовж доріг (гірлянди, прапорці): тримаємо між ними щонайменше MinGap м,
        // щоб гірлянда не проходила крізь ліхтар і шнури не перетинались. Списки малі (десятки) — перевірка дешева.
        private const float MinGap = 2f;
        private readonly List<Vector2> _lampPts = new List<Vector2>();
        private readonly List<(Vector2 a, Vector2 b)> _garlandSegs = new List<(Vector2, Vector2)>();

        private bool PlaceLamp(Vector2 q)
        {
            foreach (var sg in _garlandSegs)
                if (DistToSegment(q, sg.a, sg.b) < MinGap) return false;
            if (!TryPlace("prop_lamp", q, 0f, 0.1f)) return false;
            _lampPts.Add(q);
            return true;
        }

        private static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;

        private static float SegSegDist(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            Vector2 r = b - a, q = d - c;
            float den = Cross(r, q);
            if (Mathf.Abs(den) > 1e-6f)
            {
                float t = Cross(c - a, q) / den, u = Cross(c - a, r) / den;
                if (t >= 0f && t <= 1f && u >= 0f && u <= 1f) return 0f;   // перетинаються
            }
            return Mathf.Min(Mathf.Min(DistToSegment(a, c, d), DistToSegment(b, c, d)), Mathf.Min(DistToSegment(c, a, b), DistToSegment(d, a, b)));
        }

        /// <summary>Шнур a–b не ближче MinGap до ліхтарів та інших шнурів (і не перетинає їх).</summary>
        private bool StringGapOk(Vector2 a, Vector2 b)
        {
            foreach (var l in _lampPts)
                if (DistToSegment(l, a, b) < MinGap) return false;
            foreach (var sg in _garlandSegs)
                if (SegSegDist(a, b, sg.a, sg.b) < MinGap) return false;
            return true;
        }

        /// <summary>Відрізок (a–b) не проходить крізь слід будівлі чи поля (із зазором r) — перевірка кожні 0.4 м.</summary>
        private bool SegmentClear(Vector2 a, Vector2 b, float r)
        {
            float L = (b - a).magnitude;
            int n = Mathf.Max(2, Mathf.CeilToInt(L / 0.4f));
            for (int k = 0; k <= n; k++)
            {
                Vector2 q = Vector2.Lerp(a, b, k / (float)n);
                foreach (var bx in _boxes)
                    if (bx.Distance(q) < r) return false;
            }
            return true;
        }

        /// <summary>Шнур не проходить крізь дерева, які вже поставив план (садові).</summary>
        private bool SegmentTreeFree(Vector2 a, Vector2 b, float r)
        {
            foreach (var n in _plan.nature)
            {
                if (n.id == null || !n.id.StartsWith("tree_")) continue;
                if (DistToSegment(XZ(n.position), a, b) < r) return false;
            }
            return true;
        }

        /// <summary>
        /// Гірлянда (паперові ліхтарики, прапорці) поперек дороги в точці p: від узбіччя до узбіччя під кутом
        /// angMin…angMax° до перпендикуляра; довжина — масштабом моделі (0.7–1.5 від baseLen). Стовпці — поза дорогою.
        /// </summary>
        private bool RoadGarland(Vector2 p, Vector2 tan, System.Random rng, string id, float baseLen, float angMin, float angMax)
        {
            Vector2 perp = Rot(tan, 90f);
            if (!RoadEdge(p, perp, out Vector2 e1) || !RoadEdge(p, -perp, out Vector2 e2)) return false;
            for (int k = 0; k < 3; k++)
            {
                float ang = Mathf.Lerp(angMin, angMax, (float)rng.NextDouble()) * (rng.NextDouble() < 0.5 ? -1f : 1f);
                Vector2 d = Rot(perp, ang);
                float need = (e1 - e2).magnitude / Mathf.Cos(ang * Mathf.Deg2Rad) + 0.4f;
                if (need > baseLen * 1.5f) continue;
                float sc = Mathf.Clamp(need / baseLen, 0.7f, 1.5f);
                float half = 0.5f * baseLen * sc;
                Vector2 m = (e1 + e2) * 0.5f, a = m - d * half, b = m + d * half;
                if (!SpotOk(a, 0.3f) || !SpotOk(b, 0.3f)) continue;
                if (!SegmentClear(a, b, 0.3f) || !SegmentTreeFree(a, b, 1.5f)) continue;
                if (Mathf.Abs(H(a) - H(b)) > 0.8f) continue;
                if (!StringGapOk(a, b)) continue;
                PlaceModule(id, new Vector3(m.x, H(m), m.y), ZYaw(d), sc, 0f);
                Occupy(a, 0.35f); Occupy(b, 0.35f);
                _garlandSegs.Add((a, b));
                return true;
            }
            return false;
        }

        // ================================================================== паперові ліхтарики (тропіки)
        /// <summary>
        /// Тропіки з Pop ≥ 0.25: гірлянди поперек вулиць під кутом (крок ~13 м уздовж доріг села), від 2 до 6 штук
        /// (разом із тими, що замінили ліхтарі); якщо доріг замало — між хатами.
        /// </summary>
        private void PaperLanterns(System.Random rng)
        {
            int want = Mathf.RoundToInt(Mathf.Lerp(2f, 6f, Smooth(0.25f, 1f, Abs)));
            int got = 0;
            foreach (var o in _plan.objects) if (o.id == "prop_paper_lanterns") got++;
            if (_roads != null)
            {
                var spots = new List<(Vector2 p, Vector2 t)>();
                foreach (var line in _roads.lines)
                {
                    if (line.cls == RoadClass.Path) continue;
                    float acc = 6f;
                    for (int i = 1; i < line.pts.Count; i++)
                    {
                        Vector2 a = line.pts[i - 1], b = line.pts[i];
                        float L = (b - a).magnitude;
                        if (L < 1e-3f) continue;
                        acc += L;
                        if (acc < 13f) continue;
                        acc = 0f;
                        Village v = Nearest(b);
                        if ((v.plaza - b).magnitude > v.rv * 1.05f) continue;
                        spots.Add((b, (b - a) / L));
                    }
                }
                for (int i = spots.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (spots[i], spots[j]) = (spots[j], spots[i]); }
                foreach (var sp in spots)
                {
                    if (got >= want) break;
                    // Місце зайняте (ліхтар / інша гірлянда поруч) — пробуємо зсунути вздовж дороги на ±3 м.
                    if (RoadGarland(sp.p, sp.t, rng, "prop_paper_lanterns", 6.47f, 10f, 35f)
                        || RoadGarland(sp.p + sp.t * 3f, sp.t, rng, "prop_paper_lanterns", 6.47f, 10f, 35f)
                        || RoadGarland(sp.p - sp.t * 3f, sp.t, rng, "prop_paper_lanterns", 6.47f, 10f, 35f)) got++;
                }
            }
            if (got < want) Strings(rng, "prop_paper_lanterns", want - got, 6.47f);
            else if (got > 0) Feature("paper_lanterns");
        }

        // ================================================================== 3. вказівники
        /// <summary>Вказівники на розвилках, на в'їздах у село й біля мостів (до 8); у руїнах — похилені.</summary>
        private void Signposts(System.Random rng)
        {
            if (Abs < 0.3f || _roads == null) return;
            var pts = new List<(Vector2 p, Vector2 q)>();
            var lines = _roads.lines;
            for (int li = 0; li < lines.Count; li++)
            {
                var L = lines[li].pts;
                if (L.Count < 2) continue;
                for (int end = 0; end < 2; end++)
                {
                    Vector2 e = end == 0 ? L[0] : L[L.Count - 1];
                    Vector2 inner = end == 0 ? L[1] : L[L.Count - 2];
                    bool junction = false;
                    for (int lj = 0; lj < lines.Count && !junction; lj++)
                    {
                        if (lj == li) continue;
                        var M = lines[lj].pts;
                        for (int k = 1; k < M.Count - 1; k++) if ((M[k] - e).sqrMagnitude < 2.5f * 2.5f) { junction = true; break; }
                    }
                    if (junction) pts.Add((e, inner));
                }
            }
            foreach (var v in _villages)
                foreach (var line in lines)
                {
                    if (line.cls != RoadClass.Trunk) continue;
                    float R = v.rv * 1.15f;
                    for (int i = 1; i < line.pts.Count; i++)
                    {
                        float r0 = (line.pts[i - 1] - v.plaza).magnitude, r1 = (line.pts[i] - v.plaza).magnitude;
                        if ((r0 - R) * (r1 - R) < 0f) { pts.Add((line.pts[i], line.pts[i - 1])); break; }
                    }
                }
            foreach (var b in _roads.bridges) { pts.Add((b.ea, b.a)); pts.Add((b.eb, b.b)); }

            var sel = new List<(Vector2 p, Vector2 q)>();
            foreach (var t in pts)
            {
                bool far = true;
                foreach (var s in sel) if ((s.p - t.p).sqrMagnitude < 100f) { far = false; break; }
                if (far) sel.Add(t);
                if (sel.Count >= 10) break;
            }
            int got = 0;
            foreach (var t in sel)
            {
                Vector2 dir = (t.q - t.p).sqrMagnitude > 0.01f ? (t.q - t.p).normalized : Vector2.up;
                for (int sg = 1; sg >= -1; sg -= 2)
                {
                    if (!RoadEdge(t.p, Rot(dir, 90f * sg), out Vector2 e) || !SpotOk(e, 0.3f)) continue;
                    if (Prop("prop_signpost", e, Yaw(dir) + (float)rng.NextDouble() * 20f - 10f, 0.05f,
                             _plan.ruins ? 6f + (float)rng.NextDouble() * 10f : 0f, rng)) { got++; break; }
                }
            }
            Note($"signposts {got}/{sel.Count}");
        }

        // ================================================================== 4. святині
        /// <summary>Святиня біля колодязя (помірний, північ, гори) і при магістралі за селом (у горах — на найвищому місці дороги, «перевал»).</summary>
        private void Shrines(System.Random rng)
        {
            if (Abs < 0.25f) return;
            int want = 1 + (Abs >= 0.6f ? 1 : 0) + (rng.NextDouble() < 0.3 ? 1 : 0), got = 0;
            var st = _plan.style;
            if ((st == SettlementStyle.European || st == SettlementStyle.Alpine || st == SettlementStyle.North) && rng.NextDouble() < 0.6)
            {
                int wi = _plan.objects.FindIndex(o => o.id == "prop_well");
                if (wi >= 0)
                {
                    Vector2 w = XZ(_plan.objects[wi].position);
                    for (int i = 0; i < 8; i++)
                    {
                        Vector2 q = w + Rot(Vector2.up, (float)rng.NextDouble() * 360f) * 3.2f;
                        if (SpotOk(q, 0.8f) && Prop("prop_shrine", q, Yaw(w - q), 0.2f, _plan.ruins ? 8f : 0f, rng)) { got++; break; }
                    }
                }
            }
            if (_roads == null) return;
            Village v = _villages[0];
            var best = new List<(float s, Vector2 p, Vector2 q)>();
            foreach (var line in _roads.lines)
            {
                if (line.cls != RoadClass.Trunk) continue;
                for (int i = 1; i < line.pts.Count - 1; i += 2)
                {
                    float d = (line.pts[i] - v.plaza).magnitude;
                    if (d < v.rv * 1.3f || d > v.rv * 2.6f) continue;
                    float sc = st == SettlementStyle.Alpine ? H(line.pts[i]) : -d + (float)rng.NextDouble() * 5f;
                    best.Add((sc, line.pts[i], line.pts[i + 1]));
                }
            }
            best.Sort((x, y) => y.s.CompareTo(x.s));
            foreach (var b in best)
            {
                if (got >= want) break;
                Vector2 t = (b.q - b.p).normalized;
                if (!RoadEdge(b.p, Rot(t, rng.NextDouble() < 0.5 ? 90f : -90f), out Vector2 e) || !SpotOk(e, 0.8f)) continue;
                if (!Prop("prop_shrine", e, Yaw(b.p - e), 0.2f, _plan.ruins ? 4f + (float)rng.NextDouble() * 8f : 0f, rng)) continue;
                got++;
                _lastShrine = e; _lastShrineDir = t; _hasShrine = true;
            }
            if (got > 0) Feature("shrines");
        }

        // ================================================================== 5. молитовні прапорці
        /// <summary>Гори: шнури прапорців біля святині на перевалі й над дорогами (модель довга по Z, стовпці — по краях).</summary>
        private void PrayerFlags(System.Random rng)
        {
            if (_plan.style != SettlementStyle.Alpine || Abs < 0.25f || _roads == null) return;
            const float L = 6.89f;
            int want = 2 + Mathf.RoundToInt(4f * Smooth(0.25f, 1f, Abs)) + (_hasShrine ? 1 : 0);
            int wantAcross = Mathf.Max(1, Mathf.RoundToInt(want * 0.4f)), wantAlong = Mathf.RoundToInt(want * 0.25f);
            int across = 0, along = 0, slope = 0;

            // Точки на дорогах села (не стежки), перемішані.
            var spots = new List<(Vector2 p, Vector2 t)>();
            foreach (var line in _roads.lines)
            {
                if (line.cls == RoadClass.Path) continue;
                float acc = 4f;
                for (int i = 1; i < line.pts.Count; i++)
                {
                    Vector2 a = line.pts[i - 1], b = line.pts[i];
                    float l = (b - a).magnitude;
                    if (l < 1e-3f) continue;
                    acc += l;
                    if (acc < 9f) continue;
                    acc = 0f;
                    spots.Add((b, (b - a) / l));
                }
            }
            for (int i = spots.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (spots[i], spots[j]) = (spots[j], spots[i]); }

            // 1) Поперек дороги під кутом 15–40°.
            foreach (var sp in spots)
            {
                if (across >= wantAcross) break;
                if (RoadGarland(sp.p, sp.t, rng, "prop_prayer_flags", L, 15f, 40f)
                    || RoadGarland(sp.p + sp.t * 3f, sp.t, rng, "prop_prayer_flags", L, 15f, 40f)) { RuinTilt(rng); across++; }
            }
            // 2) Уздовж дороги, на узбіччі (злегка під кутом до осі).
            foreach (var sp in spots)
            {
                if (along >= wantAlong) break;
                Vector2 perp = Rot(sp.t, rng.NextDouble() < 0.5 ? 90f : -90f);
                if (!RoadEdge(sp.p, perp, out Vector2 e)) continue;
                Vector2 m = e + perp * 0.6f;
                Vector2 d = Rot(sp.t, Mathf.Lerp(-12f, 12f, (float)rng.NextDouble()));
                if (TryFlags(m, d, L, Mathf.Lerp(0.8f, 1.1f, (float)rng.NextDouble()), 0.6f, true)) { RuinTilt(rng); along++; }
            }
            // 3) На схилах біля села й біля святині: з нижчого стовпа на вищий (нахил до 16°) — «зі стовпа на скелю».
            var tries = new List<Vector2>();
            if (_hasShrine) tries.Add(_lastShrine);
            foreach (var v in _villages)
                for (int k = 0; k < 10; k++)
                    tries.Add(v.site + Rot(Vector2.up, (float)rng.NextDouble() * 360f) * (v.rv * Mathf.Lerp(0.6f, 1.6f, (float)rng.NextDouble())));
            foreach (var sp in spots) tries.Add(sp.p + Rot(sp.t, 90f) * (rng.NextDouble() < 0.5 ? 6f : -6f));
            int wantSlope = want - across - along;
            foreach (var p in tries)
            {
                if (slope >= wantSlope) break;
                if (!InsideArena(p, 4f)) continue;
                // Напрям — уздовж схилу (вгору), з відхиленням: так видно, що шнур іде з низу на висоту.
                float hx = H(p + new Vector2(1f, 0f)) - H(p - new Vector2(1f, 0f)), hz = H(p + new Vector2(0f, 1f)) - H(p - new Vector2(0f, 1f));
                Vector2 g = new Vector2(hx, hz);
                bool steep = g.magnitude > 0.4f;
                Vector2 d = steep ? Rot(g.normalized, Mathf.Lerp(-35f, 35f, (float)rng.NextDouble())) : Rot(Vector2.up, (float)rng.NextDouble() * 360f);
                if (TryFlags(p, d, L, Mathf.Lerp(0.8f, 1.2f, (float)rng.NextDouble()), steep ? 1.9f : 0.8f, false)) { RuinTilt(rng); slope++; }
            }
            if (across + along + slope > 0) Feature("prayer_flags");
            Note($"prayer flags: across {across}, along {along}, slope {slope}");
        }

        private void RuinTilt(System.Random rng)
        {
            if (!_plan.ruins) return;
            var o = _plan.objects[_plan.objects.Count - 1];
            TiltLast(Rot(Rot(Dir(o.yaw), -90f), 90f), 4f + (float)rng.NextDouble() * 6f);
        }

        /// <summary>
        /// Прапорці від a до b (центр m, напрям d): стовпці на вільній суші, не на дорозі (крім «уздовж» — тоді лише
        /// стовпці поза дорогою), не крізь будівлі; різниця висот кінців — до maxDh (SettleProps нахиляє шнур).
        /// </summary>
        private bool TryFlags(Vector2 m, Vector2 d, float L, float sc, float maxDh, bool roadside)
        {
            float half = 0.5f * L * sc;
            Vector2 a = m - d * half, b = m + d * half;
            if (!InsideArena(a, 0.5f) || !InsideArena(b, 0.5f)) return false;
            if (!Free(a, 0.4f) || !Free(b, 0.4f) || _roads.IsRoad(a) || _roads.IsRoad(b)) return false;
            if (!roadside && _roads.IsRoad(m)) return false;
            float ha = H(a), hb = H(b), hm = H(m);
            if (Mathf.Min(ha, hb) < W(a) + 0.3f || Mathf.Min(ha, hb) < W(b) + 0.3f) return false;
            if (Mathf.Abs(ha - hb) > maxDh) return false;
            if (hm > 0.5f * (ha + hb) + 0.6f) return false;                 // горб посередині — шнур ліг би на землю
            if (!SegmentClear(a, b, 0.4f) || !SegmentTreeFree(a, b, 1.2f) || !StringGapOk(a, b)) return false;
            PlaceModule("prop_prayer_flags", new Vector3(m.x, Mathf.Min(ha, hb) + 1.4f, m.y), ZYaw(d), sc, 0f);
            Occupy(a, 0.4f); Occupy(b, 0.4f);
            _garlandSegs.Add((a, b));
            return true;
        }

        private bool InsideArena(Vector2 p, float m) => Mathf.Abs(p.x) < _half - m && Mathf.Abs(p.y) < _half - m;

        /// <summary>Над печерою: біля отвору (сітка місцевості) або над залою (еліпс зали з запасом) — тераси й поля тут не ставимо.</summary>
        internal bool OverCave(Vector2 p, float r)
        {
            var m = _map;
            if (m != null && m.anyHole)
            {
                int i = m.Index(p);
                if (i >= 0 && m.hdist[i] < r + 2.5f) return true;
            }
            if (_shape.hallStrength > 0.05f)
            {
                var hc = _shape.hallCenter; var hr = _shape.hallRadii;
                float dx = (p.x - hc.x) / (hr.x + r + 3f), dz = (p.y - hc.z) / (hr.z + r + 3f);
                if (dx * dx + dz * dz < 1f && H(p) > _shape.hallFloorY) return true;
            }
            return false;
        }

        private bool OnField(Vector2 p, float r)
        {
            for (int k = 0; k < 5; k++)
            {
                Vector2 q = k == 4 ? p : p + Rot(Vector2.up, k * 90f) * r;
                int i = CellIndex(q);
                if (i >= 0 && _plan.field[i] > 0.1f) return true;
            }
            return false;
        }

        // ================================================================== 6–7. опудала й копиці
        private void FieldProps(System.Random rng)
        {
            if (_plan.ruins) return;
            int crows = 0, stacks = 0;
            // Опудала й копиці — і на звичайних полях (раніше смуги записував лише рисовий чек). Звичайних смуг багато
            // (поле — квартал смуг), тож шанс на смугу менший; копиця — біля звичайних полів частіше, ніж біля чеків.
            foreach (var fs in _fieldStrips)
            {
                Vector2 side = Rot(fs.d, 90f);
                if (rng.NextDouble() < (fs.paddy ? 0.78 : 0.3))
                {
                    Vector2 q = fs.c + fs.d * ((float)rng.NextDouble() * 0.8f - 0.4f) * fs.hl + side * ((float)rng.NextDouble() * 0.6f - 0.3f) * fs.hw;
                    if (H(q) > W(q) + 0.2f) { PlaceModule("prop_scarecrow", new Vector3(q.x, H(q) + 0.02f, q.y), (float)rng.NextDouble() * 360f, 1f, 0.5f); crows++; }
                }
                if (rng.NextDouble() < (fs.paddy ? 0.35 : 0.45))
                    for (int sg = 1; sg >= -1; sg -= 2)
                    {
                        Vector2 q = fs.c + fs.d * (sg * (fs.hl + 2.4f)) + side * (((float)rng.NextDouble() - 0.5f) * fs.hw);
                        if (OnField(q, 1.3f)) continue;                          // копиця — на межі, не в посівах
                        if (SpotOk(q, 1.2f) && Prop("prop_haystack", q, (float)rng.NextDouble() * 360f, 0.2f)) { stacks++; break; }
                    }
            }
            // Сінник у горах і на півночі: копиця за коморою.
            if (_plan.style == SettlementStyle.Alpine || _plan.style == SettlementStyle.North || _plan.style == SettlementStyle.European)
                foreach (var o in new List<PlacedObject>(_plan.objects))
                {
                    if (!IsBarn(o.id) || rng.NextDouble() > 0.35) continue;
                    Vector2 f = Dir(o.yaw);
                    GetSize(o.id, out _, out float d);
                    Vector2 q = XZ(o.position) - f * (d * 0.5f + 1.8f);
                    if (SpotOk(q, 1.2f) && TryPlace("prop_haystack", q, (float)rng.NextDouble() * 360f, 0.2f)) stacks++;
                }
            if (crows + stacks > 0) Note($"fields: scarecrows {crows}, haystacks {stacks}");
        }

        // ================================================================== 8. вози
        private void Carts(System.Random rng)
        {
            var hs = new List<PlacedObject>(HouseObjects());
            if (Abs < 0.3f || hs.Count == 0) return;
            int want = Mathf.Max(1, Mathf.RoundToInt(hs.Count / 4.6f)), got = 0;
            var pool = new List<PlacedObject>();
            foreach (var o in _plan.objects) if (IsBarn(o.id)) pool.Add(o);
            pool.AddRange(hs);
            for (int i = pool.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (pool[i], pool[j]) = (pool[j], pool[i]); }
            foreach (var o in pool)
            {
                if (got >= want) break;
                Vector2 f = Dir(o.yaw);
                GetSize(o.id, out float w, out _);
                for (int sg = 1; sg >= -1; sg -= 2)
                {
                    Vector2 q = XZ(o.position) + Rot(f, 90f * sg) * (w * 0.5f + 2f);
                    if (!SpotOk(q, 1.6f)) continue;
                    if (Prop("prop_cart", q, o.yaw + (float)rng.NextDouble() * 40f - 20f, 0.2f, _plan.ruins ? 10f + (float)rng.NextDouble() * 12f : 0f, rng))
                    {
                        if (_plan.ruins) SinkLast(0.15f, 0f, rng);
                        got++;
                        break;
                    }
                }
            }
        }

        // ================================================================== 9. загони
        /// <summary>Загін 6×6 м із секцій prop_pen (по 3 м, довгі по Z) за хутором; арктика — для оленів. Одна секція — хвіртка.</summary>
        private void Pens(System.Random rng)
        {
            var st = _plan.style;
            if (Abs < 0.25f || (st != SettlementStyle.European && st != SettlementStyle.North && st != SettlementStyle.Alpine && st != SettlementStyle.Arctic)) return;
            if (_plan.ruins && _in.population < -0.4f) return;
            int want = 1 + (Abs >= 0.7f ? 1 : 0) + (rng.NextDouble() < 0.3 ? 1 : 0), got = 0;
            float seg = FenceLength("prop_pen");
            var hs = new List<PlacedObject>(HouseObjects());
            for (int i = hs.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (hs[i], hs[j]) = (hs[j], hs[i]); }
            for (int t = 0; t < hs.Count + 8 && got < want; t++)
            {
                Vector2 c; float yaw;
                if (t >= hs.Count)
                {
                    Village v = _villages[0];
                    c = v.plaza + Rot(Vector2.up, (float)rng.NextDouble() * 360f) * (v.rv + 6f);
                    yaw = (float)rng.NextDouble() * 360f;
                }
                else
                {
                    var o = hs[t];
                    GetSize(o.id, out _, out float d);
                    c = XZ(o.position) - Dir(o.yaw) * (d * 0.5f + 7.5f);
                    yaw = o.yaw;
                }
                if (!SpotOk(c, seg * 1.45f) || Slope(c, 3f) > 0.18f) continue;
                Vector2 f = Dir(yaw);
                int gate = rng.Next(8), k = 0;
                float y0 = H(c);
                for (int sd = 0; sd < 4; sd++)
                {
                    Vector2 sdir = Rot(f, sd * 90f);
                    for (int j = 0; j < 2; j++, k++)
                    {
                        if (k == gate || (_plan.ruins && rng.NextDouble() < 0.5)) continue;
                        Vector2 q = c + sdir * seg + Rot(sdir, 90f) * ((j - 0.5f) * seg);
                        PlaceModule("prop_pen", new Vector3(q.x, H(q), q.y), ZYaw(Rot(sdir, 90f)));
                    }
                }
                Occupy(c, seg * 1.45f);
                PaintDisk(_plan.trample, c, seg * 1.2f, 0.45f, 0.6f);
                got++;
            }
            if (got > 0) Feature("pens");
        }

        // ================================================================== 10. вулики
        private void Beehives(System.Random rng)
        {
            var st = _plan.style;
            if (_plan.ruins || Abs < 0.3f || st == SettlementStyle.Desert || st == SettlementStyle.Arctic) return;
            int want = 1 + (rng.NextDouble() < 0.3 ? 1 : 0), got = 0;
            // Біля садового дерева, якщо є; інакше — за хатою.
            foreach (var n in _plan.nature)
            {
                if (got >= want) break;
                if (n.id != "tree_orchard") continue;
                Vector2 t = XZ(n.position);
                for (int i = 0; i < 6; i++)
                {
                    Vector2 q = t + Rot(Vector2.up, (float)rng.NextDouble() * 360f) * 3f;
                    if (SpotOk(q, 2.1f) && Prop("prop_beehives", q, (float)rng.NextDouble() * 360f, 0.3f)) { got++; break; }
                }
            }
            var hs = new List<PlacedObject>(HouseObjects());
            for (int i = 0; i < Mathf.Min(6, hs.Count) && got < want; i++)
            {
                var o = hs[rng.Next(hs.Count)];
                GetSize(o.id, out _, out float d);
                Vector2 f = Dir(o.yaw);
                Vector2 q = XZ(o.position) - f * (d * 0.5f + 9f) + Rot(f, 90f) * ((float)rng.NextDouble() * 8f - 4f);
                if (SpotOk(q, 2.1f) && Prop("prop_beehives", q, o.yaw, 0.3f)) got++;
            }
        }

        // ================================================================== білизна
        /// <summary>
        /// Сушарки білизни у дворах: за хатою чи збоку від неї, паралельно стіні, групою з 1–3 шнурів через ~1.3 м
        /// (паралельно один одному). Кожен шнур перевіряється по всій довжині: не крізь будівлі й поля, не на дорозі,
        /// не крізь садові дерева, стовпці — на вільній рівній землі. Груп — від кількості хат (1–4).
        /// </summary>
        private void Laundry(System.Random rng)
        {
            const float baseLen = 3.47f;
            var hs = new List<PlacedObject>(HouseObjects());
            for (int i = hs.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (hs[i], hs[j]) = (hs[j], hs[i]); }
            int groups = Mathf.Clamp(Mathf.RoundToInt(hs.Count / 6f), 1, 4), got = 0, lines = 0;
            foreach (var h in hs)
            {
                if (got >= groups) break;
                if (h.id.Contains("_ruin")) continue;
                GetSize(h.id, out float w, out float dd);
                Vector2 c = XZ(h.position), f = Dir(h.yaw), sd = Rot(f, 90f);
                // Варіанти: позаду (шнур уздовж ширини хати), ліворуч / праворуч (уздовж глибини).
                int first = rng.Next(3);
                for (int v = 0; v < 3; v++)
                {
                    int k = (first + v) % 3;
                    Vector2 outDir = k == 0 ? -f : (k == 1 ? sd : -sd);
                    float off = (k == 0 ? dd : w) * 0.5f + 1.5f;
                    Vector2 along = k == 0 ? sd : f;
                    int want = 1 + (rng.NextDouble() < 0.6 ? 1 : 0) + (rng.NextDouble() < 0.3 ? 1 : 0);
                    float sc = Mathf.Lerp(0.85f, 1.1f, (float)rng.NextDouble());
                    float half = 0.5f * baseLen * sc;
                    float shift = ((float)rng.NextDouble() - 0.5f) * 1.2f;
                    int placedHere = 0;
                    for (int n = 0; n < want; n++)
                    {
                        Vector2 m = c + outDir * (off + n * 1.3f) + along * shift;
                        Vector2 a = m - along * half, b = m + along * half;
                        if (!SpotOk(a, 0.3f) || !SpotOk(b, 0.3f) || !SpotOk(m, 0.4f)) break;
                        if (!SegmentClear(a, b, 0.45f) || !SegmentTreeFree(a, b, 1.5f)) break;
                        if (_roads != null && (_roads.IsRoad(m + along * (half * 0.5f)) || _roads.IsRoad(m - along * (half * 0.5f)))) break;
                        if (Mathf.Abs(H(a) - H(b)) > 0.6f) break;
                        PlaceModule("prop_laundry", new Vector3(m.x, H(m), m.y), ZYaw(along), sc, 0f);
                        Occupy(a, 0.3f); Occupy(b, 0.3f); Occupy(m, 0.5f);
                        PaintOriented(m, along, half, 0.9f, (i2, wt) => _plan.built[i2] = Mathf.Max(_plan.built[i2], wt > 0f ? 1f : 0f));
                        placedHere++;
                    }
                    if (placedHere > 0) { got++; lines += placedHere; break; }
                }
            }
            if (lines > 0) Feature("laundry");
            Note($"laundry groups {got}, lines {lines}");
        }

        // ================================================================== 11–12. шнури між хатами
        /// <summary>Білизна / паперові ліхтарики на шнурі між двома сусідніми хатами (довжина — під проміжок, масштаб 0.75–1.5).</summary>
        private void Strings(System.Random rng, string id, int want, float baseLen)
        {
            var hs = new List<PlacedObject>(HouseObjects());
            var pairs = new List<(double r, int a, int b, float gap)>();
            for (int i = 0; i < hs.Count; i++)
            for (int j = i + 1; j < hs.Count; j++)
            {
                GetSize(hs[i].id, out float wa, out float da);
                GetSize(hs[j].id, out float wb, out float db);
                float gap = (XZ(hs[i].position) - XZ(hs[j].position)).magnitude - 0.5f * Mathf.Min(wa, da) - 0.5f * Mathf.Min(wb, db);
                if (gap > 2f && gap < baseLen * 1.35f) pairs.Add((rng.NextDouble(), i, j, gap));
            }
            pairs.Sort((x, y) => x.r.CompareTo(y.r));
            int got = 0;
            foreach (var pr in pairs)
            {
                if (got >= want) break;
                Vector2 a = XZ(hs[pr.a].position), b = XZ(hs[pr.b].position);
                Vector2 d = (b - a).normalized;
                GetSize(hs[pr.a].id, out float wa, out float da);
                Vector2 m = a + d * (0.5f * Mathf.Min(wa, da) + pr.gap * 0.5f);
                if (!SpotOk(m, 0.5f)) continue;
                if (_roads != null && (_roads.IsRoad(m + d * (pr.gap * 0.4f)) || _roads.IsRoad(m - d * (pr.gap * 0.4f)))) continue;
                float sc = Mathf.Clamp((pr.gap + 0.6f) / baseLen, 0.75f, 1.5f);
                float half = 0.5f * baseLen * sc;
                // Шнур не проходить крізь дерева (садові й ті, що вже поставив план).
                bool tree = false;
                foreach (var n in _plan.nature)
                {
                    if (n.id == null || !n.id.StartsWith("tree_")) continue;
                    if (DistToSegment(XZ(n.position), m - d * half, m + d * half) < 1.8f) { tree = true; break; }
                }
                if (tree) continue;
                if (!StringGapOk(m - d * half, m + d * half)) continue;
                PlaceModule(id, new Vector3(m.x, H(m), m.y), ZYaw(d), sc, 0.6f);
                _garlandSegs.Add((m - d * half, m + d * half));
                // Під шнуром — «забудовано»: розсіяні дерева й кущі тут не виростуть.
                PaintOriented(m, d, half, 0.9f, (i, w) => _plan.built[i] = Mathf.Max(_plan.built[i], w > 0f ? 1f : 0f));
                got++;
            }
            if (got > 0) Feature(id == "prop_laundry" ? "laundry" : "paper_lanterns");
        }

        // ================================================================== 13. мур пустелі
        /// <summary>Пустеля з Pop ≥ 0.7: глинобитний мур колом довкола ядра (80-й перцентиль хат + 3 м), брама — там, де дорога.</summary>
        private void DesertWall(System.Random rng)
        {
            if (_plan.style != SettlementStyle.Desert || Abs < 0.7f) return;
            Village v = _villages[0];
            var ds = new List<float>();
            foreach (var o in HouseObjects())
            {
                float dd = (XZ(o.position) - v.plaza).magnitude;
                if (dd > v.rv * 2f) continue;
                GetSize(o.id, out float w, out float d);
                ds.Add(dd + 0.5f * Mathf.Max(w, d));
            }
            if (ds.Count < 4) return;
            ds.Sort();
            float R = Mathf.Clamp(ds[(int)(ds.Count * 0.8f)] + 3f, 10f, v.rv * 1.6f);
            float L = FenceLength("bld_desert_fence");
            int n = Mathf.FloorToInt(2f * Mathf.PI * R / L), got = 0;
            for (int i = 0; i < n; i++)
            {
                float ang = i * 360f / n;
                Vector2 q = v.plaza + Rot(Vector2.up, ang) * R;
                Vector2 t = Rot(Vector2.up, ang + 90f);
                if (_roads != null && (_roads.IsRoad(q) || _roads.IsRoad(q + t) || _roads.IsRoad(q - t))) continue;   // брама
                if (_plan.ruins && rng.NextDouble() < 0.5) continue;
                // Хата на лінії муру — мур огинає її зовні (до +3.6 м), а не уривається.
                for (int k = 0; k < 4; k++)
                {
                    Vector2 qk = v.plaza + Rot(Vector2.up, ang) * (R + k * 1.2f);
                    if (k > 0 && _roads != null && _roads.IsRoad(qk)) break;
                    if (TryPlace("bld_desert_fence", qk, ZYaw(t), -0.4f)) { got++; break; }
                }
            }
            if (got > 0) Feature("desert_wall");
            Note($"desert wall {got}/{n}");
        }

        // ================================================================== 14–15. біля води
        /// <summary>Човни, витягнуті на берег біля села (усі стилі, крім пустелі); арктика — сушарки (net_rack). Руїни — перекинуті човни.</summary>
        private void ShoreProps(System.Random rng)
        {
            var st = _plan.style;
            if (Abs < 0.25f || st == SettlementStyle.Desert) return;            // човни — біля води в усіх стилях, крім пустелі
            Village v = _villages[0];
            float R = v.rv + 16f;
            var cands = new List<(float d, Vector2 q, Vector2 tw)>();
            for (int i = 0; i < 48; i++)
            for (int j = 0; j < 6; j++)
            {
                Vector2 q = v.plaza + Rot(Vector2.up, i * 7.5f) * Mathf.Lerp(v.rv * 0.6f, R, j / 5f);
                if (!InsideArena(q, 2f)) continue;
                float h = H(q), w = W(q);
                if (w < -1e5f || h - w < 0.05f || h - w > 1.4f) continue;
                Vector2 g = Gradient(q);
                if (g.sqrMagnitude < 1e-6f) continue;
                cands.Add(((q - v.plaza).magnitude, q, -g.normalized));
            }
            cands.Sort((x, y) => x.d.CompareTo(y.d));
            int want = 1 + (Abs > 0.6f ? 1 : 0), got = 0;
            string id = st == SettlementStyle.Arctic ? "net_rack" : "boat_small";
            foreach (var c in cands)
            {
                if (got >= want) break;
                if (id == "boat_small")
                {
                    if (!SpotOk(c.q, 1.3f) || !TryPlace(id, c.q, Yaw(c.tw) + (float)rng.NextDouble() * 40f - 20f, 0.3f)) continue;
                    var o = _plan.objects[_plan.objects.Count - 1];
                    if (_plan.ruins)
                    {
                        // Перекинутий: днищем догори, на висоту борту.
                        o.up = Vector3.down; o.position.y += 0.42f;
                    }
                    else o.up = new Vector3(c.tw.x * 0.08f, 1f, c.tw.y * 0.08f).normalized;   // носом трохи до води
                    _plan.objects[_plan.objects.Count - 1] = o;
                    got++;
                }
                else if (SpotOk(c.q, 1.4f) && TryPlace(id, c.q, ZYaw(Rot(c.tw, 90f)), 0.3f)) got++;
            }
        }

        // ================================================================== кристали на поверхні
        /// <summary>«Дивний» світ (|Anomaly| ≥ 0.7): кілька кристалевих друз на скелястих схилах (світять завжди).</summary>
        private void CrystalsOnSurface()
        {
            float a = Mathf.Abs(_in.anomaly);
            if (a < 0.7f || _hmap == null) return;
            var rng = PlanRng.Stream(_in.seed, "details_crystals");
            int want = Mathf.RoundToInt(Mathf.Lerp(3f, 8f, Mathf.InverseLerp(0.7f, 1f, a)) * Mathf.Clamp(_in.arena / 100f, 0.5f, 1.6f));
            int got = 0;
            for (int t = 0; t < want * 30 && got < want; t++)
            {
                Vector2 p = new Vector2(((float)rng.NextDouble() * 2f - 1f) * (_half - 3f), ((float)rng.NextDouble() * 2f - 1f) * (_half - 3f));
                float h = HFast(p);
                if (h < -900f || h < WFast(p) + 0.4f) continue;
                float sl = Slope(p, 1.2f);
                if (sl < 0.35f || sl > 1.4f || !Free(p, 1.2f)) continue;
                if (_roads != null && _roads.IsRoad(p)) continue;
                Vector2 g = Gradient(p) * 0.25f;
                int cnt = 1 + rng.Next(3);
                for (int k = 0; k < cnt; k++)
                {
                    Vector2 q = p + Rot(Vector2.up, (float)rng.NextDouble() * 360f) * ((float)rng.NextDouble() * 1.2f);
                    PlaceModule("cave_crystals", new Vector3(q.x, H(q) - 0.1f, q.y), (float)rng.NextDouble() * 360f, 0.8f + (float)rng.NextDouble() * 0.8f, 0f);
                    // Друза росте з нормалі схилу, трохи вертикальніше.
                    var o = _plan.objects[_plan.objects.Count - 1];
                    o.up = new Vector3(-g.x * 0.6f, 1f, -g.y * 0.6f).normalized;
                    _plan.objects[_plan.objects.Count - 1] = o;
                }
                Occupy(p, 1.5f);
                got++;
            }
            if (got > 0) Feature("anomaly_crystals");
        }

        // ================================================================== осмислені купки вантажу
        /// <summary>Ящики/бочки під бічною стіною хати, ближче до заднього кута (а не навмання по колу).</summary>
        internal void WallClutter(Vector2 pos, Vector2 front, string houseId, System.Random rng)
        {
            GetSize(houseId, out float w, out float d);
            float sg = rng.NextDouble() < 0.5 ? 1f : -1f;
            Vector2 side = Rot(front, 90f) * sg;
            int items = 1 + (rng.NextDouble() < 0.45 ? 1 : 0);
            string first = rng.NextDouble() < 0.5 ? "prop_barrel" : "prop_crates";
            for (int k = 0; k < items; k++)
            {
                string id = k == 0 ? first : (first == "prop_barrel" ? "prop_crates" : "prop_barrel");
                GetSize(id, out float iw, out float id_);
                float off = w * 0.5f + 0.5f * Mathf.Max(iw, id_) + 0.15f;
                Vector2 q = pos + side * off - front * (d * 0.2f + k * 1.35f);
                if (!SpotOk(q, 0.5f)) continue;
                Prop(id, q, Yaw(front) + (float)rng.NextDouble() * 20f - 10f, 0.05f);
            }
        }

        /// <summary>
        /// Вантаж там, де він має сенс: біля ринку, на березі біля початку пірса, біля входу в шахту, клуні й млина,
        /// біля рибальської хати. Ящики/бочки (і віз біля ринку й шахти).
        /// </summary>
        private void Cargo(System.Random rng)
        {
            if (_plan.ruins || Abs < 0.3f) return;
            var spots = new List<(Vector2 p, float r, int n, bool cart)>();
            foreach (var o in _plan.objects)
            {
                if (o.id == null) continue;
                Vector2 p = XZ(o.position);
                if (o.id == "lm_market") spots.Add((p, 5.2f, 3, true));
                else if (o.id == "pier_start") spots.Add((p, 2.6f, 2, false));
                else if (o.id == "mine_entrance_rock") spots.Add((p, 5f, 2, true));
                else if (o.id == "lm_watermill") spots.Add((p, 6f, 2, false));
                else if (o.id == "bld_coast_house") spots.Add((p, 5.6f, 1, false));
                else if (IsBarn(o.id) && rng.NextDouble() < 0.4) spots.Add((p, FootRadius(o.id) + 1.2f, 1, false));
            }
            int got = 0;
            foreach (var sp in spots)
            {
                int n = sp.n + (rng.NextDouble() < 0.3 ? 1 : 0);
                float a0 = (float)rng.NextDouble() * 360f;
                bool cart = sp.cart && rng.NextDouble() < 0.6;
                for (int k = 0, t = 0; k < n + (cart ? 1 : 0) && t < 24; t++)
                {
                    bool isCart = cart && k == n;
                    string id = isCart ? "prop_cart" : rng.NextDouble() < 0.5 ? "prop_barrel" : "prop_crates";
                    // Купкою: наступний — поруч із попереднім (кут змінюється мало).
                    Vector2 dir = Rot(Vector2.up, a0 + t * 23f);
                    Vector2 q = sp.p + dir * (sp.r + (isCart ? 1.4f : 0.4f) + (t / 8) * 0.8f);
                    if (!SpotOk(q, isCart ? 1.5f : 0.55f)) continue;
                    if (Prop(id, q, Yaw(isCart ? Rot(dir, 90f) : -dir) + (float)rng.NextDouble() * 16f - 8f, 0.05f)) { k++; got++; }
                }
            }
            if (got > 0) Note($"cargo {got}");
        }

        // ================================================================== осідання дрібниць
        private static readonly HashSet<string> s_TiltProps = new HashSet<string>
            { "prop_cart", "prop_crates", "prop_barrel", "prop_graves", "prop_haystack", "prop_beehives", "prop_bench", "prop_campfire", "prop_tent", "prop_pen", "net_rack" };
        private static readonly HashSet<string> s_UprightProps = new HashSet<string>
            { "prop_lamp", "prop_signpost", "prop_shrine", "prop_scarecrow" };
        private static readonly HashSet<string> s_StringProps = new HashSet<string>
            { "prop_laundry", "prop_paper_lanterns", "prop_prayer_flags" };
        /// <summary>Лінійні (огорожа, загін) — сусідні секції стикуються, їх не перевіряємо на накладання.</summary>
        private static bool IsLine(string id) => id == "prop_pen" || (id != null && id.Contains("fence"));

        private bool OnRoadRaster(Vector2 p, float r)
        {
            var road = _plan.road;
            if (road == null) return false;
            for (int k = 0; k < 5; k++)
            {
                Vector2 q = k == 4 ? p : p + Rot(Vector2.up, k * 90f + 45f) * r;
                int i = CellIndex(q);
                if (i >= 0 && road[i] > 0.35f) return true;
            }
            return false;
        }

        /// <summary>
        /// Після доріг і тераформу: дрібні предмети (вози, ящики, бочки, надгробки, копиці, лавки, ліхтарі, вказівники…)
        /// не стоять на дорозі (зсув до 3 м або прибрати), не накладаються один на одного, сідають на остаточну землю
        /// (без левітації: зберігається задуманий «осад»), а ті, що можуть, — лягають за схилом (до 22°).
        /// Прототип — sim/settle.py.
        /// </summary>
        internal void SettleProps()
        {
            var objs = _plan.objects;
            var keep = new List<PlacedObject>(objs.Count);
            var placed = new List<Vector3>();
            int nudged = 0, removed = 0;
            const float MaxTilt = 22f;
            foreach (var src in objs)
            {
                var o = src;
                string id = o.id;
                bool tilt = id != null && s_TiltProps.Contains(id), upright = id != null && s_UprightProps.Contains(id), str = id != null && s_StringProps.Contains(id);
                if (id == "boat_small" || id == "boat_sail")
                {
                    // Човен на суші (березі) лягає точно за поверхнею — повний нахил схилу, без обмеження;
                    // на воді й на настилі — не чіпаємо.
                    Vector2 bp = XZ(o.position);
                    float gb = Terraformed(bp);
                    if (gb >= W(bp) + 0.05f && Mathf.Abs(gb - o.position.y) < 1.6f)
                    {
                        const float sb = 1.3f;   // ~півдовжини човна: нахил по всьому корпусу, а не в точці
                        float hx = Terraformed(bp + new Vector2(sb, 0f)) - Terraformed(bp - new Vector2(sb, 0f));
                        float hz = Terraformed(bp + new Vector2(0f, sb)) - Terraformed(bp - new Vector2(0f, sb));
                        Vector3 n = new Vector3(-hx / (2f * sb), 1f, -hz / (2f * sb)).normalized;
                        bool overturned = o.up.sqrMagnitude > 1e-4f && o.up.y < -0.5f;
                        o.up = overturned ? -n : n;
                        o.position.y = gb + (overturned ? 0.38f : 0.03f);
                    }
                    keep.Add(o);
                    continue;
                }
                if (!tilt && !upright && !str) { keep.Add(o); continue; }
                Vector2 p = XZ(o.position);
                float sink = H(p) - o.position.y;                           // задуманий осад відносно землі в момент розстановки
                // Не на поверхні суходолу (долівка печери, верх острова, настил пірса, вода) — не чіпаємо.
                if (Mathf.Abs(sink) > (str ? 2.5f : 1.2f) || H(p) < W(p) + 0.1f) { keep.Add(o); continue; }
                if (str)
                {
                    // Шнур: стовпці на обох кінцях не висять — півот на найнижчій землі під шнуром.
                    Vector2 along = Rot(Dir(o.yaw), -90f);
                    float half = 0.5f * FenceLength(id) * o.scale;
                    float gA = Terraformed(p - along * half), gB = Terraformed(p + along * half);
                    float g = Mathf.Min(Terraformed(p), Mathf.Min(gA, gB));
                    float lift = id == "prop_prayer_flags" ? 1.4f : 0f;
                    o.position.y = g + lift;
                    // Прапорці на схилі: шнур нахилено від нижчого стовпа до вищого (до 16°), півот — посередині висот кінців.
                    if (id == "prop_prayer_flags" && Mathf.Abs(gB - gA) > 0.25f && o.up.sqrMagnitude < 1e-4f)
                    {
                        float tr = Mathf.Clamp(Mathf.Atan2(gB - gA, 2f * half), -16f * Mathf.Deg2Rad, 16f * Mathf.Deg2Rad);
                        o.up = new Vector3(-along.x * Mathf.Sin(tr), Mathf.Cos(tr), -along.y * Mathf.Sin(tr));
                        o.position.y = 0.5f * (gA + gB) + lift;
                    }
                    keep.Add(o);
                    continue;
                }
                GetSize(id, out float w, out float d);
                float r = 0.5f * Mathf.Max(w, d) * Mathf.Max(o.scale, 0.3f);
                bool line = IsLine(id);
                if (!line && OnRoadRaster(p, r * 0.5f))
                {
                    bool found = false;
                    for (float dist = 0.6f; dist <= 3.01f && !found; dist += 0.6f)
                        for (int a = 0; a < 8 && !found; a++)
                        {
                            Vector2 q = p + Rot(Vector2.up, a * 45f) * dist;
                            if (OnRoadRaster(q, r * 0.5f) || Terraformed(q) < W(q) + 0.15f || Crowded(q, r, placed)) continue;
                            p = q; found = true;
                        }
                    if (!found) { removed++; continue; }
                    o.position.x = p.x; o.position.z = p.y;
                    nudged++;
                }
                if (!line && Crowded(p, r, placed)) { removed++; continue; }
                if (!line) placed.Add(new Vector3(p.x, p.y, r));

                float g0 = Terraformed(p);
                if (tilt && o.up.sqrMagnitude < 1e-4f)
                {
                    float s = Mathf.Max(r * 0.7f, 0.5f);
                    float hx = Terraformed(p + new Vector2(s, 0f)) - Terraformed(p - new Vector2(s, 0f));
                    float hz = Terraformed(p + new Vector2(0f, s)) - Terraformed(p - new Vector2(0f, s));
                    Vector3 n = new Vector3(-hx / (2f * s), 1f, -hz / (2f * s)).normalized;
                    float ang = Vector3.Angle(Vector3.up, n);
                    if (ang > MaxTilt) n = Vector3.Slerp(Vector3.up, n, MaxTilt / ang);
                    if (ang > 1f) o.up = n;
                    sink = Mathf.Max(sink, 0.02f);
                }
                else if (upright) sink = Mathf.Max(sink, 0.03f);
                o.position.y = g0 - sink;
                keep.Add(o);
                // Руїни: біля основи покинутих речей проростає трава.
                if (_plan.ruins && !line)
                {
                    int tufts = 2 + (int)(Hash01(p) * 3f);
                    for (int k = 0; k < tufts; k++)
                    {
                        float an = (Hash01(p + new Vector2(k * 3.1f, k * 1.7f)) * 360f);
                        Vector2 tq = p + Rot(Vector2.up, an) * (r * 0.8f + 0.25f);
                        AddNature(k % 2 == 0 ? "grass_tall" : "grass_tuft", tq, an, 0.8f + 0.4f * Hash01(tq));
                    }
                }
                PaintDisk(_plan.built, p, r * 0.8f, 1f, 0.3f);              // розсіяні рослини не ростуть крізь предмет
            }
            objs.Clear();
            objs.AddRange(keep);
            if (nudged + removed > 0) Note($"settle: nudged {nudged}, removed {removed}");
        }

        private static float Hash01(Vector2 p)
        {
            uint h = (uint)Mathf.RoundToInt(p.x * 17f) * 73856093u ^ (uint)Mathf.RoundToInt(p.y * 17f) * 19349663u;
            h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
            return (h & 0xFFFF) / 65535f;
        }

        private static bool Crowded(Vector2 q, float r, List<Vector3> placed)
        {
            foreach (var o in placed)
            {
                float rr = (r + o.z) * 0.75f;
                if ((new Vector2(o.x, o.y) - q).sqrMagnitude < rr * rr) return true;
            }
            return false;
        }
    }
}

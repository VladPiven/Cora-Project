using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Оаза (шар до поселення): у спекотній сухій пустелі — неглибока чаша зі ставком, пальми, очерет,
    /// соковита трава довкола. Село (якщо є) тягнеться до неї, як до будь-якої води.
    /// Існування — від Seed і Nature (поріг на сід, тож при русі Nature оаза з'являється/зникає один раз),
    /// розмір — лише від Seed і арени (тож рух Nature не перебудовує рельєф щокадру).
    /// </summary>
    public sealed class OasisLayer : IPlanLayer
    {
        public PlanStage Stage => PlanStage.BeforeSettlement;

        public void Apply(SettlementPlanner c)
        {
            var inp = c._in;
            // Оаза — рельєф, тож за справжнім кліматом (аномалія змінює лише вигляд).
            if (inp.trueClimate < 0.35f || inp.trueHumidity > -0.1f || inp.procSnow > 0.3f) return;
            if (c._waterY > -1e5f) return;   // своя вода вже є
            var rng = PlanRng.Stream(inp.seed, "oasis");
            float roll = (float)rng.NextDouble();
            float chance = Mathf.Lerp(0.15f, 0.9f, Mathf.InverseLerp(-0.6f, 0.4f, inp.nature));
            if (roll > chance) return;

            float k = c._k;
            float r = rng.Range(3.2f, 6f) * Mathf.Lerp(0.75f, 1.25f, Mathf.InverseLerp(0.3f, 1f, k));
            float half = c._half;

            // Місце: рівне й низьке, не біля краю.
            Vector2 site = Vector2.zero;
            float best = float.MinValue;
            float lim = half * 0.72f - r;
            if (lim < 2f) return;
            float step = Mathf.Max(2f, lim / 10f);
            for (float z = -lim; z <= lim; z += step)
            for (float x = -lim; x <= lim; x += step)
            {
                var p = new Vector2(x, z);
                float h = c.HFast(p);
                float hMax = h, hMin = h;
                for (int i = 0; i < 8; i++)
                {
                    float hh = c.HFast(p + SettlementPlanner.Rot(Vector2.up, i * 45f) * r);
                    hMax = Mathf.Max(hMax, hh); hMin = Mathf.Min(hMin, hh);
                }
                float relief = hMax - hMin;
                if (relief > r * 0.35f) continue;
                float score = -relief * 0.6f - h * 0.08f - p.magnitude / half * 0.4f + (float)rng.NextDouble() * 0.3f;
                if (score > best) { best = score; site = p; }
            }
            if (best == float.MinValue) return;

            // Чаша: рівень краю — найнижча точка обідка, дно — на depth нижче, вода — на 0.3 м нижче краю.
            float rim = c.HFast(site);
            for (int i = 0; i < 8; i++) rim = Mathf.Min(rim, c.HFast(site + SettlementPlanner.Rot(Vector2.up, i * 45f) * r));
            float rb = r * 1.15f;
            float depth = 0.9f + r * 0.06f;
            float level = rim - 0.3f;
            float waterR = rb * Mathf.Sqrt(Mathf.Max(0.05f, 1f - Mathf.Sqrt(0.3f / depth)));

            float fade = 2.2f;
            c.ForCells(site - Vector2.one * (rb + fade), site + Vector2.one * (rb + fade), (i, p) =>
            {
                float d = (p - site).magnitude;
                if (d >= rb + fade) return;
                float u = Mathf.Clamp01(d / rb);
                float bowl = (1f - u * u); bowl *= bowl;
                float target = rim - depth * bowl;
                float w = d <= rb ? 1f : 1f - Mathf.SmoothStep(0f, 1f, (d - rb) / fade);
                c.AddFlat(i, target, w);
            });

            // Покинута оаза (Pop < −0.3) — ставок висох: чаша лишається, води немає; сухий вигляд (аномалія) — те саме для рослин.
            bool dried = inp.population < -0.3f || inp.pondDry > 0.5f;
            if (inp.population >= -0.3f)
            {
                c._ponds.Add(new Vector4(site.x, site.y, waterR, level));
                c.AddStub(new PlacedStub { kind = StubKind.Pond, a = new Vector3(site.x, level, site.y), size = waterR + 0.15f, seed = rng.Next(), lit = true });
            }
            var plan = c._plan;
            c.PaintDisk(plan.lush, site, rb + 5f * Mathf.Max(k, 0.6f), 1f, 0.6f);
            c.PaintDisk(plan.built, site, waterR, 1f, 0.05f);
            c.Occupy(site, waterR + 0.6f);

            // Рослини: пальми по краю, очерет біля води, кущі й висока трава, латаття на воді.
            float life = Mathf.InverseLerp(-0.6f, 1f, inp.nature);
            int palms = Mathf.RoundToInt(Mathf.Lerp(3f, 9f, life) * Mathf.Lerp(0.7f, 1.2f, k));
            for (int i = 0; i < palms; i++)
            {
                Vector2 p = site + SettlementPlanner.Rot(Vector2.up, i * 360f / palms + rng.Range(-20f, 20f)) * (rb + rng.Range(0.3f, 3.5f));
                if (!c.Free(p, 1.2f)) continue;
                bool deadPalm = dried && rng.Chance(inp.population < -0.6f ? 0.7 : 0.45);
                c.AddNature(deadPalm ? "tree_dead" : rng.Chance(0.5) ? "tree_palm_a" : "tree_palm_b", p, rng.Range(0f, 360f), rng.Range(0.8f, 1.15f));
                c.Occupy(p, 1.2f);
            }
            int reeds = Mathf.RoundToInt(Mathf.Lerp(6f, 16f, life));
            for (int i = 0; i < reeds; i++)
            {
                Vector2 p = site + SettlementPlanner.Rot(Vector2.up, rng.Range(0f, 360f)) * (waterR + rng.Range(-0.2f, 0.7f));
                c.AddNature(dried ? (rng.Chance(0.6) ? "bush_dry" : "grass_dune") : "reeds", p, rng.Range(0f, 360f), rng.Range(0.8f, 1.2f));
            }
            int bushes = Mathf.RoundToInt(Mathf.Lerp(6f, 18f, life));
            for (int i = 0; i < bushes; i++)
            {
                Vector2 p = site + SettlementPlanner.Rot(Vector2.up, rng.Range(0f, 360f)) * (rb + rng.Range(0f, 4.5f));
                c.AddNature(rng.Chance(0.4) ? "bush_tropic" : "grass_tall", p, rng.Range(0f, 360f), rng.Range(0.8f, 1.2f));
            }
            int lilies = (dried || c._in.seaDry > 0.5f || c._in.seaFrozen > 0.5f) ? 0 : Mathf.RoundToInt(Mathf.Lerp(1f, 5f, life));   // висохла / замерзла вода — без лілій
            for (int i = 0; i < lilies; i++)
            {
                Vector2 p = site + SettlementPlanner.Rot(Vector2.up, rng.Range(0f, 360f)) * (waterR * rng.Range(0.2f, 0.7f));
                c.AddNatureAt("lily_pads", new Vector3(p.x, level + 0.01f, p.y), rng.Range(0f, 360f), rng.Range(0.8f, 1.2f), true);
            }
            c.Feature("oasis");
            c.DebugLine(new Vector3(site.x - waterR, level, site.y), new Vector3(site.x + waterR, level, site.y), Color.blue);
        }
    }

    /// <summary>
    /// Рисові тераси (шар після поселення): у тропіках на схилі біля села — сходинки з вирівняним
    /// рельєфом, залиті водою, з рядами рису. Руїни — покинуті тераси без води, зарослі травою.
    /// </summary>
    public sealed class RiceTerraceLayer : IPlanLayer
    {
        public PlanStage Stage => PlanStage.AfterSettlement;

        public void Apply(SettlementPlanner c)
        {
            var plan = c._plan;
            var inp = c._in;
            if (!plan.active || c.Abs < 0.35f) return;
            bool tropic = plan.style == SettlementStyle.Tropic || (inp.climate > 0.1f && inp.humidity > 0.25f);
            if (!tropic || inp.humidity < 0.15f) return;
            var rng = PlanRng.Stream(inp.seed, "terraces");

            float k = c._k;
            Vector2 center = plan.center;
            float r0 = c.Extent + 4f, r1 = c.Extent + 28f * k + 6f;
            float best = float.MinValue;
            Vector2 site = Vector2.zero, down = Vector2.zero;
            for (int ai = 0; ai < 24; ai++)
            for (int ri = 0; ri < 5; ri++)
            {
                Vector2 p = center + SettlementPlanner.Rot(Vector2.up, ai * 15f + ri * 5f) * Mathf.Lerp(r0, r1, ri / 4f);
                if (Mathf.Abs(p.x) > c._half - 8f || Mathf.Abs(p.y) > c._half - 8f) continue;
                Vector2 g = new Vector2(c.HFast(p + new Vector2(2f, 0f)) - c.HFast(p - new Vector2(2f, 0f)),
                                        c.HFast(p + new Vector2(0f, 2f)) - c.HFast(p - new Vector2(0f, 2f))) / 4f;
                float slope = g.magnitude;
                if (slope < 0.12f || slope > 0.55f) continue;
                if (c.HFast(p) < c.W(p) + 1f || !c.Free(p, 7f)) continue;
                if (c.OverCave(p, 9f)) continue;                                  // не над печерою (зала, отвори)
                float score = -Mathf.Abs(slope - 0.3f) * 3f - (p - center).magnitude * 0.03f + (float)rng.NextDouble() * 0.3f;
                if (score > best) { best = score; site = p; down = -g / slope; }
            }
            if (best == float.MinValue) return;

            Vector2 along = new Vector2(-down.y, down.x);
            int n = Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(3f, 6f, c.Abs)), 3, 6);
            float D = rng.Range(2.6f, 3.4f);
            float width = Mathf.Lerp(8f, 14f, c.Abs) * Mathf.Lerp(0.8f, 1.1f, k);
            Vector2 c0 = site - down * ((n - 1) * D * 0.5f);
            bool alive = !plan.ruins;
            int budget = 380;
            float rowStep = width * D * n / budget > 0.42f ? 0.85f : 0.65f;

            for (int s = 0; s < n; s++)
            {
                Vector2 cs = c0 + down * (s * D);
                if (Mathf.Abs(cs.x) > c._half - width * 0.5f || Mathf.Abs(cs.y) > c._half - width * 0.5f) continue;
                if (c.OverCave(cs, width * 0.5f)) continue;                       // ця сходинка заходить на печеру — пропускаємо
                float hc = c.H(cs);
                if (hc < c.W(cs) + 0.5f) break;
                c.PaintFlat(cs, down, D * 0.5f, width * 0.5f, hc, 0.5f, alive ? 1f : 0.75f);
                c.Occupy(cs, D * 0.5f);
                if (!alive) continue;

                c.AddStub(new PlacedStub
                {
                    kind = StubKind.WaterSheet, a = new Vector3(cs.x, hc + 0.07f, cs.y),
                    size = width - 0.8f, param = D - 0.7f, yaw = SettlementPlanner.Yaw(along), seed = rng.Next(), lit = true,
                });
                c.PaintOriented(cs, down, D * 0.5f - 0.2f, width * 0.5f - 0.2f, (i, w) => plan.built[i] = 1f);
                for (float v = -D * 0.5f + 0.5f; v < D * 0.5f - 0.35f && budget > 0; v += rowStep)
                for (float u = -width * 0.5f + 0.6f; u < width * 0.5f - 0.5f && budget > 0; u += 0.6f)
                {
                    Vector2 p = cs + along * (u + rng.Range(-0.08f, 0.08f)) + down * (v + rng.Range(-0.08f, 0.08f));
                    c.AddNatureAt("crop_rice", new Vector3(p.x, hc + 0.02f, p.y), rng.Range(0f, 360f), rng.Range(0.85f, 1.1f), true);
                    budget--;
                }
            }
            // Опудала на терасах і комора на палях біля краю (живі тераси).
            if (alive)
            {
                int crows = 1 + (n >= 5 ? 1 : 0);
                for (int q = 0; q < crows; q++)
                {
                    int sIdx = Mathf.Clamp(1 + q * 2 + rng.Next(2), 0, n - 1);
                    Vector2 cs = c0 + down * (sIdx * D) + along * rng.Range(-width * 0.3f, width * 0.3f);
                    float hc = c.H(cs);
                    if (hc < c.W(cs) + 0.5f) continue;
                    c.PlaceModule("prop_scarecrow", new Vector3(cs.x, hc + 0.02f, cs.y), rng.Range(0f, 360f), 1f, 0.5f);
                }
                Vector2 bp = c0 + along * (width * 0.5f + 3.2f) + down * rng.Range(0f, (n - 1) * D);
                c.TryPlace("bld_tropic_barn", bp, SettlementPlanner.Yaw(-along), 0.5f);
            }
            // Стежка вздовж краю терас до села.
            Vector2 edge = c0 + along * (width * 0.5f + 1f);
            c.Path(edge, center, 1.1f * k + 0.3f, 0.5f, rng);
            c.Feature(alive ? "rice_terraces" : "rice_terraces_abandoned");
            c.DebugLine(new Vector3(c0.x, c.H(c0), c0.y), new Vector3(site.x, c.H(site), site.y), Color.green);
        }
    }

    /// <summary>
    /// Пляжики в каньйоні (шар до поселення): зрідка (~60 % каньйонів з річкою) 1–2 піщані полички на рівні води,
    /// частіше на внутрішньому (опуклому) вигині; різна довжина й глибина; від пляжу — плавний спуск-пандус до бровки
    /// (довший/коротший, ухил 0.22–0.55, під кутом до берега). Пісок — растр заметів. На пляжі може стати рибальська хата.
    /// Прототип — sim/canyon_beach.py.
    /// </summary>
    public sealed class CanyonBeachLayer : IPlanLayer
    {
        public PlanStage Stage => PlanStage.BeforeSettlement;
        public void Apply(SettlementPlanner c) => c.CanyonBeaches();
    }

    /// <summary>
    /// Замети (шар після поселення): сніг або пісок наноситься з навітряного боку будівель і довгим хвостом
    /// у затінку за ними. Рельєф піднімається (тераформ «add»), шейдер фарбує замет снігом/піском.
    /// Напрям — вітер діорами (_Cora_WindDir). У руїнах заметів більше — їх давно ніхто не розчищає.
    /// </summary>
    public sealed class DriftLayer : IPlanLayer
    {
        public PlanStage Stage => PlanStage.AfterSettlement;

        public void Apply(SettlementPlanner c)
        {
            var plan = c._plan;
            var inp = c._in;
            float snow = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.25f, 0.8f, inp.procSnow));
            float sand = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.25f, 0.8f, inp.procAeolian));
            float amt = Mathf.Max(snow, sand);
            if (amt < 0.05f || plan.objects.Count == 0) return;
            bool isSnow = snow >= sand;
            Vector2 wind = new Vector2(c._shape.windDir.x, c._shape.windDir.y);
            if (wind.sqrMagnitude < 1e-4f) wind = Vector2.right;
            wind.Normalize();
            Vector2 side = new Vector2(-wind.y, wind.x);
            float ruinMul = plan.ruins ? 1.4f : 1f;

            int painted = 0;
            foreach (var o in plan.objects)
            {
                if (o.id == null || o.id.StartsWith("pier_") || o.id.StartsWith("bridge_") || o.id.StartsWith("boat") || o.id.StartsWith("island_lift")) continue;
                // Шнури (білизна, прапорці, ліхтарики), кристали, уламки корабля й кит — без заметів.
                if (o.id == "prop_laundry" || o.id == "prop_prayer_flags" || o.id == "prop_paper_lanterns" || o.id == "cave_crystals" ||
                    o.id == "wreck_ship" || o.id == "whale_skeleton" || o.id == "shells") continue;
                c.GetSize(o.id, out float w, out float d);
                bool fence = o.id.Contains("fence");
                if (w * d < 3f && !fence) continue;
                float R = 0.5f * Mathf.Max(w, d);
                float h = (0.35f + 0.6f * amt) * ruinMul * (fence ? 0.5f : 1f);
                Vector2 pos = new Vector2(o.position.x, o.position.z);
                // Навітряний вал уздовж стіни й довгий хвіст у затінку.
                Mound(c, pos - wind * (R + 0.6f), side, wind, R * 0.9f + 0.5f, 1f + 0.5f * amt, h, isSnow, amt);
                Mound(c, pos + wind * (R + 1.6f + 1.5f * amt), side, wind, R * 0.7f + 0.3f, 1.8f + 2f * amt, h * 0.6f, isSnow, amt);
                painted++;
            }
            if (painted > 0) c.Feature(isSnow ? "snow_drifts" : "sand_drifts");
        }

        private static void Mound(SettlementPlanner c, Vector2 center, Vector2 side, Vector2 wind, float halfLen, float halfDepth, float h,
                                  bool snow, float amt)
        {
            var plan = c._plan;
            float r = Mathf.Max(halfLen, halfDepth);
            c.ForCells(center - Vector2.one * r, center + Vector2.one * r, (i, p) =>
            {
                if (plan.built[i] > 0.5f) return;   // під самою будівлею — ні
                Vector2 q = p - center;
                float u = Vector2.Dot(q, side) / halfLen, v = Vector2.Dot(q, wind) / halfDepth;
                if (Mathf.Abs(u) >= 1f || Mathf.Abs(v) >= 1f) return;
                float prof = (1f - u * u) * (1f - u * u) * (1f - v * v) * (1f - v * v);
                if (plan.planY[i] < c.W(p) + 0.1f) return;   // не у воді
                plan.add[i] = Mathf.Max(plan.add[i], h * prof);
                plan.drift[i] = Mathf.Max(plan.drift[i], Mathf.Clamp01(prof * 1.6f) * Mathf.Lerp(0.6f, 1f, amt));
                if (snow) plan.driftSnow[i] = 1f;
                plan.hasTerraform = true;
            });
        }
    }
}

using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Міст із модулів на перетині, який вибрала мережа доріг. Тип — за глибиною, прольотом і розміром села:
    /// кам'яний — пріоритет на магістралі (з Pop 0.45) і вулиці (з 0.65), доки глибина в межах опор (з каталогу − 2 м);
    /// глибше — збільшений до ×2 (по висоті ×2.2, до 40 м) на магістралі великого поселення або між великими селами;
    /// стежка, мале село, уже стоїть кам'яний або задуже глибоко — мотузяний (до 100 м); мілко над водою — дерев'яний;
    /// руїни — кам'яний із проваленим прольотом. Підходи — це самі дороги мережі, тут лише вирівнюється берег під кінцями.
    /// </summary>
    internal static class BridgeBuilder
    {
        public const float WoodPileDepth = 5.8f;    // палі дерев'яного мосту ~6 м
        public const float StoneFallbackDepth = 20f;  // висота опор кам'яної арки, якщо моделі немає в каталозі
        public const float StoneMargin = 2f;        // запас: опори 20 м — міст до 18 м глибини
        public const float MaxScale = 2f;           // найбільше збільшення кам'яного мосту
        public const float MaxScaleY = 2.2f;        // по висоті — трохи більше
        public const float MaxDepth = 40f;          // найглибший каньйон під кам'яним мостом
        public const float CanyonDrop = 8f;         // з цієї глибини перетин — «каньйон» (частіше мотузяний)

        /// <summary>Висота власних опор кам'яної арки (від настилу вниз), м.</summary>
        public static float StoneDepth(SettlementPlanner c) => c.ModuleDepth("bridge_stone_arch", StoneFallbackDepth);

        public static string Kind(SettlementPlanner c, in Crossing cr, out float deck, out float drop) =>
            Kind(c, cr, out deck, out drop, out _, out _);

        /// <param name="scale">Масштаб кам'яного мосту в плані (1…2).</param>
        /// <param name="scaleY">Масштаб по висоті (1…2.2).</param>
        public static string Kind(SettlementPlanner c, in Crossing cr, out float deck, out float drop, out float scale, out float scaleY)
        {
            deck = Mathf.Max(cr.ha, cr.hb) + 0.1f;
            if (cr.water) deck = Mathf.Max(deck, cr.waterY + 1.0f);
            drop = deck - cr.low;
            scale = 1f; scaleY = 1f;
            float a = c.BridgeAbs;
            float native = StoneDepth(c);
            float lim = native - StoneMargin;
            if (c._plan.ruins) return drop <= lim ? "stone_broken" : "rope";

            // Кам'яний — магістраль від стадії «село» (0.4), вулиця від «великого села» (0.7) і лише через щось помітне
            // (прольот > 12 м або глибше 4.5 м: струмок на вулиці — дерев'яний місток). Кам'яних — один на сцену
            // (на великій арені у великому селі — два), крім мосту між двома великими селами.
            // (Раніше пороги 0.45/0.65 від Pop: з ростом стадіями магістралі будуються на стадіях 0.2/0.4 — і кам'яних не було зовсім.)
            bool roadOk = cr.cls == RoadClass.Trunk ? a >= 0.4f - 1e-4f
                        : cr.cls == RoadClass.Lane && a >= 0.7f - 1e-4f && (cr.span > 12f || drop > 4.5f);
            int maxStone = 1 + (c._in.arena >= 100f && a >= 0.7f - 1e-4f ? 1 : 0);
            bool stoneTaken = c._stoneBridges >= maxStone && !cr.big;
            if (roadOk && !stoneTaken)
            {
                if (drop <= lim) return "stone";
                // Глибше за власні опори: збільшений до ×2 (по висоті до ×2.2) — на магістралі великого поселення або між великими селами.
                bool canScale = cr.big || (cr.cls == RoadClass.Trunk && a >= 0.7f - 1e-4f);
                if (canScale && drop <= MaxDepth)
                {
                    float need = (drop + StoneMargin) / native;             // потрібний масштаб по висоті
                    scaleY = Mathf.Clamp(need, 1f, MaxScaleY);
                    scale = Mathf.Clamp(scaleY / 1.1f, 1f, MaxScale);        // у плані трохи менше, ніж по висоті
                    if (native * scaleY - StoneMargin >= drop) return "stone";
                }
                scale = 1f; scaleY = 1f;
            }
            // Неглибокий перехід — дерев'яний на палях: через воду до 22 м, через сухий яр до 16 м
            // (мотузяний над самою водою чи низьким яром — дивно).
            if (drop <= WoodPileDepth && cr.span <= (cr.water ? 22f : 16f)) return "wood";
            return "rope";
        }

        public static bool Build(SettlementPlanner c, Crossing cr, System.Random rng)
        {
            Vector2 dir = cr.b - cr.a;
            float S = dir.magnitude;
            if (S < 2.5f) return false;
            dir /= S;
            string kind = Kind(c, cr, out float deck, out float drop, out float sc, out float scY);
            Vector2 mid = (cr.a + cr.b) * 0.5f;

            if (kind == "rope")
            {
                Vector2 ea = cr.a - dir * 0.6f, eb = cr.b + dir * 0.6f;
                float ya = c.H(ea) + 0.15f, yb = c.H(eb) + 0.15f;
                float sag = Mathf.Clamp(S * 0.05f, 0.4f, 5f);   // 100 м — провис ~5 м
                Rope(c, new Vector3(ea.x, ya, ea.y), new Vector3(eb.x, yb, eb.y), sag, rng);
                c.PaintFlat(ea - dir * 1f, dir, 1.2f, 1.1f, ya - 0.1f, 1.4f, 0.8f);
                c.PaintFlat(eb + dir * 1f, dir, 1.2f, 1.1f, yb - 0.1f, 1.4f, 0.8f);
                c.Feature(drop >= CanyonDrop ? "bridge_rope_canyon" : "bridge_rope");
                c.Note($"bridge rope: span {S:0.#} m, drop {drop:0.#} m");
                c.DebugLine(new Vector3(ea.x, ya, ea.y), new Vector3(eb.x, yb, eb.y), new Color(0.9f, 0.7f, 0.3f));
                return true;
            }

            bool stone = kind != "wood";
            if (!stone) { sc = 1f; scY = 1f; }
            string spanId = stone ? "bridge_stone_arch" : "bridge_wood_span";
            string endId = stone ? "bridge_stone_end" : "bridge_wood_end";
            c.ModuleSpan(spanId, stone ? 4f : 3f, -1f, out float lenS, out float signS);
            c.ModuleSpan(endId, stone ? 3.17f : 2.05f, -1f, out float lenE, out float signE);
            lenS *= sc; lenE *= sc;
            int n = Mathf.Max(1, Mathf.CeilToInt((S - lenE) / lenS));
            float spansLen = n * lenS;
            Vector2 ja = mid - dir * (spansLen * 0.5f), jb = mid + dir * (spansLen * 0.5f);
            Vector2 bankA = ja - dir * lenE, bankB = jb + dir * lenE;
            if (!Inside(c, bankA, 0.8f) || !Inside(c, bankB, 0.8f)) return false;
            // Земля на краях має бути біля настилу (інакше міст у повітрі або в схилі).
            if (Mathf.Abs(c.H(bankA) - deck) > 1.8f * sc || Mathf.Abs(c.H(bankB) - deck) > 1.8f * sc) return false;
            if (kind == "stone") c._stoneBridges++;

            int broken = kind == "stone_broken" ? rng.Next(n) : -1;
            float yawSpan = c.AxisYaw(dir, signS);
            for (int k = 0; k < n; k++)
            {
                Vector2 p = ja + dir * (k * lenS);
                c.PlaceModule(k == broken ? "bridge_stone_broken" : spanId, new Vector3(p.x, deck, p.y), yawSpan, sc, 0f, Vector3.zero, scY / sc);
            }
            // Власні опори модуля (з каталогу, × масштаб по висоті) майже завжди дістають дна; якщо дно місцями
            // нижче (нерівний каньйон) — докладаємо кладку.
            if (stone)
            {
                float yawJ = SettlementPlanner.Yaw(dir);
                float pierDepth = StoneDepth(c) * scY;
                for (int k = 0; k <= n; k++)
                {
                    Vector2 p = ja + dir * (k * lenS);
                    float gy = Mathf.Min(c.H(p), c.H(p + dir * 0.6f), c.H(p - dir * 0.6f));
                    float bottomOfModule = deck - pierDepth;
                    if (gy > bottomOfModule - 0.3f) continue;
                    c.AddStub(new PlacedStub
                    {
                        kind = StubKind.StonePier,
                        a = new Vector3(p.x, bottomOfModule + 0.4f, p.y), b = new Vector3(p.x, gy, p.y),
                        size = 1.5f * sc, param = 2.8f * sc, yaw = yawJ, seed = rng.Next(), lit = !c._plan.ruins,
                    });
                }
            }
            // Кінці: pivot — стик із прольотом, тягнуться до берега.
            c.PlaceModule(endId, new Vector3(ja.x, deck, ja.y), c.AxisYaw(-dir, signE), sc, 0f, Vector3.zero, scY / sc);
            c.PlaceModule(endId, new Vector3(jb.x, deck, jb.y), c.AxisYaw(dir, signE), sc, 0f, Vector3.zero, scY / sc);

            float rampDrop = stone ? 0.35f * sc : 0.15f;
            float halfW = stone ? 1.8f * sc : 1.5f;
            c.PaintFlat(bankA + dir * (lenE * 0.15f), dir, lenE * 0.4f, halfW, deck - rampDrop, 2.2f, 0.85f);
            c.PaintFlat(bankB - dir * (lenE * 0.15f), dir, lenE * 0.4f, halfW, deck - rampDrop, 2.2f, 0.85f);
            // Підходи: берег за мостом вищий за настил — дорога врізається в нього (виїмка), нижчий — іде насипом.
            Approach(c, bankA, -dir, deck - rampDrop, halfW);
            Approach(c, bankB, dir, deck - rampDrop, halfW);
            for (float t = -lenE; t <= spansLen + lenE; t += 2f) c.Occupy(ja + dir * t, halfW);
            c.Feature(stone ? (kind == "stone_broken" ? "bridge_stone_broken" : sc > 1.01f ? "bridge_stone_big" : "bridge_stone") : "bridge_wood");
            c.DebugLine(new Vector3(bankA.x, deck, bankA.y), new Vector3(bankB.x, deck, bankB.y), stone ? Color.white : new Color(0.6f, 0.4f, 0.2f));
            c.Note($"bridge {kind}{(sc > 1.01f ? $" ×{sc:0.##}/{scY:0.##}" : "")}: span {S:0.#} m, drop {drop:0.#} m, detour ×{(float.IsInfinity(cr.detour) ? 99f : cr.detour):0.#}");
            return true;
        }

        /// <summary>
        /// Пандус від кінця мосту назад на берег: висота плавно переходить від настилу до землі.
        /// Довжина — за перепадом (ухил ≤ ~22 %), до 12 м; якщо земля одразу на рівні настилу — нічого не робить.
        /// </summary>
        private static void Approach(SettlementPlanner c, Vector2 end, Vector2 outDir, float y0, float halfW)
        {
            float probe = 6f;
            float dh = c.H(end + outDir * probe) - y0;
            if (Mathf.Abs(dh) < 0.6f) return;
            float L = Mathf.Clamp(Mathf.Abs(dh) / 0.22f, 3f, 12f);
            Vector2 far = end + outDir * L;
            if (Mathf.Abs(far.x) > c._half - 1f || Mathf.Abs(far.y) > c._half - 1f) return;
            float y1 = c.H(far);
            c.PaintRamp(end, far, y0, y1, halfW + 0.4f, 1.6f, 0.9f);
            c.Feature(dh > 0f ? "bridge_cutting" : "bridge_embankment");
        }

        /// <summary>Мотузяний міст через отвір печери; дорога йде ним, дерев'яного входу в цю печеру не буде.</summary>
        public static bool BuildCaveRope(SettlementPlanner c, Crossing cr, System.Random rng)
        {
            Vector2 dir = cr.b - cr.a;
            float S = dir.magnitude;
            if (S < 2f) return false;
            dir /= S;
            Vector2 ea = cr.a - dir * 0.5f, eb = cr.b + dir * 0.5f;
            float ya = c.H(ea) + 0.15f, yb = c.H(eb) + 0.15f;
            Rope(c, new Vector3(ea.x, ya, ea.y), new Vector3(eb.x, yb, eb.y), Mathf.Clamp(S * 0.05f, 0.3f, 1.2f), rng);
            c.PaintFlat(ea - dir * 0.8f, dir, 1f, 1.1f, ya - 0.1f, 1.2f, 0.8f);
            c.PaintFlat(eb + dir * 0.8f, dir, 1f, 1.1f, yb - 0.1f, 1.2f, 0.8f);
            c.Feature("bridge_cave");
            c.DebugLine(new Vector3(ea.x, ya, ea.y), new Vector3(eb.x, yb, eb.y), new Color(0.9f, 0.7f, 0.3f));
            c.Note($"cave bridge: span {S:0.#} m, detour ×{(float.IsInfinity(cr.detour) ? 99f : cr.detour):0.##}");
            return true;
        }

        /// <summary>
        /// Підвісний міст із модулів: bridge_rope_post на кінцях (стовпи + перша секція настилу, +X моделі — у бік прольоту),
        /// між ними — секції bridge_rope (1 м уздовж +X) по провису: рівні відрізки дуги, кожна нахилена за хордою,
        /// масштаб підганяє ціле число секцій. Руїни: дірки в настилі або обірваний міст (bridge_rope_broken на кінцях).
        /// Перевірено в sim/rope_modules.py (стики секцій — до 0.04 см).
        /// </summary>
        internal static void Rope(SettlementPlanner c, Vector3 a, Vector3 b, float sag, System.Random rng)
        {
            bool haveModels = (object)c._catalog != null && c._catalog.Get("bridge_rope") != null && c._catalog.Get("bridge_rope_post") != null;
            if (!haveModels)
            {
                c.AddStub(new PlacedStub { kind = StubKind.RopeBridge, a = a, b = b, size = 1.3f, param = sag, seed = rng.Next(), lit = !c._plan.ruins });
                return;
            }
            Vector3 flat = b - a; flat.y = 0f;
            float S = flat.magnitude;
            if (S < 2.2f) return;
            Vector2 d2 = new Vector2(flat.x, flat.z) / S;
            float postLen = 1f;                                   // настил поста — від півота до x = 1
            int stage = c.RuinStage;
            bool collapsed = c._plan.ruins && (stage >= 3 || rng.NextDouble() < (stage == 2 ? 0.6 : 0.3));
            string endId = collapsed && c._catalog.Get("bridge_rope_broken") != null ? "bridge_rope_broken" : "bridge_rope_post";
            float yawA = c.AxisYaw(d2, 1f), yawB = c.AxisYaw(-d2, 1f);
            c.PlaceModule(endId, a + Vector3.down * 0.1f, yawA, 1f, 0.9f);
            c.PlaceModule(endId, b + Vector3.down * 0.1f, yawB, 1f, 0.9f);
            if (collapsed) return;

            // Дуга провису між кінцями настилу постів.
            float t0 = postLen / S, t1 = 1f - postLen / S;
            if (t1 <= t0) return;
            const int Samples = 96;
            var pts = new Vector3[Samples + 1];
            var cum = new float[Samples + 1];
            for (int i = 0; i <= Samples; i++)
            {
                float t = Mathf.Lerp(t0, t1, i / (float)Samples);
                pts[i] = Vector3.Lerp(a, b, t) + Vector3.down * (sag * 4f * t * (1f - t)) + Vector3.down * 0.1f;
                if (i > 0) cum[i] = cum[i - 1] + (pts[i] - pts[i - 1]).magnitude;
            }
            float L = cum[Samples];
            int n = Mathf.Max(1, Mathf.RoundToInt(L));
            float step = L / n;
            float yaw = c.AxisYaw(d2, 1f);
            for (int k = 0; k < n; k++)
            {
                if (c._plan.ruins && rng.NextDouble() < 0.25) continue;      // дірки в покинутому мосту
                Vector3 p0 = AtArc(pts, cum, k * step), p1 = AtArc(pts, cum, (k + 1) * step);
                Vector3 tan = (p1 - p0).normalized;
                Vector3 up = Vector3.Cross(Vector3.Cross(tan, Vector3.up), tan).normalized;
                if (up.y < 0f) up = -up;
                c.PlaceModule("bridge_rope", p0, yaw, step, 0f, up);
            }
        }

        private static Vector3 AtArc(Vector3[] pts, float[] cum, float s)
        {
            int n = pts.Length - 1;
            if (s <= 0f) return pts[0];
            if (s >= cum[n]) return pts[n];
            int lo = 0, hi = n;
            while (hi - lo > 1) { int m = (lo + hi) >> 1; if (cum[m] <= s) lo = m; else hi = m; }
            float f = (s - cum[lo]) / Mathf.Max(cum[hi] - cum[lo], 1e-5f);
            return Vector3.Lerp(pts[lo], pts[hi], f);
        }

        private static bool Inside(SettlementPlanner c, Vector2 p, float margin) =>
            Mathf.Abs(p.x) < c._half - margin && Mathf.Abs(p.y) < c._half - margin;
    }
}

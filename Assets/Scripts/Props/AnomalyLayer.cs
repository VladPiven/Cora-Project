using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Anomaly × Population (шар після поселення). Поселення планується за кліматом вигляду (ClimateVars.Surf*),
    /// а цей шар додає сліди «другого» клімату:
    /// • Population &lt; 0 і |Anomaly| ≥ 0.3 — прибульці, що пристосувалися до вигляду: вогнище й 1–3 намети
    ///   (арктичний вигляд — чуми) біля краю руїн; |Anomaly| ≥ 0.6 і |Population| ≥ 0.3 — ще 1–3 малі хати стилю вигляду.
    /// • Population &gt; 0 і стиль справжнього клімату ≠ стилю вигляду — 1–4 руїни справжнього стилю на краю села,
    ///   осілі в землю, з руїнним покривом (колишні господарі місця).
    /// • Population ≈ 0 (|P| &lt; 0.1) або |Anomaly| &lt; 0.3 — нічого.
    /// Усе від Seed (окремі потоки PlanRng), тож при русі повзунка змінюється лише кількість, а не місця.
    /// Перевірено в sim/anomaly_layer.py (≈95 % запланованого стає на місце).
    /// </summary>
    public sealed class AnomalyLayer : IPlanLayer
    {
        public PlanStage Stage => PlanStage.AfterSettlement;
        public void Apply(SettlementPlanner c) => c.AnomalyStage();
    }

    public sealed partial class SettlementPlanner
    {
        internal void AnomalyStage()
        {
            float a = Mathf.Abs(_in.anomaly), pop = _in.population;
            if (!_plan.active || a < 0.3f || Mathf.Abs(pop) < 0.1f) return;
            Vector2 center = _plan.center;
            float extent = Mathf.Max(Extent, 6f * _k);

            if (pop < 0f)
            {
                var rng = PlanRng.Stream(_in.seed, "anomaly_camp");
                float ang0 = (float)rng.NextDouble() * 360f;
                int tents = 1 + (a >= 0.5f ? 1 : 0) + (a >= 0.8f ? 1 : 0);
                int houses = a >= 0.6f && Mathf.Abs(pop) >= 0.3f ? 1 + Mathf.RoundToInt(2f * Mathf.InverseLerp(0.6f, 1f, a)) : 0;

                bool fireOk = false;
                Vector2 fire = Vector2.zero;
                for (int i = 0; i < 12 && !fireOk; i++)
                {
                    Vector2 q = AnomalyEdge(rng, center, extent, ang0, 40f + i * 15f);
                    if (TryPlace("prop_campfire", q, 0f, 0.3f)) { fire = q; fireOk = true; }
                }
                if (!fireOk) { Note("anomaly camp: no spot"); return; }

                string tent = _plan.style == SettlementStyle.Arctic ? "bld_arctic_house_l" : "prop_tent";
                float a1 = (float)rng.NextDouble() * 360f;
                int tPlaced = 0;
                for (int i = 0; i < tents * 4 && tPlaced < tents; i++)
                {
                    Vector2 q = fire + Rot(Vector2.up, a1 + i * (360f / tents) * 0.97f + (float)rng.NextDouble() * 20f) * (3.2f * _k + 1f);
                    if (TryPlace(tent, q, Yaw(fire - q), 0.3f)) tPlaced++;
                }

                int hPlaced = 0;
                if (houses > 0)
                {
                    StyleDef st = Style(_plan.style);
                    for (int i = 0; i < houses * 6 && hPlaced < houses; i++)
                    {
                        Vector2 q = fire + Rot(Vector2.up, (float)rng.NextDouble() * 360f) * ((6f + 5f * (float)rng.NextDouble()) * _k + 2f);
                        string id = st.small[rng.Next(st.small.Length)];
                        float yaw = Yaw(fire - q) + ((float)rng.NextDouble() - 0.5f) * 40f;
                        if (TryPlace(id, q, yaw, 1.5f * _k, 1.5f, false, PlaceKind.House)) hPlaced++;
                    }
                }
                PaintDisk(_plan.trample, fire, 5f * _k, 0.35f, 0.6f);
                Feature("anomaly_camp");
                Note($"anomaly camp: tents {tPlaced}/{tents}, houses {hPlaced}/{houses}");
            }
            else
            {
                var trueIn = _in;
                trueIn.climate = _in.trueClimate;
                trueIn.humidity = _in.trueHumidity;
                SettlementStyle trueStyle = PickStyle(trueIn);
                if (trueStyle == _plan.style) return;
                StyleDef st = Style(trueStyle);
                if (st.ruins == null || st.ruins.Length == 0) return;

                var rng = PlanRng.Stream(_in.seed, "anomaly_ruins");
                float ang0 = (float)rng.NextDouble() * 360f;
                int n = Mathf.Clamp(Mathf.RoundToInt(1f + 3f * Mathf.InverseLerp(0.3f, 1f, a)), 1, 4);
                int placed = 0;
                for (int i = 0; i < n * 8 && placed < n; i++)
                {
                    Vector2 q = AnomalyEdge(rng, center, extent, ang0, 70f + i * 10f);
                    string id = st.ruins[rng.Next(st.ruins.Length)];
                    float yaw = (float)rng.NextDouble() * 360f;
                    float sink = Mathf.Min(ModelHeight(id) * 0.3f, 1f) * rng.Range(0.5f, 1f);
                    float tilt = rng.Range(0f, 4f);
                    if (!TryPlace(id, q, yaw, 1.2f * _k, 3f, false, PlaceKind.House)) continue;
                    SinkLast(sink, tilt, rng);
                    // Сам план — не руїнний, тож покрив задаємо явно (як стадія 2).
                    AnomalyRuinCover(q, 5.5f * _k, 0.8f);
                    placed++;
                }
                if (placed > 0) Feature("anomaly_ruins");
                Note($"anomaly ruins ({trueStyle}): {placed}/{n}");
            }
        }

        /// <summary>Точка на краю села: сектор навколо ang0 шириною spread, за межею Extent на 3–9 м (× масштаб).</summary>
        private Vector2 AnomalyEdge(System.Random rng, Vector2 center, float extent, float ang0, float spread)
        {
            float ang = ang0 + ((float)rng.NextDouble() - 0.5f) * spread;
            float rr = extent + (3f + 6f * (float)rng.NextDouble()) * _k + 2f;
            return center + Rot(Vector2.up, ang) * rr;
        }

        /// <summary>Руїнний покрив поза руїнним планом (RuinStage = 0 дав би суцільне коло): плямистість середня.</summary>
        private void AnomalyRuinCover(Vector2 c, float r, float value)
        {
            float ox = (_in.seed % 997) * 0.731f + 17.3f, oz = (_in.seed % 641) * 0.517f + 3.1f;
            ForCells(c - Vector2.one * r, c + Vector2.one * r, (i, p) =>
            {
                float d = (p - c).magnitude / Mathf.Max(r, 0.01f);
                float edgeN = Mathf.PerlinNoise(p.x * 0.09f + ox, p.y * 0.09f + oz);
                float w = 1f - Mathf.Clamp01((d - (0.55f + 0.35f * edgeN)) / 0.35f);
                if (w <= 0f) return;
                float spot = Mathf.PerlinNoise(p.x * 0.17f + oz, p.y * 0.17f + ox);
                w *= Mathf.Lerp(1f, Mathf.SmoothStep(0f, 1f, (spot - 0.38f) / 0.25f), 0.6f);
                if (w > 0f) _plan.ruin[i] = Mathf.Max(_plan.ruin[i], value * w);
            });
        }
    }
}

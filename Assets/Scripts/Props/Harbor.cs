using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Гавань: село біля моря має вихід до води — дорогу від майдану до берега, спуск (зріз урвища, якщо берег високий)
    /// і пірс. Місце обирається під час планування доріг (до хат), тож хати стають уздовж цієї дороги.
    /// Сам пірс ставить AssemblyPlanner у збереженій точці. Прототип — sim/harbor.py.
    /// </summary>
    public sealed partial class SettlementPlanner
    {
        internal bool _hasHarbor;
        internal Vector2 _harborShore, _harborDir;   // точка берега й напрям до води

        private struct HarborCand { public float score, bank; public Vector2 p, dir; }

        private void PlanHarbor(Vector2 plaza, float rv, float a)
        {
            _hasHarbor = false;
            if (!_hasSea || _surf >= 0 || _in.seaDry > 0.5f || _waterY < -1e5f || a < 0.2f || _roads == null) return;
            var m = _map;
            if (m == null) return;
            float R = Mathf.Max(rv * 2.5f, 0.45f * _in.arena) + rv;   // море «поруч» — у межах цього радіуса від майдану
            float seaArea = Mathf.Max(600f, 0.06f * _in.arena * _in.arena);   // море в куті арени теж (а не ставок)
            var shape = _shape;
            var cands = new List<HarborCand>();
            for (int z = 0; z < m.n; z++)
            for (int x = 0; x < m.n; x++)
            {
                int i = x + z * m.n;
                if (m.water[i] >= 0 || m.w[i] < -1e5f) continue;
                float bank = m.h[i] - m.w[i];
                if (bank < 0.1f || bank > 4f) continue;                     // вище 4 м — урвище, гавань не тут
                Vector2 p = m.Center(x, z);
                if (Mathf.Abs(p.x) > _half - 4f || Mathf.Abs(p.y) > _half - 4f) continue;
                float dist = (p - plaza).magnitude;
                if (dist > R) continue;
                Vector2 g = new Vector2(HFast(p + new Vector2(1f, 0f)) - HFast(p - new Vector2(1f, 0f)),
                                        HFast(p + new Vector2(0f, 1f)) - HFast(p - new Vector2(0f, 1f))) * 0.5f;
                float gl = g.magnitude;
                if (gl < 1e-4f) continue;
                Vector2 d = -g / gl;
                Vector2 q = p + d * 3f;
                if (HFast(q) > WFast(q) - 0.3f) continue;                   // за 3 м — ще не вода
                if (shape.cliffHeight > 0.01f && shape.CliffMask(new float2(p.x, p.y)) > 0.3f) continue;   // скелястий берег
                if (m.WaterAreaNear(q, 4f) < seaArea) continue;              // не калюжа й не озерце — море
                if (WFast(q) - HFast(q) > PierPileDepthMax) continue;         // одразу провалля — паль не поставити
                // Як далеко до глибини, де стане човен (1.6 м): пірс туди має дотягнутись.
                int reach = -1;
                for (int k = 1; k <= 25; k++)
                {
                    Vector2 e = p + d * k;
                    if (Mathf.Abs(e.x) > _half - 2f || Mathf.Abs(e.y) > _half - 2f) break;
                    if (WFast(e) - HFast(e) >= 1.6f) { reach = k; break; }
                }
                if (reach < 0) continue;
                float score = -dist - 3f * Mathf.Max(0f, bank - 1.2f) - 0.5f * reach;
                cands.Add(new HarborCand { score = score, bank = bank, p = p, dir = d });
            }
            if (cands.Count == 0) { Note("harbor: no shore"); return; }
            cands.Sort((u, v) => v.score.CompareTo(u.score));

            RoadClass cls = a >= 0.7f && !_plan.ruins ? RoadClass.Trunk : RoadClass.Lane;
            int tries = 0;
            var used = new List<Vector2>();
            foreach (var c in cands)
            {
                bool near = false;
                foreach (var u in used) if ((u - c.p).sqrMagnitude < 36f) { near = true; break; }
                if (near) continue;
                used.Add(c.p);
                if (++tries > 8) break;                                     // далі — лише сусіди невдалих точок
                float w = WFast(c.p + c.dir * 3f);
                float deck = w + 0.55f;
                // Високий берег — зріз-спуск від настилу вглиб (ухил ≤ 0.25); дорога приходить на його верх.
                float rampLen = c.bank > 1.2f ? Mathf.Clamp((c.bank - 0.55f) / 0.25f, 3f, 18f) : 0f;
                Vector2 roadEnd = c.p - c.dir * (rampLen > 0f ? rampLen : 2.5f);
                if (!_roads.Connect(plaza, roadEnd, cls)) continue;
                if (rampLen > 0f)
                    PaintRamp(c.p + c.dir * 0.5f, c.p - c.dir * (rampLen + 1f), deck - 0.12f, HFast(c.p - c.dir * (rampLen + 1f)), 2.4f, 2.5f, 1f);
                // Дорога доходить до самого пірса (по спуску).
                var pts = new List<Vector2>();
                float step = Mathf.Max(m.cell * 0.7f, 0.5f);
                Vector2 from = roadEnd, to = c.p - c.dir * 1.2f;
                float len = (to - from).magnitude;
                for (float t = 0f; t <= len; t += step) pts.Add(Vector2.Lerp(from, to, len > 0f ? t / len : 0f));
                pts.Add(to);
                _roads.Commit(pts, cls);
                _reserved.Add(new Vector3(c.p.x, c.p.y, 4f));                // біля причалу — не хата
                _hasHarbor = true;
                _harborShore = c.p;
                _harborDir = c.dir;
                Feature("harbor");
                Note($"harbor: {(c.p - plaza).magnitude:0} m from plaza, bank {c.bank:0.0} m, ramp {rampLen:0} m");
                return;
            }
            Note("harbor: no road to shore");
        }

        private const float PierPileDepthMax = 5.5f;
    }
}

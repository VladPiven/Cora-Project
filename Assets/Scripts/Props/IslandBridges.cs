using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Мотузяні мости між літаючими островами: головний острів ↔ найбільші супутники (2, на арені ≥ 80 м — 3),
    /// від кожного такого супутника з шансом 50 % — ще ланцюжок до найближчого вільного супутника (коротший проліт).
    /// Міст лише там, де проліт 2.5 м … clamp(0.3·арени, 10, 35) м (ланцюжок — 0.75 від того), перепад ≤ 0.6·прольоту + 0.6 м
    /// і відрізок не зачіпає інший острів. Супутник із мостом може мати хутір (навіть малий, від r ≥ 3.5 м).
    /// Перевірено в sim/island_bridges.py (200 сідів × арени 40–150 × V 0.75–1): 0.4–2.4 моста на сцену,
    /// ухил ≤ 0.6, жоден міст не перетинає інший острів.
    /// </summary>
    public sealed partial class SettlementPlanner
    {
        private struct IslandBridge
        {
            public int a, b;            // острови
            public Vector2 ea, eb;      // кінці на верхах островів
            public float ya, yb;
        }

        private readonly List<IslandBridge> _islandBridges = new List<IslandBridge>();
        private readonly HashSet<int> _bridged = new HashSet<int>();

        private const float BridgeMaxSlope = 0.6f;
        private const float BridgeChainShare = 0.75f;

        /// <summary>Кінець мосту на острові k: від краю в бік сусіда крокуємо всередину, доки верх острова впевнено є.</summary>
        private bool IslandBridgeEnd(int k, Vector2 toward, out Vector2 p, out float y)
        {
            var isl = _shape.islands[k];
            Vector2 c = new Vector2(isl.center.x, isl.center.y);
            Vector2 d = toward - c;
            float L = d.magnitude;
            p = c; y = 0f;
            if (L < 1e-3f) return false;
            d /= L;
            for (float r = isl.radius * 1.05f; r > isl.radius * 0.35f; r -= 0.3f)
            {
                Vector2 q = c + d * r;
                if (!IslandTopOver(q, k, out float top)) continue;
                // Ще ~0.8 м углиб — під стовпи мосту.
                Vector2 q2 = q - d * 0.8f;
                if (!IslandTopOver(q2, k, out float top2)) continue;
                p = q2; y = top2;
                return true;
            }
            return false;
        }

        private bool TryIslandBridge(int a, int b, float maxSpan, out IslandBridge br)
        {
            br = default;
            var A = _shape.islands[a]; var B = _shape.islands[b];
            Vector2 ca = new Vector2(A.center.x, A.center.y), cb = new Vector2(B.center.x, B.center.y);
            if (!IslandBridgeEnd(a, cb, out Vector2 ea, out float ya) || !IslandBridgeEnd(b, ca, out Vector2 eb, out float yb)) return false;
            float S = (eb - ea).magnitude;
            if (S < 2.5f || S > maxSpan) return false;
            if (Mathf.Abs(yb - ya) > BridgeMaxSlope * S + 0.6f) return false;
            for (int k = 0; k < _shape.islands.Length; k++)
            {
                if (k == a || k == b) continue;
                var I = _shape.islands[k];
                if (I.detach < 0.3f) continue;
                if (DistToSegment(new Vector2(I.center.x, I.center.y), ea, eb) < I.radius * 1.1f + 0.8f) return false;
            }
            br = new IslandBridge { a = a, b = b, ea = ea, eb = eb, ya = ya, yb = yb };
            return true;
        }

        /// <summary>Вибір мостів (до сіл на островах: супутник із мостом може мати хутір).</summary>
        private void ChooseIslandBridges()
        {
            _islandBridges.Clear();
            _bridged.Clear();
            var isl = _shape.islands;
            int main = -1;
            for (int k = 0; k < isl.Length; k++)
                if (isl[k].baseLift > 0f && isl[k].detach >= 0.5f) { main = k; break; }
            if (main < 0) return;
            float maxSpan = Mathf.Clamp(0.3f * _in.arena, 10f, 35f);
            var sats = new List<int>();
            for (int k = 0; k < isl.Length; k++)
                if (k != main && isl[k].baseLift <= 0f && isl[k].detach >= 0.5f && isl[k].radius >= 3f) sats.Add(k);
            sats.Sort((x, y) => isl[y].radius.CompareTo(isl[x].radius));
            int K = _in.arena < 80f ? 2 : 3;
            var linked = new HashSet<int> { main };
            foreach (int s in sats)
            {
                if (_islandBridges.Count >= K) break;
                if (TryIslandBridge(main, s, maxSpan, out var br)) { _islandBridges.Add(br); linked.Add(s); }
            }
            int first = _islandBridges.Count;
            for (int i = 0; i < first; i++)
            {
                int s = _islandBridges[i].b;
                if (PlanRng.Stream(_in.seed, "island_chain" + s).NextDouble() >= 0.5) continue;
                IslandBridge best = default; float bs = float.MaxValue;
                foreach (int t in sats)
                {
                    if (linked.Contains(t)) continue;
                    if (!TryIslandBridge(s, t, maxSpan * BridgeChainShare, out var br)) continue;
                    float S = (br.eb - br.ea).magnitude;
                    if (S < bs) { bs = S; best = br; }
                }
                if (bs < float.MaxValue) { _islandBridges.Add(best); linked.Add(best.b); }
            }
            foreach (var br in _islandBridges) { _bridged.Add(br.a); _bridged.Add(br.b); }
        }

        /// <summary>Будує вибрані мости (після сіл: стежки від кінців до майданів).</summary>
        private void BuildIslandBridges()
        {
            int idx = 0;
            foreach (var br in _islandBridges)
            {
                var rng = PlanRng.Stream(_in.seed, "island_bridge" + idx++);
                Vector2 dir = (br.eb - br.ea).normalized;
                float S = (br.eb - br.ea).magnitude;
                var a3 = new Vector3(br.ea.x, br.ya + 0.15f, br.ea.y);
                var b3 = new Vector3(br.eb.x, br.yb + 0.15f, br.eb.y);
                BridgeBuilder.Rope(this, a3, b3, Mathf.Clamp(S * 0.06f, 0.3f, 2f), rng);
                // Майданчики під стовпи (на острові — подушкою поля).
                AddPad(br.ea - dir * 0.6f, dir, 1.1f, 1.2f, br.ya + 0.05f, 1.2f, 0.4f, 0.4f);
                AddPad(br.eb + dir * 0.6f, dir, 1.1f, 1.2f, br.yb + 0.05f, 1.2f, 0.4f, 0.4f);
                _plan.obstacles.Add(new Vector4((br.ea.x + br.eb.x) * 0.5f, (br.ea.y + br.eb.y) * 0.5f, S * 0.5f, Mathf.Min(br.ya, br.yb) - 1f));
                _plan.obstacleH.Add(Mathf.Abs(br.yb - br.ya) + 3f);
                IslandPath(br.a, br.ea - dir * 0.6f, br.ea - dir * 8f);
                IslandPath(br.b, br.eb + dir * 0.6f, br.eb + dir * 8f);
                Feature("bridge_island");
                Note($"island bridge {br.a}→{br.b}: span {S:0.#} m, dy {br.yb - br.ya:0.#} m");
                DebugLine(a3, b3, new Color(0.9f, 0.7f, 0.3f));
            }
        }
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>Клас дороги: магістраль (між селами й за край), вулиця (провулок до ключового об'єкта), стежка (від дверей).</summary>
    public enum RoadClass { Trunk, Lane, Path }

    /// <summary>Перетин провалу (ріка, ущелина): краї берегів, підходи, глибина.</summary>
    internal struct Crossing
    {
        public Vector2 a, b;        // краї берегів (міст між ними)
        public Vector2 ea, eb;      // точки підходу дороги
        public float ha, hb;        // висоти країв
        public float low;           // найнижча точка між ними
        public bool water;
        public float waterY;
        public float span;
        /// <summary>У скільки разів обхід дорожчий за дорогу через міст (∞ — обходу немає).</summary>
        public float detour;
        /// <summary>Перетин між двома великими поселеннями (кам'яний міст можна збільшити до ×2).</summary>
        public bool big;
        /// <summary>Клас дороги, що перетинає (магістраль / вулиця / стежка) — від нього тип мосту.</summary>
        public RoadClass cls;
    }

    internal sealed class RoadLine
    {
        public readonly List<Vector2> pts = new List<Vector2>();
        public RoadClass cls;
    }

    /// <summary>
    /// Мережа доріг на SiteMap: A* (16 напрямків) з ціною ухилу, броди до 0.35 м, обхід забудови.
    /// Міст будується лише тоді, коли обходу немає або він у R(Pop) разів довший за дорогу через міст;
    /// уже збудований міст поруч використовується повторно.
    /// </summary>
    internal sealed class RoadNetwork
    {
        private static readonly int[] DX = { -1, -1, -1, 0, 0, 1, 1, 1, 1, 2, 2, 1, -1, -2, -2, -1 };
        private static readonly int[] DZ = { -1, 0, 1, -1, 1, -1, 0, 1, 2, 1, -1, -2, -2, -1, 1, 2 };
        public const float MaxGrade = 0.42f;
        public const float FordDepth = 0.35f;
        public const float MaxSpan = 28f;
        /// <summary>Найдовший мотузяний міст, м (довші за MaxSpan перетини — лише мотузяні).</summary>
        public const float MaxRopeSpan = 100f;

        private readonly SettlementPlanner _c;
        private readonly SiteMap _m;
        private readonly int _n;
        public readonly float[] mul;          // 1 — цілина, 0.5/0.6 — уже дорога
        public readonly bool[] blocked;       // будівлі
        public readonly List<RoadLine> lines = new List<RoadLine>();
        public readonly List<Crossing> bridges = new List<Crossing>();
        /// <summary>Будує міст на перетині (модулі, підходи); false — не вдалося, дорога шукає інший шлях.</summary>
        public Func<Crossing, bool> buildBridge;
        /// <summary>Мотузяний міст через отвір печери (лише якщо сід дозволив, див. caveBridgeOk).</summary>
        public Func<Crossing, bool> buildCaveBridge;
        /// <summary>Тип мосту для перетину (детермінований) — щоб поріг обходу залежав від того, що буде збудовано.</summary>
        public System.Func<Crossing, string> bridgeKind;
        /// <summary>Поріг обходу для мотузяного мосту через каньйон.</summary>
        public const float RopeDetour = 1.35f;
        public bool caveBridgeOk;
        public bool caveBridged;
        private bool cavePass;

        private int[] _comp;
        // Буфери A*.
        private readonly float[] _g;
        private readonly int[] _prev, _open, _closed;
        private int _stamp;
        private readonly MinHeap _heap = new MinHeap();
        private readonly List<Vector2> _tmpA = new List<Vector2>(), _tmpB = new List<Vector2>(), _tmp0 = new List<Vector2>();

        public RoadNetwork(SettlementPlanner c, SiteMap m)
        {
            _c = c; _m = m; _n = m.n;
            int N = _n * _n;
            mul = new float[N];
            for (int i = 0; i < N; i++) mul[i] = 1f;
            blocked = new bool[N];
            _g = new float[N]; _prev = new int[N]; _open = new int[N]; _closed = new int[N];
            _dead = new int[N];
        }

        public bool IsRoad(int i) => i >= 0 && mul[i] < 0.9f;
        public bool IsRoad(Vector2 p) => IsRoad(_m.Index(p));

        // ------------------------------------------------------------------ ціна кроку
        private float StepCost(int x0, int z0, int x1, int z1, int dx, int dz)
        {
            var m = _m;
            int n = _n;
            int i0 = x0 + z0 * n, i1 = x1 + z1 * n;
            if (Mathf.Abs(dx) + Mathf.Abs(dz) == 3)
            {
                // Хід конем: проміжна клітинка теж прохідна.
                int mx = x0 + (Mathf.Abs(dx) == 2 ? dx / 2 : 0), mz = z0 + (Mathf.Abs(dz) == 2 ? dz / 2 : 0);
                int im = mx + mz * n;
                if (blocked[im] || m.h[im] < m.w[im] - FordDepth) return -1f;
                if (!cavePass && m.hdist[im] < 0.7f) return -1f;
                if (Mathf.Abs(m.h[im] - m.h[i0]) > MaxGrade * 1.3f * m.cell * 1.118f) return -1f;
            }
            if (!cavePass && m.hdist[i1] < 0.7f) return -1f;     // отвір печери / край острова
            float d = m.cell * Mathf.Sqrt(dx * dx + dz * dz);
            bool wet = m.h[i1] < m.w[i1] - 0.05f;
            if (wet && m.w[i1] - m.h[i1] > FordDepth) return -1f;
            float g = Mathf.Abs(m.h[i1] - m.h[i0]) / d;
            if (g > MaxGrade) return -1f;
            float over = Mathf.Max(0f, g - 0.15f);
            float c = d * (1f + 4f * g + 30f * over * over) * mul[i1];
            return wet ? c * 3f : c;
        }

        // ------------------------------------------------------------------ A*
        /// <summary>Найдешевший шлях a → b (або до найближчої дороги). Точки — центри клітинок.</summary>
        public bool AStar(Vector2 a, Vector2 b, List<Vector2> outPts, out float cost, bool goalAnyRoad = false, int limit = int.MaxValue)
        {
            cost = 0f;
            outPts?.Clear();
            var m = _m;
            int n = _n;
            if (!m.Idx(a, out int sx, out int sz) || !m.Idx(b, out int tx, out int tz)) return false;
            // Пошук «до будь-якої дороги» з місця, звідки дорога недосяжна (кишеня під скелею, мис, острів),
            // перебирав усю кишеню й нічого не знаходив — і так для кожного кандидата пірса / спуску: секунди на плані з морем.
            // Тепер кишеня, яку вже повністю обійшли без успіху, запам'ятовується до появи нової дороги.
            if (goalAnyRoad)
            {
                if (_deadVer != _roadVer) { _deadStamp++; _deadVer = _roadVer; }
                if (_dead[sx + sz * n] == _deadStamp && _dead[tx + tz * n] != _deadStamp) return false;
            }
            int s = sx + sz * n, t = tx + tz * n;
            if (++_stamp == int.MaxValue) { Array.Clear(_open, 0, _open.Length); Array.Clear(_closed, 0, _closed.Length); _stamp = 1; }
            int st = _stamp;
            _heap.Clear();
            _g[s] = 0f; _prev[s] = -1; _open[s] = st;
            _heap.Push(0f, s);
            int closedCount = 0;
            bool hitLimit = false;
            float hk = m.cell * 0.8f;
            while (_heap.Count > 0)
            {
                int cur = _heap.Pop();
                if (_closed[cur] == st) continue;
                _closed[cur] = st;
                if (cur == t || (goalAnyRoad && cur != s && mul[cur] < 0.9f))
                {
                    cost = _g[cur];
                    if (outPts != null)
                    {
                        for (int k = cur; k >= 0; k = _prev[k]) outPts.Add(m.Center(k));
                        outPts.Reverse();
                    }
                    return true;
                }
                if (++closedCount > limit) { hitLimit = true; break; }
                int cx = cur % n, cz = cur / n;
                for (int k = 0; k < 16; k++)
                {
                    int nx = cx + DX[k], nz = cz + DZ[k];
                    if (nx < 0 || nz < 0 || nx >= n || nz >= n) continue;
                    int nb = nx + nz * n;
                    if (_closed[nb] == st) continue;
                    // Будівлі непрохідні; виняток — вибратися зі сліду на старті й підійти до цілі
                    // (криниця посеред майдану, двері в стіні).
                    if (blocked[nb] && nb != t && !blocked[cur] && Mathf.Max(Mathf.Abs(nx - tx), Mathf.Abs(nz - tz)) > 2) continue;
                    float c = StepCost(cx, cz, nx, nz, DX[k], DZ[k]);
                    if (c < 0f) continue;
                    float ng = _g[cur] + c;
                    if (_open[nb] != st || ng < _g[nb])
                    {
                        _open[nb] = st; _g[nb] = ng; _prev[nb] = cur;
                        float hh = goalAnyRoad ? 0f : Mathf.Sqrt((nx - tx) * (nx - tx) + (nz - tz) * (nz - tz)) * hk;
                        _heap.Push(ng + hh, nb);
                    }
                }
            }
            // Обійшли все досяжне й не дійшли: уся ця область — без дороги (поки не з'явиться нова).
            // (Старт на самій дорозі не рахується метою, тож тоді ділянку не запам'ятовуємо: з іншої точки ця дорога — ціль.)
            if (goalAnyRoad && !hitLimit && mul[s] >= 0.9f)
                for (int i = 0; i < _closed.Length; i++) if (_closed[i] == st) _dead[i] = _deadStamp;
            return false;
        }

        // Пам'ять невдалих пошуків «до дороги»: клітинки повністю обійдених кишень без дороги.
        private readonly int[] _dead;
        private int _deadStamp = 1, _deadVer = -1, _roadVer;

        // ------------------------------------------------------------------ зв'язні області
        /// <summary>Мітки областей, куди дорога доходить без мосту (броди дозволені); -1 — недосяжно.</summary>
        public int[] Components()
        {
            if (_comp != null) return _comp;
            var m = _m;
            int n = _n, N = n * n;
            _comp = new int[N];
            for (int i = 0; i < N; i++) _comp[i] = -1;
            var stack = new Stack<int>();
            int label = 0;
            for (int i0 = 0; i0 < N; i0++)
            {
                if (_comp[i0] >= 0 || m.h[i0] < m.w[i0] + 0.1f || m.slope[i0] > MaxGrade || m.hdist[i0] < 0.7f) continue;
                _comp[i0] = label;
                stack.Push(i0);
                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    int cx = cur % n, cz = cur / n;
                    for (int k = 0; k < 8; k++)
                    {
                        int nx = cx + DX[k], nz = cz + DZ[k];
                        if (nx < 0 || nz < 0 || nx >= n || nz >= n) continue;
                        int nb = nx + nz * n;
                        if (_comp[nb] >= 0) continue;
                        // 8 сусідів: будівлі не враховуються (для меж областей вони не важливі).
                        if (StepCost(cx, cz, nx, nz, DX[k], DZ[k]) < 0f) continue;
                        _comp[nb] = label;
                        stack.Push(nb);
                    }
                }
                label++;
            }
            return _comp;
        }

        public int CompAt(Vector2 p)
        {
            int i = _m.Index(p);
            return i < 0 ? -1 : Components()[i];
        }

        // ------------------------------------------------------------------ забудова
        public void BlockRect(Vector2 c, Vector2 f, float hl, float hw)
        {
            var m = _m;
            Vector2 s = new Vector2(f.y, -f.x);
            float r = Mathf.Sqrt(hl * hl + hw * hw) + m.cell;
            int x0 = Mathf.Max(0, Mathf.FloorToInt((c.x - r + m.half) / m.cell)), z0 = Mathf.Max(0, Mathf.FloorToInt((c.y - r + m.half) / m.cell));
            int x1 = Mathf.Min(_n - 1, Mathf.FloorToInt((c.x + r + m.half) / m.cell)), z1 = Mathf.Min(_n - 1, Mathf.FloorToInt((c.y + r + m.half) / m.cell));
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                Vector2 q = m.Center(x, z) - c;
                if (Mathf.Abs(Vector2.Dot(q, f)) < hl && Mathf.Abs(Vector2.Dot(q, s)) < hw) blocked[x + z * _n] = true;
            }
        }

        /// <summary>Слід будівлі (центр і 4 точки біля кутів) лежить на дорозі.</summary>
        public bool OnRoad(Vector2 p, Vector2 f, Vector2 s, float d, float w)
        {
            for (int i = 0; i < 5; i++)
            {
                Vector2 c = i == 4 ? p : p + f * (d * 0.4f * ((i & 1) == 0 ? 1f : -1f)) + s * (w * 0.4f * ((i & 2) == 0 ? 1f : -1f));
                if (IsRoad(c)) return true;
            }
            return false;
        }

        public RoadLine Commit(List<Vector2> pts, RoadClass cls)
        {
            if (pts == null || pts.Count < 2) return null;
            float mm = cls == RoadClass.Trunk ? 0.5f : 0.6f;
            _roadVer++;
            foreach (var p in pts)
            {
                int i = _m.Index(p);
                if (i >= 0) mul[i] = Mathf.Min(mul[i], mm);
            }
            var line = new RoadLine { cls = cls };
            line.pts.AddRange(pts);
            lines.Add(line);
            return line;
        }

        // ------------------------------------------------------------------ мости
        /// <summary>Точка підходу: від краю берега назад, до першої клітинки, куди може дійти дорога (на висоті кінця мосту).</summary>
        private bool Landing(Vector2 edge, Vector2 other, out Vector2 p)
        {
            var m = _m;
            Vector2 d = (edge - other).normalized;
            float he = _c.HFast(edge);
            p = edge;
            for (int k = 0; k < 8; k++)
            {
                p = edge + d * (k * m.cell * 0.75f);
                int i = m.Index(p);
                if (i < 0) return false;
                if (Mathf.Abs(m.h[i] - he) > 1f + 0.35f * k * m.cell * 0.75f) return false;   // підхід — пандус ≤ 35 %, не стіна
                if (m.h[i] > m.w[i] + 0.3f && m.slope[i] < MaxGrade && !blocked[i]) return true;
            }
            return false;
        }

        private readonly List<Crossing> _cross = new List<Crossing>();
        private float[] _hs = new float[0], _ws = new float[0];
        private Vector2[] _ps = new Vector2[0];

        /// <summary>Перетини провалів поблизу відрізка a–b: найкоротші спершу, не більше одного на 4 м.</summary>
        public List<Crossing> FindCrossings(Vector2 a, Vector2 b)
        {
            _cross.Clear();
            float half = _m.half;
            Vector2 ab = b - a;
            float L = Mathf.Max(ab.magnitude, 1f);
            Vector2 mid = a + ab * 0.5f;
            float R = Mathf.Min(L * 0.5f + 12f, MaxRopeSpan * 0.5f + 12f);
            float step = Mathf.Max(_c.HeightMapCell, 0.75f);
            int n = Mathf.CeilToInt(2f * R / step) + 1;
            if (_hs.Length < n) { _hs = new float[n]; _ws = new float[n]; _ps = new Vector2[n]; }
            var res = new List<Crossing>();
            for (int ai = 0; ai < 18; ai++)
            {
                Vector2 d = SettlementPlanner.Rot(Vector2.right, ai * 10f);
                Vector2 perp = new Vector2(-d.y, d.x);
                for (float off = -R; off <= R; off += 3f)
                {
                    Vector2 o = mid + perp * off - d * R;
                    for (int k = 0; k < n; k++)
                    {
                        _ps[k] = o + d * (k * step);
                        _hs[k] = _c.HFast(_ps[k]);
                        _ws[k] = _c.WFast(_ps[k]);
                    }
                    for (int i = 0; i < n - 2; i++)
                    {
                        if (Mathf.Abs(_ps[i].x) > half - 2f || Mathf.Abs(_ps[i].y) > half - 2f || _hs[i] < _ws[i] + 0.5f) continue;
                        float hi = _hs[i];
                        if (!(_hs[i + 1] < _ws[i + 1] + 0.1f || _hs[i + 1] < hi - 0.8f)) continue;
                        float low = 1e9f, wy = -1e6f;
                        bool water = false;
                        for (int j = i + 1; j < n; j++)
                        {
                            if ((j - i) * step > MaxRopeSpan) break;
                            if (Mathf.Abs(_ps[j].x) > half - 2f || Mathf.Abs(_ps[j].y) > half - 2f) break;
                            float hj = _hs[j];
                            bool bank = hj >= _ws[j] + 0.5f && hj > low + 1.5f && j > i + 1;
                            if (bank && Mathf.Abs(hj - hi) < 2.2f)
                            {
                                float top = Mathf.Min(hi, hj);
                                float span = (j - i) * step;
                                if ((water || low < top - 2f) && low < top - 0.8f && span >= 4f)
                                {
                                    Vector2 cm = (_ps[i] + _ps[j]) * 0.5f;
                                    float t = Mathf.Clamp01(Vector2.Dot(cm - a, ab) / (L * L));
                                    if ((cm - (a + ab * t)).magnitude < 0.35f * L + 10f)
                                        res.Add(new Crossing { a = _ps[i], b = _ps[j], ha = hi, hb = hj, low = low, water = water, waterY = wy, span = span });
                                }
                                break;
                            }
                            if (hj > Mathf.Max(hi, low) + 0.5f && j > i + 1 && low > hi - 0.8f) break;   // горб, а не провал
                            low = Mathf.Min(low, hj);
                            if (hj < _ws[j]) { water = true; wy = Mathf.Max(wy, _ws[j]); }
                        }
                    }
                }
            }
            res.Sort((x, y) => x.span.CompareTo(y.span));
            var seen = new HashSet<long>();
            foreach (var c in res)
            {
                Vector2 cm = (c.a + c.b) * 0.5f;
                // Той самий провал на іншій висоті (русло в каньйоні / бровка) — окремий кандидат.
                long key = ((long)Mathf.FloorToInt(cm.x / 4f) << 40) ^ ((long)(Mathf.FloorToInt(cm.y / 4f) & 0xFFFFF) << 16) ^ (long)(Mathf.FloorToInt(Mathf.Min(c.ha, c.hb) / 2f) & 0xFFFF);
                if (!seen.Add(key)) continue;
                _cross.Add(c);
                if (_cross.Count >= 200) break;
            }
            return _cross;
        }

        /// <summary>
        /// З'єднати a і b дорогою класу cls. Міст — лише коли обходу немає або обхід у R(Pop) разів дорожчий
        /// (R = 3 для малого села … 1.6 для великого); дрібна калюжа обходиться або переходиться бродом.
        /// </summary>
        public bool Connect(Vector2 a, Vector2 b, RoadClass cls, bool allowBridge = true, bool bigEnds = false)
        {
            float aa = _c.Abs;
            bool has0 = AStar(a, b, _tmp0, out float c0);
            float straight = Mathf.Max((b - a).magnitude, 1f);
            float R = Mathf.Lerp(3f, 1.6f, Mathf.Clamp01((aa - 0.4f) / 0.6f));
            // Мотузяний міст через каньйон — легкий: його ставимо вже за коротшого обходу.
            float Rrope = Mathf.Min(R, RopeDetour);
            bool need = !has0 || c0 > Rrope * straight * 1.15f;
            if (allowBridge && need && aa >= 0.2f && buildBridge != null)
            {
                int ka = CompAt(a), kb = CompAt(b);
                float bestCost = float.MaxValue;
                Crossing best = default;
                bool bestReuse = false, found = false;
                var bestA = new List<Vector2>();
                var bestB = new List<Vector2>();
                int tried = 0;
                foreach (var cr0 in FindCrossings(a, b))
                {
                    var cr = cr0;
                    if (!Landing(cr.a, cr.b, out Vector2 ea) || !Landing(cr.b, cr.a, out Vector2 eb)) continue;
                    int ca = CompAt(ea), cb = CompAt(eb);
                    // Кінець a — біля початку дороги (у своїй області; в одній області — ближчий).
                    bool swap = ka != kb ? (ca == kb && cb == ka) : (ea - a).sqrMagnitude > (eb - a).sqrMagnitude;
                    if (swap)
                    {
                        (ea, eb) = (eb, ea); (cr.a, cr.b) = (cr.b, cr.a); (cr.ha, cr.hb) = (cr.hb, cr.ha); (ca, cb) = (cb, ca);
                    }
                    // Обидва кінці досяжні від своїх сіл; міст має щось з'єднувати.
                    if (ca != ka || cb != kb || (ka == kb && !has0)) continue;
                    if (++tried > 6) break;
                    cr.ea = ea; cr.eb = eb; cr.big = bigEnds; cr.cls = cls;
                    if (!AStar(a, ea, _tmpA, out float costA) || !AStar(eb, b, _tmpB, out float costB)) continue;
                    float cost = costA + costB + cr.span * 1.5f;
                    if (cost < bestCost)
                    {
                        bestCost = cost; best = cr; bestReuse = false; found = true;
                        bestA.Clear(); bestA.AddRange(_tmpA); bestB.Clear(); bestB.AddRange(_tmpB);
                    }
                }
                // Уже збудований міст поруч — використати, якщо не набагато гірше (знижка 1.6×).
                foreach (var cr in bridges)
                {
                    for (int dir = 0; dir < 2; dir++)
                    {
                        Vector2 ea = dir == 0 ? cr.ea : cr.eb, eb = dir == 0 ? cr.eb : cr.ea;
                        if (CompAt(ea) != ka || CompAt(eb) != kb) continue;
                        if (!AStar(a, ea, _tmpA, out float costA) || !AStar(eb, b, _tmpB, out float costB)) continue;
                        float cost = (costA + costB + cr.span * 1.5f) / 1.6f;
                        if (cost < bestCost)
                        {
                            bestCost = cost; bestReuse = true; found = true;
                            bestA.Clear(); bestA.AddRange(_tmpA); bestB.Clear(); bestB.AddRange(_tmpB);
                        }
                    }
                }
                // Поріг обходу: для мотузяного мосту через каньйон — нижчий.
                float Rb = R;
                if (found && !bestReuse && bridgeKind != null && bridgeKind(best) == "rope") Rb = Rrope;
                if (found && (!has0 || c0 > Rb * bestCost) && (aa >= 0.4f || !has0))
                {
                    if (bestReuse)
                    {
                        CommitFording(bestA, cls, allowBridge, bigEnds); CommitFording(bestB, cls, allowBridge, bigEnds);
                        return true;
                    }
                    best.detour = has0 ? c0 / bestCost : float.PositiveInfinity;
                    if (buildBridge(best))
                    {
                        bestA.Add(best.a);           // дорога доходить до краю мосту
                        bestB.Insert(0, best.b);
                        bridges.Add(best);
                        CommitFording(bestA, cls, allowBridge, bigEnds); CommitFording(bestB, cls, allowBridge, bigEnds);
                        return true;
                    }
                }
            }
            // Отвір печери: зазвичай обхід; якщо сід дозволив (~20 %) і умови підходять — мотузяний міст через верх.
            if (allowBridge && caveBridgeOk && !caveBridged && aa >= 0.4f && _m.anyHole && buildCaveBridge != null)
            {
                cavePass = true;
                bool hasC = AStar(a, b, _tmpA, out float cc);
                cavePass = false;
                if (hasC && TryCaveBridge(_tmpA, cc, has0, c0, cls)) return true;
            }
            if (has0) { CommitFording(_tmp0, cls, allowBridge, bigEnds); return true; }
            return false;
        }

        private readonly List<Vector2> _fordPart = new List<Vector2>();

        /// <summary>
        /// Дорога (не стежка) переходить воду вбрід (до FordDepth) довше ~2.5 м — замість броду міст: на магістралі
        /// першим кам'яний, далі й на вулицях — дерев'яний місток (тип — BridgeBuilder.Kind). Не вийшло (береги) — брід.
        /// </summary>
        private void CommitFording(List<Vector2> pts, RoadClass cls, bool allowBridge, bool bigEnds)
        {
            // Магістраль — з хутора (її будують на першій стадії, а тип мосту — за стадією, до якої виросте село);
            // вулиці — з «села».
            if (!allowBridge || cls == RoadClass.Path || buildBridge == null || pts.Count < 3
                || (cls != RoadClass.Trunk && _c.Abs < 0.4f - 1e-4f))
            {
                Commit(pts, cls);
                return;
            }
            var m = _m;
            var src = new List<Vector2>(pts);                 // pts може бути робочим списком A*, який міст перезапише
            int start = 0, i = 1;
            while (i < src.Count - 1)
            {
                int ci = m.Index(src[i]);
                if (ci < 0 || m.h[ci] >= m.w[ci] - 0.05f) { i++; continue; }
                int j = i;
                float low = float.MaxValue, wy = -1e6f;
                while (j < src.Count - 1)
                {
                    int cj = m.Index(src[j]);
                    if (cj < 0 || m.h[cj] >= m.w[cj] - 0.05f) break;
                    low = Mathf.Min(low, m.h[cj]); wy = Mathf.Max(wy, m.w[cj]);
                    j++;
                }
                Vector2 a = src[i - 1], b = src[j];
                float span = (b - a).magnitude;
                if (span >= 2.5f && span <= 22f && j > i)
                {
                    var cr = new Crossing
                    {
                        a = a, b = b, ea = a, eb = b, ha = _c.HFast(a), hb = _c.HFast(b), low = low, water = true, waterY = wy,
                        span = span, detour = 1f, big = bigEnds, cls = cls,
                    };
                    if (buildBridge(cr))
                    {
                        _fordPart.Clear();
                        for (int k = start; k <= i - 1; k++) _fordPart.Add(src[k]);
                        Commit(_fordPart, cls);
                        bridges.Add(cr);
                        start = j;
                    }
                }
                i = j + 1;
            }
            _fordPart.Clear();
            for (int k = start; k < src.Count; k++) _fordPart.Add(src[k]);
            Commit(_fordPart, cls);
        }

        private bool TryCaveBridge(List<Vector2> pc, float cc, bool has0, float c0, RoadClass cls)
        {
            var m = _m;
            int runs = 0, i0 = -1, i1 = -1;
            bool inHole = false;
            for (int i = 0; i < pc.Count; i++)
            {
                int ci = m.Index(pc[i]);
                bool hl = ci >= 0 && m.hdist[ci] < 0.7f;
                if (hl && !inHole) { runs++; i0 = i; inHole = true; }
                if (!hl && inHole) { i1 = i; inHole = false; }
            }
            if (runs != 1 || inHole || i0 <= 0 || i1 < 0) return false;
            Vector2 ea = pc[i0 - 1], eb = pc[i1];
            float span = (eb - ea).magnitude;
            float ha = _c.H(ea), hb = _c.H(eb);
            if (span < 2f || span > 18f || Mathf.Abs(ha - hb) > 1.5f) return false;
            if (has0 && c0 <= 1.08f * cc) return false;   // обхід майже такий самий — міст не потрібен
            var cr = new Crossing { a = ea, b = eb, ea = ea, eb = eb, ha = ha, hb = hb, low = Mathf.Min(ha, hb) - 1f, span = span,
                                    detour = has0 ? c0 / cc : float.PositiveInfinity };
            if (!buildCaveBridge(cr)) return false;
            var partA = pc.GetRange(0, i0);
            var partB = pc.GetRange(i1, pc.Count - i1);
            Commit(partA, cls); Commit(partB, cls);
            bridges.Add(cr);
            caveBridged = true;
            return true;
        }

        // ------------------------------------------------------------------ купа
        private sealed class MinHeap
        {
            private float[] _k = new float[256];
            private int[] _v = new int[256];
            public int Count { get; private set; }
            public void Clear() => Count = 0;

            public void Push(float key, int val)
            {
                if (Count == _k.Length) { Array.Resize(ref _k, Count * 2); Array.Resize(ref _v, Count * 2); }
                int i = Count++;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (_k[p] <= key) break;
                    _k[i] = _k[p]; _v[i] = _v[p]; i = p;
                }
                _k[i] = key; _v[i] = val;
            }

            public int Pop()
            {
                int top = _v[0];
                float key = _k[--Count];
                int val = _v[Count];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1;
                    if (l >= Count) break;
                    int r = l + 1;
                    int m = r < Count && _k[r] < _k[l] ? r : l;
                    if (_k[m] >= key) break;
                    _k[i] = _k[m]; _v[i] = _v[m]; i = m;
                }
                if (Count > 0) { _k[i] = key; _v[i] = val; }
                return top;
            }
        }
    }
}

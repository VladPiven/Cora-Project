using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>
    /// Печерне село (Verticality ≤ −0.4): майдан, хати, стежки на дні великої зали — окремо від поверхні
    /// (своя карта дна, своя мережа стежок, свій растр стежок для шейдера, своя зайнятість).
    /// Дворики — «подушки» поля (TerraformPad), бо 2D-растр тераформу описує лише верх землі.
    /// Метод перевірено в sim/cave_village.py (+ cave_pad.py):
    ///  • дно й стеля — сканом поля у стовпчиках зали; ядро хати — стеля ≥ висота + 0.6 м, двір рівняє подушка (≤ 1.2 м);
    ///  • зала під село ≥ ~11 м і чаша озера зсунута від входу (ShapeBuilder) — хати є майже на всіх сідах;
    ///  • стежка від майдану до входу (або до ходів на краях, коли печера закрита) знаходиться завжди.
    /// Руїни (Population &lt; 0): лише 1–2 зруйновані хати, печера — як і була.
    /// </summary>
    public sealed partial class SettlementPlanner
    {
        /// <summary>Значення _surf для печери (не острів: H() — дно печери, W() — печерне озеро).</summary>
        internal const int CaveSurf = 1000;

        // Карта дна й стелі зали (квадратна сітка над залою).
        private float[] _cvFloor, _cvCeil;
        private int _cvN;
        private Vector2 _cvLo;
        private float _cvCell;
        private bool _cvReady;

        internal float CaveWater() => _shape.caveLake > 0.01f && _shape.caveLakeLevel > -1e5f ? _shape.caveLakeLevel : -1e6f;

        /// <summary>Дно печери (білінійно); -1000 — каменю нема куди стати (стіна, низька стеля, поза залою).</summary>
        internal float CaveFloor(Vector2 xz)
        {
            if (!_cvReady) return -1000f;
            float gx = (xz.x - _cvLo.x) / _cvCell, gz = (xz.y - _cvLo.y) / _cvCell;
            if (gx < 0f || gz < 0f || gx > _cvN - 1.001f || gz > _cvN - 1.001f) return -1000f;
            int x0 = (int)gx, z0 = (int)gz;
            float fx = gx - x0, fz = gz - z0;
            int i00 = x0 + z0 * _cvN, i10 = i00 + 1, i01 = i00 + _cvN, i11 = i01 + 1;
            float a = _cvFloor[i00], b = _cvFloor[i10], c = _cvFloor[i01], d = _cvFloor[i11];
            if (float.IsNaN(a) || float.IsNaN(b) || float.IsNaN(c) || float.IsNaN(d))
            {
                // Біля стіни — найближча клітинка (без змішування з «нічим»).
                int ni = (fx < 0.5f ? x0 : x0 + 1) + (fz < 0.5f ? z0 : z0 + 1) * _cvN;
                return float.IsNaN(_cvFloor[ni]) ? -1000f : _cvFloor[ni];
            }
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
        }

        /// <summary>Стеля над точкою (найближча клітинка); +∞ — відкрито (отвір), -∞ — поза залою.</summary>
        internal float CaveCeil(Vector2 xz)
        {
            if (!_cvReady) return float.NegativeInfinity;
            int x = Mathf.RoundToInt((xz.x - _cvLo.x) / _cvCell), z = Mathf.RoundToInt((xz.y - _cvLo.y) / _cvCell);
            if (x < 0 || z < 0 || x >= _cvN || z >= _cvN) return float.NegativeInfinity;
            int i = x + z * _cvN;
            return float.IsNaN(_cvFloor[i]) ? float.NegativeInfinity : _cvCeil[i];
        }

        /// <summary>Над усім слідом (центр, кути, середини сторін) стеля вища за top.</summary>
        internal bool CaveRoomFor(Vector2 c, Vector2 f, Vector2 s, float d, float w, float top)
        {
            for (int a = -1; a <= 1; a++)
            for (int b = -1; b <= 1; b++)
                if (CaveCeil(c + f * (d * 0.5f * a) + s * (w * 0.5f * b)) < top) return false;
            return true;
        }

        /// <summary>
        /// Дно й стеля печери — зі спільної сітки форми (<see cref="Meshing.CaveGrid"/>: Burst, рахується раз разом із висотами
        /// стовпчиків; копію для плану кладе PropsDirector на головному потоці перед стартом плану).
        /// </summary>
        public Meshing.CaveGrid caveGridInput;

        private bool BuildCaveGrid()
        {
            _cvReady = false;
            var g = caveGridInput;
            if (g == null || !g.valid || _shape.hallStrength < 0.3f) return false;
            _cvN = g.n; _cvCell = g.cell; _cvLo = new Vector2(g.lo.x, g.lo.y);
            _cvFloor = g.floor; _cvCeil = g.ceil;
            _cvReady = true;
            return true;
        }

        /// <summary>Растр печери (зараз підставлений у planY): висота дна там, де воно є.</summary>
        private void PrepareCaveRaster()
        {
            int res = _plan.res;
            for (int z = 0; z < res; z++)
            for (int x = 0; x < res; x++)
            {
                var p = new Vector2(_plan.origin.x + (x + 0.5f) * _plan.cell, _plan.origin.y + (z + 0.5f) * _plan.cell);
                float f = CaveFloor(p);
                if (f > -900f) _plan.planY[x + z * res] = f;
            }
        }

        private IslandNet _caveNet;

        /// <summary>Найближча прохідна клітинка карти (не біля стіни, не у воді) у радіусі r.</summary>
        private static bool SnapWalk(SiteMap m, Vector2 p, float r, out Vector2 q)
        {
            q = p;
            if (!m.Idx(p, out int x0, out int z0)) return false;
            int rr = Mathf.CeilToInt(r / m.cell);
            float best = float.MaxValue;
            for (int z = Mathf.Max(0, z0 - rr); z <= Mathf.Min(m.n - 1, z0 + rr); z++)
            for (int x = Mathf.Max(0, x0 - rr); x <= Mathf.Min(m.n - 1, x0 + rr); x++)
            {
                int i = x + z * m.n;
                if (m.hole[i] || m.hdist[i] < 1.2f || m.h[i] < m.w[i] + 0.2f) continue;
                float d = (x - x0) * (x - x0) + (z - z0) * (z - z0);
                if (d < best) { best = d; q = m.Center(i); }
            }
            return best < float.MaxValue;
        }

        /// <summary>Куди ведуть стежки з печерного села: внутрішній кінець входу або (закрита печера) початки ходів.</summary>
        private void CaveExits(List<Vector2> into, out bool viaEntrance, out Vector2 outer)
        {
            into.Clear();
            viaEntrance = false;
            outer = default;
            var sh = _shape;
            bool closed = _in.caveClosed > 0.5f;
            if (!closed)
                for (int i = 0; i + 1 < sh.caveOpenings.Length; i++)
                {
                    var a = sh.caveOpenings[i];
                    if (math.length(a.b.xz - a.a.xz) < 1f) continue;              // шахта — вертикальна, туди стежки нема
                    into.Add(new Vector2(a.a.x, a.a.z) + (new Vector2(a.b.x, a.b.z) - new Vector2(a.a.x, a.a.z)) * 0.3f);
                    var last = sh.caveOpenings[i + 1];
                    Vector2 dir = new Vector2(last.b.x - a.a.x, last.b.z - a.a.z).normalized;
                    outer = new Vector2(last.b.x, last.b.z) + dir * 2f;
                    viaEntrance = true;
                    break;
                }
            if (viaEntrance) return;
            // Ходи: перший сегмент кожного (починається біля стіни зали).
            float3 hc = sh.hallCenter, hr = sh.hallRadii;
            for (int i = 0; i < sh.caveCapsules.Length && into.Count < 3; i++)
            {
                var c = sh.caveCapsules[i];
                float qx = (c.a.x - hc.x) / Mathf.Max(hr.x, 0.1f), qz = (c.a.z - hc.z) / Mathf.Max(hr.z, 0.1f);
                if (qx * qx + qz * qz > 0.8f) continue;
                into.Add(new Vector2(Mathf.Lerp(c.a.x, c.b.x, 0.45f), Mathf.Lerp(c.a.z, c.b.z, 0.45f)));
            }
        }

        /// <summary>Печерне село / руїни. Викликається після сіл на поверхні й островах; на них не впливає.</summary>
        private void PlanCave(System.Func<float, int> target)
        {
            _caveNet = null;
            if (_in.verticality > -0.4f || Abs < 0.03f || _st == null) return;
            if (!BuildCaveGrid()) { Note("cave village: no hall"); return; }
            bool ruins = _plan.ruins;

            var sMap = _map; var sRoads = _roads; var sOcc = _occupied; var sBoxes = _boxes; var sVil = _villages;
            var sRes = _reserved; var sEx = _exclude; var sTall = _tall; var sPG = _placedGlobal; var sB = _buildings;
            var sKD = _keyDoors; var sBig = _bigComps;
            Vector2 outer = default;
            bool viaEntrance = false;
            Village v = null;
            _surf = CaveSurf;
            _plan.SwapCave();
            try
            {
                PrepareCaveRaster();
                _map = new SiteMap();
                _map.Build(this, false, CaveSurf);
                _roads = new RoadNetwork(this, _map);
                _occupied = new List<Vector3>(); _boxes = new List<Box>(); _villages = new List<Village>();
                _reserved = new List<Vector3>(); _exclude = new List<Vector3>(); _tall = new List<Vector2>();
                _placedGlobal = new HashSet<string>(); _buildings = new List<Vector3>(); _keyDoors = new List<Vector2>();
                _bigComps = new List<int>();

                float landArea = 0f;
                for (int i = 0; i < _map.land.Length; i++) if (_map.land[i]) landArea += 1f;
                landArea *= _map.cell * _map.cell;
                int cap = Mathf.FloorToInt(landArea * 0.5f / (_st.plot * 0.6f));
                // Велика зала (велика арена, V → −1) — більше село: до ×2.5 за радіусом зали, максимум 14 хат.
                float hallScale = Mathf.Clamp(_shape.hallRefRadius / 14f, 1f, 2.5f);
                // Руїни — та сама розкладка, що й живе село (частина хат — руїни).
                int HFor(int t) => Mathf.Max(1, Mathf.Min(Mathf.Clamp(Mathf.RoundToInt((t * 0.15f + 2f) * hallScale), 2, 14), Mathf.Max(cap, 1)));
                float RvH(int hh) => Mathf.Min(Mathf.Sqrt(Mathf.Max(hh, 3) * _st.plot * 0.6f / Mathf.PI) * 0.9f + 3f, _shape.hallRadii.x * 0.7f);
                int hMax = HFor(target(1f));
                var rng = PlanRng.Stream(_in.seed, "cave_village");
                float rv = RvH(hMax);
                _absOverride = 1f;

                var exits = new List<Vector2>();
                CaveExits(exits, out viaEntrance, out outer);
                if (!FindSite(rv, rng, false, out Vector2 site)) { Note("cave village: no site"); return; }
                int rec0 = _grow.Count;
                v = new Village { site = site, hmax = hMax, rv = rv, rvMax = rv, main = true };
                _villages.Add(v);
                Core(v);
                if (!ruins) TryPlace("prop_well", site, 0f, 0.3f, 1f, false, PlaceKind.Key);
                float aTrue = Mathf.Abs(_in.population);
                for (int st = 0; st <= _stage; st++)
                {
                    _absOverride = StageA[st];
                    v.top = HFor(target(StageTop(st)));
                    v.rv = RvH(v.top);
                    v.houses = Mathf.Max(v.placed, st < _stage ? v.top : HFor(target(aTrue)));
                    Houses(v, st);
                }
                FinishSurface(rec0);                                     // городів і полів під землею нема (див. FinishSurface)

                // Стежки: до входу / до ходів (закрита печера).
                int paths = 0;
                foreach (var ex in exits)
                {
                    if (!SnapWalk(_map, ex, 6f, out Vector2 q)) continue;
                    if (_roads.AStar(v.plaza, q, _tmpPts, out _, false, 30000)) { _roads.Commit(_tmpPts, RoadClass.Path); paths++; }
                }
                if (!ruins) CaveLamps(v, rng);
                _islandNets.Add(new IslandNet { k = CaveSurf, map = _map, roads = _roads, plaza = v.plaza });
                _caveNet = _islandNets[_islandNets.Count - 1];
                _plan.villages.Add(new Vector3(v.plaza.x, v.plaza.y, v.rv));
                _plan.hasCave = true;
                Feature(ruins ? "cave_ruins" : "cave_village");
                Note($"cave village: houses {v.placed}/{v.want}, paths {paths}/{exits.Count}, cap {cap}");
            }
            finally
            {
                _plan.SwapCave();
                _map = sMap; _roads = sRoads; _occupied = sOcc; _boxes = sBoxes; _villages = sVil;
                _reserved = sRes; _exclude = sEx; _tall = sTall; _placedGlobal = sPG; _buildings = sB;
                _keyDoors = sKD; _bigComps = sBig;
                _surf = -1;
            }

            // Поверхня: стежка від головного села до входу в печеру (печерне село з'єднане з наземним).
            if (v != null && viaEntrance && _roads != null && _villages.Count > 0 && _map != null
                && SnapWalk(_map, outer, 8f, out Vector2 o2))
                _roads.Connect(_villages[0].plaza, o2, RoadClass.Path);
        }

        /// <summary>Ліхтарі вздовж печерних стежок (кожні ~7 м, по черзі з боків) і біля майдану. У печері світять завжди.</summary>
        private void CaveLamps(Village v, System.Random rng)
        {
            int budget = 4 + Mathf.RoundToInt(6f * Abs);
            float side = 1f;
            TryPlace("prop_lamp", v.plaza + Rot(Vector2.up, rng.Range(0f, 360f)) * (v.plazaR + 0.6f), 0f, 0.1f);
            foreach (var line in _roads.lines)
            {
                float acc = 3.5f;
                for (int i = 0; i + 1 < line.pts.Count && budget > 0; i++)
                {
                    Vector2 a = line.pts[i], b = line.pts[i + 1];
                    float L = (b - a).magnitude;
                    if (L < 1e-3f) continue;
                    Vector2 t = (b - a) / L, n = new Vector2(-t.y, t.x);
                    for (float s = acc; s < L; s += 7f)
                    {
                        Vector2 q = a + t * s + n * (side * 1.3f);
                        if (TryPlace("prop_lamp", q, 0f, 0.1f)) { budget--; side = -side; }
                        if (budget <= 0) break;
                    }
                    acc = Mathf.Max(0f, acc - L);
                    if (acc <= 0f) acc = 7f - (L % 7f);
                }
            }
        }
    }
}

using Cora.World;
using UnityEngine;
using static Unity.Mathematics.math;

namespace Cora.Shape
{
    /// <summary>
    /// Перетворює осі Terrain і Verticality на змінні форми (<see cref="ShapeVars"/>).
    /// Тут живе вся "режисура" спектра: який стан на якому діапазоні слайдера.
    /// Додай компонент на об'єкт World поруч із WorldEvaluationManager.
    /// </summary>
    public class ShapeEvaluator : WorldVariableEvaluator
    {
        [Tooltip("Висота гірського масиву при Terrain = +1, м.")]
        [SerializeField, Min(1f)] private float maxMountainHeight = 70f;
        [Tooltip("Глибина каньйону при Terrain = -1 і Sea level = -1 (високогір'я), м. При Sea level ≥ 0 — удвічі менша.")]
        [SerializeField, Min(1f)] private float maxCanyonDepth = 26f;

        public override void Evaluate(in WorldState state, WorldVariables vars)
        {
            // ---------- Terrain ----------
            // +1 високі гори · +0.6 гори · +0.3 пагорби · 0 рівнина
            // -0.15 низина з річкою · -0.5 каньйон · -0.8 глибокий каньйон · -1 западина (широке дно)
            float t = state.terrain;
            float tp = max(t, 0f);
            float tn = max(-t, 0f);

            // Повільно біля нейтралі, швидко біля краю: +0.5 → ~22% висоти, +0.8 → ~60%, +1 → 100%.
            vars.Set(ShapeVars.TerrainAmplitude, maxMountainHeight * pow(tp, 2.2f));
            vars.Set(ShapeVars.TerrainRidge, smoothstep(0.2f, 0.7f, tp));
            vars.Set(ShapeVars.TerrainCanyon, smoothstep(0.05f, 0.3f, tn));
            // Базис ерозії: що вище місцевість над морем (Sea level < 0), то глибше врізаються каньйони.
            float inland = smoothstep(0f, 1f, -state.seaLevel);
            float canyonMax = maxCanyonDepth * lerp(0.5f, 1f, inland);
            vars.Set(ShapeVars.CanyonDepth, lerp(2.5f, canyonMax, pow(smoothstep(0.1f, 1f, tn), 1.3f)));
            vars.Set(ShapeVars.CanyonWiden, smoothstep(0.8f, 1f, tn));
            vars.Set(ShapeVars.TerrainOffset, -1f * smoothstep(0f, 0.3f, tn));

            // ---------- Verticality < 0: печери ----------
            // -0.15…-0.35 грот · -0.35…-0.55 печера з входом · -0.55…-0.75 воронка (вхід згори)
            // -0.75…-0.9 лабіринт ходів · -0.9…-1 закрита зала
            float u = max(-state.verticality, 0f);
            vars.Set(ShapeVars.CaveHall, smoothstep(0.12f, 0.5f, u));
            vars.Set(ShapeVars.CaveDepth, smoothstep(0.2f, 0.7f, u));
            vars.Set(ShapeVars.CaveMound, smoothstep(0.08f, 0.4f, u));
            vars.Set(ShapeVars.CaveEntrance, smoothstep(0.15f, 0.35f, u) * (1f - smoothstep(0.75f, 0.9f, u)));
            vars.Set(ShapeVars.CaveTunnels, smoothstep(0.4f, 0.8f, u));
            vars.Set(ShapeVars.CaveTunnelWiden, smoothstep(0.62f, 0.88f, u));      // ходи → широкі галереї
            vars.Set(ShapeVars.CaveGiant, pow(smoothstep(0.8f, 1f, u), 1.5f));     // зала → величезна
            vars.Set(ShapeVars.CaveShaft, smoothstep(0.55f, 0.7f, u) * (1f - smoothstep(0.86f, 0.95f, u)));
            vars.Set(ShapeVars.CaveColumns, smoothstep(0.7f, 0.9f, u));
            vars.Set(ShapeVars.CaveClosed, smoothstep(0.88f, 1f, u));

            // ---------- Verticality > 0: острови ----------
            // 0.12…0.4 плато · 0.45…0.72 відрив · 0.65…0.95 супутники · 0.85…1 земля йде в хмари
            float w = max(state.verticality, 0f);
            vars.Set(ShapeVars.IslandPlateau, smoothstep(0.12f, 0.4f, w));
            vars.Set(ShapeVars.IslandDetach, smoothstep(0.45f, 0.72f, w));
            vars.Set(ShapeVars.IslandSatellites, smoothstep(0.6f, 0.95f, w));
            vars.Set(ShapeVars.IslandHeight, pow(smoothstep(0.72f, 1f, w), 1.3f));
            vars.Set(ShapeVars.GroundSink, smoothstep(0.85f, 1f, w));
        }
    }
}

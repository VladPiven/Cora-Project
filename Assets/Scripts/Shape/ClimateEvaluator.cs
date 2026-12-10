using Cora.World;
using static Unity.Mathematics.math;

namespace Cora.Shape
{
    /// <summary>
    /// Переводить Climate і Humidity в інтенсивності природних процесів (<see cref="ClimateVars"/>).
    /// Біля нейтралі (±0.35) геометрія не змінюється — лише кольори; ближче до країв процеси вмикаються
    /// все сильніше (та сама нелінійна логіка, що й в інших слайдерів).
    /// Додай компонент на об'єкт World поруч із ShapeEvaluator.
    /// </summary>
    public class ClimateEvaluator : WorldVariableEvaluator
    {
        public override void Evaluate(in WorldState state, WorldVariables vars)
        {
            float c = state.climate;    // -1 мерзлота … +1 лава
            float m = state.humidity;   // -1 пустеля … +1 дощовий ліс (море — окремий повзунок Sea level)
            float cold = max(-c, 0f);
            float heat = max(c, 0f);
            float wet = saturate(0.5f + 0.5f * m);

            // Шкала Climate (за ТЗ, рівномірно):
            //  -1 мерзлота · -0.75 арктика · -0.5 тундра · -0.25 зима · 0 літо
            //  +0.25 тропіки · +0.5 екватор · +0.75 пустеля · +1 лава
            float lava = smoothstep(0.92f, 1f, heat);                                   // лише біля самого ліміту
            // Пустеля — лише спекотно й НЕ волого; біля лави дюни зникають (випалена земля, застигла лава).
            // Чим сухіше — тим раніше (за теплом) починається пустеля: при -1 вологості вже з +0.2 клімату
            // (напівпустеля), при нейтральній — лише з +0.55. Холод і помірний клімат — без піску (кам'янистий степ).
            float arid = smoothstep(0.1f, 0.9f, -m);
            float desertStart = lerp(0.55f, 0.2f, arid);
            // Дюни зникають лише разом із появою лави (+0.92…+0.97), а не раніше.
            float desert = smoothstep(desertStart, desertStart + 0.17f, heat) * (1f - smoothstep(0.92f, 0.97f, heat)) * (1f - smoothstep(0f, 0.15f, m));
            float tropics = smoothstep(0.15f, 0.4f, heat) * (1f - smoothstep(0.6f, 0.72f, heat));

            // ---------- Вивітрювання: змінює форму вже наявного рельєфу ----------
            float frost = smoothstep(0.35f, 0.6f, cold) * (1f - smoothstep(0.8f, 0.95f, cold)) * lerp(1f, 0.35f, wet);
            vars.Set(ClimateVars.ProcFrost, frost);
            vars.Set(ClimateVars.Soften, smoothstep(0.1f, 0.9f, m) * (1f - smoothstep(0.5f, 0.85f, cold)) * (1f - lava));
            // Сухість загострює лише в холоді й помірному кліматі (мороз, кам'янистий степ);
            // у пустелі вітер навпаки шліфує — гори округлі, без борозен.
            vars.Set(ClimateVars.Sharpen, max(arid * (1f - smoothstep(0.4f, 0.7f, heat)), frost * 0.8f));
            vars.Set(ClimateVars.Abrasion, desert * lerp(0.6f, 1f, arid));
            vars.Set(ClimateVars.Arid, arid);
            // Пласкі верхівки (меси): лише дуже сухо І тепло (клімат від ~+0.3);
            // з появою лави (+0.9…+0.94) швидко зникають — вершини знову звичайні.
            vars.Set(ClimateVars.Mesa, smoothstep(0.55f, 0.95f, -m) * smoothstep(0.22f, 0.38f, heat) * (1f - smoothstep(0.9f, 0.94f, heat)));
            vars.Set(ClimateVars.GlacialCarve, smoothstep(0.55f, 0.9f, cold) * lerp(0.5f, 1f, wet));

            // ---------- Холод ----------
            vars.Set(ClimateVars.ProcSnow, smoothstep(0.15f, 0.5f, cold));
            float ice = 0.3f * smoothstep(0.6f, 0.8f, cold) + 0.55f * pow(smoothstep(0.85f, 1f, cold), 1.3f);
            vars.Set(ClimateVars.IceFill, ice * lerp(0.45f, 1f, wet));
            vars.Set(ClimateVars.SeaIce, smoothstep(0.5f, 0.7f, cold));
            vars.Set(ClimateVars.Coldness, smoothstep(0.3f, 0.85f, cold));

            // ---------- Спека ----------
            vars.Set(ClimateVars.ProcKarst, tropics * smoothstep(0.1f, 0.7f, m));             // карст — тропіки + волога
            // Дюни: пустеля (тим більше, чим сухіше; трохи навіть при вологості — сухе русло, береги).
            // Дюни — головний рельєф пустелі (тим більше, чим сухіше).
            vars.Set(ClimateVars.ProcAeolian, desert * lerp(0.5f, 1f, arid));
            vars.Set(ClimateVars.ProcVolcanic, lava);

            // ---------- Вода ----------
            // Калюжі → ріки й малі озера (дощовий ліс, +0.4…+0.8) → море (~+0.9) → океан (+1).
            vars.Set(ClimateVars.Puddles, smoothstep(0.05f, 0.2f, m) * (1f - smoothstep(0.6f, 0.8f, m)));
            vars.Set(ClimateVars.ProcFluvial, smoothstep(0.6f, 0.85f, wet) * (1f - smoothstep(0.4f, 0.7f, cold)) * (1f - lava));
            // Humidity → лише озера (частка площі під водою, до ~18% у дощовому лісі).
            vars.Set(ClimateVars.HasWater, smoothstep(0.38f, 0.48f, m));
            float fill = 0.02f + 0.16f * pow(smoothstep(0.45f, 1f, m), 1.5f);
            // Спека випаровує воду: у пустелі рівень нижчий, біля лави — майже немає.
            fill *= 1f - 0.35f * smoothstep(0.6f, 0.9f, heat) - 0.8f * lava;
            vars.Set(ClimateVars.WaterFill, fill);

            // ---------- Рівень моря (окремий повзунок) ----------
            // -1 високогір'я далеко від моря · 0 звичайна місцевість · +0.3 узбережжя (~8%)
            // · +0.6…+0.8 один бік діорами сповзає під воду (~40–50%) · +0.9 стирчать верхівки · +1 усе під водою.
            float sl = state.seaLevel;
            vars.Set(ClimateVars.Inland, smoothstep(0f, 1f, -sl));
            vars.Set(ClimateVars.HasSea, smoothstep(0.05f, 0.15f, sl));
            // До +0.8 рівень росте повільно (до ~25% площі: низини, нижня частина каньйону) — саме море
            // "заходить" з одного боку (CoastRamp), а не заливає плато калюжами; +0.8…+0.92 — швидко до ~95%;
            // +0.92…+1 — над вершинами (на +1 — на половину сторони діорами вище найвищої точки).
            float sea = 0.25f * pow(smoothstep(0.05f, 0.8f, sl), 1.2f) + 0.7f * smoothstep(0.8f, 0.92f, sl) + smoothstep(0.92f, 1f, sl);
            vars.Set(ClimateVars.SeaFill, sea);

            // ---------- Аномалія: вигляд суперечить формі ----------
            // −1…0 дзеркалить температуру вигляду, 0…+1 — вологість; посередині (|a| = 0.5) — нейтральний вигляд.
            // Форма (усе вище) лишається від справжніх значень; від «поверхневих» — шейдери, рослини, стиль поселень.
            float a = clamp(state.anomaly, -1f, 1f);
            float sc = a < 0f ? lerp(c, -c, -a) : c;
            float sh = a > 0f ? lerp(m, -m, a) : m;
            LookProcesses(sc, sh, out float sSnow, out float sAeol, out float sVolc, out float sPud);
            vars.Set(ClimateVars.SurfClimate, sc);
            vars.Set(ClimateVars.SurfHumidity, sh);
            vars.Set(ClimateVars.SurfSnow, sSnow);
            vars.Set(ClimateVars.SurfAeolian, sAeol);
            vars.Set(ClimateVars.SurfVolcanic, sVolc);
            vars.Set(ClimateVars.SurfPuddles, sPud);
            vars.Set(ClimateVars.SurfWarm, smoothstep(0.1f, 0.4f, max(sc, 0f)));
            // На крайніх значеннях вода «перемикається»: холодний вигляд — лід, сухий — висохле дно.
            vars.Set(ClimateVars.SeaFrozen, smoothstep(0.8f, 0.95f, -a) * smoothstep(0.15f, 0.45f, max(-sc, 0f)));
            vars.Set(ClimateVars.SeaDry, smoothstep(0.8f, 0.95f, a) * smoothstep(0.1f, 0.4f, -sh));
            // Мала вода (калюжі, ставок оази, рисові чеки) висихає раніше — уже з помірної аномалії до сухого вигляду.
            vars.Set(ClimateVars.PondDry, smoothstep(0.45f, 0.75f, a) * smoothstep(0.05f, 0.35f, -sh));

            // ---------- Варіанти берегів за сідом ----------
            // Чорні (вулканічні) пляжі — ~25 % сідів, де рельєф гористий (Terrain > 0.3) і є море (Sea level > 0.4).
            uint hb = hash(new Unity.Mathematics.int2(state.seed, 0xB1AC));
            float rBlack = (hb & 0xFFFF) / 65535f;
            float black = rBlack < 0.25f ? smoothstep(0.3f, 0.4f, state.terrain) * smoothstep(0.4f, 0.5f, sl) : 0f;
            vars.Set(ClimateVars.BlackSand, black);
            // Берегові скелі з пісковику — ~35 % сідів (не в холоді, не біля лави, не разом із чорним піском).
            float rStone = ((hb >> 16) & 0xFFFF) / 65535f;
            vars.Set(ClimateVars.CoastSandstone, rStone < 0.35f ? smoothstep(-0.45f, -0.25f, c) * (1f - lava) * (1f - black) : 0f);
        }

        /// <summary>Процеси, що лише фарбують (сніг, пустеля, випалена земля, калюжі) — ті самі формули, що й вище.</summary>
        public static void LookProcesses(float c, float m, out float snow, out float aeolian, out float volcanic, out float puddles)
        {
            float cold = max(-c, 0f), heat = max(c, 0f);
            float arid = smoothstep(0.1f, 0.9f, -m);
            float desertStart = lerp(0.55f, 0.2f, arid);
            float desert = smoothstep(desertStart, desertStart + 0.17f, heat) * (1f - smoothstep(0.92f, 0.97f, heat)) * (1f - smoothstep(0f, 0.15f, m));
            snow = smoothstep(0.15f, 0.5f, cold);
            aeolian = desert * lerp(0.5f, 1f, arid);
            volcanic = smoothstep(0.92f, 1f, heat);
            puddles = smoothstep(0.05f, 0.2f, m) * (1f - smoothstep(0.6f, 0.8f, m));
        }
    }
}
using Cora.World;

namespace Cora.Shape
{
    /// <summary>
    /// Інтенсивності природних процесів (0..1), які разом задають Climate і Humidity.
    /// Кожен процес — окрема змінна: рельєф, шейдер і будь-які об'єкти читають лише потрібні.
    /// У шейдерах доступні як <c>_World_&lt;Name&gt;</c>.
    /// </summary>
    public static class ClimateVars
    {
        /// <summary>Сніговий покрив (лише шейдер).</summary>
        public static readonly WorldVar ProcSnow = WorldVar.Get("ProcSnow");
        /// <summary>Рівень льоду як частка перепаду висот (0 — немає, ~0.3 — льодовики в долинах, ~0.85 — льодовий щит).</summary>
        public static readonly WorldVar IceFill = WorldVar.Get("IceFill");
        /// <summary>Морозні полігони на рівнинах (холодно + сухо).</summary>
        public static readonly WorldVar ProcFrost = WorldVar.Get("ProcFrost");
        /// <summary>Вітрова обробка: дюни в низинах (спекотно + сухо).</summary>
        public static readonly WorldVar ProcAeolian = WorldVar.Get("ProcAeolian");
        /// <summary>Вулканізм: тріщини → лавові потоки по руслах → лавові озера; кратер лише на справжній горі.</summary>
        public static readonly WorldVar ProcVolcanic = WorldVar.Get("ProcVolcanic");
        /// <summary>Текуча вода: річка по осі долини, плоскі заплави.</summary>
        public static readonly WorldVar ProcFluvial = WorldVar.Get("ProcFluvial");
        /// <summary>Карст: стрімкі вежі-останці й воронки (тропіки + волога).</summary>
        public static readonly WorldVar ProcKarst = WorldVar.Get("ProcKarst");
        /// <summary>0..1 — чи є озера (Humidity).</summary>
        public static readonly WorldVar HasWater = WorldVar.Get("HasWater");
        /// <summary>Озера: частка площі сцени під водою (0.02 — найглибші місця … 0.18 — дощовий ліс).</summary>
        public static readonly WorldVar WaterFill = WorldVar.Get("WaterFill");
        /// <summary>0..1 — чи є море (Sea level &gt; 0).</summary>
        public static readonly WorldVar HasSea = WorldVar.Get("HasSea");
        /// <summary>Море: 0..1 — частка площі під водою (до 0.95); &gt; 1 — вода вище вершин (2 = +60% перепаду над вершиною).</summary>
        public static readonly WorldVar SeaFill = WorldVar.Get("SeaFill");
        /// <summary>0..1 — віддаленість від моря / висота над ним (Sea level &lt; 0): глибше врізання, нижча снігова лінія.</summary>
        public static readonly WorldVar Inland = WorldVar.Get("Inland");
        /// <summary>0..1 — розмивання вологою: гори округлі й нижчі, долини ширші, стіни каньйону пологіші, ярів більше.</summary>
        public static readonly WorldVar Soften = WorldVar.Get("Soften");
        /// <summary>0..1 — загострення сухістю (вітер) і морозом: гострі гребені, стрімкі скелі, тераси.</summary>
        public static readonly WorldVar Sharpen = WorldVar.Get("Sharpen");
        /// <summary>0..1 — вітрове шліфування в пустелі: гори згладжені, без борозен, підніжжя засипані піском.</summary>
        public static readonly WorldVar Abrasion = WorldVar.Get("Abrasion");
        /// <summary>0..1 — посушливість (незалежно від температури): стрімкі терасовані стіни каньйону.</summary>
        public static readonly WorldVar Arid = WorldVar.Get("Arid");
        /// <summary>0..1 — дуже сухо: пласкі верхівки гір (тверда "кришка" породи, як у мес і останців).</summary>
        public static readonly WorldVar Mesa = WorldVar.Get("Mesa");
        /// <summary>0..1 — льодовикова обробка: U-подібні долини й каньйони з широким пласким дном.</summary>
        public static readonly WorldVar GlacialCarve = WorldVar.Get("GlacialCarve");
        /// <summary>0..1 — холод для криги на островах (шапки, бурульки) і в печерах.</summary>
        public static readonly WorldVar Coldness = WorldVar.Get("Coldness");
        /// <summary>0..1 — калюжі на рівних місцях (лише шейдер).</summary>
        public static readonly WorldVar Puddles = WorldVar.Get("Puddles");
        /// <summary>0..1 — вода замерзла (морський лід).</summary>
        public static readonly WorldVar SeaIce = WorldVar.Get("SeaIce");

        // ---------- Аномалія: «поверхневий» вигляд світу (форма лишається від справжніх Climate / Humidity) ----------
        /// <summary>Клімат вигляду: Anomaly &lt; 0 дзеркалить температуру (lerp(C, −C, |a|)).</summary>
        public static readonly WorldVar SurfClimate = WorldVar.Get("SurfClimate");
        /// <summary>Вологість вигляду: Anomaly &gt; 0 дзеркалить вологість (lerp(H, −H, a)).</summary>
        public static readonly WorldVar SurfHumidity = WorldVar.Get("SurfHumidity");
        /// <summary>Сніговий покрив вигляду (як ProcSnow, але від SurfClimate). Він же — «холод вигляду» для лави.</summary>
        public static readonly WorldVar SurfSnow = WorldVar.Get("SurfSnow");
        /// <summary>Пустеля вигляду (пісок, сухі тони) — як ProcAeolian, але від Surf*.</summary>
        public static readonly WorldVar SurfAeolian = WorldVar.Get("SurfAeolian");
        /// <summary>Випалена земля вигляду (чорні тони, обвуглення) — як ProcVolcanic, але від SurfClimate.</summary>
        public static readonly WorldVar SurfVolcanic = WorldVar.Get("SurfVolcanic");
        /// <summary>Калюжі вигляду.</summary>
        public static readonly WorldVar SurfPuddles = WorldVar.Get("SurfPuddles");
        /// <summary>0..1 — тепло вигляду: справжній лід і сніг «тануть» (мокрий синій лід).</summary>
        public static readonly WorldVar SurfWarm = WorldVar.Get("SurfWarm");
        /// <summary>0..1 — море й озера замерзли (лише вигляд): Anomaly ≤ −0.8 і холодний вигляд.</summary>
        public static readonly WorldVar SeaFrozen = WorldVar.Get("SeaFrozen");
        /// <summary>0..1 — море й озера висохли (лише вигляд): Anomaly ≥ +0.8 і сухий вигляд.</summary>
        public static readonly WorldVar SeaDry = WorldVar.Get("SeaDry");
        /// <summary>0..1 — калюжі, ставки оаз і рисові чеки висохли (аномалія до сухого вигляду; раніше за море, з |a| ≈ 0.45).</summary>
        public static readonly WorldVar PondDry = WorldVar.Get("PondDry");
        /// <summary>0..1 — чорний вулканічний пісок на пляжах (Мадейра, Ісландія): ~25 % сідів, Terrain &gt; 0.3 і Sea level &gt; 0.4. Лише вигляд.</summary>
        public static readonly WorldVar BlackSand = WorldVar.Get("BlackSand");
        /// <summary>0..1 — берегові скелі з пісковику (за сідом, не в холоді й не біля лави); під ними — піщаний пляж.</summary>
        public static readonly WorldVar CoastSandstone = WorldVar.Get("CoastSandstone");

        /// <summary>Змінні, що змінюють геометрію (решта — лише для шейдера / об'єктів, меш не перебудовують).</summary>
        public static readonly WorldVar[] Geometry =
        {
            IceFill, ProcFrost, ProcAeolian, ProcVolcanic, HasWater, WaterFill, HasSea, SeaFill, Inland, SeaIce,
            ProcFluvial, ProcKarst, Coldness, Soften, Sharpen, GlacialCarve, Abrasion, Arid, Mesa, WorldVars.Humidity, WorldVars.Climate, WorldVars.SeaLevel,
            CoastSandstone,
        };
    }
}

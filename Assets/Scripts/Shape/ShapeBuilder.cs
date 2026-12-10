using Cora.World;
using Unity.Collections;
using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace Cora.Shape
{
    /// <summary>Параметри регулярної сітки, на якій семплюється поле.</summary>
    public struct GridInfo
    {
        public float3 origin;
        public float cell;
        public float cellY;
        public int nx, ny, nz;
        public float half;
        public float baseY;

        public float3 Spacing => new float3(cell, cellY, cell);
        public int SampleCount => nx * ny * nz;
        public int CellCount => (nx - 1) * (ny - 1) * (nz - 1);
        public int Index(int x, int y, int z) => x + nx * (y + ny * z);
        public float3 SamplePos(int x, int y, int z) => origin + new float3(x, y, z) * Spacing;
    }

    /// <summary>
    /// Збирає <see cref="WorldShape"/> зі змінних світу та скелета <see cref="ShapeLayout"/>.
    /// Рельєф живе у світових метрах (арена — вікно у великий світ). Печера й острови
    /// розміщуються "розумно" відносно рельєфу:
    /// зала — під найвищою товщею поруч, вхід — у найнижчий бік, ходи — завжди під землею,
    /// острів — забирає з собою всю гору, а не тонку скоринку.
    /// </summary>
    public static class ShapeBuilder
    {
        /// <summary>Еталонний розмір арени, для якого задані висоти/ширини рельєфу.</summary>
        public const float ReferenceSize = 40f;
        /// <summary>Як швидко росте ширина форм рельєфу з розміром арени (0 — не росте).</summary>
        public const float FeatureScaleExponent = 0.45f;
        /// <summary>Як швидко росте висота рельєфу з розміром арени. Більше за FeatureScaleExponent → великі арени мають вищі гори.</summary>
        public const float HeightScaleExponent = 0.75f;
        /// <summary>Горизонтальний масштаб каньйону відносно еталону (глибина від нього не залежить). &lt; 1 — вужчий.</summary>
        public const float CanyonXYScale = 0.48f;

        /// <summary>Збірка зі змінних світу (звичайний C#, без Burst). Основний шлях — <see cref="BuildShapeJob"/>.</summary>
        public static WorldShape Build(WorldVariables vars, in ShapeLayout layout, int resolution, int maxVerticalSamples, out GridInfo grid)
        {
            ShapeInputs inputs = ShapeInputs.From(vars);
            return Build(inputs, layout, resolution, maxVerticalSamples, out grid);
        }

        public static WorldShape Build(in ShapeInputs v, in ShapeLayout layout, int resolution, int maxVerticalSamples, out GridInfo grid)
        {
            float size = max(v.arenaSize, 1f);
            var s = new WorldShape
            {
                half = size * 0.5f,
                featureScale = pow(size / ReferenceSize, FeatureScaleExponent),
                heightScale = pow(size / ReferenceSize, HeightScaleExponent),
                offset = v.terrainOffset,
                // Вивітрювання змінює саму форму рельєфу — має бути відоме до будь-якого розрахунку висот.
                soften = v.soften,
                abrasion = v.abrasion,
                arid = v.arid,
                sharpen = v.sharpen,
                glacialCarve = v.glacialCarve,
                mesa = v.mesa,
                mesaCap = 1e9f,
                hillsAmp = 1.2f,
                hillsOffset = layout.hillsOffset,

                mountainAmp = v.terrainAmplitude,
                ridge = v.terrainRidge,
                peakSeed = layout.peakSeed,
                erosionSeed = layout.erosionSeed,
                massifOffset = layout.massifOffset,
                ridgeOffset = layout.ridgeOffset,
                erosionOffset = layout.erosionOffset,

                canyonWeight = v.terrainCanyon,
                canyonDepth = v.canyonDepth,
                canyonWiden = v.canyonWiden,
                canyonDir = new float2(cos(layout.canyonAngle), sin(layout.canyonAngle)),
                canyonSeed = layout.canyonSeed,
                canyonFlow = frac(layout.canyonSeed * 7.31f) > 0.5f ? 1f : -1f,
                plateauOffset = layout.plateauOffset,

                caveNoiseOffset = layout.caveNoiseOffset,
                islandNoiseOffset = layout.islandNoiseOffset,
            };

            BuildPeaks(ref s);
            BuildCanyon(ref s, layout, size);
            BuildMesaCap(ref s, v, size);

            // Спільний кеш висот рельєфу (після mesaCap) для вибірок 9×9, 17×17 і 33×33.
            var heights = HeightGrid.Create(size);
            float2 highest = SampleTerrainRange(ref s, size, ref heights, out float highestH);
            BuildClimate(ref s, v, layout, size, highest, highestH, ref heights);
            heights.Dispose();
            BuildRiver(ref s, size);               // рівень річки в каньйоні йде за дном (після води й клімату)

            BuildCave(ref s, v, layout, size);      // печера враховує рельєф (до островів)
            BuildIslands(ref s, v, layout, size);   // острови враховують рельєф (печер і островів одночасно не буває)

            s.sink = v.groundSink * (size * 0.8f + 30f);

            // ---------- Пропуск печери в DensityJob ----------
            // Колони — єдине тверде тіло печери, що може бути над землею; SMin(k = caveSmooth/2) кожної колони
            // опускає поле максимум на k/4. З островами печера одночасно не буває — інакше пропуск вимикаємо.
            s.caveMargin = s.columns.Length * s.caveSmooth * 0.125f + 1e-3f;
            float columnsTop = -float.MaxValue;
            for (int i = 0; i < s.columns.Length; i++)
            {
                Capsule c = s.columns[i];
                columnsTop = max(columnsTop, max(c.a.y, c.b.y) + c.r);
            }
            bool caveSkip = s.hallStrength > 0f && s.islands.Length == 0;
            s.caveColumnsTop = !caveSkip ? float.MaxValue
                             : s.columns.Length > 0 ? columnsTop + s.caveMargin
                             : -float.MaxValue;

            // ---------- Межі по вертикалі ----------
            float reliefUp = max((s.mountainAmp * 1.3f + s.hillsAmp * 1.6f) * s.heightScale, s.terrainMax - s.offset);
            float reliefDown = (s.hillsAmp * 1.6f + s.canyonDepth * s.canyonWeight * 1.15f) * s.heightScale;
            float hMax = s.offset + reliefUp + s.moundHeight + 1f;
            float hMin = s.offset - reliefDown - 1f;


            if (s.iceFill > 0.005f) hMax = max(hMax, s.terrainMin + (s.terrainMax - s.terrainMin) * s.iceFill + s.iceDome + 1f);
            if (s.aeolian > 0.01f) hMax += s.duneAmp;
            if (s.karst > 0.01f) hMax += 11f * s.heightScale * s.karst;

            for (int i = 0; i < s.islands.Length; i++)
            {
                IslandData isl = s.islands[i];
                float tiltRise = length(new float2(isl.tilt)) * isl.radius * 1.2f;
                hMax = max(hMax, s.offset + reliefUp + isl.baseLift + isl.extraLift * isl.detach + tiltRise + 0.5f);
            }

            if (s.hallStrength > 0f)
            {
                hMin = min(hMin, s.hallFloorY - s.caveBasinRadii.y - 1f);
                for (int i = 0; i < s.caveCapsules.Length; i++)
                {
                    Capsule c = s.caveCapsules[i];
                    hMin = min(hMin, min(c.a.y, c.b.y) - c.r - 0.5f);
                }
            }

            if (s.coastRamp > 0.001f)
            {
                hMin = min(hMin, s.waterLevel - 0.18f * s.half - 1f);   // шельф під водою
                hMax += s.coastRamp * s.coastLift;                      // піднятий протилежний бік
            }
            s.baseY = hMin - clamp(0.12f * size, 1f, 6f);

            // ---------- Сітка ----------
            resolution = max(resolution, 8);
            float cell = size / resolution;
            float top = hMax + 2f * cell;
            float height = top - s.baseY;
            float cellY = max(cell, height / max(maxVerticalSamples - 5, 8));
            int nxz = resolution + 4;
            int ny = (int)ceil((height + 3f * cellY) / cellY) + 1;

            grid = new GridInfo
            {
                cell = cell,
                cellY = cellY,
                nx = nxz,
                nz = nxz,
                ny = ny,
                origin = new float3(-s.half - 1.5f * cell, s.baseY - 1.5f * cellY, -s.half - 1.5f * cell),
                half = s.half,
                baseY = s.baseY,
            };
            s.topY = grid.origin.y + (ny - 1) * cellY;
            return s;
        }

        // ---------------------------------------------------------------------
        //  Гори: таблиця вершин для клітинок навколо арени
        // ---------------------------------------------------------------------

        private static void BuildPeaks(ref WorldShape s)
        {
            s.peakDim = 0;
            if (s.mountainAmp <= 0.01f) return;

            // Запас у 2 клітинки: сусіди 3×3 + точки трохи за межами арени (AO, нормалі).
            float extent = s.half / s.featureScale + 2f * WorldShape.PeakCell;   // вершини живуть в еталонних координатах
            int lo = (int)floor(-extent / WorldShape.PeakCell);
            int hi = (int)floor(extent / WorldShape.PeakCell);
            int dim = hi - lo + 1;
            // FixedList4096Bytes вміщує ~170 вершин → до 13×13 клітинок (арена до ~300 м).
            dim = min(dim, 13);

            s.peakMin = new int2(lo, lo);
            s.peakDim = dim;
            for (int z = 0; z < dim; z++)
            for (int x = 0; x < dim; x++)
                s.peaks.Add(s.MakePeak(new int2(lo + x, lo + z)));
        }

        // ---------------------------------------------------------------------
        //  Діапазон висот і клімат
        // ---------------------------------------------------------------------

        /// <summary>
        /// Кеш значень s.offset + HeightNoise(p) на сітці 33×33 по арені — та сама формула точок, що й у вибірках
        /// 9×9 (/8), 17×17 (/16) і 33×33 (/32). Вузли менших сіток — підмножина більшої, і координати збігаються
        /// біт у біт (ділення на степінь двійки точне), тож кожну висоту рахуємо лише раз.
        /// Валідний лише поки не змінились поля форми, від яких залежить HeightNoise (між mesaCap і кінцем BuildClimate).
        /// </summary>
        private struct HeightGrid
        {
            private const int Dim = 33;
            private NativeArray<float> _h;
            private NativeArray<byte> _has;
            private float _size;

            public static HeightGrid Create(float size) => new HeightGrid
            {
                _h = new NativeArray<float>(Dim * Dim, Allocator.Temp, NativeArrayOptions.UninitializedMemory),
                _has = new NativeArray<byte>(Dim * Dim, Allocator.Temp, NativeArrayOptions.ClearMemory),
                _size = size,
            };

            /// <summary>Вузол (i, j) сітки з n проміжками (n = 8, 16 або 32).</summary>
            public float Get(ref WorldShape s, int i, int j, int n)
            {
                int st = (Dim - 1) / n;
                int k = i * st + Dim * (j * st);
                if (_has[k] == 0)
                {
                    float2 p = (new float2(i, j) / (float)n - 0.5f) * _size * 0.98f;
                    _h[k] = s.offset + s.HeightNoise(p);
                    _has[k] = 1;
                }
                return _h[k];
            }

            public void Dispose()
            {
                if (_h.IsCreated) _h.Dispose();
                if (_has.IsCreated) _has.Dispose();
            }
        }

        /// <summary>Оцінює мінімум/максимум рельєфу вибіркою 9×9 по арені. Повертає найвищу точку поблизу центру.</summary>
        private static float2 SampleTerrainRange(ref WorldShape s, float size, ref HeightGrid heights, out float highestH)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            float bestNear = float.MinValue;
            float2 highest = new float2(0f, 0f);
            highestH = float.NaN;
            for (int i = 0; i < 9; i++)
            for (int j = 0; j < 9; j++)
            {
                float2 p = (new float2(i, j) / 8f - 0.5f) * size * 0.98f;
                float h = heights.Get(ref s, i, j, 8);
                lo = min(lo, h);
                hi = max(hi, h);
                if (length(p) <= 0.3f * size && h > bestNear) { bestNear = h; highest = p; highestH = h; }
            }
            s.terrainMin = lo;
            s.terrainMax = max(hi, lo + 0.5f);
            return highest;
        }

        /// <summary>
        /// Рівень, нижче якого лежить задана частка площі сцени (квантиль висот по сітці 17×17).
        /// coverage 0.02 — вода лише в найглибших місцях, 0.95 — над водою тільки верхівки.
        /// </summary>
        /// <summary>
        /// Спільний рівень "кришки" для пласких верхівок (вологість біля -1): верхні 25% перепаду гір
        /// зрізаються одним пластом. Лише для гір (не для каньйону й рівнини).
        /// </summary>
        private static void BuildMesaCap(ref WorldShape s, in ShapeInputs v, float size)
        {
            s.mesaCap = 1e9f;
            if (s.mesa < 0.01f || s.mountainAmp < 3f || s.canyonWeight > 0.5f) return;
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < 17; i++)
            for (int j = 0; j < 17; j++)
            {
                float2 p = (new float2(i, j) / 16f - 0.5f) * size * 0.98f;
                float h = s.HeightNoise(p) / s.heightScale;   // "сирі" одиниці (до масштабу арени)
                lo = min(lo, h); hi = max(hi, h);
            }
            float rg = max(hi - lo, 0.5f);
            s.mesaCap = lo + rg * (1f - 0.25f * s.mesa);
            s.mesaSmooth = 0.02f * rg;
            s.mesaCliff = v.abrasion * s.mesa;   // пустеля → стрімкі уступи під плато
            s.mesaCliffH = 0.14f * rg;
        }

        /// <summary>Напрямок (з 8) на найнижчий у середньому край діорами — звідти й заходить море.</summary>
        private static float2 LowestSide(ref WorldShape s)
        {
            float best = float.MaxValue;
            float2 bestDir = new float2(1f, 0f);
            for (int k = 0; k < 8; k++)
            {
                float a = k * (PI / 4f);
                float2 d = new float2(cos(a), sin(a));
                float2 perp = new float2(-d.y, d.x);
                float sum = 0f;
                for (int t = -2; t <= 2; t++)
                    sum += s.HeightNoise(d * 0.8f * s.half + perp * (t * 0.3f * s.half));
                if (sum < best) { best = sum; bestDir = d; }
            }
            return bestDir;
        }

        /// <summary>Висоти сітки 17×17, відсортовані за зростанням. Тимчасовий масив — викликач звільняє.</summary>
        private static NativeArray<float> SortedHeights(ref WorldShape s, ref HeightGrid heights)
        {
            const int N = 17;
            var hs = new NativeArray<float>(N * N, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < N; i++)
            for (int j = 0; j < N; j++)
                hs[i + N * j] = heights.Get(ref s, i, j, N - 1);
            hs.Sort();
            return hs;
        }

        private static float LevelForCoverage(ref WorldShape s, NativeArray<float> hs, float coverage)
        {
            float f = saturate(coverage) * (hs.Length - 1);
            int k = (int)f;
            float level = k + 1 < hs.Length ? lerp(hs[k], hs[k + 1], f - k) : hs[hs.Length - 1];
            return max(level, s.terrainMin + 0.05f);
        }

        private static void BuildClimate(ref WorldShape s, in ShapeInputs v, in ShapeLayout layout, float size, float2 highest,
                                         float highestH, ref HeightGrid heights)
        {
            float range = s.terrainMax - s.terrainMin;
            s.climateOffset = layout.climateOffset;
            s.climateSeed = layout.climateSeed;

            // Лід / сніг / мороз
            s.iceFill = v.iceFill;
            s.iceDome = range * 0.1f * smoothstep(0.55f, 0.85f, s.iceFill) + 0.5f * s.heightScale * smoothstep(0.55f, 0.85f, s.iceFill);
            s.seaIce = v.seaIce;
            s.frost = v.procFrost;

            // Пустеля
            s.aeolian = v.procAeolian;
            // Висота гребеня дюни, м. Довжина хвилі росте разом з висотою (кути схилів сталі),
            // тож більші дюни — це збільшена копія менших, а не витягнуті вгору.
            // При 40 м — до ~2.2 м заввишки (~18 м між гребенями), при 240 м — до ~11 м (мега-дюни, ~90 м).
            s.duneAmp = (0.5f + 1.7f * s.aeolian) * pow(size / ReferenceSize, 0.9f);
            s.duneSupply = lerp(0.45f, 0.95f, smoothstep(0.5f, 1f, s.aeolian));   // мало піску — бархани, багато — гряди
            float cl = v.climate;
            float wetness = v.humidity;
            // Озера й річки в теплому кліматі: пісок де-не-де на берегах.
            s.shoreSand = smoothstep(0.05f, 0.35f, cl) * (1f - v.procVolcanic) * smoothstep(0.2f, 0.4f, wetness);
            // Пляжі на будь-якій воді й у будь-якому кліматі (у холоді їх накриває сніг шейдера; чорний пісок проглядає).
            s.coastSandstone = v.coastSandstone;
            s.beachSand = (1f - 0.6f * v.procVolcanic) * lerp(0.75f, 1f, s.coastSandstone);
            s.windDir = new float2(cos(layout.windAngle), sin(layout.windAngle));

            // Лава: тріщини й потоки — скрізь; кратер — лише на справжній горі (рельєф має "звідки").
            s.volcanic = v.procVolcanic;
            if (s.volcanic > 0.01f)
            {
                // Висота найвищої точки вже порахована у SampleTerrainRange (той самий вираз у тій самій точці).
                float peakH = !isnan(highestH) ? highestH : s.offset + s.HeightNoise(highest);
                float relief = s.mountainAmp * s.heightScale;
                s.volcCenter = highest;
                s.craterStrength = s.volcanic * smoothstep(12f, 25f, relief);
                s.craterRim = peakH;
                s.craterRadius = clamp(0.06f * size, 1f, 15f);
                s.craterDepth = s.craterRadius * 0.6f;
            }

            // Перехідні процеси
            s.coldness = v.coldness;
            s.fluvial = v.procFluvial;
            s.karst = v.procKarst;

            // ---- Вода: озера (Humidity) і море (Sea level) — спільний рівень = вищий із двох ----
            s.inland = v.inland;
            float hasLake = v.hasWater;
            float hasSea = v.hasSea;
            NativeArray<float> hs = (hasLake > 0.001f || hasSea > 0.001f) ? SortedHeights(ref s, ref heights) : default;
            float lakeY = hasLake > 0.001f ? LevelForCoverage(ref s, hs, v.waterFill) : float.MinValue;
            float seaY = float.MinValue;
            if (hasSea > 0.001f)
            {
                float fill = v.seaFill;
                float q95 = LevelForCoverage(ref s, hs, 0.95f);
                // до 0.95 — частка площі; далі вода піднімається над вершинами (на +1 — на Size/2 вище найвищої точки)
                if (fill <= 0.95f) seaY = LevelForCoverage(ref s, hs, fill);
                else
                {
                    // Справжня вершина: щільніша сітка (17×17 і 9×9 пропускають гострі піки).
                    float top = s.terrainMax;
                    for (int i = 0; i < 33; i++)
                    for (int j = 0; j < 33; j++)
                    {
                        float h = heights.Get(ref s, i, j, 32);
                        top = max(top, h);
                    }
                    // Повне затоплення: на +1 вода рівно на половину сторони діорами над найвищою точкою
                    // (40 м → +20 м, 240 м → +120 м).
                    seaY = lerp(q95, top + 0.5f * size, saturate(fill - 0.95f));
                }
            }
            if (hs.IsCreated) hs.Dispose();
            s.hasWater = max(hasLake, hasSea);
            s.waterLevel = s.hasWater > 0.001f ? max(lakeY, seaY) : s.terrainMin;
            s.sea = seaY >= lakeY ? hasSea : 0f;     // чи це море (береги, пляжі, морське дно), а не озеро

            // Море заходить з найнижчого боку: максимум на +0.6…+0.8, до +0.45 і після +0.9 — звичайний рельєф.
            float sl = v.seaLevel;
            s.coastRamp = s.sea * smoothstep(0.45f, 0.6f, sl) * (1f - smoothstep(0.8f, 0.9f, sl));
            if (s.coastRamp > 0.001f)
            {
                // Каньйон впадає в море: море — з боку гирла (униз за течією). Інакше — з найнижчого краю.
                s.seaDir = s.canyonWeight > 0.5f ? s.canyonDir * s.canyonFlow : LowestSide(ref s);
                s.coastShore = lerp(0.55f, 0.25f, smoothstep(0.5f, 0.85f, sl));   // берег поступово наступає (зовнішня третина)
                s.coastLift = 0.08f * size;
            }
            s.shoreSand *= 1f - s.sea;
            // Пляжі й берегові дюни — лише біля моря; не в холоді. Біля вулкана — чорний пісок (колір у шейдері).
            s.coastalDunes = s.sea * (1f - smoothstep(-0.4f, -0.6f, cl)) * lerp(0.35f, 1f, smoothstep(0f, 0.7f, cl));
            s.coastBand = clamp(0.04f * range + 0.3f, 0.3f, 3f);

            // ---- Скелясті береги (за сідом). Море: 25 % без скель, 45 % частково, 15 % суцільні, 15 % скелі за пляжем.
            // Озера: лише на ~третині сідів і зрідка — невеликі скелі на кілька метрів. Завжди лишається коридор-спуск.
            s.cliffHeight = 0f;
            if (s.hasWater > 0.001f)
            {
                var cr = new Random(hash(new int2(layout.seed, 0x5C1F)) | 1u);
                float kind = cr.NextFloat();
                float scaleH = clamp(size / 100f, 0.4f, 2.4f);
                bool isSea = s.sea > 0.5f;
                if (isSea && kind >= 0.25f)
                {
                    s.cliffHeight = min(cr.NextFloat(0.08f, 0.15f) * 0.5f * size, 15f);
                    s.cliffCover = kind < 0.70f ? 0f : -2f;                        // частково / суцільні
                    s.cliffBeach = kind >= 0.85f ? 0.35f + 0.1f * s.coastBand : 0.05f;  // за пляжем
                    // Пісковик: під скелями завжди смуга пляжу (уступ починається за нею).
                    if (s.coastSandstone > 0.5f) s.cliffBeach = 0.35f + 0.1f * s.coastBand;
                }
                else if (!isSea && kind < 0.35f)
                {
                    s.cliffHeight = cr.NextFloat(1.5f, 3f) * sqrt(scaleH);
                    s.cliffCover = 0.45f;
                    s.cliffBeach = 0.05f;
                }
                if (s.cliffHeight > 0f)
                {
                    // Довжина ділянок, ширина переходів і коридору — похідні в WorldShape (CliffNoiseScale, CliffSoft, CliffGap…).
                    // Коридор-спуск: поперек берега (якщо море з одного боку — уздовж seaDir), зсунутий убік від центру.
                    float ga = cr.NextFloat(0f, 2f * PI);
                    float2 gd = s.coastRamp > 0.001f ? normalize(s.seaDir + 0.4f * new float2(cos(ga), sin(ga))) : new float2(cos(ga), sin(ga));
                    s.cliffGapDir = gd;
                    s.cliffGapOffset = cr.NextFloat(-0.35f, 0.35f) * 0.5f * size;
                    BuildCliffNear(ref s, size);
                }
            }
        }

        /// <summary>
        /// Сітка близькості води для скель: вузол мокрий, якщо земля (без скель) нижче рівня води; далі — відстань фаскою.
        /// Вага 1 до ~0.8·cliffHeight від води, далі сходить до 0 на ~3·cliffHeight: скеля — лише над водою,
        /// бровка вглиб опускається полого (≤ ~1:3), а низини далеко від води (дельти, заплави, дно каньйону) не отримують уступів.
        /// </summary>
        private static void BuildCliffNear(ref WorldShape s, float size)
        {
            const int D = WorldShape.CliffNearDim;
            float cell = size / (D - 1);
            var dist = new NativeArray<float>(D * D, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            float H0 = s.cliffHeight;
            s.cliffHeight = 0f;                       // рельєф без скель
            s.cliffNearCell = 0f;
            // Вузол «мокрий», якщо в його клітинці є вода: перевіряємо центр і 4 точки довкола (сітка груба).
            for (int j = 0; j < D; j++)
            for (int i = 0; i < D; i++)
            {
                float2 p = new float2(-s.half + i * cell, -s.half + j * cell);
                bool wet = false;
                for (int t = 0; t < 5 && !wet; t++)
                {
                    float2 o = t == 0 ? new float2(0f, 0f) : new float2(t == 1 ? 1f : t == 2 ? -1f : 0f, t == 3 ? 1f : t == 4 ? -1f : 0f) * (0.35f * cell);
                    float2 q = clamp(p + o, -s.half, s.half);
                    wet = s.BaseGroundHeight(q) < s.waterLevel;
                }
                dist[i + j * D] = wet ? 0f : 1e6f;
            }
            s.cliffHeight = H0;
            float dg = cell * 1.41421f;
            for (int j = 0; j < D; j++)
            for (int i = 0; i < D; i++)
            {
                int k = i + j * D;
                float v = dist[k];
                if (i > 0) v = min(v, dist[k - 1] + cell);
                if (j > 0) v = min(v, dist[k - D] + cell);
                if (i > 0 && j > 0) v = min(v, dist[k - D - 1] + dg);
                if (i < D - 1 && j > 0) v = min(v, dist[k - D + 1] + dg);
                dist[k] = v;
            }
            for (int j = D - 1; j >= 0; j--)
            for (int i = D - 1; i >= 0; i--)
            {
                int k = i + j * D;
                float v = dist[k];
                if (i < D - 1) v = min(v, dist[k + 1] + cell);
                if (j < D - 1) v = min(v, dist[k + D] + cell);
                if (i < D - 1 && j < D - 1) v = min(v, dist[k + D + 1] + dg);
                if (i > 0 && j < D - 1) v = min(v, dist[k + D - 1] + dg);
                dist[k] = v;
            }
            // По 4 біти на вузол, у пів-клітинках (0..15).
            s.cliffNear.Clear();
            for (int k = 0; k < D * D; k += 2)
            {
                int lo = clamp((int)round(dist[k] / (0.5f * cell)), 0, 15);
                int hi = k + 1 < D * D ? clamp((int)round(dist[k + 1] / (0.5f * cell)), 0, 15) : 15;
                s.cliffNear.Add((byte)(lo | (hi << 4)));
            }
            s.cliffNearCell = cell;
            dist.Dispose();
        }

        // ---------------------------------------------------------------------
        //  Каньйон: русло через центр + притоки
        // ---------------------------------------------------------------------

        private static void BuildCanyon(ref WorldShape s, in ShapeLayout layout, float size)
        {
            // Каньйон масштабується так само, як решта рельєфу (S^0.45 по горизонталі, S^0.75 по висоті):
            // на більшій арені він ширший і глибший, але займає меншу частку кадру — видно більше світу довкола.
            s.canyonScaleXY = CanyonXYScale * s.featureScale;

            // Зсув осі: центр арени (Key Object) — біля бровки, над прірвою; на великих аренах не більше 30% Size.
            float D = s.canyonDepth;
            float rimRef = ((1f + 0.07f * D) + (D * 0.45f + 6f * (1f - smoothstep(4f, 14f, D)))) * s.canyonScaleXY;
            s.canyonRimDist = rimRef;
            s.canyonHalfLocal = s.half / s.canyonScaleXY;
            s.canyonFloorDist = (1f + 0.07f * D) * s.canyonScaleXY;
            float offset = min(rimRef * 1.05f, 0.3f * size);
            float2 perp = new float2(-s.canyonDir.y, s.canyonDir.x);
            s.canyonOffset = perp * (offset * layout.canyonSide);

            s.clineBias = 0f;
            s.clineBias = s.Cline(0f) / 16f;   // Cline(0) == 0 → русло проходить через центр

            int k = 0;
            for (int t = 0; t < layout.tributaries.Length; t++)
            {
                TributaryLayout tl = layout.tributaries[t];
                float2 cur = new float2(tl.junctionU, s.Cline(tl.junctionU));
                float angle = tl.angle;
                float segLen = tl.length / 3f;

                for (int i = 0; i < 3; i++)
                {
                    angle += i == 0 ? tl.bend0 : (i == 1 ? tl.bend1 : tl.bend2);
                    float2 next = cur + new float2(cos(angle), sin(angle)) * segLen;
                    s.tributaries.Add(new TributarySegment
                    {
                        a = cur,
                        b = next,
                        along0 = i / 3f,
                        alongLen = 1f / 3f,
                        tributary = k,
                    });
                    cur = next;
                }
                k++;
            }
            s.tributaryCount = k;
        }

        // ---------------------------------------------------------------------
        //  Печера
        // ---------------------------------------------------------------------

        private static float Ground(ref WorldShape s, float2 xz) => s.BaseGroundHeight(xz);

        private static void BuildCave(ref WorldShape s, in ShapeInputs v, in ShapeLayout layout, float size)
        {
            float hall = v.caveHall;
            float hallR = clamp(0.2f * size, 0.8f, 16f);
            // З Verticality ≈ −0.35 зала розрахована на печерне село: не менше ~11 м (але ≤ 0.3 арени),
            // чаша озера — далі від входу й трохи менша (sim/cave_village.py: хати є майже на всіх сідах).
            float villageHall = smoothstep(0.25f, 0.35f, v.caveDepth);
            hallR = lerp(hallR, max(hallR, min(11f, 0.3f * size)), villageHall);
            float giant = v.caveGiant;
            // Величезна зала: на маленьких аренах займає більшу частку (і може різатись стінками зрізу).
            float giantR = size * lerp(0.62f, 0.42f, smoothstep(8f, 120f, size));
            float hallREff = lerp(hallR, max(hallR, giantR), giant);
            float moundVar = v.caveMound;
            if (hall <= 0.02f && moundVar <= 0.01f) return;

            // 1. Де: під найвищою товщею поруч із центром (але всередині арени).
            float limit = s.half - hallR * 1.1f;
            float2 hallXZ = new float2(0f, 0f);
            float bestScore = Ground(ref s, hallXZ);
            for (int ring = 1; ring <= 2; ring++)
            {
                float rr = hallR * 0.8f * ring;
                for (int k = 0; k < 8; k++)
                {
                    float a = k * (PI / 4f) + layout.entranceYaw;
                    float2 c = new float2(cos(a), sin(a)) * rr;
                    if (abs(c.x) > limit || abs(c.y) > limit) continue;
                    float score = Ground(ref s, c) - 0.15f * rr;   // легка перевага центру
                    if (score > bestScore) { bestScore = score; hallXZ = c; }
                }
            }

            // 1б. Грот: біля моря (печера з входом, не глибока) печера за шансом від Seed зсувається до берега
            //     і відкривається у воду. Шукаємо місце, де над рівнем моря досить породи, а море — поруч.
            bool grotto = false;
            float2 grottoDir = new float2(1f, 0f);
            float2 shoreXZ = new float2(0f, 0f);
            float grottoW = s.sea * v.caveEntrance * (1f - smoothstep(0.6f, 0.85f, v.caveDepth));
            if (hall > 0.02f && grottoW > 0.5f && s.hasWater > 0.5f && layout.grottoRoll < 0.6f)
            {
                // Скільки породи треба над морем: склепіння (minRock) + зала, у якій над водою лишається повітря.
                float ry = hallREff * 0.55f * hall;
                float coverNeed = 0.4f + (0.6f + 0.12f * hallR) + 0.22f * ry;
                grotto = FindGrottoSite(ref s, hallR, min(hallREff * 0.9f, s.half), coverNeed, limit, layout.entranceYaw,
                                        ref hallXZ, out grottoDir, out shoreXZ);
            }

            // 2. Пагорб над печерою — лише там, де рельєф сам не дає укриття.
            float centerG = Ground(ref s, hallXZ);
            float ringMin = centerG;
            for (int k = 0; k < 8; k++)
            {
                float a = k * (PI / 4f);
                ringMin = min(ringMin, Ground(ref s, hallXZ + new float2(cos(a), sin(a)) * hallR * 1.5f));
            }
            float relief = centerG - ringMin;
            s.moundCenter = hallXZ;
            s.moundRadius = hallR * 1.9f;
            s.moundHeight = moundVar * hallR * 0.85f * (1f - smoothstep(hallR * 0.4f, hallR * 1.2f, relief));

            if (hall <= 0.02f) return;

            // 3. Зала: стеля рахується від найнижчої точки над нею, щоб зала ніде не прорвалась на поверхню.
            float cover = Ground(ref s, hallXZ);
            for (int k = 0; k < 8; k++)
            {
                float a = k * (PI / 4f);
                cover = min(cover, Ground(ref s, hallXZ + new float2(cos(a), sin(a)) * min(hallREff * 0.9f, s.half)));
            }

            float ceiling = lerp(0.12f, 0.55f, v.caveDepth) * hallR;
            float3 radii = new float3(hallREff, hallREff * 0.55f, hallREff * 0.85f) * hall;
            float3 center = new float3(hallXZ.x, cover - ceiling - radii.y, hallXZ.y);
            float minRock = 0.6f + 0.12f * hallR;
            if (grotto)
            {
                // Підлога трохи під водою (море заходить усередину), над водою лишається повітря.
                float cy = s.waterLevel - 0.3f * radii.y + radii.y * 0.55f;
                cy = min(cy, cover - minRock - radii.y * 1.02f);
                if (cy + radii.y * 0.8f < s.waterLevel + 0.4f) grotto = false;   // породи замало — звичайна печера
                else center.y = cy;
            }

            s.hallStrength = hall;
            s.hallRefRadius = hallREff;
            s.hallRadii = radii;
            s.hallCenter = center;
            s.hallFloorY = center.y - radii.y * 0.55f;
            s.caveSmooth = hallREff * 0.22f;
            s.caveNoiseFreq = 1.6f / hallREff;
            s.caveMinRock = minRock;

            // 4. Бічний вхід — у бік найнижчої землі (долина, стіна каньйону).
            float entrance = v.caveEntrance;
            float2 entDir = new float2(cos(layout.entranceYaw), sin(layout.entranceYaw));   // куди вийшов вхід (для чаші озера)
            if (grotto) entDir = grottoDir;
            // Неглибока печера (Verticality 0…−0.3) тримає вхід над водою світу — вода в неї не затікає.
            // Глибші ставлять вхід як звичайно (можуть і затопитись). CaveDepth = smoothstep(0.2, 0.7, |V|): 0.104 ↔ V = −0.3.
            float keepDry = !grotto && s.hasWater > 0.5f ? 1f - smoothstep(0.09f, 0.12f, v.caveDepth) : 0f;
            if (grotto)
            {
                // Вхід гроту — до моря: капсула від зали до лінії берега, нижня половина під водою.
                float r = hallR * 0.42f * max(entrance, 0.8f);
                float3 p0 = center + new float3(grottoDir.x, 0f, grottoDir.y) * radii.x * 0.6f;
                float3 p2 = new float3(shoreXZ.x, s.waterLevel - r * 0.25f, shoreXZ.y);
                float3 p1 = lerp(p0, p2, 0.5f);
                p1.y = max(p1.y, s.waterLevel + r * 0.3f);
                s.caveOpenings.Add(new Capsule { a = p0, b = p1, r = r });
                s.caveOpenings.Add(new Capsule { a = p1, b = p2, r = r * 0.95f });
            }
            else if (entrance > 0.01f)
            {
                float2 bestDir = new float2(cos(layout.entranceYaw), sin(layout.entranceYaw));
                float bestH = float.MaxValue;
                for (int k = 0; k < 12; k++)
                {
                    float a = k * (PI / 6f);
                    float2 dir = new float2(cos(a), sin(a));
                    float2 p = hallXZ + dir * hallR * 2.3f;
                    if (abs(p.x) > s.half - 1f || abs(p.y) > s.half - 1f) continue;
                    // невелика перевага напрямку з Seed, щоб на рівнині вхід не завжди був в один бік
                    float gp = Ground(ref s, p);
                    float hgt = gp - 0.5f * dot(dir, bestDir);
                    bool endWet = gp < s.WaterLevelAt(p) + 0.1f;
                    // Хід не пірнає під воду посередині (тоді дно озера "провалювалось" у печеру й вода обривалась):
                    // або кінець на сухому, або сам кінець — на березі води (там буде поріг, через який вода стікає).
                    bool crossesWet = false;
                    for (int q = 1; q <= 3 && !crossesWet; q++)
                    {
                        float2 pq = hallXZ + dir * hallR * (0.6f + 0.4f * q);
                        crossesWet = Ground(ref s, pq) < s.WaterLevelAt(pq);
                    }
                    if (crossesWet && !endWet) hgt += 1e4f;
                    // Неглибока печера: вхід — на сухому березі, у воду лише якщо інакше ніяк.
                    if (keepDry > 0.5f && (endWet || crossesWet)) hgt += 1e4f;
                    if (hgt < bestH) { bestH = hgt; bestDir = dir; }
                }

                float r = hallR * 0.38f * entrance;
                float3 p0 = center + new float3(bestDir.x, 0f, bestDir.y) * radii.x * 0.6f;
                float2 endXZ = hallXZ + bestDir * hallR * 2.3f;
                float3 p2 = new float3(endXZ.x, Ground(ref s, endXZ) + hallR * 0.2f, endXZ.y);
                float3 p1 = lerp(p0, p2, 0.5f) + new float3(0f, hallR * 0.1f, 0f);
                float outsideW = s.WaterLevelAt(endXZ);
                if (keepDry > 0.5f)
                {
                    // Поріг (низ отвору) — вище води ззовні.
                    float dryY = outsideW + r + 0.3f;
                    p2.y = max(p2.y, dryY);
                    p1.y = max(p1.y, dryY);
                }
                else if (outsideW > -1e5f && Ground(ref s, endXZ) < outsideW + 0.1f && !(s.sea > 0.5f && abs(outsideW - s.waterLevel) < 1e-3f))
                {
                    // Кінець входу — у малій воді (озеро, річка): поріг трохи нижче води, далі хід лише спускається.
                    // Озеро лишається цілим, а через поріг вода стікає струмком у печеру (не заповнює її).
                    p2.y = outsideW - 0.12f + r * 0.9f;
                    p1.y = min(p1.y, p2.y - 0.15f);
                }
                s.caveOpenings.Add(new Capsule { a = p0, b = p1, r = r });
                s.caveOpenings.Add(new Capsule { a = p1, b = p2, r = r * 0.9f });
                entDir = bestDir;
            }

            // 5. Шахта (карстова воронка) — лише там, де порода над залою тонка.
            //    Під горою склепіння не провалюється: товща надто велика.
            float shaft = v.caveShaft;
            if (shaft > 0.01f)
            {
                float2 off = hallXZ + new float2(cos(layout.shaftAngle), sin(layout.shaftAngle)) * hallR * 0.25f;
                float surface = Ground(ref s, off);
                float rock = surface - (center.y + radii.y);
                shaft *= 1f - smoothstep(hallR * 0.9f, hallR * 1.8f, rock);
                if (shaft > 0.01f)
                {
                    float3 bottom = new float3(off.x, center.y + radii.y * 0.5f, off.y);
                    float3 topP = new float3(off.x, surface + 2f, off.y);
                    s.caveOpenings.Add(new Capsule { a = bottom, b = topP, r = hallR * 0.32f * shaft });
                }
            }

            // 6. Ходи: ростуть сегмент за сегментом і завжди лишаються під землею
            //    (назовні виходять лише крізь стінки зрізу діорами).
            float tunnels = v.caveTunnels;
            float widen = 1f + 1.4f * v.caveTunnelWiden;   // ходи → галереї
            for (int i = 0; i < layout.tunnels.Length; i++)
            {
                TunnelLayout t = layout.tunnels[i];
                float g = saturate((tunnels - t.threshold * 0.6f) / 0.4f);
                if (g <= 0.01f) continue;

                float3 cur = center + new float3(cos(t.yaw), 0f, sin(t.yaw)) * radii.x * 0.7f
                                    - new float3(0f, radii.y * 0.2f, 0f);
                float segLen = hallR * t.lengthFactor / 3f;

                for (int k = 0; k < 3; k++)
                {
                    float segScale = saturate(g * 3f - k);
                    if (segScale <= 0.01f) break;

                    float yaw = t.yaw + t.wiggle * sin(k * 1.7f + t.yaw * 3f);
                    float3 dir = new float3(cos(yaw) * cos(t.pitch), sin(t.pitch), sin(yaw) * cos(t.pitch));
                    float3 next = cur + dir * segLen * segScale;
                    float r = hallR * t.radiusFactor * widen * (0.85f + 0.3f * sin(k * 2.1f + t.yaw)) * min(1f, segScale * 1.5f);

                    float groundAbove = Ground(ref s, next.xz);
                    next.y = min(next.y, groundAbove - r * 1.6f);

                    s.caveCapsules.Add(new Capsule { a = cur, b = next, r = r });
                    cur = next;
                }
            }

            // 7. Колони-сталагнати.
            float cols = v.caveColumns;
            if (cols > 0.01f)
            {
                for (int i = 0; i < layout.columns.Length; i++)
                {
                    ColumnLayout c = layout.columns[i];
                    float2 xz = center.xz + c.offsetFactor * radii.x;
                    s.columns.Add(new Capsule
                    {
                        a = new float3(xz.x, s.hallFloorY - 0.5f, xz.y),
                        b = new float3(xz.x, center.y + radii.y * 0.85f, xz.y),
                        r = c.radiusFactor * hallREff * cols,
                    });
                }
            }

            // 8. Підземне озеро у вологому кліматі (у холоді замерзає → крига на дні замість води).
            float hum = v.humidity;
            //    Озеро живе у власній чаші посеред підлоги: спершу калюжа на дні чаші, з вологістю
            //    наповнюється до країв, і лише біля океану (+0.85…+1) трохи підтоплює саму залу.
            s.caveLake = smoothstep(0.1f, 0.3f, hum) * (1f - smoothstep(0.4f, 0.6f, s.coldness)) * smoothstep(0.3f, 0.6f, hall);
            if (s.caveLake > 0.01f)
            {
                float depth = radii.y * 0.4f;
                float2 yawDir = new float2(cos(layout.entranceYaw), sin(layout.entranceYaw));
                float2 lakeXZ = center.xz - lerp(yawDir * 0.15f, entDir * 0.4f, villageHall) * radii.x;
                s.caveBasinCenter = new float3(lakeXZ.x, s.hallFloorY, lakeXZ.y);
                s.caveBasinRadii = new float3(radii.x * 0.55f, depth, radii.z * 0.5f) * lerp(0.6f, 1f, s.caveLake)
                                   * new float3(lerp(1f, 0.8f, villageHall), 1f, lerp(1f, 0.8f, villageHall));
                // Рівень міряється від найнижчої точки всієї печери (дно чаші або найглибший хід)
                // до склепіння зали і росте за тією ж нелінійною кривою, що й вода назовні:
                // довго лише калюжа на дні, з +0.8 — швидко, біля +1 — затоплено більшу частину печери.
                float bottom = s.hallFloorY - s.caveBasinRadii.y;
                for (int i = 0; i < s.caveCapsules.Length; i++)
                {
                    Capsule c = s.caveCapsules[i];
                    bottom = min(bottom, min(c.a.y, c.b.y) - c.r * 0.7f);
                }
                float top = center.y + radii.y * 0.6f;
                float frac = 0.03f + 0.12f * pow(smoothstep(0.1f, 0.82f, hum), 1.5f) + 0.45f * pow(smoothstep(0.82f, 1f, hum), 2f);
                s.caveLakeLevel = bottom + (top - bottom) * frac;
            }
            else
            {
                s.caveBasinRadii = new float3(0f, 0f, 0f);
                s.caveLakeLevel = -1e6f;
            }
            // Печера нижче рівня моря затоплюється до рівня моря (ґрунтові води / вхід).
            if (s.sea > 0.01f && keepDry < 0.5f && s.waterLevel > s.hallFloorY - s.caveBasinRadii.y)
            {
                s.caveLake = max(s.caveLake, s.sea);
                s.caveLakeLevel = max(s.caveLakeLevel, s.waterLevel);
            }

            // Вода назовні (море, озеро, річка) торкається входу — затікає в печеру.
            // Грот: рівень рівно як у моря (одна поверхня з морем). Звичайна печера: вода затікає, доки поріг
            // входу нижчий за неї, і заповнює печеру до того ж рівня, але не вище третини зали — там лишається
            // повітря (якщо зала глибоко, вода стоїть нижче, ніж назовні: стікає всередину).
            if (s.hasWater > 0.5f)
            {
                if (grotto)
                {
                    s.caveLake = max(s.caveLake, 1f);
                    s.caveLakeLevel = s.waterLevel;
                }
                else
                {
                    // Велика вода (море, океан) заповнює печеру; мала (озеро, річка) лише стікає струмком усередину,
                    // а в печері лишаються її власні озера.
                    float inflow = -1e6f;
                    for (int i = 0; i < s.caveOpenings.Length; i++)
                    {
                        Capsule c = s.caveOpenings[i];
                        float sill = max(c.a.y, c.b.y) - c.r;          // найвища точка підлоги цього відрізка
                        for (int e = 0; e < 2; e++)
                        {
                            float2 xz = e == 0 ? c.a.xz : c.b.xz;
                            float outside = s.WaterLevelAt(xz);
                            if (outside < -1e5f || Ground(ref s, xz) > outside + 0.3f) continue;   // цей кінець не у воді
                            if (sill >= outside) continue;                                          // поріг вищий — не затікає
                            bool big = s.sea > 0.5f && abs(outside - s.waterLevel) < 1e-3f;
                            if (big) { inflow = max(inflow, outside); continue; }
                            if (s.caveStream > 0.5f) continue;
                            // Струмок: від води ззовні вздовж осей отворів до зали.
                            float3 other = e == 0 ? c.b : c.a;
                            s.caveStreamPath.Clear();
                            s.caveStreamPath.Add(new float3(xz.x, outside, xz.y));
                            s.caveStreamPath.Add(other);
                            for (int j = 0; j < s.caveOpenings.Length; j++)
                            {
                                if (j == i) continue;
                                Capsule o = s.caveOpenings[j];
                                if (lengthsq(o.b - other) < 1e-4f) { s.caveStreamPath.Add(o.a); break; }
                                if (lengthsq(o.a - other) < 1e-4f) { s.caveStreamPath.Add(o.b); break; }
                            }
                            s.caveStreamWidth = c.r * 0.45f;
                            s.caveStream = 1f;
                        }
                    }
                    if (inflow > -1e5f)
                    {
                        float airCap = center.y + radii.y * 0.3f;
                        float lv = min(inflow, airCap);
                        if (lv > s.caveLakeLevel)
                        {
                            s.caveLake = max(s.caveLake, 1f);
                            s.caveLakeLevel = lv;
                        }
                    }
                }
            }

            // 9. Обмежувальна сфера печери.
            float3 bmin = center - radii, bmax = center + radii;
            for (int i = 0; i < s.caveCapsules.Length; i++)
            {
                Capsule c = s.caveCapsules[i];
                bmin = min(bmin, min(c.a, c.b) - c.r);
                bmax = max(bmax, max(c.a, c.b) + c.r);
            }
            for (int i = 0; i < s.columns.Length; i++)
            {
                Capsule c = s.columns[i];
                bmin = min(bmin, min(c.a, c.b) - c.r);
                bmax = max(bmax, max(c.a, c.b) + c.r);
            }
            for (int i = 0; i < s.caveOpenings.Length; i++)
            {
                Capsule c = s.caveOpenings[i];
                bmin = min(bmin, min(c.a, c.b) - c.r);
                bmax = max(bmax, max(c.a, c.b) + c.r);
            }
            s.caveBoundCenter = (bmin + bmax) * 0.5f;
            s.caveBoundRadius = length(bmax - bmin) * 0.5f + s.caveSmooth + hallREff * 0.3f;
        }

        /// <summary>
        /// Місце для гроту: точка, де над рівнем моря досить породи для зали, а вода — найближче.
        /// Спершу груба сітка суші/води по арені (169 вибірок), потім кандидати навколо центру.
        /// </summary>
        private static bool FindGrottoSite(ref WorldShape s, float hallR, float coverR, float coverNeed, float limit, float yaw,
                                           ref float2 hallXZ, out float2 dir, out float2 shore)
        {
            dir = new float2(1f, 0f);
            shore = new float2(0f, 0f);
            const int G = 13;
            float span = s.half * 0.96f;
            var water = new NativeList<float2>(G * G, Allocator.Temp);
            for (int i = 0; i < G; i++)
            for (int j = 0; j < G; j++)
            {
                float2 p = (new float2(i, j) / (G - 1f) * 2f - 1f) * span;
                if (Ground(ref s, p) < s.waterLevel - 0.3f) water.Add(p);
            }
            if (water.Length == 0) { water.Dispose(); return false; }

            float need = hallR * 0.9f;
            float reach = hallR * 2.6f + 2f * span / (G - 1f);
            float best = float.MinValue;
            bool found = false;
            for (int ring = 0; ring <= 3; ring++)
            {
                int count = ring == 0 ? 1 : 12;
                for (int k = 0; k < count; k++)
                {
                    float a = yaw + k * (2f * PI / 12f);
                    float2 c = new float2(cos(a), sin(a)) * (ring * hallR * 0.8f);
                    if (abs(c.x) > limit || abs(c.y) > limit) continue;
                    float gc = Ground(ref s, c);
                    if (gc - s.waterLevel < need) continue;
                    // Склепіння рахується від найнижчої землі над залою — там теж має бути досить породи.
                    float cover = gc;
                    for (int q = 0; q < 8 && cover - s.waterLevel >= coverNeed; q++)
                    {
                        float aq = q * (PI / 4f);
                        cover = min(cover, Ground(ref s, c + new float2(cos(aq), sin(aq)) * coverR));
                    }
                    if (cover - s.waterLevel < coverNeed) continue;

                    float dBest = float.MaxValue;
                    float2 wBest = c;
                    for (int w = 0; w < water.Length; w++)
                    {
                        float d = length(water[w] - c);
                        if (d < dBest) { dBest = d; wBest = water[w]; }
                    }
                    if (dBest > reach) continue;

                    float score = -dBest + 0.2f * (gc - s.waterLevel) - 0.05f * length(c);
                    if (score <= best) continue;
                    best = score;
                    found = true;
                    hallXZ = c;
                    dir = normalize(wBest - c);
                    // Берег — перша точка в бік води, де земля нижче рівня (уточнення кроком ~0.3 радіуса зали).
                    shore = wBest;
                    for (int t = 1; t <= 12; t++)
                    {
                        float2 q = c + dir * (t * hallR * 0.3f);
                        if (Ground(ref s, q) < s.waterLevel) { shore = q; break; }
                    }
                }
            }
            water.Dispose();
            return found;
        }

        // ---------------------------------------------------------------------
        //  Річка в каньйоні
        // ---------------------------------------------------------------------

        /// <summary>
        /// Профіль рівня води вздовж русла каньйону. Море лишається рівним; там, де дно піднімається вище
        /// моря, вода йде за дном (глибина плавно меншає вгору за течією) і ніколи не тече вгору.
        /// Що вище море, то глибша річка й далі вона заходить.
        /// </summary>
        private static void BuildRiver(ref WorldShape s, float size)
        {
            s.riverActive = 0f;
            s.riverLevels.Clear();
            s.riverBeds.Clear();
            if (s.hasWater < 0.5f || s.canyonWeight < 0.5f) return;

            const int N = 100;   // FixedList512Bytes<float> вміщує 127
            const int K = 10;    // зразків поперечного перерізу в кожен бік
            float uHalf = s.canyonHalfLocal * 1.45f;   // до кутів арени по діагоналі
            float du = 2f * uHalf / (N - 1);
            float2 perp = new float2(-s.canyonDir.y, s.canyonDir.x);

            // Ширина, до якої річка заповнює каньйон: дно (з розширенням і льодовиковою U-формою) + осип до підніжжя стін;
            // волога — ширша й глибша. Раніше рівень рахувався від найнижчої точки дна + сталої глибини, а русло мало
            // ширину «базового» дна (~1.4 м на арені 169 м): природна вода при такому рівні була вдвічі ширша, і RiverShape
            // піднімав обабіч «вали» над водою — струмочок між двома хребтами (прототип sim/canyon_river_level.py).
            float D = s.canyonDepth;
            float floorAct = (1f + 0.07f * D) * (1f + 1.2f * s.canyonWiden) * (1f + 1.2f * s.glacialCarve) * s.canyonScaleXY;
            float rimW = (D * 0.45f + 6f * (1f - smoothstep(4f, 14f, D))) * s.canyonScaleXY;
            float target = max((floorAct + 0.3f * rimW) * (0.8f + 0.4f * s.fluvial), 1f);
            float reach = (floorAct + rimW) * 1.2f;
            float maxRise = max(0.6f, 0.6f * D * s.heightScale);

            var floorH = new NativeArray<float>(N, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var lvT = new NativeArray<float>(N, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var prof = new NativeArray<float>(2 * K + 1, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            float minFloor = float.MaxValue;
            // Переріз — через зразок (дорого: повна висота землі), між ними — інтерполяція.
            for (int i = 0; i < N; i += 2)
            {
                float u = -uHalf + i * du;
                float2 axis = s.canyonOffset + s.canyonScaleXY * (u * s.canyonDir + s.Cline(u) * perp);
                // Поперек — перпендикулярно до самого русла (на закрутах вісь іде навскіс).
                float dc = s.Cline(u + 0.5f) - s.Cline(u - 0.5f);
                float2 cross = normalize(perp - dc * s.canyonDir);
                for (int k = 0; k <= K; k++)
                {
                    float d = reach * k / K;
                    prof[K + k] = Ground(ref s, axis + cross * d);
                    if (k > 0) prof[K - k] = Ground(ref s, axis - cross * d);
                }
                float f = min(prof[K], min(prof[K + 1], prof[K - 1]));
                // Рівень, за якого вода сягає цільової ширини (середнє двох боків), — бісекція.
                float lo = f + 0.3f, hi = f + maxRise;
                for (int it = 0; it < 18; it++)
                {
                    float m = 0.5f * (lo + hi);
                    float wetW = 0.5f * (WetReach(prof, K, 1, m, reach) + WetReach(prof, K, -1, m, reach));
                    if (wetW < target) lo = m; else hi = m;
                }
                floorH[i] = f;
                lvT[i] = lo;
            }
            for (int i = 1; i < N; i += 2)
            {
                int j = i + 1 < N ? i + 1 : i - 1;   // сусідні парні — пораховані
                floorH[i] = 0.5f * (floorH[i - 1] + floorH[j]);
                lvT[i] = 0.5f * (lvT[i - 1] + lvT[j]);
            }
            for (int i = 0; i < N; i++)
            {
                float u = -uHalf + i * du;
                float2 axis = s.canyonOffset + s.canyonScaleXY * (u * s.canyonDir + s.Cline(u) * perp);
                if (abs(axis.x) <= s.half && abs(axis.y) <= s.half) minFloor = min(minFloor, floorH[i]);
            }
            prof.Dispose();

            float flood = s.waterLevel - minFloor;
            if (flood < 0.1f) { floorH.Dispose(); lvT.Dispose(); return; }

            int start = s.canyonFlow > 0f ? N - 1 : 0;   // гирло — униз за течією
            int step = s.canyonFlow > 0f ? -1 : 1;
            for (int i = 0; i < N; i++) { s.riverLevels.Add(s.waterLevel); s.riverBeds.Add(s.waterLevel); }
            float minDepth = 0.35f + 0.15f * s.heightScale;
            float level = s.waterLevel;
            bool wet = false, any = false;
            float dry = 0f;
            float rampLen = 0.15f * size;
            for (int k = 0; k < N; k++)
            {
                int i = start + k * step;
                float lv;
                if (floorH[i] < s.waterLevel - 0.05f) { wet = true; dry = 0f; lv = s.waterLevel; }
                else if (!wet) lv = s.waterLevel;
                else
                {
                    // Від гирла глибина набирається поступово (на ~15 % арени): поверхня річки плавно переходить
                    // у море, без сходинки там, де дно виходить з-під моря (sim/river_mouth.py).
                    dry += du * s.canyonScaleXY;
                    float depth = (lvT[i] - floorH[i]) * smoothstep(0f, rampLen, dry);
                    lv = max(floorH[i] + depth, level);           // вода не тече вгору
                }
                lv = max(lv, s.waterLevel);
                level = max(level, lv);
                any |= lv > s.waterLevel + 0.05f;
                s.riverLevels[i] = lv;
                s.riverBeds[i] = min(floorH[i], lv - minDepth);
            }
            floorH.Dispose();
            lvT.Dispose();

            if (!any) { s.riverLevels.Clear(); s.riverBeds.Clear(); return; }
            s.riverActive = 1f;
            s.riverU0 = -uHalf;
            s.riverDu = du;
            s.riverChannel = target;
            s.riverHalfWidth = target * 1.8f;   // русло + береги (за руслом — уже стіни; ямки нижче рівня RiverShape підсипає)
        }

        /// <summary>Відстань від осі (м), де переріз уперше піднімається над рівнем lv; side = ±1.</summary>
        private static float WetReach(NativeArray<float> prof, int K, int side, float lv, float reach)
        {
            float prevH = prof[K];
            for (int k = 1; k <= K; k++)
            {
                float h = prof[K + side * k];
                if (h >= lv)
                {
                    float t = (lv - prevH) / max(h - prevH, 1e-4f);
                    return reach * (k - 1 + saturate(t)) / K;
                }
                prevH = h;
            }
            return reach;
        }

        // ---------------------------------------------------------------------
        //  Острови
        // ---------------------------------------------------------------------

        /// <summary>
        /// Найнижчий рівень землі під майбутнім островом — від нього міряється товщина.
        /// groundC = Ground(c) (рахується разом із "сирою" висотою в центрі, див. <see cref="AddIsland"/>).
        /// </summary>
        private static float LowestUnder(ref WorldShape s, float2 c, float radius, float groundC)
        {
            float low = groundC;
            for (int k = 0; k < 8; k++)
            {
                float a = k * (PI / 4f);
                low = min(low, Ground(ref s, c + new float2(cos(a), sin(a)) * radius * 0.7f));
            }
            return low;
        }

        /// <summary>Середня "сира" висота рельєфу під островом. heightC = HeightNoise(c).</summary>
        private static float MeanUnder(ref WorldShape s, float2 c, float radius, float heightC)
        {
            float sum = heightC;
            for (int k = 0; k < 8; k++)
            {
                float a = k * (PI / 4f);
                sum += s.HeightNoise(c + new float2(cos(a), sin(a)) * radius * 0.6f);
            }
            return sum / 9f;
        }

        /// <summary>Літаючий острів не тоне: якщо море підняте, низ острова лишається над водою.</summary>
        private static void KeepAboveWater(ref WorldShape s, int index)
        {
            if (s.sea <= 0.01f) return;
            IslandData isl = s.islands[index];
            float fly = smoothstep(0.3f, 0.7f, isl.detach);
            if (fly <= 0f) return;
            float bottom = isl.baseLevel + isl.baseLift + isl.extraLift * isl.detach - 1.6f * isl.thickness;
            float need = s.waterLevel + 0.6f - bottom;
            if (need <= 0f) return;
            isl.extraLift += need / max(isl.detach, 0.3f) * fly * s.sea;
            s.islands[index] = isl;
        }

        /// <summary>
        /// Додає острів, рахуючи baseLevel і meanHeight. Висота в центрі потрібна обом — рахуємо її один раз
        /// (Ground(c) = BaseGroundHeight(c, HeightNoise(c))). Список островів заповнений — острів пропускаємо
        /// (FixedList512 вміщує 11 островів; без перевірки переповнення в білді пошкодило б пам'ять).
        /// </summary>
        private static void AddIsland(ref WorldShape s, IslandData isl)
        {
            if (s.islands.Length >= s.islands.Capacity) return;
            float heightC = s.HeightNoise(isl.center, out float channelC);
            float groundC = s.BaseGroundHeight(isl.center, heightC, channelC);
            isl.baseLevel = LowestUnder(ref s, isl.center, isl.radius, groundC);
            isl.meanHeight = MeanUnder(ref s, isl.center, isl.radius, heightC);
            s.islands.Add(isl);
            KeepAboveWater(ref s, s.islands.Length - 1);
        }

        private static void BuildIslands(ref WorldShape s, in ShapeInputs v, in ShapeLayout layout, float size)
        {
            float plateau = v.islandPlateau;
            float detach = v.islandDetach;
            float sats = v.islandSatellites;
            float high = v.islandHeight;
            float liftMul = 1f + 1.8f * high;     // екстремальна стадія: острови піднімаються значно вище

            float centralR = clamp(0.24f * size, 1f, 40f) * (1f + 0.3f * high);

            if (plateau > 0.005f)
            {
                AddIsland(ref s, new IslandData
                {
                    center = new float2(0f, 0f),
                    radius = centralR,
                    baseLift = plateau * clamp(0.12f * size, 1.5f, 8f),
                    extraLift = clamp(0.28f * size, 1f, 60f) * liftMul,
                    detach = detach,
                    thickness = centralR * 0.9f,
                    tilt = new half2(new float2(cos(layout.shaftAngle), sin(layout.shaftAngle)) * 0.04f),
                    warpSeed = 0f,
                });
            }

            for (int i = 0; i < layout.satellites.Length; i++)
            {
                SatelliteLayout sl = layout.satellites[i];
                float g = saturate((sats - sl.threshold * 0.6f) / 0.4f);
                if (g <= 0.005f) continue;

                float r = sl.radiusFactor * size * (1f + 0.3f * high);
                // Кільце між центральним островом і стінками арени — супутники не перетинаються з ним і не ріжуться стінками.
                float minD = centralR + r + 0.03f * size;
                float maxD = max(minD, s.half - r - 0.02f * size);
                float dist = lerp(minD, maxD, sl.distanceT);
                float2 c = new float2(cos(sl.angle), sin(sl.angle)) * dist;

                AddIsland(ref s, new IslandData
                {
                    center = c,
                    radius = r,
                    baseLift = 0f,
                    extraLift = sl.liftFactor * size * liftMul,
                    detach = g,
                    thickness = r * 1.1f,
                    tilt = new half2(new float2(cos(sl.warpSeed * 1.7f), sin(sl.warpSeed * 1.7f)) * 0.09f),
                    warpSeed = sl.warpSeed,
                });
            }
        }
    }
}

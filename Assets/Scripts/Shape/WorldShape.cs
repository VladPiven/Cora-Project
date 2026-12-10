using Unity.Collections;
using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace Cora.Shape
{
    /// <summary>Капсула (відрізок із радіусом) — будівельний блок ходів, шахти й колон.</summary>
    public struct Capsule
    {
        public float3 a;
        public float3 b;
        public float r;
    }

    /// <summary>Острів: центральний або супутник.</summary>
    public struct IslandData
    {
        public float2 center;
        public float radius;
        public float baseLift;   // підйом плато ДО відриву (лише центральний)
        public float extraLift;  // додатковий підйом після відриву
        public float detach;     // 0..1
        public float thickness;  // товщина "конуса" знизу, від baseLevel
        public float baseLevel;  // найнижчий рівень землі під островом (до підйому) — острів забирає всю гору
        public float meanHeight; // середня "сира" висота під островом
        public half2 tilt;       // нахил острова (м/м); half — щоб 11 островів влізли в 512 байтів
        public float warpSeed;

        /// <summary>Скільки рельєфу лишається після відриву: центральний острів (має плато) — 50%, супутники — 40%.</summary>
        public float Flatten => baseLift > 0f ? 0.5f : 0.4f;
    }

    /// <summary>Результат кліматичного шару в стовпчику xz.</summary>
    public struct ClimateSample
    {
        public float ground;    // земля з дюнами, полігонами, вулканом, береговими терасами (без льоду)
        public float iceLevel;  // верх льоду (може бути нижче землі — тоді льоду немає)
        public float sand;      // 0..1 — пісок на поверхні
        public float lava;      // 0..1 — лава на поверхні
    }

    /// <summary>Вершина гори (попередньо розрахована в ShapeBuilder для клітинок навколо арени).</summary>
    public struct PeakData
    {
        public float2 position;
        public float height;   // 0..1
        public float radius;   // м
        public float2 spurSeed;
    }

    /// <summary>Відрізок притоки каньйону в локальних координатах русла (u — уздовж, v — поперек).</summary>
    public struct TributarySegment
    {
        public float2 a;
        public float2 b;
        public float along0;     // частка довжини притоки на початку відрізка
        public float alongLen;   // частка довжини, яку займає відрізок
        public int tributary;
    }

    /// <summary>
    /// Повний опис форми світу як функції густини d(p): d &lt; 0 — ґрунт, d &gt; 0 — повітря.
    /// Чиста struct без посилань на сцену: Burst-сумісна, детермінована.
    /// Заповнюється <see cref="ShapeBuilder"/>.
    /// </summary>
    public struct WorldShape
    {
        public const float PeakCell = 34f;

        // --- Контейнер ---
        public float half;
        public float baseY;
        public float topY;

        // --- Рельєф: загальне ---
        public float featureScale;   // горизонтальний масштаб рельєфу (росте з розміром арени)
        public float heightScale;    // вертикальний масштаб рельєфу (росте швидше → вищі гори на великій арені)
        public float offset;
        public float hillsAmp;
        public float2 hillsOffset;
        public float sink;

        // --- Гори ---
        public float mountainAmp;
        public float ridge;
        public uint peakSeed;
        public uint erosionSeed;
        public float2 massifOffset;
        public float2 ridgeOffset;
        public float2 erosionOffset;
        public FixedList4096Bytes<PeakData> peaks;   // таблиця вершин peakDim × peakDim
        public int2 peakMin;
        public int peakDim;

        // --- Каньйон ---
        public float canyonWeight;
        public float canyonDepth;
        public float canyonWiden;
        public float2 canyonDir;     // напрямок русла
        public float2 canyonOffset;  // точка, через яку проходить русло (світові метри)
        public float canyonScaleXY;  // горизонтальний масштаб каньйону (глибина від нього не залежить)
        public float canyonSeed;
        public float canyonFlow;     // ±1 — у який бік уздовж canyonDir тече річка (там гирло й море)
        public float canyonHalfLocal; // півсторона арени в одиницях каньйону
        public float clineBias;      // зсув, щоб русло проходило через центр арени
        public float2 plateauOffset;
        public FixedList512Bytes<TributarySegment> tributaries;
        public int tributaryCount;

        // --- Клімат і вода ---
        public float terrainMin;        // діапазон висот рельєфу до кліматичних змін (оцінка вибіркою)
        public float terrainMax;
        public float iceFill;           // частка перепаду, до якої лід заповнює западини
        public float iceDome;           // опуклість льодового щита, м
        public float seaIce;            // 0..1
        public float frost;
        public float aeolian;
        public float duneAmp;           // м — висота гребеня найбільших дюн
        public float duneSupply;        // 0..1 — запас піску (бархани → гряди)
        public float sea;               // 0..1 — вода є морем (не озером): пляжі, морське дно, дельти
        public float inland;            // 0..1 — високогір'я далеко від моря: глибше врізання річок
        public float canyonFloorDist;   // м — напівширина дна каньйону
        public float coastalDunes;      // 0..1 — пляжі й дюни біля моря/океану
        public float shoreSand;         // 0..1 — рідкі піщані плями на берегах озер і річок (тепло)
        public float beachSand;         // 0..1 — пляжі на берегах будь-якої води (моря, озер, річок), крім холоду
        public float coastSandstone;    // 0..1 — берегові скелі з пісковику: під ними суцільний піщаний пляж
        public float2 windDir;
        public float2 climateOffset;
        public uint climateSeed;
        public float volcanic;          // 0..1 — тріщини → лавові потоки по руслах → лавові озера
        public float craterStrength;    // 0..1 — кратер лише там, де є справжня гора
        public float2 volcCenter;       // найвища вершина біля центру
        public float craterRim;         // висота краю кратера
        public float craterRadius;
        public float craterDepth;
        public float coldness;          // 0..1 — для криги на островах і в печерах
        public float soften;            // 0..1 — розмивання вологою
        public float sharpen;           // 0..1 — загострення сухістю й морозом
        public float glacialCarve;      // 0..1 — U-долини
        public float mesa;              // 0..1 — пласкі верхівки (дуже сухо)
        public float mesaCap;           // рівень твердого пласта (у "сирих" одиницях рельєфу); 1e9 — вимкнено
        public float mesaSmooth;        // радіус згладжування краю плато
        public float mesaCliff;         // 0..1 — пустеля: під плато стрімкий уступ (останці, як у Долині монументів)
        public float mesaCliffH;        // висота уступу
        public float coastRamp;         // 0..1 — море заходить з одного боку: той бік пологішає й іде під воду
        public float coastShore;
        public float coastLift;         // м — наскільки піднімається протилежний (сухопутний) бік        // положення берега вздовж seaDir (-1..1 від центру до краю)
        public float2 seaDir;           // напрямок до моря (у бік найнижчого краю діорами)
        public float abrasion;          // 0..1 — вітрове шліфування (пустеля)
        public float arid;              // 0..1 — посушливість (тераси каньйону)
        public float canyonRimDist;     // середня відстань від осі каньйону до бровки, м
        public float fluvial;           // 0..1 — річка, заплави
        public float karst;             // 0..1 — вежі й воронки
        public float caveLakeLevel;     // рівень підземного озера (якщо caveLake > 0)
        public float caveLake;
        public float3 caveBasinCenter;  // чаша підземного озера, вирізана в підлозі зали
        public float3 caveBasinRadii;   // y = глибина чаші; 0 — чаші немає
        public float hasWater;
        public float waterLevel;        // абсолютна висота води
        public float coastBand;         // ширина берегової смуги по висоті, м

        // --- Скелясті береги (тип — за сідом): уступ одразу над водою (або за пляжем) ---
        public float cliffHeight;       // м; 0 — скель немає
        public float cliffCover;        // поріг шуму: −2 — суцільні, 0 — приблизно половина берега, 0.45 — зрідка
        public float cliffBeach;        // м над водою (за вихідною висотою), де починається уступ: 0.05 — одразу, ~0.5 — за пляжем
        public float2 cliffGapDir;      // напрямок коридору-спуску (без скель), що перетинає берег
        public float cliffGapOffset;    // зсув осі коридору вбік від центру, м
        // Похідні (не зберігаються — WorldShape і так велика):
        private bool CliffLake => cliffCover > 0.3f;
        private float CliffNoiseScale => CliffLake ? clamp(0.5f * half, 10f, 60f) : clamp(half, 20f, 120f);   // довжина ділянок уздовж берега
        private float CliffSoft => CliffLake ? 0.15f : 0.25f;                                                     // ширина переходу маски
        private float CliffGapWidth => max(3f, 0.08f * half);                                                     // напівширина коридору
        private float CliffGapRamp => max(6f, 3f * cliffHeight);                                                  // перехід коридор → скеля
        // Відстань до води: груба сітка CliffNearDim² вузлів по арені, по 4 біти на вузол (у пів-клітинках, до 7.5 клітинок);
        // для моря «з одного боку» — ще й точна аналітична відстань до лінії берега. Структура WorldShape передається
        // за значенням (джоби, Mono), тож тут лише 128 байт: більший масив дає InvalidProgramException.
        // Скеля стоїть лише над водою; вглиб суходолу підйом сходить нанівець полого (є доступ на бровку),
        // а уступ за висотою (cliffBeach) — лише біля самої води: низина далеко від берега піднімається цілком, без «ями» зі стінками.
        public const int CliffNearDim = 15;
        public FixedList128Bytes<byte> cliffNear;
        public float cliffNearCell;     // 0 — сітки немає

        // --- Річка в каньйоні: рівень води йде вгору за дном (море лишається рівним) ---
        public float riverActive;       // 0/1
        public float riverU0;           // u першого зразка (одиниці каньйону)
        public float riverDu;           // крок між зразками (одиниці каньйону)
        public float riverHalfWidth;    // м — до якої відстані від осі русла діє рівень річки (русло + береги)
        public float riverChannel;      // м — напівширина русла, яке гарантовано лежить нижче води
        public FixedList512Bytes<float> riverLevels;   // абсолютна висота води вздовж русла (до 127 зразків)
        public FixedList512Bytes<float> riverBeds;     // висота дна русла по осі (завжди нижче рівня води)

        // --- Печера ---
        public float hallStrength;
        public float3 hallCenter;
        public float3 hallRadii;
        public float hallFloorY;
        public float hallRefRadius;
        public float caveSmooth;
        public float caveNoiseFreq;
        public float3 caveNoiseOffset;
        public float3 caveBoundCenter;
        public float caveBoundRadius;
        public float moundHeight;
        public float moundRadius;
        public float2 moundCenter;
        public FixedList512Bytes<Capsule> caveCapsules;   // ходи (захищені: не виходять на поверхню)
        public FixedList128Bytes<Capsule> caveOpenings;   // навмисні отвори: бічний вхід, шахта
        public FixedList512Bytes<Capsule> columns;
        public float caveMinRock;                         // мінімальна товщина породи над порожниною
        public float caveStream;                          // 1 — вода ззовні стікає струмком у печеру (не заповнює її)
        public float caveStreamWidth;                     // м
        public FixedList128Bytes<float3> caveStreamPath;  // від води ззовні вглиб: точки на осях отворів (до 10)

        // --- Острови ---
        public float2 islandNoiseOffset;
        public FixedList512Bytes<IslandData> islands;   // 44 байти × 11 островів

        // --- Оптимізація DensityJob (рахує ShapeBuilder) ---
        // Над землею (з запасом) печера не може змінити знак поля — там її можна не рахувати (див. DensityJob).
        public float caveMargin;       // запас на згладжування колон, м
        public float caveColumnsTop;   // верх колон + запас; float.MaxValue — пропуск вимкнено

        // =====================================================================
        //  Гори: вершини + відроги + гребені + ерозійні борозни
        // =====================================================================

        internal static float2 Hash2(int2 c, uint seed)
        {
            uint h = hash(new uint3((uint)c.x, (uint)c.y, seed));
            return new float2(h & 0xFFFFu, h >> 16) / 65535f;
        }

        internal float Massif(float2 p)
        {
            float m = Sdf.Fbm2(p / 140f + massifOffset, 2) * 0.6f + 0.5f;
            m = max(m, 0.85f * exp(-lengthsq(p) / (45f * 45f)));   // головний масив тяжіє до центру
            return smoothstep(0.25f, 0.9f, m);
        }

        /// <summary>Розраховує вершину для клітинки c (викликає ShapeBuilder один раз на клітинку).</summary>
        internal PeakData MakePeak(int2 c)
        {
            float2 jit = Hash2(c, peakSeed);
            float2 k = Hash2(c, peakSeed ^ 0x9E3779B9u);
            float2 pp = (new float2(c) + 0.2f + 0.6f * jit) * PeakCell;
            float mass = Massif(pp);
            return new PeakData
            {
                position = pp,
                height = mass * (0.55f + 0.45f * k.x),
                radius = min(PeakCell * (0.85f + 0.5f * k.y) * (0.7f + 0.5f * mass), PeakCell * 1.2f),
                spurSeed = k * 50f,
            };
        }

        /// <summary>Поле вершин: засіяні піки з увігнутими схилами та відрогами, з'єднані сідловинами.</summary>
        private float Peaks(float2 xz)
        {
            int2 g = new int2(floor(xz / PeakCell));
            float h = 0f;
            for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++)
            {
                int2 li = g + new int2(i, j) - peakMin;
                if (li.x < 0 || li.y < 0 || li.x >= peakDim || li.y >= peakDim) continue;
                PeakData pk = peaks[li.x + li.y * peakDim];

                float2 d = xz - pk.position;
                float r = length(d) + 1e-6f;
                float spur = noise.snoise(d / r * 1.6f + pk.spurSeed) * (1f - 0.3f * mesa);   // відроги: радіус залежить від кута
                float p = saturate(1f - r / (pk.radius * (1f + 0.28f * spur)));
                float shape = p * p * (1.6f - 0.6f * p);                  // увігнуті схили, гостра вершина
                float dome = p * p * (3f - 2f * p);
                dome *= sqrt(dome);                                        // волога: округлі, оплилі вершини
                // волога й вітер округлюють (при крайній посусі — менше: схили під плато лишаються увігнутими)
                shape = lerp(shape, dome, max(soften, abrasion * 0.9f * (1f - 0.7f * mesa)) * 0.9f);
                shape = lerp(shape, pow(p, 2.4f), sharpen * 0.8f * (1f - 0.7f * mesa));   // сухо/мороз: голки й гострі гребені
                h = Sdf.SMax(h, pk.height * shape, 0.06f);
            }
            return h;
        }

        private float MountainBase(float2 xz)
        {
            float r = Sdf.RidgedMultifractal(xz / 22f + ridgeOffset, 3);
            float ridgeEff = ridge * (1f + 1.4f * sharpen - 0.9f * max(soften, abrasion)) * (1f - 0.4f * mesa);   // схили лишаються скелястими
            return Peaks(xz) * (1f + 0.35f * ridgeEff * (r - 0.4f)) * (1f - 0.25f * soften - 0.1f * abrasion);   // волога й вітер зносять частину маси
        }

        /// <summary>Борозни вздовж схилу (стиль "eroded terrain noise"): смуги орієнтовані вниз по схилу.</summary>
        private float Erosion(float2 p, float2 dir)
        {
            float2 ip = floor(p);
            float2 fp = p - ip;
            float va = 0f, wt = 0f;
            for (int i = -2; i <= 1; i++)
            for (int j = -2; j <= 1; j++)
            {
                float2 h = Hash2(new int2(ip) - new int2(i, j), erosionSeed);
                float2 pp = fp + new float2(i, j) - h * 0.5f;
                float w = exp(-dot(pp, pp) * 2f);
                va += cos(dot(pp, dir) * (2f * PI)) * w;
                wt += w;
            }
            return va / wt;
        }

        /// <summary>Нормалізована форма гір [0;~1.25] (без амплітуди).</summary>
        private float MountainShape(float2 xz) => MountainShape(xz, out _);

        /// <summary>Форма гір + маска борозен (куди стікає вода чи лава), 0..1.</summary>
        private float MountainShape(float2 xz, out float channel)
        {
            float b = MountainBase(xz);
            const float e = 0.8f;
            float gx = (MountainBase(xz + new float2(e, 0f)) - MountainBase(xz - new float2(e, 0f))) / (2f * e);
            float gz = (MountainBase(xz + new float2(0f, e)) - MountainBase(xz - new float2(0f, e))) / (2f * e);
            float gl = sqrt(gx * gx + gz * gz) + 1e-6f;
            float2 dir = new float2(gz, -gx) / gl;   // уздовж горизонталі → смуги біжать униз по схилу

            float ero = 0f, a = 1f, f = 1f;
            for (int o = 0; o < 3; o++)
            {
                ero += Erosion(xz / (8f * (1f + 0.8f * soften)) * f + erosionOffset, dir) * a;   // волога — ширші, м'якші борозни
                a *= 0.5f;
                f *= 2f;
            }

            float slope = smoothstep(0.004f, 0.025f, gl);
            // Борозни: волога їх поглиблює, мороз теж, вітер — стирає.
            float h = b - 0.05f * saturate(1f + 0.6f * soften + 0.6f * sharpen - 0.4f * abrasion) * (ero * 0.5f + 0.5f) * slope * smoothstep(0.05f, 0.3f, b);
            channel = smoothstep(0.62f, 0.85f, ero / 1.75f * 0.5f + 0.5f) * slope * smoothstep(0.05f, 0.3f, b);
            return max(h, 0f);
        }

        // =====================================================================
        //  Каньйон: одне звивисте русло через центр + притоки з підвішеним дном
        // =====================================================================

        private float ClineRaw(float u) =>
            noise.snoise(new float2(u / 75f + canyonSeed * 3.7f, canyonSeed * 1.3f)) +
            0.35f * noise.snoise(new float2(u / 33.75f + canyonSeed * 5.1f, canyonSeed * 2.9f));

        /// <summary>Поперечне зміщення осі русла (м) у точці u; у центрі = 0.</summary>
        public float Cline(float u) => 16f * (ClineRaw(u) - clineBias);

        private static float WallProfile(float t, float terraceMask)
        {
            float talus = 0.28f * smoothstep(0f, 0.45f, t);              // осип біля підніжжя
            float cliff = smoothstep(0.28f, 1f, t);                       // стіна до бровки
            cliff = lerp(cliff, Sdf.Terrace(cliff, 3f, 0.28f), terraceMask);
            return max(talus, cliff);                                     // 0 — дно, 1 — плато
        }

        /// <param name="xz">координати в масштабі каньйону</param>
        /// <param name="q">координати в загальному масштабі рельєфу (для шуму плато)</param>
        private float CanyonHeight(float2 xz, float2 q) => CanyonHeight(xz, q, out _);

        /// <summary>Висота каньйону + маска русел (дно, яри, притоки), 0..1.</summary>
        private float CanyonHeight(float2 xz, float2 q, out float channel)
        {
            float D = canyonDepth;
            float2 perp = new float2(-canyonDir.y, canyonDir.x);
            float u = dot(xz, canyonDir);
            float v = dot(xz, perp);

            float cu = Cline(u);
            float cPlus = Cline(u + 0.5f), cMinus = Cline(u - 0.5f);
            float dc = cPlus - cMinus;
            float curvature = (cPlus - 2f * cu + cMinus) * 4f;
            float d = abs(v - cu) / sqrt(1f + dc * dc);

            float wv = 1f + 0.25f * noise.snoise(new float2(u / 70f + canyonSeed * 9.1f, canyonSeed * 0.7f));
            float floorW = (1.0f + 0.07f * D) * wv * (1f + 1.2f * canyonWiden) * (1f + 1.2f * glacialCarve);   // лід → U-форма
            float rimW = (D * 0.45f + 6f * (1f - smoothstep(4f, 14f, D)))
                         * (1f + 0.2f * noise.snoise(new float2(u / 55f + canyonSeed * 2.2f, canyonSeed * 4.4f)));
            float sideF = v - cu >= 0f ? 1f : -1f;
            int sideI = sideF > 0f ? 1 : 0;

            // Асиметрія: зовнішній берег закруту — крута стіна, внутрішній — пологий терасований схил.
            float outer = clamp(-sideF * curvature * 18f, -1f, 1f);
            rimW *= 1f - 0.35f * outer;
            rimW *= 1f + 0.6f * soften - 0.35f * arid;      // волога — пологіші стіни, сухо — стрімкіші
            float t = saturate((d - floorW) / rimW);

            float tm = smoothstep(0f, 0.5f, noise.snoise(new float2(u / 40f + canyonSeed * 7.7f, sideF * 3.3f + canyonSeed)))
                       * smoothstep(6f, 14f, D);
            tm = saturate(tm + 0.5f * saturate(-outer)) * (1f - saturate(outer));
            tm = saturate(tm * (1f + arid) + 0.4f * arid) * (1f - 0.8f * soften);   // тераси — ознака сухого клімату (і пустелі)

            float cut = 1f - WallProfile(t, tm);
            float floorMask = smoothstep(0.88f, 0.99f, cut);
            float ravines = 0f;

            // ---- Бічні яри: звужені капсули від підніжжя стіни вглиб плато, з округлим верхів'ям ----
            const float spacing = 7f;
            int n = (int)floor(u / spacing);
            uint gseed = (uint)(canyonSeed * 1000f);
            for (int k = -1; k <= 1; k++)
            {
                int cell = n + k;
                float2 h1 = Hash2(new int2(cell, sideI), gseed);
                float2 h2 = Hash2(new int2(cell, sideI + 2), gseed ^ 0x68E31DA4u);
                if (h2.y < 0.25f - 0.15f * soften + 0.2f * arid) continue;   // волога — більше ярів

                float u0 = (cell + 0.5f + 0.6f * (h1.x - 0.5f)) * spacing;
                float len = rimW * (0.7f + 0.7f * h1.y);
                float skew = (h2.x - 0.5f) * 1.2f * len;           // яр входить під кутом
                float2 ga = new float2(u0, floorW * 0.8f);
                float2 gb = new float2(u0 + skew, floorW + len);
                float2 ab = gb - ga, ap = new float2(u, d) - ga;
                float hh = saturate(dot(ap, ab) / max(dot(ab, ab), 1e-6f));
                float gd = length(ap - ab * hh);
                float w = rimW * (0.5f - 0.22f * hh) * (0.8f + 0.4f * h1.x) * (1f + 0.5f * soften);
                float across = 1f - smoothstep(0.25f, 1f, gd / w);
                float depth = 1f - 0.85f * pow(hh, 1.4f);         // дно яру піднімається до верхів'я
                cut = max(cut, across * depth);
                ravines = max(ravines, across * smoothstep(0.2f, 0.6f, depth));
            }

            // ---- Довгі притоки з підвішеним дном ----
            for (int k = 0; k < tributaryCount; k++)
            {
                float best = 1e9f, along = 0f;
                for (int s = 0; s < tributaries.Length; s++)
                {
                    TributarySegment seg = tributaries[s];
                    if (seg.tributary != k) continue;
                    float2 ab = seg.b - seg.a, ap = new float2(u, v) - seg.a;
                    float h = saturate(dot(ap, ab) / max(dot(ab, ab), 1e-6f));
                    float dd = length(ap - ab * h);
                    if (dd < best) { best = dd; along = seg.along0 + h * seg.alongLen; }
                }
                if (best > 1e8f) continue;

                float dk = D * (0.7f - 0.5f * along);
                float wk = 1f - 0.55f * along;
                float fl = floorW * 0.5f * wk;
                float rm = dk * 0.6f * wk + 1f;
                float tk = saturate((best - fl) / max(rm, 1e-3f));
                float cutk = (1f - WallProfile(tk, tm * 0.5f)) * (dk / max(D, 1e-3f));
                cutk *= 1f - smoothstep(0.85f, 1f, along);
                cut = max(cut, cutk);
                ravines = max(ravines, smoothstep(0.3f, 0.8f, cutk / max(dk / max(D, 1e-3f), 1e-3f)) * (1f - smoothstep(0.85f, 1f, along)));
            }

            float plateau = Sdf.Fbm2(q / 30f + plateauOffset, 3) + 0.6f * Sdf.Fbm2(q / 90f - plateauOffset, 2);
            channel = max(floorMask, ravines);
            // Каньйон має похил униз за течією: у верхів'ї мілкіший, біля гирла (з боку моря) глибший.
            float downstream = saturate(0.5f + 0.5f * canyonFlow * u / max(canyonHalfLocal * 1.2f, 1e-3f));
            float depthMul = 0.75f + 0.35f * downstream;
            return -D * cut * depthMul + plateau * (1f - 0.8f * cut);
        }

        // =====================================================================
        //  Висота землі
        // =====================================================================

        /// <summary>"Сира" висота рельєфу (без печер, островів і загального зміщення). Кешується в 2D.</summary>
        public float HeightNoise(float2 xz) => HeightNoise(xz, out _);

        /// <summary>"Сира" висота + маска русел (гірські борозни, дно й яри каньйону) для лави й води.</summary>
        public float HeightNoise(float2 xz, out float channel)
        {
            // Рельєф будується в "еталонних" метрах (арена 40 м) і масштабується з розміром арени.
            float2 q = xz / featureScale;
            float h = hillsAmp * Sdf.Fbm2(q / 28f + hillsOffset, 3);
            channel = 0f;
            if (mountainAmp > 0.01f)
            {
                float ms = MountainShape(q, out float mc);
                // Широкі пласкі долини між горами: заплави (волога) і U-долини (льодовики).
                float vf = 0.12f * soften + 0.2f * glacialCarve;
                if (vf > 0f) ms = max(ms - vf, 0f) / (1f - vf);
                h += mountainAmp * ms;
                channel = mc * smoothstep(0.5f, 4f, mountainAmp);

                // Крайня посуха: усі вершини зрізані одним твердим пластом на спільній висоті —
                // плоскі столові гори (меси), а не окремі "пеньки" на кожній вершині.
                if (mesaCap < 1e8f)
                {
                    h = Sdf.SMin(h, mesaCap, mesaSmooth);
                    if (mesaCliff > 0.001f)
                    {
                        // Пустеля: під кришкою — стрімкий уступ, нижче — осипи (останці).
                        float lo = mesaCap - mesaCliffH;
                        if (h > lo)
                        {
                            float cliff = lo + mesaCliffH * smoothstep(lo, lo + 0.2f * mesaCliffH, h);
                            h = lerp(h, cliff, 0.85f * mesaCliff);
                        }
                    }
                }
            }
            // Каньйон має власний горизонтальний масштаб і зсув (композиція), глибина — спільна.
            if (canyonWeight > 0.001f)
            {
                float ch = CanyonHeight((xz - canyonOffset) / canyonScaleXY, q, out float cc);
                h = lerp(h, ch, canyonWeight);
                channel = lerp(channel, cc, canyonWeight);
            }
            return h * heightScale;
        }

        /// <summary>Висота землі до кліматичних змін (рельєф + пагорб над печерою).</summary>
        public float PreClimateGround(float2 xz, float hNoise)
        {
            float h = offset + hNoise;
            if (moundHeight > 0f) h += moundHeight * exp(-lengthsq(xz - moundCenter) / (moundRadius * moundRadius));
            return h;
        }

        /// <summary>Висота землі без островів: рельєф + клімат + лід. Кешується в 2D.</summary>
        public float BaseGroundHeight(float2 xz, float hNoise, float channel)
        {
            float pre = PreClimateGround(xz, hNoise);
            ClimateSample c = Climate(xz, pre, channel);
            return max(c.ground, c.iceLevel);
        }

        /// <summary>Те саме, з повним перерахунком русел (повільно — для поодиноких запитів).</summary>
        public float BaseGroundHeight(float2 xz)
        {
            float h = HeightNoise(xz, out float ch);
            return BaseGroundHeight(xz, h, ch);
        }

        /// <summary>Висота поверхні землі з усіма модифікаціями (рахує все сама — для поодиноких запитів).</summary>
        public float GroundHeight(float2 xz) => GroundFromBase(xz, BaseGroundHeight(xz));

        /// <summary>Додає до базової висоти острівні плато/кратери та занурення землі.</summary>
        public float GroundFromBase(float2 xz, float baseGround)
        {
            float h = baseGround;
            float crater = 0f;
            for (int i = 0; i < islands.Length; i++)
            {
                IslandData isl = islands[i];
                float2 d = xz - isl.center;
                float r = length(d);
                if (r > isl.radius * 1.6f) continue;

                float rw = IslandRadius(isl, d, r);
                float m = 1f - smoothstep(0.85f, 1.05f, r / rw);
                h += isl.baseLift * (1f - isl.detach) * m;

                // Улоговина на місці відриву: широка полога чаша (ширша за острів), без різкого краю.
                float rb = saturate(r / (rw * 1.4f));
                float bowl = (1f - rb * rb) * (1f - rb * rb);
                crater = max(crater, min(isl.thickness * 0.3f, isl.radius * 0.35f) * isl.detach * bowl);
            }
            if (crater > 0f)
            {
                float floorY = h - crater;
                // Суша не провалюється під воду: інакше під островом з'являлося б випадкове озерце.
                if (hasWater > 0.5f && h > waterLevel + 0.2f) floorY = max(floorY, waterLevel + 0.2f);
                h = floorY;
            }
            if (riverActive > 0.5f) h = RiverShape(xz, h);
            return h - sink;
        }

        // =====================================================================
        //  Клімат: лід, дюни, морозні полігони, вулкан, лава, берег
        // =====================================================================

        /// <summary>Відстань до межі комірки Вороного (F2 − F1), у частках комірки.</summary>
        private static float VoronoiEdge(float2 p, uint seed)
        {
            float2 ip = floor(p);
            float2 fp = p - ip;
            float f1 = 8f, f2 = 8f;
            for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++)
            {
                float2 o = new float2(i, j);
                float2 r = o + Hash2(new int2(ip) + new int2(i, j), seed) - fp;
                float d = dot(r, r);
                if (d < f1) { f2 = f1; f1 = d; }
                else if (d < f2) f2 = d;
            }
            return sqrt(f2) - sqrt(f1);
        }

        /// <summary>
        /// Дюнне поле, висота в метрах. Кожна дюна — пологий навітряний схил (~11°) і крутий схил осипання (~32°)
        /// з гострою бровкою; довжина хвилі пропорційна висоті, тож при збільшенні дюна росте цілком, а кути
        /// лишаються граничними. supply: мало піску — окремі бархани з ріжками, багато — суцільні звивисті гряди.
        /// localScale (0..1) зменшує дюни на місці (маска рельєфу), не змінюючи кутів.
        /// </summary>
        private float CrestOffset(float v, float ph, float lambda) =>
            0.35f * lambda * noise.snoise(new float2(v / (lambda * 1.7f) + climateOffset.x, ph * 3.1f + climateOffset.y))
            + 0.25f * lambda * cos(v / (lambda * 0.9f) + ph);

        private float DuneField(float2 xz, float height, float supply, float localScale)
        {
            if (height <= 0.01f || localScale <= 0.001f) return 0f;
            const float TanStoss = 0.194f;   // tan 11°
            // tan 29°: разом із вигинами гребеня й зміною його висоти реальний найкрутіший схил ≈ 32–33°
            // (кут природного укосу піску) — перевірено на прототипі.
            const float TanLee = 0.554f;
            float lambda = max(height * (1f / TanStoss + 1f / TanLee) * 1.15f, 1.5f);

            float2 perp = new float2(-windDir.y, windDir.x);
            float u = dot(xz, windDir), v = dot(xz, perp);
            float ph0 = floor(u / lambda);
            float best = 0f;
            for (int k = -1; k <= 1; k++)
            {
                float ph = ph0 + k;
                // гребінь поперек вітру: звивистий, з вигинами-ріжками
                float crestU = (ph + 0.5f) * lambda + CrestOffset(v, ph, lambda);
                // відстань міряємо перпендикулярно до гребеня (а не вздовж вітру) — інакше на косих ділянках
                // гребеня схили стають крутішими за граничний кут
                float e = 0.05f * lambda;
                float slope = (CrestOffset(v + e, ph, lambda) - CrestOffset(v - e, ph, lambda)) / (2f * e);
                // висота вздовж гребеня; при малому запасі піску гряда рветься на окремі бархани
                float hv = 0.5f + 0.5f * noise.snoise(new float2(v / (lambda * 1.3f) + ph * 7.7f, ph * 1.9f - climateOffset.x));
                float crestH = height * localScale * pow(saturate((hv - (1f - supply)) / max(supply, 0.001f)), 0.6f);
                if (crestH <= 0.001f) continue;
                float du = (u - crestU) * rsqrt(1f + slope * slope);
                // два прямі схили з м'яко заокругленою бровкою
                float fall = Sdf.SMax(-du * TanStoss, du * TanLee, 0.15f * crestH);
                best = Sdf.SMax(best, crestH - fall, 0.08f * height);
            }
            return max(best, 0f);
        }

        /// <summary>Найближча точка Вороного: відстань (у частках комірки) і випадкові числа комірки.</summary>
        private static float VoronoiNearest(float2 p, uint seed, out float2 cellRand)
        {
            float2 ip = floor(p);
            float2 fp = p - ip;
            float best = 8f;
            cellRand = new float2(0f, 0f);
            for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++)
            {
                int2 cell = new int2(ip) + new int2(i, j);
                float2 r = new float2(i, j) + Hash2(cell, seed) - fp;
                float d = dot(r, r);
                if (d < best) { best = d; cellRand = Hash2(cell, seed ^ 0xA511E9B3u); }
            }
            return sqrt(best);
        }

        /// <summary>Плямиста маска 0..1 для піщаних кіс і пляжиків на берегах озер і річок.</summary>
        /// <summary>Пляжні ділянки: ширші й частіші за ShorePatches (≈ 55–60 % берега).</summary>
        private float BeachPatches(float2 xz)
        {
            float n = noise.snoise(xz / (9f * featureScale) + climateOffset * 2.3f)
                      + 0.35f * noise.snoise(xz / (3.5f * featureScale) - climateOffset * 0.7f);
            return smoothstep(-0.35f, 0.1f, n);
        }

        private float ShorePatches(float2 xz)
        {
            float n = noise.snoise(xz / (6f * featureScale) + climateOffset * 1.7f)
                      + 0.4f * noise.snoise(xz / (2.5f * featureScale) - climateOffset);
            return smoothstep(0.25f, 0.6f, n);
        }

        /// <summary>Відстань (м) від точки до осі долини/каньйону (та сама вісь, що й у каньйону й річки).</summary>
        public float CanyonAxisDistance(float2 xz)
        {
            float2 cq = (xz - canyonOffset) / canyonScaleXY;
            float2 perp = new float2(-canyonDir.y, canyonDir.x);
            float u = dot(cq, canyonDir), v = dot(cq, perp);
            return abs(v - Cline(u)) * canyonScaleXY;
        }

        /// <summary>
        /// Де берег скелястий (0..1): ділянки за шумом уздовж берега (або суцільно), мінус коридор-спуск,
        /// що гарантовано перетинає берег (там скелі плавно сходять нанівець — природний спуск до води).
        /// </summary>
        public float CliffMask(float2 xz)
        {
            if (cliffHeight <= 0.01f) return 0f;
            float m = 1f;
            if (cliffCover > -1.5f)
            {
                float nz = noise.snoise(xz / CliffNoiseScale + climateOffset * 1.7f + 11.3f);
                m = smoothstep(cliffCover - CliffSoft, cliffCover + CliffSoft, nz);
            }
            float2 perp = new float2(-cliffGapDir.y, cliffGapDir.x);
            float dg = abs(dot(xz, perp) - cliffGapOffset);
            return m * smoothstep(CliffGapWidth, CliffGapWidth + CliffGapRamp, dg) * CliffNear(xz);
        }

        private float CliffNode(int k)
        {
            byte b = cliffNear[k >> 1];
            return (k & 1) == 0 ? (b & 15) : (b >> 4);
        }

        /// <summary>Відстань до води, м: груба сітка (білінійно) і, для моря з одного боку, відстань до лінії берега.</summary>
        public float CliffWaterDistance(float2 xz)
        {
            const int dim = CliffNearDim;
            if (cliffNearCell <= 0f || cliffNear.Length < (dim * dim + 1) / 2) return 0f;
            float2 g = clamp((xz + half) / cliffNearCell, 0f, dim - 1.001f);
            int2 i0 = (int2)floor(g);
            float2 f = g - i0;
            int k = i0.x + i0.y * dim;
            float d = lerp(lerp(CliffNode(k), CliffNode(k + 1), f.x), lerp(CliffNode(k + dim), CliffNode(k + dim + 1), f.x), f.y)
                      * (0.5f * cliffNearCell);
            if (coastRamp > 0.001f)
            {
                // Той самий берег, що в Climate: sN = coastShore (із затоками й мисами).
                float2 perp = new float2(-seaDir.y, seaDir.x);
                float sN = dot(xz, seaDir) / half + 0.18f * noise.snoise(new float2(dot(xz, perp) / (0.5f * half), 5.3f) + climateOffset);
                d = min(d, max(0f, coastShore - sN) * half);
            }
            return d;
        }

        private float CliffD0 => max(0.8f * cliffHeight, 1.5f * cliffNearCell * 0.5f);
        private float CliffR => CliffD0 + 3f * cliffHeight;

        /// <summary>Близькість води 0..1: 1 — біля води (до ~0.8·висоти скелі), 0 — далі ще ~3 висот.</summary>
        public float CliffNear(float2 xz)
        {
            if (cliffNearCell <= 0f) return 1f;
            return 1f - smoothstep(CliffD0, CliffR, CliffWaterDistance(xz));
        }

        /// <summary>Чи це сам край води (1) — лише тут підйом іде уступом за висотою; далі від берега (0) — без уступу.</summary>
        public float CliffEdge(float2 xz)
        {
            if (cliffNearCell <= 0f) return 1f;
            float r1 = cliffBeach > 0.2f ? max(14f, 0.75f * cliffNearCell) : max(4f, 0.75f * cliffNearCell);
            return 1f - smoothstep(0.5f * r1, r1, CliffWaterDistance(xz));
        }

        /// <summary>Кліматичний шар у стовпчику xz над землею з висотою pre; channel — маска русел (0..1).</summary>
        public ClimateSample Climate(float2 xz, float pre, float channel)
        {
            ClimateSample c;
            c.ground = pre;
            c.iceLevel = -1e6f;
            c.sand = 0f;
            c.lava = 0f;

            float range = max(terrainMax - terrainMin, 0.5f);
            float low = saturate((pre - terrainMin) / range);   // 0 — найнижче місце сцени, 1 — найвище

            // ---- Море заходить з одного боку (Sea level +0.6…+0.8): той бік вирівнюється й сповзає під воду ----
            if (coastRamp > 0.001f)
            {
                float2 perp = new float2(-seaDir.y, seaDir.x);
                float sN = dot(xz, seaDir) / half
                           + 0.18f * noise.snoise(new float2(dot(xz, perp) / (0.5f * half), 5.3f) + climateOffset);   // затоки й миси
                float target = sN < coastShore
                    ? waterLevel + 0.07f * (coastShore - sN) * half      // пологе узбережжя, що піднімається до гір
                    : waterLevel - 0.09f * (sN - coastShore) * half;     // шельф, що поглиблюється до краю
                // Лише вузька смуга біля берега й сам шельф — гори в центрі не чіпаємо.
                float w = coastRamp * smoothstep(coastShore - 0.35f, coastShore, sN);
                // Вище цілі — зрізаємо (чверть рельєфу лишається); долини нижче цілі зберігаємо:
                // так утворюються затоплені гирла (ріаси) і каньйон продовжується під водою.
                float lowered = c.ground > target ? target + 0.25f * (c.ground - target) : c.ground;
                c.ground = lerp(c.ground, lowered, w);
                // Протилежний бік піднімається: від берега — схил, далі — піднята рівнина (гори стоять на ній).
                c.ground += coastRamp * coastLift * smoothstep(coastShore - 0.05f, coastShore - 0.7f, sN);
            }

            // ---- Волога: річка по осі долини/каньйону + плоскі заплави ----
            if (fluvial > 0.01f)
            {
                float dRiver = CanyonAxisDistance(xz);
                float w = (0.8f + 1.4f * fluvial) * featureScale;
                // Річка тече лише низинами — на гори не "видирається".
                float river = (1f - smoothstep(0.4f, 1f, dRiver / w)) * fluvial * (1f - smoothstep(0.15f, 0.35f, low));
                float plain = fluvial * (1f - smoothstep(0.04f, 0.22f, low));
                c.ground = lerp(c.ground, terrainMin + 0.05f * range + 0.2f * heightScale * noise.snoise(xz / (9f * featureScale) + climateOffset), plain * 0.6f);
                c.ground -= 0.9f * heightScale * river * (1f + inland);   // високо над морем річки врізаються глибше
                channel = max(channel, river);

                // Піщані коси на берегах річки (тепло — частіше; помірний клімат — теж, лише не в холоді).
                if (shoreSand > 0.01f || beachSand > 0.01f)
                {
                    float bank = smoothstep(0.15f, 0.5f, river) * (1f - smoothstep(0.6f, 0.9f, river));
                    c.sand = max(c.sand, max(shoreSand, 0.8f * beachSand) * bank * BeachPatches(xz));
                }
            }

            // ---- Тропіки + волога: карст РОЗЧИНЯЄ масиви (гори, плато) на вежі й воронки ----
            // Висота вежі = висота масиву в цьому місці, тож на рівнині карсту майже немає.
            if (karst > 0.01f)
            {
                float rel = c.ground - terrainMin;
                float w = karst * smoothstep(2f * heightScale, 6f * heightScale, rel);
                // Біля каньйону вежі — лише смугою вздовж бровки (кам'яний ліс на краю урвища);
                // далі на плато — тільки рідкі воронки. На горах — по всьому масиву.
                float towerZone = 1f;
                if (canyonWeight > 0.01f && canyonRimDist > 0f)
                {
                    float dr = CanyonAxisDistance(xz) / canyonRimDist;
                    float band = smoothstep(0.8f, 1.0f, dr) * (1f - smoothstep(1.5f, 2.1f, dr));
                    towerZone = lerp(1f, band, canyonWeight);
                }
                if (w > 0f)
                {
                    float dist = VoronoiNearest(xz / (9f * featureScale) + climateOffset * 0.37f, climateSeed ^ 0x51u, out float2 kr);
                    float floorH = terrainMin + rel * 0.15f;                     // розчинена долина між вежами
                    float karstH;
                    if (kr.x < 0.65f * towerZone)
                    {
                        float s = saturate(1f - dist / (0.24f + 0.12f * kr.y));
                        float topH = terrainMin + rel * 1.05f + 0.4f * heightScale;
                        karstH = lerp(floorH, topH, 1f - pow(1f - s, 6f));      // стрімкі стіни, округлий верх
                    }
                    else if (kr.x < 0.85f && kr.x >= 0.65f)
                    {
                        float s = saturate(1f - dist / (0.2f + 0.1f * kr.y));
                        karstH = c.ground - (1.5f + 2f * kr.y) * heightScale * smoothstep(0f, 0.35f, s);   // воронка в масиві
                    }
                    else karstH = lerp(c.ground, floorH, towerZone);   // поза смугою веж плато лишається цілим
                    c.ground = lerp(c.ground, karstH, w);
                }
            }

            // ---- Пустеля: дюни заповнюють низини ----
            if (aeolian > 0.01f)
            {
                // Підніжжя гір засипає піском: рівна піщана рівнина, з якої стрімко виростають скелі (інзельберги).
                float ped = aeolian * (1f - smoothstep(0.15f, 0.35f, low));
                c.ground = lerp(c.ground, terrainMin + 0.08f * range, ped);

                // Дюни — головний рельєф пустелі: на будь-якій пологій поверхні (рівнина, плато, дно каньйону),
                // але не на верхах гір і не на стінах каньйону.
                // На майже пласкому рельєфі "низ/верх" — лише дрібні горбики: там дюни скрізь.
                float duneMask = lerp(1f, 1f - smoothstep(0.35f, 0.7f, low), smoothstep(2f * heightScale, 8f * heightScale, range));
                if (canyonWeight > 0.01f && canyonRimDist > 0f)
                {
                    float dr = CanyonAxisDistance(xz);
                    float wall = smoothstep(canyonFloorDist * 0.85f, canyonFloorDist * 1.3f, dr)
                                 * (1f - smoothstep(canyonRimDist * 0.85f, canyonRimDist * 1.05f, dr));
                    duneMask = lerp(duneMask, 1f - wall, canyonWeight);
                }
                if (duneMask > 0.001f)
                {
                    c.ground += DuneField(xz, duneAmp, duneSupply, duneMask);
                    c.sand = aeolian * smoothstep(0f, 0.3f, duneMask);
                }
            }

            // ---- Тундра: морозні полігони на рівних низьких ділянках ----
            if (frost > 0.01f)
            {
                float e = VoronoiEdge(xz / (3.2f * featureScale) + climateOffset, climateSeed);
                float groove = 1f - smoothstep(0.03f, 0.12f, e);
                c.ground -= 0.18f * heightScale * frost * groove * (1f - smoothstep(0.3f, 0.7f, low));
            }

            // ---- Лава: тріщини → потоки по руслах → озера в найнижчих місцях ----
            if (volcanic > 0.01f)
            {
                // Застиглі лавові поля: низини залиті базальтом (пласкі, з легкими горбами).
                float basalt = 0.7f * volcanic * (1f - smoothstep(0.3f, 0.55f, low));
                c.ground = lerp(c.ground, terrainMin + 0.12f * range + 0.15f * heightScale * noise.snoise(xz / (5f * featureScale) - climateOffset), basalt);

                // Де тріщини: на горах — вище по схилах; у каньйоні — у стінах і на дні; трохи — скрізь.
                float pref = lerp(smoothstep(0.3f, 0.8f, low), 1f - smoothstep(0.55f, 0.9f, low), canyonWeight);
                pref = 0.25f + 0.75f * pref;

                float e = VoronoiEdge(xz / (5f * featureScale) - climateOffset, climateSeed ^ 0x27D4EB2Fu);
                float crack = (1f - smoothstep(0.015f, 0.06f, e)) * pref * smoothstep(0f, 0.5f, volcanic);
                c.ground -= 0.3f * heightScale * crack;
                c.lava = max(c.lava, crack * smoothstep(0.15f, 0.6f, volcanic));   // спершу тріщини, потім жар

                // Лава стікає з тріщин по руслах (борозни гір, яри й дно каньйону, річка).
                float flow = channel * smoothstep(0.35f, 0.85f, volcanic) * lerp(1f, pref, 0.5f);
                c.lava = max(c.lava, flow);

                // Збирається в найнижчих місцях — пласкі лавові озера.
                float lake = pow(smoothstep(0.5f, 1f, volcanic), 1.2f) * (1f - smoothstep(0.03f, 0.1f, low));
                c.ground = lerp(c.ground, terrainMin + 0.04f * range, lake);
                c.lava = max(c.lava, lake);

                // Кратер — лише якщо є справжня гора.
                if (craterStrength > 0.01f)
                {
                    float r = length(xz - volcCenter);
                    if (r < craterRadius * 1.6f)
                    {
                        float depth = craterDepth * craterStrength;
                        float rr = r / craterRadius;
                        float bowl = craterRim - depth + depth * rr * rr;
                        c.ground = Sdf.SMin(c.ground, bowl, craterRadius * 0.35f);
                        c.lava = max(c.lava, craterStrength * (1f - smoothstep(0.45f, 0.85f, rr)));
                    }
                }
            }

            // ---- Берег: абразійна тераса (пляж) на рівні води, вище — кліфи ----
            if (hasWater > 0.01f)
            {
                float preBand = c.ground;
                float dh = c.ground - waterLevel;
                float band = 1f - smoothstep(0f, coastBand, abs(dh - coastBand * 0.15f));
                c.ground = lerp(c.ground, waterLevel + 0.12f * coastBand + 0.2f * dh, band * 0.8f * hasWater);

                if (sea > 0.01f)
                {
                    // Дельта / прибережна низовина: річка біля моря розкладає наноси — пласка рівнина ледь над водою.
                    if (fluvial > 0.01f)
                    {
                        float above0 = c.ground - waterLevel;
                        float delta = fluvial * sea * 0.6f * smoothstep(-0.3f * coastBand, 0f, above0) * (1f - smoothstep(coastBand, 3f * coastBand, above0));
                        c.ground = lerp(c.ground, waterLevel + 0.25f * coastBand, delta);
                    }
                    // Морське дно: наноси заповнюють найглибші западини — рівне дно, у теплі — піщане.
                    float depth = waterLevel - c.ground;
                    if (depth > coastBand)
                    {
                        float sedLevel = terrainMin + 0.12f * (waterLevel - terrainMin)
                                         + 0.2f * heightScale * noise.snoise(xz / (7f * featureScale) + climateOffset * 0.5f);
                        float w = sea * smoothstep(coastBand, 3f * coastBand, depth);
                        float filled = max(c.ground, sedLevel);
                        c.sand = max(c.sand, w * smoothstep(0.05f, 0.4f, filled - c.ground) * (1f - smoothstep(0.4f, 0.7f, coldness)) * 0.8f);
                        c.ground = lerp(c.ground, filled, w);
                    }
                }

                // Скелястий берег: суходіл одразу над водою (або за смугою пляжу) піднімається уступом cliffHeight.
                // Перетворення висоти монотонне: підйом повний біля води й сходить нанівець на висоті ~4·cliffHeight,
                // тож над скелею — пласка бровка, а вершини гір не ростуть.
                float cliffM = 0f;
                if (cliffHeight > 0.01f)
                {
                    cliffM = CliffMask(xz) * hasWater;
                    if (cliffM > 0.001f)
                    {
                        float dh0 = preBand - waterLevel;
                        // Біля води — уступ на висоті cliffBeach; далі від неї — підйом без уступу (але ніколи не під водою).
                        float step = lerp(smoothstep(0f, 0.1f, dh0), smoothstep(cliffBeach, cliffBeach + 0.18f, dh0), CliffEdge(xz));
                        float rise = cliffHeight * cliffM * step * (1f - smoothstep(cliffHeight, cliffHeight * 4f, dh0));
                        c.ground += rise;
                    }
                }

                // Берегові дюни: пісок, видутий з пляжу, — смуга одразу над терасою (не в холоді й не біля лави).
                if (coastalDunes > 0.01f)
                {
                    float above = c.ground - waterLevel;
                    // Пісок тримається нижче: вузька смуга дюн одразу за пляжем, вище — вже трава/скелі.
                    float strip = smoothstep(coastBand * 0.1f, coastBand * 0.4f, above) * (1f - smoothstep(coastBand * 0.7f, coastBand * 1.4f, above));
                    float amount = coastalDunes * strip * hasWater * (1f - cliffM);   // на скелях дюн немає
                    c.ground += DuneField(xz, 0.7f * heightScale, 0.6f, amount);
                    c.sand = max(c.sand, amount);
                    // сам пляж — піщаний, трохи заходить під воду
                    c.sand = max(c.sand, coastalDunes * hasWater * (1f - smoothstep(coastBand * 0.25f, coastBand * 0.6f, abs(above + coastBand * 0.2f))));
                }
                // Озера: пісок лише де-не-де біля самої води.
                if (shoreSand > 0.01f)
                {
                    float above = c.ground - waterLevel;
                    float edge = 1f - smoothstep(coastBand * 0.15f, coastBand * 0.5f, abs(above + coastBand * 0.1f));
                    c.sand = max(c.sand, shoreSand * hasWater * edge * ShorePatches(xz));
                }
                // Пляжі на будь-якій воді (море, озера) у всіх кліматах, крім холоду: широкі ділянки вздовж берега;
                // під скелями з пісковику — суцільна смуга піску.
                if (beachSand > 0.01f)
                {
                    float above = c.ground - waterLevel;
                    float edge = 1f - smoothstep(coastBand * 0.2f, coastBand * 0.75f, abs(above + coastBand * 0.05f));
                    float patch = max(BeachPatches(xz), coastSandstone * cliffM);
                    c.sand = max(c.sand, beachSand * hasWater * edge * patch);
                }
            }

            // ---- Лід: заповнює западини до рівного рівня; на краю шкали — суцільний щит ----
            if (iceFill > 0.005f)
            {
                float level = terrainMin + range * iceFill
                              // льодовик ледь нахилений: "стікає" в один бік і обривається язиком біля стінки зрізу
                              + 0.035f * dot(xz, windDir) * smoothstep(0f, 0.4f, iceFill) * (1f - smoothstep(0.6f, 0.85f, iceFill))
                              + iceDome * saturate(1f - lengthsq(xz) / (1.6f * half * half))
                              + 0.15f * heightScale * noise.snoise(xz / (12f * featureScale) + climateOffset);
                c.iceLevel = level;
            }
            if (seaIce > 0.5f && hasWater > 0.5f) c.iceLevel = max(c.iceLevel, waterLevel + 0.05f);   // замерзла вода
            // Лава не тече під водою: там вона застигла (чорний пісок і базальт — кольором у шейдері).
            if (hasWater > 0.01f && c.lava > 0f) c.lava *= 1f - hasWater * (1f - smoothstep(-0.1f, 0.15f, c.ground - waterLevel));

            return c;
        }

        /// <summary>
        /// Маски поверхні для шейдера в точці p: x — лід, y — пісок, z — лава.
        /// Враховує землю, острови (крижані шапки, бурульки, лавові краплі) і печери (крига, лава й пісок на дні).
        /// </summary>
        public float4 SurfaceMasks(float3 p, float hNoise, float channel, float normalY) =>
            SurfaceMasks(p, hNoise, channel, normalY, IslandDistances(p, hNoise));

        /// <summary>
        /// Те саме, але з уже порахованими відстанями до островів (<see cref="IslandDistances"/> у тій самій точці
        /// з тим самим hNoise) — щоб не рахувати їх удруге для <see cref="IslandMask(float3, float, FixedList64Bytes{float})"/>.
        /// </summary>
        public float4 SurfaceMasks(float3 p, float hNoise, float channel, float normalY, FixedList64Bytes<float> islandDists)
        {
            float pre = PreClimateGround(p.xz, hNoise);
            ClimateSample c = Climate(p.xz, pre, channel);
            float top = max(c.ground, c.iceLevel);
            // Справжня поверхня землі: з улоговинами під островами й зануренням (GroundFromBase).
            float shift = GroundFromBase(p.xz, top) - top;
            top += shift;
            float nearTop = saturate(1f - (top - p.y) / 0.5f);
            // Маски землі (пляж, пісок, лава, лід) — лише біля самої землі: на острові над нею їх немає.
            float onGround = 1f - smoothstep(0.6f, 1.6f, p.y - top);

            float ice = saturate((c.iceLevel - c.ground) / 0.2f) * saturate((p.y - c.ground - shift + 0.15f) / 0.15f);
            float onIce = ice > 0.5f ? 1f : 0f;
            float4 m = new float4(ice, c.sand * nearTop * (1f - onIce), c.lava * nearTop * (1f - onIce), 0f) * onGround;

            m = max(m, IslandSurfaceMasks(p, hNoise, normalY, islandDists));
            m = max(m, CaveSurfaceMasks(p, top, normalY));
            return m;
        }

        /// <summary>
        /// Відстані від p до кожного острова (індекс = індекс острова). Для островів, що не відірвались
        /// (detach ≤ 1e-3), значення 0 і не використовується — споживачі перевіряють detach самі.
        /// </summary>
        public FixedList64Bytes<float> IslandDistances(float3 p, float hNoise)
        {
            var dists = new FixedList64Bytes<float>();   // до 15 значень; островів максимум 11
            for (int i = 0; i < islands.Length; i++)
            {
                IslandData isl = islands[i];
                dists.Add(isl.detach <= 1e-3f ? 0f : IslandDistance(p, hNoise, isl));
            }
            return dists;
        }

        private float4 IslandSurfaceMasks(float3 p, float hNoise, float normalY, FixedList64Bytes<float> islandDists)
        {
            if (islands.Length == 0) return new float4(0f, 0f, 0f, 0f);

            float best = 1e6f;
            float top = 0f;
            for (int i = 0; i < islands.Length; i++)
            {
                IslandData isl = islands[i];
                if (isl.detach <= 1e-3f) continue;
                float d = islandDists[i];
                if (d < best)
                {
                    best = d;
                    top = IslandTop(p.xz, hNoise, isl);
                }
            }
            if (best > 0.6f) return new float4(0f, 0f, 0f, 0f);

            if (normalY > 0.2f && p.y > top - 0.6f)
            {
                // Верх острова: крижана шапка, пісок, тріщини з лавою.
                float e = VoronoiEdge(p.xz / (4f * featureScale), climateSeed ^ 0x1B873593u);
                float crack = (1f - smoothstep(0.015f, 0.06f, e)) * smoothstep(0.2f, 0.7f, volcanic);
                return new float4(smoothstep(0.35f, 0.7f, coldness), aeolian * 0.8f, crack, 0f);
            }
            if (normalY < -0.2f)
            {
                // Низ острова: бурульки в холоді, лавові краплі в спеку.
                float drip = smoothstep(0.35f, 0.6f, noise.snoise(p.xz * 1.3f + climateOffset)) * smoothstep(0.5f, 1f, volcanic);
                return new float4(smoothstep(0.5f, 0.85f, coldness), 0f, drip, 0f);
            }
            return new float4(0f, 0f, 0f, 0f);
        }

        private float4 CaveSurfaceMasks(float3 p, float groundTop, float normalY)
        {
            if (hallStrength <= 0f || p.y > groundTop - 0.4f) return new float4(0f, 0f, 0f, 0f);
            if (lengthsq(p - caveBoundCenter) > caveBoundRadius * caveBoundRadius) return new float4(0f, 0f, 0f, 0f);
            // Колони — усередині порожнини. Дно під двором печерного села («подушка» поля) зрізане до ~1.6 м у колишній
            // камінь: пласке дно, над яким на 2.4 м — порожнина, теж печера (sim/cave_mask_pad.py; інакше при V → −1
            // такі латки розчинялись разом із зовнішньою поверхнею — «прозора підлога»).
            if (CaveDistance(p, groundTop) > 1.2f
                && (normalY < 0.6f || CaveDistance(p + new float3(0f, 2.4f, 0f), groundTop) > -0.2f))
                return new float4(0f, 0f, 0f, 0f);

            float floorish = smoothstep(0.5f, 0.8f, normalY);
            float ice = smoothstep(0.4f, 0.8f, coldness) * lerp(1f, 0.6f, floorish);                // крижана печера
            float lava = smoothstep(0.4f, 1f, volcanic) * floorish * (1f - smoothstep(0.3f, 0.8f, p.y - hallFloorY));  // лава на дні
            float sand = aeolian * floorish;
            // w = 1 — поверхня печери: шейдер бере для неї рівень підземного озера, а не зовнішньої води.
            return new float4(ice, sand * (1f - ice), lava, 1f);
        }

        // =====================================================================
        //  Повне поле
        // =====================================================================

        /// <summary>Густина в точці (рахує висоту сам — дорого, для поодиноких запитів).</summary>
        public float Density(float3 p)
        {
            float h = HeightNoise(p.xz, out float ch);
            return Density(p, h, BaseGroundHeight(p.xz, h, ch));
        }

        /// <summary>Густина з відомими "сирою" і базовою висотою (обидві з 2D-кешу — найшвидший шлях).</summary>
        public float Density(float3 p, float hNoise, float baseGround)
        {
            float ground = GroundFromBase(p.xz, baseGround);
            float d = p.y - ground;

            if (hallStrength > 0f && lengthsq(p - caveBoundCenter) < caveBoundRadius * caveBoundRadius)
            {
                d = Sdf.SMax(d, -CaveDistance(p, ground), caveSmooth);
                for (int i = 0; i < columns.Length; i++)
                {
                    Capsule c = columns[i];
                    d = Sdf.SMin(d, Sdf.Capsule(p, c.a, c.b, c.r), caveSmooth * 0.5f);
                }
            }

            for (int i = 0; i < islands.Length; i++)
            {
                IslandData isl = islands[i];
                if (isl.detach <= 1e-3f) continue;
                if (lengthsq(p.xz - isl.center) > (isl.radius * 1.3f) * (isl.radius * 1.3f)) continue;
                d = Sdf.SMin(d, IslandDistance(p, hNoise, isl), 0.35f);
            }

            float box = max(max(abs(p.x) - half, abs(p.z) - half), baseY - p.y);
            return max(d, box);
        }

        /// <summary>
        /// Те саме, що <see cref="Density(float3, float, float)"/>, але все, що залежить лише від xz,
        /// взято з кешу стовпчика (рахує HeightJob): ground = <see cref="GroundFromBase"/>,
        /// islandCols[colBase + k] = <see cref="IslandColumn"/> для острова k.
        /// skipCave = true — не рахувати печеру (лише там, де вона гарантовано не впливає на меш, див. DensityJob).
        /// </summary>
        public float DensityFromColumn(float3 p, float ground, NativeArray<float4> islandCols, int colBase, bool skipCave)
        {
            float d = p.y - ground;

            if (!skipCave && hallStrength > 0f && lengthsq(p - caveBoundCenter) < caveBoundRadius * caveBoundRadius)
            {
                d = Sdf.SMax(d, -CaveDistance(p, ground), caveSmooth);
                for (int i = 0; i < columns.Length; i++)
                {
                    Capsule c = columns[i];
                    d = Sdf.SMin(d, Sdf.Capsule(p, c.a, c.b, c.r), caveSmooth * 0.5f);
                }
            }

            for (int k = 0; k < islands.Length; k++)   // той самий порядок і ті самі пропуски, що в Density
            {
                float4 col = islandCols[colBase + k];
                if (col.w == 0f) continue;
                d = Sdf.SMin(d, IslandFinish(p.y, col.xyz, islands[k].radius), 0.35f);
            }

            float box = max(max(abs(p.x) - half, abs(p.z) - half), baseY - p.y);
            return max(d, box);
        }

        /// <summary>
        /// Відстань до порожнини печери, &lt; 0 — всередині порожнини.
        /// Зала й ходи ніколи не підходять до поверхні ближче ніж на caveMinRock —
        /// назовні печера відкривається лише навмисними отворами (вхід, шахта).
        /// </summary>
        public float CaveDistance(float3 p, float groundY)
        {
            float3 np = p * caveNoiseFreq + caveNoiseOffset;
            float3 warp = new float3(noise.snoise(np), noise.snoise(np + 19.1f), noise.snoise(np - 7.3f))
                          * (hallRefRadius * 0.18f);

            float dh = Sdf.Ellipsoid(p + warp - hallCenter, hallRadii);
            dh = Sdf.SMax(dh, hallFloorY - p.y, caveSmooth * 0.5f);

            // Чаша озера: заглиблення в пласкій підлозі (лише нижче підлоги), без шуму — щоб вода лягала рівно.
            if (caveBasinRadii.y > 0.01f)
            {
                float basin = Sdf.SMax(Sdf.Ellipsoid(p - caveBasinCenter, caveBasinRadii), p.y - hallFloorY, caveSmooth * 0.2f);
                dh = Sdf.SMin(dh, basin, caveSmooth * 0.3f);
            }

            float3 pw = p + warp * 0.6f;
            for (int i = 0; i < caveCapsules.Length; i++)
            {
                Capsule c = caveCapsules[i];
                dh = Sdf.SMin(dh, Sdf.Capsule(pw, c.a, c.b, c.r), caveSmooth);
            }

            // Захист склепіння: порожнина не ближче caveMinRock до поверхні.
            dh = Sdf.SMax(dh, p.y - (groundY - caveMinRock), caveSmooth * 0.3f);

            // Навмисні отвори.
            for (int i = 0; i < caveOpenings.Length; i++)
            {
                Capsule c = caveOpenings[i];
                dh = Sdf.SMin(dh, Sdf.Capsule(pw, c.a, c.b, c.r), caveSmooth);
            }
            return dh;
        }

        /// <summary>Рівень води й дно річки в точці осі; dv — відстань від осі, м. false — поза коридором річки.</summary>
        private bool RiverSample(float2 xz, out float level, out float bed, out float dv)
        {
            level = -1e6f; bed = 0f; dv = 1e6f;
            if (riverActive < 0.5f || riverLevels.Length < 2) return false;
            float2 cq = (xz - canyonOffset) / canyonScaleXY;
            float2 perp = new float2(-canyonDir.y, canyonDir.x);
            float u = dot(cq, canyonDir), v = dot(cq, perp);
            dv = abs(v - Cline(u)) * canyonScaleXY;
            if (dv > riverHalfWidth) return false;
            float t = clamp((u - riverU0) / riverDu, 0f, riverLevels.Length - 1.001f);
            int k = (int)t;
            level = lerp(riverLevels[k], riverLevels[k + 1], t - k);
            bed = lerp(riverBeds[k], riverBeds[k + 1], t - k);
            return true;
        }

        /// <summary>Рівень води річки в точці xz; -1e6 — поза руслом або річки немає.</summary>
        public float RiverLevel(float2 xz)
        {
            if (!RiverSample(xz, out float lvl, out _, out _)) return -1e6f;
            // Рівень річки — в усьому коридорі (русло + 0.8 його ширини на береги): западини нижче рівня заповнює вода,
            // стіни вищі — там вода не видна. Коридор вужчий за весь каньйон: біля моря стіни знижені, і вода не розливається поверх них.
            return lvl;
        }

        /// <summary>
        /// Русло річки в землі: дно завжди нижче води (параболічний переріз), береги — трохи вище,
        /// щоб вода не зникала під ґрунтом і не розливалась пласким шаром по низині поруч.
        /// </summary>
        private float RiverShape(float2 xz, float h)
        {
            if (!RiverSample(xz, out float lvl, out float bed, out float dv)) return h;
            float f = smoothstep(0.03f, 0.4f, lvl - waterLevel);   // біля гирла (рівень = море) морського дна не чіпаємо
            // …але там, де земля в руслі близько до рівня води чи вище (дно піднімається з-під моря, а глибина біля
            // гирла ще мала), русло врізаємо — інакше горбики дна виходили над водою і річка «не дотікала» до моря
            // (sim/river_mouth2.py: 11 сухих місць на осі → 0).
            f = max(f, smoothstep(lvl - 0.25f, lvl + 0.05f, h));
            if (f <= 0f) return h;
            float w = riverChannel;
            // Берегів не піднімаємо: русло завширшки до підніжжя стін, а там, де вода ширша (рівень не опускається
            // вниз за течією), вона просто заливає (RiverLevel діє до riverHalfWidth) — без «валів» над водою.
            // Русло: парабола від дна на осі до рівня води на краю.
            if (dv < w)
            {
                float x = dv / w;
                float chan = lerp(bed, lvl + 0.05f, x * x);
                h = lerp(h, Sdf.SMin(h, chan, 0.4f), f);
            }
            return h;
        }

        /// <summary>Рівень води в точці xz: море/озеро або річка (вища з двох); -1e6 — води немає.</summary>
        public float WaterLevelAt(float2 xz)
        {
            float w = hasWater > 0.01f ? waterLevel : -1e6f;
            return max(w, RiverLevel(xz));
        }

        private float IslandLift(float2 xz, IslandData isl) =>
            isl.baseLift + isl.extraLift * isl.detach + dot(xz - isl.center, new float2(isl.tilt)) * isl.detach;

        /// <summary>Верх острова в точці xz: пологіший за землю рельєф + крижана шапка в холоді.</summary>
        public float IslandTop(float2 xz, float hNoise, IslandData isl)
        {
            float relief = lerp(1f, isl.Flatten, isl.detach);
            float iceCap = 0.35f * heightScale * smoothstep(0.35f, 0.7f, coldness) * isl.detach;
            // Великі перепади (стінки каньйону, карстові вежі, урвища) м'яко стискаються, дрібні горби лишаються:
            // відхилення від середньої висоти обмежене через tanh. Западини стискаються сильніше за вершини,
            // щоб острів з каньйону не ніс із собою "рів", а острів з гори лишався горбистим.
            float dev = hNoise - isl.meanHeight;
            float lim = dev < 0f ? isl.radius * 0.1f + 0.4f * heightScale : isl.radius * 0.3f + 0.8f * heightScale;
            float soft = lim * tanh(dev / lim);
            dev = lerp(dev, soft, isl.detach);
            return offset + isl.meanHeight + dev * relief + IslandLift(xz, isl) + iceCap;
        }

        /// <summary>Тіло острова: верх — рельєф (разом із горами), низ — зашумлений конус від найнижчого рівня землі.</summary>
        public float IslandDistance(float3 p, float hNoise, IslandData isl) =>
            IslandFinish(p.y, IslandColumnCore(p.xz, hNoise, isl), isl.radius);

        /// <summary>
        /// Частина острова в стовпчику xz для кешу DensityJob: x — верх, y — низ, z — (r − rw), w = 1.
        /// w = 0 — острів не впливає на цей стовпчик (ті самі умови пропуску, що в <see cref="Density(float3, float, float)"/>).
        /// </summary>
        public float4 IslandColumn(float2 xz, float hNoise, int index)
        {
            IslandData isl = islands[index];
            if (isl.detach <= 1e-3f) return new float4(0f, 0f, 0f, 0f);
            if (lengthsq(xz - isl.center) > (isl.radius * 1.3f) * (isl.radius * 1.3f)) return new float4(0f, 0f, 0f, 0f);
            return new float4(IslandColumnCore(xz, hNoise, isl), 1f);
        }

        /// <summary>Відстань до острова з частини стовпчика (<see cref="IslandColumnCore"/>) і висоти y.</summary>
        public static float IslandFinish(float y, float3 column, float radius)
        {
            float dv = max(y - column.x, column.y - y);
            return Sdf.SMax(dv, column.z, radius * 0.12f);
        }

        /// <summary>Усе в <see cref="IslandDistance"/>, що не залежить від висоти: x — верх, y — низ, z — (r − rw).</summary>
        private float3 IslandColumnCore(float2 xz, float hNoise, IslandData isl)
        {
            float2 d = xz - isl.center;
            float r = length(d);
            float rw = IslandRadius(isl, d, r);

            float lift = IslandLift(xz, isl);
            float top = IslandTop(xz, hNoise, isl);
            float rn = saturate(r / rw);

            float2 q = d / isl.radius;
            float thick = isl.thickness * pow(max(1f - rn * rn, 0f), 0.6f)
                          * (1f + 0.25f * noise.snoise(q * 1.7f + islandNoiseOffset + isl.warpSeed));
            thick += isl.thickness * 0.5f * pow(Sdf.Ridged2(q * 2.2f + islandNoiseOffset - isl.warpSeed, 2), 3f) * (1f - rn);
            // У холоді знизу звисають бурульки.
            if (coldness > 0.3f)
                thick += isl.thickness * 0.35f * smoothstep(0.3f, 0.8f, coldness)
                         * pow(Sdf.Ridged2(q * 5f + islandNoiseOffset * 1.7f, 1), 10f) * (1f - rn * rn);

            float bottom = min(isl.baseLevel + lift - thick, top - 0.25f);
            return new float3(top, bottom, r - rw);
        }

        private float IslandRadius(IslandData isl, float2 d, float r)
        {
            float2 dir = r > 1e-4f ? d / r : new float2(1f, 0f);
            return isl.radius * (1f + 0.14f * noise.snoise(dir * 1.4f + islandNoiseOffset + isl.warpSeed));
        }

        // =====================================================================
        //  Маски для шейдера
        // =====================================================================

        /// <summary>0..1 — точка на поверхні над залою (для розчинення при закритій печері).</summary>
        public float OverCaveMask(float3 p)
        {
            if (hallStrength <= 0f) return 0f;
            float rh = length(p.xz - hallCenter.xz) / max(hallRefRadius, 1e-3f);
            float horizontal = 1f - smoothstep(0.9f, 1.25f, rh);
            float above = step(hallCenter.y + hallRadii.y * 0.3f, p.y);
            return horizontal * above;
        }

        /// <summary>0..1 — точка належить острову, а не землі.</summary>
        public float IslandMask(float3 p, float hNoise, float baseGround)
        {
            if (islands.Length == 0) return 0f;
            float dGround = p.y - GroundFromBase(p.xz, baseGround);
            float dIsland = 1e6f;
            for (int i = 0; i < islands.Length; i++)
            {
                IslandData isl = islands[i];
                if (isl.detach <= 1e-3f) continue;
                dIsland = min(dIsland, IslandDistance(p, hNoise, isl));
            }
            return saturate((dGround - dIsland) / 0.3f + 0.5f);
        }

        /// <summary>Те саме з уже порахованими відстанями до островів (<see cref="IslandDistances"/>).</summary>
        public float IslandMask(float3 p, float baseGround, FixedList64Bytes<float> islandDists)
        {
            if (islands.Length == 0) return 0f;
            float dGround = p.y - GroundFromBase(p.xz, baseGround);
            float dIsland = 1e6f;
            for (int i = 0; i < islands.Length; i++)
            {
                if (islands[i].detach <= 1e-3f) continue;
                dIsland = min(dIsland, islandDists[i]);
            }
            return saturate((dGround - dIsland) / 0.3f + 0.5f);
        }

        // =====================================================================
        //  Запити до поверхні
        // =====================================================================

        /// <summary>
        /// Висота, вище якої поле в стовпчику xz гарантовано додатне (повітря).
        /// SMin(a, b, k) ≥ min(a, b) − k/4, а печера (SMax) і бокс поле лише збільшують — звідси запас.
        /// </summary>
        private float AirAbove(float2 xz, float hNoise, float baseGround)
        {
            float top = GroundFromBase(xz, baseGround);
            float slack = 1e-3f;
            if (hallStrength > 0f)
            {
                for (int i = 0; i < columns.Length; i++)
                {
                    Capsule c = columns[i];
                    top = max(top, max(c.a.y, c.b.y) + c.r);
                    slack += caveSmooth * 0.125f;   // SMin з k = caveSmooth / 2
                }
            }
            for (int i = 0; i < islands.Length; i++)
            {
                IslandData isl = islands[i];
                if (isl.detach <= 1e-3f) continue;
                if (lengthsq(xz - isl.center) > (isl.radius * 1.3f) * (isl.radius * 1.3f)) continue;   // Density цей острів тут теж пропускає
                top = max(top, IslandTop(xz, hNoise, isl));   // відстань до острова ≥ y − верх острова
                slack += 0.35f * 0.25f;                      // SMin з k = 0.35
            }
            return top + slack;
        }

        /// <summary>Шукає першу поверхню, спускаючись згори вниз у точці xz.</summary>
        public bool FindSurfaceY(float2 xz, float yStart, float yEnd, float step, out float y)
        {
            float hNoise = HeightNoise(xz, out float channel);   // висота стовпчика одна — рахуємо один раз
            float baseGround = BaseGroundHeight(xz, hNoise, channel);
            // Пошук перевіряє лише знак поля; вище airAbove знак гарантовано "+", тож поле там не рахуємо.
            // Послідовність точок yy і бісекція — ті самі, тож результат не змінюється.
            float airAbove = AirAbove(xz, hNoise, baseGround);
            float prevY = yStart;
            float prev = prevY > airAbove ? 1f : Density(new float3(xz.x, prevY, xz.y), hNoise, baseGround);
            for (float yy = yStart - step; yy >= yEnd; yy -= step)
            {
                float dCur = yy > airAbove ? 1f : Density(new float3(xz.x, yy, xz.y), hNoise, baseGround);
                if (prev >= 0f && dCur < 0f)
                {
                    float lo = yy, hi = prevY;
                    for (int i = 0; i < 8; i++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (Density(new float3(xz.x, mid, xz.y), hNoise, baseGround) < 0f) lo = mid; else hi = mid;
                    }
                    y = 0.5f * (lo + hi);
                    return true;
                }
                prev = dCur;
                prevY = yy;
            }
            y = 0f;
            return false;
        }
    }
}

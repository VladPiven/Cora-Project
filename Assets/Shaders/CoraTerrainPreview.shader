// Стилізований шейдер ландшафту Cora.
// Вигляд шарів (текстури diffuse/roughness, тайлінг, контраст переходу, тони) задає SurfacePalette
// через SurfacePaletteApplier. Текстури — трипланарні, множаться на тон шару.
// Колір складається ШАРАМИ: основа (трава/камінь за біомом) → поселення (стежки, дороги, бруківка, поля, оаза) → стінка зрізу → пісок → сніг → замети → лід → калюжі → під водою → лава.
// Кожен шар = маска × колір. Новий стан світу = новий шар у кінці frag() + його маска (vertex data або _World_*).
//
// Маски у вершинах:   COLOR: R — AO, G — стінка зрізу, B — над закритою печерою, A — острів
//                     UV1:   x — лід, y — пісок, z — лава, w — резерв
// Глобальні змінні:   _World_<Name> від WorldEvaluationManager, _Cora_* від DioramaMeshReactor.
Shader "Cora/Terrain"
{
    Properties
    {
        [Header(Grass by biome)]
        _GrassTemperate ("Temperate", Color) = (0.50, 0.70, 0.38, 1)
        _GrassCold ("Cold / Tundra", Color) = (0.58, 0.60, 0.44, 1)
        _GrassTropic ("Tropic", Color) = (0.30, 0.64, 0.33, 1)
        _GrassDry ("Dry / Savanna", Color) = (0.80, 0.72, 0.44, 1)

        [Header(Rock)]
        _RockColor ("Rock", Color) = (0.64, 0.60, 0.56, 1)
        _RockWarm ("Rock (desert)", Color) = (0.78, 0.55, 0.40, 1)
        _RockVolcanic ("Rock (volcanic)", Color) = (0.24, 0.22, 0.24, 1)

        [Header(Cut walls)]
        _SoilLight ("Soil light", Color) = (0.58, 0.43, 0.31, 1)
        _SoilDark ("Soil dark", Color) = (0.38, 0.28, 0.22, 1)
        _StrataScale ("Strata per meter", Float) = 0.9

        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull (Off — печера в розрізі, ставить DioramaMeshReactor)", Float) = 2

        [Header(Overlays)]
        _SnowColor ("Snow", Color) = (0.95, 0.97, 1.0, 1)
        _IceColor ("Ice", Color) = (0.70, 0.88, 0.96, 1)
        _IceDeep ("Ice deep", Color) = (0.36, 0.62, 0.84, 1)
        _SandColor ("Sand", Color) = (0.92, 0.78, 0.52, 1)
        _SandShade ("Sand shade", Color) = (0.82, 0.62, 0.40, 1)
        _LavaCrust ("Lava crust", Color) = (0.16, 0.10, 0.09, 1)
        [HDR] _LavaGlow ("Lava glow", Color) = (3.0, 1.0, 0.25, 1)
        _UnderwaterTint ("Underwater tint", Color) = (0.20, 0.45, 0.55, 1)
        _PuddleTint ("Puddle tint", Color) = (0.35, 0.45, 0.55, 1)

        [Header(Ground layer)]
        [NoScaleOffset] _GroundTex ("Ground diffuse", 2D) = "white" {}
        [NoScaleOffset] _GroundRoughTex ("Ground roughness (R)", 2D) = "white" {}
        [HideInInspector] _GroundTexOn ("Ground has texture", Float) = 0
        _GroundTile ("Ground tile size, m", Float) = 4
        _GroundRoughness ("Ground roughness", Range(0, 1)) = 1.0
        _GroundContrast ("Ground transition contrast", Range(0.25, 8)) = 1

        [Header(Rock layer)]
        [NoScaleOffset] _RockTex ("Rock diffuse", 2D) = "white" {}
        [NoScaleOffset] _RockRoughTex ("Rock roughness (R)", 2D) = "white" {}
        [HideInInspector] _RockTexOn ("Rock has texture", Float) = 0
        _RockTile ("Rock tile size, m", Float) = 6
        _RockRoughness ("Rock roughness", Range(0, 1)) = 0.95
        _RockContrast ("Rock transition contrast", Range(0.25, 8)) = 1

        [Header(Soil layer)]
        [NoScaleOffset] _SoilTex ("Soil diffuse", 2D) = "white" {}
        [NoScaleOffset] _SoilRoughTex ("Soil roughness (R)", 2D) = "white" {}
        [HideInInspector] _SoilTexOn ("Soil has texture", Float) = 0
        _SoilTile ("Soil tile size, m", Float) = 3
        _SoilRoughness ("Soil roughness", Range(0, 1)) = 1.0
        _SoilContrast ("Soil transition contrast", Range(0.25, 8)) = 1

        [Header(Sand layer)]
        [NoScaleOffset] _SandTex ("Sand diffuse", 2D) = "white" {}
        [NoScaleOffset] _SandRoughTex ("Sand roughness (R)", 2D) = "white" {}
        [HideInInspector] _SandTexOn ("Sand has texture", Float) = 0
        _SandTile ("Sand tile size, m", Float) = 3
        _SandRoughness ("Sand roughness", Range(0, 1)) = 1.0
        _SandContrast ("Sand transition contrast", Range(0.25, 8)) = 1

        [Header(Snow layer)]
        [NoScaleOffset] _SnowTex ("Snow diffuse", 2D) = "white" {}
        [NoScaleOffset] _SnowRoughTex ("Snow roughness (R)", 2D) = "white" {}
        [HideInInspector] _SnowTexOn ("Snow has texture", Float) = 0
        _SnowTile ("Snow tile size, m", Float) = 5
        _SnowRoughness ("Snow roughness", Range(0, 1)) = 0.85
        _SnowContrast ("Snow transition contrast", Range(0.25, 8)) = 1

        [Header(Ice layer)]
        [NoScaleOffset] _IceTex ("Ice diffuse", 2D) = "white" {}
        [NoScaleOffset] _IceRoughTex ("Ice roughness (R)", 2D) = "white" {}
        [HideInInspector] _IceTexOn ("Ice has texture", Float) = 0
        _IceTile ("Ice tile size, m", Float) = 6
        _IceRoughness ("Ice roughness", Range(0, 1)) = 0.35
        _IceContrast ("Ice transition contrast", Range(0.25, 8)) = 1

        [Header(Lava layer)]
        [NoScaleOffset] _LavaTex ("Lava diffuse", 2D) = "white" {}
        [NoScaleOffset] _LavaRoughTex ("Lava roughness (R)", 2D) = "white" {}
        [HideInInspector] _LavaTexOn ("Lava has texture", Float) = 0
        _LavaTile ("Lava tile size, m", Float) = 4
        _LavaRoughness ("Lava roughness", Range(0, 1)) = 0.9
        _LavaContrast ("Lava transition contrast", Range(0.25, 8)) = 1
        _TileArenaScale ("Tiling follows arena size", Range(0, 1)) = 1

        [Header(Lighting)]
        _ShadowTint ("Shadow tint", Color) = (0.42, 0.40, 0.58, 1)
        _AOStrength ("AO strength", Range(0, 1)) = 0.85
        _DissolveScale ("Dissolve noise scale", Float) = 0.8
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "AlphaTest" }

        // Спільне для всіх проходів (основний, тіні, глибина): ті самі CBUFFER, глобальні змінні й зсув вершин
        // (сніговий шар і замети від погоди) — інакше тіні й буфер глибини розійдуться з видимою поверхнею.
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "CoraWeather.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _GrassTemperate, _GrassCold, _GrassTropic, _GrassDry;
            half4 _RockColor, _RockWarm, _RockVolcanic;
            half4 _SoilLight, _SoilDark;
            float _StrataScale;
            half4 _SnowColor, _IceColor, _IceDeep, _SandColor, _SandShade, _LavaCrust;
            half4 _LavaGlow;
            half4 _UnderwaterTint;
            half4 _PuddleTint;
            half4 _ShadowTint;
            half _AOStrength;
            float _DissolveScale;
            float _GroundTexOn, _GroundTile, _GroundRoughness, _GroundContrast;
            float _RockTexOn, _RockTile, _RockRoughness, _RockContrast;
            float _SoilTexOn, _SoilTile, _SoilRoughness, _SoilContrast;
            float _SandTexOn, _SandTile, _SandRoughness, _SandContrast;
            float _SnowTexOn, _SnowTile, _SnowRoughness, _SnowContrast;
            float _IceTexOn, _IceTile, _IceRoughness, _IceContrast;
            float _LavaTexOn, _LavaTile, _LavaRoughness, _LavaContrast;
            float _TileArenaScale;
        CBUFFER_END

        // Текстури шарів (одна спільна вибірка — без ліміту семплерів).
        TEXTURE2D(_GroundTex); TEXTURE2D(_GroundRoughTex);
        TEXTURE2D(_RockTex); TEXTURE2D(_RockRoughTex);
        TEXTURE2D(_SoilTex); TEXTURE2D(_SoilRoughTex);
        TEXTURE2D(_SandTex); TEXTURE2D(_SandRoughTex);
        TEXTURE2D(_SnowTex); TEXTURE2D(_SnowRoughTex);
        TEXTURE2D(_IceTex); TEXTURE2D(_IceRoughTex);
        TEXTURE2D(_LavaTex); TEXTURE2D(_LavaRoughTex);
        SAMPLER(sampler_linear_repeat);

        // --- Від WorldEvaluationManager (_World_<Name>) ---
        float _World_Climate, _World_Humidity;
        float _World_ProcSnow, _World_ProcAeolian, _World_ProcVolcanic, _World_ProcFluvial;
        float _World_CaveClosed, _World_GroundSink, _World_Puddles, _World_Inland, _World_ArenaSize;
        // Аномалія: вигляд (форма — від справжніх Climate / Humidity і масок surface).
        float _World_SurfClimate, _World_SurfHumidity, _World_SurfSnow, _World_SurfAeolian, _World_SurfVolcanic, _World_SurfPuddles;
        float _World_SurfWarm, _World_SeaFrozen, _World_SeaDry, _World_PondDry, _World_Terrain;
        float _World_BlackSand, _World_CoastSandstone;
        // --- Від DioramaMeshReactor ---
        float _Cora_WaterLevel, _Cora_TerrainMin, _Cora_TerrainMax, _Cora_HasWater;
        float4 _Cora_WindDir;

        TEXTURE2D(_Cora_WaterMap); SAMPLER(sampler_Cora_WaterMap);
        float4 _Cora_WaterMapParams;
        float _Cora_CaveLakeLevel;   // рівень води в печері; -1e6 — печера суха   // x — половина сторони арени, y — 1: карта активна (є річка з похилою водою)
        // Рівень води в точці: море/озеро — один рівень, у річці каньйону — вищий, з карти.
        float CoraWaterLevel(float2 xz)
        {
            if (_Cora_WaterMapParams.y < 0.5) return _Cora_WaterLevel + _Wx_Rise;   // + підйом води від дощу (погода)
            float2 uv = saturate(xz / (2.0 * _Cora_WaterMapParams.x) + 0.5);
            return SAMPLE_TEXTURE2D_LOD(_Cora_WaterMap, sampler_Cora_WaterMap, uv, 0).r + _Wx_Rise;
        }
        // --- Від PropsDirector: растр поселення (R — витоптаність, G — поле, B — напрям рядів, A — висота плану) ---
        TEXTURE2D(_Cora_SettlementTex); SAMPLER(sampler_Cora_SettlementTex);
        float4 _Cora_SettlementRect;   // xy — кут арени, zw — 1 / розмір
        float _Cora_SettlementOn;
        // R — клас дороги (0.25 стежка, 0.6 дорога, 1 бруківка), G — соковита трава оази, B — замет, A — замет сніговий (1) / піщаний (0)
        TEXTURE2D(_Cora_SettlementTex2); SAMPLER(sampler_Cora_SettlementTex2);
        // Печерне село: R — витоптаність, G — клас дороги, B — забудовано, A — висота дна печери (та сама сітка, що й вище).
        TEXTURE2D(_Cora_CaveSettleTex); SAMPLER(sampler_Cora_CaveSettleTex);
        float _Cora_CaveSettleOn;

        float Hash13(float3 p)
        {
            p = frac(p * 0.1031);
            p += dot(p, p.zyx + 31.32);
            return frac((p.x + p.y) * p.z);
        }

        float ValueNoise(float3 p)
        {
            float3 i = floor(p);
            float3 f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            float n000 = Hash13(i),                n100 = Hash13(i + float3(1, 0, 0));
            float n010 = Hash13(i + float3(0, 1, 0)), n110 = Hash13(i + float3(1, 1, 0));
            float n001 = Hash13(i + float3(0, 0, 1)), n101 = Hash13(i + float3(1, 0, 1));
            float n011 = Hash13(i + float3(0, 1, 1)), n111 = Hash13(i + float3(1, 1, 1));
            float x00 = lerp(n000, n100, f.x), x10 = lerp(n010, n110, f.x);
            float x01 = lerp(n001, n101, f.x), x11 = lerp(n011, n111, f.x);
            return lerp(lerp(x00, x10, f.y), lerp(x01, x11, f.y), f.z);
        }

        // ---------- Розчинення світу при Verticality → ±1 ----------
        // V → −1: зникає вся зовнішня поверхня (верх, стінки зрізу, низ) — лишається печера (поверхні з surface.w = 1);
        //         спершу далекі від печери місця, ближче — пізніше. V → +1: зникає вся земля (основа, не з'єднана з
        //         островами), спершу нижча; острови лишаються цілими. Шум (два масштаби) + дизер екрана — плавно, без «шматків».
        // Перевірено в sim/void_dissolve.py: при |V| = 1 зникає все, що має зникнути; печера / верх островів — ні.
        float4 _Cora_CaveBound;   // xyz — центр сфери печери, w — радіус
        float _Cora_CaveCeilY;    // склепіння зали (нижче й у сфері — печера)

        // Сніг у печері: лише біля входу й під шахтою (там, куди задуває з поверхні); глибше — ні (і в закритій печері — ні).
        half CoraCaveSnowK(float3 p)
        {
            half sd, sa;
            CoraCaveSky(p, sd, sa);
            return smoothstep(0.5, 0.95, sd) * (1.0 - WxVoidCave());
        }
        // > 0 — фрагмент лишається; edge (0..1) — 0 біля краю розчинення (там — серпанок).
        float CoraVoidKeep(float3 p, float3 n, half island, half caveSurf, float2 px, out float edge)
        {
            edge = 1.0;
            float caveAmt = WxVoidCave(), isleAmt = WxVoidIsle();
            if (caveAmt + isleAmt < 1e-4) return 1.0;
            float nz = 0.55 * ValueNoise(p * 0.45) + 0.3 * ValueNoise(p * 1.6) + 0.15 * WxIGN(px);
            float thr = 0.0;
            if (caveAmt > 0.0)
            {
                float outer = 1.0 - saturate(caveSurf * 2.0);
                float rc = _Cora_CaveBound.w > 0.0 ? length(p - _Cora_CaveBound.xyz) / _Cora_CaveBound.w : 3.0;
                float far = saturate((rc - 0.8) / 2.0);
                thr = max(thr, outer * (caveAmt * 1.3 - 0.3 * (1.0 - far)));
            }
            if (isleAmt > 0.0)
            {
                float range = max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5);
                float low = saturate((_Cora_TerrainMax - p.y) / (range * 1.5));
                thr = max(thr, (1.0 - island) * (isleAmt * 1.3 - 0.3 * (1.0 - low)));   // лише земля; острови — цілі
            }
            edge = saturate((nz - thr) / 0.12);
            return nz - thr;
        }

        // Погода: свіжий сніговий шар на пологих гранях вище снігової лінії й вищі замети біля будівель.
        // Лише зсув уздовж Y (меш не перебудовується). wall — маска стінки зрізу.
        float3 CoraTerrainDisplace(float3 ws, float3 nws, half wall)
        {
            float up = 0;
            UNITY_BRANCH if (_Cora_NotchCount > 0.5) up -= CoraNotch(ws) * (1.0 - wall);   // улоговина біля бровки водоспаду
            UNITY_BRANCH if (_Wx_SnowAcc > 0.001)
            {
                float range = max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5);
                float h01 = saturate((ws.y - _Cora_TerrainMin) / range);
                float amt = saturate(_World_SurfSnow + _Wx_SnowBoost);
                float hm = WxSnowAt(h01 + (ValueNoise(ws * 0.35) - 0.5) * 0.15, _World_SurfSnow, _World_Inland, _Wx_SnowBoost);
                float sm = smoothstep(lerp(0.95, 0.55, amt), lerp(1.0, 0.7, amt), nws.y);
                float dry = 1.0 - step(ws.y, CoraWaterLevel(ws.xz) + 0.05) * _Cora_HasWater;
                float bump = 0.75 + 0.5 * ValueNoise(ws * 0.9);
                float3 cdS = ws - _Cora_CaveBound.xyz;
                bool caveS = _Cora_CaveBound.w > 0.0 && dot(cdS, cdS) < _Cora_CaveBound.w * _Cora_CaveBound.w && ws.y < _Cora_CaveCeilY;
                float caveSnow = caveS ? CoraCaveSnowK(ws) : 1.0;
                up += _Wx_SnowDepth * _Wx_SnowAcc * hm * sm * dry * bump * (1.0 - wall) * caveSnow;
            }
            UNITY_BRANCH if (_Cora_SettlementOn > 0.5 && _Wx_SnowAcc + _Wx_Dust > 0.001)
            {
                float2 suv = (ws.xz - _Cora_SettlementRect.xy) * _Cora_SettlementRect.zw;
                half4 st = SAMPLE_TEXTURE2D_LOD(_Cora_SettlementTex, sampler_Cora_SettlementTex, suv, 0);
                half4 st2 = SAMPLE_TEXTURE2D_LOD(_Cora_SettlementTex2, sampler_Cora_SettlementTex2, suv, 0);
                float inside = step(0.0, suv.x) * step(suv.x, 1.0) * step(0.0, suv.y) * step(suv.y, 1.0);
                float sameLevel = 1.0 - smoothstep(1.5, 3.0, abs(ws.y - st.a));
                float acc = lerp(_Wx_Dust, _Wx_SnowAcc, st2.a);
                up += st2.b * acc * 1.4 * _Wx_SnowDepth * inside * sameLevel * (1.0 - wall);
            }
            ws.y += up;
            return ws;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _FORWARD_PLUS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "CoraLights.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                float4 uv1        : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float4 surface    : TEXCOORD2;   // лід, пісок, лава, резерв
                half4  masks      : COLOR;
            };

            // ---------- Трипланарні шари ----------
            struct TriCtx { float3 p; float3 w; float3 dx; float3 dy; float tileMul; };

            half4 SampleTri(TEXTURE2D_PARAM(tex, smp), TriCtx t, float tile)
            {
                float k = 1.0 / (tile * t.tileMul);
                half4 a = SAMPLE_TEXTURE2D_GRAD(tex, smp, t.p.zy * k, t.dx.zy * k, t.dy.zy * k);
                half4 b = SAMPLE_TEXTURE2D_GRAD(tex, smp, t.p.xz * k, t.dx.xz * k, t.dy.xz * k);
                half4 c = SAMPLE_TEXTURE2D_GRAD(tex, smp, t.p.xy * k, t.dx.xy * k, t.dy.xy * k);
                return a * t.w.x + b * t.w.y + c * t.w.z;
            }

            // Колір (множник для тону) і шорсткість шару; без текстур — білий і просто roughness.
            void Layer(TEXTURE2D_PARAM(tex, smp), TEXTURE2D_PARAM(rtex, rsmp), TriCtx t, float tile, float texOn, float roughness,
                       out half3 col, out half rough, out half lum)
            {
                col = half3(1, 1, 1); rough = roughness; lum = 0.5;
                UNITY_BRANCH if (texOn > 0.5)
                {
                    col = SampleTri(TEXTURE2D_ARGS(tex, smp), t, tile).rgb;
                    lum = dot(col, half3(0.299, 0.587, 0.114));
                }
                rough *= SampleTri(TEXTURE2D_ARGS(rtex, rsmp), t, tile).r;
            }

            // Контраст переходу: 1 — без змін; текстура зсуває межу по своїх світлих/темних плямах.
            half Contrast(half w, half c, half lum, float texOn)
            {
                half shift = (lum - 0.5) * 0.35 * texOn * 4.0 * w * (1.0 - w);
                return saturate((w - 0.5 + shift) * c + 0.5);
            }

            // Стрімке (скеля) — оазна трава туди не лізе.
            half desertRock(float3 n) { return smoothstep(0.5, 0.75, 1.0 - saturate(n.y)); }

            #define CORA_LAYER(N, T, COL, ROUGH, LUM) Layer(TEXTURE2D_ARGS(_##N##Tex, sampler_linear_repeat), TEXTURE2D_ARGS(_##N##RoughTex, sampler_linear_repeat), T, _##N##Tile, _##N##TexOn, _##N##Roughness, COL, ROUGH, LUM)

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 nws = TransformObjectToWorldNormal(v.normalOS);
                float3 ws = CoraTerrainDisplace(TransformObjectToWorld(v.positionOS.xyz), nws, v.color.g);
                o.positionCS = TransformWorldToHClip(ws);
                o.positionWS = ws;
                o.normalWS = nws;
                o.masks = v.color;
                o.surface = v.uv1;
                return o;
            }

            // Печера в розрізі (V → −1): зворотні грані стінок печери біля силуету — «зріз» оболонки, як у жеоди:
            // назовні — сіра кірка, далі — смуги халцедону, біля порожнини — кристали (колір — як у печерних кристалів),
            // трохи світяться, щоб розріз читався здалеку. sim/cave_cutaway.py: кільце ~7–9 % диска печери, підлога видна.
            half4 GeodeSection(float3 p, float3 n, half rim)
            {
                half nz = ValueNoise(p * 0.9) * 0.6 + ValueNoise(p * 3.1) * 0.4;
                half t = saturate(rim + (nz - 0.5) * 0.18);                       // 1 — біля порожнини
                half3 warm = lerp(half3(1.0, 0.76, 0.32), half3(0.42, 1.0, 0.55), smoothstep(-0.2, 0.4, _World_SurfHumidity));
                half3 cryst = lerp(half3(0.55, 0.62, 0.95), warm, smoothstep(0.05, 0.55, _World_SurfClimate));
                half3 crust = lerp(_RockColor.rgb * 0.55, _SoilDark.rgb * 0.8, 0.3);
                half band = frac(t * 7.0 + nz * 0.8);
                half3 agate = lerp(half3(0.86, 0.84, 0.80), lerp(half3(0.62, 0.60, 0.66), cryst * 0.8, 0.35), smoothstep(0.35, 0.65, band));
                half3 col = lerp(crust, agate, smoothstep(0.25, 0.4, t));
                half crystK = smoothstep(0.72, 0.85, t);
                half spark = step(0.86, Hash13(floor(p * 9.0)));
                col = lerp(col, cryst * (0.75 + 0.5 * spark), crystK);
                Light light = GetMainLight();
                half lit = 0.6 + 0.4 * saturate(dot(-n, light.direction));
                half3 outc = col * lit * (0.55 + 0.45 * light.color) + cryst * crystK * (0.25 + 0.35 * spark);
                return half4(outc, 1);
            }

            half4 frag(Varyings i, FRONT_FACE_TYPE cullFace : FRONT_FACE_SEMANTIC) : SV_Target
            {
                float3 p = i.positionWS;
                float3 n = normalize(i.normalWS);
                half ao = i.masks.r, wall = i.masks.g, overCave = i.masks.b, island = i.masks.a;
                half ice = i.surface.x, sand = i.surface.y, lava = i.surface.z;   // w — поверхня печери

                // Зворотні грані (лише коли _Cull = Off): кільце зрізу стінок печери біля силуету, решта — геть.
                UNITY_BRANCH if (!IS_FRONT_VFACE(cullFace, true, false))
                {
                    half caveAmtB = WxVoidCave();
                    clip(min(caveAmtB - 0.02, i.surface.w - 0.5));
                    float3 toCam = normalize(GetWorldSpaceViewDir(p));
                    half rim = 1.0 - saturate(abs(dot(n, toCam)) / 0.3);
                    clip(rim * saturate(caveAmtB * 4.0) - 0.12);
                    return GeodeSection(p, n, rim);
                }

                // Кольори — від клімату й вологості ВИГЛЯДУ (аномалія), форма й маски surface — від справжніх.
                float c = _World_SurfClimate, m = _World_SurfHumidity;
                float range = max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5);
                float height01 = saturate((p.y - _Cora_TerrainMin) / range);
                float breakup = ValueNoise(p * 0.35) * 0.6 + ValueNoise(p * 1.3) * 0.4;   // "мазки" для hand-paint вигляду

                TriCtx tri;
                tri.p = p;
                float3 tw = pow(abs(n), 4.0);
                tri.w = tw / (tw.x + tw.y + tw.z);
                tri.dx = ddx(p); tri.dy = ddy(p);
                tri.tileMul = lerp(1.0, pow(max(_World_ArenaSize, 4.0) / 40.0, 0.75), _TileArenaScale);
                half3 tc; half tr, tl;

                // ---------- Розчинення (Verticality → ±1) ----------
                float voidEdge;
                clip(CoraVoidKeep(p, n, island, i.surface.w, i.positionCS.xy, voidEdge));

                // ---------- ШАР 0: основа за біомом ----------
                half3 grass = _GrassTemperate.rgb;
                grass = lerp(grass, _GrassCold.rgb, smoothstep(0.15, 0.6, -c));
                grass = lerp(grass, _GrassTropic.rgb, smoothstep(0.15, 0.55, c) * saturate(0.5 + 0.5 * m));
                // Суха трава — лише за сухості; спека без вологи = савана, спека з вологою лишається зеленою.
                grass = lerp(grass, _GrassDry.rgb, saturate(smoothstep(0.1, 0.8, -m) + smoothstep(0.5, 0.8, c) * 0.7 * (1 - smoothstep(0.0, 0.2, m))));
                // Випалена земля біля лави: попіл і застиглий базальт замість трави.
                grass = lerp(grass, _RockVolcanic.rgb * (0.8 + 0.3 * breakup), saturate(_World_SurfVolcanic * 1.3));
                grass = lerp(grass, _GrassTropic.rgb, _World_ProcFluvial * (1 - height01) * 0.45);   // соковито біля води

                half3 rock = lerp(_RockColor.rgb, _RockWarm.rgb, smoothstep(0.45, 0.8, c));
                rock = lerp(rock, _RockVolcanic.rgb, _World_SurfVolcanic);

                // Пустеля: замість трави — кам'яниста пустельна поверхня; скелі — пісковик з горизонтальними пластами.
                half desert = saturate(_World_SurfAeolian * 1.5);
                half3 pavement = lerp(_SandShade.rgb, _RockWarm.rgb, 0.35 + 0.2 * breakup);
                grass = lerp(grass, pavement, desert);
                float arenaK = max(_World_ArenaSize, 4.0) / 40.0;
                half strata = 0.5 + 0.5 * sin(p.y * 6.2832 / (1.6 * pow(arenaK, 0.75)) + breakup * 1.5);
                rock = lerp(rock, rock * (0.82 + 0.3 * strata), desert);

                // Текстури шарів множаться на тон (колір лишається за кліматом).
                CORA_LAYER(Ground, tri, tc, tr, tl);
                grass *= tc; half roughOut = tr;
                half3 rockTex; half rockRough, rockLum;
                CORA_LAYER(Rock, tri, rockTex, rockRough, rockLum);
                rock *= rockTex;

                half slope = 1.0 - saturate(n.y);
                half rockEdge = lerp(0.42, 0.28, smoothstep(0.0, 0.8, -m));   // у посусі більше відкритого каменю
                half rockW = 0.08 / _RockContrast;
                half rockShift = (rockLum - 0.5) * 0.12 * _RockTexOn;
                half rockMask = smoothstep(rockEdge - rockW, rockEdge + rockW, slope + (breakup - 0.5) * 0.12 + rockShift);
                half3 albedo = lerp(grass, rock, rockMask);
                roughOut = lerp(roughOut, rockRough, rockMask);

                // Характер скель (стрімкі кам'яні стіни): Terrain > 0 — рваний граніт з вертикальними тріщинами;
                // Terrain ≤ −0.35 — плато з прямовисною стіною: горизонтальні пласти крейди (холодно/волого) або пісковику (тепло/сухо).
                half cliffK = rockMask * smoothstep(0.5, 0.75, slope) * (1 - wall) * (1 - saturate(_World_SurfVolcanic * 1.5));
                UNITY_BRANCH if (cliffK > 0.001)
                {
                    half gran = smoothstep(0.0, 0.4, _World_Terrain);
                    half plat = 1 - smoothstep(-0.45, -0.3, _World_Terrain);
                    half speck = ValueNoise(p * 3.1);
                    half crackV = smoothstep(0.80, 0.93, ValueNoise(float3(p.x * 1.4, p.y * 0.12, p.z * 1.4)));
                    half3 granite = lerp(half3(0.56, 0.55, 0.54), half3(0.66, 0.56, 0.52), smoothstep(0.4, 0.7, breakup)) * (0.9 + 0.2 * speck);
                    granite *= 1 - 0.35 * crackV;
                    half warmDry = saturate(smoothstep(0.1, 0.5, c) + smoothstep(0.0, 0.6, -m) * 0.6);
                    half layers = frac(p.y * 0.55 + ValueNoise(p * 0.25) * 0.35);
                    half3 chalk = lerp(half3(0.90, 0.89, 0.84), half3(0.80, 0.79, 0.74), step(0.62, layers));
                    half3 sandst = lerp(half3(0.82, 0.60, 0.42), half3(0.70, 0.47, 0.32), step(0.55, layers));
                    half3 plateau = lerp(chalk, sandst, warmDry) * (0.94 + 0.12 * breakup);
                    half3 face = lerp(rock, granite * rockTex, gran);
                    face = lerp(face, plateau * lerp(1.0, rockTex, 0.4), plat);
                    // Берегові скелі з пісковику (за сідом): теплі червонувато-вохристі пласти з косою шаруватістю
                    // й темнішими смугами; лише біля води (до ~1.5 висоти берегової скелі над нею).
                    half coastH = max(p.y - CoraWaterLevel(p.xz), 0.0);
                    half nearW = _Cora_HasWater * (1 - smoothstep(6.0 * pow(arenaK, 0.6), 14.0 * pow(arenaK, 0.6), coastH));
                    half sst = _World_CoastSandstone * nearW;
                    UNITY_BRANCH if (sst > 0.001)
                    {
                        half bed = frac(p.y * 0.42 + (p.x + p.z) * 0.06 + ValueNoise(p * 0.3) * 0.5);   // коса шаруватість
                        half3 ss1 = lerp(half3(0.86, 0.62, 0.42), half3(0.78, 0.50, 0.34), smoothstep(0.35, 0.65, breakup));
                        half3 ssCol = lerp(ss1, ss1 * half3(0.82, 0.74, 0.70), step(0.58, bed));
                        ssCol *= 0.92 + 0.16 * ValueNoise(p * 2.3);
                        face = lerp(face, ssCol * lerp(1.0, rockTex, 0.35), sst);
                    }
                    albedo = lerp(albedo, face, cliffK * saturate(gran + plat + sst));
                }
                albedo *= 0.92 + 0.16 * breakup;

                // ---------- ШАР 0б: поселення — витоптані стежки й подвір'я, дороги, бруківка, борозни полів, оаза ----------
                half4 st2 = 0;          // другий растр (дороги, оаза, замети) — потрібен і нижче (замети після снігу)
                half kPlan = 0;         // растр стосується цієї поверхні (та сама висота, у межах арени, не стінка)
                half humanW = 0;        // витоптане й дороги — пісок (шар 2) їх не засипає
                UNITY_BRANCH if (_Cora_SettlementOn > 0.5)
                {
                    float2 suv = (p.xz - _Cora_SettlementRect.xy) * _Cora_SettlementRect.zw;
                    half4 st = SAMPLE_TEXTURE2D_LOD(_Cora_SettlementTex, sampler_Cora_SettlementTex, suv, 0);
                    st2 = SAMPLE_TEXTURE2D_LOD(_Cora_SettlementTex2, sampler_Cora_SettlementTex2, suv, 0);
                    half sameLevel = 1 - smoothstep(1.5, 3.0, abs(p.y - st.a));     // не на дні печери під селом
                    // Печерне село — свій растр (дно печери під тими самими xz): на поверхні печери, якщо ближчий за висотою.
                    half caveTrail = 0;
                    UNITY_BRANCH if (_Cora_CaveSettleOn > 0.5 && i.surface.w > 0.5)
                    {
                        half4 cs = SAMPLE_TEXTURE2D_LOD(_Cora_CaveSettleTex, sampler_Cora_CaveSettleTex, suv, 0);
                        half cSame = 1 - smoothstep(1.5, 3.0, abs(p.y - cs.a));
                        if (cSame > sameLevel) { st = half4(cs.r, 0, 0, cs.a); st2 = half4(cs.g, 0, 0, 0); sameLevel = cSame; caveTrail = 1; }
                    }
                    half flatW = smoothstep(0.55, 0.8, n.y);
                    half inside = step(0.0, suv.x) * step(suv.x, 1.0) * step(0.0, suv.y) * step(suv.y, 1.0);
                    kPlan = sameLevel * inside * (1 - wall);
                    half kS = kPlan * flatW;

                    // Оаза: соковита трава довкола води.
                    half lushW = smoothstep(0.1, 0.7, st2.g * kPlan) * (1 - desertRock(n));
                    albedo = lerp(albedo, _GrassTropic.rgb * (0.82 + 0.3 * breakup), lushW * 0.85);

                    half tr = saturate(st.r * 1.15 + (breakup - 0.5) * 0.35) * kS;
                    humanW = saturate(max(st.r * 1.3, st2.r * 1.6)) * kPlan;
                    half3 trodden = lerp(_SoilDark.rgb, _SoilLight.rgb, 0.35 + 0.3 * breakup);
                    trodden = lerp(trodden, _SandShade.rgb, saturate(_World_SurfAeolian * 1.5));   // пустеля — втоптаний пісок
                    // У печері — натоптано землею з поверхні, але сіріше (витерта стежка по каменю).
                    trodden = lerp(trodden, dot(trodden, half3(0.3, 0.59, 0.11)) * half3(0.95, 0.94, 0.96) * 1.08, caveTrail * 0.45);
                    albedo = lerp(albedo, trodden * (0.9 + 0.2 * breakup), smoothstep(0.15, 0.75, tr));

                    // Дороги: утрамбована (темніша) смуга; у великому селі — бруківка (у пустелі — плити пісковику).
                    half grade = st2.r * kPlan * smoothstep(0.45, 0.7, n.y);
                    UNITY_BRANCH if (grade > 0.3)
                    {
                        half3 packed = trodden * lerp(0.78, 0.9, breakup);
                        albedo = lerp(albedo, packed, smoothstep(0.35, 0.55, grade) * 0.75);
                        UNITY_BRANCH if (grade > 0.7)
                        {
                            float2 cp = p.xz * 2.2;
                            cp.x += floor(cp.y) * 0.5;                                  // ряди зі зсувом
                            float2 cellId = floor(cp);
                            float2 f = frac(cp);
                            half edge = min(min(f.x, 1.0 - f.x), min(f.y, 1.0 - f.y));
                            half mortar = 1.0 - smoothstep(0.05, 0.13, edge + (breakup - 0.5) * 0.04);
                            half hh = Hash13(float3(cellId, 7.0));
                            half3 stoneC = lerp(rock, _RockWarm.rgb, saturate(_World_SurfAeolian * 1.5)) * (0.72 + 0.38 * hh);
                            half3 cob = lerp(stoneC, packed * 0.55, mortar);
                            albedo = lerp(albedo, cob, smoothstep(0.75, 0.92, grade));
                        }
                    }
                    // Поля-смуги: G — код культури (0.25 рілля, 0.5 сходи, 0.75 стигле збіжжя, 1 сінокіс), B — напрям борозен.
                    // Між кодами (край смуги, де значення інтерполюється) — трав'яна межа.
                    half code = st.g;
                    half fldOn = step(0.12, code) * kPlan * smoothstep(0.84, 0.92, n.y);   // поле — лише на пологому (≤ ~30°): на кручі й стінки не проєктується
                    UNITY_BRANCH if (fldOn > 0.01)
                    {
                        float ang = st.b * 3.14159265;
                        float2 fd = float2(cos(ang), sin(ang));
                        float u = dot(p.xz, float2(-fd.y, fd.x));          // поперек борозен
                        float vAl = dot(p.xz, fd);                        // уздовж
                        half q4 = code * 4.0;
                        half qi = round(q4);
                        half onCode = 1.0 - smoothstep(0.12, 0.3, abs(q4 - qi));
                        half rows = 0.5 + 0.5 * sin(u * 6.2832 / 0.9);
                        half patchN = ValueNoise(float3(p.xz * 0.35, 3.1));
                        half3 soilF = lerp(_SoilDark.rgb, _SoilLight.rgb, 0.3 + rows * 0.45);
                        half3 young = lerp(soilF, grass * 1.12 + half3(0.0, 0.04, 0.0), smoothstep(0.35, 0.7, rows + (patchN - 0.5) * 0.4));
                        half3 ripe = lerp(half3(0.78, 0.66, 0.34), half3(0.92, 0.80, 0.46), rows * 0.55 + patchN * 0.45);
                        ripe = lerp(ripe, half3(0.72, 0.70, 0.50), smoothstep(0.15, 0.6, -c) * 0.5);   // холод — блідіше (жито, льон)
                        half3 hay = lerp(grass, _GrassDry.rgb, 0.35 + 0.25 * sin(vAl * 6.2832 / 3.0) + (patchN - 0.5) * 0.2);
                        half3 fc = qi < 1.5 ? soilF : (qi < 2.5 ? young : (qi < 3.5 ? ripe : hay));
                        albedo = lerp(albedo, fc * (0.92 + 0.16 * breakup), fldOn * onCode * 0.9);
                    }
                }

                // ---------- ШАР 1: стінка зрізу (шари ґрунту) ----------
                float wave = sin(p.x * 0.7 + p.z * 0.5) * 0.25 + ValueNoise(p * 0.6) * 0.4;
                float band = frac(p.y * _StrataScale + wave);
                half3 soilL = lerp(_SoilLight.rgb, _RockWarm.rgb, smoothstep(0.5, 0.8, c) * 0.6);
                half3 soilD = lerp(_SoilDark.rgb, _RockVolcanic.rgb, _World_SurfVolcanic);
                half3 soil = lerp(soilD, soilL, step(0.5, band) * 0.6 + 0.2);
                UNITY_BRANCH if (wall > 0.001)
                {
                    CORA_LAYER(Soil, tri, tc, tr, tl);
                    wall = Contrast(wall, _SoilContrast, tl, _SoilTexOn);
                    albedo = lerp(albedo, soil * tc, wall);
                    roughOut = lerp(roughOut, tr, wall);
                }

                // ---------- ШАР 2: пісок (дюни) ----------
                // Брижі — поперек вітру (як і самі дюни).
                // Частота брижів масштабується з ареною і гаситься там, де стає дрібнішою за піксель (без муару).
                float rippleF = 4.0 / pow(max(_World_ArenaSize, 4.0) / 40.0, 0.75);
                float windU = dot(p.xz, _Cora_WindDir.xy) * rippleF;
                half rippleFade = saturate(1.0 - fwidth(windU) * 0.8);
                half ripple = 0.5 + 0.5 * sin(windU + breakup * 3.0) * rippleFade;
                half3 sandCol = lerp(_SandShade.rgb, _SandColor.rgb, saturate(n.y * 0.7 + ripple * 0.3));
                sandCol = lerp(sandCol, _RockVolcanic.rgb * 0.9, saturate(_World_SurfVolcanic * 1.5));   // чорний вулканічний пісок
                // Чорні пляжі (Мадейра, Ісландія) — за сідом: лише біля води (дюни пустелі лишаються світлими).
                half blackNear = _World_BlackSand * _Cora_HasWater * (1 - smoothstep(2.0, 6.0, abs(p.y - CoraWaterLevel(p.xz))));
                sandCol = lerp(sandCol, lerp(half3(0.13, 0.12, 0.12), half3(0.22, 0.20, 0.19), ripple) * (0.9 + 0.2 * breakup), saturate(blackNear));
                // Під пісковиком — пісок теплішого, рудуватого відтінку.
                sandCol = lerp(sandCol, sandCol * half3(1.05, 0.93, 0.82), _World_CoastSandstone * (1 - blackNear));
                half sandW = saturate(sand * 1.2) * (1 - wall);
                sandW *= 1.0 - smoothstep(0.15, 0.6, humanW) * 0.92;   // дороги й стежки в пустелі лишаються видимими (утрамбований пісок)
                UNITY_BRANCH if (sandW > 0.001)
                {
                    CORA_LAYER(Sand, tri, tc, tr, tl);
                    sandW = Contrast(sandW, _SandContrast, tl, _SandTexOn);
                    albedo = lerp(albedo, sandCol * tc, sandW);
                    roughOut = lerp(roughOut, tr, sandW);
                }

                // ---------- ШАР 3: сніг (пологі місця вище снігової лінії) ----------
                half snowAmt = saturate(_World_SurfSnow + _Wx_SnowBoost);                   // погода: свіжий сніг сходить нижче
                half snowLine = WxSnowLine(_World_SurfSnow, _World_Inland, _Wx_SnowBoost);   // високогір'я — снігова лінія нижче
                half snowH = smoothstep(snowLine - 0.05, snowLine + 0.1, height01 + (breakup - 0.5) * 0.15);
                half snowS = smoothstep(lerp(0.95, 0.55, snowAmt), lerp(1.0, 0.7, snowAmt), n.y);
                // легкий сніжок на вершинах навіть узимку
                half capShift = 0.18 * _World_Inland;
                half capH = smoothstep(0.82 - capShift, 0.95 - capShift, height01)
                            * saturate(smoothstep(0.0, 0.25, -c) + _World_Inland * (1 - smoothstep(0.3, 0.6, c)));
                half snow = saturate(max(snowH * snowS * smoothstep(0.0, 0.15, snowAmt), capH * snowS)) * (1 - wall);
                // Аномалія: холодний вигляд на дюнах і застиглій лаві — сніг лягає й на них (форма пустелі лишається).
                snow = max(snow, saturate(max(sand * 1.3, lava)) * smoothstep(0.55, 0.8, n.y) * _World_SurfSnow * (1 - wall));
                // Чорний пляж у холоді: сніг лягає плямами, біля самої води (прибій) — майже немає; звичайний пісок сніг накриває.
                half washed = 1 - smoothstep(0.3, 1.5, abs(p.y - CoraWaterLevel(p.xz)));
                snow *= 1 - saturate(blackNear * sandW * lerp(0.45, 0.8, breakup) + blackNear * sandW * washed * 0.3);
                // Печера: шару снігу немає (лише біля входу й під шахтою), лід — плямами й небагато.
                UNITY_BRANCH if (i.surface.w > 0.5)
                {
                    half caveSnow = CoraCaveSnowK(p);
                    snow *= caveSnow;
                    ice *= lerp(0.45 * smoothstep(0.4, 0.7, breakup + 0.15), 1.0, caveSnow);
                }
                UNITY_BRANCH if (snow > 0.001)
                {
                    CORA_LAYER(Snow, tri, tc, tr, tl);
                    snow = Contrast(snow, _SnowContrast, tl, _SnowTexOn);
                    albedo = lerp(albedo, _SnowColor.rgb * tc, snow);
                    roughOut = lerp(roughOut, tr, snow);
                }

                // ---------- ШАР 3б: замети біля будівель (сніг / пісок, рельєф уже піднятий тераформом) ----------
                UNITY_BRANCH if (st2.b * kPlan > 0.02)
                {
                    half3 driftCol = lerp(sandCol, _SnowColor.rgb, st2.a);
                    half dr = smoothstep(0.1, 0.5, st2.b * kPlan + (breakup - 0.5) * 0.15);
                    albedo = lerp(albedo, driftCol, dr);
                    roughOut = lerp(roughOut, lerp(_SandRoughness, _SnowRoughness, st2.a), dr);
                }

                // ---------- ШАР 4: лід (поверхня й розріз) ----------
                half crack = 1.0 - smoothstep(0.02, 0.06, abs(ValueNoise(p * 0.5) - 0.5));   // тріщини-тріщинки
                half3 iceCol = lerp(_IceDeep.rgb, _IceColor.rgb, saturate(n.y * 0.6 + 0.4 - wall * 0.35 + breakup * 0.15));
                iceCol = lerp(iceCol, _IceDeep.rgb, crack * 0.5 * (1 - wall));
                // Аномалія: теплий вигляд — справжній лід «тане»: темніший мокрий синій лід, калюжки талої води.
                iceCol = lerp(iceCol, _IceDeep.rgb * 0.7 + _UnderwaterTint.rgb * 0.2, _World_SurfWarm * 0.6);
                UNITY_BRANCH if (ice > 0.001)
                {
                    CORA_LAYER(Ice, tri, tc, tr, tl);
                    ice = Contrast(ice, _IceContrast, tl, _IceTexOn);
                    albedo = lerp(albedo, iceCol * tc, ice);
                    roughOut = lerp(roughOut, tr, ice);
                }

                // ---------- ШАР 5: калюжі (невисока вологість; у холоді — замерзлі) ----------
                half blob = ValueNoise(p * 0.45) + ValueNoise(p * 1.7) * 0.25;
                // Погода: дощ (накопичення за повзунком) — калюж більше, вони більші й лежать вище по схилу.
                half pudW = _Wx_Puddle;
                half puddle = saturate(_World_SurfPuddles + pudW) * smoothstep(0.62 - 0.12 * pudW, 0.74 - 0.1 * pudW, blob) * smoothstep(0.93 - 0.03 * pudW, 0.985, n.y)
                              * (1 - smoothstep(0.3 + 0.4 * pudW, 0.65 + 0.35 * pudW, height01)) * (1 - wall) * (1 - ice) * (1 - saturate(sand * 2)) * (1 - snow)
                              * (1 - _World_SeaDry * step(p.y, CoraWaterLevel(p.xz) + 0.4) * (1 - step(0.5, i.surface.w)))   // на висохлому дні калюж немає
                              * (1 - _World_PondDry);                                                                  // аномалія висушує й калюжі
                half frozen = smoothstep(0.15, 0.45, -c);
                half3 puddleCol = lerp(albedo * 0.5 + _PuddleTint.rgb * 0.3, _IceColor.rgb, frozen);
                albedo = lerp(albedo, puddleCol, puddle);

                // ---------- ШАР 6: під водою (сама вода — окремий об'єкт Cora/Water) ----------
                // Поверхні печери (surface.w = 1) — лише під водою самої печери, а не під зовнішнім рівнем.
                float waterY = i.surface.w > 0.5 ? _Cora_CaveLakeLevel : CoraWaterLevel(p.xz);
                half underwater = step(p.y, waterY) * _Cora_HasWater;
                half depth = saturate((waterY - p.y) / max(range * 0.33, 1.0));
                // Аномалія: висохле море й озера (лише зовнішня вода, не печерна) — дно відкрите.
                half dry = _World_SeaDry * (1 - step(0.5, i.surface.w));
                albedo = lerp(albedo, _UnderwaterTint.rgb, underwater * (0.15 + 0.45 * depth) * (1 - ice) * (1 - dry));
                half wetBand = (1 - underwater) * (1 - smoothstep(0.0, 0.5, p.y - waterY)) * _Cora_HasWater;
                albedo *= 1.0 - 0.25 * wetBand * (1 - ice) * (1 - dry);                              // мокрий берег
                // Висохле дно: м'яка межа трохи вище колишньої лінії води (без різкого шва з піском берега).
                half dryMask = dry * (1 - smoothstep(-0.05, 0.35, p.y - waterY)) * _Cora_HasWater * (1 - ice);
                UNITY_BRANCH if (dryMask > 0.001)
                {
                    // Біля колишнього берега — біла соляна облямівка, далі світла потріскана глина, глибше — соляна кірка.
                    half dd = waterY - p.y;
                    float2 cellP = p.xz * 0.55;
                    float2 cf = frac(cellP) - 0.5;
                    half poly = smoothstep(0.40, 0.47, max(abs(cf.x + (ValueNoise(p * 0.9) - 0.5) * 0.3), abs(cf.y + (ValueNoise(p * 1.1 + 7.0) - 0.5) * 0.3)));
                    half rim = 1 - smoothstep(0.0, 0.9, dd);
                    half clay = smoothstep(0.4, 1.6, dd) * (1 - smoothstep(2.5, 5.0, dd));
                    half3 salt = lerp(half3(0.93, 0.92, 0.88), half3(0.84, 0.82, 0.77), breakup * 0.5);
                    half3 clayC = lerp(_SandColor.rgb * 0.82, half3(0.80, 0.74, 0.64), breakup * 0.25);
                    half3 bed = lerp(salt, clayC, clay);
                    bed = lerp(bed, half3(0.95, 0.94, 0.90), rim);
                    bed = lerp(bed, bed * 0.78, poly * saturate(n.y) * (1 - rim * 0.7));            // тріщини-полігони (світлі шви)
                    bed = lerp(bed, albedo, saturate(1 - n.y * 1.4) * 0.6);                           // схили дна — лишаються породою
                    albedo = lerp(albedo, bed, dryMask);
                    roughOut = lerp(roughOut, 0.95, dryMask);
                }

                // ---------- ШАР 7: лава (кірка) ----------
                half lavaFlow = ValueNoise(float3(p.x * 0.6, p.z * 0.6, _Time.y * 0.25));
                half crustMask = smoothstep(0.35, 0.65, lavaFlow);
                UNITY_BRANCH if (lava > 0.001)
                {
                    CORA_LAYER(Lava, tri, tc, tr, tl);
                    lava = Contrast(lava, _LavaContrast, tl, _LavaTexOn);
                    albedo = lerp(albedo, _LavaCrust.rgb * tc, lava * crustMask);
                    roughOut = lerp(roughOut, tr, lava * crustMask);
                }
                // Аномалія: холодний вигляд — застигла лава під снігом (сніг лягає поверх кірки).
                half lavaSnow = lava * smoothstep(0.55, 0.8, n.y) * smoothstep(0.2, 0.8, _World_SurfSnow);
                albedo = lerp(albedo, _SnowColor.rgb * (0.9 + 0.1 * breakup), lavaSnow);
                roughOut = lerp(roughOut, _SnowRoughness, lavaSnow);

                // ---------- ШАР 8: погода (Пакет 3, Етап 1) ----------
                // Накопичення (за повзунком): мокрість, пил, попіл, іній, роса. Видиме (за Shake): удари крапель.
                half openSky = (1 - underwater) * (1 - step(0.5, i.surface.w)) * (1 - wall);          // не під водою, не в печері
                half upF = smoothstep(0.35, 0.8, n.y);
                half wetM = _Wx_Wet * openSky * (1 - snow) * (1 - ice) * (1 - lava) * (1 - frozen * puddle);
                albedo *= 1 - wetM * lerp(0.22, 0.32, saturate(sandW + wall));                         // мокре темніше (пісок — сильніше)
                roughOut = lerp(roughOut, 0.3, wetM * 0.75);
                half dustM = _Wx_Dust * openSky * upF * (1 - snow) * (0.7 + 0.3 * breakup);
                albedo = lerp(albedo, _SandShade.rgb * (0.95 + 0.15 * breakup), dustM * 0.55);
                half ashM = _Wx_AshAcc * openSky * upF * (1 - lava * (1 - crustMask)) * (0.6 + 0.4 * breakup);
                albedo = lerp(albedo, half3(0.40, 0.39, 0.38) * (0.85 + 0.3 * breakup), ashM * 0.6);
                half frostM = _Wx_Frost * openSky * smoothstep(0.1, 0.7, n.y) * (1 - snow) * (1 - wetM) * smoothstep(0.25, 0.6, breakup + 0.2);
                albedo = lerp(albedo, half3(0.84, 0.90, 0.96), frostM * 0.6);
                roughOut = lerp(roughOut, 0.6, frostM * 0.5);
                half dewM = _Wx_Dew * openSky * upF * (1 - snow) * (1 - sandW) * (1 - rockMask * 0.7);
                albedo *= 1 - dewM * 0.08;

                // Удари крапель: лише дощ (вище снігової лінії в повітрі — пластівці, а не краплі), відкрите небо.
                half rainHere = _Wx_Precip * (1 - _Wx_SnowType) * openSky * upF;
                float2 rGrad = 0; float rFlash = 0; float rRing = 0;
                UNITY_BRANCH if (rainHere > 0.002)
                    rRing = WxRainHits(p.xz, rainHere, _World_ArenaSize, rGrad, rFlash);
                float rW = 0.022 * pow(max(_World_ArenaSize, 4.0) / 40.0, 0.75);
                float3 nP = normalize(n + float3(-rGrad.x, 0, -rGrad.y) * rW * 0.45 * puddle);        // кола на калюжах

                // Накат на пляж: гребінь дійшов до берега → смуга мокрого піску забігає вгору, потім висихає;
                // на передньому краї — тонка лінія піни. Лише біля моря (поле накату WaterReactor), на пологому.
                half swashFoam = 0;
                UNITY_BRANCH if (_Wx_ShoreParams.y > 0.5 && _Cora_HasWater > 0.5 && underwater < 0.5)
                {
                    float2 suvS = saturate(p.xz / (2.0 * _Wx_ShoreParams.x) + 0.5);
                    float4 swT = SAMPLE_TEXTURE2D_LOD(_Wx_ShoreTex, sampler_Wx_ShoreTex, suvS, 0);
                    half seaNear = WxSwellWeight(swT);
                    float hw = p.y - waterY;
                    UNITY_BRANCH if (seaNear > 0.05 && hw < 1.5 * pow(max(_World_ArenaSize, 4.0) / 40.0, 0.5))
                    {
                        float2 hit = WxShoreHit(p.xz, WxSwellX(swT), _World_ArenaSize, 0.0);
                        float kAs = WxImpactScale(_World_ArenaSize);
                        float runMax = 0.5 * (0.06 + 0.25 * _Wx_Storm) * (1.0 - 0.9 * _Wx_Calm) * kAs * saturate(hit.y * 3.0 + 0.3);
                        float front = runMax * sin(3.14159 * saturate(hit.x / 0.5));            // забігає й відкочується
                        float memory = runMax * (1.0 - hit.x) * 0.85;                           // мокрий слід висихає до наступного
                        half flatS = smoothstep(0.6, 0.85, n.y) * (1 - wall);
                        half wetS = (1 - smoothstep(max(front, memory) - 0.04 * kAs, max(front, memory), hw)) * seaNear * flatS;
                        albedo *= 1 - 0.3 * wetS;
                        roughOut = lerp(roughOut, 0.25, wetS * 0.8);
                        swashFoam = (1 - smoothstep(0.0, 0.05 * kAs, abs(hw - front))) * step(hit.x, 0.5) * seaNear * flatS
                                    * smoothstep(0.35, 0.65, breakup + 0.15);
                    }
                }

                // ---------- Світло: м'який ramp + кольорові тіні ----------
                // Зсув уздовж нормалі (пропорційно арені) — без "акне" тіней на великих аренах.
                float4 shadowCoord = TransformWorldToShadowCoord(p + n * 0.004 * max(_World_ArenaSize, 4.0));
                Light light = GetMainLight(shadowCoord);
                half ndl = dot(n, light.direction) * 0.5 + 0.5;
                half cloud = WxCloudShadow(p, _World_ArenaSize);                                          // тіні хмар
                half lit = smoothstep(0.35, 0.7, ndl) * light.shadowAttenuation * cloud;
                half3 shade = lerp(_ShadowTint.rgb, half3(1, 1, 1), lit) * light.color;
                half occlusion = lerp(1.0, ao, _AOStrength);
                half3 ambient = SampleSH(n) * 0.35;
                // Печера: сонце й небо — лише біля входу / шахти; решта — темна, рівне світло кольору клімату.
                half caveDir, caveAmb; half3 caveFill;
                CoraCaveLight(p, n, step(0.5, i.surface.w), c, m, caveDir, caveAmb, caveFill);
                shade = ((1 - _ShadowTint.rgb) * lit * caveDir + _ShadowTint.rgb * caveAmb) * light.color;
                ambient *= caveAmb;
                half3 color = albedo * (shade + ambient + caveFill) * occlusion;
                color += albedo * CoraAdditionalLights(p, n, i.positionCS) * lerp(1.0, occlusion, 0.5);   // Етап 2: точкові світильники
                // Каустика на мілкому дні (не на льоду, не на висохлому, у бурю — каламутно).
                half caus = underwater * (1 - depth * 2.5) * (1 - ice) * (1 - dry) * (1 - 0.7 * _Wx_Storm) * (1 - step(0.5, i.surface.w));
                UNITY_BRANCH if (caus > 0.01)
                    color += WxCaustics(p.xz, _World_ArenaSize) * caus * 0.45 * light.color * light.shadowAttenuation * cloud;
                color = lerp(color, half3(0.95, 0.97, 1.0) * (light.color * 0.7 + ambient), swashFoam * 0.5);

                // Відблиски: калюжі + шорсткість шарів (1 — матово, як раніше)
                float3 viewDir = GetWorldSpaceNormalizeViewDir(p);
                float3 hv = normalize(light.direction + viewDir);
                half ndh = saturate(dot(n, hv));
                half spec = pow(saturate(dot(nP, hv)), 120.0);
                color += spec * puddle * 1.5 * light.color * light.shadowAttenuation;
                // Погода: бризки дощу (світлі спалахи й кільця), блискітки інею й роси.
                color += (rFlash * (0.35 + 0.35 * _Wx_Storm) + rRing * (0.08 + 0.3 * puddle)) * (light.color * 0.6 + ambient);
                half glint = step(0.93, Hash13(floor(p * 9.0 / pow(max(_World_ArenaSize, 4.0) / 40.0, 0.5)))) * pow(ndh, 24.0);
                color += glint * (frostM * 1.2 + dewM * 0.9) * light.color * light.shadowAttenuation;
                half gloss = 1.0 - roughOut;
                half layerSpec = pow(ndh, exp2(lerp(2.0, 10.0, gloss))) * gloss * gloss * 1.2;
                color += layerSpec * light.color * light.shadowAttenuation * smoothstep(0.35, 0.7, ndl);

                // ---------- Емісія лави (світиться і в тіні) ----------
                half glow = lava * (1 - crustMask * 0.85) * (0.75 + 0.25 * sin(_Time.y * 2.0 + breakup * 6.0));
                glow *= 1 - smoothstep(0.1, 0.8, _World_SurfSnow);   // аномалія: холодний вигляд — лава застигла, не світиться
                color += _LavaGlow.rgb * glow;

                // Край розчинення — у серпанку (світлий, під колір неба).
                float voidA = max(WxVoidCave(), WxVoidIsle());
                UNITY_BRANCH if (voidA > 0.0)
                {
                    half3 mist = lerp(half3(0.86, 0.9, 0.95), WxSky(float3(n.x, abs(n.y) + 0.2, n.z)), 0.4) * WxLightTint() * 1.1;
                    color = lerp(color, mist, (1.0 - voidEdge) * 0.75 * saturate(voidA * 3.0));
                }

                return half4(color, 1);
            }
            ENDHLSL
        }

        // Тіні та глибина (туман, DOF, вода) — свої проходи з тим самим зсувом вершин (сніговий шар погоди).
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            struct AttributesS { float4 positionOS : POSITION; float3 normalOS : NORMAL; half4 color : COLOR; float4 uv1 : TEXCOORD1; };
            struct VaryingsS { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; half2 mk : TEXCOORD2; };
            VaryingsS vertShadow(AttributesS v)
            {
                VaryingsS o;
                float3 nws = TransformObjectToWorldNormal(v.normalOS);
                float3 ws = CoraTerrainDisplace(TransformObjectToWorld(v.positionOS.xyz), nws, v.color.g);
                float4 cs = TransformWorldToHClip(ApplyShadowBias(ws, nws, _LightDirection));
                #if UNITY_REVERSED_Z
                    cs.z = min(cs.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    cs.z = max(cs.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                o.positionCS = cs; o.positionWS = ws; o.normalWS = nws; o.mk = half2(v.color.a, v.uv1.w);
                return o;
            }
            half4 fragShadow(VaryingsS i) : SV_Target
            {
                float e;
                clip(CoraVoidKeep(i.positionWS, normalize(i.normalWS), i.mk.x, i.mk.y, i.positionCS.xy, e));   // розчинене не кидає тінь
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            struct AttributesD { float4 positionOS : POSITION; float3 normalOS : NORMAL; half4 color : COLOR; float4 uv1 : TEXCOORD1; };
            struct VaryingsD { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; half2 mk : TEXCOORD2; };
            VaryingsD vertDepth(AttributesD v)
            {
                VaryingsD o;
                float3 nws = TransformObjectToWorldNormal(v.normalOS);
                float3 ws = CoraTerrainDisplace(TransformObjectToWorld(v.positionOS.xyz), nws, v.color.g);
                o.positionCS = TransformWorldToHClip(ws); o.positionWS = ws; o.normalWS = nws; o.mk = half2(v.color.a, v.uv1.w);
                return o;
            }
            half4 fragDepth(VaryingsD i) : SV_Target
            {
                float e;
                clip(CoraVoidKeep(i.positionWS, normalize(i.normalWS), i.mk.x, i.mk.y, i.positionCS.xy, e));   // туман / DOF не бачать розчиненого
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma vertex vertDN
            #pragma fragment fragDN
            struct AttributesDN { float4 positionOS : POSITION; float3 normalOS : NORMAL; half4 color : COLOR; float4 uv1 : TEXCOORD1; };
            struct VaryingsDN { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; float3 positionWS : TEXCOORD1; half2 mk : TEXCOORD2; };
            VaryingsDN vertDN(AttributesDN v)
            {
                VaryingsDN o;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                float3 ws = CoraTerrainDisplace(TransformObjectToWorld(v.positionOS.xyz), o.normalWS, v.color.g);
                o.positionCS = TransformWorldToHClip(ws); o.positionWS = ws; o.mk = half2(v.color.a, v.uv1.w);
                return o;
            }
            half4 fragDN(VaryingsDN i) : SV_Target
            {
                float e;
                clip(CoraVoidKeep(i.positionWS, normalize(i.normalWS), i.mk.x, i.mk.y, i.positionCS.xy, e));
                return half4(normalize(i.normalWS), 0);
            }
            ENDHLSL
        }
    }
}

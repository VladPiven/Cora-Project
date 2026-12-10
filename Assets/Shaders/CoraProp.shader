// Шейдер моделей Cora (природа, каміння, будівлі, дрібні об'єкти, заглушки).
// Колір = атлас × тон за кліматом (лише там, де маска атласу R = 1 і, якщо є, poly paint R = 1).
// Тон рахується від _World_Climate / _World_Humidity за групою моделі (_ToneGroup, задає код через MaterialPropertyBlock):
//   1 листя · 2 хвоя · 3 трава · 4 тропіки · 5 кактуси · 6 суха деревина · 7 корали · 8 каміння (шар Rock палітри)
//   9 стіни (резерв) · 10 лід (окремий матеріал: блиск і світлий край) · 11 ґрунт (термітник)
//   12 мармур великих руїн (окремий матеріал: власна текстура без тону стилю, прожилки, мох знизу вгору за Pop). 0 — без тону.
// Маска атласу: R — тінт, B — емісія (вікна). Світло: B × _EmissionColor × _EmissionStrength × _LightsOn (об'єкт) × _Cora_NightFactor (глобально).
// Тонування відносне: tone / reference. Коли клімат «помірний» і тон = reference, атлас лишається як є.
// Також: гойдання від вітру, сніг на верхніх гранях, «засипання» низу ґрунтом, підводний відтінок.
// Підтримує GPU instancing (RenderMeshInstanced) і звичайні MeshRenderer.
Shader "Cora/Prop"
{
    Properties
    {
        [Header(Textures)]
        _MainTex ("Atlas (diffuse)", 2D) = "white" {}
        _MaskTex ("Atlas mask (R = tint, B = emission)", 2D) = "white" {}
        _BaseColor ("Base color", Color) = (1, 1, 1, 1)

        [Header(Tint reference (average colour of atlas regions))]
        _LeafReference ("Leaves in atlas", Color) = (0.29, 0.63, 0.20, 1)
        _GrassReference ("Grass in atlas", Color) = (0.55, 0.72, 0.47, 1)

        [Header(Leaves)]
        _LeafTemperate ("Temperate", Color) = (0.29, 0.63, 0.20, 1)
        _LeafCold ("Cold / autumn", Color) = (0.55, 0.50, 0.22, 1)
        _LeafDry ("Dry", Color) = (0.58, 0.58, 0.28, 1)
        _LeafTropic ("Tropic", Color) = (0.20, 0.66, 0.24, 1)

        [Header(Conifer)]
        _ConiferTemperate ("Temperate", Color) = (0.18, 0.44, 0.22, 1)
        _ConiferCold ("Cold", Color) = (0.16, 0.34, 0.28, 1)

        [Header(Grass (same names as SurfacePalette))]
        _GrassTemperate ("Temperate", Color) = (0.50, 0.70, 0.38, 1)
        _GrassCold ("Cold / Tundra", Color) = (0.58, 0.60, 0.44, 1)
        _GrassTropic ("Tropic", Color) = (0.30, 0.64, 0.33, 1)
        _GrassDry ("Dry / Savanna", Color) = (0.80, 0.72, 0.44, 1)

        [Header(Other groups)]
        _Succulent ("Cactus", Color) = (0.34, 0.56, 0.42, 1)
        _DeadWood ("Dead wood", Color) = (0.66, 0.62, 0.56, 1)
        _BurnColor ("Burnt", Color) = (0.12, 0.10, 0.10, 1)
        _CoralA ("Coral A", Color) = (0.95, 0.45, 0.45, 1)
        _CoralB ("Coral B", Color) = (0.98, 0.72, 0.30, 1)
        _CoralC ("Coral C", Color) = (0.75, 0.40, 0.85, 1)
        _CoralD ("Coral D", Color) = (0.40, 0.75, 0.85, 1)

        [Header(Palette (SurfacePaletteApplier fills these))]
        _RockColor ("Rock", Color) = (0.64, 0.60, 0.56, 1)
        _RockWarm ("Rock (desert)", Color) = (0.78, 0.55, 0.40, 1)
        _RockVolcanic ("Rock (volcanic)", Color) = (0.24, 0.22, 0.24, 1)
        [NoScaleOffset] _RockTex ("Rock diffuse", 2D) = "white" {}
        [HideInInspector] _RockTexOn ("Rock has texture", Float) = 0
        _RockTile ("Rock tile size, m", Float) = 6
        _SoilLight ("Soil light", Color) = (0.58, 0.43, 0.31, 1)
        _SoilDark ("Soil dark", Color) = (0.38, 0.28, 0.22, 1)
        _SandColor ("Sand", Color) = (0.92, 0.78, 0.52, 1)
        _SnowColor ("Snow", Color) = (0.95, 0.97, 1.0, 1)
        _IceColor ("Ice", Color) = (0.70, 0.88, 0.96, 1)
        _IceDeep ("Ice deep", Color) = (0.36, 0.62, 0.84, 1)
        _UnderwaterTint ("Underwater tint", Color) = (0.20, 0.45, 0.55, 1)
        _ShadowTint ("Shadow tint", Color) = (0.42, 0.40, 0.58, 1)

        [Header(Emission from mask B for windows)]
        [HDR] _EmissionColor ("Emission colour", Color) = (1.0, 0.78, 0.45, 1)
        _EmissionStrength ("Emission strength (0 = off for this material)", Float) = 0

        [Header(Marble group)]
        _MarbleVein ("Vein colour", Color) = (0.58, 0.58, 0.64, 1)
        _MarbleVeins ("Procedural veins", Range(0, 1)) = 0.6
        _MarbleScale ("Vein scale, m", Float) = 1.6
        _MossColor ("Moss", Color) = (0.30, 0.42, 0.18, 1)
        _MossAmount ("Moss amount", Range(0, 2)) = 1

        [Header(Ice group)]
        _IceRim ("Ice rim light", Range(0, 2)) = 0.8
        _IceGloss ("Ice gloss", Range(0, 1)) = 0.8

        [Header(Per model (set from code))]
        _LightsOn ("Lights on (windows)", Float) = 1
        [HideInInspector] _CrystalTint ("Crystal: emission colour from the climate of the look", Float) = 0
        _ToneGroup ("Tone group", Float) = 0
        _PropHeight ("Model height, m", Float) = 1
        _WindAmount ("Wind", Range(0, 1)) = 0
        _HasVertexMask ("Vertex colour R = tint mask", Float) = 0
        _VertexAlbedo ("Vertex colour = albedo (placeholders)", Float) = 0
        _Burial ("Burial height, m", Float) = 0.15
        _SnowCover ("Snow on top", Range(0, 1)) = 1
        _Moss ("Moss weight (ruins; marble = 1)", Float) = 0
        _Floats ("Floats on water (boats)", Float) = 0
        _Icicle ("Icicle (length from weather)", Float) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "CoraWeather.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _MainTex_ST;
        half4 _BaseColor;
        half4 _LeafReference, _GrassReference;
        half4 _LeafTemperate, _LeafCold, _LeafDry, _LeafTropic;
        half4 _ConiferTemperate, _ConiferCold;
        half4 _GrassTemperate, _GrassCold, _GrassTropic, _GrassDry;
        half4 _Succulent, _DeadWood, _BurnColor, _CoralA, _CoralB, _CoralC, _CoralD;
        half4 _RockColor, _RockWarm, _RockVolcanic;
        float _RockTexOn, _RockTile;
        half4 _SoilLight, _SoilDark, _SandColor, _SnowColor, _IceColor, _IceDeep, _UnderwaterTint, _ShadowTint;
        float _ToneGroup, _PropHeight, _WindAmount, _HasVertexMask, _VertexAlbedo, _Burial, _SnowCover;
        half4 _EmissionColor;
        float _EmissionStrength, _LightsOn, _CrystalTint;
        half4 _MarbleVein, _MossColor;
        float _MarbleVeins, _MarbleScale, _MossAmount, _Moss;
        float _IceRim, _IceGloss;
        float _Floats, _Icicle;
    CBUFFER_END

    TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
    TEXTURE2D(_MaskTex); SAMPLER(sampler_MaskTex);
    TEXTURE2D(_RockTex); SAMPLER(sampler_RockTex);

    float _World_Climate, _World_Humidity, _World_ProcSnow, _World_ProcAeolian, _World_ProcVolcanic, _World_ArenaSize;
    // Аномалія: тон, сніг, пісок і обвуглення — від ВИГЛЯДУ світу.
    float _World_SurfClimate, _World_SurfHumidity, _World_SurfSnow, _World_SurfAeolian, _World_SurfVolcanic;
    float _World_Population, _World_Nature;
    float _Cora_NightFactor;   // множник світла у вікнах (етап 3: ніч / печера)
    float _Cora_WaterLevel, _Cora_HasWater, _Cora_WindStrength;   // _Cora_WindStrength — від WeatherDirector
    float _Cora_TerrainMin, _Cora_TerrainMax, _World_Inland;
    float _World_SeaDry;   // аномалія: висохла вода — без підводного відтінку
    float4 _Cora_WindDir;

    TEXTURE2D(_Cora_WaterMap); SAMPLER(sampler_Cora_WaterMap);
    float4 _Cora_WaterMapParams;   // x — половина сторони арени, y — 1: карта активна (є річка з похилою водою)
    float _Cora_CaveLakeLevel;     // рівень води в печері; -1e6 — печера суха
    float4 _Cora_CaveBound;        // xyz — центр обмежувальної сфери печери, w — радіус (0 — печери немає)
    float _Cora_CaveCeilY;         // склепіння зали: нижче — модель у печері
    // Рівень води в точці: море/озеро — один рівень, у річці каньйону — вищий, з карти.
    float CoraWaterLevel(float2 xz)
    {
        if (_Cora_WaterMapParams.y < 0.5) return _Cora_WaterLevel + _Wx_Rise;   // + підйом води від дощу (погода)
        float2 uv = saturate(xz / (2.0 * _Cora_WaterMapParams.x) + 0.5);
        return SAMPLE_TEXTURE2D_LOD(_Cora_WaterMap, sampler_Cora_WaterMap, uv, 0).r + _Wx_Rise;
    }

    float3 PropOrigin() { return GetObjectToWorldMatrix()._m03_m13_m23; }
    float PropScaleY() { return length(GetObjectToWorldMatrix()._m01_m11_m21); }

    // Розчинення при Verticality → ±1 разом із поверхнею, на якій стоїть модель: V → −1 — усе поза печерою;
    // V → +1 — усе на землі (не на острові: висота над картою землі без островів _Wx_Ground > 1.2 м — це острів).
    TEXTURE2D(_Wx_Ground); SAMPLER(sampler_Wx_Ground);
    float4 _Wx_GroundParams;   // x — половина сторони арени, y — 1: карта є
    float PropVoidKeep(float3 p, float2 px)
    {
        float caveAmt = WxVoidCave(), isleAmt = WxVoidIsle();
        if (caveAmt + isleAmt < 1e-4) return 1.0;
        float3 o = PropOrigin();
        float nz = 0.6 * WxNoise2(p.xz * 0.9 + p.y * 0.37) + 0.25 * WxNoise2(p.xz * 2.7 - p.y * 1.3) + 0.15 * WxIGN(px);
        float thr = 0.0;
        if (caveAmt > 0.0)
        {
            float3 cd = o - _Cora_CaveBound.xyz;
            bool inCave = _Cora_CaveBound.w > 0.0 && dot(cd, cd) < _Cora_CaveBound.w * _Cora_CaveBound.w && o.y < _Cora_CaveCeilY;
            if (!inCave)
            {
                float rc = _Cora_CaveBound.w > 0.0 ? length(cd) / _Cora_CaveBound.w : 3.0;
                thr = max(thr, caveAmt * 1.3 - 0.3 * (1.0 - saturate((rc - 0.8) / 2.0)));
            }
        }
        if (isleAmt > 0.0 && _Wx_GroundParams.y > 0.5)
        {
            float2 uv = saturate(o.xz / (2.0 * max(_Wx_GroundParams.x, 1.0)) + 0.5);
            float g = SAMPLE_TEXTURE2D_LOD(_Wx_Ground, sampler_Wx_Ground, uv, 0).r;
            if (o.y < g + 1.2)
            {
                float range = max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5);
                float low = saturate((_Cora_TerrainMax - o.y) / (range * 1.5));
                thr = max(thr, isleAmt * 1.3 - 0.3 * (1.0 - low));
            }
        }
        return nz - thr;
    }

    float Hash12(float2 p)
    {
        float3 p3 = frac(float3(p.xyx) * 0.1031);
        p3 += dot(p3, p3.yzx + 33.33);
        return frac((p3.x + p3.y) * p3.z);
    }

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
        float n000 = Hash13(i),                   n100 = Hash13(i + float3(1, 0, 0));
        float n010 = Hash13(i + float3(0, 1, 0)), n110 = Hash13(i + float3(1, 1, 0));
        float n001 = Hash13(i + float3(0, 0, 1)), n101 = Hash13(i + float3(1, 0, 1));
        float n011 = Hash13(i + float3(0, 1, 1)), n111 = Hash13(i + float3(1, 1, 1));
        return lerp(lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y),
                    lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y), f.z);
    }

    // Гойдання від вітру: що вище над (або нижче під) pivot — то більше.
    float3 ApplyWind(float3 positionWS)
    {
        UNITY_BRANCH if (_WindAmount <= 0.0001) return positionWS;
        float3 origin = PropOrigin();
        float height = max(_PropHeight * PropScaleY(), 0.1);
        float h01 = saturate(abs(positionWS.y - origin.y) / height);
        // Пориви: смуги сильнішого вітру біжать по полю (шум за накопиченим шляхом вітру) — трава гнеться «хвилею».
        float2 gw = dot(_Cora_WindDir.xy, _Cora_WindDir.xy) > 1e-4 ? normalize(_Cora_WindDir.xy) : float2(1, 0);
        float gk = pow(max(_World_ArenaSize, 4.0) / 40.0, 0.6);
        float gustF = smoothstep(0.35, 0.8, WxNoise2((origin.xz - gw * _Wx_WindRun * 5.0 * gk) / (6.0 * gk)));
        float strength = _WindAmount * (0.6 + _Cora_WindStrength * (0.55 + 0.9 * gustF));
        UNITY_BRANCH if (strength <= 0.0001) return positionWS;
        float2 dir = _Cora_WindDir.xy;
        dir = dot(dir, dir) > 1e-4 ? normalize(dir) : float2(1, 0);
        float phase = dot(origin.xz, float2(0.37, 0.71));
        float t = _Time.y;
        float gust = sin(t * 1.3 + phase) * 0.6 + sin(t * 2.9 + phase * 1.7) * 0.3;
        float bend = h01 * h01 * strength * 0.05 * height;
        positionWS.xz += dir * bend * (0.6 + 0.4 * gust) + float2(-dir.y, dir.x) * bend * 0.25 * sin(t * 3.7 + phase * 2.3);
        return positionWS;
    }
    // Погода: човен на воді (півот на ватерлінії) іде по тих самих хвилях, що й вода (CoraWeather.hlsl: шумові хвилі +
    // накат): піднімається й опускається за висотою хвилі під собою й нахиляється за її схилом (носом / бортом),
    // плюс підйом води від дощу. Човни на березі (півот не на рівні води) — нерухомі.
    float3 ApplyFloat(float3 ws)
    {
        UNITY_BRANCH if (_Floats < 0.5) return ws;
        float3 o = PropOrigin();
        float baseLevel = CoraWaterLevel(o.xz) - _Wx_Rise;
        if (abs(o.y - baseLevel) > 0.15) return ws;   // півот не на ватерлінії — човен на березі
        float arena = _World_ArenaSize;
        float L = clamp(1.2 * PropScaleY(), 0.6, 3.0);   // пів корпусу — база для схилу
        float h0 = WxWaterWave(o.xz, arena);
        float hx = WxWaterWave(o.xz + float2(L, 0), arena) - WxWaterWave(o.xz - float2(L, 0), arena);
        float hz = WxWaterWave(o.xz + float2(0, L), arena) - WxWaterWave(o.xz - float2(0, L), arena);
        float2 slope = float2(hx, hz) / (2.0 * L);
        float2 dxz = ws.xz - o.xz;
        ws.y += _Wx_Rise + h0 + dot(dxz, slope);   // нахил — зсув по висоті за схилом хвилі (мале кутове наближення)
        return ws;
    }

    // Бурулька: модель тягнеться вниз від півота — довжину задає погода.
    float3 PropLocal(float3 posOS)
    {
        if (_Icicle > 0.5) posOS.y *= max(_Wx_Icicle, 0.001);
        return posOS;
    }

    // Улоговина біля бровки водоспаду: модель опускається разом із рельєфом (зсув за її півотом — без деформації).
    float3 ApplyNotch(float3 ws)
    {
        UNITY_BRANCH if (_Cora_NotchCount > 0.5) ws.y -= CoraNotch(PropOrigin());
        return ws;
    }
    float3 PropWorld(float3 posOS) { return ApplyNotch(ApplyFloat(ApplyWind(TransformObjectToWorld(PropLocal(posOS))))); }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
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
                float2 uv         : TEXCOORD0;
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float2 uv         : TEXCOORD2;
                float4 origin     : TEXCOORD3;   // xyz — pivot екземпляра, w — масштаб
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                float3 positionWS = PropWorld(v.positionOS.xyz);
                o.positionWS = positionWS;
                o.positionCS = TransformWorldToHClip(positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.origin = float4(PropOrigin(), PropScaleY());
                o.color = v.color;
                return o;
            }

            half3 BiomeTone(half3 temperate, half3 cold, half3 tropic, half3 dry, half dryMul)
            {
                float c = _World_SurfClimate, m = _World_SurfHumidity;
                half coldW = smoothstep(0.15, 0.6, -c);
                half hotW = smoothstep(0.15, 0.55, c);
                half wet = saturate(0.5 + 0.5 * m);
                half dryW = saturate(smoothstep(0.1, 0.8, -m) + smoothstep(0.5, 0.8, c) * 0.7 * (1 - smoothstep(0.0, 0.2, m)));
                half3 col = temperate;
                col = lerp(col, cold, coldW);
                col = lerp(col, tropic, hotW * wet);
                col = lerp(col, dry, saturate(dryW * dryMul));
                return col;
            }

            half3 RockAlbedo(float3 p, float3 n, half3 tex)
            {
                float c = _World_SurfClimate;
                half3 rock = lerp(_RockColor.rgb, _RockWarm.rgb, smoothstep(0.45, 0.8, c));
                rock = lerp(rock, _RockVolcanic.rgb, _World_SurfVolcanic);
                half texLum = dot(tex, half3(0.299, 0.587, 0.114));
                rock *= 0.75 + 0.5 * texLum;
                UNITY_BRANCH if (_RockTexOn > 0.5)
                {
                    float tileMul = pow(max(_World_ArenaSize, 4.0) / 40.0, 0.75);
                    float k = 1.0 / (max(_RockTile, 0.05) * tileMul);
                    float3 w = pow(abs(n), 4.0);
                    w /= (w.x + w.y + w.z);
                    half3 t = SAMPLE_TEXTURE2D(_RockTex, sampler_RockTex, p.zy * k).rgb * w.x
                            + SAMPLE_TEXTURE2D(_RockTex, sampler_RockTex, p.xz * k).rgb * w.y
                            + SAMPLE_TEXTURE2D(_RockTex, sampler_RockTex, p.xy * k).rgb * w.z;
                    rock *= t;
                }
                return rock;
            }

            half4 frag(Varyings i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);

                float3 p = i.positionWS;
                clip(PropVoidKeep(p, i.positionCS.xy));                 // Verticality → ±1: зникає разом із поверхнею
                float3 n = normalize(i.normalWS) * IS_FRONT_VFACE(face, 1.0, -1.0);
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * _BaseColor;
                half3 albedo = tex.rgb;
                if (_VertexAlbedo > 0.5) albedo *= i.color.rgb;

                half4 mask4 = SAMPLE_TEXTURE2D(_MaskTex, sampler_MaskTex, i.uv);
                half mask = mask4.r;
                half emissionMask = mask4.b;
                if (_HasVertexMask > 0.5) mask *= i.color.r;

                int group = (int)(_ToneGroup + 0.5);
                half h = Hash12(i.origin.xz * 1.37 + 11.0);
                half lum = dot(albedo, half3(0.299, 0.587, 0.114));

                // ---------- Тон за кліматом ----------
                if (group == 1 || group == 2 || group == 3 || group == 4 || group == 5)
                {
                    half3 tone; half3 refc = _LeafReference.rgb;
                    if (group == 1) tone = BiomeTone(_LeafTemperate.rgb, _LeafCold.rgb, _LeafTropic.rgb, _LeafDry.rgb, 1.0);
                    else if (group == 2) tone = BiomeTone(_ConiferTemperate.rgb, _ConiferCold.rgb, _ConiferTemperate.rgb, _LeafDry.rgb, 0.35);
                    else if (group == 3) { tone = BiomeTone(_GrassTemperate.rgb, _GrassCold.rgb, _GrassTropic.rgb, _GrassDry.rgb, 1.25); refc = _GrassReference.rgb; }
                    else if (group == 4) tone = lerp(_LeafTropic.rgb, _LeafDry.rgb, smoothstep(0.0, -0.7, _World_SurfHumidity) * 0.6);
                    else tone = _Succulent.rgb;
                    // Невелика варіація відтінку між екземплярами.
                    tone *= 0.9 + 0.2 * h;
                    half3 tinted = albedo * tone / max(refc, 0.04);
                    albedo = lerp(albedo, tinted, saturate(mask));
                    // Біля лави листя вигоряє.
                    albedo = lerp(albedo, _BurnColor.rgb * (0.6 + lum), saturate(_World_SurfVolcanic * 0.8) * mask);
                }
                else if (group == 6)
                {
                    half3 dead = lum * _DeadWood.rgb * 1.9;
                    albedo = lerp(albedo, dead, 0.65);
                    albedo = lerp(albedo, _BurnColor.rgb * (0.7 + lum), saturate(_World_SurfVolcanic * 1.2));
                }
                else if (group == 7)
                {
                    half3 coral = h < 0.25 ? _CoralA.rgb : h < 0.5 ? _CoralB.rgb : h < 0.75 ? _CoralC.rgb : _CoralD.rgb;
                    albedo = lerp(albedo, lum * coral * 2.2, 0.85);
                }
                else if (group == 8)
                {
                    albedo = RockAlbedo(p, n, albedo);
                }
                else if (group == 10)
                {
                    albedo = lerp(_IceDeep.rgb, _IceColor.rgb, saturate(n.y * 0.6 + 0.4)) * (0.85 + 0.3 * lum);
                }
                else if (group == 11)
                {
                    half3 earth = lerp(_SoilLight.rgb, _RockWarm.rgb, smoothstep(0.4, 0.8, _World_SurfClimate));
                    albedo = earth * (0.7 + 0.6 * lum);
                }
                else if (group == 12)
                {
                    // Мармур: текстура матеріалу як є (без тону стилю); на білому — процедурні прожилки.
                    float3 q = p / max(_MarbleScale, 0.05);
                    float warp = ValueNoise(q * 0.9) * 0.65 + ValueNoise(q * 2.3) * 0.35;
                    float v = sin((q.x * 0.8 + q.y * 1.35 + q.z * 0.55) * 3.1 + warp * 7.0);
                    half vein = pow(saturate(1.0 - abs(v)), 10.0) + pow(saturate(1.0 - abs(sin(q.x * 2.1 - q.z * 1.7 + warp * 11.0))), 24.0) * 0.5;
                    albedo = lerp(albedo, albedo * _MarbleVein.rgb, saturate(vein) * _MarbleVeins);
                    albedo *= 0.96 + 0.08 * h;

                }
                albedo *= 0.92 + 0.16 * Hash12(i.origin.xz * 3.1 + 5.0);

                // ---------- Мох на руїнах (мармур — завжди, звичайні руїни й покинуті хати — за _Moss) ----------
                // Знизу вгору: що ближче Population до −1 (давно покинуто), волога й буйна природа — то вище;
                // з тіньового (вологого) боку — вище, ніж з сонячного.
                float mossW = group == 12 ? 0.6 : _Moss;   // мармур — теж ×0.6 (як PropDefaults.MossScale)
                UNITY_BRANCH if (mossW > 0.001)
                {
                    float popMoss = saturate(-_World_Population * 1.25 - 0.05);
                    float wet = saturate(0.5 + 0.5 * _World_SurfHumidity);
                    float lush = saturate(0.5 + 0.5 * _World_Nature);
                    float amount = saturate(popMoss * (0.55 + 0.45 * wet) * (0.6 + 0.6 * lush) * _MossAmount * mossW);
                    UNITY_BRANCH if (amount > 0.001)
                    {
                        float height = max(_PropHeight * i.origin.w, 0.1);
                        float hy = saturate((p.y - i.origin.y) / height);
                        float2 sunXZ = _MainLightPosition.xz;
                        float2 shadeDir = dot(sunXZ, sunXZ) > 1e-4 ? -normalize(sunXZ) : float2(0.0, 1.0);
                        half shady = saturate(dot(n.xz, shadeDir));                    // бік, куди не дивиться сонце
                        float edge = amount * 1.05 + (ValueNoise(p * 1.7) - 0.5) * 0.3 + saturate(n.y) * 0.3 * amount + shady * 0.35 * amount;
                        half moss = (1.0 - smoothstep(edge - 0.12, edge, hy)) * smoothstep(0.0, 0.05, amount);
                        half3 leaf = BiomeTone(_LeafTemperate.rgb, _LeafCold.rgb, _LeafTropic.rgb, _LeafDry.rgb, 1.0);
                        half3 mossCol = lerp(_MossColor.rgb, leaf * 0.6, 0.4) * (0.75 + 0.5 * ValueNoise(p * 4.0));
                        albedo = lerp(albedo, mossCol, moss);
                    }
                }

                // ---------- «Засипання» низу ґрунтом ----------
                float wy = p.y - i.origin.y;
                UNITY_BRANCH if (_Burial > 0.001)
                {
                    half bury = (1.0 - smoothstep(0.0, _Burial * i.origin.w, wy)) * step(-0.5 * i.origin.w, wy);
                    half3 ground = lerp(_SoilDark.rgb, _SandColor.rgb, saturate(_World_SurfAeolian * 1.5));
                    ground = lerp(ground, _SnowColor.rgb, smoothstep(0.2, 0.6, _World_SurfSnow));
                    albedo = lerp(albedo, ground, bury * 0.7);
                }

                // ---------- Сніг на верхніх гранях ----------
                // Погода: свіжий сніг (накопичення) — вище снігової лінії шапки більші й лягають і на похилі грані.
                float h01 = saturate((p.y - _Cora_TerrainMin) / max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5));
                half fresh = _Wx_SnowAcc * WxSnowAt(h01, _World_SurfSnow, _World_Inland, _Wx_SnowBoost);
                half snow = smoothstep(0.45 - 0.2 * fresh, 0.85 - 0.25 * fresh, n.y) * saturate(smoothstep(0.1, 0.5, _World_SurfSnow) + fresh) * _SnowCover;
                // Модель у печері (усередині її сфери й нижче склепіння) — лише під водою самої печери.
                float3 cd = p - _Cora_CaveBound.xyz;
                bool inCave = _Cora_CaveBound.w > 0.0 && dot(cd, cd) < _Cora_CaveBound.w * _Cora_CaveBound.w && p.y < _Cora_CaveCeilY;
                float waterY = inCave ? _Cora_CaveLakeLevel : CoraWaterLevel(p.xz);
                snow *= 1.0 - step(p.y, waterY) * _Cora_HasWater * (inCave ? 1.0 : 1.0 - _World_SeaDry);
                // Печера: снігу на моделях немає — лише біля входу й під шахтою (куди задуває з поверхні).
                UNITY_BRANCH if (inCave)
                {
                    half sdS, saS;
                    CoraCaveSky(p, sdS, saS);
                    snow *= smoothstep(0.5, 0.95, sdS) * (1.0 - WxVoidCave());
                }
                albedo = lerp(albedo, _SnowColor.rgb, snow * 0.85);

                // ---------- Під водою ----------
                half underwater = step(p.y, waterY) * _Cora_HasWater;
                underwater *= inCave ? 1.0 : 1.0 - _World_SeaDry;
                half depth = saturate((waterY - p.y) / 6.0);
                albedo = lerp(albedo, _UnderwaterTint.rgb, underwater * (0.15 + 0.45 * depth));

                // ---------- Погода (Пакет 3, Етап 1) ----------
                half openSky = (1.0 - underwater) * (inCave ? 0.0 : 1.0);
                half upF = smoothstep(0.35, 0.8, n.y);
                half wetM = _Wx_Wet * openSky * (1.0 - snow) * (group == 10 ? 0.0 : 1.0);
                albedo *= 1.0 - wetM * 0.25;
                half dustM = _Wx_Dust * openSky * upF * (1.0 - snow);
                albedo = lerp(albedo, _SandColor.rgb * 0.85, dustM * 0.5);
                half ashM = _Wx_AshAcc * openSky * upF * (1.0 - snow);
                albedo = lerp(albedo, half3(0.40, 0.39, 0.38), ashM * 0.55);
                half frostM = _Wx_Frost * openSky * smoothstep(0.0, 0.6, n.y) * (1.0 - snow);
                albedo = lerp(albedo, half3(0.85, 0.91, 0.97), frostM * 0.5);
                half leafy = (group >= 1 && group <= 4) ? 1.0 : 0.0;
                half dewM = _Wx_Dew * openSky * leafy;
                // Удари крапель на дахах і верхніх гранях — лише дощ (нижче снігової лінії в повітрі).
                half rainHere = _Wx_Precip * (1.0 - _Wx_SnowType) * openSky * upF;
                float2 rGrad = 0; float rFlash = 0; float rRing = 0;
                UNITY_BRANCH if (rainHere > 0.002)
                    rRing = WxRainHits(p.xz, rainHere, _World_ArenaSize, rGrad, rFlash);

                // ---------- Світло (як у рельєфу) ----------
                float4 shadowCoord = TransformWorldToShadowCoord(p + n * 0.02);
                Light light = GetMainLight(shadowCoord);
                half ndl = dot(n, light.direction) * 0.5 + 0.5;
                half lit = smoothstep(0.35, 0.7, ndl) * light.shadowAttenuation * WxCloudShadow(p, _World_ArenaSize);   // + тіні хмар
                half3 shade = lerp(_ShadowTint.rgb, half3(1, 1, 1), lit) * light.color;
                half3 ambient = SampleSH(n) * 0.35;
                // Печера (під склепінням і під землею): сонце й небо — лише біля отворів, решта — рівне світло клімату.
                half caveDir, caveAmb; half3 caveFill;
                {
                    float3 cdL = p - _Cora_CaveBound.xyz;
                    half caveL = (_Cora_CaveBound.w > 0.0 && dot(cdL, cdL) < _Cora_CaveBound.w * _Cora_CaveBound.w && p.y < _Cora_CaveCeilY) ? 1.0 : 0.0;
                    UNITY_BRANCH if (caveL > 0.5 && _Wx_GroundParams.y > 0.5)
                    {
                        float2 guv = saturate(p.xz / (2.0 * max(_Wx_GroundParams.x, 1.0)) + 0.5);
                        caveL *= step(p.y, SAMPLE_TEXTURE2D_LOD(_Wx_Ground, sampler_Wx_Ground, guv, 0).r - 1.0);   // під землею, не в долині біля входу
                    }
                    CoraCaveLight(p, n, caveL, _World_SurfClimate, _World_SurfHumidity, caveDir, caveAmb, caveFill);
                }
                shade = ((1 - _ShadowTint.rgb) * lit * caveDir + _ShadowTint.rgb * caveAmb) * light.color;
                ambient *= caveAmb;
                half3 color = albedo * (shade + ambient + caveFill);
                color += albedo * CoraAdditionalLights(p, n, i.positionCS);              // Етап 2: точкові світильники

                // Мокрий блиск, бризки дощу, блискітки роси й інею.
                {
                    float3 vW = GetWorldSpaceNormalizeViewDir(p);
                    half ndhW = saturate(dot(n, normalize(light.direction + vW)));
                    color += pow(ndhW, 48.0) * wetM * 0.45 * light.color * light.shadowAttenuation;
                    color += (rFlash * 0.3 + rRing * 0.05) * (light.color * 0.6 + ambient);
                    half glint = step(0.94, Hash13(floor(p * 14.0))) * pow(ndhW, 20.0);
                    color += glint * (frostM + dewM * 0.8) * light.color * light.shadowAttenuation;
                }

                // ---------- Лід: блиск і світлий край ----------
                if (group == 10)
                {
                    float3 viewDir = GetWorldSpaceNormalizeViewDir(p);
                    half rim = pow(1.0 - saturate(dot(n, viewDir)), 3.0) * _IceRim;
                    half ndh = saturate(dot(n, normalize(light.direction + viewDir)));
                    half spec = pow(ndh, lerp(16.0, 120.0, _IceGloss)) * _IceGloss * 1.5;
                    color += (_IceColor.rgb * rim * 0.6 + spec * light.color * light.shadowAttenuation) * (1.0 - underwater);
                    // Лід і бурульки — трохи темніші (×0.7 яскравості) і менш насичені (×0.7).
                    half iceLum = dot(color, half3(0.299, 0.587, 0.114));
                    color = lerp(iceLum.xxx, color, 0.7) * 0.7;
                }

                // ---------- Емісія (маска B): світло у вікнах ----------
                // Кристали: колір світіння — від клімату вигляду (холод/помірний — блакитний, спека й сухо — бурштиновий,
                // спека й волого — зелений; переходи плавні, sim/crystal_color.py); світять і вдень (слабше).
                half3 emiCol = _EmissionColor.rgb;
                float emiK = _EmissionStrength * _LightsOn * _Cora_NightFactor;
                if (_CrystalTint > 0.5)
                {
                    half3 warm = lerp(half3(1.0, 0.76, 0.32), half3(0.42, 1.0, 0.55), smoothstep(-0.2, 0.4, _World_SurfHumidity));
                    emiCol = lerp(half3(0.45, 0.72, 1.0), warm, smoothstep(0.05, 0.55, _World_SurfClimate)) * 1.6;
                    emiK = max(_EmissionStrength, 1.0) * _LightsOn * max(_Cora_NightFactor, 0.6)
                         * (1.0 + 0.6 * _Wx_Fog) * (inCave ? 1.4 : 1.0);           // Етап 2: у тумані й печері — сильніше
                }
                color += emissionMask * emiCol * emiK;
                return half4(color, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Off

            HLSLPROGRAM
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct AttributesS
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct VaryingsS
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            VaryingsS vertShadow(AttributesS v)
            {
                VaryingsS o = (VaryingsS)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                float3 positionWS = PropWorld(v.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(v.normalOS);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
                #if UNITY_REVERSED_Z
                    positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                o.positionCS = positionCS;
                o.positionWS = positionWS;
                return o;
            }

            half4 fragShadow(VaryingsS i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                clip(PropVoidKeep(i.positionWS, i.positionCS.xy));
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
            Cull Off

            HLSLPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #pragma multi_compile_instancing

            struct AttributesD
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct VaryingsD
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            VaryingsD vertDepth(AttributesD v)
            {
                VaryingsD o = (VaryingsD)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                o.positionWS = PropWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            half4 fragDepth(VaryingsD i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                clip(PropVoidKeep(i.positionWS, i.positionCS.xy));
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma vertex vertDN
            #pragma fragment fragDN
            #pragma multi_compile_instancing

            struct AttributesDN
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct VaryingsDN
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            VaryingsDN vertDN(AttributesDN v)
            {
                VaryingsDN o = (VaryingsDN)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                o.positionWS = PropWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 fragDN(VaryingsDN i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                clip(PropVoidKeep(i.positionWS, i.positionCS.xy));
                float3 n = normalize(i.normalWS) * IS_FRONT_VFACE(face, 1.0, -1.0);
                return half4(n, 0);
            }
            ENDHLSL
        }
    }
}

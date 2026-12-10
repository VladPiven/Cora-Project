// Водоспади Cora (WaterfallBuilder): стрічка падаючої води, кільце піни внизу, туман бризок.
// UV1.x — вид: 0 стрічка, 1 диск піни, 2 хмаринка бризок (білборд).
//   Стрічка: UV0 = (поперек −1..1, відстань від бровки м, частка 0..1, довжина м); UV1 = (0, seed, перепад м, напівширина м);
//            TANGENT.xyz — «поперек» × напівширина (дощ розширює потік у вершинному шейдері).
//   Диск:    UV0 = (0 центр / 1 край, кут 0..1, 0, радіус); TANGENT = (центр, радіус).
//   Бризки:  UV0 = (кут білборда −1..1, розмір, seed); TANGENT = (центр, розмір).
// _Frozen (0..1, з WaterfallBuilder) — замерзлий водоспад: нерухомий лід стовпами, бризок немає; між станами — плавно.
// Погода: дощ — потік ширший і біліший, буря — більше бризок, штиль — тонший і спокійніший.
Shader "Cora/Waterfall"
{
    Properties
    {
        _WaterColor ("Water", Color) = (0.32, 0.56, 0.62, 0.82)
        _FoamColor ("Foam", Color) = (0.94, 0.97, 1.0, 1)
        _IceDeep ("Ice deep", Color) = (0.52, 0.74, 0.86, 0.92)
        _IceLight ("Ice light", Color) = (0.90, 0.96, 1.0, 0.96)
        _Speed ("Fall speed, m/s", Float) = 3.2
        _Frozen ("Frozen", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+1" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "CoraWeather.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _WaterColor, _FoamColor, _IceDeep, _IceLight;
                float _Speed, _Frozen;
            CBUFFER_END
            float _World_ArenaSize;
            float4 _Cora_WindDir;
            float4 _Cora_CaveBound;        // xyz — центр сфери печери, w — радіус
            float _Cora_CaveCeilY;
            TEXTURE2D(_Wx_Ground); SAMPLER(sampler_Wx_Ground);
            float4 _Wx_GroundParams;

            // Verticality → ±1: водоспад зникає разом із поверхнею — поза печерою (V → −1) і біля землі (V → +1;
            // з острова лишається верхня частина, нижче — розсіюється). Множник прозорості.
            half VoidKeep(float3 p, float2 px)
            {
                float caveAmt = WxVoidCave(), isleAmt = WxVoidIsle();
                if (caveAmt + isleAmt < 1e-4) return 1.0;
                float a = 0.0;
                float3 cd = p - _Cora_CaveBound.xyz;
                bool inCave = _Cora_CaveBound.w > 0.0 && dot(cd, cd) < _Cora_CaveBound.w * _Cora_CaveBound.w && p.y < _Cora_CaveCeilY;
                if (!inCave) a = caveAmt;
                if (isleAmt > 0.0 && _Wx_GroundParams.y > 0.5)
                {
                    float2 uv = saturate(p.xz / (2.0 * max(_Wx_GroundParams.x, 1.0)) + 0.5);
                    float g = SAMPLE_TEXTURE2D_LOD(_Wx_Ground, sampler_Wx_Ground, uv, 0).r;
                    float k = max(_World_ArenaSize, 4.0) / 40.0;
                    a = max(a, isleAmt * (1.0 - smoothstep(1.0, 8.0 * k, p.y - g)));
                }
                float nz = 0.7 * WxNoise2(p.xz * 0.8 + p.y * 0.5) + 0.3 * WxIGN(px);
                return saturate((nz - (a * 1.3 - 0.15)) / 0.15);
            }

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float4 uv0        : TEXCOORD0;
                float4 uv1        : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float4 uv0        : TEXCOORD2;
                float4 uv1        : TEXCOORD3;
            };

            // Сила потоку від погоди: дощ (не сніг) — повінь, ширше; буря — трохи. У штиль водоспад той самий
            // (тоншання в штиль виглядало дивно). Замерзлий — 1.
            float Flow()
            {
                float f = 1.0 + 0.35 * _Wx_Precip * (1.0 - _Wx_SnowType) + 0.15 * _Wx_Storm;
                return lerp(f, 1.0, _Frozen);
            }

            Varyings vert(Attributes v)
            {
                Varyings o;
                float kind = v.uv1.x;
                float3 p = TransformObjectToWorld(v.positionOS.xyz);
                float3 n = TransformObjectToWorldNormal(v.normalOS);
                float flow = Flow();
                if (kind < 0.5)
                {
                    // Стрічка: ширшає з дощем (на бровці — ні, вона в улоговині); замерзла — бугриста (льодові стовпи).
                    p += v.tangentOS.xyz * v.uv0.x * (flow - 1.0) * smoothstep(0.0, 0.35, v.uv0.z);
                    // Буря: вітер плавно відхиляє весь струмінь — від нуля на бровці до найбільшого внизу (профіль t^1.5,
                    // без зламу), пориви гойдають його цілим (лише легке запізнення вниз по струменю, довга хвиля).
                    // Раніше фаза поривів бігла по струменю з кроком ~9 м, а відхилення обрізалось min() — зигзаги.
                    float sway = _Wx_Wind * (0.3 + 0.7 * _Wx_Storm) * (1.0 - _Frozen);
                    float total = max(v.uv0.w, 0.01);
                    float t01 = saturate(v.uv0.y / total);
                    float maxM = min(0.05 * pow(total, 1.3), 0.2 * v.uv1.z);
                    float gust = 0.8 + 0.2 * sin(_Time.y * 1.3 + v.uv1.y * 6.0 - t01 * 0.6);
                    p.xz += _Cora_WindDir.xy * (maxM * pow(t01, 1.5) * sway * gust);
                    float lump = WxNoise2(float2(v.uv0.x * 3.0 + v.uv1.y * 17.0, v.uv0.y * 1.3)) - 0.35;
                    p += n * lump * 0.14 * min(v.uv1.w, 1.0) * _Frozen;
                }
                else if (kind < 1.5)
                {
                    // Диск піни: ширшає з потоком; замерзлий — крижаний горбик.
                    float3 c = v.tangentOS.xyz + float3(0.0, _Wx_Rise * v.uv1.w, 0.0);   // на воді — піднімається з нею
                    p = c + (p - v.tangentOS.xyz) * lerp(flow, 1.0, 0.4);
                    p.y += _Frozen * (1.0 - v.uv0.x) * 0.25 * min(v.tangentOS.w, 1.5);
                }
                else
                {
                    // Хмаринка бризок: білборд, повільно здіймається й розпливається (цикл ~2.5 с), більша в бурю.
                    float3 c = v.tangentOS.xyz + float3(0.0, _Wx_Rise * v.uv1.w, 0.0);
                    float size = v.uv0.z;
                    float cyc = frac(_Time.y * 0.4 + v.uv0.w);
                    float3 right = UNITY_MATRIX_V[0].xyz, up = UNITY_MATRIX_V[1].xyz;
                    float sz = size * (0.7 + 0.6 * cyc) * (1.0 + 0.4 * _Wx_Storm) * lerp(flow, 1.0, 0.5);
                    p = c + up * (cyc * size * 0.6) + (right * v.uv0.x + up * v.uv0.y) * sz;
                }
                o.positionWS = p;
                o.positionCS = TransformWorldToHClip(p);
                o.normalWS = n;
                o.uv0 = v.uv0;
                o.uv1 = v.uv1;
                return o;
            }

            half3 Shade(half3 albedo, float3 n, float3 p, float glossK)
            {
                float3 V = normalize(GetCameraPositionWS() - p);
                if (dot(n, V) < 0.0) n = -n;                          // двостороння
                Light ml = GetMainLight();
                half ndl = saturate(dot(n, ml.direction)) * 0.55 + 0.45;
                half3 amb = SampleSH(n);
                half3 c = albedo * (ml.color * ndl * 0.85 + amb * 0.95);
                float3 h = normalize(ml.direction + V);
                c += ml.color * pow(saturate(dot(n, h)), 60.0) * 0.6 * glossK;
                c += albedo * _Wx_Flash * 0.6;
                return c;
            }

            half4 Eval(Varyings i)
            {
                float kind = i.uv1.x;
                float tt = _Time.y;
                float seed = i.uv1.y;
                float frozen = _Frozen;
                float rainF = saturate(_Wx_Precip * (1.0 - _Wx_SnowType));
                float flood = saturate(rainF + 0.3 * _Wx_Storm);

                if (kind < 0.5)
                {
                    float u = i.uv0.x, dist = i.uv0.y, t01 = i.uv0.z, total = i.uv0.w, hw = max(i.uv1.w, 0.1);
                    float spd = _Speed * (1.0 + 0.3 * flood);
                    float run = dist - tt * spd;
                    // Прожилки, що біжать униз (дві октави), і розпад країв на струмені нижче за течією.
                    float s1 = WxNoise2(float2(u * hw * 3.0 + seed * 13.0, run * 0.55));
                    float s2 = WxNoise2(float2(u * hw * 8.0 + seed * 7.0, (dist - tt * spd * 1.35) * 1.7));
                    float streak = s1 * 0.6 + s2 * 0.4;
                    float lip = smoothstep(0.0, 0.7, dist);                                   // біля бровки — гладка «скляна» вода
                    // Піна є завжди (водоспад — збурена вода), більше донизу й у повінь / бурю.
                    float foam = saturate(smoothstep(0.42, 0.8, streak) * lip + (0.15 + t01 * 0.45) * lip + 0.35 * flood);
                    float edge = 1.0 - abs(u);
                    float br = WxNoise2(float2(u * hw * 5.0 + seed * 3.0, run * 0.8));
                    // Боки закриті: щільність краю не нижче 0.8; рветься на струмені лише нижня третина.
                    float aW = lerp(0.8, 1.0, smoothstep(0.0, 0.22, edge - (1.0 - br) * 0.45 * smoothstep(0.55, 1.0, t01)));
                    // Поріг річки (UV1.x = 0.25) — біла вода поверх річки: м'які краї, плавно з'являється й зникає
                    // (з'являється за ~1.5 м, сходить нанівець в останні ~1.5 м), піни менше на початку.
                    if (kind > 0.1)
                    {
                        float kk = sqrt(max(_World_ArenaSize, 4.0) / 40.0);
                        float inOut = smoothstep(0.0, 1.5 * kk, dist) * (1.0 - smoothstep(total - 1.5 * kk, total, dist));
                        aW = smoothstep(0.0, 0.45, edge + (br - 0.5) * 0.25) * inOut;
                        foam *= smoothstep(0.0, 2.5 * kk, dist);
                    }
                    // Дуже довгий (з острова): унизу розсіюється в туман.
                    float arena = max(_World_ArenaSize, 4.0);
                    float k = arena / 40.0;
                    float fade = 1.0 - smoothstep(18.0 * k, 34.0 * k, dist);
                    // Небо в воді — ледь (на сході / заході небо рожеве — водоспад ставав рожевим);
                    // у зливу вода каламутна (повінь).
                    half3 skyR = WxSky(float3(0.0, 0.4, 0.0));
                    half3 water = lerp(_WaterColor.rgb, skyR, 0.08);
                    water = lerp(water, half3(0.52, 0.48, 0.40), 0.45 * rainF * (1.0 - _Wx_Storm));
                    // Буря: кольору штормового моря — темна сіро-зелена вода, сірувата піна (як хвилі в бурю).
                    water = lerp(water, half3(0.16, 0.27, 0.30), 0.75 * _Wx_Storm);
                    half3 foamC = lerp(_FoamColor.rgb, half3(0.86, 0.83, 0.76), 0.5 * rainF * (1.0 - _Wx_Storm));
                    foamC = lerp(foamC, half3(0.80, 0.86, 0.88), 0.6 * _Wx_Storm);
                    half3 colW = lerp(water, foamC, foam);
                    half aWater = lerp(_WaterColor.a, 0.95, foam) * aW * fade;

                    // Лід: нерухомі стовпи, світліші ребра, легка прозорість на краях.
                    float ice = WxNoise2(float2(u * hw * 2.5 + seed * 5.0, dist * 0.9)) * 0.65 + WxNoise2(float2(u * hw * 7.0, dist * 2.6)) * 0.35;
                    half3 colI = lerp(_IceDeep.rgb, _IceLight.rgb, smoothstep(0.3, 0.8, ice));
                    half aIce = lerp(_IceDeep.a, _IceLight.a, ice) * smoothstep(0.0, 0.15, edge - (1.0 - ice) * 0.25);

                    half3 col = lerp(colW, colI, frozen);
                    half a = lerp(aWater, aIce, frozen);
                    half3 lit = Shade(col, normalize(i.normalWS), i.positionWS, lerp(1.0 - foam, 1.5, frozen));
                    return half4(lit, saturate(a) * VoidKeep(i.positionWS, i.positionCS.xy));
                }
                if (kind < 1.5)
                {
                    float r = i.uv0.x, ang = i.uv0.y;
                    // Кільця, що розходяться від падіння, і рвана піна.
                    float rings = frac(r * 3.0 - tt * 0.9 + seed);
                    float ringT = smoothstep(0.75, 1.0, 1.0 - abs(rings - 0.5) * 2.0);
                    float nz = WxNoise2(float2(ang * 24.0 + seed * 9.0, r * 5.0 - tt * 1.4));
                    float foam = saturate((1.0 - r) * 1.3 * nz + ringT * 0.5 * (1.0 - r * 0.5));
                    half aF = foam * (1.0 - smoothstep(0.65, 1.0, r)) * (0.85 + 0.15 * flood);
                    half3 colI = lerp(_IceLight.rgb, _IceDeep.rgb, r * 0.6);
                    half aI = 0.92 * (1.0 - smoothstep(0.55, 1.0, r));
                    half3 col = lerp(_FoamColor.rgb, colI, frozen);
                    half a = lerp(aF, aI, frozen);
                    return half4(Shade(col, float3(0, 1, 0), i.positionWS, frozen), saturate(a) * VoidKeep(i.positionWS, i.positionCS.xy));
                }
                // Бризки: м'яка хмаринка; замерзлий — немає.
                float2 c = i.uv0.xy;
                float d = length(c);
                float cyc = frac(tt * 0.4 + i.uv0.w);
                half a = (1.0 - smoothstep(0.25, 1.0, d)) * 0.3 * sin(cyc * 3.14159) * (1.0 + 0.6 * _Wx_Storm) * (1.0 - frozen);
                half3 col = lerp(_FoamColor.rgb, WxSky(float3(0, 0.3, 0)), 0.25) * WxLightTint();
                return half4(col, saturate(a) * VoidKeep(i.positionWS, i.positionCS.xy));
            }
        ENDHLSL

        // Глибина водоспаду (непрозора частина стрічки) — щоб туман / DOF бачили його як поверхню, а не землю позаду
        // (інакше в тумані він «вицвітав» кольором далекого туману). Діє, якщо в PC_Renderer Depth Texture Mode = After Transparents.
        Pass
        {
            Name "WaterfallDepth"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On
            ColorMask 0
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment fragDepth
            half4 fragDepth(Varyings i) : SV_Target
            {
                clip(0.5 - i.uv1.x);                       // лише стрічка (не диск піни, не бризки)
                clip(Eval(i).a - 0.55);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ForwardWaterfall"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            half4 frag(Varyings i) : SV_Target { return Eval(i); }
            ENDHLSL
        }
    }
    FallBack Off
}

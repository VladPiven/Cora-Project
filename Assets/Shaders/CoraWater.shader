// Стилізована вода Cora: колір за товщею води, піна біля берега, м'які відблиски.
// Потребує увімкненого Depth Texture в URP Asset (Rendering → Depth Texture).
// UV0.x: 0 — поверхня, 1 — бічна грань на стінці зрізу (UV0.y — глибина під поверхнею, м).
// На поверхні UV0.y — режим: 0 звичайна вода, 0.25 печерне озеро / струмок, 1 спокійна (ставок оази), 2 рисовий чек — без хвиль, піни й білого на мілині.
// Бічні грані: UV0.x = 1 — верхній край (піднімається з водою), 2 — нижній край (UV0.y < 0 — ґрунт вище рівня на −UV0.y м),
// 3 — бічні грані печерного озера (не піднімаються).
// Погода (CoraWeather.hlsl): підйом води від дощу, хвилі й піна в бурю, дзеркало в штиль, кола від крапель.
Shader "Cora/Water"
{
    Properties
    {
        _ShallowColor ("Shallow", Color) = (0.42, 0.80, 0.82, 0.55)
        _DeepColor ("Deep", Color) = (0.10, 0.34, 0.52, 0.92)
        _FoamColor ("Foam", Color) = (0.95, 0.98, 1.0, 1)
        _DepthRange ("Depth for full color, m", Float) = 4
        _FoamWidth ("Foam width, m", Float) = 0.45
        _WaveScale ("Wave scale", Float) = 0.6
        _WaveSpeed ("Wave speed", Float) = 0.35
        _WaveHeight ("Wave height", Float) = 0.04
        _Gloss ("Gloss", Range(8, 256)) = 90
        _SideOpacity ("Side opacity", Range(0, 1)) = 0.8
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "ForwardWater"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "CoraWeather.hlsl"
            float _World_SurfClimate, _World_SurfHumidity;   // клімат вигляду — колір власного світла печери

            CBUFFER_START(UnityPerMaterial)
                half4 _ShallowColor, _DeepColor, _FoamColor;
                float _DepthRange, _FoamWidth, _WaveScale, _WaveSpeed, _WaveHeight, _Gloss, _SideOpacity;
            CBUFFER_END
            // Аномалія (глобальні, WorldVariables): море й озера замерзли (лід) або висохли (води немає). Печерне озеро — без змін.
            float _World_SeaFrozen, _World_SeaDry, _World_PondDry, _World_ArenaSize, _World_SurfSnow, _World_Inland;
            float _Cora_TerrainMin, _Cora_TerrainMax;

            // UV1 (WaterReactor): x — відстань до берега, м; yz — напрям від берега (до відкритої води); w — вага накату (0 — річка, печера, бічні грані).
            // UV2 (WaterReactor): xy — напрям × швидкість течії річки, м/с (до гирла — туди, де море або де воно з'явиться; 0 — стояча вода);
            // zw — координати русла: уздовж (м, униз за течією) і поперек (м від осі).
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; float4 shore : TEXCOORD1; float4 flow : TEXCOORD2; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float2 uv         : TEXCOORD2;
                float4 screenPos  : TEXCOORD3;
                float4 shore      : TEXCOORD4;
                float4 flow       : TEXCOORD5;
            };

            // Хвилі — спільні з човнами (CoraWeather.hlsl): WxWaves / WxSwell.
            float Noise2(float2 p) { return WxNoise2(p); }
            float WaveAmp() { return WxWaveAmp(_WaveHeight); }
            float Waves(float2 xz) { return WxWaves(xz, _WaveScale, _WaveSpeed); }
            float Swell(float2 xz, float4 sw, float weightMul, out float2 grad, out float crest, out float near)
            {
                return WxSwell(xz, sw, weightMul, _World_ArenaSize, grad, crest, near);
            }

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 ws = TransformObjectToWorld(v.positionOS.xyz);
                // Легкі хвилі лише на поверхні; спокійна вода (uv.y ≥ 0.5: ставок оази, рисовий чек) — без хвиль.
                half caveV = 1.0 - step(0.1, abs(v.uv.y - 0.25));               // поверхня печерного озера (uv.y = 0.25)
                half frozenV = _World_SeaFrozen * (1.0 - caveV);
                if (v.uv.x < 0.5)
                {
                    float2 sg; float sc, sn;
                    float swell = Swell(ws.xz, v.shore, 1.0, sg, sc, sn);
                    half lakeK = v.shore.x < 0.0 ? 0.1 : 1.0;                         // озеро — лише легкі коливання
                    ws.y += ((Waves(ws.xz) - 0.5) * WaveAmp() * lakeK + swell) * (1.0 - step(0.5, v.uv.y)) * (1.0 - frozenV);
                    // Підйом води від дощу: море, озера, річки — повністю; ставок оази — наполовину, рисовий чек — трохи.
                    half riseK = v.uv.y < 0.5 ? 1.0 - caveV : (v.uv.y < 1.5 ? 0.5 : 0.2);
                    ws.y += _Wx_Rise * riseK;
                }
                else if (v.uv.x < 1.5) ws.y += _Wx_Rise;                                    // верхній край бічної грані
                else if (v.uv.x < 2.5 && v.uv.y < 0.0) ws.y += min(_Wx_Rise, -v.uv.y);      // нижній край над ґрунтом вище рівня
                o.positionWS = ws;
                o.positionCS = TransformWorldToHClip(ws);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = v.uv;
                o.screenPos = ComputeScreenPos(o.positionCS);
                o.shore = v.shore;
                o.flow = v.flow;
                return o;
            }

            // Verticality → ±1: зовнішня вода (море, озера, річка) розчиняється разом із поверхнею; печерна (uv.y = 0.25,
            // бічні грані UV0.x = 3) лишається. Множник прозорості 0..1 (шум + дизер — плавно).
            half WaterVoidKeep(float3 p, half caveW, float2 px)
            {
                float a = max(WxVoidCave(), WxVoidIsle()) * (1.0 - caveW);
                if (a < 1e-4) return 1.0;
                float nz = 0.6 * Noise2(p.xz * 0.45) + 0.25 * Noise2(p.xz * 1.6) + 0.15 * WxIGN(px);
                return saturate((nz - (a * 1.3 - 0.15)) / 0.1);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 p = i.positionWS;
                float3 viewDir = GetWorldSpaceNormalizeViewDir(p);
                Light light = GetMainLight();

                // ---------- Бічна грань: колір за глибиною під поверхнею ----------
                if (i.uv.x > 0.5)
                {
                    float d = saturate(i.uv.y / max(_DepthRange, 0.01));
                    half3 col = lerp(_ShallowColor.rgb, _DeepColor.rgb, d);
                    half topLine = 1 - smoothstep(0.0, 0.08, i.uv.y);            // світла смужка поверхні
                    col = lerp(col, _FoamColor.rgb, topLine * 0.6);
                    // Аномалія: замерзла вода — зверху товстий шар льоду (біло-блакитна смуга), нижче — темніша вода.
                    half iceBand = (1 - smoothstep(0.25, 0.55, i.uv.y)) * _World_SeaFrozen;
                    col = lerp(col, lerp(half3(0.62, 0.80, 0.92), half3(0.88, 0.95, 1.0), topLine), iceBand);
                    col *= lerp(0.8, 1.0, saturate(dot(i.normalWS, light.direction) * 0.5 + 0.5));
                    half sideA = lerp(_SideOpacity * 0.7, _SideOpacity, d);
                    sideA = lerp(sideA, 0.95, iceBand);
                    sideA *= 1.0 - _World_SeaDry;                                    // висохла — бічної товщі немає
                    sideA *= WaterVoidKeep(p, i.uv.x > 2.5 ? 1.0 : 0.0, i.positionCS.xy);
                    clip(sideA - 0.01);
                    return half4(col, sideA);
                }
                half caveF = 1.0 - step(0.1, abs(i.uv.y - 0.25));
                half frozen = _World_SeaFrozen * (1.0 - caveF);
                half dry = _World_SeaDry * (1.0 - caveF);
                half calmF = step(0.5, i.uv.y);                                       // ставок оази, рисовий чек
                clip(0.985 - max(dry, _World_PondDry * calmF));                      // висохла вода — поверхні немає

                // ---------- Поверхня: товща води з буфера глибини ----------
                float2 suv = i.screenPos.xy / i.screenPos.w;
                float sceneDepth = LinearEyeDepth(SampleSceneDepth(suv), _ZBufferParams);
                float surfaceDepth = i.screenPos.w;
                float thickness = max(sceneDepth - surfaceDepth, 0.0);

                // Режим поверхні з uv.y: 0 — звичайна вода (море, озеро, річка); 1 — спокійна (ставок оази);
                // 2 — рисовий чек. Спокійна вода мілка всюди, тож товщу з буфера глибини не беремо (інакше вся біла, як піна).
                half calm = step(0.5, i.uv.y);
                half paddy = step(1.5, i.uv.y);
                float depth01 = saturate(thickness / max(_DepthRange, 0.01));
                depth01 = lerp(depth01, lerp(0.55, 0.4, paddy), calm);
                half4 water = lerp(_ShallowColor, _DeepColor, depth01);
                water.rgb = lerp(water.rgb, half3(0.30, 0.38, 0.26), paddy * 0.55);       // чек — зеленувато-каламутний
                water.a = lerp(water.a, 0.88, calm);

                // Нормаль з хвиль для відблиску (на спокійній воді — ледь помітна брижа)
                float e = 0.15;
                float w0 = Waves(p.xz);
                float nk = lerp(0.8, 0.15, calm) * (1.0 + 1.5 * _Wx_Storm) * (1.0 - 0.85 * _Wx_Calm);
                nk *= i.shore.x < 0.0 ? 0.15 : 1.0;                                          // озеро — брижі слабші
                // LOD: далеко (піксель > 6 см) нормаль — з екранних похідних однієї вибірки хвиль замість двох додаткових,
                // і брижа слабшає (дрібна хвиля там однаково не розрізняється, лише мерехтить).
                float3 dpx = ddx(p), dpy = ddy(p);
                float dwx = ddx(w0), dwy = ddy(w0);
                float pxW = 2.0 * i.screenPos.w / max(UNITY_MATRIX_P._m11 * _ScreenParams.y, 1e-3);
                float3 n;
                UNITY_BRANCH if (pxW < 0.06)
                    n = normalize(float3(-(Waves(p.xz + float2(e, 0)) - w0) * nk, 1, -(Waves(p.xz + float2(0, e)) - w0) * nk));
                else
                {
                    float det = dpx.x * dpy.z - dpx.z * dpy.x;
                    float2 g = abs(det) > 1e-9 ? float2(dwx * dpy.z - dwy * dpx.z, dpx.x * dwy - dpy.x * dwx) / det : float2(0, 0);
                    float fade = saturate(0.06 / pxW);
                    n = normalize(float3(-g.x * e * nk * fade, 1, -g.y * e * nk * fade));
                }
                // Кола від крапель дощу (видима погода). Вище снігової лінії в повітрі — пластівці, кіл немає; у печері — теж.
                float h01 = saturate((p.y - _Cora_TerrainMin) / max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5));
                half rainHere = _Wx_Precip * (1.0 - _Wx_SnowType) * (1.0 - caveF);
                float2 rGrad = 0; float rFlash = 0;
                float rRing = 0;
                UNITY_BRANCH if (rainHere > 0.002 && frozen < 0.5)
                    rRing = WxRainHits(p.xz, rainHere, _World_ArenaSize, rGrad, rFlash);
                float rW = 0.022 * pow(max(_World_ArenaSize, 4.0) / 40.0, 0.75);
                n = normalize(n + float3(-rGrad.x, 0, -rGrad.y) * rW * 0.6);
                // Накат до берега: нормаль і піна на гребенях біля берега (сильніше в бурю).
                float2 swG; float swCrest, swNear;
                Swell(p.xz, i.shore, (1.0 - calm) * (1.0 - frozen), swG, swCrest, swNear);
                n = normalize(n + float3(-swG.x, 0, -swG.y));
                // Риба в штиль: рідкісні кола (не на льоду, не в печері, не на ставку / чеку).
                float2 fGrad;
                float fish = WxFishRings(p.xz, _Wx_Calm * (1.0 - frozen) * (1.0 - caveF) * (1.0 - calm), _World_ArenaSize, fGrad);
                n = normalize(n + float3(-fGrad.x, 0, -fGrad.y));
                // Течія річки: брижі й світлі смуги біжать уздовж русла до гирла (і там, де моря немає — у його бік).
                half flowStreak = 0;
                float fs = length(i.flow.xy);
                UNITY_BRANCH if (fs > 0.02 && frozen < 0.5)
                {
                    // Смуги рахуються в координатах самого русла (уздовж / поперек від WaterReactor), а не проєкцією
                    // світової позиції на напрям: та давала «розтягнуті» смуги боком на вигинах і далеко від центру.
                    // Швидкість прокрутки — одна на сцену (від розміру арени): інакше фаза з часом розповзалась би.
                    float2 fd = i.flow.xy / fs;
                    float2 rc = i.flow.zw;                                                     // уздовж, поперек
                    float ft = _Time.y * 1.1 * sqrt(max(_World_ArenaSize, 4.0) / 40.0);
                    float s1 = WxNoise2(float2(rc.y * 1.1, (rc.x - ft) * 0.35));
                    float s2 = WxNoise2(float2(rc.y * 2.4 + 7.0, (rc.x - ft * 1.3) * 0.8));
                    float s1b = WxNoise2(float2(rc.y * 1.1, (rc.x + 0.2 - ft) * 0.35));
                    float s1c = WxNoise2(float2(rc.y * 1.1 + 0.2, (rc.x - ft) * 0.35));
                    float fk = saturate(fs) * 0.5 * (1.0 - 0.6 * _Wx_Calm);
                    float2 fg = float2(s1b - s1, s1c - s1) / 0.2;                              // градієнт у (уздовж, поперек)
                    float2 gW = fd * fg.x + float2(-fd.y, fd.x) * fg.y;
                    n = normalize(n + float3(-gW.x, 0, -gW.y) * fk * 0.35);
                    flowStreak = smoothstep(0.6, 0.9, s1 * 0.6 + s2 * 0.4) * 0.22 * saturate(fs) * (1.0 - calm);
                }
                float3 h = normalize(light.direction + viewDir);
                half spec = pow(saturate(dot(n, h)), _Gloss) * 1.5;
                half fresnel = pow(1 - saturate(dot(n, viewDir)), 4);

                // Піна біля берега (там, де вода тонка), трохи анімована
                half foamNoise = Noise2(p.xz * 3.0 + _Time.y * 0.3);
                // Палі, камені, човни: коли проходить гребінь — кільце піни ширшає й спалахує, потім стягується.
                half pulse = swCrest * (0.5 + 0.5 * _Wx_Storm);
                half foam = (1 - smoothstep(0.0, _FoamWidth * (1.0 + 1.2 * pulse), thickness + (foamNoise - 0.5) * 0.15)) * (1.0 - calm) * (1.0 + 0.4 * pulse);

                // Удар об берег: гребінь дійшов до берега → на пляжі піна забігає смугою (тонка вода — широка смуга)
                // і відкочується; біля скелі — біла пляма, що розтікається назад у море. Синхронно з бризками (CoraSpray).
                UNITY_BRANCH if (WxSwellWeight(i.shore) > 0.01 && calm < 0.5 && frozen < 0.5)
                {
                    // Справжній берег — там, де вода (з підйомом від дощу) сходить нанівець: близькість до нього — за товщею
                    // води з буфера глибини, а не за полем «відстань до берега» (воно рахувалось для рівня без дощу).
                    float shoreNear = thickness;
                    float2 hit = WxShoreHit(p.xz, WxSwellX(i.shore) - i.shore.x, _World_ArenaSize, 0.0);
                    half sK = saturate(hit.y * 2.5) * WxSwellWeight(i.shore);
                    float kAw = WxImpactScale(_World_ArenaSize);
                    // Невелика, локальна пляма: з'являється біля самого берега в момент удару й розтікається назад
                    // (радіус росте з часом після удару), згасаючи.
                    half grow = saturate(hit.x / 0.25);
                    half life = saturate(1.0 - hit.x / 0.35);
                    float r = 0.3 * kAw * (0.25 + 0.75 * grow);                                  // ×0.5, лінійно з ареною
                    half burst = (1.0 - smoothstep(r * 0.6, r, shoreNear * 2.5 + (foamNoise - 0.5) * 0.25 * kAw)) * life * life * sK;
                    half swash = (1.0 - smoothstep(0.0, _FoamWidth * (1.0 + 1.2 * life * kAw), thickness + (foamNoise - 0.5) * 0.2)) * life * sK;
                    foam = max(foam, saturate(swash * 0.6 + burst * 0.55) * smoothstep(0.3, 0.6, foamNoise + 0.25));
                }

                // Буря: барашки на гребенях хвиль (не на ставку й чеку).
                half crest = smoothstep(0.66 - 0.1 * _Wx_Storm, 0.8, w0 + (foamNoise - 0.5) * 0.25);
                half lakeF = i.shore.x < 0.0 ? 0.1 : 1.0;   // озеро — хвилі вдвічі менші
                crest *= lakeF;
                foam = saturate(foam * (1.0 + _Wx_Storm * lakeF) + crest * smoothstep(0.35, 0.9, _Wx_Storm) * 0.8 * (1.0 - calm)
                                + swCrest * swNear * (0.35 + 0.65 * _Wx_Storm) * smoothstep(0.3, 0.7, foamNoise + 0.2));

                half3 col = water.rgb * (0.75 + 0.25 * saturate(dot(n, light.direction))) * light.color;
                half3 skyRefl = WxSky(reflect(-viewDir, n));                                   // небо Етапу 2 (той самий градієнт, що й фон)
                col += fresnel * 0.35 * skyRefl + spec * light.color;
                // Штиль: вода — дзеркало (відбиття неба / оточення з пробу відбиттів).
                half mirror = _Wx_Calm * (1.0 - frozen);
                UNITY_BRANCH if (mirror > 0.001)
                {
                    half3 refl = skyRefl;
                    half fr = lerp(0.25, 1.0, pow(1 - saturate(dot(n, viewDir)), 3));
                    col = lerp(col, refl, mirror * fr * 0.7);
                }
                col += rFlash * 0.25 * light.color + fish * 0.12 * light.color;
                col += flowStreak * light.color;
                col = lerp(col, _FoamColor.rgb, foam * 0.85);
                half alpha = saturate(max(water.a, foam * 0.9) + fresnel * 0.2);

                // ---------- Аномалія: лід замість води ----------
                UNITY_BRANCH if (frozen > 0.001)
                {
                    // Плити з тріщинами (сітка, зламана шумом), тороси вздовж частини тріщин, сніжок плямами.
                    float2 q = p.xz * 0.18 + float2(Noise2(p.xz * 0.11), Noise2(p.xz * 0.13 + 17.0)) * 1.4;
                    float2 f = abs(frac(q) - 0.5);
                    half crackLine = 1 - smoothstep(0.015, 0.05, 0.5 - max(f.x, f.y));
                    half fine = 1 - smoothstep(0.01, 0.035, abs(Noise2(p.xz * 0.9) - 0.5));
                    half ridge = crackLine * step(0.55, Noise2(floor(q) * 3.1));
                    half snowP = smoothstep(0.45, 0.75, Noise2(p.xz * 0.35) + Noise2(p.xz * 1.3) * 0.3);
                    half3 ice = lerp(half3(0.55, 0.74, 0.86), half3(0.80, 0.90, 0.96), 0.5 + 0.5 * Noise2(p.xz * 0.5));
                    ice = lerp(ice, half3(0.30, 0.48, 0.62), saturate(crackLine * 0.7 + fine * 0.35));
                    ice = lerp(ice, half3(0.95, 0.97, 1.0), saturate(snowP * 0.8 + ridge));
                    half ndl = saturate(dot(float3(0, 1, 0), light.direction) * 0.5 + 0.5);
                    half3 iceCol = ice * (0.7 + 0.3 * ndl) * light.color + pow(saturate(dot(float3(0, 1, 0), h)), 60.0) * 0.4 * light.color;
                    col = lerp(col, iceCol, frozen);
                    alpha = lerp(alpha, 1.0, frozen);
                }
                // Печерне озеро — у темряві печери (світло ззовні — лише біля отворів).
                UNITY_BRANCH if (caveF > 0.5)
                {
                    half caveDir, caveAmb; half3 caveFill;
                    CoraCaveLight(p, n, 1.0, _World_SurfClimate, _World_SurfHumidity, caveDir, caveAmb, caveFill);
                    col = col * max(caveDir * 0.5, caveAmb) + lerp(water.rgb, _FoamColor.rgb, foam * 0.85) * caveFill * 1.4;
                }
                alpha *= WaterVoidKeep(p, caveF, i.positionCS.xy);
                clip(alpha - 0.004);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}

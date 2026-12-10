// Частинки погоди Cora (Пакет 3, Етап 1) — процедурні квадри без стану.
// Меш — N квадратів у нулі (WeatherPrecipitation): UV0 — кут квадрата (−1…1), UV1.x — номер частинки (0…1), UV1.y — випадкове.
// _Mode 0 — опади: дощ, сніг, пісок, попіл. Тип — за кліматом вигляду (частки _Wx_Precip / _Wx_Sand / _Wx_Ash),
//   дощ чи сніг — один на сцену (_Wx_SnowType). Знесення — через ∫ вітер dt (без стрибків). У бурю — «смуги» зливи (пориви).
// _Mode 1 — життя в тиху погоду: пилок, світлячки, метелики — над землею (карта висот _Wx_Ground від WeatherDirector).
// Далеко частинки не тоншають за ~1.5 пікселя (лише трохи блідіші) — дощ і сніг видно й здалеку.
Shader "Cora/Precipitation"
{
    Properties
    {
        _RainColor ("Rain", Color) = (0.72, 0.78, 0.86, 0.34)
        _SnowColor ("Snow", Color) = (1.0, 1.0, 1.0, 0.95)
        _SandColor ("Sand", Color) = (0.86, 0.70, 0.48, 0.6)
        _AshColor ("Ash", Color) = (0.36, 0.35, 0.35, 0.85)
        [HDR] _FireflyColor ("Firefly", Color) = (2.6, 2.4, 0.8, 1)
        _Mode ("Mode (0 weather, 1 life)", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+100" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Precipitation"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "CoraWeather.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _RainColor, _SnowColor, _SandColor, _AshColor, _FireflyColor;
                float _Mode;
            CBUFFER_END

            float _World_ArenaSize, _World_SurfSnow, _World_Inland, _World_SurfClimate, _World_SurfHumidity;

            // Тон листя дерев за кліматом вигляду — як BiomeTone у Cora/Prop (стандартні кольори палітри листя).
            half3 TreeLeafTone()
            {
                float c = _World_SurfClimate, m = _World_SurfHumidity;
                half coldW = smoothstep(0.15, 0.6, -c);
                half hotW = smoothstep(0.15, 0.55, c);
                half wet = saturate(0.5 + 0.5 * m);
                half dryW = saturate(smoothstep(0.1, 0.8, -m) + smoothstep(0.5, 0.8, c) * 0.7 * (1 - smoothstep(0.0, 0.2, m)));
                half3 col = half3(0.29, 0.63, 0.20);
                col = lerp(col, half3(0.55, 0.50, 0.22), coldW);
                col = lerp(col, half3(0.20, 0.66, 0.24), hotW * wet);
                col = lerp(col, half3(0.58, 0.58, 0.28), dryW);
                return col;
            }
            float _Cora_TerrainMin, _Cora_TerrainMax, _Cora_WaterLevel, _Cora_HasWater;
            float4 _Cora_WindDir;
            TEXTURE2D(_Cora_WaterMap); SAMPLER(sampler_Cora_WaterMap);
            float4 _Cora_WaterMapParams;
            TEXTURE2D(_Wx_Ground); SAMPLER(sampler_Wx_Ground);
            TEXTURE2D(_Wx_TreeMap); SAMPLER(sampler_Wx_TreeMap);
            float4 _Wx_TreeParams;     // x — половина сторони арени, y — 1: карта є, z — частка клітинок з деревами
            // Густота листяних дерев у точці (0 — немає, 1 — ліс).
            float TreeAt(float2 xz)
            {
                if (_Wx_TreeParams.y < 0.5) return 0;
                float2 uv = saturate(xz / (2.0 * max(_Wx_TreeParams.x, 1.0)) + 0.5);
                return SAMPLE_TEXTURE2D_LOD(_Wx_TreeMap, sampler_Wx_TreeMap, uv, 0).r;
            }
            float4 _Wx_GroundParams;   // x — половина сторони арени, y — 1: карта є

            float WaterAt(float2 xz)
            {
                if (_Cora_WaterMapParams.y < 0.5) return _Cora_WaterLevel + _Wx_Rise;
                float2 uv = saturate(xz / (2.0 * _Cora_WaterMapParams.x) + 0.5);
                return SAMPLE_TEXTURE2D_LOD(_Cora_WaterMap, sampler_Cora_WaterMap, uv, 0).r + _Wx_Rise;
            }
            float GroundAt(float2 xz)
            {
                float2 uv = saturate(xz / (2.0 * max(_Wx_GroundParams.x, 1.0)) + 0.5);
                return SAMPLE_TEXTURE2D_LOD(_Wx_Ground, sampler_Wx_Ground, uv, 0).r;
            }
            // Верх літаючого острова над точкою (G тієї ж карти); -1e4 — острова немає.
            float IslandTopAt(float2 xz)
            {
                if (_Wx_GroundParams.y < 0.5) return -1e4;
                float2 uv = saturate(xz / (2.0 * max(_Wx_GroundParams.x, 1.0)) + 0.5);
                return SAMPLE_TEXTURE2D_LOD(_Wx_Ground, sampler_Wx_Ground, uv, 0).g;
            }
            float N2(float2 p)
            {
                float2 i = floor(p), f = frac(p); f = f * f * (3.0 - 2.0 * f);
                float a = WxHash42(i).x, b = WxHash42(i + float2(1, 0)).x, c = WxHash42(i + float2(0, 1)).x, d = WxHash42(i + float2(1, 1)).x;
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            struct Attributes { float4 positionOS : POSITION; float2 corner : TEXCOORD0; float2 id : TEXCOORD1; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 corner     : TEXCOORD0;
                half4  color      : TEXCOORD1;
                half   kind       : TEXCOORD2;   // 0 смуга, 1 м'який диск, 2 пластівець / цятка, 3 метелик, 4 листок
            };

            Varyings Hidden()
            {
                Varyings o = (Varyings)0;
                o.positionCS = float4(0, 0, -10, 1);   // за площиною відсікання
                return o;
            }

            float PixelSize(float3 c)
            {
                float dist = max(distance(GetCameraPositionWS(), c), 0.1);
                return 2.0 * dist / (UNITY_MATRIX_P._m11 * _ScreenParams.y);
            }

            // Хеш частинки для LOD (ставить vert): далекі частинки, менші за ~1.6 px, частково відкидаються.
            static float g_lodHash;

            Varyings Billboard(float3 c, float2 corner, float r, half4 col, half kind)
            {
                float px = PixelSize(c);
                float need = px * 1.6;
                // Далеко (частинка менша за пару пікселів): лишаємо частку ∝ розміру (не менше 30 %), решта — трохи
                // яскравіша. Менше перемальовування на великих аренах, а загальна густина на око та сама.
                if (r < need)
                {
                    float keep = clamp(r / need, 0.3, 1.0);
                    if (g_lodHash > keep) return Hidden();
                    col.a *= min(rsqrt(keep), 1.6);
                }
                float rEff = max(r, need);
                col.a *= pow(saturate(r / rEff), 0.35);               // далеко — трохи блідіше, але видно
                float3 right = UNITY_MATRIX_V[0].xyz, up = UNITY_MATRIX_V[1].xyz;
                Varyings o;
                o.corner = corner;
                o.kind = kind;
                o.color = col;
                o.positionCS = TransformWorldToHClip(c + (right * corner.x + up * corner.y) * rEff);
                return o;
            }

            half3 LightTint() { return WxLightTint(); }

            // ---------------- Опади ----------------
            Varyings Weather(Attributes v, float4 h, float4 h2, float arena, float k)
            {
                float densityK = clamp(pow(arena / 60.0, 1.2), 0.15, 1.0);
                float total = _Wx_Precip + _Wx_Sand + _Wx_Ash;
                // Активні — перші за індексом (idx = номер / кількість): процесор малює лише цю частину мешу.
                if (total < 0.001 || v.id.x > saturate(total) * densityK) return Hidden();
                float pick = h.y * total;
                int type = pick < _Wx_Precip ? 0 : (pick < _Wx_Precip + _Wx_Sand ? 1 : 2);   // 0 вода, 1 пісок, 2 попіл

                float bottom = _Cora_TerrainMin - 1.0;
                float top = _Cora_TerrainMax + 0.45 * arena + 3.0;   // ×1.5 вище, ніж було
                float height = max(top - bottom, 1.0);
                float2 wdir = dot(_Cora_WindDir.xy, _Cora_WindDir.xy) > 1e-4 ? normalize(_Cora_WindDir.xy) : float2(1, 0);
                float t = _Wx_Time;
                float storm = _Wx_Storm;

                float fall, drift, run;
                if (type == 0) { fall = (8.0 + 6.0 * storm) * k * (0.8 + 0.4 * h2.x); drift = (0.6 + 5.0 * _Wx_Wind) * k; run = (0.6 * t + 5.0 * _Wx_WindRun) * k; }
                else if (type == 1) { float m = k * (0.7 + 0.6 * h2.y); fall = 0.5 * k * (h2.x - 0.4); drift = (4.0 + 9.0 * _Wx_Wind) * m; run = (4.0 * t + 9.0 * _Wx_WindRun) * m; }
                else { fall = 0.7 * k * (0.7 + 0.6 * h2.x); drift = (0.4 + 1.5 * _Wx_Wind) * k; run = (0.4 * t + 1.5 * _Wx_WindRun) * k; }

                float yy = frac(h.z - t * fall / height);
                float3 c;
                c.y = bottom + yy * height;
                float2 xz01 = frac(h.xy + h2.zw * 7.0 + wdir * (run / arena));
                c.xz = (xz01 - 0.5) * arena;

                float h01 = (c.y - _Cora_TerrainMin) / max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5);
                bool snow = type == 0 && _Wx_SnowType > 0.5;   // один тип на сцену: або сніг, або дощ
                if (snow)
                {
                    float sf = (1.1 + 0.8 * storm) * k * (0.7 + 0.6 * h2.x);
                    yy = frac(h.z - t * sf / height);
                    c.y = bottom + yy * height;
                    float sw = t * (0.8 + h2.z) + h.x * 6.2832;
                    c.xz += float2(sin(sw), cos(sw * 1.3)) * 0.25 * k;
                }
                if (type == 1)
                {
                    // Піщана буря — на всю висоту, густіше внизу; трохи «хвилюється» вгору-вниз.
                    float hy = pow(frac(h.z + sin(t * 0.4 + h2.z * 6.0) * 0.03), 1.6);
                    c.y = bottom + hy * height;
                    yy = hy;
                }
                if (type == 2) { float sw = t * (1.1 + h2.z) + h.x * 6.2832; c.xz += float2(sin(sw), cos(sw * 0.8)) * 0.3 * k; }

                if (_Cora_HasWater > 0.5 && c.y < WaterAt(c.xz)) return Hidden();
                // Під літаючим островом опадів немає (він укриває) — вони лягають на його верх.
                if (c.y < IslandTopAt(c.xz) - 0.05) return Hidden();

                float2 e2 = min(xz01, 1.0 - xz01);
                // Угорі — плавне розчинення за верхні ~13 % висоти (діорама: опади не «обрізані» площиною).
                float edge = smoothstep(0.0, 0.04, min(e2.x, e2.y)) * smoothstep(0.0, 0.13, 1.0 - yy) * smoothstep(0.0, 0.03, yy);
                // Пориви: смуги густішої зливи / заметілі / пилу, що біжать за вітром.
                float gust = N2((c.xz - wdir * _Wx_WindRun * 6.0 * k) / (9.0 * k));
                float sheet = lerp(1.0, saturate(0.35 + 1.3 * gust), saturate(storm * 1.2));

                half3 lightC = LightTint();
                if (type == 0 && !snow)
                {
                    float3 camPos = GetCameraPositionWS();
                    float px = PixelSize(c);
                    float3 vel = float3(wdir.x * drift, -fall, wdir.y * drift);
                    float3 axis = normalize(vel);
                    float3 side = normalize(cross(axis, normalize(camPos - c)) + 1e-5);
                    float len = 0.45 * k * (0.7 + 0.6 * h2.z) * (1.0 + 0.8 * storm);
                    len = max(len, px * 10.0);
                    float wd = 0.013 * k;
                    float wEff = max(wd, px * 1.5);
                    half4 col = _RainColor;
                    col.a *= pow(wd / wEff, 0.3) * (0.85 + 0.3 * storm) * edge * sheet;   // помірно: 50 тис. світлих смуг інакше «висвітлюють» кадр
                    col.rgb *= lightC;
                    Varyings o;
                    o.corner = v.corner;
                    o.kind = 0;
                    o.color = col;
                    o.positionCS = TransformWorldToHClip(c + side * v.corner.x * wEff + axis * v.corner.y * len * 0.5);
                    return o;
                }
                half4 col; float r; half kind;
                if (snow) { r = 0.05 * k * (0.6 + 0.8 * h2.z) * (1.0 + 0.3 * storm); col = _SnowColor; kind = 1; }
                else if (type == 1)
                {
                    bool veil = h2.w < 0.22;
                    r = veil ? 2.2 * k * (0.6 + 0.8 * h2.z) : 0.03 * k;
                    col = _SandColor;
                    col.a *= veil ? 0.12 : 0.85;
                    kind = veil ? 1 : 2;
                }
                else { r = 0.05 * k * (0.6 + 0.8 * h2.z); col = _AshColor; kind = 2; }
                col.rgb *= lightC;
                col.a *= edge * sheet;
                return Billboard(c, v.corner, r, col, kind);
            }

            // ---------------- Життя (тиха погода) ----------------
            Varyings Life(Attributes v, float4 h, float4 h2, float arena, float k)
            {
                float total = _Wx_Pollen + _Wx_Fireflies + _Wx_Butterflies + _Wx_Leaves;   // частки вже зменшені в WeatherDirector
                // Густота на квадратний метр однакова на будь-якій арені: кількість ∝ площі (весь бюджет — на арені 120 м).
                float densityK = clamp((arena / 120.0) * (arena / 120.0), 0.03, 1.0);
                if (total < 0.001 || _Wx_GroundParams.y < 0.5 || v.id.x > saturate(total) * densityK) return Hidden();
                float pick = h.y * total;
                int type = pick < _Wx_Pollen ? 0 : (pick < _Wx_Pollen + _Wx_Fireflies ? 1 : (pick < _Wx_Pollen + _Wx_Fireflies + _Wx_Butterflies ? 2 : 3));
                float t = _Wx_Time;
                if (type == 3)
                {
                    // Листопад. Weather ≤ 0 — листя падає з крон (~1.4–3.6 м) просто вниз; > 0 — летить за напрямом і силою вітру;
                    // далі поступово (до ~+0.9) поводиться як у шторм: носить по всій діорамі до ~п'ятої частини арени вгору,
                    // швидко, з вихорами й підкиданням поривами. Обидва рухи рахуються й змішуються — перехід плавний.
                    float stormy = smoothstep(0.4, 0.9, _Wx_Storm);
                    float2 wdir = dot(_Cora_WindDir.xy, _Cora_WindDir.xy) > 1e-4 ? normalize(_Cora_WindDir.xy) : float2(1, 0);
                    // — спокійне падіння: кожен листок за кожен цикл падіння «народжується» в новому місці біля дерев
                    //   (точка з хешу циклу, приймається з імовірністю = густоті листяних дерев) і падає з крони,
                    //   за погоди > 0 — зноситься вітром лише за час свого падіння. Над водою, полями й дахами не з'являється.
                    // Рахуємо лише потрібний рух (на перехідних погодах — обидва й змішуємо).
                    float3 pC = 0, pS = 0;
                    half edgeC = 0, edgeS = 0;
                    UNITY_BRANCH if (stormy < 0.99)
                    {
                        float driftK = smoothstep(0.0, 0.1, _Wx_Storm);
                        float Hc = 3.6 * k;
                        float fallN = (0.55 + 0.4 * h2.x) * k / Hc;                       // частка висоти за секунду
                        float phaseC = h.z - t * fallN;
                        float cyc = floor(phaseC);
                        float yyC = phaseC - cyc;                                         // 1 — у кроні, 0 — на землі
                        float4 hb = WxHash42(float2(cyc * 0.731 + h.x * 97.0, h.y * 131.0 + cyc * 0.17));
                        float2 baseC = (hb.xy - 0.5) * arena * 0.94;
                        float treeC = TreeAt(baseC);
                        float elapsed = (1.0 - yyC) / max(fallN, 1e-3);                  // с від відриву листка
                        float2 driftC = wdir * (0.4 + 3.0 * _Wx_Wind) * driftK * elapsed * k * (0.7 + 0.6 * h2.y);
                        float swC = t * (1.5 + h2.w) + h.x * 6.2832;
                        pC.xz = baseC + driftC + float2(sin(swC), cos(swC * 0.7)) * (0.06 + 0.24 * driftK) * k;
                        pC.y = GroundAt(pC.xz) + (0.2 + yyC * (1.2 + 2.2 * h2.z)) * k;     // з крон ~1.4–3.6 м
                        float2 xzC01 = saturate(pC.xz / arena + 0.5);
                        float2 eC = min(xzC01, 1.0 - xzC01);
                        edgeC = smoothstep(0.0, 0.03, min(eC.x, eC.y)) * smoothstep(0.0, 0.1, 1.0 - yyC) * smoothstep(0.0, 0.05, yyC)
                                   * step(hb.z, treeC * 1.4);                             // лише біля листяних дерев
                    }
                    UNITY_BRANCH if (stormy > 0.01)
                    {
                        // — шторм
                        float Hs = 0.2 * arena + 1.5 * k;
                        float yyS = frac(h.z - t * (0.35 + 0.5 * h2.x) * k * (1.0 - 0.5 * _Wx_Wind) / Hs);
                        float runS = (1.0 * t + 9.0 * _Wx_WindRun) * k * (0.7 + 0.6 * h2.y);
                        float2 xzS01 = frac(h.xz + h2.xy * 3.0 + wdir * runS / arena);
                        float swS = t * (2.0 + 2.0 * h2.w) + h.x * 6.2832;
                        pS.xz = (xzS01 - 0.5) * arena * 0.96 + float2(sin(swS), cos(swS * 0.8)) * (0.6 + 1.2 * _Wx_Wind) * k;
                        float gS = GroundAt(pS.xz);
                        float lift = sin(t * (0.9 + h2.z) + h.y * 6.2832) * (0.6 + 1.6 * _Wx_Wind) * k
                                   + (N2(pS.xz / (8.0 * k) - wdir * _Wx_WindRun * 0.6) - 0.5) * 3.0 * k * _Wx_Wind;
                        pS.y = max(gS + 0.3 * k + yyS * Hs + lift, gS + 0.1 * k);
                        float2 eS = min(xzS01, 1.0 - xzS01);
                        edgeS = smoothstep(0.0, 0.03, min(eS.x, eS.y)) * smoothstep(0.0, 0.13, 1.0 - yyS) * smoothstep(0.0, 0.05, yyS);
                        // У шторм листя зносить із лісу: густіше там, де проти вітру є дерева (кілька точок уздовж вітру).
                        float upw = max(max(TreeAt(pS.xz - wdir * 3.0 * k), TreeAt(pS.xz - wdir * 9.0 * k)), TreeAt(pS.xz - wdir * 18.0 * k));
                        edgeS *= smoothstep(0.05, 0.35, upw);
                    }

                    if (stormy >= 0.99) pC = pS;
                    if (stormy <= 0.01) pS = pC;
                    float3 cL = lerp(pC, pS, stormy);
                    if (_Cora_HasWater > 0.5 && cL.y < WaterAt(cL.xz) + 0.05) return Hidden();
                    // Під час змішування кожен рух «перескакує» на краю арени у свій момент — гасимо обидва краї.
                    half edgeL = stormy < 0.01 ? edgeC : (stormy > 0.99 ? edgeS : min(edgeC, edgeS));
                    // Колір — як у листя дерев цього клімату, лише підфарбований у жовтогарячий (у кожного листка — трохи по-своєму),
                    // і приглушений, щоб не «світився» на тлі сцени.
                    half3 tone = TreeLeafTone() * (0.85 + 0.3 * h2.z);
                    half3 leaf = lerp(tone, half3(0.80, 0.48, 0.14) * (0.9 + 0.2 * h2.w), 0.22 + 0.25 * h2.x);
                    half4 colL = half4(leaf * LightTint() * 0.55, edgeL);
                    float flip = cos(t * (3.0 + 3.0 * h.w) + _Wx_WindRun * (2.0 + 4.0 * h.w) + h.y * 20.0);   // кружляння: з вітром — частіше (без стрибків фази)
                    float2 crL = float2(v.corner.x * max(abs(flip), 0.15), v.corner.y);
                    Varyings oL = Billboard(cL, crL, 0.06 * k, colL, 4);
                    oL.corner = v.corner;
                    return oL;
                }
                // Повільне блукання навколо своєї точки.
                float2 home = (frac(h.xz + h2.xy * 3.0) - 0.5) * arena * 0.96;
                float wander = (type == 2 ? 1.6 : 0.8) * k;
                float sp = type == 2 ? 0.35 : 0.15;
                float2 off = float2(N2(float2(t * sp, h.x * 50.0)) - 0.5, N2(float2(h.y * 50.0, t * sp)) - 0.5) * 2.0 * wander;
                float3 c;
                c.xz = home + off;
                float g = max(GroundAt(c.xz), IslandTopAt(c.xz));   // над островом — над його верхом
                // Висота польоту — до ~2.5× вищої, ніж раніше (більшість ближче до землі).
                float hz2 = h2.z * h2.z;
                float lift = type == 0 ? lerp(0.4, 7.5, hz2) : (type == 1 ? lerp(0.3, 3.5, hz2) : lerp(0.4, 3.8, hz2));
                c.y = g + lift * k + sin(t * (0.7 + h2.w) + h.x * 6.2832) * 0.15 * k;
                if (_Cora_HasWater > 0.5 && g < WaterAt(c.xz) + 0.05) return Hidden();   // над водою не літають

                if (type == 0)
                {
                    half4 col = half4(1.0, 0.97, 0.85, 0.7);
                    col.rgb *= LightTint();
                    return Billboard(c, v.corner, 0.018 * k, col, 2);
                }
                if (type == 1)
                {
                    float pulse = saturate(sin(t * (1.3 + h2.w) + h.z * 6.2832) * 0.8 + 0.4);
                    half dark = lerp(0.25, 1.0, _Wx_Dark);                                   // удень — тьмяні, у сутінках — яскраві
                    half4 col = half4(_FireflyColor.rgb * (0.4 + pulse) * dark, pulse * lerp(0.5, 1.0, _Wx_Dark));
                    return Billboard(c, v.corner, 0.035 * k, col, 1);
                }
                // Метелик: махає крилами (ширина квадрата), колір — з кількох.
                float flap = 0.25 + 0.75 * abs(sin(t * 11.0 + h.x * 20.0));
                float hc = h2.x;
                half3 wing = hc < 0.3 ? half3(1.0, 0.95, 0.85) : hc < 0.55 ? half3(1.0, 0.82, 0.25) : hc < 0.8 ? half3(1.0, 0.55, 0.2) : half3(0.45, 0.6, 1.0);
                // Метелик — звичайне (не світне) забарвлення: тон крила × світло, темніше за небо, з темними краями (у frag).
                half4 col = half4(wing * LightTint() * 0.62, 1.0);
                float2 cr = float2(v.corner.x * flap, v.corner.y);
                Varyings o = Billboard(c, cr, 0.07 * k, col, 3);
                o.corner = v.corner;
                return o;
            }

            Varyings vert(Attributes v)
            {
                float idx = v.id.x;
                float4 h = WxHash42(float2(idx * 7919.0 + 0.5, v.id.y * 104.729 + 1.3));
                float4 h2 = WxHash42(h.zw * 311.7 + idx * 17.0);
                g_lodHash = frac(h.w * 7.13 + h2.w * 3.71);
                float arena = max(_World_ArenaSize, 4.0);
                float k = pow(arena / 40.0, 0.6);
                if (_Mode < 0.5) return Weather(v, h, h2, arena, k);
                return Life(v, h, h2, arena, k);
            }

            half4 frag(Varyings i) : SV_Target
            {
                half a;
                float d = dot(i.corner, i.corner);
                if (i.kind < 0.5) a = (1.0 - abs(i.corner.x)) * (1.0 - i.corner.y * i.corner.y);   // смуга
                else if (i.kind < 1.5) { a = saturate(1.0 - d); a *= a; }                         // м'який диск
                else if (i.kind < 2.5) a = 1.0 - smoothstep(0.5, 1.0, d);                         // цятка
                else if (i.kind > 3.5)
                {
                    // Листок: витягнутий еліпс із загостреними кінцями.
                    float2 q = float2(i.corner.x * 1.8, i.corner.y);
                    a = 1.0 - smoothstep(0.7, 1.0, dot(q, q) + abs(i.corner.y) * 0.3);
                }
                else
                {
                    // Два крила: дві еліпсоїдні плями по боках.
                    float2 q = float2(abs(i.corner.x) - 0.5, i.corner.y * 0.8);
                    float r2 = dot(q, q) * 1.6;
                    a = 1.0 - smoothstep(0.35, 0.5, r2);
                    a *= i.color.a;
                    clip(a - 0.003);
                    return half4(i.color.rgb * lerp(1.0, 0.45, smoothstep(0.2, 0.42, r2)), a);   // темна облямівка крил
                }
                a *= i.color.a;
                clip(a - 0.003);
                return half4(i.color.rgb, a);
            }
            ENDHLSL
        }
    }
}

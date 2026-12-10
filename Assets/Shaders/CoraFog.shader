// Туман і мла Cora (Пакет 3, Етапи 1–2) — CoraFogFeature: два проходи.
//   Прохід 1 «Volumetric» (¼ роздільності): крок по променю всередині арени (16 кроків, зсув шумом) — оптична товща
//     туману й мли та частка, освітлена сонцем (тінь сонця з shadow map × тіні хмар) → промені світла в тумані.
//   Проходи 2–3 «Blur»: розмиття 7×7 (по осях) з урахуванням глибини у ¼ роздільності — без «квадратиків» і шуму кроків.
//   Прохід 0 «Composite» (повна роздільність): підвищення з урахуванням глибини, кольори туману й мли (як в Етапі 1),
//     освітлення сонцем з фазовою функцією (сяйво назустріч сонцю), веселка, марево.
// • Штиль (_Wx_Fog): висотний туман — найгустіший над водою й у низинах, пагорби й вежі стирчать; клаптями (шум).
// • Буря: рівномірна мла, колір за типом опадів (дощ — сіро-блакитна, пісок — вохриста, попіл — сіра, сніг — біла).
// Туман лише всередині об'єму арени й лише на геометрії діорами — фон (порожнеча довкола) не чіпаємо.
// Без проходу 1 (туману й мли немає) — прохід 0 лише веселка й марево.
Shader "Hidden/Cora/Fog"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off ZTest Always Cull Off Blend Off

        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "CoraWeather.hlsl"

            float _World_ArenaSize, _World_SurfClimate, _World_SurfSnow, _World_Inland;
            float _Cora_TerrainMin, _Cora_TerrainMax, _Cora_WaterLevel, _Cora_HasWater;
            float4 _Cora_WindDir;
            float _Cora_StormDark;
            float _World_SeaDry;
            TEXTURE2D(_Cora_WaterMap); SAMPLER(sampler_Cora_WaterMap);
            float4 _Cora_WaterMapParams;   // x — половина сторони арени, y — 1: карта активна (річка з похилою водою)
            float _Cora_CaveLakeLevel;     // рівень води в печері; -1e6 — суха
            float4 _Cora_CaveBound;        // xyz — центр сфери печери, w — радіус (0 — печери немає)
            float _Cora_CaveCeilY;         // склепіння зали
            TEXTURE2D(_Wx_Ground); SAMPLER(sampler_Wx_Ground);   // R — земля, G — верх літаючого острова (WeatherDirector)
            float4 _Wx_GroundParams;       // x — половина сторони арени, y — карта є, z — є острови

            // Рівень води в точці (море / озеро — один рівень; річка каньйону — з карти), з підйомом від дощу.
            float FogWaterLevel(float2 xz)
            {
                if (_Cora_WaterMapParams.y < 0.5) return _Cora_WaterLevel + _Wx_Rise;
                float2 uv = saturate(xz / (2.0 * _Cora_WaterMapParams.x) + 0.5);
                return SAMPLE_TEXTURE2D_LOD(_Cora_WaterMap, sampler_Cora_WaterMap, uv, 0).r + _Wx_Rise;
            }   // сила затемнення: дощ / сніг 0.7, пісок 0.6 (AtmosphereSettings)

            float FogHash(float3 p) { p = frac(p * 0.1031); p += dot(p, p.zyx + 31.32); return frac((p.x + p.y) * p.z); }
            float FogNoise(float3 p)
            {
                float3 i = floor(p), f = frac(p); f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(FogHash(i), FogHash(i + float3(1, 0, 0)), f.x), lerp(FogHash(i + float3(0, 1, 0)), FogHash(i + float3(1, 1, 0)), f.x), f.y),
                            lerp(lerp(FogHash(i + float3(0, 0, 1)), FogHash(i + float3(1, 0, 1)), f.x), lerp(FogHash(i + float3(0, 1, 1)), FogHash(i + float3(1, 1, 1)), f.x), f.y), f.z);
            }

            half Luma(half3 c) { return dot(c, half3(0.299, 0.587, 0.114)); }

            TEXTURE2D(_CoraVolTex); SAMPLER(sampler_CoraVolTex);   // глобальна текстура з RenderGraph (після розмиття)
            float4 _CoraVolTexel;                                   // 1/w, 1/h, w, h низькороздільної текстури
            float _CoraVolOn;

            // Спільні параметри туману (ті самі, що й в Етапі 1 — щоб вигляд, який ти налаштував, лишився).
            struct FogParams { float base, H, d0, haze, distHaze; float3 bmin, bmax; float arena; };
            FogParams GetFog()
            {
                FogParams f;
                f.arena = max(_World_ArenaSize, 4.0);
                float halfA = f.arena * 0.5;
                float range = max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5);
                f.bmin = float3(-halfA, _Cora_TerrainMin - 1.0, -halfA);
                f.bmax = float3(halfA, _Cora_TerrainMax + 0.3 * f.arena, halfA);
                f.base = _Cora_HasWater > 0.5 ? _Cora_WaterLevel + _Wx_Rise : _Cora_TerrainMin + 0.08 * range;
                f.H = max(0.16 * range, 1.2);
                float fogAmt = _Wx_Fog * 0.12;                                   // −1 — як було на −0.3 в першій версії
                f.d0 = fogAmt * 0.9 / f.H;
                f.distHaze = fogAmt * 0.25 / f.arena;
                float hzRain = min(_Wx_Precip * (0.9 + 0.9 * _Wx_Storm), 0.29), hzSand = _Wx_Sand * 1.4, hzAsh = _Wx_Ash * 1.4;
                f.haze = (hzRain + hzSand + hzAsh) * 1.4 / f.arena;
                return f;
            }

            bool BoxHit(float3 ro, float3 rd, FogParams f, float hitT, out float t0, out float t1)
            {
                float3 inv = 1.0 / (rd + (abs(rd) < 1e-6) * 1e-6);
                float3 ta = (f.bmin - ro) * inv, tb = (f.bmax - ro) * inv;
                float3 tmin = min(ta, tb), tmax = max(ta, tb);
                t0 = max(max(max(tmin.x, tmin.y), tmin.z), 0.0);
                t1 = min(min(min(tmax.x, tmax.y), tmax.z), hitT);
                return t1 > t0;
            }

            float RawDepth(float2 uv, out bool background)
            {
                float rawD = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    background = rawD < 1e-6;
                #else
                    background = rawD > 1.0 - 1e-6;
                    rawD = lerp(UNITY_NEAR_CLIP_VALUE, 1, rawD);
                #endif
                return rawD;
            }
        ENDHLSL

        Pass
        {
            Name "CoraFogComposite"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float rawD = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    bool background = rawD < 1e-6;
                #else
                    bool background = rawD > 1.0 - 1e-6;
                    rawD = lerp(UNITY_NEAR_CLIP_VALUE, 1, rawD);
                #endif

                // Марево над гарячим піском: дрібне тремтіння зображення, сильніше вдалині.
                float2 suv = uv;
                UNITY_BRANCH if (_Wx_Mirage > 0.01 && !background)
                {
                    float3 wpM = ComputeWorldSpacePosition(uv, rawD, UNITY_MATRIX_I_VP);
                    float distM = distance(wpM, GetCameraPositionWS());
                    float amt = 1.35 * _Wx_Mirage * saturate(distM / max(_World_ArenaSize * 1.6, 8.0));
                    suv += float2(sin(uv.y * 170.0 + _Wx_Time * 4.3) * 0.0007, sin(uv.y * 260.0 - _Wx_Time * 6.1) * 0.0013) * amt;
                }
                half4 col = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, suv);

                // «Грозовий» тон бурі тепер у Volume (AtmosphereDirector: експозиція, насиченість, баланс білого).
                half storm = saturate(_Wx_Storm);
                float3 wp = ComputeWorldSpacePosition(uv, rawD, UNITY_MATRIX_I_VP);
                float3 ro = GetCameraPositionWS();
                float3 rd = wp - ro;
                float hitT = length(rd);
                rd /= max(hitT, 1e-4);
                if (background) hitT = 1e6;

                // Веселка (Етап 2): дуга, «поставлена» в арені — вертикальна площина навпроти сонця, а не кут від камери.
                // Обертаєш камеру — дуга стоїть на місці над діорамою; спереду неї геометрія закриває, позаду — підфарбовує.
                UNITY_BRANCH if (_Wx_Rainbow > 0.005 && _Wx_SunDir.w > 0.5)
                {
                    float arenaR = max(_World_ArenaSize, 4.0);
                    float3 sf = normalize(_Wx_SunDir.xyz);
                    float2 a = dot(sf.xz, sf.xz) > 1e-4 ? normalize(sf.xz) : float2(0.0, 1.0);   // куди світить сонце
                    float rangeR = max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5);
                    float baseY = _Cora_HasWater > 0.5 ? _Cora_WaterLevel + _Wx_Rise : _Cora_TerrainMin + 0.1 * rangeR;
                    float3 C = float3(a.x, 0.0, a.y) * (arenaR * 0.12) + float3(0.0, baseY, 0.0);
                    float3 N = float3(a.x, 0.0, a.y);
                    float R = arenaR * 0.40, wB = arenaR * 0.045;
                    float dn = dot(rd, N);
                    float tP = abs(dn) > 1e-4 ? dot(C - ro, N) / dn : -1.0;
                    UNITY_BRANCH if (tP > 0.0 && tP < hitT)
                    {
                        float3 q = ro + rd * tP;
                        float r = length(q - C);
                        float x1 = (r - (R - wB)) / wB;                              // 0 — фіолетовий (усередині), 1 — червоний
                        float x2 = (R + 2.4 * wB - r) / (1.4 * wB);                  // вторинна — кольори навпаки, блідіша
                        half3 bow = 0;
                        UNITY_BRANCH if (x1 > -0.2 && x1 < 1.2)
                        {
                            float hue = 0.78 * (1.0 - saturate(x1));
                            half3 c = saturate(abs(frac(hue + float3(1.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0);
                            bow += c * smoothstep(-0.15, 0.2, x1) * (1.0 - smoothstep(0.8, 1.15, x1));
                        }
                        UNITY_BRANCH if (x2 > -0.2 && x2 < 1.2)
                        {
                            float hue = 0.78 * (1.0 - saturate(x2));
                            half3 c = saturate(abs(frac(hue + float3(1.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0);
                            bow += c * smoothstep(-0.15, 0.2, x2) * (1.0 - smoothstep(0.8, 1.15, x2)) * 0.35;
                        }
                        half above = smoothstep(0.0, 0.12 * R, q.y - baseY);                                  // ноги дуги — з води / землі
                        half inside = 1.0 - smoothstep(0.42 * arenaR, 0.5 * arenaR, max(abs(q.x), abs(q.z)));   // лише над ареною
                        float2 rdh = rd.xz / max(length(rd.xz), 1e-4);
                        half facing = smoothstep(-0.1, 0.5, dot(rdh, a));                                     // сонце — за спиною
                        col.rgb += bow * 0.7 * _Wx_Rainbow * above * inside * facing * saturate(_Wx_SunColor.rgb + 0.4);
                    }
                }
                // Тло (небо) — без туману; але коли світ розчиняється (Verticality → ±1), серпанок видно й на тлі.
                if (background && max(WxVoidCave(), WxVoidIsle()) < 1e-3) return col;

                // ---------- Туман і мла: товща й освітленість — з проходу 1 (¼ роздільності), підвищення з урахуванням глибини ----------
                if (_CoraVolOn < 0.5) return col;
                float4 vol;
                {
                    // 4 сусідні низькороздільні texel-и; вага — білінійна × близькість глибини (без ореолів на силуетах).
                    float2 lowPx = uv * _CoraVolTexel.zw - 0.5;
                    float2 base = floor(lowPx), fr = lowPx - base;
                    float myEye = LinearEyeDepth(rawD, _ZBufferParams);
                    vol = 0; float wsum = 0;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        float2 o = float2(k & 1, k >> 1);
                        float2 tuv = (base + o + 0.5) * _CoraVolTexel.xy;
                        float bw = (o.x > 0.5 ? fr.x : 1.0 - fr.x) * (o.y > 0.5 ? fr.y : 1.0 - fr.y);
                        bool bgK;
                        float dK = RawDepth(tuv, bgK);
                        float eK = bgK ? 1e6 : LinearEyeDepth(dK, _ZBufferParams);
                        float dw = 1.0 / (1e-3 + abs(eK - myEye) / max(myEye, 0.1) * 20.0);
                        float w = bw * dw + 1e-5;
                        vol += SAMPLE_TEXTURE2D_LOD(_CoraVolTex, sampler_CoraVolTex, tuv, 0) * w;
                        wsum += w;
                    }
                    vol /= wsum;
                }
                float Tc = exp(-vol.r), Th = exp(-vol.g);
                half lit = vol.b;                                                   // частка, освітлена сонцем (тіні — промені)
                if (Tc * Th > 0.999) return col;

                // Колір туману — білий / молочний (як в Етапі 1), підфарбований небом біля горизонту в напрямку погляду.
                half lightK = saturate(0.5 * Luma(_Wx_SunColor.rgb) + 0.4 * Luma(_Wx_SkyColor.rgb) + 0.45);
                half3 calmC = lerp(half3(0.90, 0.93, 0.97), half3(0.97, 0.95, 0.90), saturate(_World_SurfClimate * 1.5 + 0.3));
                calmC *= max(lightK, 0.8);
                half3 skyH = WxSky(float3(rd.x, 0.05, rd.z));
                calmC = lerp(calmC, skyH * 1.05, 0.45);
                // Етап 2: освітлення сонцем — фазова функція (сяйво назустріч сонцю) × освітлена частка; у тіні — лише небо.
                float cosT = dot(rd, -normalize(_Wx_SunDir.xyz));
                float g = 0.55;
                float hg = (1.0 - g * g) / pow(max(1.0 + g * g - 2.0 * g * cosT, 1e-3), 1.5) / 12.566;
                half sunLight = (0.55 + 3.0 * hg) * lit * _Wx_SunDir.w;
                half3 lightTerm = lerp(half3(0.62, 0.66, 0.72), saturate(_Wx_SunColor.rgb) * 1.1, saturate(sunLight));
                half3 tint = lightTerm / max(Luma(lightTerm), 0.3);
                calmC *= lerp(half3(1, 1, 1), tint, 0.85) * lerp(0.72, 1.15, saturate(sunLight));   // тінь 0.72, проти сонця 1.15

                float snowShare = _Wx_SnowType;
                float hzRain = min(_Wx_Precip * (0.9 + 0.9 * _Wx_Storm), 0.29), hzSand = _Wx_Sand * 1.4, hzAsh = _Wx_Ash * 1.4;
                half3 rainC = lerp(half3(0.55, 0.61, 0.68), half3(0.90, 0.92, 0.95), snowShare);
                half3 stormC = (rainC * hzRain + half3(0.82, 0.64, 0.42) * hzSand + half3(0.42, 0.40, 0.40) * hzAsh) / max(hzRain + hzSand + hzAsh, 1e-4);
                stormC *= lightK * lerp(1.0, 0.8, storm) * lerp(0.85, 1.1, lit);

                // Спершу туман штилю, потім мла. Мла дощу й попелу лише темнить; піщана — тонує у вохру.
                col.rgb = col.rgb * Tc + calmC * (1.0 - Tc);
                half sandShare = hzSand / max(hzRain + hzSand + hzAsh, 1e-4);
                half3 hazeC = lerp(min(stormC, col.rgb), stormC, sandShare);
                // Затемнення мли — 0.6× (дощ, сніг, пісок): яскравість мли = 0.6·її + 0.4·сцени, відтінок той самий.
                half lc = Luma(col.rgb), lh = Luma(hazeC);
                if (lh < lc) hazeC *= lerp(1.0, lc / max(lh, 1e-3), 1.0 - _Cora_StormDark);
                col.rgb = col.rgb * Th + hazeC * (1.0 - Th);
                return col;
            }
            ENDHLSL
        }

        Pass
        {
            Name "CoraFogVolumetric"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment fragVol
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            float _CoraVolSteps;

            // Interleaved gradient noise — зсув початку кроку (менше «сходинок» при 16 кроках).
            float IGN(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }

            // R — оптична товща туману штилю, G — мли, B — частка, освітлена сонцем (зважена на внесок у колір), A — 1.
            float4 fragVol(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                bool background;
                float rawD = RawDepth(uv, background);
                float voidCave = WxVoidCave(), voidIsle = WxVoidIsle();
                if (background && voidCave + voidIsle < 1e-3) return float4(0, 0, 1, 1);
                float3 wp = ComputeWorldSpacePosition(uv, rawD, UNITY_MATRIX_I_VP);   // тло — точка на далекій площині
                float3 ro = GetCameraPositionWS();
                float3 rd = wp - ro;
                float hitT = length(rd);
                rd /= max(hitT, 1e-4);
                FogParams f = GetFog();
                float t0, t1;
                if (!BoxHit(ro, rd, f, hitT, t0, t1)) return float4(0, 0, 1, 1);

                int steps = (int)clamp(_CoraVolSteps, 4.0, 48.0);
                float dt = (t1 - t0) / steps;
                float t = t0 + dt * IGN(input.positionCS.xy);
                float2 drift = _Cora_WindDir.xy * _Wx_Time * 0.15;
                float odC = 0, odH = 0, litSum = 0, wSum = 0;
                [loop] for (int i = 0; i < steps; i++)
                {
                    float3 p = ro + rd * t;
                    float patchy = 0.45 + 1.1 * FogNoise(float3(p.x + drift.x, f.base * 2.0, p.z + drift.y) * (0.5 / f.H));
                    // Нижче рівня туману густина не росте (інакше низький вхід у печеру «заливало» суцільним туманом).
                    float sc = f.d0 * patchy * exp(-clamp((p.y - f.base) / f.H, 0.0, 60.0)) + f.distHaze;
                    // Штиль і на літаючих островах: свій низовий шар від верху острова (тонший за шар землі).
                    UNITY_BRANCH if (f.d0 > 0.0 && _Wx_GroundParams.z > 0.5)
                    {
                        float2 guv = saturate(p.xz / (2.0 * max(_Wx_GroundParams.x, 1.0)) + 0.5);
                        float iTop = SAMPLE_TEXTURE2D_LOD(_Wx_Ground, sampler_Wx_Ground, guv, 0).g;
                        float Hi = clamp(0.05 * f.arena, 1.5, 5.0);
                        if (iTop > -1e3 && p.y > iTop - 0.3)
                            sc += f.d0 * f.H / Hi * 0.8 * patchy * exp(-min((p.y - iTop) / Hi, 60.0));
                    }
                    float sh = f.haze;
                    // Печера: свій низовий туман зали (від долівки / озера до ~половини склепіння), без мли дощу й без далекої мли.
                    float3 cd = p - _Cora_CaveBound.xyz;
                    bool inCave = _Cora_CaveBound.w > 0.0 && dot(cd, cd) < _Cora_CaveBound.w * _Cora_CaveBound.w && p.y < _Cora_CaveCeilY;
                    float waterY = -1e6;
                    if (inCave)
                    {
                        float caveBase = _Cora_CaveLakeLevel > -1e5 ? _Cora_CaveLakeLevel : _Cora_CaveBound.y - 0.6 * _Cora_CaveBound.w;
                        float caveH = max((_Cora_CaveCeilY - caveBase) * 0.45, 0.8);
                        sc = f.d0 * 0.8 * patchy * exp(-max(p.y - caveBase, 0.0) / caveH);
                        sh = 0.0;
                        waterY = _Cora_CaveLakeLevel;
                    }
                    else if (_Cora_HasWater > 0.5 && _World_SeaDry < 0.5) waterY = FogWaterLevel(p.xz);
                    // Під водою туману й мли немає.
                    float above = step(waterY, p.y);
                    sc *= above; sh *= above;
                    // Серпанок розчинення (Verticality → ±1): V → −1 — оболонка довкола печери (там, де зникає скеля);
                    // V → +1 — «море хмар» унизу, під островами (замість землі). Білий, як туман штилю.
                    float mistD = 0.05 / max(f.arena / 40.0, 0.25);
                    if (voidCave > 0.0 && !inCave && _Cora_CaveBound.w > 0.0)
                    {
                        float rc = length(cd) / _Cora_CaveBound.w;
                        sc += voidCave * mistD * smoothstep(2.4, 1.0, rc) * smoothstep(0.7, 1.05, rc) * (0.6 + 0.8 * patchy);
                    }
                    if (voidIsle > 0.0)
                    {
                        float yC = _Cora_TerrainMin + 0.1 * max(_Cora_TerrainMax - _Cora_TerrainMin, 0.5);
                        sc += voidIsle * mistD * exp(-max(p.y - yC, 0.0) / (0.3 * f.arena)) * (0.6 + 0.8 * patchy);   // ×2.5 вище
                    }
                    float Tnow = exp(-(odC + odH));
                    float w = (sc + sh) * dt * Tnow;
                    // Тінь сонця (shadow map, каскади) × тіні хмар.
                    float vis = MainLightRealtimeShadow(TransformWorldToShadowCoord(p)) * WxCloudShadow(p, f.arena);
                    litSum += w * vis;
                    wSum += w;
                    odC += sc * dt;
                    odH += sh * dt;
                    t += dt;
                }
                return float4(odC, odH, wSum > 1e-6 ? litSum / wSum : 1.0, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "CoraFogBlurH"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment fragBlurH
            float4 BlurVol(float2 uv, float2 dir)
            {
                bool bg0;
                float d0 = RawDepth(uv, bg0);
                float e0 = bg0 ? 1e5 : LinearEyeDepth(d0, _ZBufferParams);
                float4 sum = 0; float ws = 0;
                [unroll] for (int k = -3; k <= 3; k++)
                {
                    float2 tuv = uv + dir * (_CoraVolTexel.xy * k);
                    bool bgK;
                    float dK = RawDepth(tuv, bgK);
                    float eK = bgK ? 1e5 : LinearEyeDepth(dK, _ZBufferParams);
                    float rel = abs(eK - e0) / max(min(eK, e0), 0.1);
                    float w = exp(-k * k / 4.5) * exp(-rel * rel * 600.0);          // Гаус σ=1.5 × схожість глибини
                    sum += SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, tuv, 0) * w;
                    ws += w;
                }
                return sum / max(ws, 1e-5);
            }
            float4 fragBlurH(Varyings input) : SV_Target { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input); return BlurVol(input.texcoord, float2(1, 0)); }
            ENDHLSL
        }

        Pass
        {
            Name "CoraFogBlurV"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment fragBlurV
            float4 BlurVol(float2 uv, float2 dir)
            {
                bool bg0;
                float d0 = RawDepth(uv, bg0);
                float e0 = bg0 ? 1e5 : LinearEyeDepth(d0, _ZBufferParams);
                float4 sum = 0; float ws = 0;
                [unroll] for (int k = -3; k <= 3; k++)
                {
                    float2 tuv = uv + dir * (_CoraVolTexel.xy * k);
                    bool bgK;
                    float dK = RawDepth(tuv, bgK);
                    float eK = bgK ? 1e5 : LinearEyeDepth(dK, _ZBufferParams);
                    float rel = abs(eK - e0) / max(min(eK, e0), 0.1);
                    float w = exp(-k * k / 4.5) * exp(-rel * rel * 600.0);
                    sum += SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, tuv, 0) * w;
                    ws += w;
                }
                return sum / max(ws, 1e-5);
            }
            float4 fragBlurV(Varyings input) : SV_Target { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input); return BlurVol(input.texcoord, float2(0, 1)); }
            ENDHLSL
        }
    }
}

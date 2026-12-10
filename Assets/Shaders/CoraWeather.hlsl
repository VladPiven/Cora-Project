// Погода Cora (Пакет 3, Етап 1): спільні глобальні змінні й функції для шейдерів рельєфу, води, моделей,
// опадів і туману. Значення щокадру задає WeatherDirector (C#).
//
// Дві групи:
//   • видима погода — йде за повзунком Weather І кнопкою Shake (опади в повітрі, бризки, вітер, хвилі, туман);
//   • накопичення — лише за повзунком (мокрість, калюжі, підйом води, сніговий шар, пил, попіл, роса, іній).
#ifndef CORA_WEATHER_INCLUDED
#define CORA_WEATHER_INCLUDED

// ---------- Видима погода (Shake) ----------
float _Wx_Storm;        // 0..1 — сила бурі
float _Wx_Calm;         // 0..1 — штиль
float _Wx_Precip;       // 0..1 — дощ / сніг у повітрі (тип — за висотою, WxSnowLine)
float _Wx_Sand;         // 0..1 — піщана буря
float _Wx_Ash;          // 0..1 — попіл
float _Wx_Wind;         // 0..1 — вітер
float _Wx_Fog;          // 0..1 — туман штилю
float _Wx_SnowBoostVis; // зсув снігової лінії для пластівців у повітрі
float _Wx_SnowType;     // тип водних опадів сцени: 0 — дощ, 1 — сніг (один на сцену, без суміші за висотою)

// ---------- Накопичення (лише повзунок) ----------
float _Wx_Wet;          // 0..1 — мокрі поверхні
float _Wx_Puddle;       // 0..1 — калюжі від дощу
float _Wx_Rise;         // м — підйом води
float _Wx_SnowAcc;      // 0..1 — свіжий сніг (шар до ~0.25 м)
float _Wx_SnowBoost;    // зсув снігової лінії вниз від свіжого снігу
float _Wx_SnowDepth;    // м — найбільша товщина шару (залежить від арени)
float _Wx_Dust;         // 0..1 — пил на поверхнях (піщана буря)
float _Wx_AshAcc;       // 0..1 — сірий наліт попелу
float _Wx_Dew;          // 0..1 — роса (тепло, штиль)
float _Wx_Frost;        // 0..1 — іній (холод, штиль)
float _Wx_Time;         // с — власний час погоди
float _Wx_WindRun;      // ∫ вітер dt — знесення частинок (без стрибків, коли вітер змінюється)
float _Wx_WavePhase;    // ∫ (1 + 1.5·вітер) dt — фаза хвиль
float _Wx_Icicle;       // 0..1 — довжина бурульок (холод вигляду + свіжий сніг)
float _Wx_SmokeShare;   // 0..1 — частка хат, з яких іде дим
float _Wx_Mirage;       // 0..1 — марево над гарячим піском
float _Wx_Pollen, _Wx_Fireflies, _Wx_Butterflies;   // 0..1 — життя в тиху погоду
float _Wx_Leaves;       // 0..1 — листопад (вітер, помірний клімат)
float _Wx_LeafRun;      // ∫ знесення листя вітром dt (лише при Weather > 0)
float _Wx_Rainbow;      // 0..1 — веселка (0 < Weather ≤ 0.2, за seed)
// Світло для частинок і туману — з C# (сонце сцени й небо з ambient probe). У повноекранному проході й у
// процедурних мешах SampleSH / _MainLightColor можуть бути не задані (туман виходив чорним і мерехтів).
float4 _Wx_SunColor;    // rgb — колір × інтенсивність головного світла
float4 _Wx_SkyColor;    // rgb — небо (ambient угорі)
float4 _Wx_SunDir;      // xyz — напрям, куди світить сонце (forward світла), w — 1: сонце є
half3 WxLightTint() { return saturate(_Wx_SunColor.rgb * 0.6 + _Wx_SkyColor.rgb * 0.55 + 0.12); }

// ---------------- Небо (Етап 2, AtmosphereDirector) ----------------
// Один градієнт неба для фону (Cora/Sky), дзеркала води й кольору туману — без перепікання проб відбиттів.
float4 _Wx_SkyZenith, _Wx_SkyHorizon, _Wx_SkyGround;   // rgb — кольори; _Wx_SkyHorizon.a — ширина смуги горизонту
float4 _Wx_SunGlow;                                    // rgb — колір сяйва навколо сонця й заграви, a — сила заграви (схід / захід)
float _Wx_Flash;                                       // 0..1 — спалах блискавки
float _Wx_Overcast;                                    // 0..1 — затягнуте небо (буря)
float _Wx_Dark;                                        // 0..1 — попит на світло (LightScheduler): ранок / вечір / буря

// ---------- Улоговина біля бровки водоспаду (WaterfallBuilder; ті самі формули, що й NotchDepth у C#) ----------
float4 _Cora_Notch[16];      // xyz — бровка, w — глибина D
float4 _Cora_NotchDir[16];   // xy — напрям стоку, z — напівширина w, w — довжина жолоба L
float _Cora_NotchCount;
float CoraNotch(float3 ws)
{
    float off = 0.0;
    int n = (int)min(_Cora_NotchCount, 16.0);
    [loop] for (int i = 0; i < n; i++)
    {
        float4 nt = _Cora_Notch[i], nd = _Cora_NotchDir[i];
        float D = nt.w, w = max(nd.z, 0.05), L = max(nd.w, 0.05);
        float2 dd = ws.xz - nt.xz;
        float a = dot(dd, nd.xy), c = -dd.x * nd.y + dd.y * nd.x;
        float vert = smoothstep(nt.y - 3.0 * D - 0.5, nt.y - 0.5 * D, ws.y);
        float shape = exp(-2.0 * (c / w) * (c / w)) * smoothstep(-L, -0.15 * L, a) * (1.0 - smoothstep(0.0, 0.5 * w, a));
        off += D * shape * vert;
    }
    return off;
}

// ---------- Розчинення світу при Verticality → ±1 (рельєф, моделі, вода, водоспади, серпанок туману) ----------
float _World_Verticality;
float WxVoidCave() { return smoothstep(0.78, 1.0, -_World_Verticality); }   // V → −1: лишається лише печера
float WxVoidIsle() { return smoothstep(0.78, 1.0, _World_Verticality); }    // V → +1: лишаються лише острови

// ---------- Світло в печері ----------
// Ззовні світло заходить лише крізь навмисні отвори (вхід, шахта; капсули від DioramaMeshReactor), не крізь
// зрізи ходів стінками діорами. Решта печери — темна, з власним рівним світлом кольору клімату (як кристали),
// яке не залежить від погоди й часу доби; коли поверхня розчинена (V → −1) — лише воно, сильніше.
float4 _Cora_CaveOpenA[4];    // xyz — кінець a отвору, w — радіус
float4 _Cora_CaveOpenB[4];    // xyz — кінець b
float _Cora_CaveOpenCount;

// direct — пряме сонце біля капсул отворів (далі його й так ховають тіні скелі); amb — розсіяне світло неба:
// лише біля гирла кожного відрізка (кінець b), спадає вздовж ходу (sim/cave_light.py: дальня частина зали — 0).
void CoraCaveSky(float3 p, out half skyDir, out half amb)
{
    skyDir = 0; amb = 0;
    for (int k = 0; k < 4; k++)
    {
        if ((float)k >= _Cora_CaveOpenCount) break;
        float3 a = _Cora_CaveOpenA[k].xyz, b = _Cora_CaveOpenB[k].xyz;
        float r = _Cora_CaveOpenA[k].w;
        float3 pa = p - a, ba = b - a;
        float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-4));
        float d = length(pa - ba * h) - r;
        skyDir = max(skyDir, 1.0 - smoothstep(0.0, r * 1.6 + 1.0, d));
        amb = max(amb, 1.0 - smoothstep(r, r * 3.0 + 2.0, length(p - b)));
    }
}

half3 CoraCaveTint(float climate, float humidity)
{
    half3 warm = lerp(half3(1.0, 0.82, 0.55), half3(0.65, 0.95, 0.72), smoothstep(-0.2, 0.4, humidity));
    return lerp(half3(0.62, 0.74, 0.95), warm, smoothstep(0.05, 0.55, climate));
}

// caveK — 1 для поверхонь / об'єктів печери. dirK — множник прямого сонця, ambK — неба й тіньового заповнення,
// fill — власне світло печери (додати до освітлення).
void CoraCaveLight(float3 p, float3 n, half caveK, float climate, float humidity, out half dirK, out half ambK, out half3 fill)
{
    half voidK = WxVoidCave();
    half sd, sa;
    CoraCaveSky(p, sd, sa);
    sd *= 1.0 - voidK; sa *= 1.0 - voidK;
    dirK = lerp(1.0, sd, caveK);
    ambK = lerp(1.0, sa, caveK);
    half up = 0.55 + 0.45 * saturate(n.y);                          // трохи об'єму: дно світліше за стіни й склепіння
    fill = caveK * (1.0 - sa) * CoraCaveTint(climate, humidity) * up * lerp(0.08, 0.5, voidK);
}
float WxIGN(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }

// Диски на небі (AtmosphereDirector): xyz — напрям НА сонце / місяць за справжньою висотою (заходять за горизонт),
// w — видимість. Немає (0) — сонце за напрямом світла, як раніше.
float4 _Wx_SkySun, _Wx_SkyMoon;
float4 _Wx_SunDisc, _Wx_MoonDisc, _Wx_MoonHalo;

half3 WxSky(float3 dir)
{
    dir = normalize(dir);
    bool sky = dot(_Wx_SkySun.xyz, _Wx_SkySun.xyz) > 0.5;
    float3 toSun = sky ? normalize(_Wx_SkySun.xyz) : -normalize(_Wx_SunDir.xyz + float3(0, -1e-4, 0));
    float sunVis = sky ? _Wx_SkySun.w : 1.0;
    float h = dir.y;
    float hb = max(_Wx_SkyHorizon.a, 0.05);
    half3 col = lerp(_Wx_SkyHorizon.rgb, _Wx_SkyZenith.rgb, pow(saturate(h / (hb * 4.0)), 0.55));
    col = lerp(col, _Wx_SkyGround.rgb, smoothstep(0.0, 0.25, -h));
    // Заграва: тепла смуга біля горизонту з боку сонця (найсильніша, коли сонце низько).
    float2 dxz = normalize(dir.xz + 1e-5), sxz = normalize(toSun.xz + 1e-5);
    float side = saturate(dot(dxz, sxz) * 0.5 + 0.5);
    float band = exp(-abs(h) / hb);
    col = lerp(col, _Wx_SunGlow.rgb, band * side * side * _Wx_SunGlow.a);
    // Сяйво й диск сонця (за горизонтом — гаснуть плавно разом із видимістю).
    float cs = dot(dir, toSun);
    half3 discC = sky ? _Wx_SunDisc.rgb : _Wx_SunColor.rgb;
    col += _Wx_SunGlow.rgb * pow(saturate(cs), 24.0) * 0.6 * (1.0 - _Wx_Overcast) * sunVis;
    col += discC * smoothstep(0.9994, 0.9998, cs) * 6.0 * (1.0 - _Wx_Overcast) * step(-0.02, h) * sunVis;
    // Місяць: холодний слабкий ореол і блідий диск.
    if (sky && _Wx_SkyMoon.w > 0.001)
    {
        float cm = dot(dir, normalize(_Wx_SkyMoon.xyz));
        col += _Wx_MoonHalo.rgb * pow(saturate(cm), 16.0) * (1.0 - _Wx_Overcast) * _Wx_SkyMoon.w;
        col += _Wx_MoonDisc.rgb * smoothstep(0.9993, 0.9997, cm) * 2.2 * (1.0 - _Wx_Overcast) * step(-0.02, h) * _Wx_SkyMoon.w;
    }
    // Буря: сіре затягнуте небо, темніше вгорі.
    half lum = dot(col, half3(0.299, 0.587, 0.114));
    col = lerp(col, lum * half3(0.78, 0.82, 0.88) * lerp(0.95, 0.65, saturate(h * 2.0)), _Wx_Overcast * 0.8);
    col += _Wx_Flash * half3(0.8, 0.85, 1.0) * (0.6 + 0.4 * saturate(h));
    return col;
}

// Снігова лінія в частках висоти рельєфу (0 — найнижча точка, 1 — найвища) — та сама формула, що й у шарі снігу рельєфу.
float WxSnowLine(float surfSnow, float inland, float boost)
{
    return lerp(1.05, -0.1, saturate(surfSnow + boost)) - 0.2 * inland;
}

// Частка снігу (а не дощу) на висоті h01: сніг лише там, де «сніговий» клімат вигляду або свіжий сніг (amt > 0),
// і вище снігової лінії. Небо над рельєфом рахується як вершина (h01 → 1). Без цього в теплі все, що вище за
// найвищу точку рельєфу, ставало снігом (помилка першої частини).
float WxSnowAt(float h01, float surfSnow, float inland, float boost)
{
    float amt = saturate(surfSnow + boost);
    float ln = WxSnowLine(surfSnow, inland, boost);
    return smoothstep(0.0, 0.15, amt) * smoothstep(ln - 0.05, ln + 0.1, saturate(h01));
}

float4 WxHash42(float2 p)
{
    float4 p4 = frac(float4(p.xyxy) * float4(0.1031, 0.1030, 0.0973, 0.1099));
    p4 += dot(p4, p4.wzxy + 33.33);
    return frac((p4.xxyz + p4.yzzw) * p4.zywx);
}

// Удари крапель дощу «шумом» (sim/rain_splash.py): невидима сітка клітинок, у кожній — своя точка удару
// й фаза; клітинка активна, якщо її поріг < сили дощу. Удар = короткий спалах + кільце, що розходиться.
// Кількість шарів (1..3) росте з силою дощу. Далеко (клітинка менша за кілька пікселів) — згасає, без мерехтіння.
// Повертає кільця (для збурення нормалі на воді/калюжах); grad — їхній градієнт у XZ, flash — спалахи-бризки.
float WxRainHits(float2 xz, float intensity, float arena, out float2 grad, out float flash)
{
    grad = 0; flash = 0;
    float k = pow(max(arena, 4.0) / 40.0, 0.75);
    float cell = 0.6 * k, maxR = 0.2 * k, w = 0.022 * k, fr = 0.035 * k;
    float px = max(fwidth(xz.x), fwidth(xz.y));
    float lod = 1.0 - smoothstep(0.05 * cell, 0.25 * cell, px);
    float amount = intensity * lod;
    float ring = 0;
    UNITY_BRANCH if (amount > 0.002)
    {
        [unroll] for (int L = 0; L < 3; L++)
        {
            float layerOn = saturate(intensity * 3.0 - L * 0.9);
            float2 g = xz / cell + float2(L * 0.37, L * 0.71);
            float2 ci = floor(g);
            float2 f = g - ci;
            float4 h = WxHash42(ci + L * 17.0);
            float active = step(WxHash42(ci * 1.7 + L * 5.3).x, intensity) * layerOn;
            float2 c = 0.3 + 0.4 * h.xy;
            float t = frac(_Wx_Time * (1.3 + 0.6 * h.w) + h.z);
            float2 dv = (f - c) * cell;
            float d = length(dv);
            float R = t * maxR;
            float fade = (1.0 - t) * (1.0 - t);
            float e = (d - R) / w;
            float rg = exp(-e * e) * fade * active;
            ring += rg;
            grad += dv / max(d, 1e-4) * (-2.0 * e / w) * rg;
            flash += exp(-d * d / (fr * fr)) * saturate(1.0 - t / 0.12) * active;
        }
    }
    grad *= lod; flash *= lod;
    return ring * lod;
}

// ---------------- Хвилі (спільні для води й човнів — човни йдуть по тих самих хвилях) ----------------
float4 _Wx_WaveParams;   // x — масштаб, y — швидкість, z — висота шумових хвиль (з матеріалу води, WeatherDirector)
TEXTURE2D(_Wx_ShoreTex); SAMPLER(sampler_Wx_ShoreTex);   // поле накату (WaterReactor): відстань, напрям, вага
float4 _Wx_ShoreParams;  // x — половина сторони сітки, y — 1: є

float WxHash12(float2 p) { float3 p3 = frac(float3(p.xyx) * 0.1031); p3 += dot(p3, p3.yzx + 33.33); return frac((p3.x + p3.y) * p3.z); }
float WxNoise2(float2 p)
{
    float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
    return lerp(lerp(WxHash12(i), WxHash12(i + float2(1, 0)), f.x), lerp(WxHash12(i + float2(0, 1)), WxHash12(i + float2(1, 1)), f.x), f.y);
}
float WxPhase() { return _Wx_WavePhase > 0.0 ? _Wx_WavePhase : _Time.y; }
// Шумові хвилі 0..1 (0.5 — рівень) і їхня амплітуда (буря — вищі, штиль — гладь).
float WxWaves(float2 xz, float scale, float speed)
{
    float t = WxPhase() * speed;
    return WxNoise2(xz * scale + float2(t, t * 0.7)) * 0.6 + WxNoise2(xz * scale * 2.3 - float2(t * 0.8, -t)) * 0.4;
}
float WxWaveAmp(float height) { return height * (2.0 + 8.0 * _Wx_Storm) * (1.0 - 0.85 * _Wx_Calm); }

// Накат: гребені біжать до берега (фаза росте з відстанню до берега, час її зменшує). Шум: викривлення фази,
// друга коротша хвиля (інтерференція), «сети» — групи хвиль, що приходять хвилями, і розриви вздовж гребеня,
// які з'являються й зникають у різний час. Фаза й маска — окремо: ними ж синхронізовано бризки біля скель,
// накат на пляж і піну навколо паль (гребінь дійшов до точки → ефект саме тоді).
struct WxSwellInfo { float phi; float phi2; float mask; float breaks; float A; float kw; float lambda; float warp; };

// X — фаза-відстань: −(шлях хвилі від краю моря); гребінь рухається в бік спадання X (від краю моря вглиб, до берега).
WxSwellInfo WxSwellPhase(float2 xz, float dist, float arena)
{
    WxSwellInfo o;
    float kA = pow(max(arena, 4.0) / 40.0, 0.6);
    o.lambda = 5.1 * kA * (1.0 + 0.4 * _Wx_Storm);   // ×1.5 ширші
    o.kw = 6.2832 / o.lambda;
    float P = WxPhase() * 6.2832 * 0.28;
    float2 q = xz / kA;
    o.warp = (WxNoise2(q * 0.045 + 3.1) - 0.5) * 1.8 + (WxNoise2(q * 0.16 + 7.7) - 0.5) * 0.7 + (WxNoise2(q * 0.5 + 1.3) - 0.5) * 0.2;
    float dd = dist + o.warp * o.lambda;
    o.phi = o.kw * dd + P;
    o.phi2 = o.kw * 1.63 * (dist + o.warp * o.lambda * 0.7) + P * 1.37 + 1.9;
    o.A = (0.08 + 0.98 * _Wx_Storm) * (1.0 - 0.9 * _Wx_Calm) * sqrt(kA) * 1.7;   // у найсильнішу бурю — ×2 вищі
    float gt = P * 0.06;
    float sets = smoothstep(0.1, 0.8, 0.5 + 0.5 * sin(o.kw * 0.2 * dd + P * 0.12 + WxNoise2(q * 0.05 + 11.3) * 5.0));
    float br = WxNoise2(q * 0.2 + float2(gt, -gt * 0.7)) * 0.6 + WxNoise2(q * 0.55 - float2(gt * 1.3, gt * 0.4)) * 0.4;
    o.breaks = smoothstep(0.3, 0.58, br);
    float along = smoothstep(0.15, 0.7, WxNoise2(q * 0.09 + float2(gt * 0.5, 0.0)) * 0.75 + WxNoise2(q * 0.31) * 0.35);
    o.mask = along * sets * o.breaks;
    return o;
}

// Масштаб ефектів удару (піна, накат, бризки): лінійно з ареною — на малій арені вони значно менші.
float WxImpactScale(float arena) { return clamp(arena / 40.0, 0.2, 3.0); }

// Удар гребеня об берег у цій точці: x — «свіжість» удару 1 → 0 за частку періоду (0 між ударами), y — сила (маска × амплітуда).
// Гребінь (sin φ = 1) доходить до берега, коли φ на відстані 0 проходить π/2 (mod 2π).
float2 WxShoreHit(float2 xz, float X, float arena, float lag)
{
    WxSwellInfo w = WxSwellPhase(xz, X, arena);
    float age = frac((w.phi - 1.5708) / 6.2832 - lag);      // 0 — щойно вдарив, росте до 1 до наступного
    return float2(age, w.mask * w.A * 0.55);
}

// sw (UV1 / текстура поля): x — відстань до берега, yz — напрям росту X, w — 1 + шлях від краю моря (0 — без накату).
float WxSwellWeight(float4 sw) { return saturate(sw.w) * step(0.0, sw.x); }
float WxSwellX(float4 sw) { return -max(sw.w - 1.0, 0.0); }

float WxSwell(float2 xz, float4 sw, float weightMul, float arena, out float2 grad, out float crest, out float near)
{
    grad = 0; crest = 0; near = 0;
    float wgt = WxSwellWeight(sw) * weightMul;
    if (wgt < 0.01) return 0;
    WxSwellInfo w = WxSwellPhase(xz, WxSwellX(sw), arena);
    float kA = pow(max(arena, 4.0) / 40.0, 0.6);
    float s = 0.5 + 0.5 * sin(w.phi);
    float s2 = 0.5 + 0.5 * sin(w.phi2);
    // Біля берега хвиля не згасає до нуля (~35 %) — «удар» малюють піна, накат і бризки. Глибоко в бухті (довгий шлях
    // від краю моря) — тихіше.
    float path = max(sw.w - 1.0, 0.0);
    float fade = lerp(0.35, 1.0, smoothstep(0.1 * kA, 1.0 * kA, sw.x)) * lerp(1.0, 0.45, smoothstep(0.25, 0.9, path / max(arena, 4.0)));
    float amp = w.A * fade * w.mask * wgt;
    float amp2 = w.A * fade * wgt * 0.3 * (0.4 + 0.6 * w.breaks);
    float2 dir = normalize(sw.yz + 1e-5);
    grad = dir * (amp * s * cos(w.phi) * w.kw + amp2 * s2 * cos(w.phi2) * w.kw * 1.63);
    crest = smoothstep(0.8, 0.97, s) * fade * wgt * w.mask;
    near = 1.0 - smoothstep(0.5 * w.lambda, 3.5 * w.lambda, sw.x);
    return amp * (s * s - 0.33) + amp2 * (s2 * s2 - 0.33);
}

// ---------------- Дешеві доповнення ----------------
// Тіні хмар: м'які плями пливуть за вітром (зсув накопичує C#). _Wx_Clouds: xy — зсув, z — покриття, w — сила.
float4 _Wx_Clouds;
// Шум плям — запечений у безшовну текстуру (WeatherDirector, період 16 одиниць шуму): одна вибірка замість двох
// шумів (8 хешів) у кожному пікселі рельєфу, моделей і на кожному кроці об'ємного туману.
TEXTURE2D(_Wx_CloudTex); SAMPLER(sampler_Wx_CloudTex);
float WxCloudShadow(float3 p, float arena)
{
    if (_Wx_Clouds.w < 0.001) return 1.0;
    float kA = pow(max(arena, 4.0) / 40.0, 0.8);
    float2 q = p.xz / (16.0 * kA) + _Wx_Clouds.xy;
    float n = SAMPLE_TEXTURE2D_LOD(_Wx_CloudTex, sampler_Wx_CloudTex, q * (1.0 / 16.0), 0).r;
    float cov = _Wx_Clouds.z;
    float shade = smoothstep(1.0 - cov - 0.09, 1.0 - cov + 0.09, n);
    return 1.0 - _Wx_Clouds.w * shade;
}

// Каустика на мілкому дні: тонка світла сітка там, де два зсунуті шуми в сумі ≈ 1.
float WxCaustics(float2 xz, float arena)
{
    float kA = pow(max(arena, 4.0) / 40.0, 0.6);
    float2 q = xz * 0.9 / kA;
    float t = _Wx_Time;
    float v = WxNoise2(q + t * float2(0.13, 0.07)) + WxNoise2(q * 1.3 - t * float2(0.09, 0.12) + 7.1);
    float c = saturate(1.0 - abs(v - 1.0) * 3.0);
    return c * c * c;
}

// Риба в штиль: рідкісні кола на воді (кожна клітинка ~5 м — своя риба, своя пауза 8–16 с).
float WxFishRings(float2 xz, float amount, float arena, out float2 grad)
{
    grad = 0;
    if (amount < 0.01) return 0;
    float kA = pow(max(arena, 4.0) / 40.0, 0.6);
    float cell = 5.0 * kA;
    float2 g = xz / cell;
    float2 ci = floor(g);
    float4 h = WxHash42(ci + 91.7);
    if (h.w > 0.35 * amount) return 0;
    float T = 8.0 + 8.0 * h.z;
    float tl = frac(_Wx_Time / T + h.x) * T;
    if (tl > 3.0) return 0;
    float2 c = (ci + 0.25 + 0.5 * h.xy) * cell;
    float2 dv = xz - c;
    float d = length(dv);
    float ring = 0, dr = 0;
    [unroll] for (int k = 0; k < 3; k++)
    {
        float R = tl * 0.45 * kA * (1.0 - 0.25 * k);
        float w = 0.05 * kA;
        float e = (d - R) / w;
        float r = exp(-e * e) * (1.0 - tl / 3.0) * (1.0 - 0.3 * k);
        ring += r;
        dr += r * (-2.0 * e / w);
    }
    grad = dv / max(d, 1e-4) * dr * 0.05 * kA;
    return ring;
}

// Висота води над її рівнем у точці (шумові хвилі + накат) — для човнів. lakeK: озеро — хвилі ×0.1, без накату.
float WxWaterWave(float2 xz, float arena)
{
    float4 sw = 0;
    if (_Wx_ShoreParams.y > 0.5)
    {
        float2 uv = saturate(xz / (2.0 * _Wx_ShoreParams.x) + 0.5);
        sw = SAMPLE_TEXTURE2D_LOD(_Wx_ShoreTex, sampler_Wx_ShoreTex, uv, 0);
    }
    float lakeK = sw.x < 0.0 ? 0.1 : 1.0;
    float2 g; float c, n;
    float swell = WxSwell(xz, sw, 1.0, arena, g, c, n);
    return (WxWaves(xz, _Wx_WaveParams.x, _Wx_WaveParams.y) - 0.5) * WxWaveAmp(_Wx_WaveParams.z) * lakeK + swell;
}

#endif

// Блискавки Cora (Пакет 3, Етап 1) — зламана лінія з неба до землі + 2 гілки, яскраве ядро з ореолом (додавання, HDR → Bloom).
// Меш (WeatherLightning): 4 слоти × (основний канал 44 відрізки + 2 гілки по 14). UV0: x — бік стрічки (−1…1), y — кінець відрізка (0/1).
// UV1: x — слот, y — номер відрізка. UV2: x — 0 канал / 1–2 гілка, y — кількість відрізків.
// Слоти задає C#: _Wx_BoltA[i] = (x, y землі, z, яскравість), _Wx_BoltB[i] = (y неба, seed, 0, 0).
// Повторні удари в те саме місце — інший seed: інший злам лінії. Світло від блискавки — Етап 2.
Shader "Cora/Lightning"
{
    Properties
    {
        [HDR] _BoltColor ("Bolt", Color) = (3.2, 3.4, 4.2, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+150" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Lightning"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "CoraWeather.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BoltColor;
            CBUFFER_END
            float _World_ArenaSize;
            float4 _Wx_BoltA[4];
            float4 _Wx_BoltB[4];

            struct Attributes { float4 positionOS : POSITION; float2 corner : TEXCOORD0; float2 id : TEXCOORD1; float2 data : TEXCOORD2; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 corner : TEXCOORD0; half4 color : TEXCOORD1; };

            // Лінійний (не згладжений) шум — злами, як у справжньої блискавки.
            float LinNoise(float x, float s)
            {
                float i = floor(x), f = x - i;
                return lerp(WxHash12(float2(i, s)), WxHash12(float2(i + 1.0, s)), f) - 0.5;
            }
            float Jag(float t, float s)
            {
                return LinNoise(t * 5.0, s) + LinNoise(t * 11.0, s + 3.1) * 0.6 + LinNoise(t * 23.0, s + 7.7) * 0.45 + LinNoise(t * 43.0, s + 1.9) * 0.3;
            }

            // Точка основного каналу: t = 0 — небо, 1 — земля (там зміщення нуль: б'є точно в ціль).
            float3 MainPath(float t, float4 A, float4 B)
            {
                float height = max(B.x - A.y, 1.0);
                float amp = 0.09 * height;
                float env = 1.0 - pow(t, 6.0);
                float3 top = float3(A.x, B.x, A.z) + float3(Jag(0.0, B.y + 50.0), 0, Jag(0.0, B.y + 90.0)) * amp * 2.0;
                float3 p = lerp(top, float3(A.x, A.y, A.z), t);
                p.xz += float2(Jag(t, B.y), Jag(t, B.y + 17.0)) * amp * env;
                return p;
            }

            float3 BranchPath(float u, int b, float4 A, float4 B)
            {
                float height = max(B.x - A.y, 1.0);
                float sb = B.y + 31.0 * b;
                float tb = 0.2 + 0.4 * WxHash12(float2(sb, 1.0));
                float3 start = MainPath(tb, A, B);
                float ang = WxHash12(float2(sb, 2.0)) * 6.2832;
                float len = height * (0.16 + 0.14 * WxHash12(float2(sb, 3.0)));
                float3 dir = normalize(float3(cos(ang), -1.1, sin(ang)));
                float3 p = start + dir * len * u;
                p.xz += float2(Jag(u, sb + 5.0), Jag(u, sb + 9.0)) * len * 0.35 * u;
                return p;
            }

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                o.positionCS = float4(0, 0, -10, 1);
                int slot = (int)(v.id.x + 0.5);
                float4 A = _Wx_BoltA[slot], B = _Wx_BoltB[slot];
                if (A.w < 0.01) return o;
                int br = (int)(v.data.x + 0.5);
                float N = max(v.data.y, 1.0);
                float t0 = v.id.y / N, t1 = (v.id.y + 1.0) / N;
                float3 p0, p1;
                if (br == 0) { p0 = MainPath(t0, A, B); p1 = MainPath(t1, A, B); }
                else { p0 = BranchPath(t0, br, A, B); p1 = BranchPath(t1, br, A, B); }
                float3 axis = p1 - p0;
                float segLen = length(axis);
                axis /= max(segLen, 1e-4);
                p0 -= axis * segLen * 0.08; p1 += axis * segLen * 0.08;          // перекриття — без щілин у зламах
                float3 pc = v.corner.y < 0.5 ? p0 : p1;
                float3 camPos = GetCameraPositionWS();
                float3 side = normalize(cross(axis, normalize(camPos - pc)) + 1e-5);
                float kA = pow(max(_World_ArenaSize, 4.0) / 40.0, 0.6);
                float dist = max(distance(camPos, pc), 0.1);
                float px = 2.0 * dist / (UNITY_MATRIX_P._m11 * _ScreenParams.y);
                float w = max((br == 0 ? 0.07 : 0.035) * kA, px * 1.5) * 5.0;  // ×5 — місце для ореолу (профіль у frag)
                o.positionCS = TransformWorldToHClip(pc + side * v.corner.x * w);
                o.corner = v.corner;
                float tt = v.corner.y < 0.5 ? t0 : t1;
                half fade = br == 0 ? 1.0 : (1.0 - tt) * 0.6;
                o.color = half4(_BoltColor.rgb * A.w * fade, 1);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float u = i.corner.x;
                half core = exp(-u * u * 60.0);
                half glow = exp(-u * u * 4.0) * 0.22;
                return half4(i.color.rgb * (core + glow), 0);
            }
            ENDHLSL
        }
    }
}

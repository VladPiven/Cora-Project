// Дим із димарів Cora (Пакет 3, Етап 1). Меш (WeatherSettlementFx): на кожен димар K квадратів-клубків;
// POSITION — верх димаря (світ), UV0 — кут квадрата, UV1.x — номер клубка / K, UV1.y — випадкове число димаря.
// Штиль — дим іде стовпом, а вище розтікається шаром; вітер — гне шлейф; у бурю й дощ — слабшає.
// Який димар димить — шейдер вирішує за _Wx_SmokeShare (клімат, заселеність, буря).
Shader "Cora/Smoke"
{
    Properties
    {
        _SmokeColor ("Smoke", Color) = (0.80, 0.80, 0.82, 0.5)
        _Life ("Puff life, s", Float) = 7
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+50" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Smoke"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "CoraWeather.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _SmokeColor;
                float _Life;
            CBUFFER_END
            float _World_ArenaSize;
            float4 _Cora_WindDir;

            struct Attributes { float4 positionOS : POSITION; float2 corner : TEXCOORD0; float2 id : TEXCOORD1; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 corner : TEXCOORD0; half4 color : TEXCOORD1; };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                float rnd = v.id.y;
                if (rnd > _Wx_SmokeShare) { o.positionCS = float4(0, 0, -10, 1); return o; }
                float3 base = v.positionOS.xyz;
                float kA = pow(max(_World_ArenaSize, 4.0) / 40.0, 0.6);
                float life = max(_Life, 1.0);
                float age = frac(_Wx_Time / life + v.id.x + rnd * 7.31);
                float4 h = WxHash42(float2(v.id.x * 97.0 + rnd * 13.0, rnd * 51.0));
                float wind = _Wx_Wind, calm = _Wx_Calm;
                float2 wdir = dot(_Cora_WindDir.xy, _Cora_WindDir.xy) > 1e-4 ? normalize(_Cora_WindDir.xy) : float2(1, 0);

                float rise = age * life * 0.45 * kA * (1.0 - 0.55 * wind);
                float layerH = (2.2 + 1.8 * rnd) * kA;
                float y = lerp(rise, layerH * (1.0 - exp(-rise / layerH)), calm);   // штиль: стовп, що розтікається шаром
                float a = h.x * 6.2832;
                float spread = (0.12 * age + calm * 1.6 * smoothstep(0.25, 1.0, age)) * kA;
                float2 lateral = float2(cos(a), sin(a)) * spread + wdir * age * life * (0.12 + 2.2 * wind) * kA;
                float3 c = base + float3(lateral.x, y, lateral.y);

                float size = (0.16 + 0.85 * age) * kA * (1.0 + 0.8 * calm * age);
                float3 right = UNITY_MATRIX_V[0].xyz, up = UNITY_MATRIX_V[1].xyz;
                o.positionCS = TransformWorldToHClip(c + (right * v.corner.x + up * v.corner.y) * size);
                o.corner = v.corner;
                half alpha = smoothstep(0.0, 0.08, age) * pow(1.0 - age, 1.3) * _SmokeColor.a
                           * (1.0 - 0.6 * _Wx_Precip) * (1.0 - 0.8 * _Wx_Sand) * (0.75 + 0.5 * h.y);
                half3 lightC = WxLightTint();
                o.color = half4(_SmokeColor.rgb * lightC * (0.9 + 0.2 * h.z), alpha);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float d = dot(i.corner, i.corner);
                half a = saturate(1.0 - d);
                a = a * a * i.color.a;
                clip(a - 0.003);
                return half4(i.color.rgb, a);
            }
            ENDHLSL
        }
    }
}

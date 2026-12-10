// Бризки біля скель Cora (Пакет 3, Етап 1). Меш (WaterReactor): на кожну точку кручі біля моря — кілька квадратів.
// POSITION — точка біля підніжжя скелі на рівні води, UV0 — кут квадрата, UV1.x — номер краплі / K, UV1.y — випадкове,
// UV2: xy — напрям у бік суші, z — крутизна (0..1), w — шлях хвилі від краю моря (фаза удару).
// UV3: x — на скільки метрів углиб суші зсувається підніжжя кручі на метр підйому води (дощ).
// Сплеск злітає віялом рівно тоді, коли сюди доходить гребінь накату (WxShoreHit — та сама фаза, що й у воді);
// сила — від маски хвиль (групи, розриви) і бурі. Процесор нічого не анімує.
Shader "Cora/Spray"
{
    Properties
    {
        _SprayColor ("Spray", Color) = (0.95, 0.97, 1.0, 0.85)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+20" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Spray"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "CoraWeather.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _SprayColor;
            CBUFFER_END
            float _World_ArenaSize, _World_SeaFrozen;

            struct Attributes { float4 positionOS : POSITION; float2 corner : TEXCOORD0; float2 id : TEXCOORD1; float4 info : TEXCOORD2; float2 run : TEXCOORD3; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 corner : TEXCOORD0; half4 color : TEXCOORD1; };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                o.positionCS = float4(0, 0, -10, 1);
                float arena = max(_World_ArenaSize, 4.0);
                float kA = pow(arena / 40.0, 0.6);
                // Справжній рівень води (з підйомом від дощу): бризки злітають від нової лінії води — вище на підйом
                // і трохи вглиб суші (наскільки підніжжя кручі зсувається на метр підйому, UV3.x).
                float3 base = v.positionOS.xyz;
                base.y += _Wx_Rise;
                float2 toLand0 = normalize(v.info.xy + 1e-5);
                base.xz += toLand0 * min(_Wx_Rise * v.run.x, 1.2 * kA);
                float4 r = WxHash42(float2(v.id.x * 53.0 + v.id.y * 7.0, v.id.y * 131.0));
                float2 hit = WxShoreHit(base.xz, -v.info.w, arena, r.x * 0.03);   // та сама фаза, що й гребінь біля кручі
                float strength = saturate(hit.y * 2.5) * (0.35 + 0.65 * v.info.z) * (1.0 - _World_SeaFrozen) * (1.0 - 0.9 * _Wx_Calm);
                float period = 3.57 / (1.0 + 1.5 * _Wx_Wind);                // період накату, с (фаза 0.28 Гц × швидкість)
                float tau = hit.x * period;                                   // секунд після удару
                if (strength < 0.02 || hit.x > 0.4) return o;

                float2 toLand = normalize(v.info.xy + 1e-5);
                float2 perp = float2(-toLand.y, toLand.x);
                float g = 9.8 * sqrt(WxImpactScale(arena));
                float kI = WxImpactScale(arena);                               // на малій арені — значно менше
                float v0 = (1.5 + 4.0 * strength) * sqrt(kI) * 0.7 * (0.55 + 0.9 * r.y);
                float out_ = (0.4 + 1.4 * r.z) * kI * 0.5;
                float y = v0 * tau - 0.5 * g * tau * tau;
                if (y < -0.05) return o;
                float3 c = base;
                c.xz += -toLand * out_ * tau + perp * (r.w - 0.5) * 1.6 * kA + toLand * 0.15 * kI;
                c.y += max(y, 0.0);
                float size = (0.04 + 0.18 * tau) * kI * (0.6 + 0.8 * frac(r.x * 7.3));
                float3 right = UNITY_MATRIX_V[0].xyz, up = UNITY_MATRIX_V[1].xyz;
                o.positionCS = TransformWorldToHClip(c + (right * v.corner.x + up * v.corner.y) * size);
                o.corner = v.corner;
                half alpha = pow(saturate(1.0 - hit.x / 0.4), 1.5) * _SprayColor.a * saturate(strength * 1.5);
                o.color = half4(_SprayColor.rgb * WxLightTint(), alpha);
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

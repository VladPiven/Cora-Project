// Видимий промінь маяка (конус) і ореол лампи. Адитивний, без запису глибини: світиться поверх сцени,
// але ховається за рельєфом і будівлями. _Mode: 0 — конус (згасає вздовж і до країв силуету), 1 — ореол (радіальний).
Shader "Cora/LightBeam"
{
    Properties
    {
        _Color ("Color", Color) = (1, 0.86, 0.58, 1)
        _Intensity ("Intensity", Float) = 0.55
        _Mode ("Mode (0 beam, 1 halo)", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+10" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Blend One One
        ZWrite Off
        Cull Off

        Pass
        {
            Name "Beam"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _Intensity;
                half _Mode;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                half fog : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = v.uv;
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half a;
                if (_Mode < 0.5)
                {
                    // Уздовж: яскравий біля лампи, м'яко гасне до кінця; початок теж м'який (не видно зрізу).
                    half along = i.uv.y;
                    a = pow(saturate(1.0 - along), 1.7) * smoothstep(0.0, 0.06, along);
                    // Поперек: найяскравіше в серцевині, до країв силуету — нуль (немає "трубки").
                    float3 view = normalize(GetWorldSpaceViewDir(i.positionWS));
                    half facing = abs(dot(normalize(i.normalWS), view));
                    a *= pow(facing, 2.0);
                }
                else
                {
                    half d = length(i.uv - 0.5) * 2.0;
                    a = pow(saturate(1.0 - d), 2.5);
                }
                half3 c = _Color.rgb * (_Intensity * a);
                c = MixFogColor(c, half3(0, 0, 0), i.fog);   // у тумані адитивне світло слабшає
                return half4(c, 0);
            }
            ENDHLSL
        }
    }
}

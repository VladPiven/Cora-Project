// Небо Cora (Пакет 3, Етап 2): градієнт горизонт → зеніт, заграва з боку низького сонця, сяйво й диск сонця,
// затягнуте небо в бурю, спалах блискавки. Кольори щокадру задає AtmosphereDirector (за AtmosphereSettings).
// Та сама функція WxSky — у дзеркалі води й кольорі туману.
Shader "Cora/Sky"
{
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "CoraWeather.hlsl"

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 dir : TEXCOORD0; };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.dir = v.positionOS.xyz;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                return half4(WxSky(i.dir), 1);
            }
            ENDHLSL
        }
    }
}

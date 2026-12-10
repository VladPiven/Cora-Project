#ifndef CORA_LIGHTS_INCLUDED
#define CORA_LIGHTS_INCLUDED
// Точкові світильники (Пакет 3, Етап 2 — LightScheduler: вогнища, шахти, кристали, ліхтарі; спалах блискавки).
// Підключати ПІСЛЯ Lighting.hlsl. Працює і з Forward+ (кластерний цикл), і зі звичайним Forward.
// Без тіней (світильники пулу їх не мають) — дешево: у Forward+ перебираються лише світла кластера пікселя.
half3 CoraAdditionalLights(float3 positionWS, half3 normalWS, float4 positionCS)
{
    half3 sum = 0;
#if defined(_ADDITIONAL_LIGHTS) || defined(_FORWARD_PLUS) || defined(_CLUSTER_LIGHT_LOOP)
    InputData inputData = (InputData)0;
    inputData.positionWS = positionWS;
    inputData.normalWS = normalWS;
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS);
    uint pixelLightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light al = GetAdditionalLight(lightIndex, positionWS);
        half ndl = saturate(dot(normalWS, al.direction));
        half3 c = al.color * al.distanceAttenuation;                           // фізичне 1/d² — біля самого вогню «пече»
        c *= 1.0 / (1.0 + max(c.r, max(c.g, c.b)) / 3.0);                       // м'яке насичення: максимум ≈3, далі — як було
        sum += c * (0.25 + 0.75 * ndl);                                         // м'яко: і грані «збоку» трохи освітлені
    LIGHT_LOOP_END
#endif
    return sum;
}
#endif

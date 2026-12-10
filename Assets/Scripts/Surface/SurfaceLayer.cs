using System;
using UnityEngine;

namespace Cora.Surface
{
    /// <summary>
    /// Один шар поверхні (трава, скеля, пісок…). Колір шару задає палітра (тон, що змінюється з кліматом);
    /// текстура лише додає деталь: diffuse множиться на тон — тому найкраще працюють світлі, майже білі текстури.
    /// Без текстур шар виглядає так само, як раніше (лише тон + "мазки" шейдера).
    /// </summary>
    [Serializable]
    public class SurfaceLayer
    {
        [Tooltip("Diffuse (необов'язково). Множиться на тон шару, тож світла текстура = колір майже як у тону.")]
        public Texture2D diffuse;

        [Tooltip("Roughness (необов'язково, червоний канал; 1 — матово, 0 — глянець). Множиться на Roughness нижче.")]
        public Texture2D roughnessMap;

        [Tooltip("Розмір однієї плитки текстури в метрах (на арені 40 м; на більших — масштабується, якщо увімкнено в палітрі).")]
        [Min(0.05f)] public float tiling = 4f;

        [Tooltip("Шорсткість шару: 1 — повністю матовий (без відблисків), менше — з'являється відблиск.")]
        [Range(0f, 1f)] public float roughness = 1f;

        [Tooltip("Контраст переходу до сусідніх шарів: 1 — як зараз, більше — різкіша межа, менше — м'якша. " +
                 "Якщо є diffuse, межа ще й іде по світлих/темних плямах текстури.")]
        [Range(0.25f, 8f)] public float transitionContrast = 1f;

        public SurfaceLayer() { }

        public SurfaceLayer(float tiling, float roughness)
        {
            this.tiling = tiling;
            this.roughness = roughness;
        }
    }
}

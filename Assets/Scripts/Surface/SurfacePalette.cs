using System;
using UnityEngine;

namespace Cora.Surface
{
    /// <summary>
    /// Палітра поверхні діорами: шари (текстури, шорсткість, тайлінг, контраст переходу) + тони за кліматом.
    /// Де лежить кожен шар — рахує генератор (маски); як він виглядає — задає ця палітра.
    /// Створи: ПКМ у Project → Create → Cora → Surface Palette. Значення за замовчуванням = поточний вигляд.
    /// </summary>
    [CreateAssetMenu(menuName = "Cora/Surface Palette", fileName = "SurfacePalette")]
    public class SurfacePalette : ScriptableObject
    {
        /// <summary>Будь-яка зміна палітри в інспекторі — аплаєри одразу оновлюють матеріали.</summary>
        public static event Action<SurfacePalette> Changed;

        [Header("Шари")]
        [Tooltip("Основа: трава / ґрунт / пустельна поверхня / попіл (тон — за кліматом нижче). Контраст не використовується.")]
        public SurfaceLayer ground = new SurfaceLayer(4f, 1f);
        [Tooltip("Скеля на крутих схилах. Контраст — межа трава ↔ скеля.")]
        public SurfaceLayer rock = new SurfaceLayer(6f, 0.95f);
        [Tooltip("Стінки зрізу діорами (шари ґрунту).")]
        public SurfaceLayer soil = new SurfaceLayer(3f, 1f);
        public SurfaceLayer sand = new SurfaceLayer(3f, 1f);
        public SurfaceLayer snow = new SurfaceLayer(5f, 0.85f);
        public SurfaceLayer ice = new SurfaceLayer(6f, 0.35f);
        [Tooltip("Застигла кірка лави (світіння — окремим кольором нижче).")]
        public SurfaceLayer lava = new SurfaceLayer(4f, 0.9f);

        [Tooltip("1 — на більших аренах текстури більші (менше повторів, без муару); 0 — розмір плитки завжди в метрах.")]
        [Range(0f, 1f)] public float tilingFollowsArena = 1f;

        [Header("Трава за біомом")]
        public Color grassTemperate = new Color(0.50f, 0.70f, 0.38f);
        public Color grassCold = new Color(0.58f, 0.60f, 0.44f);
        public Color grassTropic = new Color(0.30f, 0.64f, 0.33f);
        public Color grassDry = new Color(0.80f, 0.72f, 0.44f);

        [Header("Скеля")]
        public Color rockColor = new Color(0.64f, 0.60f, 0.56f);
        public Color rockWarm = new Color(0.78f, 0.55f, 0.40f);
        public Color rockVolcanic = new Color(0.24f, 0.22f, 0.24f);

        [Header("Стінки зрізу")]
        public Color soilLight = new Color(0.58f, 0.43f, 0.31f);
        public Color soilDark = new Color(0.38f, 0.28f, 0.22f);
        [Min(0.05f)] public float strataPerMeter = 0.9f;

        [Header("Покриви")]
        public Color snowColor = new Color(0.95f, 0.97f, 1.0f);
        public Color iceColor = new Color(0.70f, 0.88f, 0.96f);
        public Color iceDeep = new Color(0.36f, 0.62f, 0.84f);
        public Color sandColor = new Color(0.92f, 0.78f, 0.52f);
        public Color sandShade = new Color(0.82f, 0.62f, 0.40f);
        public Color lavaCrust = new Color(0.16f, 0.10f, 0.09f);
        [ColorUsage(false, true)] public Color lavaGlow = new Color(3.0f, 1.0f, 0.25f);
        public Color underwaterTint = new Color(0.20f, 0.45f, 0.55f);
        public Color puddleTint = new Color(0.35f, 0.45f, 0.55f);

        [Header("Світло")]
        public Color shadowTint = new Color(0.42f, 0.40f, 0.58f);
        [Range(0f, 1f)] public float aoStrength = 0.85f;

        private void OnValidate() => Changed?.Invoke(this);
    }
}

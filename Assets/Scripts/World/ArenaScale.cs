using UnityEngine;

namespace Cora.World
{
    /// <summary>
    /// Перетворення осі Size [-1; +1] у сторону арени в метрах і назад.
    /// Шкала логарифмічна з прискоренням до країв: біля нейтралі (40 м) розмір змінюється повільно,
    /// ближче до лімітів — швидко. -1 → 4 м, 0 → 40 м, +1 → 240 м.
    /// size = 40 · k^(|v|^Curve), де k = 6 (вгору) або 1/10 (вниз).
    /// </summary>
    public static class ArenaScale
    {
        /// <summary>Розмір при Size = -1, м.</summary>
        public const float MinSize = 4f;
        /// <summary>Розмір при Size = 0, м.</summary>
        public const float NeutralSize = 40f;
        /// <summary>Розмір при Size = +1, м.</summary>
        public const float MaxSize = 240f;
        /// <summary>Наскільки сильно шкала "прискорюється" до країв (1 — рівномірно в логарифмі).</summary>
        public const float Curve = 1.6f;

        /// <summary>Сторона квадратної арени в метрах для значення осі.</summary>
        public static float SizeFromAxis(float axis)
        {
            axis = Mathf.Clamp(axis, -1f, 1f);
            float e = Mathf.Pow(Mathf.Abs(axis), Curve);
            return axis < 0f
                ? NeutralSize * Mathf.Pow(MinSize / NeutralSize, e)
                : NeutralSize * Mathf.Pow(MaxSize / NeutralSize, e);
        }

        /// <summary>Значення осі для заданого розміру в метрах.</summary>
        public static float AxisFromSize(float meters)
        {
            meters = Mathf.Clamp(meters, MinSize, MaxSize);
            if (Mathf.Approximately(meters, NeutralSize)) return 0f;
            if (meters < NeutralSize)
            {
                float e = Mathf.Log(meters / NeutralSize) / Mathf.Log(MinSize / NeutralSize);
                return -Mathf.Pow(e, 1f / Curve);
            }
            else
            {
                float e = Mathf.Log(meters / NeutralSize) / Mathf.Log(MaxSize / NeutralSize);
                return Mathf.Pow(e, 1f / Curve);
            }
        }

        /// <summary>Розмір, округлений до цілого метра.</summary>
        public static int RoundedSize(float axis) => Mathf.RoundToInt(SizeFromAxis(axis));

        /// <summary>Значення осі, при якому розмір — рівно ціле число метрів (найближче).</summary>
        public static float SnapAxis(float axis) => AxisFromSize(RoundedSize(axis));

        /// <summary>Текст для UI: "40 × 40 m".</summary>
        public static string Format(float axis)
        {
            int s = RoundedSize(axis);
            return $"{s} × {s} m";
        }
    }
}

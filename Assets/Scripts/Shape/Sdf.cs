using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace Cora.Shape
{
    /// <summary>
    /// Примітиви та операції над знаковими полями відстані (SDF) + шумові функції.
    /// Усе статичне й Burst-сумісне. Конвенція: значення &lt; 0 — всередині твердого тіла.
    /// </summary>
    public static class Sdf
    {
        /// <summary>Гладкий мінімум (об'єднання) з радіусом згладжування k.</summary>
        public static float SMin(float a, float b, float k)
        {
            if (k <= 1e-5f) return min(a, b);
            float h = saturate(0.5f + 0.5f * (b - a) / k);
            return lerp(b, a, h) - k * h * (1f - h);
        }

        /// <summary>Гладкий максимум (перетин / віднімання) з радіусом згладжування k.</summary>
        public static float SMax(float a, float b, float k) => -SMin(-a, -b, k);

        /// <summary>Капсула між точками a та b радіуса r.</summary>
        public static float Capsule(float3 p, float3 a, float3 b, float r)
        {
            float3 pa = p - a, ba = b - a;
            float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-6f));
            return length(pa - ba * h) - r;
        }

        /// <summary>Наближена відстань до еліпсоїда з півосями r.</summary>
        public static float Ellipsoid(float3 p, float3 r)
        {
            r = max(r, 1e-4f);
            float k0 = length(p / r);
            float k1 = length(p / (r * r));
            return k1 > 1e-6f ? k0 * (k0 - 1f) / k1 : -cmin(r);
        }

        /// <summary>Фрактальний симплекс-шум 2D, приблизно [-1; 1].</summary>
        public static float Fbm2(float2 p, int octaves)
        {
            float sum = 0f, amp = 0.5f, norm = 0f;
            for (int i = 0; i < octaves; i++)
            {
                sum += amp * noise.snoise(p);
                norm += amp;
                p = p * 2.03f + 17.17f;
                amp *= 0.5f;
            }
            return sum / norm;
        }

        /// <summary>
        /// Ridged multifractal (Musgrave), [0; 1]. Кожна октава зважується попередньою:
        /// гострі головні хребти, деталі лише там, де вже є хребет, пологі підніжжя.
        /// </summary>
        public static float RidgedMultifractal(float2 p, int octaves)
        {
            float sum = 0f, amp = 0.5f, norm = 0f, weight = 1f;
            for (int i = 0; i < octaves; i++)
            {
                float n = 1f - abs(noise.snoise(p));
                n *= n;
                n *= weight;
                weight = saturate(n * 2f);
                sum += n * amp;
                norm += amp;
                p = p * 2.1f + 5.3f;
                amp *= 0.5f;
            }
            return sum / norm;
        }

        /// <summary>
        /// Терасування значення [0; 1]: steps уступів, кожен — рівна площадка й підйом
        /// шириною sharpness (0..1) від уступу. Класичний стилізований "мезо"-профіль.
        /// </summary>
        public static float Terrace(float x, float steps, float sharpness)
        {
            float s = saturate(x) * steps;
            float f = floor(s);
            float t = s - f;
            return (f + smoothstep(1f - sharpness, 1f, t)) / steps;
        }

        /// <summary>Гребеневий (ridged) шум 2D, [0; 1]. Дає гострі хребти / русла.</summary>
        public static float Ridged2(float2 p, int octaves)
        {
            float sum = 0f, amp = 0.5f, norm = 0f;
            for (int i = 0; i < octaves; i++)
            {
                float n = 1f - abs(noise.snoise(p));
                sum += amp * n * n;
                norm += amp;
                p = p * 2.07f - 9.31f;
                amp *= 0.5f;
            }
            return sum / norm;
        }
    }
}

using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Cora.World
{
    /// <summary>
    /// Біполярні осі середовища, у порядку відображення на панелі.
    /// Кожна вісь має діапазон [-1; +1], 0 — нейтральний баланс.
    /// </summary>
    public enum WorldAxis
    {
        /// <summary>Size / Розмір арени: 8×8 м (-1) … 40×40 м (0) … 120×120 м (+1). Див. <see cref="ArenaScale"/>.</summary>
        Size = 0,
        /// <summary>Climate / Клімат: Вічна мерзлота (-1) … Лава (+1).</summary>
        Climate = 1,
        /// <summary>Verticality / Висота: Закрита печера (-1) … Літаючі острови (+1).</summary>
        Verticality = 2,
        /// <summary>Terrain / Рельєф: Глибока западина (-1) … Високі гори (+1).</summary>
        Terrain = 3,
        /// <summary>Humidity / Вологість: Пустеля (-1) … Дощовий ліс (+1): річки, калюжі, озера.</summary>
        Humidity = 4,
        /// <summary>Sea level / Рівень моря: Високогір'я далеко від моря (-1) … Усе під водою (+1).</summary>
        SeaLevel = 5,
        /// <summary>Nature / Природа: Повна відсутність (-1) … Тропічні джунглі (+1).</summary>
        Nature = 6,
        /// <summary>Population / Заселеність: Великі руїни (-1) … Мегаполіс (+1).</summary>
        Population = 7,
        /// <summary>Anomaly / Аномалія: −1 дзеркалить температуру вигляду, +1 — вологість; форма лишається за справжнім кліматом.</summary>
        Anomaly = 8,
        /// <summary>Weather / Погода: −1 штиль і туман … 0 ясно … +1 буря (Cora.Weather.WeatherDirector; меш і план не перебудовує).</summary>
        Weather = 9
    }

    /// <summary>
    /// Вхідний стан діорами: Seed + значення восьми осей (те, що задає користувач).
    /// Серіалізується через JsonUtility.
    /// </summary>
    [Serializable]
    public struct WorldState : IEquatable<WorldState>
    {
        public const int AxisCount = 10;
        public const int MinSeed = 0;
        public const int MaxSeed = 1000;

        /// <summary>Seed генерації (0–1000).</summary>
        public int seed;

        [Tooltip("Розмір арени: -1 = 8 м, 0 = 40 м, +1 = 120 м.")]
        [Range(-1f, 1f)] public float size;
        [Range(-1f, 1f)] public float climate;
        [Range(-1f, 1f)] public float verticality;
        [Range(-1f, 1f)] public float terrain;
        [Range(-1f, 1f)] public float humidity;
        [Range(-1f, 1f)] public float seaLevel;
        [Range(-1f, 1f)] public float nature;
        [Range(-1f, 1f)] public float population;
        [Tooltip("Етап 3: аномалія (поки ні на що не впливає).")]
        [Range(-1f, 1f)] public float anomaly;
        [Tooltip("Етап 3: погода / час доби (поки ні на що не впливає).")]
        [Range(-1f, 1f)] public float weather;

        /// <summary>Нейтральний стан: усі осі 0 (арена 40×40 м), Seed 0.</summary>
        public static WorldState Neutral => default;

        /// <summary>Доступ до значення осі.</summary>
        public float this[WorldAxis axis]
        {
            get
            {
                switch (axis)
                {
                    case WorldAxis.Size: return size;
                    case WorldAxis.Climate: return climate;
                    case WorldAxis.Verticality: return verticality;
                    case WorldAxis.Terrain: return terrain;
                    case WorldAxis.Humidity: return humidity;
                    case WorldAxis.SeaLevel: return seaLevel;
                    case WorldAxis.Nature: return nature;
                    case WorldAxis.Population: return population;
                    case WorldAxis.Anomaly: return anomaly;
                    case WorldAxis.Weather: return weather;
                    default: throw new ArgumentOutOfRangeException(nameof(axis), axis, null);
                }
            }
            set
            {
                switch (axis)
                {
                    case WorldAxis.Size: size = value; break;
                    case WorldAxis.Climate: climate = value; break;
                    case WorldAxis.Verticality: verticality = value; break;
                    case WorldAxis.Terrain: terrain = value; break;
                    case WorldAxis.Humidity: humidity = value; break;
                    case WorldAxis.SeaLevel: seaLevel = value; break;
                    case WorldAxis.Nature: nature = value; break;
                    case WorldAxis.Population: population = value; break;
                    case WorldAxis.Anomaly: anomaly = value; break;
                    case WorldAxis.Weather: weather = value; break;
                    default: throw new ArgumentOutOfRangeException(nameof(axis), axis, null);
                }
            }
        }

        /// <summary>Копія з обмеженими осями [-1; +1] і Seed [0; 1000].</summary>
        public WorldState Clamped()
        {
            var s = this;
            s.seed = Mathf.Clamp(seed, MinSeed, MaxSeed);
            for (int i = 0; i < AxisCount; i++)
            {
                var axis = (WorldAxis)i;
                s[axis] = Mathf.Clamp(s[axis], -1f, 1f);
            }
            return s;
        }

        /// <summary>Найбільша абсолютна різниця між осями двох станів (0–2).</summary>
        public float MaxAxisDelta(WorldState other)
        {
            float max = 0f;
            for (int i = 0; i < AxisCount; i++)
            {
                var axis = (WorldAxis)i;
                max = Mathf.Max(max, Mathf.Abs(this[axis] - other[axis]));
            }
            return max;
        }

        /// <summary>Інтерполяція осей. Seed береться з <paramref name="b"/>.</summary>
        public static WorldState Lerp(WorldState a, WorldState b, float t)
        {
            var s = b;
            for (int i = 0; i < AxisCount; i++)
            {
                var axis = (WorldAxis)i;
                s[axis] = Mathf.LerpUnclamped(a[axis], b[axis], t);
            }
            return s;
        }

        /// <summary>Форматування значення для UI: "+0.35", "-0.30".</summary>
        public static string FormatValue(float v)
        {
            if (Mathf.Abs(v) < 0.005f) v = 0f;
            return v.ToString("+0.00;-0.00;+0.00", CultureInfo.InvariantCulture);
        }

        public bool Equals(WorldState o) => seed == o.seed && MaxAxisDelta(o) < 1e-5f;
        public override bool Equals(object obj) => obj is WorldState o && Equals(o);
        public override int GetHashCode() =>
            HashCode.Combine(seed, size, climate, verticality, terrain, humidity, HashCode.Combine(seaLevel, nature, population, anomaly, weather));

        /// <summary>Вектор стану в порядку осей: "[s, c, v, t, h, l, n, p, a, w]".</summary>
        public override string ToString()
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < AxisCount; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(FormatValue(this[(WorldAxis)i]));
            }
            return sb.Append(']').ToString();
        }
    }
}

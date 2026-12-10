using UnityEngine;

namespace Cora.Weather
{
    /// <summary>
    /// Налаштування світла й атмосфери (Пакет 3, Етап 2) — окремий файл, щоб підкручувати кольори в інспекторі без коду.
    /// Створити: Project → Create → Cora → Atmosphere Settings і вказати в AtmosphereDirector (об'єкт «Cora Weather»).
    /// Без файлу діють значення за замовчуванням (<see cref="CreateDefault"/>).
    ///
    /// Градієнти й криві — від часу доби, який задає вісь Weather: лівий край (0) — Weather −1 (схід сонця),
    /// середина (0.5) — Weather 0 (полудень), правий край (1) — Weather +1 (захід).
    /// </summary>
    [CreateAssetMenu(menuName = "Cora/Atmosphere Settings", fileName = "CoraAtmosphere")]
    public class AtmosphereSettings : ScriptableObject
    {
        [Header("Сонце")]
        [Tooltip("Найбільша висота сонця опівдні, °.")]
        [Range(10f, 89f)] public float noonElevation = 58f;
        [Tooltip("Висота сонця на небі на краях осі (схід / захід), °.")]
        [Range(-5f, 10f)] public float horizonElevation = 1f;
        [Tooltip("Найнижча висота, з якої світить Directional Light (щоб тіні не лягали на всю діораму), °.")]
        [Range(0f, 20f)] public float minLightElevation = 6f;
        [Tooltip("Азимут сходу (Weather −1), ° від +Z за годинниковою стрілкою; захід — навпроти.")]
        [Range(0f, 360f)] public float sunriseAzimuth = 90f;
        [Tooltip("Час згладжування руху сонця, с (перебудова, завантаження пресету).")]
        [Range(0f, 5f)] public float sunSmoothTime = 1.2f;
        public Gradient sunColor;
        public AnimationCurve sunIntensity;

        [Header("Ніч (годинник у UI може крутити й нічні години)")]
        [Tooltip("Колір і сила місячного світла (Directional Light уночі).")]
        public Color moonColor = new Color(0.62f, 0.72f, 1f);
        [Range(0f, 1f)] public float moonIntensity = 0.28f;
        [Tooltip("Найбільша висота місяця опівночі, °.")]
        [Range(10f, 89f)] public float moonElevation = 45f;
        [Tooltip("Ореол навколо місяця на небі (холодний і слабкий; удень там тепле сяйво сонця).")]
        public Color moonHalo = new Color(0.09f, 0.12f, 0.2f);
        public Color nightZenith = new Color(0.02f, 0.03f, 0.08f);
        public Color nightHorizon = new Color(0.07f, 0.09f, 0.17f);
        public Color nightGround = new Color(0.02f, 0.02f, 0.035f);
        [Range(0f, 2f)] public float nightAmbient = 0.55f;
        [Range(-3f, 0f)] public float nightExposure = -0.45f;
        [Range(-50f, 50f)] public float nightTemperature = -22f;

        [Header("Небо")]
        public Gradient skyZenith;
        public Gradient skyHorizon;
        public Gradient skyGround;
        [Tooltip("Колір заграви й сяйва навколо сонця.")]
        public Gradient sunGlow;
        [Tooltip("Сила заграви біля горизонту з боку сонця.")]
        public AnimationCurve sunGlowStrength;
        [Range(0.02f, 0.5f)] public float horizonBand = 0.12f;

        [Header("Навколишнє світло (Trilight)")]
        public AnimationCurve ambientIntensity;

        [Header("Буря")]
        [Tooltip("Сила затемнення в дощ і сніг: множник для послаблення сонця, неба, експозиції й темряви мли. 1 — як у першій версії.")]
        [Range(0f, 1f)] public float precipDarkness = 0.7f;
        [Tooltip("Сила затемнення в піщану бурю (і попіл). 1 — як у першій версії.")]
        [Range(0f, 1f)] public float sandDarkness = 0.6f;
        [Tooltip("Наскільки слабшає сонце в найсильнішу бурю.")]
        [Range(0f, 1f)] public float stormSunDim = 0.55f;
        [Range(0f, 1f)] public float stormAmbientDim = 0.35f;
        [Tooltip("Експозиція в найсильнішу бурю (Color Adjustments → Post Exposure).")]
        [Range(-3f, 0f)] public float stormExposure = -0.55f;
        [Range(-100f, 0f)] public float stormSaturation = -28f;
        [Range(-50f, 50f)] public float stormTemperature = -10f;

        [Header("Кольорокорекція за часом доби й кліматом")]
        [Tooltip("Баланс білого (теплота) за часом доби.")]
        public AnimationCurve timeTemperature;
        [Tooltip("Баланс білого за кліматом вигляду (−1 холод … +1 спека), по осі X — клімат від −1 до +1 (0..1).")]
        public AnimationCurve climateTemperature;
        [Tooltip("Насиченість за вологістю вигляду (−1 сухо … +1 волого), по осі X — 0..1.")]
        public AnimationCurve humiditySaturation;
        [Range(-50f, 50f)] public float contrast = 6f;

        [Header("Постобробка")]
        [Range(0f, 5f)] public float bloomIntensity = 0.6f;
        [Range(0f, 3f)] public float bloomThreshold = 1.0f;
        [Range(0f, 1f)] public float bloomScatter = 0.65f;
        [Range(0f, 1f)] public float vignette = 0.22f;
        [Range(0f, 1f)] public float filmGrain = 0.12f;

        [Header("Depth of Field (Bokeh), фокус — на кубі, навколо якого обертається камера")]
        public bool depthOfField = true;
        [Tooltip("Фокусна відстань, мм, на метр відстані до фокуса — розмиття однакове на будь-якій відстані камери.")]
        [Range(0.2f, 6f)] public float focalPerMeter = 2.2f;
        [Range(1f, 32f)] public float aperture = 5.6f;

        [Header("Тіні сонця")]
        [Tooltip("Дальність тіней підлаштовується під камеру так, щоб уся діорама завжди мала тіні: близько — чіткі, далі — грубіші (каскади).")]
        public bool adaptiveShadows = true;
        [Tooltip("Межі каскадів (частки дальності): ближні — дрібні й чіткі, останній — великий і грубий.")]
        public Vector3 cascadeSplits = new Vector3(0.08f, 0.22f, 0.5f);
        [Range(0f, 0.5f)] public float cascadeBorder = 0.12f;
        [Tooltip("Запас дальності понад відстань до найдальшого кута арени, частка арени.")]
        [Range(0f, 1f)] public float shadowMargin = 0.15f;

        [Header("Блискавка")]
        [Range(0f, 200f)] public float flashLightIntensity = 60f;
        public Color flashColor = new Color(0.78f, 0.84f, 1f);

        private void OnEnable() => FillMissing();

        /// <summary>Значення за замовчуванням (коли файлу налаштувань немає).</summary>
        public static AtmosphereSettings CreateDefault()
        {
            var s = CreateInstance<AtmosphereSettings>();
            s.name = "Cora Atmosphere (default)";
            s.hideFlags = HideFlags.DontSave;
            s.FillMissing();
            return s;
        }

        private static Gradient G(params (float t, Color c)[] keys)
        {
            var g = new Gradient();
            var ck = new GradientColorKey[keys.Length];
            for (int i = 0; i < keys.Length; i++) ck[i] = new GradientColorKey(keys[i].c, keys[i].t);
            g.SetKeys(ck, new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }

        // Новий файл налаштувань має «порожні» градієнти Unity — два білі ключі; їх теж вважаємо незаповненими.
        private static bool Empty(Gradient g)
        {
            if (g == null || g.colorKeys == null || g.colorKeys.Length < 2) return true;
            if (g.colorKeys.Length != 2) return false;
            return g.colorKeys[0].color == Color.white && g.colorKeys[1].color == Color.white;
        }
        private static bool Empty(AnimationCurve c) => c == null || c.length == 0;
        private static Color H(string hex) { ColorUtility.TryParseHtmlString(hex, out var c); return c; }

        /// <summary>Порожні поля (новий файл) — заповнюються стандартом. Значення, що ти вже змінив, не чіпає.</summary>
        public void FillMissing()
        {
            // Схід (0) — рожево-помаранчевий; ранок (0.2) — теплий; полудень (0.5) — білий; вечір (0.8) — золотий; захід (1) — помаранчевий.
            if (Empty(sunColor)) sunColor = G((0f, H("#FF9A5C")), (0.18f, H("#FFD3A0")), (0.5f, H("#FFF6EA")), (0.82f, H("#FFD08A")), (1f, H("#FF8A45")));
            if (Empty(sunIntensity)) sunIntensity = new AnimationCurve(new Keyframe(0f, 0.55f), new Keyframe(0.25f, 1.0f), new Keyframe(0.5f, 1.2f), new Keyframe(0.75f, 1.0f), new Keyframe(1f, 0.6f));
            if (Empty(skyZenith)) skyZenith = G((0f, H("#5E7CB8")), (0.25f, H("#5B93D6")), (0.5f, H("#4A8BD9")), (0.75f, H("#5A8CCB")), (1f, H("#4E5F9E")));
            if (Empty(skyHorizon)) skyHorizon = G((0f, H("#F2B9A0")), (0.25f, H("#CFE2F2")), (0.5f, H("#BFDDF5")), (0.75f, H("#E9D6B8")), (1f, H("#F4A878")));
            if (Empty(skyGround)) skyGround = G((0f, H("#6A6070")), (0.5f, H("#7D8790")), (1f, H("#6E5E5C")));
            if (Empty(sunGlow)) sunGlow = G((0f, H("#FF8C5A")), (0.3f, H("#FFE2B8")), (0.5f, H("#FFF4E0")), (0.7f, H("#FFDDA8")), (1f, H("#FF7A3C")));
            if (Empty(sunGlowStrength)) sunGlowStrength = new AnimationCurve(new Keyframe(0f, 0.85f), new Keyframe(0.25f, 0.15f), new Keyframe(0.5f, 0.05f), new Keyframe(0.75f, 0.15f), new Keyframe(1f, 0.9f));
            if (Empty(ambientIntensity)) ambientIntensity = new AnimationCurve(new Keyframe(0f, 0.75f), new Keyframe(0.5f, 1.0f), new Keyframe(1f, 0.75f));
            if (Empty(timeTemperature)) timeTemperature = new AnimationCurve(new Keyframe(0f, 18f), new Keyframe(0.25f, 5f), new Keyframe(0.5f, 0f), new Keyframe(0.75f, 6f), new Keyframe(1f, 22f));
            if (Empty(climateTemperature)) climateTemperature = new AnimationCurve(new Keyframe(0f, -14f), new Keyframe(0.5f, 0f), new Keyframe(1f, 10f));
            if (Empty(humiditySaturation)) humiditySaturation = new AnimationCurve(new Keyframe(0f, -12f), new Keyframe(0.5f, 0f), new Keyframe(1f, 8f));
        }
    }
}

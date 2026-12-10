using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>Шар розсіювання. Шари обробляються по черзі; великі об'єкти — першими, щоб дрібні їх оминали.</summary>
    public enum ScatterLayer
    {
        Tree = 0,
        Shrub = 1,
        Debris = 2,
        Hanging = 3,
        Wall = 4,
        Underwater = 5,
        WaterSurface = 6,
        Cover = 7,
    }

    /// <summary>Де саме стоїть модель.</summary>
    public enum ScatterWhere
    {
        /// <summary>На землі (нормаль вгору).</summary>
        Ground = 0,
        /// <summary>На стелі / під навісом (звисає від origin вниз).</summary>
        Ceiling = 1,
        /// <summary>На крутій стіні (накладка: +Y = нормаль стіни).</summary>
        Wall = 2,
        /// <summary>На дні під водою.</summary>
        Underwater = 3,
        /// <summary>На поверхні води над дном потрібної глибини.</summary>
        WaterSurface = 4,
    }

    /// <summary>Типи поверхні (можна поєднувати).</summary>
    [Flags]
    public enum ScatterSurface
    {
        None = 0,
        Soil = 1,
        Sand = 2,
        Snow = 4,
        Ice = 8,
        Rock = 16,
        Lava = 32,
        Any = Soil | Sand | Snow | Ice | Rock | Lava,
    }

    public enum ScatterCave { Outside = 0, Inside = 1, Any = 2 }

    /// <summary>Як модель реагує на людей.</summary>
    public enum ScatterHuman
    {
        /// <summary>Дика природа: вирубка й двори її прибирають.</summary>
        Wild = 0,
        /// <summary>Покрив: витоптується на стежках і подвір'ях, вирубка не впливає.</summary>
        Cover = 1,
        /// <summary>Лише у кільці вирубки (пні).</summary>
        Clearing = 2,
        /// <summary>Геологія: людей не помічає, лише не стає на будинки й дороги.</summary>
        Geology = 3,
    }

    /// <summary>
    /// Одне правило: де і скільки ставити модель. Модель може мати кілька правил (основне місце + «також»).
    /// Діапазони клімату й вологості — трапеції (a, b, c, d): 0 до a, плавно 1 з b до c, 0 після d.
    /// </summary>
    [Serializable]
    public class ScatterRule
    {
        [Tooltip("ID моделі з каталогу.")]
        public string id;
        public ScatterLayer layer;
        public ScatterWhere where;
        public ScatterSurface surfaces = ScatterSurface.Soil;
        public ScatterCave cave = ScatterCave.Outside;
        public ScatterHuman human = ScatterHuman.Wild;

        [Tooltip("Екземплярів на м² при ідеальних умовах і Nature = 0.")]
        [Min(0f)] public float density = 0.01f;

        [Tooltip("Клімат: трапеція (-1 мерзлота … +1 лава).")]
        public Vector4 climate = new Vector4(-1.1f, -1f, 1f, 1.1f);
        [Tooltip("Вологість: трапеція (-1 пустеля … +1 дощовий ліс).")]
        public Vector4 humidity = new Vector4(-1.1f, -1f, 1f, 1.1f);

        [Tooltip("Nature, з якого модель з'являється / після якого зникає.")]
        public Vector2 nature = new Vector2(-0.6f, 1.1f);
        [Tooltip("Population, у межах якого правило діє.")]
        public Vector2 population = new Vector2(-1.1f, 1.1f);

        [Tooltip("Нахил, °: мінімум і максимум.")]
        public Vector2 slope = new Vector2(0f, 35f);
        [Tooltip("Висота над водою, м (від'ємне — під водою). Для Underwater/WaterSurface — глибина з мінусом.")]
        public Vector2 aboveWater = new Vector2(0.15f, 1e4f);
        [Tooltip("Множник густини біля води (0–2 м над рівнем).")]
        [Min(0f)] public float shoreBoost;
        [Tooltip("Лише солона (морська) вода: 1; лише прісна: -1; будь-яка: 0.")]
        [Range(-1, 1)] public int seaWater;
        [Tooltip("Висоти діорами (0 низ … 1 верх), на яких правило діє.")]
        public Vector2 heightRange = new Vector2(-0.1f, 1.1f);

        [Tooltip("Розмір плям, м (0 — без плям). Квіти, грибниці, гаї.")]
        [Min(0f)] public float clusterScale;
        [Tooltip("Частка площі, яку займають плями (0.2 — рідко, 0.6 — часто).")]
        [Range(0.05f, 1f)] public float clusterCover = 0.4f;
        [Tooltip("Множник біля руїн (Population < 0).")]
        [Min(0f)] public float ruinBoost;

        [Tooltip("Масштаб: мінімум і максимум.")]
        public Vector2 scale = new Vector2(0.85f, 1.15f);
        [Tooltip("0 — стоїть вертикально, 1 — повністю за нормаллю схилу.")]
        [Range(0f, 1f)] public float align = 0.1f;
        [Tooltip("Мінімальна відстань до інших великих об'єктів (частка габаритного радіуса). 0 — без перевірки.")]
        [Range(0f, 1.5f)] public float spacing = 0.5f;
        [Tooltip("Чи залежить кількість від Nature (каміння — ні).")]
        public bool scalesWithNature = true;
        [Tooltip("Сила росту (0–1): наскільки розмір залежить від умов — на межі ареалу, високо в горах і на схилах менші.")]
        [Range(0f, 1f)] public float vigor;
        [Tooltip("Ширину (X/Z) брати від дерев, що ростуть тут (пеньки під тонкі хвойні — вужчі).")]
        public bool widthFromTrees;

        public ScatterRule() { }

        public ScatterRule Clone() => (ScatterRule)MemberwiseClone();
    }

    /// <summary>
    /// Правила розсіювання природи. Створи: Create → Cora → Scatter Rules, потім у меню компонента
    /// (⋮) → «Reset to defaults» — заповниться правилами з таблиці моделей. Далі можна правити в інспекторі.
    /// </summary>
    [CreateAssetMenu(menuName = "Cora/Scatter Rules", fileName = "ScatterRules")]
    public class ScatterRules : ScriptableObject
    {
        public static event Action<ScatterRules> Changed;

        [Header("Густота")]
        [Tooltip("Загальний множник кількості.")]
        [Range(0f, 3f)] public float densityMultiplier = 1f;
        [Tooltip("Максимум екземплярів у сцені (решта покриву відкидається).")]
        [Min(1000)] public int maxInstances = 60000;
        [Tooltip("Множник кількості за Nature: -1 … 0 … +1.")]
        public AnimationCurve natureDensity = new AnimationCurve(
            new Keyframe(-1f, 0f), new Keyframe(-0.5f, 0.2f), new Keyframe(0f, 1f), new Keyframe(0.5f, 1.6f), new Keyframe(1f, 2.4f));

        [Header("Масштаб під арену")]
        [Tooltip("Моделі мають реальний розмір. На маленьких аренах їх трохи зменшуємо: масштаб = clamp(sqrt(арена / це значення), min, 1).")]
        [Min(1f)] public float referenceArena = 40f;
        [Range(0.2f, 1f)] public float minPropScale = 0.45f;

        [Header("Вирубка біля поселень")]
        [Tooltip("Свіжих пеньків на одне житло: x — при Nature = -1, y — максимум при Nature = +1. Росте плавно (S-крива).")]
        public Vector2 stumpsPerHouse = new Vector2(0.3f, 2.5f);

        /// <summary>Скільки свіжих пеньків дозволено на поселення з такою кількістю житла.</summary>
        public int StumpBudget(int houses, float nature)
        {
            if (houses <= 0) return 0;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1f, 1f, nature));
            float perHouse = Mathf.Lerp(stumpsPerHouse.x, stumpsPerHouse.y, t * t * (3f - 2f * t));
            return Mathf.RoundToInt(houses * perHouse);
        }

        [Header("Правила")]
        public List<ScatterRule> rules = new List<ScatterRule>();

        private void OnValidate() => Changed?.Invoke(this);

        public float PropScale(float arenaSize) =>
            Mathf.Clamp(Mathf.Sqrt(Mathf.Max(arenaSize, 1f) / referenceArena), minPropScale, 1f);

        [ContextMenu("Reset to defaults")]
        public void ResetToDefaults()
        {
            rules = ScatterRuleDefaults.Create();
            Changed?.Invoke(this);
        }
    }

    /// <summary>Правила за замовчуванням (з таблиці «Моделі», колонка «Стиль / де»).</summary>
    public static class ScatterRuleDefaults
    {
        // Трапеції клімату (шкала ТЗ: -1 мерзлота · -0.75 арктика · -0.5 тундра · -0.25 зима · 0 літо
        //  · +0.25 тропіки · +0.5 екватор · +0.75 пустеля · +1 лава).
        private static Vector4 T(float a, float b, float c, float d) => new Vector4(a, b, c, d);
        private static readonly Vector4 AnyRange = T(-1.1f, -1f, 1f, 1.1f);

        private static List<ScatterRule> s_List;

        private static ScatterRule R(string id, ScatterLayer layer, float density, Vector4 climate, Vector4 humidity, float natureMin = -0.6f)
        {
            var r = new ScatterRule
            {
                id = id,
                layer = layer,
                where = ScatterWhere.Ground,
                density = density,
                climate = climate,
                humidity = humidity,
                nature = new Vector2(natureMin, 1.1f),
            };
            switch (layer)
            {
                case ScatterLayer.Tree: r.align = 0.08f; r.spacing = 0.55f; r.slope = new Vector2(0f, 32f); r.vigor = 1f; break;
                case ScatterLayer.Shrub: r.align = 0.3f; r.spacing = 0.45f; r.slope = new Vector2(0f, 38f); r.vigor = 0.6f; break;
                case ScatterLayer.Debris: r.align = 0.7f; r.spacing = 0.5f; r.slope = new Vector2(0f, 40f); break;
                case ScatterLayer.Cover: r.align = 0.6f; r.spacing = 0f; r.slope = new Vector2(0f, 38f); r.human = ScatterHuman.Cover; break;
            }
            s_List.Add(r);
            return r;
        }

        public static List<ScatterRule> Create()
        {
            s_List = new List<ScatterRule>();
            ScatterRule r;

            // ===================== ДЕРЕВА =====================
            // Гаї: кожен вид має свої плями (шум зі своїм зсувом), тож ліс складається з груп одного виду.
            r = R("tree_broad_a", ScatterLayer.Tree, 0.010f, T(-0.45f, -0.25f, 0.2f, 0.4f), T(-0.45f, -0.15f, 1f, 1.1f), -0.4f);
            r.clusterScale = 14f; r.clusterCover = 0.6f;
            r = R("tree_broad_b", ScatterLayer.Tree, 0.007f, T(-0.4f, -0.2f, 0.2f, 0.35f), T(-0.3f, 0f, 1f, 1.1f), -0.3f);
            r.clusterScale = 11f; r.clusterCover = 0.5f;
            r = R("tree_broad_c", ScatterLayer.Tree, 0.008f, T(-0.5f, -0.3f, 0.25f, 0.45f), T(-0.5f, -0.2f, 1f, 1.1f), -0.5f);
            r.ruinBoost = 3f; r.scale = new Vector2(0.7f, 1.15f); r.clusterScale = 12f; r.clusterCover = 0.55f;
            r = R("tree_conifer_a", ScatterLayer.Tree, 0.012f, T(-0.8f, -0.6f, -0.15f, 0.05f), T(-0.6f, -0.3f, 1f, 1.1f), -0.5f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Snow; r.clusterScale = 16f; r.clusterCover = 0.65f;
            r = R("tree_conifer_b", ScatterLayer.Tree, 0.008f, T(-0.7f, -0.5f, 0f, 0.15f), T(-0.6f, -0.4f, 1f, 1.1f), -0.45f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Snow | ScatterSurface.Sand; r.clusterScale = 12f; r.clusterCover = 0.5f;
            r = R("tree_conifer_c", ScatterLayer.Tree, 0.006f, T(-0.85f, -0.72f, -0.45f, -0.3f), T(-0.8f, -0.5f, 1f, 1.1f), -0.6f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Snow; r.slope = new Vector2(0f, 40f);
            // Конусні ялинки на межі лісу в горах.
            r = R("tree_conifer_c", ScatterLayer.Tree, 0.004f, T(-0.5f, -0.3f, 0.1f, 0.3f), T(-0.6f, -0.3f, 1f, 1.1f), -0.5f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Snow; r.heightRange = new Vector2(0.7f, 1.1f);

            r = R("tree_palm_a", ScatterLayer.Tree, 0.003f, T(0.15f, 0.3f, 0.7f, 0.85f), T(-0.5f, -0.2f, 1f, 1.1f), -0.4f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand; r.shoreBoost = 5f;
            // Оаза: пальми біля води навіть у пустелі.
            r = R("tree_palm_a", ScatterLayer.Tree, 0f, T(0.4f, 0.55f, 0.9f, 0.95f), T(-1.1f, -1f, -0.3f, 0f), -0.4f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand; r.shoreBoost = 1f; r.aboveWater = new Vector2(0.2f, 4f);
            r.density = 0.02f;
            r = R("tree_palm_b", ScatterLayer.Tree, 0.003f, T(0.15f, 0.3f, 0.6f, 0.75f), T(-0.2f, 0.1f, 1f, 1.1f), -0.4f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand; r.shoreBoost = 4f;
            r = R("tree_jungle_a", ScatterLayer.Tree, 0.008f, T(0.15f, 0.3f, 0.6f, 0.72f), T(0.1f, 0.4f, 1f, 1.1f), -0.2f);
            r.clusterScale = 12f; r.clusterCover = 0.6f;
            r = R("tree_jungle_b", ScatterLayer.Tree, 0.006f, T(0.12f, 0.25f, 0.6f, 0.72f), T(-0.1f, 0.2f, 1f, 1.1f), -0.3f);
            r.clusterScale = 10f; r.clusterCover = 0.55f;
            r = R("tree_acacia", ScatterLayer.Tree, 0.004f, T(0.3f, 0.45f, 0.8f, 0.9f), T(-0.8f, -0.6f, -0.1f, 0.15f), -0.5f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand;
            r = R("tree_baobab", ScatterLayer.Tree, 0.0015f, T(0.3f, 0.45f, 0.75f, 0.85f), T(-0.7f, -0.5f, -0.1f, 0.1f), -0.3f);
            r.spacing = 0.7f; r.vigor = 0.5f;
            // Верба — лише біля води.
            r = R("tree_willow", ScatterLayer.Tree, 0.012f, T(-0.4f, -0.2f, 0.25f, 0.4f), T(-0.3f, 0f, 1f, 1.1f), -0.3f);
            r.aboveWater = new Vector2(0.1f, 2.5f);
            // Мангри — щільними гаями на мілині вздовж берега (не по всій воді).
            r = R("tree_mangrove", ScatterLayer.Tree, 0.016f, T(0.15f, 0.3f, 0.7f, 0.8f), T(-0.2f, 0.2f, 1f, 1.1f), -0.3f);
            r.where = ScatterWhere.Underwater; r.aboveWater = new Vector2(-0.7f, 0.4f); r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand;
            r.slope = new Vector2(0f, 20f); r.clusterScale = 9f; r.clusterCover = 0.3f; r.spacing = 0.35f; r.shoreBoost = 1.5f;
            r.scale = new Vector2(0.75f, 1.2f);

            r = R("cactus_column", ScatterLayer.Tree, 0.004f, T(0.45f, 0.6f, 0.92f, 0.97f), T(-1.1f, -1f, -0.4f, -0.15f), -0.6f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand; r.spacing = 0.8f;
            r = R("cactus_branch", ScatterLayer.Tree, 0.002f, T(0.45f, 0.6f, 0.92f, 0.97f), T(-1.1f, -1f, -0.4f, -0.15f), -0.5f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand; r.spacing = 0.8f;

            // Мертві дерева: посуха, мороз, рідко між живими при низькій Nature.
            r = R("tree_dead", ScatterLayer.Tree, 0.003f, T(-0.2f, 0f, 0.6f, 0.9f), T(-1.1f, -1f, -0.6f, -0.4f), -0.8f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand;
            r = R("tree_dead", ScatterLayer.Tree, 0.002f, T(-1.1f, -1f, -0.75f, -0.6f), AnyRange, -0.8f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Snow;
            r = R("tree_dead", ScatterLayer.Tree, 0.002f, T(-0.6f, -0.4f, 0.5f, 0.7f), AnyRange, -0.9f);
            r.nature = new Vector2(-0.9f, 0.05f);
            r = R("tree_burnt", ScatterLayer.Tree, 0.004f, T(0.82f, 0.9f, 1f, 1.1f), AnyRange, -0.9f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand | ScatterSurface.Rock; r.slope = new Vector2(0f, 45f);

            // ===================== КУЩІ =====================
            R("bush_round", ScatterLayer.Shrub, 0.03f, T(-0.4f, -0.2f, 0.5f, 0.65f), T(-0.3f, 0f, 1f, 1.1f), -0.5f).ruinBoost = 2f;
            r = R("bush_low", ScatterLayer.Shrub, 0.03f, T(-0.8f, -0.6f, 0.75f, 0.9f), T(-0.7f, -0.4f, 1f, 1.1f), -0.6f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Snow | ScatterSurface.Sand; r.ruinBoost = 1.5f;
            r = R("bush_dry", ScatterLayer.Shrub, 0.02f, T(-0.2f, 0f, 0.92f, 0.98f), T(-1.1f, -1f, -0.3f, 0f), -0.8f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand | ScatterSurface.Rock; r.slope = new Vector2(0f, 45f);
            R("bush_tropic", ScatterLayer.Shrub, 0.03f, T(0.12f, 0.25f, 0.65f, 0.75f), T(-0.1f, 0.2f, 1f, 1.1f), -0.4f).ruinBoost = 2f;

            // ===================== ДРІБНА ДЕРЕВИНА / ГРИБИ =====================
            r = R("log_fallen", ScatterLayer.Debris, 0.0015f, T(-0.8f, -0.6f, 0.6f, 0.72f), T(-0.5f, -0.2f, 1f, 1.1f), -0.3f);
            r.align = 0.85f; r.slope = new Vector2(0f, 25f);
            r = R("stump_old", ScatterLayer.Debris, 0.0007f, T(-0.8f, -0.6f, 0.6f, 0.72f), T(-0.5f, -0.2f, 1f, 1.1f), -0.4f);
            r.align = 0.6f; r.ruinBoost = 2f; r.widthFromTrees = true; r.scale = new Vector2(0.6f, 0.95f);
            // Свіжі пеньки — лише на вирубках біля поселень; не множаться від Nature.
            r = R("stump_fresh", ScatterLayer.Debris, 0.012f, T(-0.85f, -0.7f, 0.7f, 0.85f), T(-0.7f, -0.4f, 1f, 1.1f), -0.8f);
            r.human = ScatterHuman.Clearing; r.align = 0.6f; r.population = new Vector2(0.05f, 1.1f);
            r.scalesWithNature = false; r.widthFromTrees = true; r.spacing = 0.8f; r.scale = new Vector2(0.55f, 0.85f);
            r = R("mushrooms", ScatterLayer.Debris, 0.008f, T(-0.6f, -0.3f, 0.6f, 0.72f), T(0.1f, 0.4f, 1f, 1.1f), -0.2f);
            r.clusterScale = 6f; r.clusterCover = 0.3f; r.spacing = 0f; r.align = 0.8f;
            r = R("mushrooms", ScatterLayer.Debris, 0.06f, T(-0.6f, -0.4f, 0.8f, 0.9f), T(-0.3f, 0f, 1f, 1.1f), -0.6f);
            r.cave = ScatterCave.Inside; r.clusterScale = 4f; r.clusterCover = 0.35f; r.spacing = 0f; r.scale = new Vector2(1.2f, 2.4f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Rock | ScatterSurface.Sand; r.slope = new Vector2(0f, 40f);
            r = R("driftwood", ScatterLayer.Debris, 0.006f, T(-0.85f, -0.7f, 0.85f, 0.92f), AnyRange, -1f);
            r.surfaces = ScatterSurface.Sand | ScatterSurface.Soil | ScatterSurface.Snow; r.aboveWater = new Vector2(0.05f, 1.2f);
            r.align = 0.9f; r.scalesWithNature = false; r.human = ScatterHuman.Geology;

            // Мушлі на теплих морських пляжах (смуга прибою).
            r = R("shells", ScatterLayer.Debris, 0.012f, T(0.05f, 0.25f, 0.88f, 0.95f), AnyRange, -1f);
            r.surfaces = ScatterSurface.Sand; r.aboveWater = new Vector2(0.02f, 1.4f); r.seaWater = 1; r.slope = new Vector2(0f, 20f);
            r.align = 1f; r.scalesWithNature = false; r.human = ScatterHuman.Cover; r.clusterScale = 3f; r.clusterCover = 0.45f; r.spacing = 0f;
            r.scale = new Vector2(0.7f, 1.2f);

            // ===================== КАМІННЯ (геологія — не залежить від Nature) =====================
            r = R("rock_boulder", ScatterLayer.Debris, 0.005f, AnyRange, AnyRange, -1f);
            r.surfaces = ScatterSurface.Any & ~ScatterSurface.Lava; r.slope = new Vector2(0f, 55f); r.align = 1f;
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.scale = new Vector2(0.6f, 1.6f); r.aboveWater = new Vector2(-500f, 1e4f); r.cave = ScatterCave.Any;
            r = R("rock_slab", ScatterLayer.Debris, 0.003f, AnyRange, AnyRange, -1f);
            r.surfaces = ScatterSurface.Any & ~ScatterSurface.Lava; r.slope = new Vector2(5f, 50f); r.align = 1f;
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.scale = new Vector2(0.7f, 1.4f); r.aboveWater = new Vector2(-500f, 1e4f); r.cave = ScatterCave.Any;
            r = R("rock_pebbles", ScatterLayer.Debris, 0.015f, AnyRange, AnyRange, -1f);
            r.surfaces = ScatterSurface.Any & ~ScatterSurface.Lava; r.slope = new Vector2(0f, 35f); r.align = 1f; r.spacing = 0f;
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.shoreBoost = 4f; r.aboveWater = new Vector2(-500f, 1e4f); r.cave = ScatterCave.Any;
            // Печери: розсип каміння й валунів на долівці.
            r = R("rock_pebbles", ScatterLayer.Debris, 0.05f, AnyRange, AnyRange, -1f);
            r.cave = ScatterCave.Inside; r.surfaces = ScatterSurface.Any & ~ScatterSurface.Lava; r.slope = new Vector2(0f, 40f); r.align = 1f; r.spacing = 0f;
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.aboveWater = new Vector2(-500f, 1e4f); r.clusterScale = 3f; r.clusterCover = 0.5f;
            r = R("rock_boulder", ScatterLayer.Debris, 0.012f, AnyRange, AnyRange, -1f);
            r.cave = ScatterCave.Inside; r.surfaces = ScatterSurface.Any & ~ScatterSurface.Lava; r.slope = new Vector2(0f, 50f); r.align = 1f;
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.aboveWater = new Vector2(-500f, 1e4f); r.scale = new Vector2(0.35f, 1.1f);
            // Дно: більше каміння, ніж на суші.
            r = R("rock_pebbles", ScatterLayer.Debris, 0.04f, AnyRange, AnyRange, -1f);
            r.surfaces = ScatterSurface.Any; r.slope = new Vector2(0f, 45f); r.align = 1f; r.spacing = 0f; r.cave = ScatterCave.Any;
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.aboveWater = new Vector2(-500f, -0.4f); r.clusterScale = 5f; r.clusterCover = 0.5f;
            r = R("rock_boulder", ScatterLayer.Debris, 0.008f, AnyRange, AnyRange, -1f);
            r.surfaces = ScatterSurface.Any; r.slope = new Vector2(0f, 60f); r.align = 1f; r.cave = ScatterCave.Any;
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.aboveWater = new Vector2(-500f, -0.4f); r.scale = new Vector2(0.5f, 1.8f);
            // Затонуле: колоди, корчі, а де є/були люди — бочки, ящики, човен; біля руїн — уламки.
            r = R("log_fallen", ScatterLayer.Debris, 0.002f, T(-0.85f, -0.7f, 0.75f, 0.85f), AnyRange, -1f);
            r.surfaces = ScatterSurface.Any; r.aboveWater = new Vector2(-500f, -0.5f); r.align = 0.9f; r.slope = new Vector2(0f, 30f);
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.cave = ScatterCave.Any;
            r = R("driftwood", ScatterLayer.Debris, 0.003f, T(-0.85f, -0.7f, 0.85f, 0.92f), AnyRange, -1f);
            r.surfaces = ScatterSurface.Any; r.aboveWater = new Vector2(-500f, -0.3f); r.align = 0.95f; r.slope = new Vector2(0f, 40f);
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.cave = ScatterCave.Any;
            r = R("prop_barrel", ScatterLayer.Debris, 0.0008f, T(-0.85f, -0.7f, 0.85f, 0.92f), AnyRange, -1f);
            r.surfaces = ScatterSurface.Any; r.aboveWater = new Vector2(-500f, -0.6f); r.align = 1f; r.population = new Vector2(-0.3f, 1.1f);
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.scale = new Vector2(0.9f, 1.1f);
            r = R("prop_crates", ScatterLayer.Debris, 0.0005f, T(-0.85f, -0.7f, 0.85f, 0.92f), AnyRange, -1f);
            r.surfaces = ScatterSurface.Any; r.aboveWater = new Vector2(-500f, -0.8f); r.align = 1f; r.population = new Vector2(-0.3f, 1.1f);
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.scale = new Vector2(0.9f, 1.1f);
            r = R("boat_small", ScatterLayer.Debris, 0.00015f, T(-0.85f, -0.7f, 0.85f, 0.92f), AnyRange, -1f);
            r.surfaces = ScatterSurface.Any; r.aboveWater = new Vector2(-500f, -1.2f); r.align = 1f; r.slope = new Vector2(0f, 25f); r.population = new Vector2(-0.6f, 1.1f);
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.spacing = 0.9f; r.scale = new Vector2(0.95f, 1.05f);
            r = R("gr_rubble_a", ScatterLayer.Debris, 0.0012f, AnyRange, AnyRange, -1f);
            r.surfaces = ScatterSurface.Any; r.aboveWater = new Vector2(-500f, -0.5f); r.align = 1f; r.population = new Vector2(-1.1f, -0.3f);
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.ruinBoost = 2f;
            r = R("gr_rubble_b", ScatterLayer.Debris, 0.0012f, AnyRange, AnyRange, -1f);
            r.surfaces = ScatterSurface.Any; r.aboveWater = new Vector2(-500f, -0.5f); r.align = 1f; r.population = new Vector2(-1.1f, -0.3f);
            r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.ruinBoost = 2f;
            r = R("rock_stalagmite", ScatterLayer.Debris, 0.04f, AnyRange, AnyRange, -1f);
            r.cave = ScatterCave.Inside; r.surfaces = ScatterSurface.Any & ~ScatterSurface.Lava; r.slope = new Vector2(0f, 35f);
            r.align = 0.3f; r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.scale = new Vector2(0.6f, 1.8f);
            r = R("rock_cairn", ScatterLayer.Debris, 0.0006f, T(-1.1f, -1f, 0.6f, 0.8f), AnyRange, -1f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Snow | ScatterSurface.Rock; r.heightRange = new Vector2(0.75f, 1.1f);
            r.slope = new Vector2(0f, 25f); r.align = 0.15f; r.scalesWithNature = false; r.human = ScatterHuman.Geology;
            r = R("termite_mound", ScatterLayer.Debris, 0.0015f, T(0.3f, 0.45f, 0.75f, 0.85f), T(-0.8f, -0.6f, 0f, 0.2f), -0.6f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand; r.align = 0.2f; r.scale = new Vector2(0.7f, 1.4f);

            // ===================== ПОКРИВ =====================
            r = R("grass_tuft", ScatterLayer.Cover, 1.2f, T(-0.8f, -0.6f, 0.75f, 0.9f), T(-0.7f, -0.3f, 1f, 1.1f), -0.8f);
            r.scale = new Vector2(0.75f, 1.3f);
            // Пустеля: рідкі солом'яні пучки.
            r = R("grass_tuft", ScatterLayer.Cover, 0.05f, T(0.35f, 0.5f, 0.9f, 0.95f), T(-1.1f, -1f, -0.3f, -0.1f), -0.8f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand; r.scale = new Vector2(0.5f, 0.8f);
            r = R("grass_tall", ScatterLayer.Cover, 0.3f, T(-0.4f, -0.2f, 0.6f, 0.8f), T(-0.6f, -0.3f, 0.6f, 0.9f), -0.4f);
            r.clusterScale = 8f; r.clusterCover = 0.6f;
            // Береги й мілина разом з очеретом.
            r = R("grass_tall", ScatterLayer.Cover, 0.6f, T(-0.5f, -0.3f, 0.8f, 0.9f), T(-0.6f, -0.3f, 1f, 1.1f), -0.5f);
            r.aboveWater = new Vector2(-0.2f, 0.8f); r.scale = new Vector2(1f, 1.4f);
            r = R("grass_dune", ScatterLayer.Cover, 0.12f, T(-0.8f, -0.6f, 0.9f, 0.95f), AnyRange, -0.8f);
            r.surfaces = ScatterSurface.Sand;
            r = R("grass_dune", ScatterLayer.Cover, 0.1f, T(-0.8f, -0.65f, -0.3f, -0.1f), T(-1.1f, -1f, 0.2f, 0.5f), -0.7f);
            r.surfaces = ScatterSurface.Soil | ScatterSurface.Snow;
            r = R("fern", ScatterLayer.Cover, 0.06f, T(-0.4f, -0.2f, 0.6f, 0.72f), T(0f, 0.3f, 1f, 1.1f), -0.2f);
            r.clusterScale = 7f; r.clusterCover = 0.5f; r.ruinBoost = 2f;
            r = R("fern", ScatterLayer.Cover, 0.08f, T(-0.3f, -0.1f, 0.7f, 0.8f), T(-0.2f, 0.1f, 1f, 1.1f), -0.4f);
            r.cave = ScatterCave.Inside; r.surfaces = ScatterSurface.Soil | ScatterSurface.Rock;
            r = R("flowers_a", ScatterLayer.Cover, 0.12f, T(-0.3f, -0.1f, 0.6f, 0.72f), T(-0.2f, 0.1f, 1f, 1.1f), -0.2f);
            r.clusterScale = 5f; r.clusterCover = 0.3f;
            r = R("flowers_b", ScatterLayer.Cover, 0.12f, T(-0.75f, -0.55f, 0.1f, 0.3f), T(-0.4f, -0.1f, 1f, 1.1f), -0.3f);
            r.clusterScale = 4f; r.clusterCover = 0.3f;
            r = R("reeds", ScatterLayer.Cover, 0.25f, T(-0.5f, -0.3f, 0.85f, 0.92f), T(-0.6f, -0.3f, 1f, 1.1f), -0.5f);
            r.aboveWater = new Vector2(-0.5f, 0.3f); r.surfaces = ScatterSurface.Soil | ScatterSurface.Sand; r.clusterScale = 5f; r.clusterCover = 0.6f;
            r.where = ScatterWhere.Underwater;

            // ===================== ВОДА =====================
            r = R("lily_pads", ScatterLayer.WaterSurface, 0.08f, T(-0.1f, 0.1f, 0.85f, 0.92f), T(-0.4f, -0.1f, 1f, 1.1f), -0.3f);
            r.where = ScatterWhere.WaterSurface; r.aboveWater = new Vector2(-1.5f, -0.2f); r.seaWater = -1; r.clusterScale = 5f; r.clusterCover = 0.4f;
            r.surfaces = ScatterSurface.Any; r.slope = new Vector2(0f, 60f); r.spacing = 0f; r.align = 0f;
            r = R("ice_floe", ScatterLayer.WaterSurface, 0.02f, T(-0.85f, -0.75f, -0.5f, -0.4f), AnyRange, -1f);
            r.where = ScatterWhere.WaterSurface; r.aboveWater = new Vector2(-50f, -0.5f); r.scalesWithNature = false; r.human = ScatterHuman.Geology;
            r.surfaces = ScatterSurface.Any; r.slope = new Vector2(0f, 90f); r.spacing = 0f; r.align = 0f; r.scale = new Vector2(0.6f, 1.8f);
            r = R("seaweed", ScatterLayer.Underwater, 0.15f, T(-0.9f, -0.7f, 0.85f, 0.92f), AnyRange, -0.6f);
            r.where = ScatterWhere.Underwater; r.aboveWater = new Vector2(-500f, -0.5f); r.cave = ScatterCave.Any; r.surfaces = ScatterSurface.Any; r.slope = new Vector2(0f, 50f);
            r.clusterScale = 6f; r.clusterCover = 0.5f; r.spacing = 0f; r.align = 0.3f; r.scale = new Vector2(0.7f, 1.5f);
            r = R("coral_a", ScatterLayer.Underwater, 0.06f, T(0.2f, 0.35f, 0.85f, 0.92f), AnyRange, -0.5f);
            r.where = ScatterWhere.Underwater; r.aboveWater = new Vector2(-500f, -0.4f); r.seaWater = 1; r.surfaces = ScatterSurface.Any;
            r.slope = new Vector2(0f, 45f); r.clusterScale = 5f; r.clusterCover = 0.5f; r.spacing = 0f; r.align = 0.6f; r.scale = new Vector2(0.7f, 1.6f);
            r = R("coral_b", ScatterLayer.Underwater, 0.06f, T(0.2f, 0.35f, 0.85f, 0.92f), AnyRange, -0.5f);
            r.where = ScatterWhere.Underwater; r.aboveWater = new Vector2(-500f, -0.4f); r.seaWater = 1; r.surfaces = ScatterSurface.Any;
            r.slope = new Vector2(0f, 45f); r.clusterScale = 5f; r.clusterCover = 0.5f; r.spacing = 0f; r.align = 0.8f; r.scale = new Vector2(0.8f, 1.8f);

            // ===================== ЗВИСАЄ / НА СТІНАХ =====================
            r = R("vine_hang", ScatterLayer.Hanging, 0.08f, T(-0.4f, -0.1f, 0.75f, 0.88f), T(-0.3f, 0f, 1f, 1.1f), -0.2f);
            r.where = ScatterWhere.Ceiling; r.cave = ScatterCave.Any; r.surfaces = ScatterSurface.Any & ~ScatterSurface.Lava & ~ScatterSurface.Ice;
            r.slope = new Vector2(0f, 180f); r.spacing = 0f; r.align = 0f; r.scale = new Vector2(0.7f, 1.4f); r.human = ScatterHuman.Geology;
            r = R("rock_stalactite", ScatterLayer.Hanging, 0.04f, AnyRange, AnyRange, -1f);
            r.where = ScatterWhere.Ceiling; r.cave = ScatterCave.Inside; r.surfaces = ScatterSurface.Any;
            r.slope = new Vector2(0f, 180f); r.spacing = 0f; r.align = 0f; r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.scale = new Vector2(0.6f, 1.6f);
            r = R("rock_stalactite", ScatterLayer.Hanging, 0.015f, AnyRange, AnyRange, -1f);
            r.where = ScatterWhere.Ceiling; r.cave = ScatterCave.Outside; r.surfaces = ScatterSurface.Any;
            r.slope = new Vector2(0f, 180f); r.spacing = 0f; r.align = 0f; r.scalesWithNature = false; r.human = ScatterHuman.Geology; r.scale = new Vector2(0.5f, 1.2f);
            r = R("ivy_patch", ScatterLayer.Wall, 0.02f, T(-0.4f, -0.2f, 0.6f, 0.72f), T(-0.2f, 0.1f, 1f, 1.1f), 0f);
            r.where = ScatterWhere.Wall; r.surfaces = ScatterSurface.Any & ~ScatterSurface.Lava & ~ScatterSurface.Ice & ~ScatterSurface.Snow;
            r.slope = new Vector2(55f, 120f); r.spacing = 0f; r.align = 1f; r.ruinBoost = 3f; r.cave = ScatterCave.Any;

            var list = s_List;
            s_List = null;
            return list;
        }
    }
}

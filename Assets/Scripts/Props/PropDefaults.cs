using System.Collections.Generic;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>Як модель реагує на клімат у шейдері Cora/Prop (група тону).</summary>
    public enum ToneGroup
    {
        None = 0,
        /// <summary>Листяні дерева й кущі: літо → холод (буре) → посуха (оливкове) → тропіки (соковите).</summary>
        Leaves = 1,
        /// <summary>Хвоя: вічнозелена, лише темніє в холоді.</summary>
        Conifer = 2,
        /// <summary>Трава: той самий тон, що й трава рельєфу (палітра), жовтіє першою.</summary>
        Grass = 3,
        /// <summary>Тропічне листя: соковите, реагує лише на вологість.</summary>
        Tropic = 4,
        /// <summary>Кактуси: сизо-зелені, майже не змінюються.</summary>
        Succulent = 5,
        /// <summary>Суха / мертва деревина: світліє й сіріє.</summary>
        DeadWood = 6,
        /// <summary>Корали: яскравий колір із набору (за позицією екземпляра).</summary>
        Coral = 7,
        /// <summary>Каміння: тон і текстура шару Rock палітри (трипланарно).</summary>
        Rock = 8,
        /// <summary>Стіни будинків (за стилем) — поки не використовується.</summary>
        Walls = 9,
        /// <summary>Лід: колір льоду палітри.</summary>
        Ice = 10,
        /// <summary>Глина / ґрунт (термітник): тон ґрунту.</summary>
        Earth = 11,
        /// <summary>Мармур великих руїн: власна текстура/прожилки без тону стилю, мох знизу вгору (Pop, Nature, вологість).</summary>
        Marble = 12,
    }

    /// <summary>Яким матеріалом малювати модель (окремий матеріал у каталозі; без нього — матеріал за типом).</summary>
    public enum MaterialGroup
    {
        Default = 0,
        /// <summary>Білий камінь-кварц великих руїн (gr_*).</summary>
        Marble = 1,
        /// <summary>Лід: іглу, крижини.</summary>
        Ice = 2,
    }

    /// <summary>Форма заглушки для моделі, якої ще немає.</summary>
    public enum PlaceholderShape { Box, House, FlatHouse, Tower, Dome, Cone, Cylinder, Ruin }

    /// <summary>Налаштування моделі, яких немає у FBX: тон, вітер, заглиблення, заглушка, обертання.</summary>
    public struct PropTraits
    {
        public ToneGroup tone;
        /// <summary>0 — нерухомо, 1 — трава.</summary>
        public float wind;
        /// <summary>Висота «засипання» низу ґрунтом у шейдері, м.</summary>
        public float burial;
        public PlaceholderShape shape;
        /// <summary>Ширина (уздовж фасаду), глибина (перед—зад), висота, м.</summary>
        public Vector3 size;
        /// <summary>Вісь обертання деталі _spin у просторі імпорту (X = вісь переду).</summary>
        public Vector3 spinAxis;
        /// <summary>Швидкість обертання, °/с.</summary>
        public float spinSpeed;
        /// <summary>Маяк: обертовий промінь світла (LighthouseBeacon) на висоті ліхтаря.</summary>
        public bool beacon;
        public Color color;
        /// <summary>Окремий матеріал (мармур, лід).</summary>
        public MaterialGroup material;
        /// <summary>Поправка повороту моделі навколо Y, ° (якщо модель експортовано з іншим «передом»).</summary>
        public float yawOffset;
        /// <summary>Частка будівель цього типу зі світлом у вікнах (емісія маски B); 0 — ніколи.</summary>
        public float windowsLit;
        /// <summary>Мох (шейдер Cora/Prop, _Moss): 1 — звичайні руїни, ~0.5 — хати (видно лише покинутими); мармур — завжди.</summary>
        public float moss;
        /// <summary>Колір світіння — від клімату вигляду (кристали).</summary>
        public bool crystalTint;
        /// <summary>Плаває на воді (човни): шейдер піднімає з водою від дощу й гойдає на хвилях (лише якщо півот на ватерлінії).</summary>
        public bool floats;
    }

    /// <summary>Значення за замовчуванням для кожного ID (з таблиці моделей).</summary>
    public static class PropDefaults
    {
        private static Dictionary<string, PropTraits> s_Table;

        private static readonly Color Wall = new Color(0.84f, 0.76f, 0.64f);
        private static readonly Color WallDark = new Color(0.60f, 0.50f, 0.40f);
        private static readonly Color Clay = new Color(0.86f, 0.70f, 0.52f);
        private static readonly Color Ruin = new Color(0.62f, 0.60f, 0.57f);
        private static readonly Color Landmark = new Color(0.78f, 0.74f, 0.82f);
        private static readonly Color Wood = new Color(0.55f, 0.42f, 0.30f);
        private static readonly Color Snow = new Color(0.92f, 0.95f, 0.98f);
        private static readonly Color Hide = new Color(0.62f, 0.52f, 0.42f);

        public static PropTraits Get(string id)
        {
            if (s_Table == null) Build();
            if (s_Table.TryGetValue(id, out var t)) return t;
            // Невідома модель: нейтрально.
            return new PropTraits { tone = ToneGroup.None, wind = 0f, burial = 0.1f, shape = PlaceholderShape.Box, size = Vector3.one, color = Wall };
        }

        private static void N(string id, ToneGroup tone, float wind, float burial) =>
            s_Table[id] = new PropTraits { tone = tone, wind = wind, burial = burial, shape = PlaceholderShape.Box, size = Vector3.one, color = Wood };

        /// <summary>Житло й сараї-плейсхолдери трохи менші за реальні розміри — у масштабі діорами вони читались завеликими.</summary>
        public const float PlaceholderHouseScale = 0.78f;

        private static void B(string id, PlaceholderShape shape, float w, float d, float h, Color c, float burial = 0.25f)
        {
            if (id.Contains("_house") || id.Contains("_barn")) { w *= PlaceholderHouseScale; d *= PlaceholderHouseScale; h *= PlaceholderHouseScale; }
            s_Table[id] = new PropTraits { tone = ToneGroup.None, wind = 0f, burial = burial, shape = shape, size = new Vector3(w, d, h), color = c };
        }

        private static void Spin(string id, Vector3 axis, float speed)
        {
            var t = s_Table[id];
            t.spinAxis = axis;
            t.spinSpeed = speed;
            s_Table[id] = t;
        }

        /// <summary>Додатковий поворот моделі навколо Y (градуси; додатний — за годинниковою, як в Unity).</summary>
        private static void YawOffset(string id, float deg)
        {
            var t = s_Table[id];
            t.yawOffset = deg;
            s_Table[id] = t;
        }

        private static void CrystalTint(string id)
        {
            var t = s_Table[id];
            t.crystalTint = true;
            s_Table[id] = t;
        }

        private static void Floats(string id)
        {
            var t = s_Table[id];
            t.floats = true;
            s_Table[id] = t;
        }

        private static void Wind(string id, float w)
        {
            var t = s_Table[id];
            t.wind = w;
            s_Table[id] = t;
        }

        /// <summary>Загальний множник моху (×0.6 — після перевірки на руїнах його було забагато).</summary>
        public const float MossScale = 0.6f;

        private static void SetMoss(string id, float v)
        {
            var t = s_Table[id];
            t.moss = v * MossScale;
            s_Table[id] = t;
        }

        private static void Beacon(string id)
        {
            var t = s_Table[id];
            t.beacon = true;
            s_Table[id] = t;
        }

        private static void Mat(string id, MaterialGroup m, ToneGroup tone)
        {
            var t = s_Table[id];
            t.material = m;
            t.tone = tone;
            s_Table[id] = t;
        }

        private static void Lit(string id, float share)
        {
            var t = s_Table[id];
            t.windowsLit = share;
            s_Table[id] = t;
        }

        private static void Build()
        {
            s_Table = new Dictionary<string, PropTraits>();

            // ---------- Рослинність ----------
            N("tree_broad_a", ToneGroup.Leaves, 0.25f, 0.12f);
            N("tree_broad_b", ToneGroup.Leaves, 0.25f, 0.12f);
            N("tree_broad_c", ToneGroup.Leaves, 0.35f, 0.08f);
            N("tree_conifer_a", ToneGroup.Conifer, 0.2f, 0.12f);
            N("tree_conifer_b", ToneGroup.Conifer, 0.2f, 0.12f);
            N("tree_conifer_c", ToneGroup.Conifer, 0.25f, 0.08f);
            N("tree_palm_a", ToneGroup.Tropic, 0.4f, 0.1f);
            N("tree_palm_b", ToneGroup.Tropic, 0.4f, 0.1f);
            N("tree_jungle_a", ToneGroup.Tropic, 0.15f, 0.15f);
            N("tree_jungle_b", ToneGroup.Tropic, 0.45f, 0.08f);
            N("tree_acacia", ToneGroup.Leaves, 0.2f, 0.1f);
            N("tree_baobab", ToneGroup.Leaves, 0.1f, 0.2f);
            N("tree_willow", ToneGroup.Leaves, 0.4f, 0.12f);
            N("tree_mangrove", ToneGroup.Tropic, 0.2f, 0.05f);
            N("tree_orchard", ToneGroup.Leaves, 0.25f, 0.1f);
            N("cactus_column", ToneGroup.Succulent, 0f, 0.1f);
            N("cactus_branch", ToneGroup.Succulent, 0f, 0.1f);
            N("bush_round", ToneGroup.Leaves, 0.5f, 0.06f);
            N("bush_low", ToneGroup.Leaves, 0.5f, 0.05f);
            N("bush_dry", ToneGroup.DeadWood, 0.4f, 0.05f);
            N("bush_tropic", ToneGroup.Tropic, 0.55f, 0.05f);
            N("mushrooms", ToneGroup.None, 0f, 0.03f);
            N("vine_hang", ToneGroup.Leaves, 0.7f, 0f);
            N("ivy_patch", ToneGroup.Leaves, 0.1f, 0f);

            // ---------- Деревина ----------
            N("tree_dead", ToneGroup.DeadWood, 0.1f, 0.12f);
            N("tree_burnt", ToneGroup.DeadWood, 0.05f, 0.15f);
            N("stump_fresh", ToneGroup.None, 0f, 0.1f);
            N("stump_old", ToneGroup.DeadWood, 0f, 0.15f);
            N("log_fallen", ToneGroup.DeadWood, 0f, 0.2f);
            N("woodpile", ToneGroup.None, 0f, 0.08f);
            N("driftwood", ToneGroup.DeadWood, 0f, 0.15f);

            // ---------- Трава й покрив ----------
            N("grass_tuft", ToneGroup.Grass, 1f, 0f);
            N("grass_tall", ToneGroup.Grass, 1f, 0f);
            N("grass_dune", ToneGroup.Grass, 0.9f, 0f);
            N("fern", ToneGroup.Leaves, 0.6f, 0f);
            N("flowers_a", ToneGroup.Grass, 0.9f, 0f);
            N("flowers_b", ToneGroup.Grass, 0.5f, 0f);
            N("reeds", ToneGroup.Grass, 1f, 0f);
            N("lily_pads", ToneGroup.Leaves, 0.15f, 0f);
            N("crop_wheat", ToneGroup.Grass, 0.9f, 0f);
            N("crop_rice", ToneGroup.Grass, 0.8f, 0f);
            N("crop_garden", ToneGroup.Leaves, 0.2f, 0.03f);

            // ---------- Підводне ----------
            N("seaweed", ToneGroup.Leaves, 0.9f, 0f);
            N("coral_a", ToneGroup.Coral, 0f, 0.05f);
            N("coral_b", ToneGroup.Coral, 0f, 0.05f);

            // ---------- Каміння ----------
            N("rock_boulder", ToneGroup.Rock, 0f, 0.3f);
            N("rock_slab", ToneGroup.Rock, 0f, 0.2f);
            N("rock_pebbles", ToneGroup.Rock, 0f, 0.05f);
            N("rock_stalagmite", ToneGroup.Rock, 0f, 0.2f);
            N("rock_stalactite", ToneGroup.Rock, 0f, 0f);
            N("rock_cairn", ToneGroup.Rock, 0f, 0.15f);
            N("termite_mound", ToneGroup.Earth, 0f, 0.25f);
            N("ice_floe", ToneGroup.Ice, 0f, 0f);

            // ---------- Будівлі (заглушки: ширина × глибина × висота) ----------
            B("bld_eu_house_s", PlaceholderShape.House, 6f, 5f, 5.5f, Wall);
            B("bld_eu_house_l", PlaceholderShape.House, 8f, 6f, 8f, Wall);
            B("bld_eu_barn", PlaceholderShape.House, 7f, 5f, 6.5f, Wood);
            B("bld_eu_ruin_a", PlaceholderShape.Ruin, 6f, 5f, 3f, Ruin, 0.5f);
            B("bld_eu_ruin_b", PlaceholderShape.Ruin, 4f, 4f, 2f, Ruin, 0.6f);
            B("bld_north_house_s", PlaceholderShape.House, 5f, 4f, 5f, Wood);
            B("bld_north_house_l", PlaceholderShape.House, 9f, 5f, 4.5f, Wood);
            B("bld_north_barn", PlaceholderShape.House, 3f, 3f, 4.5f, Wood);
            B("bld_north_ruin_a", PlaceholderShape.Ruin, 5f, 4f, 1.2f, Wood, 0.4f);
            B("bld_arctic_house_s", PlaceholderShape.Dome, 3f, 3f, 1.8f, Snow, 0.2f);
            B("bld_arctic_house_l", PlaceholderShape.Cone, 4f, 4f, 4.5f, Hide, 0.1f);
            B("bld_arctic_ruin_a", PlaceholderShape.Cone, 4f, 4f, 4f, Wood, 0.1f);
            B("bld_desert_house_s", PlaceholderShape.FlatHouse, 5f, 5f, 3.5f, Clay);
            B("bld_desert_house_l", PlaceholderShape.FlatHouse, 8f, 6f, 6f, Clay);
            B("bld_desert_ruin_a", PlaceholderShape.Ruin, 5f, 5f, 2f, Clay, 0.8f);
            B("bld_tropic_house_s", PlaceholderShape.House, 5f, 4f, 6f, Wood);
            B("bld_tropic_house_l", PlaceholderShape.House, 10f, 5f, 7f, Wood);
            B("bld_tropic_barn", PlaceholderShape.House, 3f, 3f, 4.5f, Wood);
            B("bld_tropic_ruin_a", PlaceholderShape.Ruin, 5f, 4f, 2.5f, Wood, 0.3f);
            B("bld_alpine_house_s", PlaceholderShape.House, 6f, 5f, 7f, WallDark);
            B("bld_alpine_house_l", PlaceholderShape.House, 9f, 7f, 10f, WallDark);
            B("bld_alpine_barn", PlaceholderShape.House, 5f, 4f, 5f, Wood);
            B("bld_alpine_ruin_a", PlaceholderShape.Ruin, 6f, 5f, 3f, Ruin, 0.4f);
            B("bld_coast_house", PlaceholderShape.House, 4f, 4f, 4.5f, Wood);

            // ---------- Пам'ятки ----------
            B("lm_chapel", PlaceholderShape.House, 6f, 10f, 10f, Landmark);
            B("lm_windmill", PlaceholderShape.Tower, 4f, 4f, 10f, Wood);
            B("lm_watchtower", PlaceholderShape.Tower, 3f, 3f, 10f, Wood);
            B("lm_desert_tower", PlaceholderShape.Tower, 3f, 3f, 12f, Clay);
            B("lm_tropic_temple", PlaceholderShape.Tower, 6f, 6f, 10f, Landmark);
            B("lm_belfry", PlaceholderShape.Tower, 4f, 4f, 9f, Wood);
            B("lm_lighthouse", PlaceholderShape.Tower, 4f, 4f, 14f, Snow);
            B("lm_stone_circle", PlaceholderShape.Box, 7f, 7f, 2f, Ruin, 0.3f);
            B("lm_totem", PlaceholderShape.Cylinder, 0.8f, 0.8f, 3.5f, Wood, 0.3f);
            B("lm_watermill", PlaceholderShape.House, 6f, 5f, 6f, Wall);
            B("lm_market", PlaceholderShape.Box, 8f, 8f, 3f, Landmark, 0.05f);

            // ---------- Великі руїни ----------
            B("gr_arch", PlaceholderShape.Box, 10f, 3f, 10f, Ruin, 0.6f);
            B("gr_temple_a", PlaceholderShape.Ruin, 18f, 10f, 6f, Ruin, 0.6f);   // з целою (внутрішні стіни)
            B("gr_temple_b", PlaceholderShape.Ruin, 24f, 14f, 7f, Ruin, 0.6f);   // відкритий, більший
            B("gr_statue", PlaceholderShape.Box, 3f, 8f, 3f, Ruin, 0.8f);
            B("gr_colonnade", PlaceholderShape.Box, 4f, 1.5f, 6f, Ruin, 0.4f);
            B("gr_rubble_a", PlaceholderShape.Box, 3f, 3f, 1f, Ruin, 0.3f);
            B("gr_rubble_b", PlaceholderShape.Box, 4f, 2f, 0.8f, Ruin, 0.3f);

            // ---------- Дрібні об'єкти ----------
            B("prop_well", PlaceholderShape.Cylinder, 1.8f, 1.8f, 2f, Ruin, 0.1f);
            B("prop_barrel", PlaceholderShape.Cylinder, 0.7f, 0.7f, 1f, Wood, 0.03f);
            B("prop_crates", PlaceholderShape.Box, 1.2f, 1.2f, 1.2f, Wood, 0.03f);
            B("prop_cart", PlaceholderShape.Box, 1.5f, 3f, 1.2f, Wood, 0.05f);
            B("prop_haystack", PlaceholderShape.Cone, 2f, 2f, 2.2f, new Color(0.85f, 0.74f, 0.42f), 0.1f);
            B("prop_campfire", PlaceholderShape.Cylinder, 1.2f, 1.2f, 0.35f, Ruin, 0.05f);
            B("prop_tent", PlaceholderShape.House, 2f, 2.2f, 1.6f, new Color(0.80f, 0.70f, 0.55f), 0.03f);
            B("prop_lamp", PlaceholderShape.Cylinder, 0.3f, 0.3f, 3f, Wood, 0.1f);
            B("prop_bench", PlaceholderShape.Box, 1.5f, 0.5f, 0.5f, Wood, 0.03f);
            B("prop_pen", PlaceholderShape.Box, 3f, 0.15f, 1.1f, Wood, 0.1f);
            B("bld_eu_fence_a", PlaceholderShape.Box, 2f, 0.15f, 1f, Wood, 0.1f);
            B("bld_eu_fence_b", PlaceholderShape.Box, 2f, 0.5f, 0.8f, Ruin, 0.1f);
            B("bld_north_fence", PlaceholderShape.Box, 2f, 0.15f, 1.2f, Wood, 0.1f);
            B("bld_desert_fence", PlaceholderShape.Box, 2f, 0.5f, 1.2f, Clay, 0.15f);
            B("bld_tropic_fence", PlaceholderShape.Box, 2f, 0.15f, 1.6f, Wood, 0.1f);
            B("bld_arctic_barn", PlaceholderShape.Box, 3f, 1f, 2.2f, Wood, 0.1f);
            B("bld_desert_barn", PlaceholderShape.Dome, 2.5f, 2.5f, 2.5f, Clay, 0.1f);
            B("prop_beehives", PlaceholderShape.Box, 2f, 1f, 1f, Wood, 0.03f);
            B("prop_scarecrow", PlaceholderShape.Cylinder, 0.6f, 0.6f, 2f, Wood, 0.2f);
            B("prop_laundry", PlaceholderShape.Box, 4f, 0.2f, 2f, new Color(0.9f, 0.9f, 0.86f), 0.1f);
            B("prop_signpost", PlaceholderShape.Cylinder, 0.3f, 0.3f, 2.5f, Wood, 0.2f);
            B("prop_shrine", PlaceholderShape.Tower, 1f, 1f, 2f, Landmark, 0.1f);
            B("prop_graves", PlaceholderShape.Box, 4f, 3f, 1f, Ruin, 0.2f);
            B("net_rack", PlaceholderShape.Box, 3f, 0.3f, 2f, Wood, 0.1f);
            B("boat_small", PlaceholderShape.Box, 1.3f, 3.5f, 0.7f, Wood, 0.05f);
            B("boat_sail", PlaceholderShape.Box, 1.7f, 5.4f, 4.5f, Wood, 0.05f);
            B("wreck_ship", PlaceholderShape.Box, 4.4f, 9.2f, 2.6f, Wood, 0.3f);
            B("whale_skeleton", PlaceholderShape.Box, 1.9f, 5f, 1.4f, new Color(0.9f, 0.88f, 0.82f), 0.2f);
            B("shells", PlaceholderShape.Box, 0.9f, 0.9f, 0.05f, new Color(0.95f, 0.9f, 0.85f), 0f);
            B("cave_crystals", PlaceholderShape.Cone, 1.1f, 1.1f, 1.4f, new Color(0.55f, 0.75f, 1f), 0.1f);
            B("prop_paper_lanterns", PlaceholderShape.Box, 6.5f, 0.3f, 0.5f, new Color(0.95f, 0.45f, 0.3f), 0f);
            B("prop_prayer_flags", PlaceholderShape.Box, 6.9f, 0.2f, 0.5f, new Color(0.9f, 0.3f, 0.3f), 0f);
            B("bridge_rope", PlaceholderShape.Box, 1f, 1f, 0.2f, Wood, 0f);
            B("bridge_rope_post", PlaceholderShape.Box, 1.2f, 1.6f, 2.9f, Wood, 0f);
            B("bridge_rope_broken", PlaceholderShape.Box, 1.2f, 1.6f, 2.9f, Wood, 0f);
            B("island_lift_bottom", PlaceholderShape.Box, 2.8f, 4.9f, 1.2f, Wood, 0f);
            B("island_lift_cabin", PlaceholderShape.Box, 2f, 2f, 2.7f, Wood, 0f);

            // ---------- Збірні споруди (модулі: pivot — стик, довжина по X простору імпорту) ----------
            B("pier_start", PlaceholderShape.Box, 1.7f, 1.9f, 0.25f, Wood, 0f);
            B("pier_section", PlaceholderShape.Box, 1.7f, 3f, 0.3f, Wood, 0f);
            B("pier_end", PlaceholderShape.Box, 1.7f, 3f, 0.5f, Wood, 0f);
            B("bridge_wood_span", PlaceholderShape.Box, 3.2f, 3f, 0.4f, Wood, 0f);
            B("bridge_wood_end", PlaceholderShape.Box, 3.2f, 2.05f, 0.4f, Wood, 0f);
            B("bridge_stone_arch", PlaceholderShape.Box, 3.9f, 4f, 1f, Ruin, 0f);
            B("bridge_stone_broken", PlaceholderShape.Box, 3.9f, 4f, 0.8f, Ruin, 0f);
            B("bridge_stone_end", PlaceholderShape.Box, 3.9f, 3.17f, 1f, Ruin, 0f);
            B("island_lift_top", PlaceholderShape.Box, 4.7f, 7.3f, 3.6f, Wood, 0f);
            B("mine_entrance_cave", PlaceholderShape.Box, 2.7f, 4.5f, 2.2f, Wood, 0.1f);
            B("mine_entrance_rock", PlaceholderShape.Box, 2.1f, 7.9f, 2.1f, Wood, 0.1f);

            // ---------- Матеріали ----------
            foreach (var id in new[] { "gr_arch", "gr_temple_a", "gr_temple_b", "gr_statue", "gr_colonnade", "gr_rubble_a", "gr_rubble_b" })
                Mat(id, MaterialGroup.Marble, ToneGroup.Marble);
            Mat("bld_arctic_house_s", MaterialGroup.Ice, ToneGroup.Ice);   // іглу
            Mat("ice_floe", MaterialGroup.Ice, ToneGroup.Ice);

            // ---------- Світло у вікнах (емісія, етап 3 керуватиме ніччю) ----------
            foreach (var id in new List<string>(s_Table.Keys))
            {
                if (id.Contains("_house")) Lit(id, 0.75f);
                else if (id.StartsWith("lm_chapel") || id.StartsWith("lm_belfry") || id.StartsWith("lm_tropic_temple") ||
                         id.StartsWith("lm_watermill") || id.StartsWith("lm_lighthouse") || id.StartsWith("lm_watchtower") ||
                         id.StartsWith("lm_desert_tower")) Lit(id, 1f);
                else if (id.StartsWith("mine_entrance") || id.StartsWith("island_lift")) Lit(id, 1f);
            }

            // ---------- Мох: руїни заростають знизу й з тіньового боку (сила — за Population, вологістю, природою) ----------
            foreach (var id in new List<string>(s_Table.Keys))
            {
                if (id.Contains("_ruin") || id == "bridge_stone_broken") SetMoss(id, 1f);
                else if (id == "lm_stone_circle" || id == "lm_totem") SetMoss(id, 0.8f);
                else if (id.Contains("_house") || id.Contains("_barn") || id.StartsWith("lm_") || id.StartsWith("bridge_stone")) SetMoss(id, 0.5f);
                // Дрібні об'єкти біля покинутих хат (вози, колодязі, ящики, огорожі, надгробки) — теж заростають.
                else if (id == "prop_graves") SetMoss(id, 1f);
                else if ((id.StartsWith("prop_") && id != "prop_lamp" && id != "prop_paper_lanterns") || id.Contains("fence") ||
                         id == "net_rack" || id == "boat_small" || id.StartsWith("pier_") || id.StartsWith("bridge_wood") || id.StartsWith("bridge_rope"))
                    SetMoss(id, 0.8f);
            }

            // ---------- Ліхтарі, кристали (емісія маски B; кристали світять завжди) ----------
            Lit("prop_lamp", 1f);
            Lit("prop_paper_lanterns", 1f);
            Lit("cave_crystals", 1f);
            CrystalTint("cave_crystals");
            // Тканина колишеться вітром (вершинний шейдер, канал G).
            Wind("prop_laundry", 0.6f);
            Wind("prop_prayer_flags", 0.7f);
            Wind("prop_paper_lanterns", 0.3f);
            Wind("boat_sail", 0.15f);
            // Човни на воді — гойдаються й піднімаються з водою (погода).
            Floats("boat_small");
            Floats("boat_sail");
            Floats("ice_floe");                       // тороси гойдаються на хвилях і піднімаються з водою від дощу

            // ---------- Обертання ----------
            Spin("lm_windmill", Vector3.right, 40f);
            YawOffset("lm_windmill", -90f);   // модель вітряка — на 90° проти годинникової стрілки
            Spin("lm_watermill", Vector3.right, 30f);
            Spin("lm_lighthouse", Vector3.up, 60f);
            Beacon("lm_lighthouse");
        }
    }
}

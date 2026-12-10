using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cora.Props
{
    /// <summary>Звідки модель: визначає матеріал і спосіб показу.</summary>
    public enum PropKind
    {
        /// <summary>Рослинність, деревина, покрив, підводне (атлас «Природа», інстансинг).</summary>
        Nature = 0,
        /// <summary>Каміння (шар Rock палітри, інстансинг).</summary>
        Rock = 1,
        /// <summary>Будівлі (trim sheet, окремі GameObject з LOD Group).</summary>
        Building = 2,
        /// <summary>Дрібні об'єкти (атлас «Дрібні», окремі GameObject).</summary>
        Prop = 3,
    }

    /// <summary>Один меш моделі: рівень LOD, чи крутиться, і його положення відносно pivot моделі.</summary>
    [Serializable]
    public struct PropPart
    {
        public Mesh mesh;
        public int lod;
        public bool spin;
        /// <summary>Матриця меша відносно кореня моделі (у просторі імпорту, до повороту переду).</summary>
        public Matrix4x4 local;
        /// <summary>Чи є в меші кольори вершин (poly paint).</summary>
        public bool hasVertexColors;
    }

    /// <summary>Модель у каталозі. Заповнюється автоматично з Assets/Models (меню Cora → Rebuild Prop Catalog).</summary>
    [Serializable]
    public class PropEntry
    {
        public string id;
        public PropKind kind;
        public List<PropPart> parts = new List<PropPart>();
        [Tooltip("Скільки рівнів LOD є (1–3).")]
        public int lodCount = 1;
        [Tooltip("Габарити LOD0 у просторі імпорту (м).")]
        public Bounds bounds;
        [Tooltip("Радіус основи (вершини на висоті ±0.3 м від pivot), м — для заглиблення на схилах.")]
        public float baseRadius = 0.3f;
        [Tooltip("Шлях до FBX (для довідки).")]
        public string sourcePath;

        /// <summary>Висота над pivot, м.</summary>
        public float Height => Mathf.Max(0.05f, bounds.max.y);
        /// <summary>Горизонтальний радіус габаритів, м.</summary>
        public float HorizontalRadius => Mathf.Max(bounds.extents.x + Mathf.Abs(bounds.center.x), bounds.extents.z + Mathf.Abs(bounds.center.z));
        public bool HasSpin
        {
            get
            {
                foreach (var p in parts) if (p.spin) return true;
                return false;
            }
        }
    }

    /// <summary>
    /// Каталог моделей: ID → меші LOD, габарити, тип. Створюється й оновлюється автоматично
    /// (Cora → Rebuild Prop Catalog або після імпорту FBX у Assets/Models).
    /// Правила розстановки живуть окремо — у <see cref="ScatterRules"/>.
    /// </summary>
    [CreateAssetMenu(menuName = "Cora/Prop Catalog", fileName = "PropCatalog")]
    public class PropCatalog : ScriptableObject
    {
        [Tooltip("Поворот моделей навколо Y після імпорту, щоб перед (−X у Blender) дивився на +Z Unity. " +
                 "Якщо будинки стоять боком/задом до дороги — спробуй 90 або 180.")]
        public float forwardYaw = -90f;

        [Header("Матеріали (шейдер Cora/Prop)")]
        [Tooltip("Атлас «Природа» + маска.")]
        public Material natureMaterial;
        [Tooltip("Каміння: шар Rock палітри (додай цей матеріал у targets SurfacePaletteApplier).")]
        public Material rockMaterial;
        [Tooltip("Будівлі (поки без атласа — сірий).")]
        public Material buildingMaterial;
        [Tooltip("Дрібні об'єкти.")]
        public Material propMaterial;
        [Tooltip("Заглушки для моделей, яких ще немає.")]
        public Material placeholderMaterial;
        [Tooltip("Мармур великих руїн (gr_*): Cora/Prop, власна текстура в Atlas або білий — тоді прожилки процедурні. Порожньо — матеріал будівель.")]
        public Material marbleMaterial;
        [Tooltip("Лід (іглу, крижини): Cora/Prop. Порожньо — матеріал за типом моделі.")]
        public Material iceMaterial;
        [Tooltip("Вода заглушок (ставок оази, рисові тераси): Cora/Water. Порожньо — матеріал WaterReactor зі сцени.")]
        public Material waterMaterial;

        [Header("Моделі (заповнюється автоматично)")]
        public List<PropEntry> entries = new List<PropEntry>();

        private Dictionary<string, int> _lookup;
        private int _lookupSize = -1;   // скільки записів було при побудові (дублікати й порожні ID не роблять перебудову щоразу)

        /// <summary>Індекс моделі за ID або -1.</summary>
        public int IndexOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            if (_lookup == null || _lookupSize != entries.Count) BuildLookup();
            return _lookup.TryGetValue(id, out int i) ? i : -1;
        }

        /// <summary>Модель за ID або null.</summary>
        public PropEntry Get(string id)
        {
            int i = IndexOf(id);
            return i >= 0 ? entries[i] : null;
        }

        public Material MaterialFor(PropKind kind)
        {
            switch (kind)
            {
                case PropKind.Rock: return rockMaterial != null ? rockMaterial : natureMaterial;
                case PropKind.Building: return buildingMaterial != null ? buildingMaterial : placeholderMaterial;
                case PropKind.Prop: return propMaterial != null ? propMaterial : buildingMaterial != null ? buildingMaterial : placeholderMaterial;
                default: return natureMaterial;
            }
        }

        /// <summary>Матеріал конкретної моделі: окремий для мармуру / льоду (якщо призначено), інакше — за типом.</summary>
        public Material MaterialFor(PropEntry entry)
        {
            if (entry == null) return placeholderMaterial;
            switch (PropDefaults.Get(entry.id).material)
            {
                case MaterialGroup.Marble: if (marbleMaterial != null) return marbleMaterial; break;
                case MaterialGroup.Ice: if (iceMaterial != null) return iceMaterial; break;
            }
            return MaterialFor(entry.kind);
        }

        /// <summary>Скинути кеш пошуку (після зміни списку).</summary>
        public void Invalidate() => _lookup = null;

        private void OnEnable() => _lookup = null;
        private void OnValidate() => _lookup = null;

        private void BuildLookup()
        {
            var lookup = new Dictionary<string, int>(entries.Count, StringComparer.Ordinal);
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e != null && !string.IsNullOrEmpty(e.id) && !lookup.ContainsKey(e.id)) lookup.Add(e.id, i);
            }
            _lookupSize = entries.Count;
            _lookup = lookup;   // одним присвоєнням: план у фоновому потоці бачить або стару, або готову таблицю
        }
    }
}

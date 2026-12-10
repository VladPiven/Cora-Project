using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Cora.Props.EditorTools
{
    /// <summary>
    /// Заповнює <see cref="PropCatalog"/> з FBX у Assets/Models: ID = назва файлу, меші — за суфіксами
    /// _LOD0/_LOD1/_LOD2 і _spin_LOD*. Тип — за папкою (Nature, Rocks, Buildings, Props).
    /// Запускається сам після імпорту моделей, або вручну: Cora → Rebuild Prop Catalog.
    /// </summary>
    public static class PropCatalogBuilder
    {
        public const string ModelsRoot = "Assets/Models";
        public const string DefaultCatalogPath = "Assets/Data/PropCatalog.asset";

        private static readonly Regex PartName = new Regex(@"^(?<id>.+?)(?<spin>_spin)?_LOD\s*(?<lod>\d)$", RegexOptions.IgnoreCase);
        private static bool s_Scheduled;

        [MenuItem("Cora/Rebuild Prop Catalog")]
        public static void RebuildMenu()
        {
            var cat = Rebuild();
            if (cat != null)
            {
                Selection.activeObject = cat;
                Debug.Log($"[Cora] Каталог: {cat.entries.Count} моделей ({AssetDatabase.GetAssetPath(cat)}).");
            }
        }

        [MenuItem("Cora/Create Scatter Rules (defaults)")]
        public static void CreateRules()
        {
            const string path = "Assets/Data/ScatterRules.asset";
            EnsureFolder("Assets/Data");
            var rules = AssetDatabase.LoadAssetAtPath<ScatterRules>(path);
            if (rules == null)
            {
                rules = ScriptableObject.CreateInstance<ScatterRules>();
                AssetDatabase.CreateAsset(rules, path);
            }
            rules.ResetToDefaults();
            EditorUtility.SetDirty(rules);
            AssetDatabase.SaveAssets();
            Selection.activeObject = rules;
            Debug.Log($"[Cora] Правила розсіювання: {rules.rules.Count} ({path}).");
        }

        internal static void ScheduleRebuild()
        {
            if (s_Scheduled) return;
            s_Scheduled = true;
            EditorApplication.delayCall += () =>
            {
                s_Scheduled = false;
                Rebuild();
            };
        }

        public static PropCatalog Rebuild()
        {
            PropCatalog cat = FindOrCreateCatalog();
            if (cat == null) return null;

            var old = new Dictionary<string, PropEntry>();
            foreach (var e in cat.entries) if (e != null && !string.IsNullOrEmpty(e.id)) old[e.id] = e;

            var entries = new List<PropEntry>();
            string[] guids = AssetDatabase.FindAssets("t:Model", new[] { ModelsRoot });
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var entry = BuildEntry(path);
                if (entry == null) continue;
                entries.Add(entry);
                old.Remove(entry.id);
            }
            entries.Sort((a, b) => string.CompareOrdinal(a.id, b.id));

            Undo.RecordObject(cat, "Rebuild Prop Catalog");
            cat.entries = entries;
            EnsurePropMaterial(cat);
            cat.Invalidate();
            EditorUtility.SetDirty(cat);
            AssetDatabase.SaveAssets();

            foreach (var d in Object.FindObjectsByType<PropsDirector>()) d.Rebuild();
            return cat;
        }

        [MenuItem("Cora/Create Props Material (atlas_props)")]
        public static void CreatePropsMaterialMenu()
        {
            var cat = FindOrCreateCatalog();
            if (cat == null) return;
            cat.propMaterial = null;
            EnsurePropMaterial(cat);
            EditorUtility.SetDirty(cat);
            AssetDatabase.SaveAssets();
            if (cat.propMaterial != null) Selection.activeObject = cat.propMaterial;
        }

        /// <summary>
        /// Матеріал дрібних об'єктів (Props): якщо в каталозі його ще немає, а в проєкті є текстури atlas_props і
        /// atlas_props_mask — копія матеріалу будівель (той самий шейдер Cora/Prop) з атласом дрібних об'єктів.
        /// </summary>
        private static void EnsurePropMaterial(PropCatalog cat)
        {
            if (cat.propMaterial != null || cat.buildingMaterial == null) return;
            Texture2D atlas = FindTexture("atlas_props"), mask = FindTexture("atlas_props_mask");
            if (atlas == null) return;
            string dir = Path.GetDirectoryName(AssetDatabase.GetAssetPath(cat.buildingMaterial)).Replace('\\', '/');
            string path = dir + "/PropsMaterial.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(cat.buildingMaterial) { name = "PropsMaterial" };
                AssetDatabase.CreateAsset(mat, path);
            }
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", atlas);
            if (mask != null && mat.HasProperty("_MaskTex")) mat.SetTexture("_MaskTex", mask);
            EditorUtility.SetDirty(mat);
            cat.propMaterial = mat;
            Debug.Log($"[Cora] Матеріал дрібних об'єктів: {path} (atlas_props{(mask != null ? " + маска" : ", без маски")}).");
        }

        private static Texture2D FindTexture(string name)
        {
            foreach (string guid in AssetDatabase.FindAssets(name + " t:Texture2D"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(p).ToLowerInvariant() == name) return AssetDatabase.LoadAssetAtPath<Texture2D>(p);
            }
            return null;
        }

        private static PropEntry BuildEntry(string path)
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (root == null) return null;
            string id = Path.GetFileNameWithoutExtension(path).Trim().ToLowerInvariant();
            var entry = new PropEntry { id = id, kind = KindFromPath(path), sourcePath = path };

            // Матриця меша так, як модель виглядає після Instantiate (з поворотом кореня, якщо імпорт його додав).
            Matrix4x4 toRoot = Matrix4x4.Translate(-root.transform.position);
            int maxLod = 0;
            bool hasBounds = false;
            var bounds = new Bounds();
            float baseR = 0f;

            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = mf.sharedMesh;
                if (mesh == null) continue;
                // Назву беремо з меша (якщо в FBX один об'єкт, Unity згортає його в корінь із назвою файлу).
                Match m = PartName.Match(mesh.name.Trim());
                if (!m.Success) m = PartName.Match(mf.gameObject.name.Trim());
                int lod = m.Success ? int.Parse(m.Groups["lod"].Value) : 0;
                bool spin = m.Success && m.Groups["spin"].Success;

                Matrix4x4 local = toRoot * mf.transform.localToWorldMatrix;
                entry.parts.Add(new PropPart
                {
                    mesh = mesh,
                    lod = lod,
                    spin = spin,
                    local = local,
                    hasVertexColors = mesh.HasVertexAttribute(VertexAttribute.Color),
                });
                maxLod = Mathf.Max(maxLod, lod);

                if (lod == 0)
                {
                    Bounds mb = TransformBounds(mesh.bounds, local);
                    if (hasBounds) bounds.Encapsulate(mb); else { bounds = mb; hasBounds = true; }
                    if (!spin) baseR = Mathf.Max(baseR, BaseRadius(mesh, local));
                }
            }
            if (entry.parts.Count == 0) return null;

            // Рівні LOD мають іти підряд від 0: якщо, напр., є лише LOD0 і LOD2 — LOD2 стає першим "далеким".
            var present = new SortedSet<int>();
            foreach (var p in entry.parts) present.Add(p.lod);
            var remap = new Dictionary<int, int>();
            int next = 0;
            foreach (int l in present) remap[l] = next++;
            for (int i = 0; i < entry.parts.Count; i++)
            {
                var p = entry.parts[i];
                p.lod = remap[p.lod];
                entry.parts[i] = p;
            }
            entry.lodCount = next;
            entry.bounds = bounds;
            entry.baseRadius = baseR > 0f ? baseR : Mathf.Min(bounds.extents.x, bounds.extents.z) * 0.3f;
            return entry;
        }

        private static PropKind KindFromPath(string path)
        {
            string p = path.Replace('\\', '/').ToLowerInvariant();
            if (p.Contains("/rocks/")) return PropKind.Rock;
            if (p.Contains("/buildings/")) return PropKind.Building;
            if (p.Contains("/props/")) return PropKind.Prop;
            return PropKind.Nature;
        }

        private static float BaseRadius(Mesh mesh, Matrix4x4 local)
        {
            if (!mesh.isReadable) return 0f;
            var verts = mesh.vertices;
            float r = 0f;
            foreach (var v in verts)
            {
                Vector3 p = local.MultiplyPoint3x4(v);
                if (p.y < -0.3f || p.y > 0.3f) continue;
                r = Mathf.Max(r, new Vector2(p.x, p.z).magnitude);
            }
            return r;
        }

        private static Bounds TransformBounds(Bounds b, Matrix4x4 m)
        {
            Vector3 c = m.MultiplyPoint3x4(b.center);
            Vector3 e = b.extents;
            Vector3 ax = m.MultiplyVector(new Vector3(e.x, 0, 0));
            Vector3 ay = m.MultiplyVector(new Vector3(0, e.y, 0));
            Vector3 az = m.MultiplyVector(new Vector3(0, 0, e.z));
            Vector3 ext = new Vector3(
                Mathf.Abs(ax.x) + Mathf.Abs(ay.x) + Mathf.Abs(az.x),
                Mathf.Abs(ax.y) + Mathf.Abs(ay.y) + Mathf.Abs(az.y),
                Mathf.Abs(ax.z) + Mathf.Abs(ay.z) + Mathf.Abs(az.z));
            return new Bounds(c, ext * 2f);
        }

        private static PropCatalog FindOrCreateCatalog()
        {
            string[] found = AssetDatabase.FindAssets("t:PropCatalog");
            if (found.Length > 0) return AssetDatabase.LoadAssetAtPath<PropCatalog>(AssetDatabase.GUIDToAssetPath(found[0]));
            EnsureFolder("Assets/Data");
            var cat = ScriptableObject.CreateInstance<PropCatalog>();
            AssetDatabase.CreateAsset(cat, DefaultCatalogPath);
            return cat;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }

    /// <summary>Налаштування імпорту FBX у Assets/Models + автоматичне оновлення каталогу.</summary>
    public class CoraModelPostprocessor : AssetPostprocessor
    {
        private bool IsCoraModel => assetPath.Replace('\\', '/').StartsWith(PropCatalogBuilder.ModelsRoot + "/");

        private void OnPreprocessModel()
        {
            if (!IsCoraModel) return;
            var mi = (ModelImporter)assetImporter;
            mi.materialImportMode = ModelImporterMaterialImportMode.None;
            mi.importAnimation = false;
            mi.animationType = ModelImporterAnimationType.None;
            mi.importCameras = false;
            mi.importLights = false;
            mi.importVisibility = false;
            mi.importBlendShapes = false;
            mi.isReadable = true;           // каталог читає вершини для радіуса основи
            mi.globalScale = 1f;
            mi.useFileScale = true;
            mi.addCollider = false;
            mi.importNormals = ModelImporterNormals.Import;
            mi.meshCompression = ModelImporterMeshCompression.Off;
        }

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (Touches(imported) || Touches(deleted) || Touches(moved) || Touches(movedFrom))
                PropCatalogBuilder.ScheduleRebuild();
        }

        private static bool Touches(string[] paths)
        {
            foreach (var p in paths)
            {
                string q = p.Replace('\\', '/');
                if (q.StartsWith(PropCatalogBuilder.ModelsRoot + "/") && q.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}

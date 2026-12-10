using System.Collections.Generic;
using UnityEngine;

namespace Cora.Surface
{
    /// <summary>
    /// Переносить <see cref="SurfacePalette"/> у матеріали з шейдером Cora/Terrain (працює і в редакторі).
    /// Додай на об'єкт діорами (той, де MeshRenderer із матеріалом Cora/Terrain) і признач палітру.
    /// Без палітри матеріал лишається з власними значеннями.
    /// </summary>
    [ExecuteAlways]
    public class SurfacePaletteApplier : MonoBehaviour
    {
        [SerializeField] private SurfacePalette palette;
        [Tooltip("Матеріали Cora/Terrain. Порожньо — береться матеріал з Renderer на цьому об'єкті.")]
        [SerializeField] private List<Material> targets = new List<Material>();

        public SurfacePalette Palette
        {
            get => palette;
            set { palette = value; Apply(); }
        }

        private void OnEnable()
        {
            SurfacePalette.Changed += OnPaletteChanged;
            Apply();
        }

        private void OnDisable() => SurfacePalette.Changed -= OnPaletteChanged;
        private void OnValidate() => Apply();

        private void OnPaletteChanged(SurfacePalette p)
        {
            if (p == palette) Apply();
        }

        [ContextMenu("Apply now")]
        public void Apply()
        {
            if (palette == null) return;
            if (targets.Count == 0)
            {
                var r = GetComponent<Renderer>();
                if (r != null && r.sharedMaterial != null) ApplyTo(r.sharedMaterial, palette);
                return;
            }
            foreach (var m in targets)
                if (m != null) ApplyTo(m, palette);
        }

        public static void ApplyTo(Material m, SurfacePalette p)
        {
            SetLayer(m, "Ground", p.ground);
            SetLayer(m, "Rock", p.rock);
            SetLayer(m, "Soil", p.soil);
            SetLayer(m, "Sand", p.sand);
            SetLayer(m, "Snow", p.snow);
            SetLayer(m, "Ice", p.ice);
            SetLayer(m, "Lava", p.lava);
            m.SetFloat("_TileArenaScale", p.tilingFollowsArena);

            m.SetColor("_GrassTemperate", p.grassTemperate);
            m.SetColor("_GrassCold", p.grassCold);
            m.SetColor("_GrassTropic", p.grassTropic);
            m.SetColor("_GrassDry", p.grassDry);
            m.SetColor("_RockColor", p.rockColor);
            m.SetColor("_RockWarm", p.rockWarm);
            m.SetColor("_RockVolcanic", p.rockVolcanic);
            m.SetColor("_SoilLight", p.soilLight);
            m.SetColor("_SoilDark", p.soilDark);
            m.SetFloat("_StrataScale", p.strataPerMeter);
            m.SetColor("_SnowColor", p.snowColor);
            m.SetColor("_IceColor", p.iceColor);
            m.SetColor("_IceDeep", p.iceDeep);
            m.SetColor("_SandColor", p.sandColor);
            m.SetColor("_SandShade", p.sandShade);
            m.SetColor("_LavaCrust", p.lavaCrust);
            m.SetColor("_LavaGlow", p.lavaGlow);
            m.SetColor("_UnderwaterTint", p.underwaterTint);
            m.SetColor("_PuddleTint", p.puddleTint);
            m.SetColor("_ShadowTint", p.shadowTint);
            m.SetFloat("_AOStrength", p.aoStrength);
        }

        private static void SetLayer(Material m, string name, SurfaceLayer l)
        {
            if (l == null) return;
            m.SetTexture($"_{name}Tex", l.diffuse != null ? l.diffuse : Texture2D.whiteTexture);
            m.SetTexture($"_{name}RoughTex", l.roughnessMap != null ? l.roughnessMap : Texture2D.whiteTexture);
            m.SetFloat($"_{name}TexOn", l.diffuse != null ? 1f : 0f);
            m.SetFloat($"_{name}Tile", Mathf.Max(0.05f, l.tiling));
            m.SetFloat($"_{name}Roughness", l.roughness);
            m.SetFloat($"_{name}Contrast", l.transitionContrast);
        }
    }
}

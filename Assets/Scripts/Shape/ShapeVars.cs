using Cora.World;

namespace Cora.Shape
{
    /// <summary>
    /// Змінні форми світу. Рахує їх <see cref="ShapeEvaluator"/>, читає <c>DioramaMeshReactor</c>.
    /// Кожна також доступна в шейдерах як глобальний float <c>_World_&lt;Name&gt;</c>.
    /// </summary>
    public static class ShapeVars
    {
        // --- Рельєф (вісь Terrain) ---
        /// <summary>Висота гірського масиву, м (Terrain &gt; 0).</summary>
        public static readonly WorldVar TerrainAmplitude = WorldVar.Get("TerrainAmplitude");
        /// <summary>0..1 — гострота гребенів гір.</summary>
        public static readonly WorldVar TerrainRidge = WorldVar.Get("TerrainRidge");
        /// <summary>0..1 — наскільки рельєф є каньйоном (Terrain &lt; 0).</summary>
        public static readonly WorldVar TerrainCanyon = WorldVar.Get("TerrainCanyon");
        /// <summary>Глибина каньйону, м.</summary>
        public static readonly WorldVar CanyonDepth = WorldVar.Get("CanyonDepth");
        /// <summary>0..1 — розширення дна (глибока западина).</summary>
        public static readonly WorldVar CanyonWiden = WorldVar.Get("CanyonWiden");
        /// <summary>Загальне зміщення рівня землі, м (низина).</summary>
        public static readonly WorldVar TerrainOffset = WorldVar.Get("TerrainOffset");

        // --- Печери (Verticality &lt; 0) ---
        public static readonly WorldVar CaveHall = WorldVar.Get("CaveHall");
        public static readonly WorldVar CaveDepth = WorldVar.Get("CaveDepth");
        public static readonly WorldVar CaveMound = WorldVar.Get("CaveMound");
        public static readonly WorldVar CaveEntrance = WorldVar.Get("CaveEntrance");
        public static readonly WorldVar CaveTunnels = WorldVar.Get("CaveTunnels");
        /// <summary>0..1 — ходи розширюються в галереї.</summary>
        public static readonly WorldVar CaveTunnelWiden = WorldVar.Get("CaveTunnelWiden");
        /// <summary>0..1 — зала розростається до величезної (майже на всю арену).</summary>
        public static readonly WorldVar CaveGiant = WorldVar.Get("CaveGiant");
        public static readonly WorldVar CaveShaft = WorldVar.Get("CaveShaft");
        public static readonly WorldVar CaveColumns = WorldVar.Get("CaveColumns");
        /// <summary>0..1 — закрита зала: поверхня над нею розчиняється в шейдері.</summary>
        public static readonly WorldVar CaveClosed = WorldVar.Get("CaveClosed");

        // --- Острови (Verticality &gt; 0) ---
        public static readonly WorldVar IslandPlateau = WorldVar.Get("IslandPlateau");
        public static readonly WorldVar IslandDetach = WorldVar.Get("IslandDetach");
        public static readonly WorldVar IslandSatellites = WorldVar.Get("IslandSatellites");
        /// <summary>0..1 — екстремальна стадія: острови вищі й більші.</summary>
        public static readonly WorldVar IslandHeight = WorldVar.Get("IslandHeight");
        /// <summary>0..1 — земля опускається в хмари, низи островів розчиняються.</summary>
        public static readonly WorldVar GroundSink = WorldVar.Get("GroundSink");

        /// <summary>Усі змінні, що впливають на геометрію (включно з розміром арени та Seed).</summary>
        public static readonly WorldVar[] Geometry =
        {
            TerrainAmplitude, TerrainRidge, TerrainCanyon, CanyonDepth, CanyonWiden, TerrainOffset,
            CaveHall, CaveDepth, CaveMound, CaveEntrance, CaveTunnels, CaveTunnelWiden, CaveGiant, CaveShaft, CaveColumns,
            IslandPlateau, IslandDetach, IslandSatellites, IslandHeight, GroundSink,
            ClimateVars.IceFill, ClimateVars.ProcFrost, ClimateVars.ProcAeolian, ClimateVars.ProcVolcanic,
            ClimateVars.HasWater, ClimateVars.WaterFill, ClimateVars.HasSea, ClimateVars.SeaFill, ClimateVars.Inland, ClimateVars.SeaIce,
            ClimateVars.ProcFluvial, ClimateVars.ProcKarst, ClimateVars.Coldness,
            ClimateVars.Soften, ClimateVars.Sharpen, ClimateVars.GlacialCarve,
            ClimateVars.Abrasion, ClimateVars.Arid, ClimateVars.Mesa, WorldVars.Humidity, WorldVars.Climate, WorldVars.SeaLevel,
            ClimateVars.CoastSandstone,
            WorldVars.ArenaSize, WorldVars.Seed,
        };
    }
}

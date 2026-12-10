using Cora.World;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;

namespace Cora.Shape
{
    /// <summary>
    /// Знімок змінних світу, які читає <see cref="ShapeBuilder"/>. Проста struct без посилань,
    /// щоб збірку форми можна було виконати в Burst (статичні WorldVar-и там недоступні).
    /// </summary>
    public struct ShapeInputs
    {
        // Рельєф
        public float arenaSize, terrainOffset;
        public float terrainAmplitude, terrainRidge, terrainCanyon, canyonDepth, canyonWiden, groundSink;
        // Вивітрювання
        public float soften, abrasion, arid, sharpen, glacialCarve, mesa;
        // Клімат і вода
        public float iceFill, seaIce, procFrost, procAeolian, procVolcanic, coldness, procFluvial, procKarst;
        public float inland, hasWater, hasSea, waterFill, seaFill;
        // Сирі осі
        public float climate, humidity, seaLevel;
        public float coastSandstone;
        // Печера
        public float caveHall, caveGiant, caveMound, caveDepth, caveEntrance, caveShaft, caveTunnels, caveTunnelWiden, caveColumns;
        // Острови
        public float islandPlateau, islandDetach, islandSatellites, islandHeight;

        /// <summary>Зчитує значення з таблиці змінних (головний потік).</summary>
        public static ShapeInputs From(WorldVariables v) => new ShapeInputs
        {
            arenaSize = v[WorldVars.ArenaSize],
            terrainOffset = v[ShapeVars.TerrainOffset],
            terrainAmplitude = v[ShapeVars.TerrainAmplitude],
            terrainRidge = v[ShapeVars.TerrainRidge],
            terrainCanyon = v[ShapeVars.TerrainCanyon],
            canyonDepth = v[ShapeVars.CanyonDepth],
            canyonWiden = v[ShapeVars.CanyonWiden],
            groundSink = v[ShapeVars.GroundSink],

            soften = v[ClimateVars.Soften],
            abrasion = v[ClimateVars.Abrasion],
            arid = v[ClimateVars.Arid],
            sharpen = v[ClimateVars.Sharpen],
            glacialCarve = v[ClimateVars.GlacialCarve],
            mesa = v[ClimateVars.Mesa],

            iceFill = v[ClimateVars.IceFill],
            seaIce = v[ClimateVars.SeaIce],
            procFrost = v[ClimateVars.ProcFrost],
            procAeolian = v[ClimateVars.ProcAeolian],
            procVolcanic = v[ClimateVars.ProcVolcanic],
            coldness = v[ClimateVars.Coldness],
            procFluvial = v[ClimateVars.ProcFluvial],
            procKarst = v[ClimateVars.ProcKarst],
            inland = v[ClimateVars.Inland],
            hasWater = v[ClimateVars.HasWater],
            hasSea = v[ClimateVars.HasSea],
            waterFill = v[ClimateVars.WaterFill],
            seaFill = v[ClimateVars.SeaFill],

            climate = v[WorldVars.Climate],
            humidity = v[WorldVars.Humidity],
            seaLevel = v[WorldVars.SeaLevel],
            coastSandstone = v[ClimateVars.CoastSandstone],

            caveHall = v[ShapeVars.CaveHall],
            caveGiant = v[ShapeVars.CaveGiant],
            caveMound = v[ShapeVars.CaveMound],
            caveDepth = v[ShapeVars.CaveDepth],
            caveEntrance = v[ShapeVars.CaveEntrance],
            caveShaft = v[ShapeVars.CaveShaft],
            caveTunnels = v[ShapeVars.CaveTunnels],
            caveTunnelWiden = v[ShapeVars.CaveTunnelWiden],
            caveColumns = v[ShapeVars.CaveColumns],

            islandPlateau = v[ShapeVars.IslandPlateau],
            islandDetach = v[ShapeVars.IslandDetach],
            islandSatellites = v[ShapeVars.IslandSatellites],
            islandHeight = v[ShapeVars.IslandHeight],
        };
    }

    /// <summary>
    /// Збирає <see cref="WorldShape"/> у Burst. Запускається через <c>.Run()</c> — синхронно, на тому ж потоці,
    /// але скомпільовано Burst-ом (у рази швидше за звичайний C#).
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct BuildShapeJob : IJob
    {
        public ShapeInputs Inputs;
        public ShapeLayout Layout;
        public int Resolution;
        public int MaxVerticalSamples;
        public NativeReference<WorldShape> Shape;
        public NativeReference<GridInfo> Grid;

        public void Execute()
        {
            Shape.Value = ShapeBuilder.Build(Inputs, Layout, Resolution, MaxVerticalSamples, out GridInfo grid);
            Grid.Value = grid;
        }
    }
}

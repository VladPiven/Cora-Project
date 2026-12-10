using Unity.Collections;
using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace Cora.Shape
{
    /// <summary>Бічний хід печери (відносні величини, множаться на радіус зали).</summary>
    public struct TunnelLayout
    {
        public float yaw;
        public float pitch;
        public float lengthFactor;
        public float radiusFactor;
        public float wiggle;
        public float threshold;
    }

    /// <summary>Острів-супутник (відносно розміру арени).</summary>
    public struct SatelliteLayout
    {
        public float angle;
        public float distanceT;      // 0..1 у допустимому кільці
        public float radiusFactor;   // радіус / Size
        public float liftFactor;     // висота підйому / Size
        public float threshold;
        public float warpSeed;
    }

    /// <summary>Колона-сталагнат (відносно радіуса зали).</summary>
    public struct ColumnLayout
    {
        public float2 offsetFactor;
        public float radiusFactor;
    }

    /// <summary>Притока каньйону (у метрах, у локальних координатах русла).</summary>
    public struct TributaryLayout
    {
        public float junctionU;   // де впадає, м уздовж русла
        public float angle;       // напрямок від русла, рад (знак — бік)
        public float length;      // м
        public float bend0, bend1, bend2;
    }

    /// <summary>
    /// "Скелет" світу, що залежить лише від Seed: зміщення шумів, напрямок каньйону, притоки,
    /// ходи печери, супутники, колони. Перераховується тільки при зміні Seed.
    /// </summary>
    public struct ShapeLayout
    {
        public const int TunnelCount = 4;
        public const int SatelliteCount = 10;
        public const int ColumnCount = 4;
        public const int TributaryCount = 3;

        public int seed;
        public uint peakSeed;
        public uint erosionSeed;
        public float2 massifOffset;
        public float2 ridgeOffset;
        public float2 erosionOffset;
        public float2 hillsOffset;
        public float2 plateauOffset;
        public float canyonAngle;
        public float canyonSide;     // з якого боку від центру проходить русло (±1)
        public float canyonSeed;
        public float heroAngle;      // напрямок від центру до головної вершини
        public float3 caveNoiseOffset;
        public float2 islandNoiseOffset;
        public float entranceYaw;
        public float shaftAngle;
        public float windAngle;
        public float volcFlowAngle;
        public float2 climateOffset;
        public uint climateSeed;
        public float grottoRoll;     // 0..1 — шанс, що печера біля моря стане гротом (береться після решти, щоб не зсунути старі світи)

        public FixedList512Bytes<TunnelLayout> tunnels;
        public FixedList512Bytes<SatelliteLayout> satellites;
        public FixedList128Bytes<ColumnLayout> columns;
        public FixedList512Bytes<TributaryLayout> tributaries;

        /// <summary>Детерміновано генерує скелет із Seed.</summary>
        public static ShapeLayout Generate(int seed)
        {
            var rng = new Random(hash(new int2(seed, 0x51ED)) | 1u);
            var l = new ShapeLayout
            {
                seed = seed,
                peakSeed = rng.NextUInt(),
                erosionSeed = rng.NextUInt(),
                massifOffset = rng.NextFloat2(-500f, 500f),
                ridgeOffset = rng.NextFloat2(-500f, 500f),
                erosionOffset = rng.NextFloat2(-500f, 500f),
                hillsOffset = rng.NextFloat2(-500f, 500f),
                plateauOffset = rng.NextFloat2(-500f, 500f),
                // Діагональ 45° ± 20° у випадковій чверті: русло виходить крізь протилежні стінки зрізу.
                canyonAngle = PI / 4f + rng.NextFloat(-0.35f, 0.35f) + rng.NextInt(0, 4) * (PI / 2f),
                canyonSide = rng.NextBool() ? 1f : -1f,
                canyonSeed = rng.NextFloat(0f, 100f),
                heroAngle = rng.NextFloat(0f, 2f * PI),
                caveNoiseOffset = rng.NextFloat3(-500f, 500f),
                islandNoiseOffset = rng.NextFloat2(-500f, 500f),
                entranceYaw = rng.NextFloat(0f, 2f * PI),
                shaftAngle = rng.NextFloat(0f, 2f * PI),
                windAngle = rng.NextFloat(0f, 2f * PI),
                volcFlowAngle = rng.NextFloat(0f, 2f * PI),
                climateOffset = rng.NextFloat2(-500f, 500f),
                climateSeed = rng.NextUInt(),
            };

            float baseYaw = rng.NextFloat(0f, 2f * PI);
            for (int i = 0; i < TunnelCount; i++)
            {
                l.tunnels.Add(new TunnelLayout
                {
                    yaw = baseYaw + i * (2f * PI / TunnelCount) + rng.NextFloat(-0.35f, 0.35f),
                    pitch = rng.NextFloat(-0.18f, 0.04f),   // ходи йдуть уздовж пластів породи, майже горизонтально
                    lengthFactor = rng.NextFloat(1.8f, 3.0f),
                    radiusFactor = rng.NextFloat(0.2f, 0.32f),
                    wiggle = rng.NextFloat(0.25f, 0.6f),
                    threshold = i / (float)TunnelCount,
                });
            }

            float satBase = rng.NextFloat(0f, 2f * PI);
            for (int i = 0; i < SatelliteCount; i++)
            {
                l.satellites.Add(new SatelliteLayout
                {
                    angle = satBase + i * (2f * PI / SatelliteCount) + rng.NextFloat(-0.3f, 0.3f),
                    distanceT = rng.NextFloat(0f, 1f),
                    radiusFactor = rng.NextFloat(0.035f, 0.075f),
                    liftFactor = rng.NextFloat(0.12f, 0.45f),
                    threshold = i / (float)SatelliteCount,
                    warpSeed = rng.NextFloat(0f, 100f),
                });
            }

            for (int i = 0; i < ColumnCount; i++)
            {
                float a = rng.NextFloat(0f, 2f * PI);
                float r = sqrt(rng.NextFloat(0.1f, 0.45f));
                l.columns.Add(new ColumnLayout
                {
                    offsetFactor = new float2(cos(a), sin(a)) * r,
                    radiusFactor = rng.NextFloat(0.06f, 0.11f),
                });
            }

            for (int i = 0; i < TributaryCount; i++)
            {
                float side = rng.NextBool() ? 1f : -1f;
                l.tributaries.Add(new TributaryLayout
                {
                    junctionU = rng.NextFloat(-35f, 35f),
                    angle = rng.NextFloat(0.75f, 1.25f) * side,
                    length = rng.NextFloat(22f, 40f),
                    bend0 = rng.NextFloat(-0.45f, 0.45f),
                    bend1 = rng.NextFloat(-0.45f, 0.45f),
                    bend2 = rng.NextFloat(-0.45f, 0.45f),
                });
            }

            // Нові поля — лише в кінці: так попередні значення з того самого Seed не змінюються.
            l.grottoRoll = rng.NextFloat();
            return l;
        }
    }
}

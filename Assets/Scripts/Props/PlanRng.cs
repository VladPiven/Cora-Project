namespace Cora.Props
{
    /// <summary>
    /// Окремі потоки випадковості для кожної фічі плану (поселення, споруди, оази, тераси…).
    /// Фіча бере лише свій потік, тож нова фіча чи новий шар не зсувають випадковість інших:
    /// додали оази — будинки лишаються там само.
    /// </summary>
    public static class PlanRng
    {
        public static System.Random Stream(int seed, string feature)
        {
            unchecked
            {
                uint h = 2166136261u;
                foreach (char ch in feature) h = (h ^ ch) * 16777619u;
                h ^= (uint)seed * 0x9E3779B9u;
                h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
                return new System.Random((int)(h & 0x7FFFFFFF));
            }
        }

        public static float Range(this System.Random r, float a, float b) => a + (float)r.NextDouble() * (b - a);
        public static bool Chance(this System.Random r, double p) => r.NextDouble() < p;
    }

    /// <summary>Коли шар плану виконується відносно поселення.</summary>
    public enum PlanStage
    {
        /// <summary>До поселення: природні фічі, до яких тягнеться село (оази).</summary>
        BeforeSettlement = 0,
        /// <summary>Після поселення: споруди, тераси, замети.</summary>
        AfterSettlement = 1,
    }

    /// <summary>
    /// Шар плану сцени. Шари додаються один на одного й лише доповнюють план (об'єкти, рослини, растр, тераформ).
    /// Сюди ж підуть шари етапу 3 (Anomaly × Population, погодні накладки).
    /// </summary>
    public interface IPlanLayer
    {
        PlanStage Stage { get; }
        void Apply(SettlementPlanner ctx);
    }
}

using System.Diagnostics;

namespace CrowdCounter
{
    /// <summary>Medida de tiempos con el temporizador de alta resolución del sistema.</summary>
    public static class StageTimer
    {
        public static long Now => Stopwatch.GetTimestamp();
        public static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;
    }
}

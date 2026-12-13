using System;
using Unity.Profiling;
using UnityEngine;

namespace CrowdCounter
{
    /// <summary>
    /// Memoria y capacidad de proceso usadas por la aplicación, medidas en el propio entorno
    /// de ejecución (simulación en el Editor o dispositivo). Sin servicios externos.
    ///
    ///  - Memoria: la que el sistema operativo atribuye al proceso, frente a la RAM total.
    ///  - CPU: tiempo de procesador consumido por el proceso entre dos instantes, dividido
    ///    entre el tiempo transcurrido por el número de núcleos. 100 % = todos los núcleos
    ///    ocupados todo el intervalo.
    ///
    /// En el Editor el proceso medido es Unity entero (Editor incluido), no solo la simulación.
    /// </summary>
    public sealed class ProcessMetrics : IDisposable
    {
        ProfilerRecorder systemUsed;
#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaClass processClass;
#endif

        public ProcessMetrics()
        {
            systemUsed = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "System Used Memory");
#if UNITY_ANDROID && !UNITY_EDITOR
            try { processClass = new AndroidJavaClass("android.os.Process"); }
            catch (Exception e) { Debug.LogWarning("[CrowdCounter] CPU del proceso no disponible: " + e.Message); }
#endif
        }

        public int Cores => Mathf.Max(1, SystemInfo.processorCount);

        /// <summary>RAM total del equipo, en bytes.</summary>
        public long MemoryTotalBytes => (long)SystemInfo.systemMemorySize * 1024L * 1024L;

        /// <summary>Memoria usada por el proceso, en bytes.</summary>
        public long MemoryUsedBytes
        {
            get
            {
                if (systemUsed.Valid && systemUsed.LastValue > 0) return systemUsed.LastValue;
                return UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong();
            }
        }

        /// <summary>Tiempo de CPU acumulado por el proceso, en ms. NaN si la plataforma no lo ofrece.</summary>
        public double CpuTimeMs()
        {
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return processClass != null ? processClass.CallStatic<long>("getElapsedCpuTime") : double.NaN;
#else
                using (var p = System.Diagnostics.Process.GetCurrentProcess())
                    return p.TotalProcessorTime.TotalMilliseconds;
#endif
            }
            catch (Exception) { return double.NaN; }
        }

        /// <summary>% de la capacidad total de proceso usada entre dos lecturas de CpuTimeMs.</summary>
        public double CpuUsedPct(double cpuStartMs, double cpuEndMs, double wallMs)
        {
            if (double.IsNaN(cpuStartMs) || double.IsNaN(cpuEndMs) || wallMs <= 0) return double.NaN;
            return Math.Min(100.0, Math.Max(0.0, 100.0 * (cpuEndMs - cpuStartMs) / (wallMs * Cores)));
        }

        public void Dispose()
        {
            systemUsed.Dispose();
#if UNITY_ANDROID && !UNITY_EDITOR
            processClass?.Dispose();
#endif
        }
    }
}

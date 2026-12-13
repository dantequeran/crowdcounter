using System;
using UnityEngine;

namespace CrowdCounter
{
    /// <summary>
    /// Parámetros del pipeline de realce de contraste "cc-contrast-v1".
    /// Los valores por defecto definen el proceso tipo: no los cambies a mitad de una campaña
    /// de pruebas, o los resultados dejarán de ser comparables.
    /// </summary>
    [Serializable]
    public class ContrastSettings
    {
        public const string PipelineId = "cc-contrast-v1";

        [Header("1. Reducción de ruido (filtro bilateral sobre L)")]
        public bool denoise = true;
        public int bilateralDiameter = 5;
        public float bilateralSigmaColor = 25f;
        public float bilateralSigmaSpace = 5f;

        [Header("2. Corrección gamma adaptativa")]
        [Tooltip("Luminancia media objetivo (0..1). La gamma se calcula para llevar la media a este valor.")]
        [Range(0.3f, 0.7f)] public float gammaTargetMean = 0.5f;
        public float gammaMin = 0.5f;
        public float gammaMax = 2.0f;
        [Tooltip("Si la gamma calculada dista de 1 menos que esto, no se aplica.")]
        public float gammaDeadZone = 0.05f;

        [Header("3. CLAHE (ecualización adaptativa limitada)")]
        public float claheClipLimit = 2.0f;
        public int claheTiles = 8;

        [Header("4. Máscara de enfoque")]
        public bool sharpen = true;
        public float unsharpSigma = 1.0f;
        public float unsharpAmount = 0.5f;

        /// <summary>gamma = ln(objetivo) / ln(media). Media oscura -> gamma menor que 1 -> aclara.</summary>
        public double ComputeGamma(double meanL01)
        {
            double m = Math.Min(0.98, Math.Max(0.02, meanL01));
            double g = Math.Log(gammaTargetMean) / Math.Log(m);
            g = Math.Min(gammaMax, Math.Max(gammaMin, g));
            return Math.Abs(g - 1.0) < gammaDeadZone ? 1.0 : g;
        }
    }

    /// <summary>Estadísticos del canal de luminancia L (0..255) de una imagen.</summary>
    public struct ImageStats
    {
        public double mean;          // luminancia media
        public double std;           // contraste RMS
        public double p1;            // percentil 1
        public double p99;           // percentil 99
        public double entropy;       // entropía de Shannon del histograma (bits, máx. 8)
        public double darkFraction;  // fracción de píxeles con L menor que 16
        public double brightFraction;// fracción de píxeles con L mayor que 239
        public double DynamicRange => p99 - p1;

        public static ImageStats FromLuminance(byte[] l, int count)
        {
            var hist = new long[256];
            for (int i = 0; i < count; i++) hist[l[i]]++;
            var s = new ImageStats();
            if (count <= 0) return s;
            double sum = 0, sumSq = 0;
            for (int v = 0; v < 256; v++) { sum += (double)v * hist[v]; sumSq += (double)v * v * hist[v]; }
            s.mean = sum / count;
            s.std = Math.Sqrt(Math.Max(0, sumSq / count - s.mean * s.mean));
            long acc = 0; bool gotP1 = false, gotP99 = false;
            long t1 = (long)Math.Ceiling(count * 0.01), t99 = (long)Math.Ceiling(count * 0.99);
            long dark = 0, bright = 0;
            for (int v = 0; v < 256; v++)
            {
                long h = hist[v];
                if (h > 0) { double p = (double)h / count; s.entropy -= p * Math.Log(p, 2); }
                if (v < 16) dark += h;
                if (v > 239) bright += h;
                acc += h;
                if (!gotP1 && acc >= t1) { s.p1 = v; gotP1 = true; }
                if (!gotP99 && acc >= t99) { s.p99 = v; gotP99 = true; }
            }
            s.darkFraction = (double)dark / count;
            s.brightFraction = (double)bright / count;
            return s;
        }
    }

    /// <summary>Resultado y trazabilidad de una ejecución del pipeline.</summary>
    public class PreprocessReport
    {
        public bool applied;
        public string pipelineId = ContrastSettings.PipelineId;
        public string engine = "none";
        public string note;
        public ContrastSettings settings;
        public double gamma = double.NaN;
        public ImageStats input;
        public ImageStats output;
        public double toMatMs = double.NaN, denoiseMs = double.NaN, gammaMs = double.NaN,
                      claheMs = double.NaN, sharpenMs = double.NaN, toTextureMs = double.NaN, totalMs = double.NaN;
    }

    public interface IImagePreprocessor
    {
        string EngineName { get; }
        /// <summary>
        /// Devuelve una Texture2D nueva con la imagen realzada (quien llama la destruye).
        /// "source" debe ser legible por CPU en formato RGB24.
        /// </summary>
        Awaitable<Texture2D> ProcessAsync(Texture2D source, ContrastSettings settings, PreprocessReport report);
    }

    public static class ImagePreprocessorFactory
    {
        public static IImagePreprocessor Create()
        {
            return new ManagedContrastPipeline();
        }
    }
}

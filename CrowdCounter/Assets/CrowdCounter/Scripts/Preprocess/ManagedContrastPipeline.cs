using System;
using System.Diagnostics;
using UnityEngine;

namespace CrowdCounter
{
    /// <summary>
    /// Pipeline "cc-contrast-v1" sin dependencias externas: todas las operaciones están en
    /// ContrastMath (C# puro, código abierto). Sustituye al asset de pago "OpenCV for Unity".
    ///
    ///   RGB -> Lab -> [L] bilateral -> gamma adaptativa -> CLAHE -> máscara de enfoque -> Lab -> RGB
    ///
    /// Solo se modifica la luminancia: el color (canales a, b) queda intacto.
    /// Funciona igual en el Editor y en Android. La referencia con OpenCV real, para
    /// contrastar resultados, está en Preprocessing/contrast_pipeline.py.
    /// </summary>
    public sealed class ManagedContrastPipeline : IImagePreprocessor
    {
        public string EngineName => ContrastMath.EngineName;

        public async Awaitable<Texture2D> ProcessAsync(Texture2D source, ContrastSettings s, PreprocessReport report)
        {
            if (source.format != TextureFormat.RGB24)
                throw new ArgumentException("El preproceso espera una textura RGB24, no " + source.format);
            int w = source.width, h = source.height;
            byte[] rgb = source.GetRawTextureData();          // RGB24, filas de abajo arriba
            report.settings = s;
            report.engine = EngineName;

            byte[] result = null;
            await Awaitable.BackgroundThreadAsync();           // el cálculo, fuera del hilo principal
            try
            {
                result = Run(rgb, w, h, s, report);
            }
            finally
            {
                await Awaitable.MainThreadAsync();
            }

            long t = Stopwatch.GetTimestamp();
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false) { name = "Capture (preprocessed)" };
            tex.LoadRawTextureData(result);
            tex.Apply(false, false);
            report.toTextureMs = StageTimer.Ms(t, Stopwatch.GetTimestamp());
            report.totalMs += report.toTextureMs;
            report.applied = true;
            return tex;
        }

        static byte[] Run(byte[] rgb, int w, int h, ContrastSettings s, PreprocessReport report)
        {
            long t0 = Stopwatch.GetTimestamp(), t = t0;
            int n = w * h;
            var L = new byte[n];
            var A = new byte[n];
            var B = new byte[n];

            // 0. RGB -> Lab (las texturas de Unity van de abajo arriba: se enderezan aquí)
            ContrastMath.RgbToLab(rgb, w, h, true, L, A, B);
            report.input = ImageStats.FromLuminance(L, n);
            report.toMatMs = Lap(ref t);

            // 1. Reducción de ruido conservando bordes
            byte[] work = s.denoise
                ? ContrastMath.Bilateral(L, w, h, s.bilateralDiameter, s.bilateralSigmaColor, s.bilateralSigmaSpace)
                : (byte[])L.Clone();
            report.denoiseMs = Lap(ref t);

            // 2. Gamma adaptativa: lleva la luminancia media al valor objetivo
            double gamma = s.ComputeGamma(report.input.mean / 255.0);
            report.gamma = gamma;
            if (gamma != 1.0) ContrastMath.ApplyLut(work, ContrastMath.GammaTable(gamma));
            report.gammaMs = Lap(ref t);

            // 3. CLAHE: contraste local sin amplificar el ruido en exceso
            work = ContrastMath.Clahe(work, w, h, s.claheClipLimit, s.claheTiles);
            report.claheMs = Lap(ref t);

            // 4. Máscara de enfoque: resultado = (1 + k) x imagen - k x desenfoque
            if (s.sharpen && s.unsharpAmount > 0f)
            {
                byte[] blur = ContrastMath.GaussianBlur(work, w, h, s.unsharpSigma);
                work = ContrastMath.AddWeighted(work, 1.0 + s.unsharpAmount, blur, -s.unsharpAmount);
            }
            report.sharpenMs = Lap(ref t);
            report.output = ImageStats.FromLuminance(work, n);

            // 5. Lab -> RGB, de vuelta al orden de filas de Unity
            var result = new byte[n * 3];
            ContrastMath.LabToRgb(work, A, B, w, h, true, result);
            report.totalMs = StageTimer.Ms(t0, Stopwatch.GetTimestamp());
            return result;
        }

        static double Lap(ref long t)
        {
            long now = Stopwatch.GetTimestamp();
            double ms = StageTimer.Ms(t, now);
            t = now;
            return ms;
        }
    }
}

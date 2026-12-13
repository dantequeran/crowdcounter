using System.Collections.Generic;
using UnityEngine;

namespace CrowdCounter
{
    public enum DetectorBackend { GPUCompute, CPU }

    /// <summary>Tiempos y recuentos de una ejecución de un contador.</summary>
    public struct DetectionRun
    {
        public double preprocessMs;          // preparar la entrada del modelo
        public double toTensorMs;
        public double scheduleMs;            // encolar la inferencia
        public double inferenceToReadbackMs; // ejecución del modelo, hasta tener su salida en CPU
        public double decodeMs;
        public double totalMs;
        public int rawCandidates;            // candidatas antes del filtro final
        public int accepted;                 // personas contadas

        public static DetectionRun None => new DetectionRun
        {
            preprocessMs = double.NaN, toTensorMs = double.NaN, scheduleMs = double.NaN,
            inferenceToReadbackMs = double.NaN, decodeMs = double.NaN, totalMs = double.NaN
        };
    }

    /// <summary>
    /// Contador de personas sobre una imagen. Hay una implementación por modelo
    /// (YOLO26n, EdgeSAM); la aplicación trabaja siempre con la seleccionada en el HUD.
    /// </summary>
    public abstract class PersonDetectorBase : MonoBehaviour
    {
        /// <summary>Etiqueta que se envía al backend (sin prefijo de entorno).</summary>
        public abstract string ModelLabel { get; }
        /// <summary>Nombre que se muestra en el selector del HUD.</summary>
        public abstract string DisplayName { get; }
        /// <summary>Los ficheros del modelo están asignados.</summary>
        public abstract bool HasModel { get; }

        public bool IsReady { get; protected set; }
        public bool IsBusy { get; protected set; }
        /// <summary>Calentamiento terminado: las medidas ya son representativas.</summary>
        public bool IsWarm { get; protected set; }
        public double FirstInferenceMs { get; protected set; } = double.NaN;
        public string BackendName { get; protected set; } = "none";
        public DetectionRun LastRun { get; protected set; } = DetectionRun.None;

        /// <summary>Se llama al seleccionar el modelo. Carga lo que haga falta la primera vez.</summary>
        public virtual void Activate() { }

        /// <summary>Umbral de confianza que aplica este modelo (se envía con la captura).</summary>
        public abstract float EffectiveThreshold(AppConfig cfg);

        /// <summary>
        /// Cuenta personas en la textura. Devuelve false si no se pudo ejecutar (ocupado o
        /// no listo). "results" se rellena con cajas normalizadas 0..1, origen arriba-izquierda.
        /// </summary>
        public abstract Awaitable<bool> DetectAsync(Texture source, bool flipY, AppConfig cfg, List<Detection> results);

        int clearedForW = -1, clearedForH = -1;

        /// <summary>
        /// Copia la imagen a la entrada cuadrada del modelo manteniendo la proporción. Se hace con
        /// Blit + CopyTexture y relleno simétrico, para que la orientación sea la misma en todas
        /// las APIs gráficas.
        /// </summary>
        protected LetterboxInfo PrepareSquareInput(Texture source, bool flipY, RenderTexture target, int size,
            Color padColor, bool letterbox)
        {
            bool canCopy = (SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic) != 0;
            if (!letterbox || !canCopy)
            {
                BlitFlip(source, target, flipY);
                return LetterboxInfo.Stretch(size);
            }

            var lb = LetterboxInfo.Letterbox(source.width, source.height, size);
            if (lb.contentW != clearedForW || lb.contentH != clearedForH)
            {
                var prev = RenderTexture.active;
                RenderTexture.active = target;
                GL.Clear(false, true, padColor);
                RenderTexture.active = prev;
                clearedForW = lb.contentW;
                clearedForH = lb.contentH;
            }
            var tmp = RenderTexture.GetTemporary(lb.contentW, lb.contentH, 0, RenderTextureFormat.ARGB32);
            tmp.filterMode = FilterMode.Bilinear;
            BlitFlip(source, tmp, flipY);
            Graphics.CopyTexture(tmp, 0, 0, 0, 0, lb.contentW, lb.contentH, target, 0, 0, lb.padX, lb.padY);
            RenderTexture.ReleaseTemporary(tmp);
            return lb;
        }

        public static void BlitFlip(Texture src, RenderTexture dst, bool flipY)
        {
            if (flipY) Graphics.Blit(src, dst, new Vector2(1f, -1f), new Vector2(0f, 1f));
            else Graphics.Blit(src, dst);
        }
    }
}

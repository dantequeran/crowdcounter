using System;
using System.Collections.Generic;
using UnityEngine;
#if CC_INFERENCE
using Unity.InferenceEngine;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// Contador basado en EdgeSAM (segmentación), en paralelo al de YOLO26n.
    ///
    /// EdgeSAM no clasifica: segmenta "cosas" a partir de puntos. El recuento se obtiene así:
    ///   1. Codificador: una pasada sobre la imagen (1024 x 1024) -> características.
    ///   2. Decodificador: una pasada por cada punto de una rejilla regular -> máscaras + calidad.
    ///   3. Se conservan los segmentos con forma de persona (EdgeSamShapeFilter) y se
    ///      eliminan duplicados y partes.
    /// El resultado es una heurística, no una detección de la clase "persona".
    ///
    /// Modelos (ONNX oficiales de EdgeSAM, uso no comercial):
    ///   codificador  entrada "image" (1,3,1024,1024) normalizada, salida "image_embeddings"
    ///   decodificador entradas "image_embeddings", "point_coords" (1,N,2), "point_labels" (1,N);
    ///                 salidas "scores" (1,4) y "masks" (1,4,256,256)
    ///
    /// Los modelos se cargan la primera vez que se selecciona EdgeSAM, no al arrancar.
    /// </summary>
    public class EdgeSamPersonCounter : PersonDetectorBase
    {
#if CC_INFERENCE
        [Tooltip("edge_sam_3x_encoder.onnx")]
        public ModelAsset encoderAsset;
        [Tooltip("edge_sam_3x_decoder.onnx")]
        public ModelAsset decoderAsset;
#else
        public UnityEngine.Object encoderAsset;
        public UnityEngine.Object decoderAsset;
#endif
        public string modelLabel = "edgesam";
        public DetectorBackend backend = DetectorBackend.GPUCompute;
        [Tooltip("Puntos por lado de la rejilla de consulta. 6 = 36 pasadas del decodificador por imagen.")]
        [Range(3, 12)] public int gridSide = 6;
        public EdgeSamShapeFilter filter = new EdgeSamShapeFilter();

        public override string ModelLabel => modelLabel;
        public override string DisplayName => "EdgeSAM";
        public override bool HasModel => encoderAsset != null && decoderAsset != null;
        public override float EffectiveThreshold(AppConfig cfg) => filter.scoreThreshold;
        public Texture DebugInputTexture => inputRT;

        const int Size = 1024;
        // Media y desviación con las que se entrenó SAM (RGB, escala 0..255)
        static readonly float[] Mean = { 123.675f, 116.28f, 103.53f };
        static readonly float[] Std = { 58.395f, 57.12f, 57.375f };
        // Relleno con el color medio: tras normalizar vale 0, igual que en la referencia
        static readonly Color PadColor = new Color(Mean[0] / 255f, Mean[1] / 255f, Mean[2] / 255f, 1f);

        RenderTexture inputRT;
        Texture2D readTex;
        float[] inputBuffer;
        bool loading;
        readonly List<float> points = new List<float>();

#if CC_INFERENCE
        Worker encoder, decoder;

        public override void Activate()
        {
            if (IsReady || loading) return;
            if (!HasModel)
            {
                Debug.LogError("[CrowdCounter] EdgeSAM: faltan edge_sam_3x_encoder.onnx y edge_sam_3x_decoder.onnx.");
                return;
            }
            loading = true;
            try
            {
                var type = backend == DetectorBackend.CPU ? BackendType.CPU : BackendType.GPUCompute;
                if (type == BackendType.GPUCompute && !SystemInfo.supportsComputeShaders) type = BackendType.CPU;
                BackendName = type.ToString();
                encoder = new Worker(ModelLoader.Load(encoderAsset), type);
                decoder = new Worker(ModelLoader.Load(decoderAsset), type);
                inputRT = new RenderTexture(Size, Size, 0, RenderTextureFormat.ARGB32)
                {
                    name = "EdgeSAM input", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
                };
                inputRT.Create();
                readTex = new Texture2D(Size, Size, TextureFormat.RGB24, false) { name = "EdgeSAM readback" };
                inputBuffer = new float[3 * Size * Size];
                IsReady = true;
                Debug.Log($"[CrowdCounter] EdgeSAM cargado ({type}).");
                WarmUp();
            }
            catch (Exception e)
            {
                loading = false;
                Debug.LogError($"[CrowdCounter] No se pudo cargar EdgeSAM: {e}");
            }
        }

        async void WarmUp()
        {
            try
            {
                var dummy = new List<Detection>();
                if (await Run(Texture2D.grayTexture, false, dummy, true) && this != null) FirstInferenceMs = LastRun.totalMs;
            }
            catch (Exception e) { Debug.LogWarning("[CrowdCounter] Calentamiento de EdgeSAM incompleto: " + e.Message); }
            finally { IsWarm = true; loading = false; }
        }

        void OnDestroy()
        {
            IsReady = false;
            encoder?.Dispose();
            decoder?.Dispose();
            if (inputRT != null) { inputRT.Release(); Destroy(inputRT); }
            if (readTex != null) Destroy(readTex);
        }

        public override Awaitable<bool> DetectAsync(Texture source, bool flipY, AppConfig cfg, List<Detection> results)
        {
            return Run(source, flipY, results, false);
        }

        async Awaitable<bool> Run(Texture source, bool flipY, List<Detection> results, bool warmup)
        {
            if (!IsReady || IsBusy || source == null) return false;
            if (!warmup && (!IsWarm || source.width <= 16)) return false;
            IsBusy = true;
            var run = DetectionRun.None;
            var temps = new List<Tensor>();
            long t0 = StageTimer.Now, t = t0;
            try
            {
                results.Clear();

                // ---- 1. Entrada: 1024 x 1024 con relleno, leída a CPU y normalizada
                LetterboxInfo lb = PrepareSquareInput(source, flipY, inputRT, Size, PadColor, true);
                var prev = RenderTexture.active;
                RenderTexture.active = inputRT;
                readTex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
                RenderTexture.active = prev;
                byte[] rgb = readTex.GetRawTextureData();          // RGB24, filas de abajo arriba
                run.preprocessMs = StageTimer.Ms(t, StageTimer.Now); t = StageTimer.Now;

                float[] buffer = inputBuffer;
                await Awaitable.BackgroundThreadAsync();
                try { Normalize(rgb, buffer); }
                finally { await Awaitable.MainThreadAsync(); }
                if (this == null || !IsReady) return false;

                var input = new Tensor<float>(new TensorShape(1, 3, Size, Size), buffer);
                temps.Add(input);
                run.toTensorMs = StageTimer.Ms(t, StageTimer.Now); t = StageTimer.Now;
                long tInfer = t;

                // ---- 2. Codificador: una pasada
                encoder.Schedule(input);
                var embeddings = encoder.PeekOutput() as Tensor<float>;
                if (embeddings == null) return false;
                run.scheduleMs = StageTimer.Ms(t, StageTimer.Now);

                // ---- 3. Decodificador: una pasada por punto de la rejilla
                EdgeSamPostprocess.GridPoints(lb, warmup ? 1 : gridSide, points);
                int candidates = 0;
                double decodeMs = 0;
                for (int p = 0; p < points.Count; p += 2)
                {
                    var coords = new Tensor<float>(new TensorShape(1, 1, 2), new[] { points[p], points[p + 1] });
                    var labels = new Tensor<float>(new TensorShape(1, 1), new[] { 1f });      // 1 = punto sobre el objeto
                    temps.Add(coords); temps.Add(labels);
                    decoder.SetInput("image_embeddings", embeddings);
                    decoder.SetInput("point_coords", coords);
                    decoder.SetInput("point_labels", labels);
                    decoder.Schedule();

                    var scoresOut = decoder.PeekOutput("scores") as Tensor<float>;
                    var masksOut = decoder.PeekOutput("masks") as Tensor<float>;
                    if (scoresOut == null || masksOut == null)
                    {
                        Debug.LogError("[CrowdCounter] EdgeSAM: el decodificador no tiene las salidas 'scores' y 'masks'.");
                        return false;
                    }

                    float[] scores;
                    using (var s = await scoresOut.ReadbackAndCloneAsync()) scores = s.DownloadToArray();
                    if (this == null || !IsReady) return false;

                    bool worthReading = false;
                    for (int m = scores.Length > 1 ? 1 : 0; m < scores.Length; m++)
                        if (scores[m] >= filter.scoreThreshold) worthReading = true;
                    if (!worthReading) continue;

                    using (var mk = await masksOut.ReadbackAndCloneAsync())
                    {
                        if (this == null || !IsReady) return false;
                        var shape = mk.shape;
                        if (shape.rank != 4)
                        {
                            Debug.LogError($"[CrowdCounter] EdgeSAM: forma de máscaras inesperada {shape}; se espera (1,4,256,256).");
                            return false;
                        }
                        long td = StageTimer.Now;
                        float[] masks = mk.DownloadToArray();
                        if (EdgeSamPostprocess.TryPickPersonLike(masks, scores, shape[1], shape[2], shape[3], lb, filter,
                                out Detection det, out bool anyScored))
                            results.Add(det);
                        if (anyScored) candidates++;
                        decodeMs += StageTimer.Ms(td, StageTimer.Now);
                    }
                }
                run.inferenceToReadbackMs = StageTimer.Ms(tInfer, StageTimer.Now) - decodeMs;

                // ---- 4. Duplicados y partes
                long ts = StageTimer.Now;
                EdgeSamPostprocess.Suppress(results, filter);
                run.decodeMs = decodeMs + StageTimer.Ms(ts, StageTimer.Now);
                run.rawCandidates = candidates;
                run.accepted = results.Count;
                run.totalMs = StageTimer.Ms(t0, StageTimer.Now);
                LastRun = run;
                return true;
            }
            finally
            {
                foreach (var tensor in temps) tensor.Dispose();
                IsBusy = false;
            }
        }
#else
        public override void Activate()
        {
            Debug.LogError("[CrowdCounter] Falta el paquete com.unity.ai.inference (Inference Engine).");
        }

        public override async Awaitable<bool> DetectAsync(Texture source, bool flipY, AppConfig cfg, List<Detection> results)
        {
            await Awaitable.NextFrameAsync();
            return false;
        }
#endif

        /// <summary>RGB24 (filas de abajo arriba) -> NCHW normalizado (filas de arriba abajo).</summary>
        static void Normalize(byte[] rgb, float[] dst)
        {
            int plane = Size * Size;
            float m0 = Mean[0], m1 = Mean[1], m2 = Mean[2];
            float s0 = 1f / Std[0], s1 = 1f / Std[1], s2 = 1f / Std[2];
            for (int y = 0; y < Size; y++)
            {
                int src = (Size - 1 - y) * Size * 3;
                int o = y * Size;
                for (int x = 0; x < Size; x++, src += 3)
                {
                    dst[o + x] = (rgb[src] - m0) * s0;
                    dst[plane + o + x] = (rgb[src + 1] - m1) * s1;
                    dst[2 * plane + o + x] = (rgb[src + 2] - m2) * s2;
                }
            }
        }
    }
}

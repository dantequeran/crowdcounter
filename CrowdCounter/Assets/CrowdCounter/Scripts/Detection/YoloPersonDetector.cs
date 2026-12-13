using System;
using System.Collections.Generic;
using UnityEngine;
#if CC_INFERENCE
using Unity.InferenceEngine;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// YOLO26n con Unity Inference Engine: devuelve las cajas de la clase "person" (COCO id 0).
    /// El mismo modelo y el mismo Worker sirven para la detección en vivo y para la captura.
    ///
    /// Entrada: letterbox a inputSize x inputSize, RGB 0..1, NCHW.
    /// </summary>
    public class YoloPersonDetector : PersonDetectorBase
    {
#if CC_INFERENCE
        [Tooltip("Modelo yolo26n.onnx importado por Inference Engine.")]
        public ModelAsset modelAsset;
#else
        [Tooltip("Instala com.unity.ai.inference para poder asignar el modelo.")]
        public UnityEngine.Object modelAsset;
#endif
        public string modelLabel = "yolo26n";
        public DetectorBackend backend = DetectorBackend.GPUCompute;
        [Tooltip("Debe coincidir con el imgsz usado al exportar el modelo.")]
        public int inputSize = 640;
        [Tooltip("Id de clase a contar. En COCO, 0 = person.")]
        public int personClassId = 0;
        [Tooltip("Mantener proporción con relleno (recomendado). Si no, se estira la imagen.")]
        public bool letterbox = true;
        [Tooltip("Capas ejecutadas por frame. 0 = todo el modelo en un frame (más rápido, puede dar tirones).")]
        public int layersPerFrame = 0;
        [Tooltip("Inferencias de calentamiento al arrancar.")]
        public int warmupRuns = 3;

        public override string ModelLabel => modelLabel;
        public override string DisplayName => "YOLO26n";
        public override bool HasModel => modelAsset != null;
        public override float EffectiveThreshold(AppConfig cfg) => cfg.confidenceThreshold;
        /// <summary>Lo que ve el modelo. Útil para depurar orientación y color.</summary>
        public Texture DebugInputTexture => inputRT;

        static readonly Color PadColor = new Color(0.447f, 0.447f, 0.447f, 1f);   // gris 114, como Ultralytics
        RenderTexture inputRT;

#if CC_INFERENCE
        Worker worker;
        Tensor<float> inputTensor;

        void Start()
        {
            if (modelAsset == null)
            {
                Debug.LogError("[CrowdCounter] YoloPersonDetector: falta asignar el modelo ONNX.");
                return;
            }
            try
            {
                var model = ModelLoader.Load(modelAsset);
                var type = backend == DetectorBackend.CPU ? BackendType.CPU : BackendType.GPUCompute;
                if (type == BackendType.GPUCompute && !SystemInfo.supportsComputeShaders)
                {
                    Debug.LogWarning("[CrowdCounter] Sin compute shaders: se usa CPU.");
                    type = BackendType.CPU;
                }
                BackendName = type.ToString();
                worker = new Worker(model, type);
                inputTensor = new Tensor<float>(new TensorShape(1, 3, inputSize, inputSize));
                inputRT = new RenderTexture(inputSize, inputSize, 0, RenderTextureFormat.ARGB32)
                {
                    name = "YOLO input",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                inputRT.Create();
                IsReady = true;
                Debug.Log($"[CrowdCounter] Modelo {modelAsset.name} cargado ({type}).");
                WarmUp();
            }
            catch (Exception e)
            {
                Debug.LogError($"[CrowdCounter] No se pudo cargar el modelo: {e}");
            }
        }

        /// <summary>
        /// Las primeras inferencias compilan kernels y suben pesos: son mucho más lentas.
        /// Se ejecutan aquí para que no contaminen las medidas, y se anota la primera.
        /// </summary>
        async void WarmUp()
        {
            try
            {
                var dummy = new List<Detection>();
                for (int i = 0; i < Mathf.Max(1, warmupRuns); i++)
                {
                    bool ok = await Run(Texture2D.grayTexture, false, 0.9f, 0.5f, dummy, true);
                    if (this == null) return;
                    if (ok && i == 0) FirstInferenceMs = LastRun.totalMs;
                }
            }
            catch (Exception e) { Debug.LogWarning("[CrowdCounter] Calentamiento incompleto: " + e.Message); }
            finally { IsWarm = true; }
        }

        void OnDestroy()
        {
            IsReady = false;
            worker?.Dispose();
            inputTensor?.Dispose();
            if (inputRT != null) { inputRT.Release(); Destroy(inputRT); }
        }

        public override Awaitable<bool> DetectAsync(Texture source, bool flipY, AppConfig cfg, List<Detection> results)
        {
            return Run(source, flipY, cfg.confidenceThreshold, cfg.iouThreshold, results, false);
        }

        async Awaitable<bool> Run(Texture source, bool flipY,
            float confThreshold, float iouThreshold, List<Detection> results, bool warmup)
        {
            if (!IsReady || IsBusy || source == null) return false;
            if (!warmup && (!IsWarm || source.width <= 16)) return false;
            IsBusy = true;
            var run = DetectionRun.None;
            long t0 = StageTimer.Now, t = t0;
            try
            {
                LetterboxInfo lb = PrepareSquareInput(source, flipY, inputRT, inputSize, PadColor, letterbox);
                run.preprocessMs = StageTimer.Ms(t, StageTimer.Now); t = StageTimer.Now;

                TextureConverter.ToTensor(inputRT, inputTensor, new TextureTransform());
                run.toTensorMs = StageTimer.Ms(t, StageTimer.Now); t = StageTimer.Now;
                long tInfer = t;

                if (layersPerFrame > 0)
                {
                    var it = worker.ScheduleIterable(inputTensor);
                    int n = 0;
                    while (it.MoveNext())
                    {
                        if (++n % layersPerFrame == 0) await Awaitable.NextFrameAsync();
                        if (this == null || !IsReady) return false;
                    }
                }
                else
                {
                    worker.Schedule(inputTensor);
                }
                run.scheduleMs = StageTimer.Ms(t, StageTimer.Now);

                var output = worker.PeekOutput() as Tensor<float>;
                if (output == null) return false;
                // En GPU, Schedule solo encola: el tiempo real de inferencia termina con el readback.
                using (var cpu = await output.ReadbackAndCloneAsync())
                {
                    if (this == null || !IsReady) return false;
                    run.inferenceToReadbackMs = StageTimer.Ms(tInfer, StageTimer.Now); t = StageTimer.Now;

                    var shape = cpu.shape;
                    if (shape.rank != 3)
                    {
                        Debug.LogError($"[CrowdCounter] Salida inesperada del modelo: {shape}. " +
                                       "Se espera (1,300,6) o (1,84,8400).");
                        return false;
                    }
                    float[] data = cpu.DownloadToArray();
                    YoloDecoder.Decode(data, shape[1], shape[2], lb,
                        confThreshold, iouThreshold, personClassId, results);
                    run.decodeMs = StageTimer.Ms(t, StageTimer.Now);
                }
                run.rawCandidates = YoloDecoder.LastRawCandidates;
                run.accepted = results.Count;
                run.totalMs = StageTimer.Ms(t0, StageTimer.Now);
                LastRun = run;
                return true;
            }
            finally
            {
                IsBusy = false;
            }
        }
#else
        void Start()
        {
            Debug.LogError("[CrowdCounter] Falta el paquete com.unity.ai.inference (Inference Engine). " +
                           "Instálalo y ejecuta CrowdCounter > Sincronizar defines.");
        }

        public override async Awaitable<bool> DetectAsync(Texture source, bool flipY, AppConfig cfg, List<Detection> results)
        {
            await Awaitable.NextFrameAsync();
            return false;
        }
#endif
    }
}

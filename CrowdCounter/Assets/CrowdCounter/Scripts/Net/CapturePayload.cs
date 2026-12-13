using System;
using System.Collections.Generic;
using UnityEngine;

namespace CrowdCounter
{
    /// <summary>
    /// Lo que se envía con una captura (contrato schemaVersion 3.0).
    ///
    ///   imageBase64            imagen primaria, tal como salió de la cámara
    ///   processedImageBase64   imagen tras el pipeline de realce de contraste
    ///   model                  modelo seleccionado, con prefijo: "SI-yolo26n", "RE-edgesam"…
    ///   detections             resultado: el modelo seleccionado sobre la imagen preprocesada
    ///   baseline               mismo modelo sobre la imagen primaria (comparación)
    ///   preprocessing          parámetros, gamma aplicada y estadísticos antes/después
    ///   metrics                tiempos, memoria y CPU, medidos en la propia aplicación
    ///   groundTruth            valor real observado
    ///
    /// El error entre lo detectado y el valor real lo calcula el servidor.
    /// Los valores no disponibles se omiten: nunca se envían como 0.
    /// </summary>
    public class CaptureRecord
    {
        public const string SchemaVersion = "3.0";

        public string captureId = Guid.NewGuid().ToString("N");
        public string timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        public AppConfig cfg;
        public string backendName, environmentKind;
        /// <summary>Modelo usado, con el prefijo de entorno: "SI-" simulación, "RE-" uso real.</summary>
        public string modelLabel;
        public float confidenceThreshold;

        public int imageWidth, imageHeight;
        public byte[] rawImage, processedImage;          // ya codificadas (JPEG o PNG)

        public List<Detection> detections = new List<Detection>();
        public bool hasBaseline;
        public List<Detection> baselineDetections = new List<Detection>();
        public PreprocessReport preprocess = new PreprocessReport();

        // ---- métricas internas
        public double pipelineMs = double.NaN;       // pipeline de preproceso de imagen
        public double modelMs = double.NaN;          // ejecución del modelo (hasta tener la salida)
        public double detectionMs = double.NaN;      // llamada completa al detector (entrada + modelo + decodificación)
        public double totalMs = double.NaN;          // desde la captura hasta la entrega del resultado
        public double baselineModelMs = double.NaN;  // modelo sobre la imagen primaria (fuera de totalMs)
        public long memoryUsedBytes = -1, memoryTotalBytes = -1;
        public double cpuUsedPct = double.NaN;       // % de la capacidad total (todos los núcleos)
        public int cpuCores;

        public int groundTruth = -1;                 // -1 = sin dato
        public string groundTruthMethod = "none";

        static void WriteDetections(JsonBuilder j, string name, List<Detection> list)
        {
            j.BeginArray(name);
            foreach (var d in list)
            {
                j.BeginObject().Add("x", d.x, 4).Add("y", d.y, 4).Add("w", d.w, 4).Add("h", d.h, 4)
                 .Add("confidence", d.confidence, 4).EndObject();
            }
            j.EndArray();
        }

        static void WriteStats(JsonBuilder j, string name, ImageStats s)
        {
            j.BeginObject(name).Add("mean", s.mean, 2).Add("std", s.std, 2).Add("p1", s.p1, 0).Add("p99", s.p99, 0)
             .Add("dynamicRange", s.DynamicRange, 0).Add("entropy", s.entropy, 3)
             .Add("darkFraction", s.darkFraction, 4).Add("brightFraction", s.brightFraction, 4).EndObject();
        }

        public string ToJson()
        {
            var j = new JsonBuilder();
            j.BeginObject()
             .Add("schemaVersion", SchemaVersion)
             .Add("captureId", captureId).Add("deviceId", cfg.deviceId).Add("timestamp", timestamp)
             .Add("model", modelLabel)
             .Add("confidenceThreshold", confidenceThreshold, 3)
             .Add("imageWidth", (long)imageWidth).Add("imageHeight", (long)imageHeight)
             .Add("personCount", (long)detections.Count);
            WriteDetections(j, "detections", detections);

            if (hasBaseline)
            {
                j.BeginObject("baseline").Add("personCount", (long)baselineDetections.Count);
                WriteDetections(j, "detections", baselineDetections);
                j.EndObject();
            }

            var p = preprocess;
            j.BeginObject("preprocessing").Add("applied", p.applied).Add("pipelineId", p.pipelineId)
             .Add("engine", p.engine).Add("note", p.note);
            if (p.applied)
            {
                var s = p.settings;
                j.Add("gamma", p.gamma, 4);
                j.BeginObject("params").Add("denoise", s.denoise).Add("bilateralDiameter", (long)s.bilateralDiameter)
                 .Add("bilateralSigmaColor", s.bilateralSigmaColor, 2).Add("bilateralSigmaSpace", s.bilateralSigmaSpace, 2)
                 .Add("gammaTargetMean", s.gammaTargetMean, 3).Add("gammaMin", s.gammaMin, 3).Add("gammaMax", s.gammaMax, 3)
                 .Add("gammaDeadZone", s.gammaDeadZone, 3)
                 .Add("claheClipLimit", s.claheClipLimit, 2).Add("claheTiles", (long)s.claheTiles)
                 .Add("sharpen", s.sharpen).Add("unsharpSigma", s.unsharpSigma, 2).Add("unsharpAmount", s.unsharpAmount, 2)
                 .EndObject();
                WriteStats(j, "inputStats", p.input);
                WriteStats(j, "outputStats", p.output);
            }
            j.EndObject();

            j.BeginObject("metrics")
             .Add("pipelineMs", pipelineMs).Add("modelMs", modelMs).Add("detectionMs", detectionMs)
             .Add("totalMs", totalMs).Add("baselineModelMs", baselineModelMs);
            if (memoryUsedBytes > 0) j.Add("memoryUsedBytes", memoryUsedBytes);
            if (memoryTotalBytes > 0) j.Add("memoryTotalBytes", memoryTotalBytes);
            if (memoryUsedBytes > 0 && memoryTotalBytes > 0)
                j.Add("memoryUsedPct", 100.0 * memoryUsedBytes / memoryTotalBytes, 2);
            j.Add("cpuUsedPct", cpuUsedPct, 2).Add("cpuCores", (long)cpuCores).EndObject();

            j.BeginObject("environment").Add("kind", environmentKind)
             .Add("platform", Application.platform.ToString()).Add("deviceModel", SystemInfo.deviceModel)
             .Add("unity", Application.unityVersion).Add("backend", backendName).EndObject();

            j.BeginObject("groundTruth").Add("method", groundTruthMethod);
            if (groundTruth >= 0) j.Add("value", (long)groundTruth);
            j.EndObject();

            j.Add("imageFormat", cfg.imageFormat == "png" ? "png" : "jpeg")
             .Add("imageBase64", Convert.ToBase64String(rawImage));
            if (processedImage != null) j.Add("processedImageBase64", Convert.ToBase64String(processedImage));
            j.EndObject();
            return j.ToString();
        }
    }
}

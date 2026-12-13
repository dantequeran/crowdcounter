using System;
using UnityEngine;

namespace CrowdCounter
{
    public enum CameraSourceKind { Auto, VitureRgb, WebCam, SceneCamera }

    /// <summary>
    /// Todos los parámetros de la aplicación. La llamada a AWS está completamente
    /// parametrizada aquí: se puede editar en el asset por defecto (Resources),
    /// desde el panel de configuración del HUD, o con un JSON en persistentDataPath.
    /// </summary>
    [Serializable]
    public class AppConfig
    {
        [Header("AWS API Gateway")]
        [Tooltip("URL base del stage, sin barra final. Ej.: https://abc123.execute-api.eu-west-1.amazonaws.com/prod")]
        public string apiBaseUrl = "https://REEMPLAZAR.execute-api.eu-west-1.amazonaws.com/prod";
        [Tooltip("Ruta del recurso que recibe las capturas (POST) y las lista (GET).")]
        public string capturePath = "/captures";
        [Tooltip("API key del usage plan de API Gateway.")]
        public string apiKey = "";
        public string apiKeyHeader = "x-api-key";
        [Tooltip("Identificador de estas gafas. Solo letras, números, guion y guion bajo.")]
        public string deviceId = "viture-ultra-01";
        [Range(3, 60)] public int timeoutSeconds = 15;
        [Range(0, 5)] public int maxRetries = 2;

        [Header("Captura")]
        [Tooltip("La imagen enviada se reduce a este ancho máximo (px).")]
        public int maxImageWidth = 1280;
        [Range(30, 100)] public int jpegQuality = 90;

        [Tooltip("jpeg o png. PNG no tiene pérdidas (reproducibilidad exacta) pero pesa mucho más: baja maxImageWidth a 960.")]
        public string imageFormat = "jpeg";

        [Header("Análisis de la captura (prueba científica)")]
        [Tooltip("Aplicar el pipeline de realce de contraste antes de detectar sobre la captura.")]
        public bool enablePreprocessing = true;
        [Tooltip("Detectar también sobre la imagen original, para comparar con y sin preproceso.")]
        public bool runBaselineOnCapture = true;
        [Tooltip("Pedir al usuario el número real de personas antes de enviar.")]
        public bool askGroundTruth = true;
        [Tooltip("Simulación: tomar el valor real de los cuadros que encuadra la cámara, sin preguntar.")]
        public bool simAutoGroundTruth = true;
        public ContrastSettings contrast = new ContrastSettings();

        [Header("Detección (YOLO26)")]
        [Tooltip("Modelo seleccionado al arrancar: yolo26n o edgesam. Se cambia en el HUD.")]
        public string defaultModel = "yolo26n";
        [Range(0.05f, 0.95f)] public float confidenceThreshold = 0.35f;
        [Tooltip("Solo se usa si el modelo se exportó con end2end=False (salida clásica con NMS).")]
        [Range(0.1f, 0.9f)] public float iouThreshold = 0.45f;
        [Tooltip("Tiempo mínimo entre inferencias en vivo (ms). Súbelo si baja el framerate.")]
        public int inferenceIntervalMs = 100;

        [Header("Cámara")]
        public CameraSourceKind cameraSource = CameraSourceKind.Auto;
        public int cameraWidth = 1280;
        public int cameraHeight = 720;

        public string CaptureUrl
        {
            get
            {
                string b = (apiBaseUrl ?? "").Trim().TrimEnd('/');
                string p = (capturePath ?? "").Trim();
                if (p.Length > 0 && p[0] != '/') p = "/" + p;
                return b + p;
            }
        }

        public bool HasValidEndpoint =>
            !string.IsNullOrWhiteSpace(apiBaseUrl) &&
            apiBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !apiBaseUrl.Contains("REEMPLAZAR");

        public AppConfig Clone() => JsonUtility.FromJson<AppConfig>(JsonUtility.ToJson(this));
    }
}

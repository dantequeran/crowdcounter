using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking;

namespace CrowdCounter
{
    public struct ApiResult
    {
        public bool ok;
        public long status;
        public string body;
        public string error;
        /// <summary>Duración del último intento, en milisegundos.</summary>
        public double elapsedMs;
    }

    /// <summary>
    /// Cliente HTTP del API Gateway. URL, ruta, cabecera y API key salen de AppConfig.
    /// Reintenta ante errores de red, 429 y 5xx; nunca ante 4xx.
    /// </summary>
    public static class ApiGatewayClient
    {
        public static Awaitable<ApiResult> SendCaptureAsync(string json, AppConfig cfg, CancellationToken token)
        {
            return SendAsync("POST", cfg.CaptureUrl, json, cfg, cfg.maxRetries, token);
        }

        /// <summary>GET /export del día de hoy: comprueba URL y API key sin enviar ninguna captura.</summary>
        public static Awaitable<ApiResult> TestAsync(AppConfig cfg, CancellationToken token)
        {
            string today = System.DateTime.UtcNow.ToString("yyyy-MM-dd");
            string url = (cfg.apiBaseUrl ?? "").Trim().TrimEnd('/') + "/export?from=" + today + "&to=" + today;
            return SendAsync("GET", url, null, cfg, 0, token);
        }

        static async Awaitable<ApiResult> SendAsync(string method, string url, string json,
            AppConfig cfg, int retries, CancellationToken token)
        {
            if (!cfg.HasValidEndpoint)
                return new ApiResult { ok = false, error = "URL del API Gateway sin configurar (debe ser https)" };

            ApiResult last = default;
            for (int attempt = 0; attempt <= retries; attempt++)
            {
                if (attempt > 0) await Awaitable.WaitForSecondsAsync(0.6f * attempt, token);

                using (var req = new UnityWebRequest(url, method))
                {
                    if (json != null)
                    {
                        req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
                        req.SetRequestHeader("Content-Type", "application/json");
                    }
                    req.downloadHandler = new DownloadHandlerBuffer();
                    if (!string.IsNullOrEmpty(cfg.apiKey))
                        req.SetRequestHeader(string.IsNullOrEmpty(cfg.apiKeyHeader) ? "x-api-key" : cfg.apiKeyHeader, cfg.apiKey);
                    req.timeout = Mathf.Max(3, cfg.timeoutSeconds);

                    long sent = StageTimer.Now;
                    var op = req.SendWebRequest();
                    while (!op.isDone) await Awaitable.NextFrameAsync(token);

                    last = new ApiResult
                    {
                        ok = req.result == UnityWebRequest.Result.Success,
                        status = req.responseCode,
                        body = req.downloadHandler != null ? req.downloadHandler.text : null,
                        error = req.result == UnityWebRequest.Result.Success ? null : Describe(req),
                        elapsedMs = StageTimer.Ms(sent, StageTimer.Now)
                    };

                    if (last.ok) return last;
                    bool retryable = req.result == UnityWebRequest.Result.ConnectionError ||
                                     req.responseCode == 429 || req.responseCode >= 500;
                    if (!retryable) return last;
                    Debug.LogWarning($"[CrowdCounter] Intento {attempt + 1} fallido: {last.error}");
                }
            }
            return last;
        }

        static string Describe(UnityWebRequest req)
        {
            switch (req.responseCode)
            {
                case 0: return "Sin conexión: " + req.error;
                case 403: return "403: API key incorrecta o ausente";
                case 404: return "404: ruta no encontrada, revisa URL y ruta";
                case 413: return "413: imagen demasiado grande";
                case 422: return "422: la imagen no coincide con su huella SHA-256";
                case 429: return "429: límite de peticiones superado";
                default: return $"HTTP {req.responseCode}: {req.error}";
            }
        }
    }
}

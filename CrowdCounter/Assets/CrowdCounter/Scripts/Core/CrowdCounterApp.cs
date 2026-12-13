using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// Orquesta los dos procesos de detección. Ambos usan el modelo seleccionado en el HUD
    /// (YOLO26n por defecto, o EdgeSAM):
    ///
    ///  1. EN VIVO: cámara -> modelo -> cajas verdes + contador. Sin preproceso de imagen.
    ///
    ///  2. CAPTURA: al pulsar el botón se congela el frame de ese instante y se analiza:
    ///       a) pipeline de realce de contraste (C# propio, sin dependencias)
    ///       b) modelo sobre la imagen preprocesada -> resultado
    ///          (aquí termina la medida de tiempo total, memoria y CPU)
    ///       c) mismo modelo sobre la imagen primaria, como referencia de comparación
    ///       d) valor real: de la simulación, o indicado por el usuario
    ///       e) se envían las dos imágenes, los dos resultados y las métricas
    ///
    /// El modelo se envía con prefijo de entorno: "SI-" desde la escena de simulación y
    /// "RE-" desde la escena de uso real (por ejemplo "SI-yolo26n", "RE-edgesam").
    /// </summary>
    public class CrowdCounterApp : MonoBehaviour
    {
        public CameraRig cameraRig;
        [Tooltip("Contadores disponibles, en el orden del selector del HUD. El primero es YOLO26n.")]
        public PersonDetectorBase[] detectors;
        public HudController hud;

#if ENABLE_INPUT_SYSTEM
        [Tooltip("Opcional: acción del Input System que dispara la captura (gesto, botón del neckband…).")]
        public InputActionReference captureAction;
#endif
        [Tooltip("Barra espaciadora = capturar (útil en la simulación del Editor).")]
        public bool spaceKeyCaptures = true;
        [Tooltip("Segundos que el resultado permanece en pantalla tras enviar.")]
        public float holdCapturedFrameSeconds = 1.5f;

        readonly List<Detection> live = new List<Detection>();
        IImagePreprocessor preprocessor;
        ProcessMetrics process;
        bool capturing, cameraWarned;
        float nextInference, nextCameraLabel;
        int selected;
        string[] modelNames = new string[0];

        /// <summary>Contador seleccionado: sobre él actúan el vivo y la captura.</summary>
        PersonDetectorBase Current => detectors != null && selected < detectors.Length ? detectors[selected] : null;
        string ModelPrefix => cameraRig != null && cameraRig.simulation ? "SI-" : "RE-";

        IEnumerator Start()
        {
            var cfg = ConfigStore.Current;
            hud.CaptureRequested += CaptureAndSend;
            hud.ModelRequested += SelectModel;
            hud.SetStatus("Iniciando cámara…");

            // Modelos disponibles; por defecto YOLO26n
            if (detectors == null) detectors = new PersonDetectorBase[0];
            modelNames = new string[detectors.Length];
            for (int i = 0; i < detectors.Length; i++)
            {
                modelNames[i] = detectors[i].DisplayName;
                if (string.Equals(detectors[i].ModelLabel, cfg.defaultModel, StringComparison.OrdinalIgnoreCase) && detectors[i].HasModel)
                    selected = i;
            }
            hud.SetModels(modelNames, selected);
            if (Current != null) Current.Activate();

            process = new ProcessMetrics();
            preprocessor = ImagePreprocessorFactory.Create();

            yield return CameraPermission.Request();
            cameraRig.StartCamera(cfg);
            hud.Bind(cameraRig.Active);

#if ENABLE_INPUT_SYSTEM
            if (captureAction != null && captureAction.action != null)
            {
                captureAction.action.Enable();
                captureAction.action.performed += OnCaptureAction;
            }
#endif
            // Espera a la primera imagen. La carga del modelo puede bloquear un frame varios segundos:
            // por eso cada frame cuenta como mucho 0,25 s y se exige un mínimo de frames.
            float t = 0f;
            int frames = 0;
            while (cameraRig.Active != null && !cameraRig.Active.IsReady && (t < 8f || frames < 60))
            {
                t += Mathf.Min(Time.unscaledDeltaTime, 0.25f);
                frames++;
                yield return null;
            }
            if (cameraRig.Active == null || !cameraRig.Active.IsReady)
            {
                cameraWarned = true;
                hud.SetStatus(cameraRig.simulation
                    ? "Sin imagen de la cámara de simulación. Revisa la consola."
                    : "Sin imagen de cámara. Revisa permisos y el VitureRGBCameraManager.", true);
            }
            else if (!cfg.HasValidEndpoint)
                hud.SetStatus("Configura la URL del API Gateway antes de enviar.", true);
            else if (!cfg.enablePreprocessing)
                hud.SetStatus("Listo, con el preproceso de contraste desactivado en la configuración.", true);
            else
                hud.SetStatus("Listo");

            LiveLoop();
        }

        void OnDestroy()
        {
            if (hud != null) { hud.CaptureRequested -= CaptureAndSend; hud.ModelRequested -= SelectModel; }
#if ENABLE_INPUT_SYSTEM
            if (captureAction != null && captureAction.action != null)
                captureAction.action.performed -= OnCaptureAction;
#endif
            if (cameraRig != null) cameraRig.StopCamera();
            process?.Dispose();
        }

#if ENABLE_INPUT_SYSTEM
        void OnCaptureAction(InputAction.CallbackContext _) => CaptureAndSend();
#endif

        /// <summary>Cambia el modelo sobre el que actúan el vivo y la captura.</summary>
        public void SelectModel(int index)
        {
            if (capturing || detectors == null || index < 0 || index >= detectors.Length || index == selected) return;
            var det = detectors[index];
            if (!det.HasModel)
            {
                hud.SetStatus($"{det.DisplayName} no está disponible: faltan sus ficheros de modelo en Models.", true);
                return;
            }
            selected = index;
            det.Activate();
            live.Clear();
            hud.SetDetections(live);
            hud.SetModels(modelNames, selected);
            hud.SetStatus(det.IsWarm ? $"Modelo: {det.DisplayName}" : $"Cargando {det.DisplayName}…");
            ShowReadyWhenWarm(det);
        }

        async void ShowReadyWhenWarm(PersonDetectorBase det)
        {
            try
            {
                var token = destroyCancellationToken;
                float waited = 0f;
                while (!det.IsWarm && det == Current && waited < 60f)
                {
                    await Awaitable.NextFrameAsync(token);
                    waited += Time.unscaledDeltaTime;
                }
                if (det != Current || capturing) return;
                if (det.IsWarm && det.IsReady) hud.SetStatus($"Modelo: {det.DisplayName}");
                else hud.SetStatus($"{det.DisplayName} no se pudo cargar. Revisa la consola.", true);
            }
            catch (OperationCanceledException) { }
        }

        void Update()
        {
            // Cámara en uso (el rótulo solo existe en la escena de simulación)
            if (Time.unscaledTime >= nextCameraLabel)
            {
                nextCameraLabel = Time.unscaledTime + 1f;
                var cam = cameraRig != null ? cameraRig.Active : null;
                hud.SetCameraLabel(cam != null ? "Cámara: " + cam.Description : "Cámara: ninguna");
                // Si la cámara tardó en arrancar, se retira el aviso en cuanto hay imagen
                if (cameraWarned && cam != null && cam.IsReady && !capturing)
                {
                    cameraWarned = false;
                    hud.SetStatus("Listo");
                }
            }

            if (!spaceKeyCaptures) return;
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame && !IsTyping()) CaptureAndSend();
#elif ENABLE_LEGACY_INPUT_MANAGER
            if (Input.GetKeyDown(KeyCode.Space) && !IsTyping()) CaptureAndSend();
#endif
        }

        bool IsTyping() => hud.settingsPanel != null && hud.settingsPanel.gameObject.activeSelf;

        /// <summary>Proceso 1: detección continua, sin preproceso, para el contador y las cajas en vivo.</summary>
        async void LiveLoop()
        {
            var token = destroyCancellationToken;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Awaitable.NextFrameAsync(token);
                    var src = cameraRig.Active;
                    var det = Current;
                    if (capturing || src == null || !src.IsReady || det == null || !det.IsReady) continue;
                    if (Time.unscaledTime < nextInference) continue;

                    var cfg = ConfigStore.Current;
                    nextInference = Time.unscaledTime + cfg.inferenceIntervalMs / 1000f;
                    try
                    {
                        var found = new List<Detection>();
                        bool ok = await det.DetectAsync(src.Texture, src.FlipVertical, cfg, found);
                        // Se descarta si entretanto se cambió de modelo o empezó una captura
                        if (ok && !capturing && this != null && det == Current)
                        {
                            live.Clear();
                            live.AddRange(found);
                            hud.SetDetections(live);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception e)
                    {
                        Debug.LogError($"[CrowdCounter] Error de inferencia: {e}");
                        await Awaitable.WaitForSecondsAsync(1f, token);
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        static byte[] Encode(Texture2D tex, AppConfig cfg)
        {
            return cfg.imageFormat == "png" ? tex.EncodeToPNG() : tex.EncodeToJPG(Mathf.Clamp(cfg.jpegQuality, 30, 100));
        }

        /// <summary>Proceso 2: captura de un instante, análisis con preproceso y envío.</summary>
        public async void CaptureAndSend()
        {
            if (capturing) return;
            var src = cameraRig != null ? cameraRig.Active : null;
            if (src == null || !src.IsReady) { hud.SetStatus("No hay imagen de cámara que capturar.", true); return; }
            var detector = Current;
            if (detector == null || !detector.IsReady || !detector.IsWarm)
            {
                hud.SetStatus((detector != null ? detector.DisplayName : "El modelo") + " todavía no está listo.", true);
                return;
            }

            var cfg = ConfigStore.Current;
            var token = destroyCancellationToken;
            capturing = true;
            hud.SetBusy(true);
            Texture2D raw = null, processed = null;
            var rec = new CaptureRecord
            {
                cfg = cfg, backendName = detector.BackendName,
                modelLabel = ModelPrefix + detector.ModelLabel,
                confidenceThreshold = detector.EffectiveThreshold(cfg),
                environmentKind = cameraRig.simulation ? "simulation" : "device",
                cpuCores = process.Cores
            };
            try
            {
                // ================= Proceso medido: de la captura a la entrega del resultado
                long t0 = StageTimer.Now;
                double cpu0 = process.CpuTimeMs();

                // 1. Congelar el frame de este instante (imagen primaria)
                raw = FrameGrabber.Grab(src.Texture, src.FlipVertical, cfg.maxImageWidth);
                rec.imageWidth = raw.width; rec.imageHeight = raw.height;
                // Simulación: valor real de lo encuadrado en este mismo instante
                int simRealCount = -1;
                var simSource = src as SceneCameraSource;
                if (simSource != null && cfg.simAutoGroundTruth)
                    simRealCount = SimPictureFrame.RealCountInView(simSource.captureCamera, out _);
                hud.ShowFrozenFrame(raw);
                hud.SetStatus("Analizando captura…");
                while (detector.IsBusy) await Awaitable.NextFrameAsync(token);

                // 2. Pipeline de realce de contraste
                Texture2D analysed = raw;
                if (!cfg.enablePreprocessing) rec.preprocess.note = "desactivado en la configuración";
                else if (preprocessor == null) rec.preprocess.note = "preprocesador no disponible";
                else
                {
                    try
                    {
                        processed = await preprocessor.ProcessAsync(raw, cfg.contrast, rec.preprocess);
                        analysed = processed;
                        rec.pipelineMs = rec.preprocess.totalMs;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception e)
                    {
                        rec.preprocess.applied = false;
                        rec.preprocess.note = "error: " + e.Message;
                        Debug.LogError($"[CrowdCounter] Fallo del preproceso: {e}");
                    }
                }
                if (this == null) return;

                // 3. Modelo seleccionado sobre la imagen preprocesada
                bool ok = await detector.DetectAsync(analysed, false, cfg, rec.detections);
                if (!ok) { hud.SetStatus("No se pudo analizar la captura.", true); return; }
                rec.modelMs = detector.LastRun.inferenceToReadbackMs;
                rec.detectionMs = detector.LastRun.totalMs;

                // 4. Entrega del resultado: fin de la medida
                hud.ShowFrozenFrame(analysed);
                hud.SetDetections(rec.detections);
                rec.totalMs = StageTimer.Ms(t0, StageTimer.Now);
                rec.cpuUsedPct = process.CpuUsedPct(cpu0, process.CpuTimeMs(), rec.totalMs);
                rec.memoryUsedBytes = process.MemoryUsedBytes;
                rec.memoryTotalBytes = process.MemoryTotalBytes;
                // ================= Fin del proceso medido

                // 5. Referencia: mismo modelo sobre la imagen primaria (no cuenta en totalMs)
                if (cfg.runBaselineOnCapture && processed != null)
                {
                    if (await detector.DetectAsync(raw, false, cfg, rec.baselineDetections))
                    {
                        rec.hasBaseline = true;
                        rec.baselineModelMs = detector.LastRun.inferenceToReadbackMs;
                    }
                }

                // 6. Valor real: conocido en la simulación, o indicado por el usuario
                if (simRealCount >= 0)
                {
                    rec.groundTruth = simRealCount;
                    rec.groundTruthMethod = "simulation";
                }
                // En las gafas (uso real) nunca se pregunta el valor real: la captura se envía sin él
                // (groundTruth.method = "none") y se puede completar después desde el dashboard.
                else if (cfg.askGroundTruth && cameraRig != null && cameraRig.simulation)
                {
                    hud.SetStatus(simSource != null && cfg.simAutoGroundTruth
                        ? "Hay cuadros cortados o sin recuento: indica cuántas personas ves."
                        : "Indica cuántas personas ves y pulsa Enviar.");
                    int gt = await hud.AskGroundTruthAsync(token);
                    if (gt >= 0) { rec.groundTruth = gt; rec.groundTruthMethod = "manual"; }
                }

                // 7. Envío de las dos imágenes, los resultados y las métricas
                rec.rawImage = Encode(raw, cfg);
                if (processed != null) rec.processedImage = Encode(processed, cfg);
                string json = rec.ToJson();
                hud.SetStatus($"Enviando {rec.detections.Count} personas ({json.Length / 1024} KB)…");

                var result = await ApiGatewayClient.SendCaptureAsync(json, cfg, token);
                if (result.ok)
                {
                    string err = rec.groundTruth >= 0 ? $", error {rec.detections.Count - rec.groundTruth:+0;-0;0}" : "";
                    string real = rec.groundTruth >= 0 ? $" de {rec.groundTruth}" : "";
                    hud.SetStatus($"Enviado ({rec.modelLabel}): {rec.detections.Count}{real} personas{err}. Total {rec.totalMs:0} ms");
                    if (holdCapturedFrameSeconds > 0f)
                        await Awaitable.WaitForSecondsAsync(holdCapturedFrameSeconds, token);
                }
                else
                {
                    hud.SetStatus("No enviado. " + result.error, true);
                    Debug.LogWarning($"[CrowdCounter] Envío fallido: {result.error} {result.body}");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                Debug.LogError($"[CrowdCounter] Error en la captura: {e}");
                if (this != null) hud.SetStatus("Error en la captura: " + e.Message, true);
            }
            finally
            {
                capturing = false;
                if (this != null)
                {
                    hud.ResumeLive();
                    hud.SetBusy(false);
                }
                if (raw != null) Destroy(raw);
                if (processed != null) Destroy(processed);
            }
        }
    }
}

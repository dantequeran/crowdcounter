using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.UI;

namespace CrowdCounter
{
    /// <summary>
    /// HUD: recuadro de captura a la izquierda (70 %) con la imagen y las cajas verdes;
    /// a la derecha, contador en vivo, selector de modelo, botón de captura y envío y,
    /// en la simulación, la cámara en uso.
    /// </summary>
    public class HudController : MonoBehaviour
    {
        [Header("Recuadro de captura (izquierda)")]
        public RawImage preview;
        public AspectRatioFitter previewFitter;
        public DetectionOverlay overlay;
        public Text noSignalText;
        [Tooltip("Opacidad de la imagen de cámara. En gafas ópticas, 0 deja ver el mundo real y solo pinta las cajas.")]
        [Range(0f, 1f)] public float previewOpacity = 1f;

        [Header("Panel derecho")]
        public Text counterText;
        public Text statusText;
        public Button captureButton;
        public Text captureButtonLabel;
        public Button settingsButton;
        public SettingsPanel settingsPanel;

        [Header("Selector de modelo")]
        public Button[] modelButtons;
        public Text[] modelButtonLabels;
        public Color modelSelectedColor = new Color(0f, 1f, 0.25f, 1f);
        public Color modelIdleColor = new Color(0.2f, 0.24f, 0.26f, 1f);

        [Header("Cámara en uso (simulación)")]
        public Text cameraText;

        [Header("Dato real observado")]
        public GameObject groundTruthPanel;
        public Text groundTruthValue;
        public Button gtMinus5, gtMinus1, gtPlus1, gtPlus5, gtSend, gtSkip;

        public string captureLabel = "CAPTURAR Y ENVIAR";
        public string busyLabel = "ENVIANDO…";

        public event Action CaptureRequested;
        /// <summary>El usuario pulsa un modelo del selector (índice del botón).</summary>
        public event Action<int> ModelRequested;

        CameraSourceBase source;
        Texture frozen;
        int gtValue;
        int gtState;            // 0 esperando, 1 enviar, 2 sin dato

        void Awake()
        {
            if (captureButton) captureButton.onClick.AddListener(() => CaptureRequested?.Invoke());
            if (settingsButton && settingsPanel) settingsButton.onClick.AddListener(settingsPanel.Toggle);
            if (counterText) counterText.text = "0";
            SetBusy(false);
            if (modelButtons != null)
            {
                for (int i = 0; i < modelButtons.Length; i++)
                {
                    int index = i;
                    if (modelButtons[i]) modelButtons[i].onClick.AddListener(() => ModelRequested?.Invoke(index));
                }
            }

            if (gtMinus5) gtMinus5.onClick.AddListener(() => StepGroundTruth(-5));
            if (gtMinus1) gtMinus1.onClick.AddListener(() => StepGroundTruth(-1));
            if (gtPlus1) gtPlus1.onClick.AddListener(() => StepGroundTruth(1));
            if (gtPlus5) gtPlus5.onClick.AddListener(() => StepGroundTruth(5));
            if (gtSend) gtSend.onClick.AddListener(() => gtState = 1);
            if (gtSkip) gtSkip.onClick.AddListener(() => gtState = 2);
            if (groundTruthPanel) groundTruthPanel.SetActive(false);
        }

        void StepGroundTruth(int delta)
        {
            gtValue = Mathf.Clamp(gtValue + delta, 0, 9999);
            if (groundTruthValue) groundTruthValue.text = gtValue.ToString();
        }

        /// <summary>
        /// Pide al usuario el número real de personas que observa. Devuelve -1 si elige "Sin dato".
        /// Empieza en 0 (no en lo detectado) para no condicionar la respuesta.
        /// </summary>
        public async Awaitable<int> AskGroundTruthAsync(CancellationToken token)
        {
            if (groundTruthPanel == null) return -1;
            gtValue = 0;
            gtState = 0;
            StepGroundTruth(0);
            groundTruthPanel.SetActive(true);
            try
            {
                while (gtState == 0) await Awaitable.NextFrameAsync(token);
            }
            finally
            {
                if (groundTruthPanel != null) groundTruthPanel.SetActive(false);
            }
            return gtState == 1 ? gtValue : -1;
        }

        public void Bind(CameraSourceBase cameraSource) => source = cameraSource;

        void LateUpdate()
        {
            bool settingsOpen = settingsPanel != null && settingsPanel.gameObject.activeSelf;
            Texture tex = frozen != null ? frozen : (source != null && source.IsReady ? source.Texture : null);
            bool flip = frozen == null && source != null && source.FlipVertical;
            bool show = tex != null && !settingsOpen;

            if (preview.texture != tex) preview.texture = tex;
            if (preview.enabled != show) preview.enabled = show;
            if (overlay.enabled != show) overlay.enabled = show;
            if (noSignalText) noSignalText.enabled = tex == null && !settingsOpen;

            if (tex != null)
            {
                float aspect = tex.width / (float)Mathf.Max(1, tex.height);
                if (Mathf.Abs(previewFitter.aspectRatio - aspect) > 0.001f) previewFitter.aspectRatio = aspect;
                preview.uvRect = flip ? new Rect(0f, 1f, 1f, -1f) : new Rect(0f, 0f, 1f, 1f);
                var c = preview.color;
                if (!Mathf.Approximately(c.a, previewOpacity)) { c.a = previewOpacity; preview.color = c; }
            }
        }

        /// <summary>Actualiza cajas verdes y contador.</summary>
        public void SetDetections(IReadOnlyList<Detection> detections)
        {
            overlay.SetDetections(detections);
            counterText.text = detections != null ? detections.Count.ToString() : "0";
        }

        /// <summary>Muestra el frame capturado mientras se analiza y se envía.</summary>
        public void ShowFrozenFrame(Texture frame) => frozen = frame;
        public void ResumeLive() => frozen = null;

        public void SetStatus(string message, bool isError = false)
        {
            if (!statusText) return;
            statusText.text = message;
            statusText.color = isError ? new Color(1f, 0.45f, 0.3f) : Color.white;
        }

        /// <summary>Rotula los botones del selector y marca el modelo activo.</summary>
        public void SetModels(IReadOnlyList<string> names, int selected)
        {
            if (modelButtons == null) return;
            for (int i = 0; i < modelButtons.Length; i++)
            {
                if (!modelButtons[i]) continue;
                bool exists = names != null && i < names.Count;
                modelButtons[i].gameObject.SetActive(exists);
                if (!exists) continue;
                bool on = i == selected;
                if (modelButtons[i].targetGraphic) modelButtons[i].targetGraphic.color = on ? modelSelectedColor : modelIdleColor;
                if (modelButtonLabels != null && i < modelButtonLabels.Length && modelButtonLabels[i])
                {
                    modelButtonLabels[i].text = names[i];
                    modelButtonLabels[i].color = on ? Color.black : Color.white;
                }
            }
        }

        /// <summary>Texto con la cámara en uso. Solo existe en la escena de simulación.</summary>
        public void SetCameraLabel(string description)
        {
            if (cameraText && cameraText.text != description) cameraText.text = description;
        }

        public void SetBusy(bool busy)
        {
            if (modelButtons != null)
                foreach (var b in modelButtons) if (b) b.interactable = !busy;
            if (captureButton) captureButton.interactable = !busy;
            if (captureButtonLabel) captureButtonLabel.text = busy ? busyLabel : captureLabel;
        }
    }
}

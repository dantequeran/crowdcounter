using UnityEngine;

namespace CrowdCounter
{
    /// <summary>
    /// Webcam del ordenador (simulación en el Editor) o cámara Android genérica.
    /// </summary>
    public class WebCamSource : CameraSourceBase
    {
        [Tooltip("Nombre (o parte del nombre) de la cámara. Vacío = la primera disponible.")]
        public string preferredDeviceName = "";

        WebCamTexture webcam;
        bool gotFrame;

        public override bool IsReady => webcam != null && webcam.isPlaying && gotFrame && webcam.width > 16;
        public override Texture Texture => webcam;
        public override bool FlipVertical => webcam != null && webcam.videoVerticallyMirrored;
        public override string Description => webcam != null ? $"Webcam: {webcam.deviceName}" : "Webcam";

        public override void StartSource(AppConfig cfg)
        {
            StopSource();
            var devices = WebCamTexture.devices;
            if (devices == null || devices.Length == 0)
            {
                Debug.LogWarning("[CrowdCounter] No hay ninguna cámara disponible.");
                return;
            }
            string device = devices[0].name;
            if (!string.IsNullOrEmpty(preferredDeviceName))
            {
                foreach (var d in devices)
                {
                    if (d.name.ToLowerInvariant().Contains(preferredDeviceName.ToLowerInvariant()))
                    {
                        device = d.name;
                        break;
                    }
                }
            }
            webcam = new WebCamTexture(device, cfg.cameraWidth, cfg.cameraHeight, 30);
            webcam.Play();
            gotFrame = false;
        }

        void Update()
        {
            if (webcam != null && !gotFrame && webcam.didUpdateThisFrame) gotFrame = true;
        }

        public override void StopSource()
        {
            if (webcam == null) return;
            webcam.Stop();
            Destroy(webcam);
            webcam = null;
            gotFrame = false;
        }

        void OnDestroy() => StopSource();
    }
}

using UnityEngine;
using UnityEngine.XR;

namespace CrowdCounter
{
    /// <summary>Elige qué cámara usar según la configuración, la escena y el dispositivo.</summary>
    public class CameraRig : MonoBehaviour
    {
        public WebCamSource webCam;
        public VitureRgbCameraSource viture;
        [Tooltip("Cámara virtual de la escena de simulación.")]
        public SceneCameraSource sceneCamera;
        [Tooltip("Escena de simulación: nunca se usa la cámara de las gafas.")]
        public bool simulation = false;

        public CameraSourceBase Active { get; private set; }

        public void StartCamera(AppConfig cfg)
        {
            StopCamera();
            var kind = cfg.cameraSource;
            if (simulation)
            {
                // Por defecto, la cámara virtual; la webcam solo si se pide expresamente
                if (kind != CameraSourceKind.WebCam || sceneCamera == null)
                    kind = sceneCamera != null ? CameraSourceKind.SceneCamera : CameraSourceKind.WebCam;
            }
            else if (kind == CameraSourceKind.Auto || kind == CameraSourceKind.SceneCamera)
            {
                bool onGlasses = XRSettings.isDeviceActive && VitureRgbCameraSource.IsSupported;
                kind = onGlasses ? CameraSourceKind.VitureRgb : CameraSourceKind.WebCam;
            }

            switch (kind)
            {
                case CameraSourceKind.VitureRgb: Active = viture; break;
                case CameraSourceKind.SceneCamera: Active = sceneCamera; break;
                default: Active = webCam; break;
            }
            if (Active == null)
            {
                Debug.LogError("[CrowdCounter] CameraRig sin origen de cámara asignado.");
                return;
            }
            Debug.Log($"[CrowdCounter] Cámara seleccionada: {kind}");
            Active.StartSource(cfg);
        }

        public void StopCamera()
        {
            if (Active != null) Active.StopSource();
            Active = null;
        }
    }
}

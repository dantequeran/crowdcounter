using UnityEngine;

namespace CrowdCounter
{
    /// <summary>
    /// Cámara RGB simulada: una cámara de la escena que renderiza el mundo 3D a una
    /// RenderTexture. Sustituye a la cámara de las gafas en la escena de simulación, de modo
    /// que el detector analiza lo que "ven" las gafas virtuales (los cuadros con personas).
    /// La cámara no debe renderizar la capa UI, o el HUD entraría en su propia imagen.
    /// </summary>
    public class SceneCameraSource : CameraSourceBase
    {
        public Camera captureCamera;

        RenderTexture target;
        int startFrame;

        public override Texture Texture => target;
        public override string Description => captureCamera != null && target != null
            ? $"{captureCamera.name} ({target.width}x{target.height})"
            : "Cámara de escena";
        public override bool IsReady =>
            target != null && target.IsCreated() && captureCamera != null && Time.frameCount > startFrame + 1;

        public override void StartSource(AppConfig cfg)
        {
            StopSource();
            if (captureCamera == null)
            {
                Debug.LogError("[CrowdCounter] SceneCameraSource: falta asignar la cámara de captura.");
                return;
            }
            target = new RenderTexture(Mathf.Max(320, cfg.cameraWidth), Mathf.Max(180, cfg.cameraHeight), 24,
                RenderTextureFormat.ARGB32) { name = "Sim RGB Camera" };
            target.Create();
            captureCamera.cullingMask &= ~(1 << 5);      // sin capa UI
            captureCamera.targetTexture = target;
            captureCamera.enabled = true;
            startFrame = Time.frameCount;
        }

        public override void StopSource()
        {
            if (captureCamera != null && captureCamera.targetTexture == target) captureCamera.targetTexture = null;
            if (target != null)
            {
                target.Release();
                Destroy(target);
                target = null;
            }
        }

        void OnDestroy() => StopSource();
    }
}

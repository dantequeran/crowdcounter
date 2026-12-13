using System;
using System.Reflection;
using UnityEngine;
#if CC_VITURE
using Viture.XR;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// Cámara RGB de las gafas VITURE (Luma Ultra) mediante el VITURE XR SDK.
    ///
    /// El SDK expone la imagen como RenderTexture a través del componente
    /// VitureRGBCameraManager (prefab / Building Block "RGB Camera"). Este script:
    ///   1. Arranca la cámara con VitureXR.Camera.RGB.Start() si nadie lo ha hecho.
    ///   2. Usa la textura asignada en "previewTexture"; si está vacía, busca en la
    ///      escena un VitureRGBCameraManager y toma su textura por reflexión.
    ///
    /// Si la localización automática no encuentra la textura (el nombre del miembro
    /// puede variar entre versiones del SDK), arrastra a "previewTexture" la
    /// RenderTexture que usa la demo "RGB Camera Demo" del SDK.
    /// </summary>
    public class VitureRgbCameraSource : CameraSourceBase
    {
        [Tooltip("RenderTexture de salida del VitureRGBCameraManager. Opcional si se localiza sola.")]
        public Texture previewTexture;
        public bool autoDiscoverManagerTexture = true;
        [Tooltip("Llamar a VitureXR.Camera.RGB.Start() si la cámara sigue inactiva tras esperar al manager.")]
        public bool startCameraIfInactive = true;
        [Tooltip("Actívalo si la vista previa sale boca abajo.")]
        public bool flipVertical = false;

        Texture discovered;
        bool started;
        bool startedByUs;
        float startTime;
        float nextDiscovery;

        Texture Current => previewTexture != null ? previewTexture : discovered;

        public override Texture Texture => Current;
        public override bool FlipVertical => flipVertical;
        public override string Description => "VITURE RGB";

        public override bool IsReady
        {
            get
            {
                var t = Current;
                if (!started || t == null || t.width <= 16) return false;
#if CC_VITURE
                return VitureXR.Camera.RGB.isActive;
#else
                return false;
#endif
            }
        }

        public static bool IsSupported
        {
            get
            {
#if CC_VITURE
                try { return VitureXR.Camera.RGB.isSupported; }
                catch (Exception) { return false; }
#else
                return false;
#endif
            }
        }

        public override void StartSource(AppConfig cfg)
        {
            started = true;
            startedByUs = false;
            startTime = Time.unscaledTime;
            nextDiscovery = 0f;
#if !CC_VITURE
            Debug.LogWarning("[CrowdCounter] VITURE XR SDK no detectado (falta el define CC_VITURE).");
#endif
        }

        void Update()
        {
            if (!started) return;

#if CC_VITURE
            // Damos 1 s al VitureRGBCameraManager para que arranque la cámara él mismo.
            if (startCameraIfInactive && !startedByUs && Time.unscaledTime - startTime > 1f &&
                !VitureXR.Camera.RGB.isActive)
            {
                startedByUs = true;
                if (VitureXR.Camera.RGB.isSupported)
                {
                    VitureXR.Camera.RGB.Start();
                    Debug.Log("[CrowdCounter] VitureXR.Camera.RGB.Start()");
                }
                else
                {
                    Debug.LogWarning("[CrowdCounter] Estas gafas no tienen cámara RGB accesible.");
                }
            }
#endif
            if (previewTexture == null && discovered == null && autoDiscoverManagerTexture &&
                Time.unscaledTime >= nextDiscovery)
            {
                nextDiscovery = Time.unscaledTime + 0.5f;
                discovered = DiscoverManagerTexture();
                if (discovered != null)
                    Debug.Log($"[CrowdCounter] Textura RGB localizada: {discovered.name} {discovered.width}x{discovered.height}");
            }
        }

        public override void StopSource()
        {
#if CC_VITURE
            if (startedByUs)
            {
                try { if (VitureXR.Camera.RGB.isActive) VitureXR.Camera.RGB.Stop(); }
                catch (Exception e) { Debug.LogWarning(e.Message); }
            }
#endif
            started = false;
            startedByUs = false;
            discovered = null;
        }

        void OnDestroy() => StopSource();

        /// <summary>
        /// Busca un componente llamado VitureRGBCameraManager y devuelve su primera
        /// propiedad o campo de tipo Texture con valor. Sin dependencia de compilación.
        /// </summary>
        static Texture DiscoverManagerTexture()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (var mb in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
            {
                if (mb == null) continue;
                var type = mb.GetType();
                if (type.Name != "VitureRGBCameraManager") continue;

                foreach (var p in type.GetProperties(flags))
                {
                    if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                    if (!typeof(Texture).IsAssignableFrom(p.PropertyType)) continue;
                    try { if (p.GetValue(mb) is Texture t && t != null) return t; }
                    catch (Exception) { /* siguiente */ }
                }
                foreach (var f in type.GetFields(flags))
                {
                    if (!typeof(Texture).IsAssignableFrom(f.FieldType)) continue;
                    if (f.GetValue(mb) is Texture t && t != null) return t;
                }
            }
            return null;
        }
    }
}

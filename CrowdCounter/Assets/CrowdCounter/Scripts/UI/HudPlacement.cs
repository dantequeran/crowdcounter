using UnityEngine;

namespace CrowdCounter
{
    /// <summary>
    /// Coloca el canvas (World Space) delante de la cámara y lo dimensiona para que ocupe
    /// "viewFill" del campo de visión. Como el recuadro de captura usa el 70 % izquierdo del
    /// canvas, ocupa ~70 % de lo que ve el usuario.
    ///
    ///  - HeadLocked:    pegado a la cabeza (simulación).
    ///  - LazyFollow:    sigue a la cabeza con retardo.
    ///  - WorldAnchored: se coloca una vez delante del usuario y queda fijo en el espacio,
    ///                   como una ventana; se puede arrastrar con el rayo y el pellizco
    ///                   (sin usar actualmente). Solo la imagen de la cámara sigue a
    ///                   la cabeza, porque es lo que ven las gafas.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class HudPlacement : MonoBehaviour
    {
        public enum Mode { HeadLocked, LazyFollow, WorldAnchored }

        public Camera targetCamera;
        public Mode mode = Mode.HeadLocked;
        [Tooltip("Distancia al usuario en metros.")]
        public float distance = 1.5f;
        [Range(0.3f, 1f)] public float viewFill = 0.96f;
        [Tooltip("Ancho de referencia del canvas en unidades de UI.")]
        public float referenceWidth = 1920f;
        [Tooltip("0 = usar el FOV vertical que informe la cámara (XR lo actualiza solo).")]
        public float overrideVerticalFov = 0f;
        [Tooltip("0 = usar el aspect de la cámara. Luma Ultra: 1.6 (1920x1200).")]
        public float overrideAspect = 0f;
        [Tooltip("Solo LazyFollow: velocidad de seguimiento.")]
        public float followSpeed = 6f;

        [Header("WorldAnchored")]
        [Tooltip("Segundos iniciales siguiendo a la cabeza, hasta que el seguimiento de las gafas es estable.")]
        public float anchorDelay = 1.5f;
        [Tooltip("Si el panel queda fuera de la vista más de este ángulo (grados)...")]
        public float recenterAngle = 75f;
        [Tooltip("...durante estos segundos, vuelve delante del usuario. 0 = nunca.")]
        public float recenterAfter = 3f;

        [Header("Ventana (HeadLocked): posición y tamaño elegidos por el usuario")]
        [Tooltip("Desplazamiento del panel respecto al centro de la vista, en metros.")]
        public Vector2 offset = Vector2.zero;
        [Tooltip("Colocación inicial respecto al centro de la vista, como fracción de media vista " +
                 "(0.1 en Y = un 10 % de media altura hacia arriba). Se usa si no hay posición guardada.")]
        public Vector2 startOffsetView = Vector2.zero;
        [Tooltip("Factor de tamaño sobre el calculado con viewFill.")]
        public float userScale = 1f;
        public Vector2 userScaleLimits = new Vector2(0.35f, 1.6f);
        [Tooltip("Recordar posición y tamaño entre ejecuciones.")]
        public bool rememberWindow = true;

        [Header("Profundidad según la mano (HeadLocked)")]
        [Tooltip("Separación entre la mano y el panel, en metros: el panel se sitúa justo detrás de la mano " +
                 "para que el láser sea muy corto. 0 = distancia fija.")]
        public float handGap = 0.20f;
        [Tooltip("Límites de la distancia del panel a los ojos cuando sigue a la mano.")]
        public Vector2 handDistanceLimits = new Vector2(0.25f, 1.0f);
        [Tooltip("La profundidad no se corrige mientras la mano no se aleje esto de su sitio (evita temblores).")]
        public float handDeadband = 0.04f;
        public float handFollowSpeed = 5f;

        /// <summary>Profundidad de la mano delante de la cámara, en metros (la escribe HandRayKeeper). Menor que 0 = sin mano.</summary>
        [System.NonSerialized] public float handDepth = -1f;
        float goalDistance = -1f, closerSince = -1f;
        [Tooltip("Separación mínima: por debajo, el panel se aparta al instante.")]
        public float handMinGap = 0.025f;
        [Tooltip("Segundos que la mano debe permanecer más cerca antes de que el panel se acerque.")]
        public float handApproachDelay = 1.2f;
        /// <summary>Hay un pellizco en curso (lo escribe HandRayKeeper).</summary>
        [System.NonSerialized] public bool handPinching;

        // v2: la posición se guarda como desplazamiento / distancia (no depende de la profundidad)
        // v3: nueva colocación inicial (más arriba); se descartan las posiciones guardadas antes
        const string PrefX = "cc.hud3.x", PrefY = "cc.hud3.y", PrefS = "cc.hud3.s";

        /// <summary>
        /// Lleva el panel a "handGap" por detrás de la mano. El tamaño aparente y la posición en la
        /// vista no cambian (se escalan con la distancia); solo cambia la profundidad.
        /// </summary>
        void FollowHandDepth()
        {
            if (handGap <= 0f || handDepth <= 0f || dragging) return;
            float target = Mathf.Clamp(handDepth + handGap, handDistanceLimits.x, handDistanceLimits.y);

            // La mano está a punto de atravesar el panel (al pellizcar, el origen del rayo avanza):
            // se aparta de inmediato; si el rayo naciera detrás del panel dejaría de tocarlo.
            if (distance < handDepth + handMinGap)
            {
                goalDistance = target;
                closerSince = -1f;
                SetDistance(target);
                return;
            }
            if (handPinching) { closerSince = -1f; return; }   // durante el pellizco el panel no se mueve

            if (goalDistance < 0f) goalDistance = target;
            else if (target > goalDistance + handDeadband) { goalDistance = target; closerSince = -1f; }
            else if (target < goalDistance - handDeadband)
            {
                // Acercarse solo si la mano lleva un rato más cerca (evita el vaivén tras cada pellizco)
                if (closerSince < 0f) closerSince = Time.unscaledTime;
                else if (Time.unscaledTime - closerSince >= handApproachDelay) { goalDistance = target; closerSince = -1f; }
            }
            else closerSince = -1f;

            if (Mathf.Abs(goalDistance - distance) < 0.002f) return;
            SetDistance(Mathf.Lerp(distance, goalDistance, 1f - Mathf.Exp(-handFollowSpeed * Time.unscaledDeltaTime)));
        }

        void SetDistance(float next)
        {
            offset *= next / Mathf.Max(0.01f, distance);
            distance = next;
            Resize();
        }
        /// <summary>Mitad del campo de visión, en metros, a la distancia del panel.</summary>
        public Vector2 ViewHalfSize
        {
            get
            {
                float vfov = overrideVerticalFov > 1f ? overrideVerticalFov : targetCamera.fieldOfView;
                float aspect = overrideAspect > 0.1f ? overrideAspect : targetCamera.aspect;
                float h = distance * Mathf.Tan(vfov * 0.5f * Mathf.Deg2Rad);
                return new Vector2(h * aspect, h);
            }
        }

        /// <summary>Mueve y escala el panel (lo usan los bordes y esquinas de HudWindowHandle).</summary>
        public void SetWindow(Vector2 newOffset, float newScale)
        {
            Vector2 half = ViewHalfSize;   // el centro del panel nunca sale de la vista
            offset = new Vector2(Mathf.Clamp(newOffset.x, -half.x, half.x), Mathf.Clamp(newOffset.y, -half.y, half.y));
            userScale = Mathf.Clamp(newScale, userScaleLimits.x, userScaleLimits.y);
            Resize();
        }

        public void SaveWindow()
        {
            if (!rememberWindow) return;
            PlayerPrefs.SetFloat(PrefX, offset.x / Mathf.Max(0.01f, distance));
            PlayerPrefs.SetFloat(PrefY, offset.y / Mathf.Max(0.01f, distance));
            PlayerPrefs.SetFloat(PrefS, userScale);
            PlayerPrefs.Save();
        }

        /// <summary>Lo activa el asa de arrastre mientras el usuario mueve el panel.</summary>
        [System.NonSerialized] public bool dragging;

        RectTransform rect;
        float startTime, outOfViewSince = -1f;
        bool anchored;

        void Start()
        {
            rect = (RectTransform)transform;
            if (targetCamera == null) targetCamera = Camera.main;
            if (targetCamera == null)
            {
                Debug.LogError("[CrowdCounter] HudPlacement: no hay cámara.");
                enabled = false;
                return;
            }
            startTime = Time.unscaledTime;
            if (rememberWindow && mode == Mode.HeadLocked && PlayerPrefs.HasKey(PrefS))
            {
                offset = new Vector2(PlayerPrefs.GetFloat(PrefX, 0f), PlayerPrefs.GetFloat(PrefY, 0f)) * distance;
                userScale = Mathf.Clamp(PlayerPrefs.GetFloat(PrefS, 1f), userScaleLimits.x, userScaleLimits.y);
            }
            else if (mode == Mode.HeadLocked && startOffsetView != Vector2.zero)
            {
                offset = Vector2.Scale(startOffsetView, ViewHalfSize);
            }
            if (mode == Mode.HeadLocked)
            {
                // Hijo de la cámara: sin latencia ni temblor respecto a la cabeza.
                transform.SetParent(targetCamera.transform, false);
                transform.localPosition = new Vector3(offset.x, offset.y, distance);
                transform.localRotation = Quaternion.identity;
            }
            else
            {
                PlaceInFront();
            }
            Resize();
        }

        void LateUpdate()
        {
            switch (mode)
            {
                case Mode.HeadLocked:
                    // El tamaño se fija tras el arranque: recalcularlo en cada fotograma con el FOV que
                    // informan las gafas hacía temblar el panel. Solo se rehace ante un cambio real.
                    if (Time.unscaledTime - startTime < anchorDelay || SizeChanged()) Resize();
                    FollowHandDepth();
                    var wanted = new Vector3(offset.x, offset.y, distance);
                    if (transform.localPosition != wanted) transform.localPosition = wanted;
                    if (transform.localRotation != Quaternion.identity) transform.localRotation = Quaternion.identity;
                    break;

                case Mode.LazyFollow:
                    Resize();
                    float k = 1f - Mathf.Exp(-followSpeed * Time.unscaledDeltaTime);
                    transform.position = Vector3.Lerp(transform.position, TargetPosition(), k);
                    transform.rotation = Quaternion.Slerp(transform.rotation, targetCamera.transform.rotation, k);
                    break;

                case Mode.WorldAnchored:
                    UpdateAnchored();
                    break;
            }
        }

        void UpdateAnchored()
        {
            if (!anchored)
            {
                // Hasta que el seguimiento arranca, la pose de la cámara no es fiable
                PlaceInFront();
                Resize();
                if (Time.unscaledTime - startTime >= anchorDelay)
                {
                    anchored = true;
                    Debug.Log("[CrowdCounter] HUD anclado en el espacio.");
                }
                return;
            }
            if (dragging || recenterAfter <= 0f) { outOfViewSince = -1f; return; }

            Vector3 toHud = transform.position - targetCamera.transform.position;
            bool outOfView = Vector3.Angle(targetCamera.transform.forward, toHud) > recenterAngle;
            if (!outOfView) { outOfViewSince = -1f; return; }
            if (outOfViewSince < 0f) outOfViewSince = Time.unscaledTime;
            else if (Time.unscaledTime - outOfViewSince >= recenterAfter)
            {
                outOfViewSince = -1f;
                Recenter();
            }
        }

        /// <summary>Vuelve a colocar el panel delante del usuario.</summary>
        public void Recenter()
        {
            if (targetCamera == null) return;
            PlaceInFront();
            Resize();
            Debug.Log("[CrowdCounter] HUD recolocado delante del usuario.");
        }

        void PlaceInFront()
        {
            Vector3 pos = TargetPosition();
            transform.SetPositionAndRotation(pos, FacingRotation(pos));
        }

        /// <summary>Orientación de un panel situado en "position" para que mire al usuario, sin inclinarse.</summary>
        public Quaternion FacingRotation(Vector3 position)
        {
            Vector3 dir = position - targetCamera.transform.position;
            if (dir.sqrMagnitude < 1e-6f) return targetCamera.transform.rotation;
            dir.Normalize();
            if (Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.98f) return Quaternion.LookRotation(dir, targetCamera.transform.up);
            return Quaternion.LookRotation(dir, Vector3.up);
        }

        Vector3 TargetPosition() => targetCamera.transform.position + targetCamera.transform.forward * distance;

        float sizedFov, sizedAspect;

        /// <summary>Cambio de óptica de más del 5 % respecto al último dimensionado.</summary>
        bool SizeChanged()
        {
            float vfov = overrideVerticalFov > 1f ? overrideVerticalFov : targetCamera.fieldOfView;
            float aspect = overrideAspect > 0.1f ? overrideAspect : targetCamera.aspect;
            return Mathf.Abs(vfov - sizedFov) > sizedFov * 0.05f || Mathf.Abs(aspect - sizedAspect) > sizedAspect * 0.05f;
        }

        void Resize()
        {
            float vfov = overrideVerticalFov > 1f ? overrideVerticalFov : targetCamera.fieldOfView;
            float aspect = overrideAspect > 0.1f ? overrideAspect : targetCamera.aspect;
            sizedFov = vfov; sizedAspect = aspect;
            float worldH = 2f * distance * Mathf.Tan(vfov * 0.5f * Mathf.Deg2Rad) * viewFill;
            float worldW = worldH * aspect;

            var size = new Vector2(referenceWidth, referenceWidth / aspect);
            if ((rect.sizeDelta - size).sqrMagnitude > 0.25f) rect.sizeDelta = size;

            // Escala respecto al padre (la cámara, o el mundo si no está pegado a la cabeza).
            float s = worldW / referenceWidth * (mode == Mode.HeadLocked ? userScale : 1f);
            Vector3 parentScale = transform.parent != null ? transform.parent.lossyScale : Vector3.one;
            var target = new Vector3(s / Mathf.Max(1e-5f, parentScale.x), s / Mathf.Max(1e-5f, parentScale.y), s / Mathf.Max(1e-5f, parentScale.z));
            if ((transform.localScale - target).sqrMagnitude > 1e-12f) transform.localScale = target;
        }
    }
}

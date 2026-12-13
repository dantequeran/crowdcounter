using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
#if CC_XRI
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;
#endif

namespace CrowdCounter
{
    /// <summary>Un borde (mover) o una esquina (redimensionar) del HUD.</summary>
    public class HudWindowHandle : MonoBehaviour,
        IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerEnterHandler, IPointerExitHandler
    {
        public HudPlacement placement;
        public bool resize;
        public Graphic graphic;
        public Color idleColor, activeColor;

        bool dragging, hovering, useMouse;
        Vector2 startPoint, startOffset;
        float startScale, startRadius;
#if CC_XRI
        NearFarInteractor interactor;
#endif

        public void OnPointerEnter(PointerEventData e) { hovering = true; Paint(); }
        public void OnPointerExit(PointerEventData e) { hovering = false; Paint(); }
        public void OnDrag(PointerEventData e) { }   // necesario para que el sistema inicie el arrastre

        public void OnBeginDrag(PointerEventData e)
        {
            if (placement == null || placement.targetCamera == null) return;
            useMouse = true;
#if CC_XRI
            interactor = null;
            if (e is TrackedDeviceEventData tracked && tracked.interactor is NearFarInteractor nf)
            {
                interactor = nf;
                useMouse = false;
            }
#endif
            if (!TryGetPoint(out startPoint)) return;
            startOffset = placement.offset;
            startScale = placement.userScale;
            startRadius = Mathf.Max(0.02f, (startPoint - startOffset).magnitude);
            dragging = true;
            placement.dragging = true;
            Paint();
        }

        public void OnEndDrag(PointerEventData e) => StopDrag();
        void OnDisable() { hovering = false; StopDrag(); }

        void StopDrag()
        {
            if (!dragging) return;
            dragging = false;
            if (placement != null) { placement.dragging = false; placement.SaveWindow(); }
            Paint();
        }

        void LateUpdate()
        {
            if (!dragging) return;
            if (!TryGetPoint(out Vector2 p)) { StopDrag(); return; }
            if (resize)
            {
                // La esquina sigue al puntero: el tamaño crece con la distancia al centro del panel
                float radius = (p - startOffset).magnitude;
                placement.SetWindow(startOffset, startScale * radius / startRadius);
            }
            else
            {
                placement.SetWindow(startOffset + (p - startPoint), startScale);
            }
        }

        void Paint()
        {
            if (graphic != null) graphic.color = dragging || hovering ? activeColor : idleColor;
        }

        /// <summary>Punto al que apunta el rayo sobre el plano del panel, en metros respecto al centro de la vista.</summary>
        bool TryGetPoint(out Vector2 point)
        {
            point = default;
            Transform cam = placement.targetCamera.transform;
            Ray ray;
#if CC_XRI
            if (!useMouse)
            {
                if (interactor == null || !interactor.isActiveAndEnabled) return false;
                if (!interactor.TryGetUIModel(out TrackedDeviceModel model)) return false;
                ray = new Ray(model.position, model.orientation * Vector3.forward);
            }
            else
#endif
            {
#if ENABLE_INPUT_SYSTEM
                if (Mouse.current == null) return false;
                Vector2 m = Mouse.current.position.ReadValue();
                ray = placement.targetCamera.ScreenPointToRay(new Vector3(m.x, m.y, 0f));
#else
                ray = placement.targetCamera.ScreenPointToRay(Input.mousePosition);
#endif
            }
            Vector3 o = cam.InverseTransformPoint(ray.origin);
            Vector3 d = cam.InverseTransformDirection(ray.direction);
            if (d.z < 1e-4f) return false;
            float t = (placement.distance - o.z) / d.z;
            if (t <= 0f) return false;
            Vector3 hit = o + d * t;
            point = new Vector2(hit.x, hit.y);
            return true;
        }
    }
}

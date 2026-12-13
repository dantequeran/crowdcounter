using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
#if CC_XRI
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// Permite mover el HUD anclado como una ventana: se apunta con el rayo a una zona libre
    /// del panel (fuera de los botones), se pellizca y se arrastra; al soltar queda fijo.
    /// El panel se mantiene a la distancia a la que se agarró y siempre mirando al usuario.
    /// En el Editor funciona igual con el ratón.
    /// </summary>
    public class HudDragHandle : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        public HudPlacement placement;
        [Tooltip("Suavizado del movimiento (mayor = sigue más rápido a la mano).")]
        public float smoothing = 14f;
        public Vector2 distanceLimits = new Vector2(0.6f, 4f);

        Transform panel;
        Camera eventCamera;
        bool dragging, useMouse;
        float grabDistance;
        Vector3 grabLocal;
#if CC_XRI
        NearFarInteractor interactor;
#endif

        void Awake()
        {
            if (placement == null) placement = GetComponentInParent<HudPlacement>();
        }

        public void OnBeginDrag(PointerEventData e)
        {
            if (placement == null || placement.mode != HudPlacement.Mode.WorldAnchored) return;
            panel = placement.transform;
            eventCamera = placement.targetCamera;
            useMouse = true;
#if CC_XRI
            interactor = null;
            if (e is TrackedDeviceEventData tracked && tracked.interactor is NearFarInteractor nf)
            {
                interactor = nf;
                useMouse = false;
            }
#endif
            if (!TryGetRay(out Ray ray)) return;
            Vector3 hit = e.pointerPressRaycast.gameObject != null ? e.pointerPressRaycast.worldPosition
                                                                    : e.pointerCurrentRaycast.worldPosition;
            grabDistance = Mathf.Clamp(Vector3.Distance(ray.origin, hit), distanceLimits.x, distanceLimits.y);
            grabLocal = panel.InverseTransformPoint(hit);
            dragging = true;
            placement.dragging = true;
        }

        public void OnDrag(PointerEventData e) { }   // necesario para que el sistema inicie el arrastre

        public void OnEndDrag(PointerEventData e) => StopDrag();

        void OnDisable() => StopDrag();

        void StopDrag()
        {
            if (!dragging) return;
            dragging = false;
            if (placement != null) placement.dragging = false;
        }

        void LateUpdate()
        {
            if (!dragging) return;
            if (!TryGetRay(out Ray ray)) { StopDrag(); return; }

            Vector3 grabTarget = ray.origin + ray.direction * grabDistance;
            // Primero la orientación (mirando al usuario), después se lleva el punto agarrado bajo el rayo
            Quaternion rot = placement.FacingRotation(grabTarget);
            Vector3 pos = panel.position + (grabTarget - (panel.position + rot * Vector3.Scale(grabLocal, panel.lossyScale)));

            float k = 1f - Mathf.Exp(-smoothing * Time.unscaledDeltaTime);
            panel.SetPositionAndRotation(Vector3.Lerp(panel.position, pos, k), Quaternion.Slerp(panel.rotation, rot, k));
        }

        bool TryGetRay(out Ray ray)
        {
            ray = default;
#if CC_XRI
            if (!useMouse)
            {
                if (interactor == null || !interactor.isActiveAndEnabled) return false;
                if (!interactor.TryGetUIModel(out TrackedDeviceModel model)) return false;
                ray = new Ray(model.position, model.orientation * Vector3.forward);
                return true;
            }
#endif
            if (eventCamera == null) return false;
#if ENABLE_INPUT_SYSTEM
            if (Mouse.current == null) return false;
            Vector2 p = Mouse.current.position.ReadValue();
            ray = eventCamera.ScreenPointToRay(new Vector3(p.x, p.y, 0f));
            return true;
#else
            ray = eventCamera.ScreenPointToRay(Input.mousePosition);
            return true;
#endif
        }
    }
}

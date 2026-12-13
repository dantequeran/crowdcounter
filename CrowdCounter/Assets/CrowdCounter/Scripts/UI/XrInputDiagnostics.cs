using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if CC_XRI
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;
#endif
#if CC_XRHANDS
using UnityEngine.XR.Hands;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// Línea de diagnóstico en la parte inferior del HUD (escena de gafas). Muestra, sin
    /// necesidad de adb, por qué el rayo de la mano no pulsa un botón: si las manos están
    /// detectadas, qué módulo de entrada está activo, qué toca cada rayo y cuántos eventos
    /// de puntero han llegado a los botones. Los cambios se escriben también en el log.
    /// Desactiva <see cref="show"/> (o borra el componente) cuando ya no haga falta.
    /// </summary>
    public class XrInputDiagnostics : MonoBehaviour
    {
        public bool show = true;
        public int fontSize = 22;

        // Eventos de puntero recibidos por los botones (los anota ButtonHoverFeedback)
        public static string LastHover = "-";
        public static int Enters, Downs, Ups, Clicks;

        Text label;
        float nextUpdate;
        string lastLogged = "";
        readonly StringBuilder sb = new StringBuilder(256);
        int pinches;
#if CC_XRI
        NearFarInteractor[] cached = new NearFarInteractor[0];
        bool[] wasSelecting = new bool[0];
#endif
#if CC_XRHANDS
        readonly List<XRHandSubsystem> hands = new List<XRHandSubsystem>();
#endif

        void Start()
        {
            Enters = Downs = Ups = Clicks = 0;
            LastHover = "-";
            if (!show) return;   // sin línea en pantalla, pero el estado se sigue escribiendo en el log

            var go = new GameObject("Diagnostics", typeof(RectTransform));
            go.layer = gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(transform, false);
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(0f, 4f);
            rt.sizeDelta = new Vector2(-24f, 3f * (fontSize + 6f));
            label = go.AddComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = fontSize;
            label.color = new Color(1f, 0.92f, 0.2f, 1f);
            label.alignment = TextAnchor.LowerLeft;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.raycastTarget = false;
        }

        void Update()
        {
#if CC_XRI
            // Cada fotograma: cuenta los pellizcos que llegan al rayo (un clic corto no se pierde)
            for (int i = 0; i < cached.Length; i++)
            {
                var it = cached[i];
                bool sel = it != null && it.isActiveAndEnabled && it.TryGetUIModel(out TrackedDeviceModel m) && m.select;
                if (sel && !wasSelecting[i]) pinches++;
                wasSelecting[i] = sel;
            }
#endif
            if (Time.unscaledTime < nextUpdate) return;
            nextUpdate = Time.unscaledTime + 0.25f;

            sb.Length = 0;

            // 1) Manos
#if CC_XRHANDS
            SubsystemManager.GetSubsystems(hands);
            int running = 0; bool left = false, right = false;
            foreach (var h in hands)
            {
                if (h == null || !h.running) continue;
                running++;
                left |= h.leftHand.isTracked;
                right |= h.rightHand.isTracked;
            }
            sb.Append("MANOS izq=").Append(left ? "SI" : "NO").Append(" der=").Append(right ? "SI" : "NO")
              .Append(" (subsistemas ").Append(running).Append('/').Append(hands.Count).Append(')');
#else
            sb.Append("MANOS: XR Hands no instalado");
#endif

            // 2) Sistema de eventos
            var es = EventSystem.current;
            int esCount = FindObjectsByType<EventSystem>(FindObjectsSortMode.None).Length;
            sb.Append(" | EVENTSYSTEM x").Append(esCount).Append(' ');
            if (es == null) sb.Append("ninguno");
            else
            {
                var module = es.currentInputModule != null ? es.currentInputModule : es.GetComponent<BaseInputModule>();
                sb.Append(module != null ? module.GetType().Name : "sin modulo");
#if CC_XRI
                var xr = module as XRUIInputModule;
                if (xr != null) sb.Append(xr.enableXRInput ? " xr=SI" : " xr=NO");
#endif
            }

            // 3) Rayos
            string rays = "";
#if CC_XRI
            var interactors = FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            if (interactors.Length != cached.Length) wasSelecting = new bool[interactors.Length];
            cached = interactors;
            var rsb = new StringBuilder();
            rsb.Append("\nRAYOS x").Append(interactors.Length);
            foreach (var it in interactors)
            {
                rsb.Append(" [").Append(it.handedness).Append(it.isActiveAndEnabled ? " activo" : " INACTIVO")
                   .Append(it.enableUIInteraction ? "" : " UI-OFF")
                   .Append(it.enableFarCasting ? " lejos=ON" : " lejos=OFF");
                var press = it.uiPressInput != null ? it.uiPressInput.inputActionReferencePerformed : null;
                var act = press != null ? press.action : null;
                rsb.Append(act == null ? " accion=NINGUNA" : (act.enabled ? " accion=ON" : " accion=OFF"));
                if (act != null && act.enabled && act.IsPressed()) rsb.Append(" GESTO");
                if (it.isActiveAndEnabled && it.TryGetUIModel(out TrackedDeviceModel model))
                {
                    var hit = model.currentRaycast;
                    rsb.Append(" toca=").Append(hit.gameObject != null ? hit.gameObject.name : "nada")
                       .Append(model.select ? " PELLIZCO" : "");
                }
                else rsb.Append(" sin modelo UI");
                rsb.Append(']');
            }
            rays = rsb.ToString();
#else
            rays = "\nRAYOS: XR Interaction Toolkit no instalado";
#endif
            sb.Append(rays);

            // 4) Eventos recibidos por los botones
            string stateOnly = sb.ToString();
            sb.Append("\nBOTONES encima=").Append(LastHover).Append(" entra=").Append(Enters)
              .Append(" baja=").Append(Downs).Append(" sube=").Append(Ups).Append(" clic=").Append(Clicks)
              .Append(" | PELLIZCOS=").Append(pinches);

            if (label != null) label.text = sb.ToString();

            stateOnly += " p" + pinches + " d" + Downs + " c" + Clicks;
            if (stateOnly != lastLogged)
            {
                lastLogged = stateOnly;
                Debug.Log("[CrowdCounter][diag] " + sb.ToString().Replace('\n', ' '));
            }
        }
    }
}

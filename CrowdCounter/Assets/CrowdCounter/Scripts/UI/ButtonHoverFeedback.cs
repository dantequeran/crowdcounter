using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CrowdCounter
{
    /// <summary>
    /// Respuesta visual clara de un botón: marco blanco al apuntarlo y ligera reducción al pulsarlo.
    /// Funciona igual con el ratón (Editor) y con el rayo de la mano (gafas), y no depende del
    /// color del botón, que en el selector de modelo cambia en ejecución.
    /// </summary>
    [RequireComponent(typeof(Button))]
    public class ButtonHoverFeedback : MonoBehaviour,
        IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler
    {
        [Tooltip("Marco que se muestra mientras el puntero está encima.")]
        public Graphic outline;
        [Range(0.85f, 1f)] public float pressedScale = 0.95f;

        Button button;
        bool hovering, pressed, externalHover;
        readonly System.Collections.Generic.HashSet<object> externalSources = new System.Collections.Generic.HashSet<object>();

        void Awake()
        {
            button = GetComponent<Button>();
            Apply();
        }

        void OnDisable()
        {
            hovering = pressed = externalHover = false;
            externalSources.Clear();
            Apply();
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            hovering = true; Apply();
            XrInputDiagnostics.LastHover = name; XrInputDiagnostics.Enters++;
        }
        public void OnPointerExit(PointerEventData eventData)
        {
            hovering = pressed = false; Apply();
            if (XrInputDiagnostics.LastHover == name) XrInputDiagnostics.LastHover = "-";
        }
        public void OnPointerDown(PointerEventData eventData) { pressed = true; Apply(); XrInputDiagnostics.Downs++; }
        public void OnPointerUp(PointerEventData eventData) { pressed = false; Apply(); XrInputDiagnostics.Ups++; }
        public void OnPointerClick(PointerEventData eventData)
        {
            XrInputDiagnostics.Clicks++;
            LastClickObject = gameObject;
            LastClickTime = Time.unscaledTime;
        }

        /// <summary>Último botón que recibió un clic del sistema de eventos (lo consulta HandRayKeeper).</summary>
        public static GameObject LastClickObject;
        public static float LastClickTime = -1f;

        /// <summary>Resalte pedido por un puntero propio (rayo de la mano, trackpad): "source" identifica a quién lo pide.</summary>
        public void SetExternalHover(object source, bool on)
        {
            if (on) externalSources.Add(source); else externalSources.Remove(source);
            bool any = externalSources.Count > 0;
            if (externalHover == any) return;
            externalHover = any;
            Apply();
        }

        void Apply()
        {
            bool active = button == null || button.interactable;
            if (outline != null) outline.enabled = (hovering || externalHover) && active;
            float s = pressed && active ? pressedScale : 1f;
            transform.localScale = new Vector3(s, s, 1f);
        }
    }
}

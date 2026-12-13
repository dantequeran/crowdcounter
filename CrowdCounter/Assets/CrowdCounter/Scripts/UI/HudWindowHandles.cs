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
    /// <summary>
    /// Convierte el HUD en una ventana: crea, por fuera del panel, cuatro bordes para moverlo
    /// (apuntar al borde, pellizcar y arrastrar) y cuatro esquinas para agrandarlo o reducirlo.
    /// El panel sigue fijo en la pantalla; solo cambia su posición y tamaño dentro de la vista,
    /// que se recuerdan entre ejecuciones. Se añade solo al HUD (HandRayKeeper).
    /// </summary>
    [RequireComponent(typeof(HudPlacement))]
    public class HudWindowHandles : MonoBehaviour
    {
        [Tooltip("Grosor de los bordes de arrastre, en unidades de UI.")]
        public float edgeThickness = 14f;
        [Tooltip("Lado de las esquinas de redimensionado, en unidades de UI.")]
        public float cornerSize = 34f;
        public Color edgeColor = new Color(1f, 1f, 1f, 0.30f);
        public Color cornerColor = new Color(1f, 0.55f, 0f, 0.85f);
        public Color activeColor = new Color(0f, 1f, 0.25f, 0.9f);

        void Start()
        {
            var placement = GetComponent<HudPlacement>();
            if (placement.mode != HudPlacement.Mode.HeadLocked) { enabled = false; return; }

            float t = edgeThickness, c = cornerSize;
            // Bordes (mover): franjas pegadas por fuera a cada lado
            Make("Edge Top", false, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 0), new Vector2(0, t), placement);
            Make("Edge Bottom", false, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, -t), new Vector2(0, 0), placement);
            Make("Edge Left", false, new Vector2(0, 0), new Vector2(0, 1), new Vector2(-t, 0), new Vector2(0, 0), placement);
            Make("Edge Right", false, new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 0), new Vector2(t, 0), placement);
            // Esquinas (tamaño): cuadrados por fuera de cada vértice, sin tapar el contenido
            Make("Corner TL", true, new Vector2(0, 1), new Vector2(0, 1), new Vector2(-c, 0), new Vector2(0, c), placement);
            Make("Corner TR", true, new Vector2(1, 1), new Vector2(1, 1), new Vector2(0, 0), new Vector2(c, c), placement);
            Make("Corner BL", true, new Vector2(0, 0), new Vector2(0, 0), new Vector2(-c, -c), new Vector2(0, 0), placement);
            Make("Corner BR", true, new Vector2(1, 0), new Vector2(1, 0), new Vector2(0, -c), new Vector2(c, 0), placement);
        }

        void Make(string name, bool resize, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax, HudPlacement placement)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(transform, false);
            rt.anchorMin = aMin; rt.anchorMax = aMax;
            rt.offsetMin = oMin; rt.offsetMax = oMax;
            var img = go.AddComponent<Image>();
            img.color = resize ? cornerColor : edgeColor;
            img.raycastTarget = true;
            img.raycastPadding = new Vector4(-10f, -10f, -10f, -10f);   // finos a la vista, pero fáciles de agarrar
            var h = go.AddComponent<HudWindowHandle>();
            h.placement = placement;
            h.resize = resize;
            h.graphic = img;
            h.idleColor = img.color;
            h.activeColor = activeColor;
        }
    }
}

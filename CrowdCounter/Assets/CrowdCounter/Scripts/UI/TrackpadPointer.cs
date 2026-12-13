using UnityEngine;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using System.Text;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
#endif
#if CC_XRI
using UnityEngine.XR.Interaction.Toolkit.UI;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// Puntero de trackpad para el HUD de las gafas (trackpad del Neckband, ratón o panel táctil).
    /// El dispositivo solo aporta desplazamiento: aquí se mueve un cursor propio sobre el panel
    /// (rombo naranja) y la pulsación / toque actúa sobre el botón o campo de texto que tenga
    /// debajo. No se usa la posición absoluta del cursor del sistema, que en una pantalla
    /// estéreo no corresponde con lo que se ve. Se añade solo al HUD (HandRayKeeper).
    /// </summary>
    [RequireComponent(typeof(Canvas))]
    public class TrackpadPointer : MonoBehaviour
    {
        [Tooltip("Unidades de UI que avanza el cursor por cada unidad de desplazamiento del trackpad.")]
        public float sensitivity = 0.9f;
        [Tooltip("Factor aplicado a los movimientos lentos (ajuste fino). 1 = sin diferencia entre lento y rápido.")]
        [Range(0.2f, 1f)] public float slowFactor = 0.5f;
        [Tooltip("Desplazamiento por fotograma a partir del cual el movimiento se considera rápido.")]
        public float fastDelta = 14f;
        [Tooltip("Segundos sin usar el trackpad tras los que se oculta el cursor.")]
        public float hideAfter = 6f;
        public float cursorSize = 26f;
        public Color pointerColor = new Color(1f, 0.55f, 0f, 1f);
        public Color pressColor = Color.white;

#if ENABLE_INPUT_SYSTEM
        Canvas canvas;
        RectTransform rect, cursor;
        Image cursorImage;
        Vector2 pos;
        float lastUse = -100f;
        Button hovered, pressTarget;
        bool pressing;
        string lastDevices = "";
        float nextDeviceLog;

        void Start()
        {
            canvas = GetComponent<Canvas>();
            rect = (RectTransform)transform;

            var go = new GameObject("Trackpad Cursor", typeof(RectTransform));
            go.layer = gameObject.layer;
            cursor = (RectTransform)go.transform;
            cursor.SetParent(transform, false);
            cursor.sizeDelta = new Vector2(cursorSize, cursorSize);
            cursor.localRotation = Quaternion.Euler(0f, 0f, 45f);
            cursorImage = go.AddComponent<Image>();
            cursorImage.raycastTarget = false;
            cursorImage.color = pointerColor;
            var edge = go.AddComponent<Outline>();
            edge.effectColor = Color.black;
            edge.effectDistance = new Vector2(3f, -3f);
            go.SetActive(false);

#if !UNITY_EDITOR && CC_XRI
            // En las gafas el ratón/táctil del sistema no debe pulsar por su cuenta (su posición en
            // pantalla no coincide con el panel): solo actúa este cursor. En el Editor se deja el ratón.
            var es = EventSystem.current;
            var module = es != null ? es.GetComponent<XRUIInputModule>() : null;
            if (module != null) { module.enableMouseInput = false; module.enableTouchInput = false; }
#endif
        }

        void Update()
        {
            LogDevices();

            Vector2 delta = Vector2.zero;
            bool down = false, up = false, tap = false;

            var mouse = Mouse.current;
            if (mouse != null)
            {
                delta += mouse.delta.ReadValue();
                down |= mouse.leftButton.wasPressedThisFrame;
                up |= mouse.leftButton.wasReleasedThisFrame;
            }
            var touch = Touchscreen.current;
            if (touch != null)
            {
                var t = touch.primaryTouch;
                if (t.press.isPressed) delta += t.delta.ReadValue();
                tap |= t.tap.wasPressedThisFrame;
            }
#if UNITY_EDITOR
            // En el Editor el ratón ya apunta la mano simulada o pulsa directamente: sin cursor de trackpad
            delta = Vector2.zero; down = up = tap = false;
#endif
            bool used = delta.sqrMagnitude > 0.0001f || down || up || tap;
            if (used) lastUse = Time.unscaledTime;

            bool visible = Time.unscaledTime - lastUse < hideAfter;
            if (cursor.gameObject.activeSelf != visible)
            {
                cursor.gameObject.SetActive(visible);
                if (!visible) SetHover(null);
            }
            if (!visible) { pressing = false; return; }

            // Mover dentro del panel (con un margen para alcanzar bordes y esquinas)
            Rect r = rect.rect;
            // Movimiento pausado: los gestos lentos avanzan menos (precisión) y los rápidos, algo más
            float gain = sensitivity * Mathf.Lerp(slowFactor, 1f, Mathf.Clamp01(delta.magnitude / Mathf.Max(0.01f, fastDelta)));
            pos += delta * gain;
            pos.x = Mathf.Clamp(pos.x, r.xMin - 40f, r.xMax + 40f);
            pos.y = Mathf.Clamp(pos.y, r.yMin - 40f, r.yMax + 40f);
            cursor.localPosition = new Vector3(pos.x, pos.y, 0f);
            if (cursor.GetSiblingIndex() != transform.childCount - 1) cursor.SetAsLastSibling();

            Vector3 world = transform.TransformPoint(new Vector3(pos.x, pos.y, 0f));
            Graphic top = HitTest(world);
            Button button = top != null ? top.GetComponentInParent<Button>() : null;
            if (button != null && (!button.isActiveAndEnabled || !button.IsInteractable())) button = null;
            SetHover(button);

            if (down) { pressing = true; pressTarget = button; }
            if (up && pressing)
            {
                pressing = false;
                Activate(pressTarget != null ? pressTarget : button, top);
                pressTarget = null;
            }
            if (tap) Activate(button, top);

            cursorImage.color = pressing ? pressColor : pointerColor;
            float k = pressing ? 0.6f : 1f;
            cursor.localScale = new Vector3(k, k, 1f);
        }

        Graphic HitTest(Vector3 world)
        {
#if CC_XRI && CC_XRHANDS
            return HandRayKeeper.TopGraphicAt(canvas, world);
#else
            return null;
#endif
        }

        void Activate(Button button, Graphic top)
        {
            if (button != null)
            {
                Debug.Log($"[CrowdCounter] Trackpad: pulsado {button.name}");
                button.onClick.Invoke();
                return;
            }
            var field = top != null ? top.GetComponentInParent<InputField>() : null;
            if (field != null && field.isActiveAndEnabled && field.IsInteractable())
            {
                field.Select();
                field.ActivateInputField();
            }
        }

        void SetHover(Button button)
        {
            if (hovered == button) return;
            if (hovered != null) { var f = hovered.GetComponent<ButtonHoverFeedback>(); if (f != null) f.SetExternalHover(this, false); }
            hovered = button;
            if (hovered != null) { var f = hovered.GetComponent<ButtonHoverFeedback>(); if (f != null) f.SetExternalHover(this, true); }
        }

        void OnDisable() => SetHover(null);

        /// <summary>Escribe en el log qué dispositivos de entrada hay: sirve para saber cómo se presenta el trackpad.</summary>
        void LogDevices()
        {
            if (Time.unscaledTime < nextDeviceLog) return;
            nextDeviceLog = Time.unscaledTime + 3f;
            var sb = new StringBuilder();
            foreach (var d in InputSystem.devices) sb.Append(d.layout).Append('(').Append(d.displayName).Append(") ");
            string now = sb.ToString();
            if (now == lastDevices) return;
            lastDevices = now;
            Debug.Log("[CrowdCounter] Dispositivos de entrada: " + now);
        }
#endif
    }
}

using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// Movimiento del usuario simulado con el teclado:
    ///
    ///   Flecha arriba / abajo           avanzar / retroceder
    ///   Flecha izquierda / derecha      girar
    ///   Mayús + izquierda / derecha     desplazarse de lado
    ///   Re Pág / Av Pág                 mirar arriba / abajo
    ///   + / -                           subir / bajar la altura de la cámara
    ///   Inicio                          volver a la posición y altura iniciales
    ///
    /// Se coloca en el objeto raíz del usuario; "head" es la cámara de las gafas.
    /// </summary>
    public class SimMovementController : MonoBehaviour
    {
        public Transform head;
        public float moveSpeed = 4.5f;      // m/s
        public float turnSpeed = 70f;       // grados/s
        public float pitchSpeed = 45f;      // grados/s
        public float maxPitch = 40f;
        public float liftSpeed = 1f;        // m/s
        [Tooltip("Altura mínima y máxima de la cámara sobre el suelo, en metros.")]
        public Vector2 heightLimits = new Vector2(0.5f, 4.5f);
        [Tooltip("Límites del movimiento en X (min, max) y Z (min, max), en metros.")]
        public Vector2 limitsX = new Vector2(-8f, 8f);
        public Vector2 limitsZ = new Vector2(-6f, 6f);

        Vector3 startPosition;
        float startYaw, pitch, startHeight;

        void Start()
        {
            startPosition = transform.position;
            startYaw = transform.eulerAngles.y;
            if (head != null) startHeight = head.localPosition.y;
        }

        void Update()
        {
            if (IsTyping()) return;
            ReadKeys(out float forward, out float side, out float turn, out float look, out float lift, out bool reset);

            if (reset)
            {
                transform.SetPositionAndRotation(startPosition, Quaternion.Euler(0f, startYaw, 0f));
                pitch = 0f;
                if (head != null) SetHeight(startHeight);
            }
            float dt = Time.unscaledDeltaTime;
            transform.Rotate(0f, turn * turnSpeed * dt, 0f, Space.World);
            Vector3 p = transform.position + (transform.forward * forward + transform.right * side) * (moveSpeed * dt);
            p.x = Mathf.Clamp(p.x, limitsX.x, limitsX.y);
            p.z = Mathf.Clamp(p.z, limitsZ.x, limitsZ.y);
            transform.position = p;

            if (head != null)
            {
                pitch = Mathf.Clamp(pitch - look * pitchSpeed * dt, -maxPitch, maxPitch);
                head.localRotation = Quaternion.Euler(pitch, 0f, 0f);
                if (lift != 0f) SetHeight(head.localPosition.y + lift * liftSpeed * dt);
            }
        }

        void SetHeight(float y)
        {
            Vector3 p = head.localPosition;
            p.y = Mathf.Clamp(y, heightLimits.x, heightLimits.y);
            head.localPosition = p;
        }

        /// <summary>No mover mientras se escribe en un campo de texto (las flechas mueven el cursor).</summary>
        static bool IsTyping()
        {
            var es = EventSystem.current;
            var selected = es != null ? es.currentSelectedGameObject : null;
            return selected != null && selected.GetComponent<InputField>() != null;
        }

        static void ReadKeys(out float forward, out float side, out float turn, out float look, out float lift, out bool reset)
        {
            forward = side = turn = look = lift = 0f;
            reset = false;
            bool up, down, left, right, shift, pageUp, pageDown, plus, minus;
#if ENABLE_INPUT_SYSTEM
            var k = Keyboard.current;
            if (k == null) return;
            up = k.upArrowKey.isPressed; down = k.downArrowKey.isPressed;
            left = k.leftArrowKey.isPressed; right = k.rightArrowKey.isPressed;
            shift = k.leftShiftKey.isPressed || k.rightShiftKey.isPressed;
            pageUp = k.pageUpKey.isPressed; pageDown = k.pageDownKey.isPressed;
            reset = k.homeKey.wasPressedThisFrame;
            // "+" y "-": teclado numérico y la tecla que lleve ese símbolo en la distribución actual
            // (en un teclado español no están donde en uno inglés)
            plus = k.numpadPlusKey.isPressed || SymbolKeyPressed(k, "+", k.equalsKey);
            minus = k.numpadMinusKey.isPressed || SymbolKeyPressed(k, "-", k.minusKey);
#elif ENABLE_LEGACY_INPUT_MANAGER
            up = Input.GetKey(KeyCode.UpArrow); down = Input.GetKey(KeyCode.DownArrow);
            left = Input.GetKey(KeyCode.LeftArrow); right = Input.GetKey(KeyCode.RightArrow);
            shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            pageUp = Input.GetKey(KeyCode.PageUp); pageDown = Input.GetKey(KeyCode.PageDown);
            reset = Input.GetKeyDown(KeyCode.Home);
            plus = Input.GetKey(KeyCode.KeypadPlus) || Input.GetKey(KeyCode.Plus) || Input.GetKey(KeyCode.Equals);
            minus = Input.GetKey(KeyCode.KeypadMinus) || Input.GetKey(KeyCode.Minus);
#else
            up = down = left = right = shift = pageUp = pageDown = plus = minus = false;
#endif
            forward = (up ? 1f : 0f) - (down ? 1f : 0f);
            float horizontal = (right ? 1f : 0f) - (left ? 1f : 0f);
            if (shift) side = horizontal; else turn = horizontal;
            look = (pageUp ? 1f : 0f) - (pageDown ? 1f : 0f);
            lift = (plus ? 1f : 0f) - (minus ? 1f : 0f);
        }

#if ENABLE_INPUT_SYSTEM
        /// <summary>¿Está pulsada la tecla que escribe ese símbolo? Si no se localiza, se usa la de reserva.</summary>
        static bool SymbolKeyPressed(Keyboard k, string symbol, UnityEngine.InputSystem.Controls.KeyControl fallback)
        {
            var key = k.FindKeyOnCurrentKeyboardLayout(symbol) ?? fallback;
            return key != null && key.isPressed;
        }
#endif
    }
}

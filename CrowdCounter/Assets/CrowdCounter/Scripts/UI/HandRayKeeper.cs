using UnityEngine;
#if CC_XRI && CC_XRHANDS
using System.Collections.Generic;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Casters;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// Mantiene utilizable el rayo de las manos del prefab "XR Origin (Viture)".
    ///  1) El prefab enciende el rayo solo al recibir el evento "mano detectada"; si ese
    ///     evento se pierde (la mano ya estaba detectada, o el subsistema arrancó después),
    ///     el rayo queda apagado toda la sesión. Aquí se sincroniza en cada fotograma con el
    ///     estado real de la mano.
    ///  2) El pellizco llega a la interfaz mediante acciones de entrada; se garantiza que
    ///     estén habilitadas.
    ///  3) Solo los botones recibían el rayo, así que el láser atravesaba el HUD sin indicar
    ///     dónde caía. Se añade un fondo invisible que recibe el rayo (el láser se corta en el
    ///     HUD) y un cursor en el punto exacto donde apunta cada mano.
    /// Se crea solo al cargar cualquier escena que tenga rayos de mano.
    /// </summary>
    public class HandRayKeeper : MonoBehaviour
    {
#if CC_XRI && CC_XRHANDS
        readonly List<XRHandSubsystem> subsystems = new List<XRHandSubsystem>();
        NearFarInteractor[] rays = new NearFarInteractor[0];
        float nextScan;
        readonly Dictionary<NearFarInteractor, RectTransform> cursors = new Dictionary<NearFarInteractor, RectTransform>();

        public const string CatcherName = "Ray Catcher";
        public float cursorSize = 26f;
        [Tooltip("Color del rombo mientras se apunta con el láser.")]
        public Color pointerColor = new Color(1f, 0.9f, 0.1f, 1f);
        [Tooltip("Color del rombo mientras se hace el gesto (pellizco).")]
        public Color gestureColor = Color.white;
        [Tooltip("Margen extra (unidades de UI) alrededor de cada botón que también cuenta como botón.")]
        public float buttonPadding = 16f;
        [Tooltip("Estabilización del rayo: mayor = puntero más firme y algo más lento.")]
        public float positionStabilization = 0.5f;
        public float angleStabilization = 40f;
        [Tooltip("Segundos durante los que cuenta el último botón apuntado si el rayo lo pierde al pellizcar.")]
        public float recentHoverWindow = 0.35f;
        [Tooltip("Suavizado visual del rombo.")]
        public float cursorSmoothing = 0f;
        [Tooltip("Solo se actúa con el láser (rayo + pellizco); sin toque directo ni agarre cercano.")]
        public bool laserOnly = true;

        class PressState { public bool selecting; public Button target; public float time; public Button lastUnder; public float lastUnderTime = -10f; }
        readonly Dictionary<NearFarInteractor, PressState> presses = new Dictionary<NearFarInteractor, PressState>();
        readonly List<(Button button, float pressTime, int frame)> pending = new List<(Button, float, int)>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (FindFirstObjectByType<HandRayKeeper>() != null) return;
            if (FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length == 0) return;
            new GameObject("Hand Ray Keeper").AddComponent<HandRayKeeper>();
        }

        void Update()
        {
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 1f;
                rays = FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                foreach (var ray in rays)
                {
                    if (ray == null) continue;
                    EnableActions(ray.uiPressInput);
                    EnableActions(ray.selectInput);
                    EnableActions(ray.activateInput);
                    if (ray.farInteractionCaster is InteractionCasterBase caster)
                    {
                        caster.enableStabilization = true;
                        caster.positionStabilization = positionStabilization;
                        caster.angleStabilization = angleStabilization;
                    }
                }
                LaserOnly();
                EnsureCatchers();
                PadButtons();
            }
            ProbeRays();
            TrackPresses();
            ReportHandDepth();

            SubsystemManager.GetSubsystems(subsystems);
            bool left = false, right = false;
            foreach (var s in subsystems)
            {
                if (s == null || !s.running) continue;
                left |= s.leftHand.isTracked;
                right |= s.rightHand.isTracked;
            }

            foreach (var ray in rays)
            {
                if (ray == null) continue;
                bool tracked;
                if (ray.handedness == InteractorHandedness.Left) tracked = left;
                else if (ray.handedness == InteractorHandedness.Right) tracked = right;
                else continue;
                if (ray.enableFarCasting != tracked)
                {
                    ray.enableFarCasting = tracked;
                    Debug.Log($"[CrowdCounter] Rayo {ray.handedness}: {(tracked ? "encendido" : "apagado")} (mano {(tracked ? "detectada" : "perdida")}).");
                }
            }
        }

        // ---- Puntero propio -------------------------------------------------------------------
        // El punto del panel al que apunta cada rayo y el botón que hay debajo se calculan aquí,
        // por geometría, sin depender del orden en que el sistema de eventos resuelve los rayos.
        class Probe { public bool onPanel, select; public Vector3 world; public Canvas canvas; public Button button; }
        readonly Dictionary<NearFarInteractor, Probe> probes = new Dictionary<NearFarInteractor, Probe>();
        readonly HashSet<Button> hoveredNow = new HashSet<Button>(), hoveredBefore = new HashSet<Button>();
        static readonly List<int> pathA = new List<int>(), pathB = new List<int>();
        Canvas[] hudCanvases = new Canvas[0];
        float nextHudScan;

        void ProbeRays()
        {
            if (Time.unscaledTime >= nextHudScan)
            {
                nextHudScan = Time.unscaledTime + 1f;
                var huds = FindObjectsByType<HudController>(FindObjectsSortMode.None);
                hudCanvases = new Canvas[huds.Length];
                for (int i = 0; i < huds.Length; i++) hudCanvases[i] = huds[i].GetComponent<Canvas>();
            }

            hoveredNow.Clear();
            foreach (var ray in rays)
            {
                if (ray == null) continue;
                if (!probes.TryGetValue(ray, out Probe pr)) probes[ray] = pr = new Probe();
                pr.onPanel = pr.select = false; pr.button = null; pr.canvas = null;
                if (!ray.isActiveAndEnabled || !ray.enableFarCasting) continue;
                if (!ray.TryGetUIModel(out TrackedDeviceModel model)) continue;
                pr.select = model.select;
                Vector3 origin = model.position, dir = model.orientation * Vector3.forward;

                foreach (var canvas in hudCanvases)
                {
                    if (canvas == null || !canvas.isActiveAndEnabled) continue;
                    Transform ct = canvas.transform;
                    float denom = Vector3.Dot(dir, ct.forward);
                    if (denom < 1e-4f) continue;                         // el rayo debe llegar por delante
                    float t = Vector3.Dot(ct.position - origin, ct.forward) / denom;
                    if (t <= 0f || t > 10f) continue;
                    Vector3 world = origin + dir * t;
                    Graphic top = TopGraphicAt(canvas, world);
                    if (top == null) continue;
                    pr.onPanel = true; pr.world = world; pr.canvas = canvas;
                    var b = top.GetComponentInParent<Button>();
                    if (b != null && b.isActiveAndEnabled && b.IsInteractable()) { pr.button = b; hoveredNow.Add(b); }
                    break;
                }
            }

            // Marco blanco del botón apuntado
            foreach (var b in hoveredBefore)
                if (b != null && !hoveredNow.Contains(b)) { var f = b.GetComponent<ButtonHoverFeedback>(); if (f != null) f.SetExternalHover(this, false); }
            foreach (var b in hoveredNow)
                if (!hoveredBefore.Contains(b)) { var f = b.GetComponent<ButtonHoverFeedback>(); if (f != null) f.SetExternalHover(this, true); }
            hoveredBefore.Clear();
            foreach (var b in hoveredNow) hoveredBefore.Add(b);
        }

        /// <summary>El elemento sensible que queda encima en ese punto del panel (el último en el orden de dibujo).</summary>
        public static Graphic TopGraphicAt(Canvas canvas, Vector3 world)
        {
            var graphics = GraphicRegistry.GetGraphicsForCanvas(canvas);
            Graphic best = null;
            for (int i = 0; i < graphics.Count; i++)
            {
                var g = graphics[i];
                if (g == null || !g.raycastTarget || !g.isActiveAndEnabled) continue;
                Vector2 lp = g.rectTransform.InverseTransformPoint(world);
                Rect r = g.rectTransform.rect;
                Vector4 pad = g.raycastPadding;
                r.xMin += pad.x; r.yMin += pad.y; r.xMax -= pad.z; r.yMax -= pad.w;
                if (!r.Contains(lp)) continue;
                if (best == null || DrawnAfter(g.transform, best.transform)) best = g;
            }
            return best;
        }

        static bool DrawnAfter(Transform a, Transform b)
        {
            FillPath(a, pathA); FillPath(b, pathB);
            int n = Mathf.Min(pathA.Count, pathB.Count);
            for (int i = 0; i < n; i++)
                if (pathA[i] != pathB[i]) return pathA[i] > pathB[i];
            return pathA.Count > pathB.Count;   // un hijo se dibuja después que su padre
        }

        static void FillPath(Transform t, List<int> path)
        {
            path.Clear();
            for (; t != null; t = t.parent) path.Add(t.GetSiblingIndex());
            path.Reverse();
        }

        HudPlacement[] placements = new HudPlacement[0];
        float nextPlacementScan;

        /// <summary>Indica al HUD a qué profundidad está la mano que apunta, para que se sitúe justo detrás.</summary>
        void ReportHandDepth()
        {
            if (Time.unscaledTime >= nextPlacementScan)
            {
                nextPlacementScan = Time.unscaledTime + 1f;
                placements = FindObjectsByType<HudPlacement>(FindObjectsSortMode.None);
            }
            foreach (var placement in placements)
            {
                if (placement == null || placement.targetCamera == null) continue;
                Transform cam = placement.targetCamera.transform;
                float depth = -1f;
                bool pinching = false;
                foreach (var ray in rays)
                {
                    if (ray == null || !ray.isActiveAndEnabled || !ray.enableFarCasting) continue;
                    if (!ray.TryGetUIModel(out TrackedDeviceModel model)) continue;
                    pinching |= model.select;
                    float z = cam.InverseTransformPoint(model.position).z;
                    if (z > 0.05f && z > depth) depth = z;   // la mano más adelantada
                }
                placement.handDepth = depth;
                placement.handPinching = pinching;
            }
        }

        /// <summary>
        /// Pulsación tolerante: el botón que cuenta es el que estaba bajo el puntero al EMPEZAR el
        /// pellizco. Al cerrar los dedos la mano se mueve y el rayo puede salirse del botón antes de
        /// soltar; en ese caso el sistema de eventos no da el clic y se entrega aquí.
        /// </summary>
        void TrackPresses()
        {
            foreach (var ray in rays)
            {
                if (ray == null) continue;
                if (!presses.TryGetValue(ray, out PressState st)) presses[ray] = st = new PressState();
                bool sel = false; Button under = null;
                if (probes.TryGetValue(ray, out Probe pr)) { sel = pr.select; under = pr.button; }
                if (under != null && !sel) { st.lastUnder = under; st.lastUnderTime = Time.unscaledTime; }
                if (sel && !st.selecting)
                {
                    // Si justo al cerrar los dedos el rayo pierde el botón, vale el que apuntaba un instante antes
                    if (under == null && st.lastUnder != null && Time.unscaledTime - st.lastUnderTime <= recentHoverWindow)
                        under = st.lastUnder;
                    st.target = under; st.time = Time.unscaledTime;
                }
                else if (!sel && st.selecting)
                {
                    if (st.target != null && Time.unscaledTime - st.time < 2f)
                        pending.Add((st.target, st.time, Time.frameCount + 2));
                    st.target = null;
                }
                st.selecting = sel;
            }

            for (int i = pending.Count - 1; i >= 0; i--)
            {
                var p = pending[i];
                if (Time.frameCount < p.frame) continue;
                pending.RemoveAt(i);
                if (p.button == null || !p.button.isActiveAndEnabled || !p.button.IsInteractable()) continue;
                bool delivered = ButtonHoverFeedback.LastClickObject == p.button.gameObject &&
                                 ButtonHoverFeedback.LastClickTime >= p.pressTime;
                if (delivered) continue;
                Debug.Log($"[CrowdCounter] Clic entregado por pulsación tolerante: {p.button.name}");
                p.button.onClick.Invoke();
            }
        }

        /// <summary>
        /// Solo láser: se desactiva el toque directo con el dedo (poke) y el agarre cercano del
        /// prefab de VITURE. La única forma de actuar es apuntar con el rayo y pellizcar.
        /// </summary>
        void LaserOnly()
        {
            if (!laserOnly) return;
            foreach (var poke in FindObjectsByType<XRPokeInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!poke.enabled) continue;
                poke.enabled = false;
                Debug.Log($"[CrowdCounter] Toque directo desactivado: {poke.name} (solo láser).");
            }
            foreach (var ray in rays)
                if (ray != null && ray.enableNearCasting) ray.enableNearCasting = false;
        }

        /// <summary>Amplía la zona sensible de los botones del HUD (no cambia su aspecto).</summary>
        void PadButtons()
        {
            foreach (var hud in FindObjectsByType<HudController>(FindObjectsSortMode.None))
            {
                foreach (var b in hud.GetComponentsInChildren<Button>(true))
                {
                    var g = b.targetGraphic;
                    if (g != null && g.raycastPadding.x > -buttonPadding + 0.01f)
                        g.raycastPadding = new Vector4(-buttonPadding, -buttonPadding, -buttonPadding, -buttonPadding);
                }
            }
        }

        void LateUpdate()
        {
            foreach (var ray in rays)
            {
                if (ray == null) continue;
                cursors.TryGetValue(ray, out RectTransform cursor);
                bool show = probes.TryGetValue(ray, out Probe pr) && pr.onPanel && pr.canvas != null;
                if (show)
                {
                    Transform parent = pr.canvas.transform;
                    if (cursor == null) cursors[ray] = cursor = CreateCursor(ray.handedness.ToString());
                    if (cursor.parent != parent) cursor.SetParent(parent, false);
                    if (cursor.GetSiblingIndex() != parent.childCount - 1) cursor.SetAsLastSibling();
                    // El rombo va exactamente en el extremo del láser; solo se suaviza si cursorSmoothing > 0
                    Vector3 local = parent.InverseTransformPoint(pr.world);
                    local.z = 0f;
                    if (cursorSmoothing <= 0f || !cursor.gameObject.activeSelf) cursor.localPosition = local;
                    else cursor.localPosition = Vector3.Lerp(cursor.localPosition, local, 1f - Mathf.Exp(-cursorSmoothing * Time.unscaledDeltaTime));
                    cursor.localRotation = Quaternion.Euler(0f, 0f, 45f);
                    float k = pr.select ? 0.6f : 1f;
                    cursor.localScale = new Vector3(k, k, 1f);
                    // Amarillo: puntero láser (apuntando). Blanco: gesto (pellizco) en curso.
                    cursor.GetComponent<Image>().color = pr.select ? gestureColor : pointerColor;
                }
                if (cursor != null && cursor.gameObject.activeSelf != show) cursor.gameObject.SetActive(show);
            }
        }

        RectTransform CreateCursor(string hand)
        {
            var go = new GameObject("Ray Cursor " + hand, typeof(RectTransform));
            go.layer = 5;   // UI
            var rt = (RectTransform)go.transform;
            rt.sizeDelta = new Vector2(cursorSize, cursorSize);
            var img = go.AddComponent<Image>();
            img.raycastTarget = false;
            var edge = go.AddComponent<Outline>();
            edge.effectColor = Color.black;
            edge.effectDistance = new Vector2(3f, -3f);
            return rt;
        }

        /// <summary>Fondo invisible, detrás de todo, para que el rayo siempre acabe en el HUD.</summary>
        static void EnsureCatchers()
        {
            foreach (var raycaster in FindObjectsByType<TrackedDeviceGraphicRaycaster>(FindObjectsSortMode.None))
            {
                var canvas = raycaster.GetComponent<Canvas>();
                if (canvas == null || canvas.renderMode != RenderMode.WorldSpace) continue;
                if (canvas.GetComponent<HudController>() == null) continue;   // solo el HUD de la aplicación
                if (canvas.GetComponent<HudWindowHandles>() == null) canvas.gameObject.AddComponent<HudWindowHandles>();
                if (canvas.GetComponent<TrackpadPointer>() == null) canvas.gameObject.AddComponent<TrackpadPointer>();
                if (canvas.transform.Find(CatcherName) != null) continue;

                var go = new GameObject(CatcherName, typeof(RectTransform));
                go.layer = canvas.gameObject.layer;
                var rt = (RectTransform)go.transform;
                rt.SetParent(canvas.transform, false);
                rt.SetAsFirstSibling();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = rt.offsetMax = Vector2.zero;
                var img = go.AddComponent<Image>();
                img.color = new Color(0f, 0f, 0f, 0f);
                img.canvasRenderer.cullTransparentMesh = false;   // si se descarta la malla, deja de recibir rayos
                img.raycastTarget = true;
                Debug.Log("[CrowdCounter] Fondo receptor del rayo añadido al HUD.");
            }
        }

        static void EnableActions(XRInputButtonReader reader)
        {
            if (reader == null) return;
            Enable(reader.inputActionReferencePerformed);
            Enable(reader.inputActionReferenceValue);
        }

        static void Enable(InputActionReference reference)
        {
            if (reference == null) return;
            var action = reference.action;
            if (action == null || action.enabled) return;
            if (action.actionMap != null && action.actionMap.asset != null) action.actionMap.asset.Enable();
            else action.Enable();
            Debug.Log($"[CrowdCounter] Acción de entrada habilitada: {action.name} (estaba deshabilitada).");
        }
#endif
    }
}

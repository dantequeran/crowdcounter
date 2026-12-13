using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem.UI;
#endif
#if CC_XRI
using UnityEngine.XR.Interaction.Toolkit.UI;
#endif

namespace CrowdCounter.EditorTools
{
    /// <summary>
    /// Genera las tres escenas, sus cámaras y el HUD completo:
    ///   00_Bootstrap   - arranque y selección de escena.
    ///   01_ARCounter   - gafas VITURE (XR Origin + cámara RGB).
    ///   02_Simulation  - simulación en el Editor: sala con 15 cuadros, usuario móvil con las
    ///                    flechas y cámara RGB virtual.
    /// Menú: CrowdCounter > Generar escenas.
    /// </summary>
    public static class SceneBuilder
    {
        const string Root = "Assets/CrowdCounter";
        const string ScenesDir = Root + "/Scenes";
        const string BootPath = ScenesDir + "/00_Bootstrap.unity";
        const string ArPath = ScenesDir + "/" + Bootstrapper.ArSceneName + ".unity";
        const string SimPath = ScenesDir + "/" + Bootstrapper.SimSceneName + ".unity";

        // FOV vertical aproximado de las Luma Ultra (52° diagonal, 16:10). Solo afecta a la simulación.
        const float SimVerticalFov = 29f;
        const int UiLayer = 5;

        // Simulación
        const string SimImagesDir = Root + "/SimImages";
        const string SimMaterialsDir = Root + "/SimImages/Materials";
        const int SimFrameCount = 15;
        const float SimRgbVerticalFov = 50f;   // la cámara RGB ve más campo que la pantalla de las gafas
        static int simImagesFound;
        static bool edgeSamFound;
        // true: el rótulo sale también en la imagen que analiza el detector y que se guarda.
        // false: el rótulo solo lo ve el usuario; la cámara RGB simulada no lo renderiza.
        const bool SimLabelsInAnalysedImage = true;
        const int SimLabelLayer = 1;           // capa integrada "TransparentFX"

        static readonly Color Green = new Color(0f, 1f, 0.25f, 1f);
        static readonly Color FrameOrange = new Color(1f, 0.55f, 0f, 1f);
        static readonly Color PanelBg = new Color(0.06f, 0.08f, 0.09f, 0.96f);

        [MenuItem("CrowdCounter/Generar escenas", priority = 0)]
        public static void BuildAll()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            Directory.CreateDirectory(ScenesDir);
            Directory.CreateDirectory(Root + "/Resources");
            Directory.CreateDirectory(Root + "/Models");
            Directory.CreateDirectory(SimImagesDir);
            Directory.CreateDirectory(SimMaterialsDir);
            AssetDatabase.Refresh();

            EnsureConfigAsset();
            UnityEngine.Object model = FindModelAsset("yolo26", "");

            BuildBootstrap();
            BuildCounterScene(ArPath, true, model);
            BuildCounterScene(SimPath, false, model);

            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(BootPath, true),
                new EditorBuildSettingsScene(ArPath, true),
                new EditorBuildSettingsScene(SimPath, true),
            };
            AssetDatabase.SaveAssets();
            EditorSceneManager.OpenScene(SimPath);

            string msg = "Escenas generadas en " + ScenesDir + ".";
            if (simImagesFound < SimFrameCount)
                msg += $"\n\nSimulación: {simImagesFound} de {SimFrameCount} cuadros tienen imagen. Copia imágenes con personas en " +
                       SimImagesDir + " y vuelve a generar.";
            if (!edgeSamFound)
                msg += "\n\nEdgeSAM no disponible: copia edge_sam_3x_encoder.onnx y edge_sam_3x_decoder.onnx en " + Root +
                       "/Models y vuelve a generar. YOLO26n funciona sin ellos.";
            if (model == null) msg += "\n\nFALTA EL MODELO: copia yolo26n.onnx en " + Root + "/Models y vuelve a generar.";
            EditorUtility.DisplayDialog("CrowdCounter", msg, "OK");
        }

        // ------------------------------------------------------------------ escenas

        static void BuildBootstrap()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            CreateCamera("Boot Camera", 60f);
            new GameObject("Bootstrapper").AddComponent<Bootstrapper>();
            EditorSceneManager.SaveScene(scene, BootPath);
        }

        static void BuildCounterScene(string path, bool ar, UnityEngine.Object model)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // ---- Cámaras
            Camera cam = null;
            Camera simRgbCamera = null;
            if (ar)
            {
                var origin = InstantiatePrefab("XR Origin (Viture)");
                if (origin != null) cam = origin.GetComponentInChildren<Camera>(true);
                if (cam == null)
                {
                    cam = CreateCamera("Main Camera (SUSTITUIR por XR Origin (Viture))", SimVerticalFov);
                    Debug.LogWarning("[CrowdCounter] No se encontró el prefab 'XR Origin (Viture)'. Importa el sample " +
                                     "Starter Assets del VITURE XR Plugin y vuelve a generar las escenas.");
                }
                InstantiatePrefab("Viture Quick Actions");
                AddVitureRgbCameraManager();
                AddInteractionSimulator(cam);
            }
            else
            {
                cam = BuildSimulationWorld(out simRgbCamera);
            }
            if (ar)
            {
                // Negro = transparente en gafas ópticas
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            }

            // ---- HUD
            HudController hud = BuildHud(cam, ar);

            // ---- Lógica
            var appGo = new GameObject("CrowdCounter App");
            var webcam = appGo.AddComponent<WebCamSource>();
            var viture = appGo.AddComponent<VitureRgbCameraSource>();
            var rig = appGo.AddComponent<CameraRig>();
            rig.webCam = webcam;
            rig.viture = viture;
            rig.simulation = !ar;
            if (simRgbCamera != null)
            {
                var sceneSource = appGo.AddComponent<SceneCameraSource>();
                sceneSource.captureCamera = simRgbCamera;
                rig.sceneCamera = sceneSource;
            }

            // Contadores: YOLO26n (por defecto) y EdgeSAM, en el orden del selector del HUD
            var yolo = appGo.AddComponent<YoloPersonDetector>();
            AssignAsset(yolo, "modelAsset", model);
            var edgeSam = appGo.AddComponent<EdgeSamPersonCounter>();
            AssignAsset(edgeSam, "encoderAsset", FindModelAsset("edge_sam", "encoder"));
            AssignAsset(edgeSam, "decoderAsset", FindModelAsset("edge_sam", "decoder"));
            edgeSamFound = edgeSam.HasModel;

            var app = appGo.AddComponent<CrowdCounterApp>();
            app.cameraRig = rig;
            app.detectors = new PersonDetectorBase[] { yolo, edgeSam };
            app.hud = hud;

            // ---- EventSystem
            var es = new GameObject("EventSystem", typeof(EventSystem));
            bool moduleAdded = false;
#if CC_XRI
            if (ar)
            {
                es.AddComponent<XRUIInputModule>();   // manos y rayos XR sobre el canvas
                moduleAdded = true;
            }
#endif
            if (!moduleAdded)
            {
#if ENABLE_INPUT_SYSTEM
                es.AddComponent<InputSystemUIInputModule>();
#else
                es.AddComponent<StandaloneInputModule>();
#endif
            }
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, path);
        }

        // ------------------------------------------------------------------ mundo de simulación

        /// <summary>
        /// Sala con 15 cuadros (5 en la pared del fondo y 5 en cada lateral), usuario móvil con
        /// las flechas y dos cámaras: la de las gafas (lo que ve el usuario) y la RGB simulada
        /// (lo que analiza el detector).
        /// </summary>
        static Camera BuildSimulationWorld(out Camera rgbCamera)
        {
            // Cuadros de 2,2 m de alto (hasta 3,9 m de ancho) separados 7 m entre centros: entre 3,5 y
            // 5,5 m de la pared, la cámara (79° x 50°) encuadra un único cuadro completo con su rótulo.
            const float spacing = 7f, viewDistance = 4f;
            const float pictureHeight = 2.2f, pictureMaxWidth = 3.9f, pictureCenterY = 1.9f;
            const float halfW = 18f, halfD = 18f, wallH = 5f, eye = 1.6f;

            // ---- Sala
            var room = new GameObject("Sim Room").transform;
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "Floor";
            floor.transform.SetParent(room, false);
            floor.transform.localScale = new Vector3(halfW * 0.2f, 1f, halfD * 0.2f);
            MakeWall(room, "Wall Back", new Vector3(0f, wallH / 2f, halfD + 0.1f), new Vector3(halfW * 2f, wallH, 0.2f));
            MakeWall(room, "Wall Left", new Vector3(-halfW - 0.1f, wallH / 2f, 0f), new Vector3(0.2f, wallH, halfD * 2f));
            MakeWall(room, "Wall Right", new Vector3(halfW + 0.1f, wallH / 2f, 0f), new Vector3(0.2f, wallH, halfD * 2f));

            var lightGo = new GameObject("Directional Light");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1f;
            lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            // ---- Cuadros
            string[] imagePaths = AssetDatabase.FindAssets("t:Texture2D", new[] { SimImagesDir })
                .Select(AssetDatabase.GUIDToAssetPath).Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Take(SimFrameCount).ToArray();
            foreach (string path in imagePaths)
            {
                // Sin reescalado a potencia de dos: la imagen conserva su tamaño y proporción reales
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer != null && importer.npotScale != TextureImporterNPOTScale.None)
                {
                    importer.npotScale = TextureImporterNPOTScale.None;
                    importer.SaveAndReimport();
                }
            }
            Texture2D[] images = imagePaths.Select(AssetDatabase.LoadAssetAtPath<Texture2D>).Where(t => t != null).ToArray();
            simImagesFound = images.Length;

            Material border = MakeUnlitMaterial("FrameBorder", null, new Color(0.08f, 0.07f, 0.06f));
            Material empty = MakeUnlitMaterial("FrameEmpty", null, new Color(0.45f, 0.45f, 0.45f));
            var frames = new GameObject("Sim Pictures").transform;
            for (int i = 0; i < SimFrameCount; i++)
            {
                Vector3 pos; float yaw;
                int slot = i % 5;
                if (i < 5) { pos = new Vector3((slot - 2) * spacing, pictureCenterY, halfD - 0.02f); yaw = 0f; }              // fondo
                else if (i < 10) { pos = new Vector3(-halfW + 0.02f, pictureCenterY, (slot - 2) * spacing); yaw = -90f; } // izquierda
                else { pos = new Vector3(halfW - 0.02f, pictureCenterY, (slot - 2) * spacing); yaw = 90f; }               // derecha

                Texture2D tex = i < images.Length ? images[i] : null;
                float height = pictureHeight;
                float width = tex != null
                    ? Mathf.Clamp(height * tex.width / Mathf.Max(1, tex.height), 1.5f, pictureMaxWidth)
                    : 3.3f;

                var holder = new GameObject($"Picture {i + 1:00}").transform;
                holder.SetParent(frames, false);
                holder.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));

                var back = MakeQuad("Border", holder, new Vector3(0f, 0f, 0.01f), new Vector2(width + 0.2f, height + 0.2f), border);
                var picture = MakeQuad("Image", holder, Vector3.zero, new Vector2(width, height),
                    tex != null ? MakeUnlitMaterial($"Picture{i + 1:00}", tex, Color.white) : empty);

                var frame = picture.AddComponent<SimPictureFrame>();
                frame.imageName = tex != null ? tex.name : "";
                // Sin imagen: 0 personas (control negativo). Con imagen: sufijo _NN del nombre.
                frame.realCount = tex != null ? ParseRealCount(tex.name) : 0;
                if (tex != null && frame.realCount < 0)
                    Debug.LogWarning($"[CrowdCounter] '{tex.name}' no indica el número de personas (sufijo _NN): su valor real se pedirá a mano.");

                // Rótulo bajo el cuadro con el número real de personas
                frame.label = MakeFrameLabel(holder, height, border);
                frame.UpdateLabel();
            }

            // ---- Usuario y cámaras
            var rig = new GameObject("Sim User");
            // Posición inicial: frente al cuadro central del fondo, a la distancia de encuadre
            rig.transform.position = new Vector3(0f, 0f, halfD - viewDistance);
            var glasses = CreateCamera("Sim Glasses Camera", SimVerticalFov);
            glasses.transform.SetParent(rig.transform, false);
            glasses.transform.localPosition = new Vector3(0f, eye, 0f);
            glasses.clearFlags = CameraClearFlags.SolidColor;
            glasses.backgroundColor = new Color(0.62f, 0.68f, 0.74f);

            var rgbGo = new GameObject("Sim RGB Camera");
            rgbGo.transform.SetParent(glasses.transform, false);
            rgbCamera = rgbGo.AddComponent<Camera>();
            rgbCamera.fieldOfView = SimRgbVerticalFov;
            rgbCamera.nearClipPlane = 0.05f;
            rgbCamera.farClipPlane = 100f;
            rgbCamera.clearFlags = CameraClearFlags.SolidColor;
            rgbCamera.backgroundColor = glasses.backgroundColor;
            rgbCamera.cullingMask = ~(1 << UiLayer);      // el HUD no entra en la imagen analizada
            if (!SimLabelsInAnalysedImage) rgbCamera.cullingMask &= ~(1 << SimLabelLayer);
            rgbCamera.depth = -10;
            rgbCamera.enabled = false;                    // la activa SceneCameraSource al asignarle su textura

            var move = rig.AddComponent<SimMovementController>();
            move.head = glasses.transform;
            // 2 m de margen: el HUD flota a 1,5 m y no debe atravesar las paredes
            move.limitsX = new Vector2(-halfW + 2f, halfW - 2f);
            move.limitsZ = new Vector2(-halfD + 2f, halfD - 2f);
            return glasses;
        }

        /// <summary>Placa oscura con texto blanco, centrada bajo el cuadro.</summary>
        static TextMesh MakeFrameLabel(Transform holder, float pictureHeight, Material plateMaterial)
        {
            float y = -(pictureHeight / 2f + 0.38f);
            int layer = SimLabelsInAnalysedImage ? 0 : SimLabelLayer;

            var plate = MakeQuad("Label Plate", holder, new Vector3(0f, y, 0.005f), new Vector2(2.2f, 0.44f), plateMaterial);
            plate.layer = layer;

            var go = new GameObject("Label");
            go.layer = layer;
            go.transform.SetParent(holder, false);
            go.transform.localPosition = new Vector3(0f, y, -0.005f);     // por delante de la placa
            var text = go.AddComponent<TextMesh>();
            text.font = DefaultFont;
            text.fontSize = 64;
            text.characterSize = 0.05f;                                   // letras de unos 32 cm de alto
            text.anchor = TextAnchor.MiddleCenter;
            text.alignment = TextAlignment.Center;
            text.color = Color.white;
            go.GetComponent<MeshRenderer>().sharedMaterial = DefaultFont.material;
            return text;
        }

        static int ParseRealCount(string name)
        {
            var m = System.Text.RegularExpressions.Regex.Match(name, @"_(\d{1,3})$");
            return m.Success ? int.Parse(m.Groups[1].Value) : -1;
        }

        static void MakeWall(Transform parent, string name, Vector3 position, Vector3 size)
        {
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = name;
            wall.transform.SetParent(parent, false);
            wall.transform.position = position;
            wall.transform.localScale = size;
        }

        static GameObject MakeQuad(string name, Transform parent, Vector3 localPosition, Vector2 size, Material material)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = name;
            UnityEngine.Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.transform.SetParent(parent, false);
            quad.transform.localPosition = localPosition;
            quad.transform.localScale = new Vector3(size.x, size.y, 1f);
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return quad;
        }

        /// <summary>Material sin iluminación (la imagen se ve tal cual), guardado como asset.</summary>
        static Material MakeUnlitMaterial(string name, Texture2D texture, Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find(texture != null ? "Unlit/Texture" : "Unlit/Color");
            string path = $"{SimMaterialsDir}/{name}.mat";
            AssetDatabase.DeleteAsset(path);
            var mat = new Material(shader) { name = name };
            if (texture != null) mat.mainTexture = texture;
            if (mat.HasProperty("_BaseColor") || mat.HasProperty("_Color")) mat.color = color;
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        // ------------------------------------------------------------------ HUD

        static HudController BuildHud(Camera cam, bool ar)
        {
            var canvasGo = new GameObject("HUD Canvas", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.layer = UiLayer;
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = cam;
            canvasGo.GetComponent<CanvasScaler>().dynamicPixelsPerUnit = 2f;
            ((RectTransform)canvasGo.transform).sizeDelta = new Vector2(1920f, 1200f);
#if CC_XRI
            canvasGo.AddComponent<TrackedDeviceGraphicRaycaster>();
#endif
            // Línea de diagnóstico de manos/rayo: apagada; actívala (show) en el Inspector si hace falta
            if (ar) canvasGo.AddComponent<XrInputDiagnostics>().show = false;
            var placement = canvasGo.AddComponent<HudPlacement>();
            placement.targetCamera = cam;
            // Panel fijo en la pantalla (pegado a la cabeza) en las dos escenas; solo la imagen de la
            // cámara cambia con lo que se mira. Se navega únicamente con el puntero.
            placement.mode = HudPlacement.Mode.HeadLocked;
            placement.handGap = 0f;           // simulación: distancia fija
            if (ar)
            {
                // Cerca, al alcance de la mano: el láser es corto y el puntero se controla mejor.
                // Algo más pequeño para que los bordes y esquinas (mover / redimensionar) queden a la vista.
                placement.distance = 0.6f;    // distancia inicial; después el panel se sitúa a handGap de la mano
                placement.handGap = 0.20f;
                placement.viewFill = 0.76f;
                // Algo por encima del centro: la parte baja de la vista de las gafas quedaba cortada
                placement.startOffsetView = new Vector2(0f, 0.12f);
            }

            var hud = canvasGo.AddComponent<HudController>();
            Transform root = canvasGo.transform;

            // ===== Izquierda: recuadro de captura, 70 % del ancho =====
            var left = MakeRect("Capture Frame (70%)", root, new Vector2(0f, 0f), new Vector2(0.70f, 1f),
                new Vector2(16f, 16f), new Vector2(-8f, -16f));
            var frame = left.gameObject.AddComponent<RectOutline>();
            frame.color = FrameOrange;       // marco del recuadro de captura; las cajas de detección siguen en verde
            frame.thickness = 4f;
            frame.raycastTarget = false;

            var holder = MakeRect("Preview Holder", left, Vector2.zero, Vector2.one, new Vector2(12f, 12f), new Vector2(-12f, -12f));

            hud.noSignalText = Label("No Signal", holder, "Esperando imagen de cámara…", 40, Color.white,
                TextAnchor.MiddleCenter, Vector2.zero, Vector2.one);

            var previewRt = MakeRect("Camera Preview", holder, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var preview = previewRt.gameObject.AddComponent<RawImage>();
            preview.raycastTarget = false;
            preview.enabled = false;
            var fitter = previewRt.gameObject.AddComponent<AspectRatioFitter>();
            fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            fitter.aspectRatio = 16f / 9f;

            var overlayRt = MakeRect("Detections (green boxes)", previewRt, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var overlay = overlayRt.gameObject.AddComponent<DetectionOverlay>();
            overlay.color = Green;
            overlay.thickness = 5f;
            overlay.raycastTarget = false;

            hud.preview = preview;
            hud.previewFitter = fitter;
            hud.overlay = overlay;

            // ===== Derecha: contador + botón, 30 % del ancho =====
            var right = MakeRect("Right Panel (30%)", root, new Vector2(0.70f, 0f), new Vector2(1f, 1f),
                new Vector2(8f, 16f), new Vector2(-16f, -16f));
            if (!ar)
            {
                // Simulación: fondo opaco, para que la sala no se vea a través del panel.
                // En las gafas no hace falta: lo oscuro es transparente en una pantalla óptica.
                var rightBg = right.gameObject.AddComponent<Image>();
                rightBg.color = new Color(0.06f, 0.08f, 0.09f, 1f);
                rightBg.raycastTarget = false;
            }

            Label("Counter Title", right, "Personas detectadas", 48, Color.white, TextAnchor.MiddleCenter,
                new Vector2(0f, 0.90f), new Vector2(1f, 0.99f));

            var counter = Label("Counter", right, "0", 260, Green, TextAnchor.MiddleCenter,
                new Vector2(0f, 0.62f), new Vector2(1f, 0.90f));
            counter.fontStyle = FontStyle.Bold;
            counter.resizeTextForBestFit = true;      // nunca por debajo de 48
            counter.resizeTextMinSize = 48;
            counter.resizeTextMaxSize = 300;
            hud.counterText = counter;

            // Selector de modelo: el vivo y la captura actúan sobre el seleccionado
            Color idle = new Color(0.2f, 0.24f, 0.26f, 1f);
            Label("Model Title", right, "Modelo del contador", 26, new Color(0.8f, 0.85f, 0.85f), TextAnchor.MiddleCenter,
                new Vector2(0f, 0.575f), new Vector2(1f, 0.615f));
            var modelA = MakeButton("Model Button 1", right, "YOLO26n", 32, Green, Color.black,
                new Vector2(0.05f, 0.50f), new Vector2(0.49f, 0.57f), out Text modelALabel);
            var modelB = MakeButton("Model Button 2", right, "EdgeSAM", 32, idle, Color.white,
                new Vector2(0.51f, 0.50f), new Vector2(0.95f, 0.57f), out Text modelBLabel);
            hud.modelButtons = new[] { modelA, modelB };
            hud.modelButtonLabels = new[] { modelALabel, modelBLabel };
            hud.modelSelectedColor = Green;
            hud.modelIdleColor = idle;

            var capture = MakeButton("Capture Button", right, "CAPTURAR Y ENVIAR", 44, Green, Color.black,
                new Vector2(0.05f, 0.33f), new Vector2(0.95f, 0.47f), out Text captureLabel);
            captureLabel.fontStyle = FontStyle.Bold;
            hud.captureButton = capture;
            hud.captureButtonLabel = captureLabel;

            var status = Label("Status", right, "", 28, Color.white, TextAnchor.UpperCenter,
                new Vector2(0.04f, 0.16f), new Vector2(0.96f, 0.31f));
            hud.statusText = status;

            // Cámara en uso: solo en la escena de simulación
            if (!ar)
            {
                var camLabel = Label("Camera Label", right, "Cámara: …", 24, new Color(0.8f, 0.85f, 0.85f), TextAnchor.MiddleCenter,
                    new Vector2(0.02f, 0.10f), new Vector2(0.98f, 0.15f));
                camLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
                camLabel.resizeTextForBestFit = true;
                camLabel.resizeTextMinSize = 14;
                camLabel.resizeTextMaxSize = 24;
                hud.cameraText = camLabel;
            }

            hud.settingsButton = MakeButton("Settings Button", right, "Servicio AWS", 30, idle, Color.white,
                new Vector2(0.05f, 0.02f), new Vector2(0.95f, 0.09f), out _);

            // ===== Panel de dato real (oculto; aparece tras analizar la captura) =====
            BuildGroundTruthPanel(right, hud);

            // ===== Panel de configuración (oculto) =====
            hud.settingsPanel = BuildSettingsPanel(root);

            SetLayerRecursively(canvasGo, UiLayer);
            return hud;
        }

        static void BuildGroundTruthPanel(Transform right, HudController hud)
        {
            var panelRt = MakeRect("Ground Truth Panel", right, new Vector2(0f, 0f), new Vector2(1f, 0.49f), Vector2.zero, Vector2.zero);
            panelRt.gameObject.AddComponent<Image>().color = PanelBg;
            var outline = MakeRect("Outline", panelRt, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero).gameObject.AddComponent<RectOutline>();
            outline.color = Color.white;
            outline.thickness = 2f;
            outline.raycastTarget = false;

            Label("Title", panelRt, "¿Cuántas personas ves?", 36, Color.white, TextAnchor.MiddleCenter,
                new Vector2(0.02f, 0.84f), new Vector2(0.98f, 0.98f));
            var value = Label("Value", panelRt, "0", 150, Color.white, TextAnchor.MiddleCenter,
                new Vector2(0.02f, 0.52f), new Vector2(0.98f, 0.84f));
            value.fontStyle = FontStyle.Bold;
            value.resizeTextForBestFit = true;
            value.resizeTextMinSize = 48;
            value.resizeTextMaxSize = 170;
            hud.groundTruthValue = value;

            Color grey = new Color(0.2f, 0.24f, 0.26f, 1f);
            hud.gtMinus5 = MakeButton("Minus5", panelRt, "-5", 44, grey, Color.white, new Vector2(0.03f, 0.30f), new Vector2(0.25f, 0.50f), out _);
            hud.gtMinus1 = MakeButton("Minus1", panelRt, "-1", 44, grey, Color.white, new Vector2(0.27f, 0.30f), new Vector2(0.49f, 0.50f), out _);
            hud.gtPlus1 = MakeButton("Plus1", panelRt, "+1", 44, grey, Color.white, new Vector2(0.51f, 0.30f), new Vector2(0.73f, 0.50f), out _);
            hud.gtPlus5 = MakeButton("Plus5", panelRt, "+5", 44, grey, Color.white, new Vector2(0.75f, 0.30f), new Vector2(0.97f, 0.50f), out _);
            hud.gtSend = MakeButton("Send", panelRt, "ENVIAR", 40, Green, Color.black, new Vector2(0.03f, 0.05f), new Vector2(0.60f, 0.25f), out _);
            hud.gtSkip = MakeButton("Skip", panelRt, "Sin dato", 30, grey, Color.white, new Vector2(0.63f, 0.05f), new Vector2(0.97f, 0.25f), out _);

            hud.groundTruthPanel = panelRt.gameObject;
            panelRt.gameObject.SetActive(false);
        }

        static SettingsPanel BuildSettingsPanel(Transform root)
        {
            var panelRt = MakeRect("Settings Panel", root, new Vector2(0.04f, 0.08f), new Vector2(0.66f, 0.92f), Vector2.zero, Vector2.zero);
            var bg = panelRt.gameObject.AddComponent<Image>();
            bg.color = PanelBg;
            var outline = MakeRect("Outline", panelRt, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero).gameObject.AddComponent<RectOutline>();
            outline.color = Color.white;
            outline.thickness = 2f;
            outline.raycastTarget = false;

            var panel = panelRt.gameObject.AddComponent<SettingsPanel>();

            Label("Title", panelRt, "Servicio AWS API Gateway", 44, Color.white, TextAnchor.MiddleLeft,
                new Vector2(0.04f, 0.88f), new Vector2(0.96f, 0.98f));

            string[] labels = { "URL base del stage", "Ruta", "API key", "Id. del dispositivo", "Confianza mínima (0-1)" };
            var fields = new InputField[labels.Length];
            float top = 0.86f, rowH = 0.125f;
            for (int i = 0; i < labels.Length; i++)
            {
                float y1 = top - i * rowH, y0 = y1 - rowH + 0.02f;
                Label(labels[i] + " Label", panelRt, labels[i], 28, new Color(0.8f, 0.85f, 0.85f), TextAnchor.MiddleLeft,
                    new Vector2(0.04f, y0), new Vector2(0.34f, y1));
                fields[i] = MakeInput(labels[i], panelRt, new Vector2(0.35f, y0 + 0.01f), new Vector2(0.96f, y1 - 0.01f), i == 2);
            }
            panel.urlField = fields[0];
            panel.pathField = fields[1];
            panel.apiKeyField = fields[2];
            panel.deviceIdField = fields[3];
            panel.confidenceField = fields[4];

            panel.resultText = Label("Result", panelRt, "", 28, Color.white, TextAnchor.MiddleLeft,
                new Vector2(0.04f, 0.15f), new Vector2(0.96f, 0.23f));

            panel.testButton = MakeButton("Test", panelRt, "Probar conexión", 30, new Color(0.2f, 0.24f, 0.26f), Color.white,
                new Vector2(0.04f, 0.03f), new Vector2(0.36f, 0.13f), out _);
            panel.saveButton = MakeButton("Save", panelRt, "Guardar", 30, Green, Color.black,
                new Vector2(0.38f, 0.03f), new Vector2(0.66f, 0.13f), out _);
            panel.closeButton = MakeButton("Close", panelRt, "Cerrar", 30, new Color(0.2f, 0.24f, 0.26f), Color.white,
                new Vector2(0.68f, 0.03f), new Vector2(0.96f, 0.13f), out _);

            panelRt.gameObject.SetActive(false);
            return panel;
        }

        // ------------------------------------------------------------------ utilidades de UI

        static Font DefaultFont => Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        static RectTransform MakeRect(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax,
            Vector2 offsetMin, Vector2 offsetMax)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = UiLayer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
            return rt;
        }

        static Text Label(string name, Transform parent, string text, int size, Color color, TextAnchor align,
            Vector2 anchorMin, Vector2 anchorMax)
        {
            var rt = MakeRect(name, parent, anchorMin, anchorMax, Vector2.zero, Vector2.zero);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = DefaultFont;
            t.text = text;
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        static Button MakeButton(string name, Transform parent, string label, int fontSize, Color bg, Color fg,
            Vector2 anchorMin, Vector2 anchorMax, out Text labelText)
        {
            var rt = MakeRect(name, parent, anchorMin, anchorMax, Vector2.zero, Vector2.zero);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = bg;
            var button = rt.gameObject.AddComponent<Button>();
            button.targetGraphic = img;
            var colors = button.colors;
            colors.highlightedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
            colors.pressedColor = new Color(0.55f, 0.55f, 0.55f, 1f);
            colors.disabledColor = new Color(0.4f, 0.4f, 0.4f, 0.7f);
            button.colors = colors;
            labelText = Label("Label", rt, label, fontSize, fg, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one);
            labelText.resizeTextForBestFit = true;
            labelText.resizeTextMinSize = 18;
            labelText.resizeTextMaxSize = fontSize;

            // Marco blanco al apuntar el botón (ratón o rayo de la mano) y reducción al pulsarlo
            var hover = MakeRect("Hover Outline", rt, Vector2.zero, Vector2.one, new Vector2(-5f, -5f), new Vector2(5f, 5f))
                .gameObject.AddComponent<RectOutline>();
            hover.color = Color.white;
            hover.thickness = 5f;
            hover.raycastTarget = false;
            hover.enabled = false;
            rt.gameObject.AddComponent<ButtonHoverFeedback>().outline = hover;
            return button;
        }

        static InputField MakeInput(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax, bool password)
        {
            var rt = MakeRect(name + " Input", parent, anchorMin, anchorMax, Vector2.zero, Vector2.zero);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = new Color(0.16f, 0.19f, 0.21f, 1f);

            var textRt = MakeRect("Text", rt, Vector2.zero, Vector2.one, new Vector2(12f, 4f), new Vector2(-12f, -4f));
            var text = textRt.gameObject.AddComponent<Text>();
            text.font = DefaultFont;
            text.fontSize = 26;
            text.color = Color.white;
            text.alignment = TextAnchor.MiddleLeft;
            text.supportRichText = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;

            var field = rt.gameObject.AddComponent<InputField>();
            field.targetGraphic = img;
            field.textComponent = text;
            field.lineType = InputField.LineType.SingleLine;
            if (password) field.contentType = InputField.ContentType.Password;
            field.caretColor = Color.white;
            field.selectionColor = new Color(0f, 0.7f, 0.3f, 0.5f);
            return field;
        }

        static void SetLayerRecursively(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform child in go.transform) SetLayerRecursively(child.gameObject, layer);
        }

        // ------------------------------------------------------------------ utilidades de escena

        static Camera CreateCamera(string name, float verticalFov)
        {
            var go = new GameObject(name) { tag = "MainCamera" };
            var cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 100f;
            cam.fieldOfView = verticalFov;
            go.AddComponent<AudioListener>();
            return cam;
        }

        static GameObject InstantiatePrefab(string exactName)
        {
            foreach (string guid in AssetDatabase.FindAssets($"\"{exactName}\" t:Prefab"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(p) != exactName) continue;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (prefab == null) continue;
                Debug.Log($"[CrowdCounter] Prefab añadido: {p}");
                return (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            }
            return null;
        }

        /// <summary>
        /// Añade el simulador de manos del SDK (sample "Interaction Simulator") para probar el
        /// rayo y el pellizco en el Editor sin gafas. El objeto lleva la etiqueta EditorOnly,
        /// así que no entra en la compilación para las gafas.
        /// </summary>
        static void AddInteractionSimulator(Camera cam)
        {
            var sim = InstantiatePrefab("Viture Interaction Simulator");
            if (sim == null)
            {
                Debug.LogWarning("[CrowdCounter] Simulador de manos no añadido: importa el sample 'Interaction Simulator' " +
                                 "(Package Manager > VITURE XR Plugin > Samples) y vuelve a generar las escenas.");
                return;
            }
            sim.tag = "EditorOnly";
            foreach (var mb in sim.GetComponents<MonoBehaviour>())
            {
                if (mb == null) continue;
                var so = new SerializedObject(mb);
                var prop = so.FindProperty("m_MainCamera");
                if (prop == null) continue;
                prop.objectReferenceValue = cam;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            sim.AddComponent<HandSimulatorUiBridge>();
            Debug.Log("[CrowdCounter] Simulador de manos añadido a 01_ARCounter (solo Editor). " +
                      "En Play: Q/E activan las manos, el ratón apunta y el clic izquierdo pellizca.");
        }

        /// <summary>Añade el VitureRGBCameraManager del SDK (prefab si existe; si no, el componente).</summary>
        static void AddVitureRgbCameraManager()
        {
            Type managerType = TypeCache.GetTypesDerivedFrom<MonoBehaviour>()
                .FirstOrDefault(t => t.Name == "VitureRGBCameraManager");
            if (managerType == null)
            {
                Debug.LogWarning("[CrowdCounter] No se encontró VitureRGBCameraManager. ¿Está instalado el VITURE XR SDK (0.8.0 o superior)?");
                return;
            }
            foreach (string guid in AssetDatabase.FindAssets("RGB t:Prefab"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (prefab != null && prefab.GetComponentInChildren(managerType, true) != null)
                {
                    PrefabUtility.InstantiatePrefab(prefab);
                    Debug.Log($"[CrowdCounter] Prefab de cámara RGB añadido: {p}");
                    return;
                }
            }
            new GameObject("Viture RGB Camera Manager").AddComponent(managerType);
            Debug.Log("[CrowdCounter] Componente VitureRGBCameraManager añadido (no se encontró su prefab).");
        }

        static void EnsureConfigAsset()
        {
            string path = Root + "/Resources/" + CrowdCounterConfigAsset.ResourceName + ".asset";
            if (AssetDatabase.LoadAssetAtPath<CrowdCounterConfigAsset>(path) != null) return;
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<CrowdCounterConfigAsset>(), path);
        }

        /// <summary>Primer modelo de la carpeta Models cuyo nombre contiene los dos textos.</summary>
        static UnityEngine.Object FindModelAsset(string search, string mustContain)
        {
            foreach (string guid in AssetDatabase.FindAssets(search, new[] { Root + "/Models" }))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (!p.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) &&
                    !p.EndsWith(".sentis", StringComparison.OrdinalIgnoreCase)) continue;
                if (Path.GetFileName(p).IndexOf(mustContain, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var asset = AssetDatabase.LoadMainAssetAtPath(p);
                if (asset != null) return asset;
            }
            return null;
        }

        static void AssignAsset(Component component, string property, UnityEngine.Object asset)
        {
            if (asset == null) return;
            var so = new SerializedObject(component);
            so.FindProperty(property).objectReferenceValue = asset;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}

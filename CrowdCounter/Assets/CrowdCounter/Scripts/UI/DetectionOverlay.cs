using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace CrowdCounter
{
    /// <summary>
    /// Dibuja el contorno de todas las detecciones en una sola malla de UI.
    /// Debe ser hijo de la vista previa y ocupar exactamente su rectángulo.
    /// </summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public class DetectionOverlay : MaskableGraphic
    {
        [Tooltip("Grosor de línea en unidades del canvas.")]
        public float thickness = 5f;

        readonly List<Detection> boxes = new List<Detection>();

        public void SetDetections(IReadOnlyList<Detection> detections)
        {
            boxes.Clear();
            if (detections != null)
                for (int i = 0; i < detections.Count; i++) boxes.Add(detections[i]);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            for (int i = 0; i < boxes.Count; i++)
            {
                var b = boxes[i];
                float xMin = r.xMin + b.x * r.width;
                float xMax = xMin + b.w * r.width;
                float yMax = r.yMax - b.y * r.height;      // la imagen tiene el origen arriba
                float yMin = yMax - b.h * r.height;
                AddOutline(vh, xMin, yMin, xMax, yMax, thickness, color);
            }
        }

        public static void AddOutline(VertexHelper vh, float xMin, float yMin, float xMax, float yMax,
            float t, Color32 c)
        {
            AddQuad(vh, xMin, yMax - t, xMax, yMax, c);         // arriba
            AddQuad(vh, xMin, yMin, xMax, yMin + t, c);         // abajo
            AddQuad(vh, xMin, yMin + t, xMin + t, yMax - t, c); // izquierda
            AddQuad(vh, xMax - t, yMin + t, xMax, yMax - t, c); // derecha
        }

        static void AddQuad(VertexHelper vh, float x0, float y0, float x1, float y1, Color32 c)
        {
            int i = vh.currentVertCount;
            vh.AddVert(new Vector3(x0, y0), c, Vector2.zero);
            vh.AddVert(new Vector3(x0, y1), c, Vector2.zero);
            vh.AddVert(new Vector3(x1, y1), c, Vector2.zero);
            vh.AddVert(new Vector3(x1, y0), c, Vector2.zero);
            vh.AddTriangle(i, i + 1, i + 2);
            vh.AddTriangle(i, i + 2, i + 3);
        }
    }
}

using UnityEngine;
using UnityEngine.UI;

namespace CrowdCounter
{
    /// <summary>Marco (solo contorno) del propio RectTransform. Se usa para el recuadro de captura.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public class RectOutline : MaskableGraphic
    {
        public float thickness = 4f;

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            DetectionOverlay.AddOutline(vh, r.xMin, r.yMin, r.xMax, r.yMax, thickness, color);
        }
    }
}

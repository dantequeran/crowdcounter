using System.Collections.Generic;
using UnityEngine;

namespace CrowdCounter
{
    /// <summary>
    /// Cuadro de la simulación con una imagen de personas. Guarda cuántas personas hay
    /// realmente en la imagen, lo que permite conocer el valor real sin preguntar al usuario.
    /// Va en el Quad que muestra la imagen.
    /// </summary>
    public class SimPictureFrame : MonoBehaviour
    {
        [Tooltip("Personas que hay en la imagen. -1 = desconocido.")]
        public int realCount = -1;
        public string imageName;
        [Tooltip("Rótulo bajo el cuadro que muestra el número real de personas.")]
        public TextMesh label;

        static readonly List<SimPictureFrame> All = new List<SimPictureFrame>();
        static readonly Vector3[] Corners =
        {
            new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
            new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f)
        };

        void OnEnable()
        {
            All.Add(this);
            UpdateLabel();
        }

        // Al cambiar "realCount" en el Inspector, el rótulo se actualiza solo
        void OnValidate() => UpdateLabel();

        public static string LabelText(int count)
        {
            if (count < 0) return "? personas";
            return count == 1 ? "1 persona" : count + " personas";
        }

        public void UpdateLabel()
        {
            if (label != null) label.text = LabelText(realCount);
        }

        void OnDisable() => All.Remove(this);

        /// <summary>Número de esquinas del cuadro dentro del encuadre de la cámara (0 a 4).</summary>
        int CornersInView(Camera cam)
        {
            // El Quad solo se ve por una cara
            if (Vector3.Dot(transform.forward, cam.transform.position - transform.position) >= 0f) return 0;
            int inside = 0;
            foreach (var c in Corners)
            {
                Vector3 v = cam.WorldToViewportPoint(transform.TransformPoint(c));
                if (v.z > cam.nearClipPlane && v.x >= 0f && v.x <= 1f && v.y >= 0f && v.y <= 1f) inside++;
            }
            return inside;
        }

        /// <summary>
        /// Valor real de lo que encuadra la cámara: suma de las personas de los cuadros
        /// que se ven enteros. Devuelve -1 si no se puede saber con certeza: hay algún cuadro
        /// cortado por el borde del encuadre, o alguno visible sin recuento conocido.
        /// No tiene en cuenta oclusiones entre objetos.
        /// </summary>
        public static int RealCountInView(Camera cam, out int framesInView)
        {
            framesInView = 0;
            if (cam == null) return -1;
            int total = 0;
            bool uncertain = false;
            foreach (var f in All)
            {
                int corners = f.CornersInView(cam);
                if (corners == 0) continue;
                if (corners < 4) { uncertain = true; continue; }
                framesInView++;
                if (f.realCount < 0) uncertain = true;
                else total += f.realCount;
            }
            return uncertain ? -1 : total;
        }
    }
}

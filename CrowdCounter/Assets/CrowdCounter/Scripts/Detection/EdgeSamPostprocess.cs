using System;
using System.Collections.Generic;

namespace CrowdCounter
{
    /// <summary>Filtro geométrico que decide si un segmento "tiene forma de persona".</summary>
    [Serializable]
    public class EdgeSamShapeFilter
    {
        /// <summary>Calidad mínima de la máscara que predice el propio modelo (0..1).</summary>
        public float scoreThreshold = 0.70f;
        /// <summary>Proporción alto/ancho de la caja: una persona de pie es más alta que ancha.</summary>
        public float minAspect = 1.2f;
        public float maxAspect = 6.0f;
        /// <summary>Área de la caja respecto a la imagen.</summary>
        public float minBoxArea = 0.003f;
        public float maxBoxArea = 0.35f;
        /// <summary>Parte de la caja que ocupa la máscara.</summary>
        public float minFill = 0.35f;
        /// <summary>Solape (IoU) a partir del cual dos segmentos se consideran el mismo.</summary>
        public float duplicateIou = 0.5f;
        /// <summary>Un segmento contenido en otro mayor en esta proporción se descarta (parte de la persona).</summary>
        public float containment = 0.8f;
    }

    /// <summary>
    /// Convierte las máscaras de EdgeSAM en un recuento (C# puro, sin dependencias de Unity).
    ///
    /// EdgeSAM segmenta objetos pero NO los clasifica: no sabe qué es una persona. Aquí se
    /// cuentan los segmentos cuya forma es compatible con una persona de pie. Es una heurística.
    /// </summary>
    public static class EdgeSamPostprocess
    {
        /// <summary>
        /// Examina las máscaras devueltas para un punto y elige, entre las que superan el filtro,
        /// la de mayor superficie (el objeto completo, no una parte).
        /// </summary>
        /// <param name="masks">Logits (1, n, mh, mw) aplanados. Píxel de objeto si logit mayor que 0.</param>
        /// <param name="scores">Calidad predicha de cada una de las n máscaras.</param>
        /// <param name="lb">Encaje de la imagen en la entrada cuadrada del modelo.</param>
        /// <param name="anyScored">Alguna máscara superó el umbral de calidad (candidata).</param>
        public static bool TryPickPersonLike(float[] masks, float[] scores, int n, int mh, int mw,
            in LetterboxInfo lb, EdgeSamShapeFilter f, out Detection best, out bool anyScored)
        {
            best = default(Detection);
            anyScored = false;
            if (masks == null || scores == null || n <= 0 || masks.Length < n * mh * mw || scores.Length < n) return false;

            // Región de la máscara que corresponde a la imagen (sin el relleno)
            float sx = mw / (float)lb.size, sy = mh / (float)lb.size;
            int x0 = Math.Max(0, (int)Math.Floor(lb.padX * sx));
            int y0 = Math.Max(0, (int)Math.Floor(lb.padY * sy));
            int x1 = Math.Min(mw, (int)Math.Ceiling((lb.padX + lb.contentW) * sx));
            int y1 = Math.Min(mh, (int)Math.Ceiling((lb.padY + lb.contentH) * sy));
            int cw = x1 - x0, ch = y1 - y0;
            if (cw <= 0 || ch <= 0) return false;

            // Con varias máscaras, la 0 es la salida "única"; las demás, las tres alternativas
            // (parte, objeto, conjunto). Para un solo punto se usan las alternativas.
            int first = n > 1 ? 1 : 0;
            int bestCount = 0;
            bool found = false;
            for (int m = first; m < n; m++)
            {
                float score = scores[m];
                if (float.IsNaN(score) || score < f.scoreThreshold) continue;
                anyScored = true;

                int o = m * mh * mw, count = 0;
                int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
                for (int y = y0; y < y1; y++)
                {
                    int row = o + y * mw;
                    for (int x = x0; x < x1; x++)
                    {
                        if (masks[row + x] <= 0f) continue;
                        count++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
                if (count == 0) continue;

                int bw = maxX - minX + 1, bh = maxY - minY + 1;
                float w = bw / (float)cw, h = bh / (float)ch;
                float aspect = bh / (float)bw;                 // misma escala en x e y: es la de la imagen
                float fill = count / (float)(bw * bh);
                float area = w * h;
                if (aspect < f.minAspect || aspect > f.maxAspect) continue;
                if (area < f.minBoxArea || area > f.maxBoxArea) continue;
                if (fill < f.minFill) continue;
                if (count <= bestCount) continue;

                bestCount = count;
                found = true;
                best = new Detection
                {
                    x = (minX - x0) / (float)cw, y = (minY - y0) / (float)ch, w = w, h = h,
                    confidence = Math.Min(1f, Math.Max(0f, score))
                };
            }
            return found;
        }

        /// <summary>
        /// Elimina duplicados (el mismo objeto encontrado desde varios puntos) y partes
        /// contenidas en un segmento mayor. Se conserva siempre el mayor.
        /// </summary>
        public static void Suppress(List<Detection> dets, EdgeSamShapeFilter f)
        {
            if (dets.Count < 2) return;
            dets.Sort((a, b) => (b.w * b.h).CompareTo(a.w * a.h));
            for (int i = 0; i < dets.Count; i++)
            {
                for (int j = dets.Count - 1; j > i; j--)
                {
                    Detection a = dets[i], b = dets[j];
                    float ix = Math.Max(0f, Math.Min(a.x + a.w, b.x + b.w) - Math.Max(a.x, b.x));
                    float iy = Math.Max(0f, Math.Min(a.y + a.h, b.y + b.h) - Math.Max(a.y, b.y));
                    float inter = ix * iy;
                    if (inter <= 0f) continue;
                    float areaB = b.w * b.h;
                    float union = a.w * a.h + areaB - inter;
                    bool duplicate = union > 0f && inter / union > f.duplicateIou;
                    bool contained = areaB > 0f && inter / areaB > f.containment;
                    if (!duplicate && !contained) continue;
                    if (duplicate && b.confidence > a.confidence)
                    {
                        a.confidence = b.confidence;      // se conserva la caja mayor con la mejor calidad
                        dets[i] = a;
                    }
                    dets.RemoveAt(j);
                }
            }
        }

        /// <summary>Puntos de consulta: rejilla regular dentro de la imagen, en píxeles de la entrada.</summary>
        public static void GridPoints(in LetterboxInfo lb, int side, List<float> xy)
        {
            xy.Clear();
            for (int j = 0; j < side; j++)
            {
                for (int i = 0; i < side; i++)
                {
                    xy.Add(lb.padX + (i + 0.5f) / side * lb.contentW);
                    xy.Add(lb.padY + (j + 0.5f) / side * lb.contentH);
                }
            }
        }
    }
}

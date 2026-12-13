using System;
using System.Collections.Generic;

namespace CrowdCounter
{
    /// <summary>Cómo se encajó la imagen de cámara en la entrada cuadrada del modelo.</summary>
    public struct LetterboxInfo
    {
        public int size;        // lado de la entrada del modelo (640)
        public int contentW;    // píxeles ocupados por la imagen dentro de la entrada
        public int contentH;
        public int padX;        // relleno a la izquierda
        public int padY;        // relleno arriba

        /// <summary>Mantiene la proporción y rellena los bordes.</summary>
        public static LetterboxInfo Letterbox(int srcW, int srcH, int size)
        {
            float scale = Math.Min(size / (float)srcW, size / (float)srcH);
            int cw = Math.Max(1, Math.Min(size, (int)Math.Round(srcW * scale)));
            int ch = Math.Max(1, Math.Min(size, (int)Math.Round(srcH * scale)));
            return new LetterboxInfo
            {
                size = size, contentW = cw, contentH = ch,
                padX = (size - cw) / 2, padY = (size - ch) / 2
            };
        }

        /// <summary>Estira la imagen a toda la entrada (sin relleno).</summary>
        public static LetterboxInfo Stretch(int size)
        {
            return new LetterboxInfo { size = size, contentW = size, contentH = size, padX = 0, padY = 0 };
        }
    }

    /// <summary>
    /// Decodifica la salida de YOLO26 (C# puro, sin dependencias de Unity).
    /// Soporta los dos formatos de exportación:
    ///   - end2end (por defecto en YOLO26): (1, N, 6) = [x1, y1, x2, y2, conf, clase], sin NMS.
    ///   - clásico (end2end=False):         (1, 4+nc, A) = [cx, cy, w, h, clases...], requiere NMS.
    /// Las coordenadas vienen en píxeles de la entrada del modelo.
    /// </summary>
    public static class YoloDecoder
    {
        /// <summary>Confianza mínima para contar una caja como "candidata" aunque no supere el umbral.</summary>
        public const float CandidateFloor = 0.05f;
        /// <summary>Candidatas de la clase buscada en la última decodificación (confianza >= CandidateFloor).</summary>
        public static int LastRawCandidates { get; private set; }

        public static void Decode(float[] data, int dim1, int dim2, in LetterboxInfo lb,
            float confThreshold, float iouThreshold, int classId, List<Detection> results)
        {
            results.Clear();
            LastRawCandidates = 0;
            if (data == null || dim1 <= 0 || dim2 <= 0 || data.Length < dim1 * dim2) return;

            if (dim2 == 6)
            {
                DecodeEndToEnd(data, dim1, lb, confThreshold, classId, results);
            }
            else if (dim1 == 6 && dim2 > 6)
            {
                // Variante traspuesta poco habitual: (1, 6, N)
                var t = new float[dim1 * dim2];
                for (int i = 0; i < dim2; i++)
                    for (int c = 0; c < 6; c++)
                        t[i * 6 + c] = data[c * dim2 + i];
                DecodeEndToEnd(t, dim2, lb, confThreshold, classId, results);
            }
            else
            {
                DecodeRaw(data, dim1, dim2, lb, confThreshold, classId, results);
                Nms(results, iouThreshold);
            }
        }

        static void DecodeEndToEnd(float[] d, int rows, in LetterboxInfo lb,
            float conf, int classId, List<Detection> results)
        {
            for (int i = 0; i < rows; i++)
            {
                int o = i * 6;
                float score = d[o + 4];
                if (score < CandidateFloor) continue;
                if ((int)Math.Round(d[o + 5]) != classId) continue;
                LastRawCandidates++;
                if (score < conf) continue;
                Add(results, lb, d[o], d[o + 1], d[o + 2], d[o + 3], score);
            }
        }

        static void DecodeRaw(float[] d, int dim1, int dim2, in LetterboxInfo lb,
            float conf, int classId, List<Detection> results)
        {
            // Normalmente (canales, anclas) = (84, 8400). Si viene traspuesto, lo detectamos.
            bool channelsFirst = dim1 < dim2;
            int channels = channelsFirst ? dim1 : dim2;
            int anchors = channelsFirst ? dim2 : dim1;
            int cls = 4 + classId;
            if (cls >= channels) return;

            for (int a = 0; a < anchors; a++)
            {
                float score = channelsFirst ? d[cls * anchors + a] : d[a * channels + cls];
                if (score < CandidateFloor) continue;
                LastRawCandidates++;
                if (score < conf) continue;
                float cx, cy, w, h;
                if (channelsFirst)
                {
                    cx = d[a]; cy = d[anchors + a]; w = d[2 * anchors + a]; h = d[3 * anchors + a];
                }
                else
                {
                    int o = a * channels;
                    cx = d[o]; cy = d[o + 1]; w = d[o + 2]; h = d[o + 3];
                }
                Add(results, lb, cx - w * 0.5f, cy - h * 0.5f, cx + w * 0.5f, cy + h * 0.5f, score);
            }
        }

        static void Add(List<Detection> results, in LetterboxInfo lb,
            float x1, float y1, float x2, float y2, float score)
        {
            float nx1 = Clamp01((x1 - lb.padX) / lb.contentW);
            float ny1 = Clamp01((y1 - lb.padY) / lb.contentH);
            float nx2 = Clamp01((x2 - lb.padX) / lb.contentW);
            float ny2 = Clamp01((y2 - lb.padY) / lb.contentH);
            float w = nx2 - nx1, h = ny2 - ny1;
            if (w < 0.004f || h < 0.004f) return;
            results.Add(new Detection { x = nx1, y = ny1, w = w, h = h, confidence = score });
        }

        static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        public static void Nms(List<Detection> dets, float iouThreshold)
        {
            if (dets.Count < 2) return;
            dets.Sort((a, b) => b.confidence.CompareTo(a.confidence));
            for (int i = 0; i < dets.Count; i++)
            {
                for (int j = dets.Count - 1; j > i; j--)
                {
                    if (IoU(dets[i], dets[j]) > iouThreshold) dets.RemoveAt(j);
                }
            }
        }

        static float IoU(in Detection a, in Detection b)
        {
            float ix = Math.Max(0f, Math.Min(a.x + a.w, b.x + b.w) - Math.Max(a.x, b.x));
            float iy = Math.Max(0f, Math.Min(a.y + a.h, b.y + b.h) - Math.Max(a.y, b.y));
            float inter = ix * iy;
            float union = a.w * a.h + b.w * b.h - inter;
            return union <= 0f ? 0f : inter / union;
        }
    }
}

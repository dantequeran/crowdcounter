using System;
using System.Threading.Tasks;

namespace CrowdCounter
{
    /// <summary>
    /// Operaciones de imagen del pipeline de contraste, en C# puro y de código abierto.
    /// Sin dependencias: no necesita OpenCV, plugins nativos ni Unity, así que funciona igual
    /// en el Editor y en Android (IL2CPP).
    ///
    /// Cada función reproduce el algoritmo de la función de OpenCV a la que sustituye:
    ///
    ///   Imgproc.cvtColor(RGB2Lab / Lab2RGB)  ->  RgbToLab / LabToRgb
    ///   Imgproc.bilateralFilter              ->  Bilateral
    ///   Core.LUT                             ->  ApplyLut
    ///   Imgproc.createCLAHE(...).apply       ->  Clahe
    ///   Imgproc.GaussianBlur                 ->  GaussianBlur
    ///   Core.addWeighted                     ->  AddWeighted
    ///
    /// Las imágenes son planos de 8 bits (un byte por píxel), fila superior primero.
    /// La equivalencia con OpenCV real se mide con Preprocessing/equivalencia (ver su LEEME).
    /// </summary>
    public static class ContrastMath
    {
        public const string EngineName = "managed-cs-1.0";

        // ------------------------------------------------------------------ color

        const int CurveSize = 4096;
        static readonly float[] SrgbToLinear = new float[256];
        static readonly float[] LabF = new float[CurveSize + 1];           // f(t) de CIE Lab, t en [0, 1]
        static readonly byte[] LinearToSrgb = new byte[CurveSize + 1];

        static ContrastMath()
        {
            for (int i = 0; i < 256; i++)
            {
                double c = i / 255.0;
                SrgbToLinear[i] = (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
            }
            for (int i = 0; i <= CurveSize; i++)
            {
                double t = i / (double)CurveSize;
                LabF[i] = (float)(t > 0.008856 ? Math.Pow(t, 1.0 / 3.0) : 7.787 * t + 16.0 / 116.0);
                double s = t <= 0.0031308 ? 12.92 * t : 1.055 * Math.Pow(t, 1.0 / 2.4) - 0.055;
                LinearToSrgb[i] = (byte)Math.Min(255.0, Math.Max(0.0, Math.Round(s * 255.0)));
            }
        }

        static float F(float t)
        {
            if (t <= 0f) return LabF[0];
            if (t >= 1f) return LabF[CurveSize];
            float p = t * CurveSize;
            int i = (int)p;
            return LabF[i] + (LabF[i + 1] - LabF[i]) * (p - i);
        }

        static byte ToByte(float v)
        {
            return v <= 0f ? (byte)0 : v >= 255f ? (byte)255 : (byte)(v + 0.5f);
        }

        /// <summary>
        /// RGB de 8 bits (sRGB, D65) a CIE Lab de 8 bits con el convenio de OpenCV:
        /// L = L* x 255/100, a = a* + 128, b = b* + 128.
        /// </summary>
        /// <param name="rgb">Píxeles RGB24 entrelazados.</param>
        /// <param name="flipRows">true si "rgb" está de abajo arriba (texturas de Unity): se le da la vuelta.</param>
        public static void RgbToLab(byte[] rgb, int w, int h, bool flipRows, byte[] L, byte[] A, byte[] B)
        {
            Parallel.For(0, h, y =>
            {
                int src = (flipRows ? h - 1 - y : y) * w * 3;
                int o = y * w;
                for (int x = 0; x < w; x++, src += 3)
                {
                    float r = SrgbToLinear[rgb[src]], g = SrgbToLinear[rgb[src + 1]], b = SrgbToLinear[rgb[src + 2]];
                    float X = (0.412453f * r + 0.357580f * g + 0.180423f * b) / 0.950456f;
                    float Y = 0.212671f * r + 0.715160f * g + 0.072169f * b;
                    float Z = (0.019334f * r + 0.119193f * g + 0.950227f * b) / 1.088754f;
                    float fx = F(X), fy = F(Y), fz = F(Z);
                    float l = Y > 0.008856f ? 116f * fy - 16f : 903.3f * Y;
                    L[o + x] = ToByte(l * 2.55f);
                    A[o + x] = ToByte(500f * (fx - fy) + 128f);
                    B[o + x] = ToByte(200f * (fy - fz) + 128f);
                }
            });
        }

        /// <summary>Inversa de RgbToLab. "flipRows" escribe el resultado de abajo arriba.</summary>
        public static void LabToRgb(byte[] L, byte[] A, byte[] B, int w, int h, bool flipRows, byte[] rgb)
        {
            Parallel.For(0, h, y =>
            {
                int dst = (flipRows ? h - 1 - y : y) * w * 3;
                int o = y * w;
                for (int x = 0; x < w; x++, dst += 3)
                {
                    float l = L[o + x] * (100f / 255f);
                    float fy = (l + 16f) / 116f;
                    float fx = fy + (A[o + x] - 128f) / 500f;
                    float fz = fy - (B[o + x] - 128f) / 200f;
                    float Y = l > 7.9996248f ? fy * fy * fy : l / 903.3f;
                    float X = (fx > 0.206893f ? fx * fx * fx : (fx - 16f / 116f) / 7.787f) * 0.950456f;
                    float Z = (fz > 0.206893f ? fz * fz * fz : (fz - 16f / 116f) / 7.787f) * 1.088754f;
                    rgb[dst] = Encode(3.240479f * X - 1.537150f * Y - 0.498535f * Z);
                    rgb[dst + 1] = Encode(-0.969256f * X + 1.875991f * Y + 0.041556f * Z);
                    rgb[dst + 2] = Encode(0.055648f * X - 0.204043f * Y + 1.057311f * Z);
                }
            });
        }

        static byte Encode(float linear)
        {
            if (linear <= 0f) return 0;
            if (linear >= 1f) return 255;
            return LinearToSrgb[(int)(linear * CurveSize + 0.5f)];
        }

        // ------------------------------------------------------------------ utilidades

        /// <summary>Índice reflejado sin repetir el borde (BORDER_REFLECT_101 de OpenCV): dcb|abcd|cba.</summary>
        static int Reflect(int i, int n)
        {
            if (n == 1) return 0;
            while (i < 0 || i >= n)
            {
                if (i < 0) i = -i;
                else i = 2 * n - 2 - i;
            }
            return i;
        }

        static byte RoundToByte(double v)
        {
            double r = Math.Round(v);            // al par más cercano, como cvRound
            return r <= 0 ? (byte)0 : r >= 255 ? (byte)255 : (byte)r;
        }

        // ------------------------------------------------------------------ filtros

        /// <summary>
        /// Filtro bilateral: suaviza el ruido conservando los bordes. Vecindad circular de
        /// diámetro "d"; pesos gaussianos por distancia (sigmaSpace) y por diferencia de nivel (sigmaColor).
        /// </summary>
        public static byte[] Bilateral(byte[] src, int w, int h, int d, double sigmaColor, double sigmaSpace)
        {
            if (sigmaColor <= 0) sigmaColor = 1;
            if (sigmaSpace <= 0) sigmaSpace = 1;
            int radius = d <= 0 ? (int)Math.Round(sigmaSpace * 1.5) : d / 2;
            radius = Math.Max(radius, 1);

            var colorWeight = new float[256];
            double gc = -0.5 / (sigmaColor * sigmaColor), gs = -0.5 / (sigmaSpace * sigmaSpace);
            for (int i = 0; i < 256; i++) colorWeight[i] = (float)Math.Exp(i * i * gc);

            int side = 2 * radius + 1, count = 0;
            var dx = new int[side * side];
            var dy = new int[side * side];
            var spaceWeight = new float[side * side];
            for (int j = -radius; j <= radius; j++)
            {
                for (int i = -radius; i <= radius; i++)
                {
                    double r = Math.Sqrt(i * i + j * j);
                    if (r > radius) continue;
                    dx[count] = i; dy[count] = j;
                    spaceWeight[count++] = (float)Math.Exp(r * r * gs);
                }
            }

            var dst = new byte[w * h];
            int taps = count;
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int center = src[y * w + x];
                    float sum = 0f, wsum = 0f;
                    for (int k = 0; k < taps; k++)
                    {
                        int v = src[Reflect(y + dy[k], h) * w + Reflect(x + dx[k], w)];
                        int diff = v - center;
                        float wgt = spaceWeight[k] * colorWeight[diff < 0 ? -diff : diff];
                        sum += v * wgt;
                        wsum += wgt;
                    }
                    // OpenCV trunca aquí en lugar de redondear (comprobado con las versiones 4.10 y 5.0)
                    dst[y * w + x] = (byte)(sum / wsum);
                }
            });
            return dst;
        }

        /// <summary>Tabla de la corrección gamma: salida = 255 x (entrada / 255) ^ gamma.</summary>
        public static byte[] GammaTable(double gamma)
        {
            var table = new byte[256];
            for (int i = 0; i < 256; i++)
                table[i] = (byte)Math.Min(255.0, Math.Round(255.0 * Math.Pow(i / 255.0, gamma)));
            return table;
        }

        public static void ApplyLut(byte[] img, byte[] table)
        {
            for (int i = 0; i < img.Length; i++) img[i] = table[img[i]];
        }

        /// <summary>
        /// CLAHE: ecualización adaptativa del histograma con límite de contraste.
        /// La imagen se divide en "tiles" x "tiles" zonas; cada una obtiene su curva a partir de su
        /// histograma recortado, y cada píxel interpola entre las curvas de las cuatro zonas vecinas.
        /// </summary>
        public static byte[] Clahe(byte[] src, int w, int h, double clipLimit, int tiles)
        {
            const int Bins = 256;
            tiles = Math.Max(1, tiles);

            // Si el tamaño no es múltiplo del número de zonas, se amplía reflejando el borde.
            // Como OpenCV: si un lado no es múltiplo, se amplían los dos (el que sí lo es, en "tiles" píxeles).
            bool exact = w % tiles == 0 && h % tiles == 0;
            int ew = exact ? w : w + (tiles - w % tiles);
            int eh = exact ? h : h + (tiles - h % tiles);
            int tw = ew / tiles, th = eh / tiles;
            int tileArea = tw * th;
            float lutScale = (Bins - 1) / (float)tileArea;
            int clip = 0;
            if (clipLimit > 0)
            {
                clip = (int)(clipLimit * tileArea / Bins);
                clip = Math.Max(clip, 1);
            }

            var luts = new byte[tiles * tiles * Bins];
            int clipFinal = clip;
            Parallel.For(0, tiles * tiles, t =>
            {
                int ty = t / tiles, tx = t % tiles;
                var hist = new int[Bins];
                for (int y = ty * th; y < (ty + 1) * th; y++)
                {
                    int row = (y < h ? y : Reflect(y, h)) * w;
                    for (int x = tx * tw; x < (tx + 1) * tw; x++)
                        hist[src[row + (x < w ? x : Reflect(x, w))]]++;
                }

                if (clipFinal > 0)
                {
                    int clipped = 0;
                    for (int i = 0; i < Bins; i++)
                    {
                        if (hist[i] > clipFinal) { clipped += hist[i] - clipFinal; hist[i] = clipFinal; }
                    }
                    int batch = clipped / Bins;
                    int residual = clipped - batch * Bins;
                    for (int i = 0; i < Bins; i++) hist[i] += batch;
                    if (residual != 0)
                    {
                        int step = Math.Max(Bins / residual, 1);
                        for (int i = 0; i < Bins && residual > 0; i += step, residual--) hist[i]++;
                    }
                }

                int sum = 0, o = t * Bins;
                for (int i = 0; i < Bins; i++)
                {
                    sum += hist[i];
                    luts[o + i] = RoundToByte(sum * lutScale);
                }
            });

            // Interpolación bilineal entre las curvas de las zonas vecinas
            var x1 = new int[w]; var x2 = new int[w]; var xa = new float[w];
            float invTw = 1f / tw, invTh = 1f / th;
            for (int x = 0; x < w; x++)
            {
                float txf = x * invTw - 0.5f;
                int a = (int)Math.Floor(txf);
                xa[x] = txf - a;
                x1[x] = Math.Max(a, 0) * Bins;
                x2[x] = Math.Min(a + 1, tiles - 1) * Bins;
            }

            var dst = new byte[w * h];
            Parallel.For(0, h, y =>
            {
                float tyf = y * invTh - 0.5f;
                int a = (int)Math.Floor(tyf);
                float ya = tyf - a, ya1 = 1f - ya;
                int r1 = Math.Max(a, 0) * tiles * Bins, r2 = Math.Min(a + 1, tiles - 1) * tiles * Bins;
                int o = y * w;
                for (int x = 0; x < w; x++)
                {
                    int v = src[o + x];
                    float fx = xa[x], fx1 = 1f - fx;
                    float res = (luts[r1 + x1[x] + v] * fx1 + luts[r1 + x2[x] + v] * fx) * ya1 +
                                (luts[r2 + x1[x] + v] * fx1 + luts[r2 + x2[x] + v] * fx) * ya;
                    dst[o + x] = RoundToByte(res);
                }
            });
            return dst;
        }

        /// <summary>Desenfoque gaussiano separable. El tamaño del núcleo se deduce de sigma, como en OpenCV.</summary>
        public static byte[] GaussianBlur(byte[] src, int w, int h, double sigma)
        {
            int ksize = ((int)Math.Round(sigma * 6 + 1)) | 1;
            int r = ksize / 2;
            var kernel = new float[ksize];
            double total = 0;
            for (int i = 0; i < ksize; i++)
            {
                double x = i - r;
                double v = Math.Exp(-(x * x) / (2 * sigma * sigma));
                kernel[i] = (float)v;
                total += v;
            }
            for (int i = 0; i < ksize; i++) kernel[i] = (float)(kernel[i] / total);

            var tmp = new float[w * h];
            Parallel.For(0, h, y =>
            {
                int o = y * w;
                for (int x = 0; x < w; x++)
                {
                    float s = 0f;
                    for (int k = -r; k <= r; k++) s += src[o + Reflect(x + k, w)] * kernel[k + r];
                    tmp[o + x] = s;
                }
            });
            var dst = new byte[w * h];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    float s = 0f;
                    for (int k = -r; k <= r; k++) s += tmp[Reflect(y + k, h) * w + x] * kernel[k + r];
                    dst[y * w + x] = RoundToByte(s);
                }
            });
            return dst;
        }

        /// <summary>resultado = a x alpha + b x beta, saturado a 0..255.</summary>
        public static byte[] AddWeighted(byte[] a, double alpha, byte[] b, double beta)
        {
            var dst = new byte[a.Length];
            for (int i = 0; i < a.Length; i++) dst[i] = RoundToByte(a[i] * alpha + b[i] * beta);
            return dst;
        }

        public static double Mean(byte[] img)
        {
            long sum = 0;
            for (int i = 0; i < img.Length; i++) sum += img[i];
            return img.Length == 0 ? 0 : sum / (double)img.Length;
        }
    }
}

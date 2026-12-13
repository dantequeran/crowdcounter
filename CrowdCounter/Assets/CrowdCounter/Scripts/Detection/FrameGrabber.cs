using UnityEngine;

namespace CrowdCounter
{
    public static class FrameGrabber
    {
        /// <summary>
        /// Congela el frame actual de la cámara en una Texture2D (legible por CPU y GPU).
        /// Quien llama es responsable de destruirla.
        /// </summary>
        public static Texture2D Grab(Texture source, bool flipY, int maxWidth)
        {
            int w = source.width, h = source.height;
            if (maxWidth > 0 && w > maxWidth)
            {
                h = Mathf.Max(2, Mathf.RoundToInt(h * (maxWidth / (float)w)));
                w = maxWidth;
            }
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            PersonDetectorBase.BlitFlip(source, rt, flipY);

            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false) { name = "Capture" };
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            tex.Apply(false, false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return tex;
        }
    }
}

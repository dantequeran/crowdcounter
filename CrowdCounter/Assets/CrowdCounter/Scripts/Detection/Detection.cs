using System;

namespace CrowdCounter
{
    /// <summary>
    /// Caja de una persona, normalizada 0..1 respecto a la imagen de cámara.
    /// Origen arriba-izquierda (x,y = esquina superior izquierda).
    /// </summary>
    [Serializable]
    public struct Detection
    {
        public float x;
        public float y;
        public float w;
        public float h;
        public float confidence;
    }
}

using System.Collections;
using UnityEngine;

namespace CrowdCounter
{
    /// <summary>Origen de imagen de cámara. El resto de la app solo conoce esta interfaz.</summary>
    public abstract class CameraSourceBase : MonoBehaviour
    {
        /// <summary>Hay una textura válida con imagen reciente.</summary>
        public abstract bool IsReady { get; }
        public abstract Texture Texture { get; }
        /// <summary>La textura llega invertida verticalmente y hay que voltearla.</summary>
        public virtual bool FlipVertical => false;
        public abstract string Description { get; }
        public abstract void StartSource(AppConfig cfg);
        public abstract void StopSource();
    }

    public static class CameraPermission
    {
        public static IEnumerator Request()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            const string cam = UnityEngine.Android.Permission.Camera;
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(cam))
            {
                UnityEngine.Android.Permission.RequestUserPermission(cam);
                float t = 0f;
                while (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(cam) && t < 30f)
                {
                    t += Time.unscaledDeltaTime;
                    yield return null;
                }
            }
#else
            yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
#endif
        }
    }
}

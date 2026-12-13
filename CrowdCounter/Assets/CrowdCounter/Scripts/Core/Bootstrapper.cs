using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

namespace CrowdCounter
{
    /// <summary>
    /// Escena 00_Bootstrap: carga la configuración y abre la escena AR en las gafas
    /// o la escena de simulación en el Editor / dispositivos sin XR.
    /// </summary>
    public class Bootstrapper : MonoBehaviour
    {
        public enum TargetScene { Auto, AR, Simulation }

        public const string ArSceneName = "01_ARCounter";
        public const string SimSceneName = "02_Simulation";

        public TargetScene target = TargetScene.Auto;

        IEnumerator Start()
        {
            ConfigStore.Load();

            bool ar = target == TargetScene.AR;
            if (target == TargetScene.Auto)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // Margen para que el loader XR termine de inicializar el display
                float t = 0f;
                while (!XRSettings.isDeviceActive && t < 8f)
                {
                    t += Time.unscaledDeltaTime;
                    yield return null;
                }
                ar = XRSettings.isDeviceActive;
                Debug.Log($"[CrowdCounter] XR activo: {ar} tras {t:0.0} s");
#if CC_VITURE
                // El APK con el SDK de VITURE es para las gafas: si el XR tarda en arrancar no se
                // debe caer en la escena de simulación (allí no hay manos ni rayo).
                if (!ar)
                {
                    Debug.LogWarning("[CrowdCounter] El XR no se activó a tiempo; se abre igualmente la escena de gafas.");
                    ar = true;
                }
#endif
#else
                ar = XRSettings.isDeviceActive;
#endif
            }
            Debug.Log("[CrowdCounter] Escena de arranque: " + (ar ? ArSceneName : SimSceneName));
            yield return null;
            SceneManager.LoadScene(ar ? ArSceneName : SimSceneName);
        }
    }
}

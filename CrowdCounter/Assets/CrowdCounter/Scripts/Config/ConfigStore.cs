using System;
using System.IO;
using UnityEngine;

namespace CrowdCounter
{
    /// <summary>
    /// Carga la configuración en este orden:
    ///   1. Asset por defecto (Resources/CrowdCounterConfig).
    ///   2. Fichero JSON de override en persistentDataPath (lo escribe el panel del HUD,
    ///      o se puede copiar con adb push sin recompilar).
    /// </summary>
    public static class ConfigStore
    {
        public const string OverrideFileName = "crowdcounter.config.json";

        static AppConfig current;
        public static event Action Changed;

        public static string OverridePath => Path.Combine(Application.persistentDataPath, OverrideFileName);

        public static AppConfig Current => current ?? Load();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { current = null; Changed = null; }

        public static AppConfig Load()
        {
            var asset = Resources.Load<CrowdCounterConfigAsset>(CrowdCounterConfigAsset.ResourceName);
            var cfg = asset != null ? asset.config.Clone() : new AppConfig();
            try
            {
                if (File.Exists(OverridePath))
                {
                    JsonUtility.FromJsonOverwrite(File.ReadAllText(OverridePath), cfg);
                    Debug.Log($"[CrowdCounter] Configuración cargada de {OverridePath}");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[CrowdCounter] No se pudo leer {OverridePath}: {e.Message}");
            }
            current = cfg;
            return cfg;
        }

        public static void Save()
        {
            if (current == null) return;
            try
            {
                File.WriteAllText(OverridePath, JsonUtility.ToJson(current, true));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[CrowdCounter] No se pudo guardar la configuración: {e.Message}");
            }
            Changed?.Invoke();
        }
    }
}

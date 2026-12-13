using UnityEngine;

namespace CrowdCounter
{
    /// <summary>Valores por defecto. Debe estar en Resources/CrowdCounterConfig.asset.</summary>
    [CreateAssetMenu(menuName = "CrowdCounter/Config", fileName = "CrowdCounterConfig")]
    public class CrowdCounterConfigAsset : ScriptableObject
    {
        public const string ResourceName = "CrowdCounterConfig";
        public AppConfig config = new AppConfig();
    }
}

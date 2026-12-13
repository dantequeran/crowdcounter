using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace CrowdCounter.EditorTools
{
    /// <summary>
    /// Activa los símbolos de compilación según los paquetes instalados, para que el
    /// proyecto compile aunque todavía falte alguno:
    ///   CC_INFERENCE -> com.unity.ai.inference (Inference Engine)
    ///   CC_VITURE    -> com.viture.xr (VITURE XR SDK)
    ///   CC_XRI       -> com.unity.xr.interaction.toolkit
    ///   CC_XRHANDS   -> com.unity.xr.hands
    /// </summary>
    [InitializeOnLoad]
    public static class CrowdCounterDefines
    {
        static readonly (string package, string define)[] Map =
        {
            ("com.unity.ai.inference", "CC_INFERENCE"),
            ("com.viture.xr", "CC_VITURE"),
            ("com.unity.xr.interaction.toolkit", "CC_XRI"),
            ("com.unity.xr.hands", "CC_XRHANDS"),
        };

        static CrowdCounterDefines()
        {
            EditorApplication.delayCall += () => Sync(false);
        }

        [MenuItem("CrowdCounter/Sincronizar defines", priority = 20)]
        public static void SyncMenu() => Sync(true);

        static void Sync(bool verbose)
        {
            var installed = new HashSet<string>(
                UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().Select(p => p.name));

            foreach (var target in new[] { NamedBuildTarget.Android, NamedBuildTarget.Standalone })
            {
                PlayerSettings.GetScriptingDefineSymbols(target, out string[] current);
                var set = new List<string>(current);
                bool changed = false;
                // CC_OPENCV ya no se usa: el preproceso no depende de ningún asset externo
                if (set.Contains("CC_OPENCV")) { set.Remove("CC_OPENCV"); changed = true; }
                foreach (var entry in Map)
                {
                    string package = entry.package, define = entry.define;
                    bool want = installed.Contains(package);
                    bool has = set.Contains(define);
                    if (want && !has) { set.Add(define); changed = true; }
                    if (!want && has) { set.Remove(define); changed = true; }
                }
                if (changed) PlayerSettings.SetScriptingDefineSymbols(target, set.ToArray());
            }

            if (verbose)
            {
                foreach (var entry in Map)
                    Debug.Log($"[CrowdCounter] {entry.package}: {(installed.Contains(entry.package) ? "instalado -> " + entry.define : "NO instalado")}");
            }
        }
    }
}

using UnityEngine;
#if UNITY_EDITOR && CC_XRI && CC_XRHANDS
using System.Collections.Generic;
using UnityEngine.EventSystems;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit.UI;
#endif

namespace CrowdCounter
{
    /// <summary>
    /// Acompaña al "Viture Interaction Simulator" del SDK (solo Editor).
    /// El simulador usa el clic izquierdo como pellizco y apunta el rayo de la mano al
    /// ratón, de modo que un mismo clic llegaría dos veces a la interfaz: una como ratón
    /// y otra como rayo de la mano. Mientras haya una mano simulada activa se desactiva
    /// la entrada de ratón del XRUIInputModule; al apagar las manos, vuelve el ratón.
    /// En las gafas y en compilaciones no hace nada.
    /// </summary>
    public class HandSimulatorUiBridge : MonoBehaviour
    {
#if UNITY_EDITOR && CC_XRI && CC_XRHANDS
        readonly List<XRHandSubsystem> subsystems = new List<XRHandSubsystem>();
        XRUIInputModule module;

        void Start()
        {
            // El simulador arranca con las dos manos apagadas (sin rayo). Se enciende la derecha
            // para que el láser se vea nada más pulsar Play; el campo es privado en el SDK.
            bool rightOn = false;
            foreach (var mb in GetComponents<MonoBehaviour>())
            {
                if (mb == null || mb.GetType().Name != "VitureInteractionSimulator") continue;
                var f = mb.GetType().GetField("m_RightHandTracked",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (f != null) { f.SetValue(mb, true); rightOn = true; }
            }
            Debug.Log("[CrowdCounter] Simulador de manos VITURE activo. " +
                      (rightOn ? "Mano derecha encendida: apunta con el ratón y pellizca con el clic izquierdo. "
                               : "Pulsa E (con la vista Game enfocada) para encender la mano derecha. ") +
                      "Q / E: apagar o encender mano izquierda / derecha · clic derecho + arrastrar: girar la cabeza · " +
                      "WASD y R/F: mover. Con las manos apagadas el ratón pulsa los botones directamente.");
        }

        void Update()
        {
            if (module == null)
            {
                var es = EventSystem.current;
                module = es != null ? es.GetComponent<XRUIInputModule>() : null;
                if (module == null) return;
            }

            SubsystemManager.GetSubsystems(subsystems);
            bool handActive = false;
            foreach (var s in subsystems)
            {
                if (s == null || !s.running) continue;
                if (s.leftHand.isTracked || s.rightHand.isTracked) { handActive = true; break; }
            }

            if (module.enableMouseInput == handActive)
            {
                module.enableMouseInput = !handActive;
                Debug.Log(handActive
                    ? "[CrowdCounter] Mano simulada activa: los botones se pulsan con el rayo de la mano (pellizco)."
                    : "[CrowdCounter] Sin manos simuladas: los botones se pulsan con el ratón.");
            }
        }
#endif
    }
}

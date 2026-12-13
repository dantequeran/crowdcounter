using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace CrowdCounter
{
    /// <summary>Panel del HUD para parametrizar la llamada al servicio de AWS sin recompilar.</summary>
    public class SettingsPanel : MonoBehaviour
    {
        public InputField urlField;
        public InputField pathField;
        public InputField apiKeyField;
        public InputField deviceIdField;
        public InputField confidenceField;
        public Button testButton;
        public Button saveButton;
        public Button closeButton;
        public Text resultText;

        bool wired;
        bool testing;

        void Awake() => Wire();

        void Wire()
        {
            if (wired) return;
            wired = true;
            if (testButton) testButton.onClick.AddListener(Test);
            if (saveButton) saveButton.onClick.AddListener(() => { Apply(); ConfigStore.Save(); Say("Configuración guardada", true); });
            if (closeButton) closeButton.onClick.AddListener(() => gameObject.SetActive(false));
        }

        void OnEnable()
        {
            var c = ConfigStore.Current;
            urlField.text = c.apiBaseUrl;
            pathField.text = c.capturePath;
            apiKeyField.text = c.apiKey;
            deviceIdField.text = c.deviceId;
            confidenceField.text = c.confidenceThreshold.ToString("0.00", CultureInfo.InvariantCulture);
            if (resultText) resultText.text = "";
        }

        public void Toggle() => gameObject.SetActive(!gameObject.activeSelf);

        void Apply()
        {
            var c = ConfigStore.Current;
            c.apiBaseUrl = urlField.text.Trim();
            c.capturePath = pathField.text.Trim();
            c.apiKey = apiKeyField.text.Trim();
            c.deviceId = Sanitize(deviceIdField.text);
            deviceIdField.text = c.deviceId;
            string conf = confidenceField.text.Trim().Replace(',', '.');
            if (float.TryParse(conf, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                c.confidenceThreshold = Mathf.Clamp(v, 0.05f, 0.95f);
        }

        static string Sanitize(string id)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char ch in id.Trim())
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_')
                    sb.Append(ch);
            if (sb.Length > 64) sb.Length = 64;
            return sb.Length == 0 ? "viture-ultra-01" : sb.ToString();
        }

        async void Test()
        {
            if (testing) return;
            testing = true;
            try
            {
                Apply();
                Say("Probando conexión…", true);
                var r = await ApiGatewayClient.TestAsync(ConfigStore.Current, destroyCancellationToken);
                Say(r.ok ? $"Conexión correcta (HTTP {r.status})" : r.error, r.ok);
            }
            catch (System.OperationCanceledException) { }
            finally { testing = false; }
        }

        void Say(string message, bool ok)
        {
            if (!resultText) return;
            resultText.text = message;
            resultText.color = ok ? Color.green : new Color(1f, 0.45f, 0.3f);
        }
    }
}

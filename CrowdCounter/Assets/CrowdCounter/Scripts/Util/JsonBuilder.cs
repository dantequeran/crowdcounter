using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CrowdCounter
{
    /// <summary>
    /// Escritor JSON mínimo. A diferencia de JsonUtility, permite OMITIR los valores no
    /// disponibles (NaN, null): en el contrato, "campo ausente" significa "sin medir", nunca 0.
    /// </summary>
    public sealed class JsonBuilder
    {
        readonly StringBuilder sb = new StringBuilder(4096);
        readonly Stack<bool> needComma = new Stack<bool>();

        void Prefix(string name)
        {
            if (needComma.Count > 0)
            {
                if (needComma.Pop()) sb.Append(',');
                needComma.Push(true);
            }
            if (name != null) { WriteString(name); sb.Append(':'); }
        }

        public JsonBuilder BeginObject(string name = null) { Prefix(name); sb.Append('{'); needComma.Push(false); return this; }
        public JsonBuilder EndObject() { needComma.Pop(); sb.Append('}'); return this; }
        public JsonBuilder BeginArray(string name = null) { Prefix(name); sb.Append('['); needComma.Push(false); return this; }
        public JsonBuilder EndArray() { needComma.Pop(); sb.Append(']'); return this; }

        public JsonBuilder Add(string name, string value)
        {
            if (value == null) return this;
            Prefix(name); WriteString(value); return this;
        }

        public JsonBuilder Add(string name, bool value) { Prefix(name); sb.Append(value ? "true" : "false"); return this; }

        public JsonBuilder Add(string name, long value) { Prefix(name); sb.Append(value.ToString(CultureInfo.InvariantCulture)); return this; }

        /// <summary>Omite el campo si el valor es NaN o infinito.</summary>
        public JsonBuilder Add(string name, double value, int decimals = 3)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return this;
            Prefix(name);
            sb.Append(Math.Round(value, decimals).ToString("0.######", CultureInfo.InvariantCulture));
            return this;
        }

        /// <summary>Elemento numérico de un array.</summary>
        public JsonBuilder AddValue(long value) { Prefix(null); sb.Append(value.ToString(CultureInfo.InvariantCulture)); return this; }

        void WriteString(string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        public override string ToString() => sb.ToString();
    }
}

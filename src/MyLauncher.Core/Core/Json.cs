using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MyLauncher.Core
{
    /// <summary>Невеликий JSON без зовнішніх пакунків (однаково працює у .NET 4.6 та .NET 10).</summary>
    public static class Json
    {
        public static object Parse(string text)
        {
            if (text == null) throw new FormatException("json: null");
            int i = 0;
            if (text.Length > 0 && text[0] == '\uFEFF') i = 1;
            var value = Value(text, ref i, 0);
            Space(text, ref i);
            if (i != text.Length) throw new FormatException("json: зайві символи");
            return value;
        }

        public static JObj ParseObject(string text)
        {
            var o = Parse(text) as JObj;
            if (o == null) throw new FormatException("json: очікувався об'єкт");
            return o;
        }

        public static JObj ReadFile(string path) { return ParseObject(File.ReadAllText(path, Encoding.UTF8)); }

        static void Space(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object Value(string s, ref int i, int depth)
        {
            if (depth > 64) throw new FormatException("json: завглибоко");
            Space(s, ref i);
            if (i >= s.Length) throw new FormatException("json: обрізано");
            char c = s[i];
            if (c == '{')
            {
                i++;
                var o = new JObj();
                Space(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return o; }
                while (true)
                {
                    Space(s, ref i);
                    var key = Str(s, ref i);
                    Space(s, ref i);
                    Expect(s, ref i, ':');
                    o[key] = Value(s, ref i, depth + 1);
                    Space(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, '}');
                    return o;
                }
            }
            if (c == '[')
            {
                i++;
                var a = new List<object>();
                Space(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref i, depth + 1));
                    Space(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, ']');
                    return a;
                }
            }
            if (c == '"') return Str(s, ref i);
            if (Word(s, ref i, "true")) return true;
            if (Word(s, ref i, "false")) return false;
            if (Word(s, ref i, "null")) return null;
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            var num = s.Substring(start, i - start);
            long l;
            if (long.TryParse(num, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l)) return l;
            double d;
            if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            throw new FormatException("json: неочікуваний символ на позиції " + start);
        }

        static bool Word(string s, ref int i, string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) return false;
            i += word.Length;
            return true;
        }

        static void Expect(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c) throw new FormatException("json: очікувався " + c);
            i++;
        }

        static string Str(string s, ref int i)
        {
            Expect(s, ref i, '"');
            var b = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return b.ToString();
                if (c != '\\') { b.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("json: \\u");
                        b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: b.Append(e); break;
                }
            }
            throw new FormatException("json: незакритий рядок");
        }

        public static string Write(object value)
        {
            var b = new StringBuilder();
            Write(b, value, 0);
            return b.ToString();
        }

        static void Write(StringBuilder b, object v, int indent)
        {
            if (v == null) b.Append("null");
            else if (v is bool) b.Append((bool)v ? "true" : "false");
            else if (v is string) Quote(b, (string)v);
            else if (v is IDictionary<string, object>)
            {
                var d = (IDictionary<string, object>)v;
                b.Append('{');
                bool first = true;
                foreach (var kv in d)
                {
                    if (!first) b.Append(',');
                    first = false;
                    b.Append('\n').Append(' ', indent + 2);
                    Quote(b, kv.Key);
                    b.Append(": ");
                    Write(b, kv.Value, indent + 2);
                }
                if (!first) b.Append('\n').Append(' ', indent);
                b.Append('}');
            }
            else if (v is IEnumerable)
            {
                b.Append('[');
                bool first = true;
                foreach (var item in (IEnumerable)v)
                {
                    if (!first) b.Append(", ");
                    first = false;
                    Write(b, item, indent + 2);
                }
                b.Append(']');
            }
            else b.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        static void Quote(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c == '\n') b.Append("\\n");
                else if (c == '\r') b.Append("\\r");
                else if (c == '\t') b.Append("\\t");
                else if (c < 32) b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            b.Append('"');
        }
    }

    /// <summary>JSON-об'єкт із зручним доступом; відсутні поля дають значення за замовчуванням.</summary>
    public class JObj : Dictionary<string, object>
    {
        public object Get(string key) { object v; return TryGetValue(key, out v) ? v : null; }
        public string Str(string key, string def = "") { var v = Get(key) as string; return v ?? def; }
        public bool Bool(string key, bool def = false) { var v = Get(key); return v is bool ? (bool)v : def; }
        public long Long(string key, long def = 0)
        {
            var v = Get(key);
            if (v is long) return (long)v;
            if (v is int) return (int)v;
            if (v is double) return (long)(double)v;
            return def;
        }
        public JObj Obj(string key) { return Get(key) as JObj; }
        public List<object> Arr(string key) { return Get(key) as List<object> ?? new List<object>(); }
        public IEnumerable<JObj> Objs(string key)
        {
            foreach (var x in Arr(key)) { var o = x as JObj; if (o != null) yield return o; }
        }
        public static JObj Of(params object[] pairs)
        {
            var o = new JObj();
            for (int i = 0; i + 1 < pairs.Length; i += 2) o[(string)pairs[i]] = pairs[i + 1];
            return o;
        }
    }
}

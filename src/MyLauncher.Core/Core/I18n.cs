using System;
using System.Collections.Generic;
using System.IO;

namespace MyLauncher.Core
{
    /// <summary>Ключ перекладу - український рядок (ті самі файли locales, що й у Python-версії).</summary>
    public static class I18n
    {
        public static readonly KeyValuePair<string, string>[] Languages =
        {
            new KeyValuePair<string, string>("uk", "Українська"), new KeyValuePair<string, string>("en", "English"),
            new KeyValuePair<string, string>("ru", "Русский"), new KeyValuePair<string, string>("it", "Italiano"),
        };

        static Dictionary<string, string> table = new Dictionary<string, string>();
        public static Func<string, string> Loader = code => null;

        public static void SetLanguage(string code)
        {
            var next = new Dictionary<string, string>();
            if (code != "uk")
            {
                try
                {
                    var text = Loader(code);
                    if (text != null)
                        foreach (var kv in Json.ParseObject(text))
                            if (kv.Value is string) next[kv.Key] = (string)kv.Value;
                }
                catch (FormatException) { }
                catch (IOException) { }
            }
            table = next;
        }

        /// <summary>T("Версія {v}", "v", "1.20")</summary>
        public static string T(string text, params object[] args)
        {
            string result;
            if (!table.TryGetValue(text, out result)) result = text;
            for (int i = 0; i + 1 < args.Length; i += 2)
                result = result.Replace("{" + args[i] + "}", Convert.ToString(args[i + 1]));
            return result;
        }
    }
}

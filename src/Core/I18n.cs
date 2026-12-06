using System;
using System.Collections.Generic;
using System.Globalization;

namespace JBPartition.Core
{
    /// <summary>Dutch, English and German UI text (same set as the LAN Scanner).</summary>
    public static partial class I18n
    {
        public static string Lang = "nl";
        public static event Action Changed;

        public static void Set(string lang)
        {
            Lang = (lang == "en" || lang == "de") ? lang : "nl";
            Changed?.Invoke();
        }

        public static string DefaultLang()
        {
            var two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return two == "en" || two == "de" || two == "nl" ? two : "en";
        }

        public static string T(string key)
        {
            if (Tables.TryGetValue(Lang, out var t) && t.TryGetValue(key, out var s)) return s;
            if (Tables["en"].TryGetValue(key, out s)) return s;
            return key;
        }

        public static string F(string key, params object[] args) => string.Format(T(key), args);

        static readonly Dictionary<string, Dictionary<string, string>> Tables = new Dictionary<string, Dictionary<string, string>>
        {
            ["nl"] = Nl(), ["en"] = En(), ["de"] = De(),
        };
    }
}

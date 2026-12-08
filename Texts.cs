using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace Gitadora.RecolorizationRenderer
{
    static class Texts
    {
        public static readonly string[] LanguageNames = { "日本語", "English", "한국어", "简体中文", "繁體中文" };
        static readonly string[] LanguageCodes = { "ja", "en", "ko", "zh-Hans", "zh-Hant" };
        static readonly string[] UiCultures = { "ja-JP", "en-US", "ko-KR", "zh-CN", "zh-TW" };
        static readonly string[] UiFonts = { "Yu Gothic UI", "Segoe UI", "Malgun Gothic", "Microsoft YaHei UI", "Microsoft JhengHei UI" };
        static readonly Dictionary<string, string[]> words = ReadCatalog();
        static readonly string settings = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "language.txt");
        static volatile int current = ReadLanguage();
        public static int Current { get { return current; } }

        static Dictionary<string, string[]> ReadCatalog()
        {
            var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("texts.tsv")))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    string[] row = line.Split('\t');
                    if (row.Length != LanguageNames.Length + 1) throw new InvalidDataException("Invalid translation row: " + row[0]);
                    result.Add(row[0], row);
                }
            }
            return result;
        }

        static int ReadLanguage()
        {
            try
            {
                if (File.Exists(settings))
                {
                    int saved = Array.IndexOf(LanguageCodes, File.ReadAllText(settings).Trim());
                    if (saved >= 0) return saved;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return 3;
        }

        public static string Get(string key)
        {
            string[] entry;
            return words.TryGetValue(key, out entry) ? entry[Current + 1] : key;
        }

        public static string Format(string key, params object[] args) { return String.Format(CultureInfo.CurrentCulture, Get(key), args); }

        public static void Apply(Window window)
        {
            foreach (var item in words) window.Resources[item.Key] = item.Value[Current + 1];
            window.Resources["title"] = Branding.ProductName;
            window.Language = XmlLanguage.GetLanguage(UiCultures[Current]);
            window.FontFamily = new FontFamily("Segoe UI, " + UiFonts[Current]);
        }

        public static bool Select(int language, Window window)
        {
            current = language;
            Apply(window);
            try { File.WriteAllText(settings, LanguageCodes[Current]); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}

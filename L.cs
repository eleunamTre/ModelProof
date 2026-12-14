using System;
using System.Linq;
using System.Collections.Generic;

namespace ModelProof
{
    /// <summary>
    /// Lingua dell'interfaccia. I testi sono scritti in italiano nel codice e passano da L.T():
    /// se Revit non è in italiano vengono sostituiti con la traduzione inglese (Strings.en.cs).
    /// Un testo senza traduzione resta in italiano, così una dimenticanza non rompe nulla.
    /// </summary>
    internal static partial class L
    {
        /// <summary>true = inglese. Dall'impostazione «Lingua» (auto = come Revit).</summary>
        public static bool English;

        private static bool _revitEnglish;

        /// <summary>true se il plugin parla la stessa lingua di Revit (allora i nomi di Revit si usano così come sono).</summary>
        public static bool SameAsRevit { get { return English == _revitEnglish; } }

        public static void Init(Autodesk.Revit.ApplicationServices.LanguageType lang)
        {
            _revitEnglish = lang != Autodesk.Revit.ApplicationServices.LanguageType.Italian;
            var warm = En; // costruito subito: poi viene solo letto
            Apply(Settings.Current.Language);
        }

        /// <summary>Applica l'impostazione della lingua: auto (come Revit), it, en.</summary>
        public static void Apply(string language)
        {
            English = language == "en" || (language != "it" && _revitEnglish);
        }

        public static string T(string it)
        {
            if (!English || it == null) return it;
            string en;
            return En.TryGetValue(it, out en) ? en : it;
        }

        /// <summary>Traduce il modello e poi applica string.Format.</summary>
        public static string F(string it, params object[] args)
        {
            return string.Format(T(it), args);
        }

        private static Dictionary<string, string> _en;

        private static Dictionary<string, string> En
        {
            get
            {
                if (_en == null)
                {
                    var d = new Dictionary<string, string>(StringComparer.Ordinal);
                    FillEnglish(d);
                    _en = d;
                }
                return _en;
            }
        }

        static partial void FillEnglish(Dictionary<string, string> d);

        private static Dictionary<string, string> _it;
        private static List<Tuple<System.Text.RegularExpressions.Regex, System.Text.RegularExpressions.Regex, string>> _patterns;

        /// <summary>
        /// Testo dell'interfaccia riportato in italiano (per la checklist, che è in italiano anche con il plugin in
        /// inglese), con i valori inseriti nel modello: args[0] = {0}, args[1] = {1}… Testo sconosciuto: com'è.
        /// </summary>
        public static string Italian(string text, out string[] args)
        {
            args = new string[0];
            if (string.IsNullOrEmpty(text)) return text ?? "";
            if (_it == null)
            {
                var it = new Dictionary<string, string>(StringComparer.Ordinal);
                var pats = new List<Tuple<System.Text.RegularExpressions.Regex, System.Text.RegularExpressions.Regex, string>>();
                foreach (var kv in En)
                {
                    if (!it.ContainsKey(kv.Value)) it[kv.Value] = kv.Key;
                    if (kv.Key.IndexOf("{0}", StringComparison.Ordinal) < 0 || kv.Key.Replace("{0}", "").Length < 4) continue;
                    try { pats.Add(Tuple.Create(Pattern(kv.Key), Pattern(kv.Value), kv.Key)); } catch (ArgumentException) { }
                }
                _patterns = pats;
                _it = it;
            }
            if (!English) { if (En.ContainsKey(text)) return text; }
            string res = ItalianPart(text, out args, 0);
            if (res != null) return res;
            // messaggi composti («… – famiglie: …»): ogni pezzo per conto suo
            if (text.IndexOf(" – ", StringComparison.Ordinal) > 0)
            {
                string[] parts = text.Split(new[] { " – " }, StringSplitOptions.None);
                string[] first;
                parts[0] = ItalianPart(parts[0], out first, 0) ?? parts[0];
                args = first;
                for (int i = 1; i < parts.Length; i++)
                {
                    string[] dummy;
                    // più problemi separati da «; »: ciascuno per conto suo
                    parts[i] = ItalianPart(parts[i], out dummy, 0)
                        ?? string.Join("; ", parts[i].Split(new[] { "; " }, StringSplitOptions.None).Select(x => ItalianPart(x, out dummy, 0) ?? x));
                }
                return string.Join(" – ", parts);
            }
            return text;
        }

        /// <summary>
        /// Testo in italiano → inglese (per il report in inglese con il plugin in italiano): testi noti, modelli con i
        /// valori («… {0} …»), messaggi composti (« – », «; »). Testo sconosciuto: com'è.
        /// </summary>
        public static string ToEnglish(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            string[] dummy;
            Italian("·", out dummy);   // prepara gli elenchi
            string res = EnglishPart(text, 0);
            if (res != null) return res;
            if (text.IndexOf(" – ", StringComparison.Ordinal) > 0)
                return string.Join(" – ", text.Split(new[] { " – " }, StringSplitOptions.None).Select(p => EnglishPart(p, 0)
                    ?? string.Join("; ", p.Split(new[] { "; " }, StringSplitOptions.None).Select(x => EnglishPart(x, 0) ?? x))));
            return text;
        }

        private static string EnglishPart(string text, int depth)
        {
            string en;
            if (En.TryGetValue(text, out en)) return en;
            if (depth > 3 || _patterns == null) return null;
            foreach (var p in _patterns)
            {
                System.Text.RegularExpressions.Match m = p.Item1.Match(text);
                if (!m.Success) continue;
                var list = new List<string>();
                for (int i = 0; m.Groups["p" + i].Success; i++)
                {
                    string a = m.Groups["p" + i].Value;
                    list.Add(EnglishPart(a, depth + 1) ?? a);
                }
                try { return string.Format(En[p.Item3], list.ToArray()); } catch (FormatException) { return text; }
            }
            return null;
        }

        /// <summary>Traduzione all'indietro di un pezzo; null se non riconosciuto. Anche i valori inseriti si traducono.</summary>
        private static string ItalianPart(string text, out string[] args, int depth)
        {
            args = new string[0];
            string exact;
            if (English && _it.TryGetValue(text, out exact)) return exact;
            if (depth > 3) return null;
            foreach (var p in _patterns)
            {
                System.Text.RegularExpressions.Match m = (English ? p.Item2 : p.Item1).Match(text);
                if (!m.Success) continue;
                var list = new List<string>();
                for (int i = 0; m.Groups["p" + i].Success; i++)
                {
                    string a = m.Groups["p" + i].Value, sub;
                    string[] dummy;
                    sub = English ? ItalianPart(a, out dummy, depth + 1) : null;   // es. «filled in on 6 elements or types»
                    if (sub == null && English && a.IndexOf(", ", StringComparison.Ordinal) > 0)   // es. «project parameter, filled in on …»
                        sub = string.Join(", ", a.Split(new[] { ", " }, StringSplitOptions.None).Select(x => ItalianPart(x, out dummy, depth + 1) ?? x));
                    list.Add(sub ?? a);
                }
                args = list.ToArray();
                try { return string.Format(p.Item3, args); } catch (FormatException) { return text; }
            }
            return null;
        }

        /// <summary>Modello «… {0} … {1} …» → espressione che ne ricava i valori.</summary>
        private static System.Text.RegularExpressions.Regex Pattern(string format)
        {
            string esc = System.Text.RegularExpressions.Regex.Escape(format.Replace("{{", "\u0001").Replace("}}", "\u0002"));
            esc = System.Text.RegularExpressions.Regex.Replace(esc, @"\\\{(\d+)}", m => "(?<p" + m.Groups[1].Value + ">.*?)");
            esc = esc.Replace("\u0001", "\\{").Replace("\u0002", "}");
            return new System.Text.RegularExpressions.Regex("^" + esc + "$", System.Text.RegularExpressions.RegexOptions.Singleline);
        }
    }
}

using System;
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
    }
}

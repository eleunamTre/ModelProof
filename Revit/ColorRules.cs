using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Autodesk.Revit.DB;

namespace ModelProof
{
    /// <summary>
    /// Regola di un pulsante «Colore»: categoria, condizione facoltativa su un parametro, colore. Gli elementi che la
    /// rispettano si disegnano sopra la vista (ColorOverlay), senza filtri né modifiche al modello.
    /// </summary>
    [DataContract]
    internal sealed class ColorRule
    {
        [DataMember] public string Id = Guid.NewGuid().ToString("N");
        [DataMember] public string Name = "";
        [DataMember] public string Category = "";        // BuiltInCategory, es. «OST_Floors»
        [DataMember] public string CategoryName = "";    // nome mostrato quando la regola è stata scelta
        [DataMember] public string Parameter = "";       // vuoto = tutta la categoria
        [DataMember] public string Condition = "";       // uno di ColorRules.Conditions
        [DataMember] public string Value = "";
        [DataMember] public int R = 230, G = 40, B = 40;
        [DataMember] public bool Links;                  // anche gli elementi dei file collegati
        [DataMember] public bool Visible;                // occhio acceso: si colora quando i colori sono accesi

        public bool IsEmpty { get { return string.IsNullOrWhiteSpace(Category); } }

        public string Label
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Name)) return Name.Trim();
                if (IsEmpty) return "";
                return CategoryName.Length > 0 ? CategoryName : Category;
            }
        }

        /// <summary>Descrizione per il suggerimento del pulsante.</summary>
        public string Describe()
        {
            if (IsEmpty) return L.T("Manca la categoria.");
            var sb = new StringBuilder(CategoryName.Length > 0 ? CategoryName : Category);
            if (!string.IsNullOrWhiteSpace(Parameter))
            {
                sb.Append(" – ").Append(Parameter.Trim()).Append(' ').Append(ColorRules.ConditionText(Condition));
                if (ColorRules.NeedsValue(Condition)) sb.Append(" «").Append(Value).Append('»');
            }
            if (Links) sb.Append(L.T(" (anche nei collegamenti)"));
            return sb.ToString();
        }
    }

    /// <summary>Elemento da colorare: con la trasformazione verso il modello aperto e l'istanza del collegamento (-1 se
    /// è del modello aperto).</summary>
    internal sealed class ColorItem
    {
        public Element Element;
        public Transform Transform;
        public long Link = -1;
        /// <summary>Chiave per la selezione: ID dell'elemento, oppure collegamento e ID nel collegamento.</summary>
        public long Key { get { return ColorOverlay.SelKey(Link, Element.Id.Value); } }
    }

    [DataContract]
    internal sealed class ColorRuleFile
    {
        [DataMember] public List<ColorRule> Rules = new List<ColorRule>();
    }

    /// <summary>Regole dei colori, per l'utente (nella cartella del plugin, mai nel file di Revit).</summary>
    internal static class ColorRules
    {
        public static readonly string[] Conditions = { "uguale", "diverso", "contiene", "non contiene", "vuoto", "non vuoto" };

        public static string ConditionText(string c)
        {
            switch (c)
            {
                case "diverso": return L.T("diverso da");
                case "contiene": return L.T("contiene");
                case "non contiene": return L.T("non contiene");
                case "vuoto": return L.T("vuoto");
                case "non vuoto": return L.T("non vuoto");
                default: return L.T("uguale a");
            }
        }

        public static bool NeedsValue(string c) { return c != "vuoto" && c != "non vuoto"; }

        private static string FilePath { get { return Path.Combine(Log.Folder, "colori.json"); } }

        public static List<ColorRule> Load()
        {
            var list = new List<ColorRule>();
            try
            {
                if (File.Exists(FilePath))
                    using (var fs = File.OpenRead(FilePath))
                    {
                        var f = (ColorRuleFile)new DataContractJsonSerializer(typeof(ColorRuleFile)).ReadObject(fs);
                        if (f != null && f.Rules != null) list.AddRange(f.Rules.Where(r => r != null));
                    }
            }
            catch (Exception ex) { Log.Error("Regole colori", ex); }
            foreach (ColorRule r in list) if (string.IsNullOrEmpty(r.Id)) r.Id = Guid.NewGuid().ToString("N");
            return list;
        }

        public static void Save(List<ColorRule> rules)
        {
            try
            {
                Directory.CreateDirectory(Log.Folder);
                string tmp = FilePath + ".tmp";
                using (var fs = File.Create(tmp))
                    new DataContractJsonSerializer(typeof(ColorRuleFile)).WriteObject(fs, new ColorRuleFile { Rules = rules });
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
            }
            catch (Exception ex) { Log.Error("Regole colori", ex); }
        }

        /// <summary>
        /// Regole da colorare: quelle con l'occhio acceso; se nessuna ha l'occhio acceso, tutte quelle complete (e il loro
        /// occhio si accende e si salva).
        /// </summary>
        public static List<ColorRule> ShowAllIfNone(List<ColorRule> rules)
        {
            List<ColorRule> visible = rules.Where(r => r.Visible && !r.IsEmpty).ToList();
            if (visible.Count > 0) return visible;
            visible = rules.Where(r => !r.IsEmpty).ToList();
            if (visible.Count == 0) return visible;
            foreach (ColorRule r in visible) r.Visible = true;
            Save(rules);
            return visible;
        }

        // ------------------------------------------------------------------ elementi della regola

        /// <summary>Valore del parametro come si legge in Revit (istanza, altrimenti tipo); null se non c'è.</summary>
        private static string ParamValue(Element e, string name)
        {
            Parameter p = e.LookupParameter(name);
            if (p == null)
            {
                ElementId t = e.GetTypeId();
                if (t != null && t != ElementId.InvalidElementId)
                {
                    Element te = e.Document.GetElement(t);
                    if (te != null) p = te.LookupParameter(name);
                }
            }
            if (p == null) return null;
            if (!p.HasValue) return "";
            switch (p.StorageType)
            {
                case StorageType.String: return p.AsString() ?? "";
                case StorageType.Integer: return p.AsValueString() ?? p.AsInteger().ToString();
                default: return p.AsValueString() ?? "";
            }
        }

        public static bool Matches(ColorRule r, Element e)
        {
            if (string.IsNullOrWhiteSpace(r.Parameter)) return true;
            string v = ParamValue(e, r.Parameter.Trim());
            if (v == null) return false;   // il parametro non c'è: l'elemento non rientra
            v = v.Trim();
            string w = (r.Value ?? "").Trim();
            switch (r.Condition)
            {
                case "diverso": return !string.Equals(v, w, StringComparison.OrdinalIgnoreCase);
                case "contiene": return v.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0;
                case "non contiene": return v.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0;
                case "vuoto": return v.Length == 0;
                case "non vuoto": return v.Length > 0;
                default: return string.Equals(v, w, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static bool TryCategory(ColorRule r, out BuiltInCategory bic)
        {
            return Enum.TryParse(r.Category ?? "", out bic) && bic != BuiltInCategory.INVALID;
        }

        /// <summary>Elementi della regola nel documento, con la trasformazione verso il documento aperto.</summary>
        public static List<ColorItem> Elements(Document doc, ColorRule r)
        {
            var res = new List<ColorItem>();
            BuiltInCategory bic;
            if (!TryCategory(r, out bic)) return res;
            Add(res, doc, bic, r, Transform.Identity, -1);
            if (r.Links)
                foreach (RevitLinkInstance li in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    Document ld = null;
                    try { ld = li.GetLinkDocument(); } catch { }
                    if (ld != null) Add(res, ld, bic, r, li.GetTotalTransform(), li.Id.Value);
                }
            return res;
        }

        private static void Add(List<ColorItem> res, Document d, BuiltInCategory bic, ColorRule r, Transform t, long link)
        {
            foreach (Element e in new FilteredElementCollector(d).OfCategory(bic).WhereElementIsNotElementType())
            {
                try
                {
                    if (e.ViewSpecific) continue;
                    if (Matches(r, e)) res.Add(new ColorItem { Element = e, Transform = t, Link = link });
                }
                catch { }
            }
        }
    }
}

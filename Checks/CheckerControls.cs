using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace ModelProof
{
    /// <summary>
    /// Controlli già pronti sugli elenchi del file di configurazione: parametri condivisi, codice di categoria,
    /// funzione ammessa, categoria ammessa per il modello, funzione dei muri. Gli elenchi, le colonne e le parti del
    /// nome si leggono dalla regola (chiavi «elenco», «colonna_…», «parte_…»): il codice non conosce i nomi del progetto.
    /// </summary>
    internal sealed partial class Checker
    {
        // ------------------------------------------------------------------ utilità comuni

        private CodeList RuleList(Rule rule, RuleResult rr)
        {
            CodeList list;
            if (rule.ListName.Length > 0 && _cfg.Lists.TryGetValue(rule.ListName, out list)) return list;
            rr.Note = L.T("manca l'elenco della regola («elenco = NOME»)");
            return null;
        }

        private static int Column(Rule rule, string key, int fallback)
        {
            int n;
            return int.TryParse(rule.Get(key).Trim(), out n) && n >= 1 ? n : fallback;
        }

        private static string Part(Rule rule, string key, string fallback)
        {
            string p = rule.Get(key).Trim();
            return p.Length > 0 ? p : fallback;
        }

        /// <summary>
        /// Nome da cui si leggono le parti di un tipo: per i caricabili il nome della famiglia, per i tipi di sistema
        /// il nome del tipo, letto con il formato della regola corrispondente. Match vuoto se il nome non rispetta il
        /// formato (l'errore lo segnala già quella regola).
        /// </summary>
        private Match TypeNameMatch(ElementType type, out string text)
        {
            bool loadable = RevitUtil.IsLoadable(type);
            Rule parser = loadable ? _cfg.FindParser("famiglie caricabili", "Nome famiglia") : _cfg.FindParser("tipi di sistema", "Nome tipo");
            text = loadable ? FamilyNameOf(type) : type.Name;
            if (parser == null || parser.Regex == null || string.IsNullOrEmpty(text)) return Match.Empty;
            return Parse(parser, text);
        }

        private Category CategoryOf(ElementType type, long typeId)
        {
            try
            {
                if (type.Category != null) return type.Category;
                long first;
                if (_typeFirstInstance.TryGetValue(typeId, out first))
                {
                    Element e = _doc.GetElement(new ElementId(first));
                    if (e != null) return e.Category;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// La categoria Revit corrisponde al nome inglese dell'elenco (per id, o per nome con Revit in inglese). Le
        /// facciate continue non sono una categoria ma un tipo di muro: «Curtain Wall» vale per i muri di tipo facciata
        /// continua, «Walls» per gli altri muri.
        /// </summary>
        private static bool SameCategory(Category c, string englishName, ElementType type)
        {
            if (c == null || string.IsNullOrWhiteSpace(englishName)) return false;
            string name = englishName.Trim();
            List<long> ids = RevitUtil.CategoryIds(name);
            long id = c.Id.Value;
            bool same = ids.Contains(id) || string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase);
            if (!same)
            {
                // categorie che Revit separa ma che fanno parte della stessa cosa: cornici e scanalature dei muri sono
                // muri; dal 2024 il terreno è Toposolid invece di Topography
                List<string> also;
                if (!Compatible.TryGetValue(name, out also)) return false;
                foreach (string ost in also)
                {
                    BuiltInCategory bic;
                    if (Enum.TryParse(ost, out bic) && (long)bic == id) return true;
                }
                return false;
            }
            var wt = type as WallType;
            if (wt == null || id != (long)BuiltInCategory.OST_Walls) return true;
            bool curtainName = name.StartsWith("Curtain Wall", StringComparison.OrdinalIgnoreCase);
            bool curtainType = false;
            try { curtainType = wt.Kind == WallKind.Curtain; } catch { }
            return curtainName == curtainType;
        }

        private static readonly Dictionary<string, List<string>> Compatible = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            { "Walls", new List<string> { "OST_Cornices", "OST_Reveals" } },
            { "Topography", new List<string> { "OST_Toposolid" } },
            { "Toposolid", new List<string> { "OST_Topography" } }
        };

        /// <summary>Nome da mostrare per la categoria di un tipo (le facciate continue come «Walls (Curtain Wall)»).</summary>
        private static string CategoryText(Category c, ElementType type)
        {
            var wt = type as WallType;
            try { if (wt != null && wt.Kind == WallKind.Curtain) return c.Name + " (Curtain Wall)"; } catch { }
            return c.Name;
        }

        private Issue TypeIssue(Rule rule, bool error, Target t, string field, string value, string message)
        {
            return MakeIssue(rule, t, error, IssueKind.Controllo, field, value, message);
        }

        // ------------------------------------------------------------------ parametri condivisi

        /// <summary>
        /// Parametri condivisi IN USO nel modello (assegnati ad almeno una categoria del progetto, oppure compilati su
        /// almeno un elemento o tipo): ognuno deve essere nell'elenco della regola. Parametri nascosti (Visible = false,
        /// creati da altri programmi) esclusi. I parametri condivisi solo
        /// registrati nel documento (arrivati con famiglie, mai usati: «fantasma») non contano, e i parametri
        /// dell'elenco che il modello non usa non sono un errore. Chiave facoltativa «prefisso»: si controllano solo i
        /// parametri il cui nome inizia così (maiuscole e minuscole contano).
        /// </summary>
        private void CheckSharedParameters(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            CodeList list = RuleList(rule, rr);
            if (list == null) return;
            string prefix = rule.Get("prefisso").Trim().Trim('"');
            var wanted = new HashSet<string>(list.Codes(1).Select(x => x.Trim()).Where(x => x.Length > 0), StringComparer.Ordinal);
            // «escludi»: nomi o inizi di nome (con * finale) da non controllare
            var skip = ProjectConfig.SplitList(rule.Get("escludi"), ';');
            Func<string, bool> skipped = n => skip.Any(x => x.EndsWith("*")
                ? n.StartsWith(x.Substring(0, x.Length - 1), StringComparison.Ordinal)
                : string.Equals(n, x, StringComparison.Ordinal));
            // con il prefisso si controllano i parametri che iniziano così, più quelli scritti nell'elenco
            Func<string, bool> passes = n => !skipped(n) && (prefix.Length == 0 || n.StartsWith(prefix, StringComparison.Ordinal) || wanted.Contains(n));
            // «criterio»: quando un parametro è «in uso». compilati (di base) = ha un valore su almeno un elemento o tipo
            // del modello; assegnati = è un parametro di progetto; assegnati o compilati = uno dei due
            string criterion = rule.Get("criterio", "compilati").Trim().ToLowerInvariant();
            bool useBound = criterion.Contains("assegnati");
            bool useFilled = criterion.Contains("compilati");

            // parametri condivisi registrati nel documento
            var byGuid = new Dictionary<Guid, string>();
            var sharedIds = new HashSet<long>();
            foreach (SharedParameterElement sp in new FilteredElementCollector(_doc).OfClass(typeof(SharedParameterElement)).Cast<SharedParameterElement>())
            {
                sharedIds.Add(sp.Id.Value);
                string n = (sp.Name ?? "").Trim();
                bool visible = true;
                try { InternalDefinition d = sp.GetDefinition(); if (d != null) visible = d.Visible; } catch { }
                if (visible && passes(n)) byGuid[sp.GuidValue] = n;   // parametri nascosti (di altri programmi): non contano
            }

            // assegnati alle categorie del progetto (condivisi o no)
            var bound = new HashSet<string>(StringComparer.Ordinal);
            var boundGuid = new Dictionary<string, Guid>(StringComparer.Ordinal);   // GUID del parametro di progetto
            var boundProject = new HashSet<string>(StringComparer.Ordinal);
            DefinitionBindingMapIterator it = _doc.ParameterBindings.ForwardIterator();
            while (it.MoveNext())
            {
                var def = it.Key as InternalDefinition;
                if (def == null) continue;
                string n = (def.Name ?? "").Trim();
                bool shown = true;
                try { shown = def.Visible; } catch { }
                if (!shown || !passes(n)) continue;
                int cats = 1;
                try { var b = it.Current as ElementBinding; if (b != null) cats = b.Categories.Size; } catch { }
                if (cats == 0) continue;
                if (sharedIds.Contains(def.Id.Value))
                {
                    bound.Add(n);
                    try { var sp = _doc.GetElement(def.Id) as SharedParameterElement; if (sp != null) boundGuid[n] = sp.GuidValue; } catch { }
                }
                else boundProject.Add(n);
            }

            // compilati su elementi o tipi (anche se arrivano solo dalle famiglie); per ogni GUID anche le famiglie che lo
            // compilano e un elemento da mostrare (prima le istanze), per i nomi doppi
            var filled = new Dictionary<Guid, int>();
            var guidFamilies = new Dictionary<Guid, SortedSet<string>>();
            var guidElement = new Dictionary<Guid, Element>();
            if (byGuid.Count > 0)
                foreach (bool types in new[] { false, true })
                {
                    var coll = new FilteredElementCollector(_doc);
                    IEnumerable<Element> els = types ? coll.WhereElementIsElementType() : coll.WhereElementIsNotElementType();
                    foreach (Element el in els)
                    {
                        try
                        {
                            // solo elementi e tipi del modello (non informazioni di progetto, viste, tavole…)
                            if (el.Category == null || el.Category.CategoryType != CategoryType.Model) continue;
                            foreach (Parameter p in el.Parameters)
                            {
                                if (!p.IsShared) continue;
                                Guid g = p.GUID;
                                if (!byGuid.ContainsKey(g) || !HasValue(p)) continue;
                                int c; filled.TryGetValue(g, out c); filled[g] = c + 1;
                                SortedSet<string> fams;
                                if (!guidFamilies.TryGetValue(g, out fams)) guidFamilies[g] = fams = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
                                string fam = FamilyLabel(el);
                                if (fam.Length > 0 && fams.Count < 6) fams.Add(fam);
                                if (!guidElement.ContainsKey(g)) guidElement[g] = el;
                            }
                        }
                        catch { }
                    }
                }
            var filledByName = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var kv in filled) { int c; filledByName.TryGetValue(byGuid[kv.Key], out c); filledByName[byGuid[kv.Key]] = c + kv.Value; }
            // dove si trova, per nome (tutti i GUID): famiglie che lo compilano e un elemento da mostrare
            Func<string, Issue, Issue> locate = (n, issue) =>
            {
                var guids = byGuid.Where(kv => kv.Value == n).Select(kv => kv.Key).ToList();
                var fams = new SortedSet<string>(guids.Where(guidFamilies.ContainsKey).SelectMany(g => guidFamilies[g]), StringComparer.CurrentCultureIgnoreCase);
                Element show = guids.Where(guidElement.ContainsKey).Select(g => guidElement[g])
                    .OrderBy(e => e is ElementType ? 1 : 0).FirstOrDefault();
                if (fams.Count > 0)
                    issue.Message += " – " + L.F("famiglie: {0}", string.Join(", ", fams.Take(6)) + (fams.Count > 6 ? ", …" : ""));
                if (show != null)
                {
                    issue.ElementId = show.Id.Value;
                    issue.FamilyType = FamilyLabel(show);
                    try { issue.Category = show.Category != null ? show.Category.Name : ""; } catch { }
                    long first;
                    if (!(show is ElementType)) issue.ShowId = show.Id.Value;
                    else if (_typeFirstInstance.TryGetValue(show.Id.Value, out first)) issue.ShowId = first;
                }
                return issue;
            };

            var inUse = new SortedSet<string>((useBound ? bound : Enumerable.Empty<string>()).Concat(useFilled ? filledByName.Keys : Enumerable.Empty<string>()), StringComparer.Ordinal);
            if (!useFilled) filledByName.Clear();   // con «assegnati» i conteggi non servono nei messaggi
            foreach (string n in inUse)
            {
                rr.Checked++;
                var origin = new List<string>();
                if (bound.Contains(n)) origin.Add(L.T("parametro di progetto"));
                int c;
                if (filledByName.TryGetValue(n, out c)) origin.Add(L.F("compilato su {0} elementi o tipi", c));
                string where = string.Join(", ", origin);
                if (!wanted.Contains(n))
                    rr.Issues.Add(locate(n, ControlIssue(rule, error, L.T("Parametro"), n, L.F("parametro condiviso in uso ({0}) non presente nell'elenco [{1}]", where, list.Name))));
                else
                {
                    rr.Issues.Add(OkRow(rule, _info.FileName, _info.RoleText, L.T("Parametro"), n, where));
                    Guid g0;
                    if (!boundGuid.TryGetValue(n, out g0)) g0 = byGuid.Where(kv => kv.Value == n && filled.ContainsKey(kv.Key)).Select(kv => kv.Key).FirstOrDefault();
                    CheckListedParameter(rule, rr, list, n, g0, i => locate(n, i));
                }

                // stesso nome, GUID diversi: conta solo se più GUID sono davvero usati (assegnato o compilato). Quello
                // «giusto» è il GUID del parametro di progetto (o il più compilato); gli altri arrivano da famiglie fatte
                // con un altro file dei parametri condivisi e i loro valori non compaiono negli abachi né nell'IFC
                var used = byGuid.Where(kv => kv.Value == n && (filled.ContainsKey(kv.Key) || (boundGuid.ContainsKey(n) && boundGuid[n] == kv.Key)))
                                 .Select(kv => kv.Key).ToList();
                if (used.Count < 2) continue;
                Guid main;
                bool hasMain = boundGuid.TryGetValue(n, out main) && used.Contains(main);
                if (!hasMain) main = used.OrderByDescending(g => { int k; filled.TryGetValue(g, out k); return k; }).First();
                foreach (Guid g in used.Where(x => x != main))
                {
                    int k; filled.TryGetValue(g, out k);
                    SortedSet<string> fams; guidFamilies.TryGetValue(g, out fams);
                    Element show; guidElement.TryGetValue(g, out show);
                    string famText = fams != null && fams.Count > 0 ? string.Join(", ", fams) + (fams.Count >= 6 ? ", …" : "") : "?";
                    string msg = hasMain
                        ? L.F("stesso nome ma GUID diverso da quello del parametro di progetto ({0}): compilato su {1} elementi o tipi delle famiglie {2}. Negli abachi e nell'IFC si vede solo il parametro di progetto: va sostituito nelle famiglie", g, k, famText)
                        : L.F("stesso nome ma GUID diverso ({0}): compilato su {1} elementi o tipi delle famiglie {2}", g, k, famText);
                    Issue i = ControlIssue(rule, false, L.T("Parametro"), n, msg, show is ElementType ? null : show);
                    if (show is ElementType) { i.FamilyType = FamilyLabel(show); i.ElementId = show.Id.Value; }
                    rr.Issues.Add(i);
                }
            }
            // parametri di progetto NON condivisi con il nome di un parametro dell'elenco
            foreach (string n in boundProject.Where(x => wanted.Contains(x)))
            {
                rr.Checked++;
                rr.Issues.Add(ControlIssue(rule, error, L.T("Parametro"), n, L.T("parametro di progetto NON condiviso: nell'elenco è un parametro condiviso")));
            }
        }

        /// <summary>
        /// Per un parametro dell'elenco in uso: disciplina (colonna «colonna_disciplina»; la disciplina di questo modello
        /// è «disciplina.RUOLO», es. disciplina.IMP = MEP) e tipo di dato (colonna «colonna_tipo»: Testo, Lunghezza,
        /// Volume, Sì/No, Intero, Numero, Materiale, Url). Solo avvisi.
        /// </summary>
        private void CheckListedParameter(Rule rule, RuleResult rr, CodeList list, string name, Guid guid, Func<Issue, Issue> locate)
        {
            int cDisc = Column(rule, "colonna_disciplina", 0), cType = Column(rule, "colonna_tipo", 0);
            ConfigRow row = list.Rows.FirstOrDefault(r => string.Equals(r.Cell(0).Trim(), name, StringComparison.Ordinal));
            if (row == null) return;
            string mine = _info.Role != null ? rule.Get("disciplina." + _info.Role).Trim() : "";
            if (cDisc > 0 && mine.Length > 0)
            {
                var allowed = row.Cell(cDisc - 1).Split(new[] { " e ", ",", ";", "/", "+" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if (allowed.Count > 0 && !allowed.Any(a => string.Equals(a, mine, StringComparison.OrdinalIgnoreCase)))
                    rr.Issues.Add(locate(ControlIssue(rule, false, L.T("Parametro"), name,
                        L.F("parametro previsto per {0}, usato nel modello {1} ({2})", string.Join(", ", allowed), _info.RoleText, mine))));
            }
            if (cType > 0 && guid != Guid.Empty)
            {
                ForgeTypeId expected = SpecOf(row.Cell(cType - 1));
                if (expected == null) return;
                try
                {
                    SharedParameterElement sp = SharedParameterElement.Lookup(_doc, guid);
                    InternalDefinition d = sp != null ? sp.GetDefinition() : null;
                    ForgeTypeId actual = d != null ? d.GetDataType() : null;
                    if (actual != null && !actual.Equals(expected))
                        // tipo di dato diverso da quello dell'elenco: è un errore (con la gravità della regola), non un avviso
                        rr.Issues.Add(locate(ControlIssue(rule, rule.Severity == "errore", L.T("Parametro"), name,
                            L.F("tipo di dato «{0}», nell'elenco «{1}»", SpecLabel(actual), SpecLabel(expected)))));
                }
                catch { }
            }
        }

        private static ForgeTypeId SpecOf(string text)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "testo": case "text": return SpecTypeId.String.Text;
                case "lunghezza": case "length": return SpecTypeId.Length;
                case "volume": return SpecTypeId.Volume;
                case "area": return SpecTypeId.Area;
                case "sì/no": case "si/no": case "yes/no": return SpecTypeId.Boolean.YesNo;
                case "intero": case "integer": return SpecTypeId.Int.Integer;
                case "numero": case "number": return SpecTypeId.Number;
                case "materiale": case "material": return SpecTypeId.Reference.Material;
                case "url": return SpecTypeId.String.Url;
                default: return null;
            }
        }

        /// <summary>
        /// Nome del tipo di dato: quello ufficiale di Revit (Text, Length… o Testo, Lunghezza…) quando il plugin parla la
        /// lingua di Revit; se no la traduzione del plugin degli stessi nomi.
        /// </summary>
        private static string SpecLabel(ForgeTypeId id)
        {
            if (L.SameAsRevit)
                try { string official = LabelUtils.GetLabelForSpec(id); if (!string.IsNullOrEmpty(official)) return official; } catch { }
            var known = new[]
            {
                Tuple.Create(SpecTypeId.String.Text, "Testo"), Tuple.Create(SpecTypeId.Length, "Lunghezza"),
                Tuple.Create(SpecTypeId.Volume, "Volume"), Tuple.Create(SpecTypeId.Area, "Area"),
                Tuple.Create(SpecTypeId.Boolean.YesNo, "Sì/No"), Tuple.Create(SpecTypeId.Int.Integer, "Intero"),
                Tuple.Create(SpecTypeId.Number, "Numero"), Tuple.Create(SpecTypeId.Reference.Material, "Materiale"),
                Tuple.Create(SpecTypeId.String.Url, "URL")
            };
            foreach (var k in known) if (k.Item1.Equals(id)) return L.T(k.Item2);
            try { return LabelUtils.GetLabelForSpec(id); } catch { return id.TypeId; }
        }

        /// <summary>Famiglia (o tipo di sistema) di un elemento o di un tipo, per i messaggi.</summary>
        private string FamilyLabel(Element el)
        {
            try
            {
                var type = el as ElementType ?? _doc.GetElement(el.GetTypeId()) as ElementType;
                if (type == null) return "";
                var fs = type as FamilySymbol;
                return fs != null && fs.Family != null ? fs.Family.Name : (type.FamilyName ?? "") + " : " + type.Name;
            }
            catch { return ""; }
        }

        private static bool HasValue(Parameter p)
        {
            try
            {
                if (!p.HasValue) return false;
                if (p.StorageType == StorageType.String) { string v = p.AsString(); return v != null && v.Trim().Length > 0; }
                return true;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ codice di categoria e funzione

        /// <summary>Elenco delle categorie: codice → nomi delle categorie Revit, e nome della categoria → righe.</summary>
        private sealed class CategoryTable
        {
            public readonly Dictionary<string, List<string>> ByCode = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            public readonly List<string[]> Rows = new List<string[]>();   // codice, categoria, discipline
        }

        private CategoryTable ReadCategories(Rule rule, CodeList list)
        {
            int cCode = Column(rule, "colonna_codice", 1), cCat = Column(rule, "colonna_categoria", 2), cDisc = Column(rule, "colonna_discipline", 4);
            var t = new CategoryTable();
            foreach (ConfigRow r in list.Rows)
            {
                string code = r.Cell(cCode - 1).Trim(), cat = r.Cell(cCat - 1).Trim();
                if (code.Length == 0 || cat.Length == 0) continue;
                List<string> l;
                if (!t.ByCode.TryGetValue(code, out l)) t.ByCode[code] = l = new List<string>();
                if (!l.Contains(cat)) l.Add(cat);
                t.Rows.Add(new[] { code, cat, r.Cell(cDisc - 1).Trim() });
            }
            return t;
        }

        /// <summary>Codice di categoria del nome (CAT) coerente con la categoria Revit del tipo.</summary>
        private void CheckCategoryCode(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            CodeList list = RuleList(rule, rr);
            if (list == null) return;
            CategoryTable table = ReadCategories(rule, list);
            string part = Part(rule, "parte_categoria", "CAT");
            foreach (Target t in Targets("tipi"))
            {
                string text;
                Match m = TypeNameMatch(t.Type, out text);
                if (!m.Success || !m.Groups[part].Success) continue;   // nome fuori formato: lo segnala la regola del nome
                rr.Checked++;
                string code = m.Groups[part].Value;
                List<string> cats;
                Category c = CategoryOf(t.Type, t.Id);
                if (!table.ByCode.TryGetValue(code, out cats))
                    rr.Issues.Add(TypeIssue(rule, error, t, part, code, L.F("codice «{0}» non nell'elenco [{1}]", code, list.Name)));
                else if (c != null && !cats.Any(n => SameCategory(c, n, t.Type)))
                    rr.Issues.Add(TypeIssue(rule, error, t, part, code,
                        L.F("«{0}» indica {1}, ma la categoria Revit è {2}", code, string.Join(" / ", cats), CategoryText(c, t.Type))));
                else
                    rr.Issues.Add(MakeOkFor(rule, t, part, code, string.Join(" / ", cats)));
            }
        }

        /// <summary>Funzione (fn) del nome tra quelle ammesse per il codice di categoria; categoria senza funzioni = libera.</summary>
        private void CheckAllowedFunction(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            CodeList list = RuleList(rule, rr);
            if (list == null) return;
            int cCode = Column(rule, "colonna_codice", 1), cFun = Column(rule, "colonna_funzione", 2);
            var allowed = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (ConfigRow r in list.Rows)
            {
                string code = r.Cell(cCode - 1).Trim(), fu = r.Cell(cFun - 1).Trim();
                if (code.Length == 0 || fu.Length == 0) continue;
                HashSet<string> s;
                if (!allowed.TryGetValue(code, out s)) allowed[code] = s = new HashSet<string>(StringComparer.Ordinal);
                s.Add(fu);
            }
            string pCat = Part(rule, "parte_categoria", "CAT"), pFun = Part(rule, "parte_funzione", "fn");
            foreach (Target t in Targets("tipi"))
            {
                string text;
                Match m = TypeNameMatch(t.Type, out text);
                if (!m.Success || !m.Groups[pCat].Success || !m.Groups[pFun].Success) continue;
                rr.Checked++;
                string code = m.Groups[pCat].Value, fu = m.Groups[pFun].Value;
                HashSet<string> ok;
                if (!allowed.TryGetValue(code, out ok))
                    rr.Issues.Add(MakeOkFor(rule, t, pFun, code + "." + fu, L.F("nessuna funzione in elenco per {0}: libera", code)));
                else if (!ok.Contains(fu))
                    rr.Issues.Add(TypeIssue(rule, error, t, pFun, code + "." + fu,
                        L.F("funzione «{0}» non ammessa per {1} (ammesse: {2})", fu, code, string.Join(", ", ok.OrderBy(x => x, StringComparer.Ordinal)))));
                else
                    rr.Issues.Add(MakeOkFor(rule, t, pFun, code + "." + fu, ""));
            }
        }

        /// <summary>Categoria di ogni tipo usato ammessa per le discipline del modello (chiave «RUOLO.discipline»).</summary>
        private void CheckAllowedCategory(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            CodeList list = RuleList(rule, rr);
            if (list == null) return;
            ConfigSection models = _cfg.File.Find("MODELLI");
            List<string> mine = ProjectConfig.SplitList(models != null && _info.Role != null ? models.Get(_info.Role + ".discipline") : "", ',');
            if (mine.Count == 0)
            {
                rr.Note = L.F("discipline del modello {0} non indicate in [MODELLI]", _info.RoleText);
                return;
            }
            CategoryTable table = ReadCategories(rule, list);
            foreach (Target t in Targets("tipi"))
            {
                Category c = CategoryOf(t.Type, t.Id);
                if (c == null) continue;
                rr.Checked++;
                List<string[]> rows = table.Rows.Where(r => SameCategory(c, r[1], t.Type)).ToList();
                if (rows.Count == 0)
                {
                    rr.Issues.Add(TypeIssue(rule, false, t, L.T("Categoria"), CategoryText(c, t.Type), L.F("categoria non presente nell'elenco [{0}]", list.Name)));
                    continue;
                }
                var disc = new HashSet<string>(rows.SelectMany(r => ProjectConfig.SplitList(r[2], ',')), StringComparer.OrdinalIgnoreCase);
                if (disc.Overlaps(mine))
                    rr.Issues.Add(MakeOkFor(rule, t, L.T("Categoria"), CategoryText(c, t.Type), string.Join(", ", disc.OrderBy(x => x))));
                else
                    rr.Issues.Add(TypeIssue(rule, error, t, L.T("Categoria"), CategoryText(c, t.Type),
                        L.F("categoria non ammessa per il modello {0} ({1}): ammessa per {2}", _info.RoleText, string.Join(", ", mine), string.Join(", ", disc.OrderBy(x => x)))));
            }
        }

        /// <summary>
        /// Classe IFC del tipo coerente con il codice di categoria del nome: il valore del campo (di base «Export Type to
        /// IFC As») deve essere una delle classi IFC dell'elenco per quel codice (colonna «colonna_ifc», classi separate
        /// da «;» o «,»). Si confronta senza maiuscole, senza il «Type» finale e senza il tipo predefinito dopo il punto
        /// (IfcWallType e IfcWall.SOLIDWALL valgono IfcWall). Codici senza classi in elenco: non controllati; campo
        /// vuoto: lo segnala la regola sui parametri IFC.
        /// </summary>
        private void CheckIfcClass(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            CodeList list = RuleList(rule, rr);
            if (list == null) return;
            int cCode = Column(rule, "colonna_codice", 1), cIfc = Column(rule, "colonna_ifc", 5);
            string part = Part(rule, "parte_categoria", "CAT");
            string field = rule.Fields.Count > 0 ? rule.Fields[0] : "Export Type to IFC As";
            var classes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (ConfigRow r in list.Rows)
            {
                string code = r.Cell(cCode - 1).Trim();
                if (code.Length == 0) continue;
                List<string> l;
                if (!classes.TryGetValue(code, out l)) classes[code] = l = new List<string>();
                foreach (string c in r.Cell(cIfc - 1).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                    if (c.Trim().Length > 0 && !l.Contains(c.Trim())) l.Add(c.Trim());
            }
            // classi per categoria + funzione, al posto di quelle della sola categoria: «CAT.fn: classe ; classe | …»
            // (es. «WA.ri: IfcCovering» per i rivestimenti, che non sono muri)
            string fnPart = Part(rule, "parte_funzione", "fn");
            var byFunction = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string item in rule.Get("classi_funzione").Split('|'))
            {
                int colon = item.IndexOf(':');
                if (colon <= 0) continue;
                string key = item.Substring(0, colon).Trim();
                var l = item.Substring(colon + 1).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if (key.Length > 0 && l.Count > 0) byFunction[key] = l;
            }
            foreach (Target t in Targets("tipi"))
            {
                string text;
                Match m = TypeNameMatch(t.Type, out text);
                if (!m.Success || !m.Groups[part].Success) continue;
                string code = m.Groups[part].Value;
                List<string> allowed;
                if (m.Groups[fnPart].Success && byFunction.TryGetValue(code + "." + m.Groups[fnPart].Value, out allowed))
                    code = code + "." + m.Groups[fnPart].Value;
                else if (!classes.TryGetValue(code, out allowed) || allowed.Count == 0) continue;
                string value = RevitUtil.ValueOf(RevitUtil.FindParameter(t.Type, field), _doc);
                if (string.IsNullOrWhiteSpace(value)) continue;
                rr.Checked++;
                string v = IfcBase(value);
                if (allowed.Any(a => string.Equals(IfcBase(a), v, StringComparison.OrdinalIgnoreCase)))
                    rr.Issues.Add(MakeOkFor(rule, t, field, value, string.Format("{0}: {1}", code, string.Join(", ", allowed))));
                else
                    rr.Issues.Add(TypeIssue(rule, error, t, field, value,
                        L.F("classe IFC «{0}» non prevista per «{1}» (previste: {2})", value, code, string.Join(", ", allowed))));
            }
        }

        // ------------------------------------------------------------------ abachi per categoria (es. IFC_Walls)

        /// <summary>
        /// Abachi per categoria (es. IFC): sono quelli il cui nome inizia con «prefisso» (di base IFC, maiuscole e
        /// minuscole non contano) e si riconoscono dalla loro categoria, non dal nome: così vanno bene IFC_Walls,
        /// IFC_Categoria Apparecchi idraulici o IFC_AbacoScale. Per ogni categoria usata dagli elementi del modello (che si
        /// possa mettere in un abaco) ne deve esistere uno, con i campi «campi» (di base Family ; Type; con «solo_questi =
        /// si» nessun altro). Avvisi: più abachi per la stessa categoria; nomi costruiti in modo diverso dalla maggior parte
        /// degli abachi del file (es. IFC_{categoria} contro IFC_Abaco{categoria}); struttura più usata diversa da quella
        /// dei modelli collegati (una riga per collegamento, qualunque siano le loro categorie).
        /// </summary>
        private void CheckCategorySchedules(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            string prefix = rule.Get("prefisso", "IFC").Trim().Trim('"');
            List<string> wanted = ProjectConfig.SplitList(rule.Get("campi", "Family ; Type"), ';');
            string only = rule.Get("solo_questi").Trim().ToLowerInvariant();
            bool onlyThese = only == "si" || only == "sì" || only == "yes";
            // campi in più ammessi per categoria: «Categoria: campo ; campo | Categoria: campo» (avviso, non errore)
            var allowedByCat = new Dictionary<long, List<string>>();
            foreach (string part in rule.Get("campi_ammessi").Split('|'))
            {
                int colon = part.IndexOf(':');
                if (colon <= 0) continue;
                List<string> fl = ProjectConfig.SplitList(part.Substring(colon + 1), ';');
                string cn = part.Substring(0, colon).Trim();
                var ids = RevitUtil.CategoryIds(cn);   // nome inglese, oppure come lo mostra Revit
                if (ids.Count == 0)
                    foreach (Category dc in _doc.Settings.Categories)
                        if (string.Equals(dc.Name, cn, StringComparison.OrdinalIgnoreCase)) ids.Add(dc.Id.Value);
                foreach (long id in ids)
                {
                    List<string> l;
                    if (!allowedByCat.TryGetValue(id, out l)) allowedByCat[id] = l = new List<string>();
                    l.AddRange(fl);
                }
            }

            // altri nomi delle categorie (es. in italiano) dall'elenco della regola: colonna del nome inglese e colonna
            // dei nomi in altre lingue (più nomi separati da «;» o «/»)
            _otherNames = new Dictionary<long, List<string>>();
            CodeList names;
            if (rule.ListName.Length > 0 && _cfg.Lists.TryGetValue(rule.ListName, out names))
            {
                int cEn = Column(rule, "colonna_categoria", 2), cOther = Column(rule, "colonna_nomi", 0);
                if (cOther > 0)
                    foreach (ConfigRow r in names.Rows)
                        foreach (long id in RevitUtil.CategoryIds(r.Cell(cEn - 1).Trim()))
                        {
                            List<string> l;
                            if (!_otherNames.TryGetValue(id, out l)) _otherNames[id] = l = new List<string>();
                            foreach (string n in r.Cell(cOther - 1).Split(new[] { ';', '/' }, StringSplitOptions.RemoveEmptyEntries))
                                if (n.Trim().Length > 0 && !l.Contains(n.Trim())) l.Add(n.Trim());
                        }
            }

            Dictionary<long, List<ViewSchedule>> mine = PrefixedSchedules(_doc, prefix);
            List<ViewSchedule> multi = PrefixedMultiCategory(_doc, prefix);
            // categorie senza abaco dedicato ma con un abaco multicategoria: ok | avviso (di base) | errore
            string multiMode = rule.Get("multicategoria", "avviso").Trim().ToLowerInvariant();

            var cats = new Dictionary<long, Category>();
            foreach (Element e in _instances)
            {
                try
                {
                    Category c = e.Category;
                    while (c != null && c.Parent != null) c = c.Parent;
                    if (c == null || c.CategoryType != CategoryType.Model || cats.ContainsKey(c.Id.Value)) continue;
                    if (!ViewSchedule.IsValidCategoryForSchedule(c.Id)) continue;
                    cats[c.Id.Value] = c;
                }
                catch { }
            }

            // struttura dei nomi (la categoria sostituita da {categoria}) e quella più usata nel file
            var shape = new Dictionary<long, string>();
            foreach (var kv in mine) shape[kv.Key] = NameShape(kv.Value[0].Name, kv.Key, prefix);
            string common = shape.Values.Where(x => x.IndexOf("{", StringComparison.Ordinal) >= 0)
                .GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

            // struttura più usata negli abachi di ogni modello collegato: si confronta con quella di questo file,
            // indipendentemente dalle categorie (i modelli ne hanno di diverse)
            if (common != null)
                foreach (LinkedModel l in _links)
                {
                    try
                    {
                        Dictionary<long, List<ViewSchedule>> theirs = PrefixedSchedules(l.Doc, prefix);
                        string their = theirs.Select(kv => NameShape(kv.Value[0].Name, kv.Key, prefix))
                            .Where(x => x.IndexOf("{", StringComparison.Ordinal) >= 0)
                            .GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
                        rr.Checked++;
                        // riga del confronto tra file: campo e valore dicono che si confrontano le strutture dei nomi
                        // (prima il valore era il nome del file collegato e sembrava il nome di un abaco)
                        string field = L.F("Struttura nomi abachi: confronto con {0}", l.Info.RoleText);
                        string pair = L.F("qui «{0}» – {1} «{2}»", common, l.Info.RoleText, their ?? "?");
                        if (their == null)
                        {
                            if (theirs.Count > 0)
                                rr.Issues.Add(ControlIssue(rule, false, field, pair,
                                    L.F("in {0} ({1}) gli abachi «{2}…» non hanno una struttura riconoscibile", l.Info.RoleText, l.Info.FileName, prefix)));
                        }
                        else if (!string.Equals(their, common, StringComparison.OrdinalIgnoreCase))
                            rr.Issues.Add(ControlIssue(rule, false, field, pair,
                                L.F("i nomi degli abachi sono costruiti in modo diverso da {0} ({1})", l.Info.RoleText, l.Info.FileName)));
                        else
                            rr.Issues.Add(OkRow(rule, l.Info.FileName, l.Info.RoleText, field, pair, L.T("stessa struttura dei nomi")));
                    }
                    catch { }
                }

            // abachi multicategoria: stessi campi richiesti
            foreach (ViewSchedule mv in multi)
            {
                rr.Checked++;
                List<string> mp = FieldProblems(mv, wanted, onlyThese);
                Issue mi = mp.Count > 0
                    ? ControlIssue(rule, error, L.T("Abaco"), mv.Name, string.Join("; ", mp))
                    : OkRow(rule, _info.FileName, _info.RoleText, L.T("Abaco"), mv.Name, L.T("abaco multicategoria"));
                mi.Category = L.T("più categorie");
                mi.ElementId = mv.Id.Value;
                rr.Issues.Add(mi);
            }

            foreach (Category c in cats.Values.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                rr.Checked++;
                List<ViewSchedule> list;
                if (!mine.TryGetValue(c.Id.Value, out list))
                {
                    Issue miss;
                    if (multi.Count > 0 && (multiMode == "ok" || multiMode == "si" || multiMode == "sì"))
                        miss = OkRow(rule, _info.FileName, _info.RoleText, L.T("Abaco"), multi[0].Name, L.F("compresa nell'abaco multicategoria «{0}»", multi[0].Name));
                    else if (multi.Count > 0 && multiMode == "avviso")
                        miss = ControlIssue(rule, false, L.T("Abaco"), multi[0].Name,
                            L.F("nessun abaco «{0}…» della categoria {1}: è compresa nell'abaco multicategoria «{2}»", prefix, c.Name, multi[0].Name));
                    else
                        miss = ControlIssue(rule, error, L.T("Abaco"), "", L.F("manca un abaco «{0}…» della categoria {1}", prefix, c.Name));
                    miss.Category = c.Name;
                    rr.Issues.Add(miss);
                    continue;
                }
                ViewSchedule vs = list[0];
                var notes = new List<string>();
                if (list.Count > 1) notes.Add(L.F("più abachi per la stessa categoria: {0}", string.Join(", ", list.Select(x => x.Name))));
                List<string> allowedHere, allowedFound;
                allowedByCat.TryGetValue(c.Id.Value, out allowedHere);
                List<string> problems = FieldProblems(vs, wanted, onlyThese, allowedHere, out allowedFound);
                var fields = new List<ScheduleField>();
                try { ScheduleDefinition def = vs.Definition; foreach (ScheduleFieldId id in def.GetFieldOrder()) fields.Add(def.GetField(id)); } catch { }

                string sh = shape[c.Id.Value];
                if (common != null && sh != common)
                    notes.Add(L.F("nome costruito diversamente dagli altri abachi del file (di solito «{0}»)", common));

                Func<string> fieldList = () => string.Join(", ", fields.Select(f => { try { return f.GetName(); } catch { return "?"; } }));
                // campi in più ammessi: avviso a parte (si sa che ci sono, ma non sono un errore)
                if (allowedFound.Count > 0)
                {
                    Issue a = ControlIssue(rule, false, L.T("Abaco"), vs.Name, L.F("campi in più ammessi: {0}", string.Join(", ", allowedFound)));
                    a.Category = c.Name;
                    a.ElementId = vs.Id.Value;
                    rr.Issues.Add(a);
                }
                // campi in più: riga a parte (la frase della checklist li elenca da sola)
                string extraP = problems.FirstOrDefault(x => x.StartsWith(L.F("campi in più: {0}", ""), StringComparison.Ordinal));
                if (extraP != null && problems.Count > 1)
                {
                    problems.Remove(extraP);
                    Issue x2 = ControlIssue(rule, error, L.T("Abaco"), vs.Name, extraP);
                    x2.Category = c.Name;
                    x2.ElementId = vs.Id.Value;
                    rr.Issues.Add(x2);
                }
                Issue i;
                if (problems.Count > 0) i = ControlIssue(rule, error, L.T("Abaco"), vs.Name, string.Join("; ", problems));
                else if (allowedFound.Count > 0 && notes.Count == 0) continue;
                else if (notes.Count > 0) i = ControlIssue(rule, false, L.T("Abaco"), vs.Name, string.Join("; ", notes));
                else i = OkRow(rule, _info.FileName, _info.RoleText, L.T("Abaco"), vs.Name, fieldList());
                i.Category = c.Name;
                i.ElementId = vs.Id.Value;
                rr.Issues.Add(i);
                if (problems.Count > 0 && notes.Count > 0)
                {
                    Issue n = ControlIssue(rule, false, L.T("Nome abaco"), vs.Name, string.Join("; ", notes));
                    n.Category = c.Name;
                    n.ElementId = vs.Id.Value;
                    rr.Issues.Add(n);
                }
            }
        }

        /// <summary>Abachi multicategoria del documento il cui nome inizia con il prefisso.</summary>
        private List<ViewSchedule> PrefixedMultiCategory(Document doc, string prefix)
        {
            var list = new List<ViewSchedule>();
            foreach (ViewSchedule vs in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>())
            {
                try
                {
                    if (vs.IsTemplate || vs.IsTitleblockRevisionSchedule) continue;
                    if (!vs.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    ElementId cat = vs.Definition.CategoryId;
                    if ((cat == null || cat == ElementId.InvalidElementId) && FilteredCategory(doc, vs) == null) list.Add(vs);
                }
                catch { }
            }
            return list.OrderBy(v => v.Name, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Categoria di un abaco multicategoria filtrato «Category uguale a …» (per ID o per nome: nella lingua di Revit,
        /// in inglese o come nell'elenco della regola). Null se non ha un filtro così.
        /// </summary>
        private ElementId FilteredCategory(Document doc, ViewSchedule vs)
        {
            try
            {
                ScheduleDefinition def = vs.Definition;
                foreach (ScheduleFilter f in def.GetFilters())
                {
                    if (f.FilterType != ScheduleFilterType.Equal) continue;
                    ScheduleField field = def.GetField(f.FieldId);
                    if (field == null || field.ParameterId == null || field.ParameterId.Value != (long)BuiltInParameter.ELEM_CATEGORY_PARAM) continue;
                    if (f.IsElementIdValue)
                    {
                        ElementId id = f.GetElementIdValue();
                        if (id != null && id != ElementId.InvalidElementId) return id;
                    }
                    if (f.IsStringValue)
                    {
                        string name = (f.GetStringValue() ?? "").Trim();
                        foreach (Category c in doc.Settings.Categories)
                            if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) return c.Id;
                        foreach (long id in RevitUtil.CategoryIds(name)) return new ElementId(id);
                        foreach (var kv in _otherNames)
                            if (kv.Value.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) return new ElementId(kv.Key);
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>Campi mancanti (o in più, con solo_questi) di un abaco rispetto a quelli richiesti.</summary>
        private static List<string> FieldProblems(ViewSchedule vs, List<string> wanted, bool onlyThese)
        {
            List<string> ok;
            return FieldProblems(vs, wanted, onlyThese, null, out ok);
        }

        /// <summary>
        /// Come sopra; i campi in più che sono tra «allowed» (campi_ammessi per la categoria) non sono un problema e si
        /// restituiscono in «allowedFound» (diventano un avviso).
        /// </summary>
        private static List<string> FieldProblems(ViewSchedule vs, List<string> wanted, bool onlyThese, List<string> allowed, out List<string> allowedFound)
        {
            allowedFound = new List<string>();
            var problems = new List<string>();
            var fields = new List<ScheduleField>();
            var filterFields = new HashSet<int>();   // campi usati solo per filtrare (es. Category): non contano come «in più»
            try
            {
                ScheduleDefinition def = vs.Definition;
                foreach (ScheduleFieldId id in def.GetFieldOrder()) fields.Add(def.GetField(id));
                foreach (ScheduleFilter f in def.GetFilters()) filterFields.Add(f.FieldId.IntegerValue);
            }
            catch { }
            var matched = new HashSet<int>();
            foreach (string w in wanted)
            {
                int at = fields.FindIndex(f => FieldIs(f, w));
                if (at < 0) problems.Add(L.F("manca il campo «{0}»", w));
                else matched.Add(at);
            }
            if (onlyThese)
            {
                var extra = new List<string>();
                foreach (ScheduleField f in fields.Where((f, k) => !matched.Contains(k) && !filterFields.Contains(f.FieldId.IntegerValue)))
                {
                    string name; try { name = f.GetName(); } catch { name = "?"; }
                    if (allowed != null && allowed.Any(a => FieldIs(f, a))) allowedFound.Add(name);
                    else extra.Add(name);
                }
                if (extra.Count > 0) problems.Add(L.F("campi in più: {0}", string.Join(", ", extra)));
            }
            return problems;
        }

        /// <summary>Abachi del documento il cui nome inizia con il prefisso, per categoria (gli abachi multicategoria no).</summary>
        private Dictionary<long, List<ViewSchedule>> PrefixedSchedules(Document doc, string prefix)
        {
            var map = new Dictionary<long, List<ViewSchedule>>();
            foreach (ViewSchedule vs in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>())
            {
                try
                {
                    if (vs.IsTemplate || vs.IsTitleblockRevisionSchedule) continue;
                    if (!vs.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    ElementId cat = vs.Definition.CategoryId;
                    // multicategoria filtrato «Category = …»: vale come abaco di quella categoria
                    if (cat == null || cat == ElementId.InvalidElementId) cat = FilteredCategory(doc, vs);
                    if (cat == null || cat == ElementId.InvalidElementId) continue;
                    List<ViewSchedule> l;
                    if (!map.TryGetValue(cat.Value, out l)) map[cat.Value] = l = new List<ViewSchedule>();
                    l.Add(vs);
                }
                catch { }
            }
            foreach (var l in map.Values) l.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
            return map;
        }

        /// <summary>
        /// Struttura del nome di un abaco: il nome della categoria (come lo mostra Revit, in inglese o come nella colonna
        /// «colonna_nomi» dell'elenco della regola, senza badare a spazi e maiuscole) diventa {categoria}, es. «IFC_Abaco{categoria}». Se il nome non contiene la categoria resta com'è.
        /// </summary>
        private Dictionary<long, List<string>> _otherNames = new Dictionary<long, List<string>>();

        private string NameShape(string name, long categoryId, string prefix)
        {
            string local = "";
            try { Category c = Category.GetCategory(_doc, new ElementId(categoryId)); if (c != null) local = c.Name; } catch { }
            var candidates = new List<string> { local, RevitUtil.EnglishName(categoryId) };
            List<string> more;
            if (_otherNames.TryGetValue(categoryId, out more)) candidates.AddRange(more);
            // prima i nomi più lunghi (es. «Pilastri strutturali» prima di «Pilastri»)
            foreach (string cat in candidates.Where(x => !string.IsNullOrEmpty(x)).Distinct().OrderByDescending(x => x.Length))
            {
                if (string.IsNullOrEmpty(cat)) continue;
                string pattern = string.Join(@"[\s_]*", cat.Split(new[] { ' ', '_' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
                Match m = Regex.Match(name, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (m.Success) return name.Substring(0, m.Index) + "{" + L.T("categoria") + "}" + name.Substring(m.Index + m.Length);
            }
            return name;
        }

        /// <summary>Il campo dell'abaco è quello indicato: per nome (come lo mostra Revit) o per parametro (Family, Type…).</summary>
        private static bool FieldIs(ScheduleField f, string wanted)
        {
            try
            {
                if (string.Equals(f.GetName(), wanted, StringComparison.OrdinalIgnoreCase)) return true;
                string bipName;
                BuiltInParameter bip;
                if (ScheduleBuilder.KnownFields.TryGetValue(wanted, out bipName) && bipName.Length > 0 && Enum.TryParse(bipName, out bip))
                    return f.ParameterId != null && f.ParameterId.Value == (long)bip;
            }
            catch { }
            return false;
        }

        // ------------------------------------------------------------------ modelli generici e famiglie in place

        /// <summary>
        /// Istanze 3D da guardare a mano (come nello script Dynamo dell'utente): famiglie in place di qualsiasi categoria
        /// (gravità della regola, di solito errore) e istanze delle categorie «categorie» (di base Generic Models, avviso
        /// «da controllare»). Comprese le opzioni di progetto secondarie, indicate nel messaggio. Una riga per istanza.
        /// </summary>
        private void CheckGenericAndInPlace(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            var genericIds = new HashSet<long>();
            List<string> cats = ProjectConfig.SplitList(rule.Get("categorie", "Generic Models"), ';');
            foreach (string c in cats) foreach (long id in RevitUtil.CategoryIds(c)) genericIds.Add(id);
            if (genericIds.Count == 0) genericIds.Add((long)BuiltInCategory.OST_GenericModel);
            int inPlace = 0, generic = 0;
            foreach (FamilyInstance fi in new FilteredElementCollector(_doc).OfClass(typeof(FamilyInstance))
                         .WhereElementIsNotElementType().Cast<FamilyInstance>())
            {
                try
                {
                    if (fi.ViewSpecific || fi.Category == null || fi.Category.CategoryType != CategoryType.Model) continue;
                    if (fi.SuperComponent != null) continue;                    // annidate: conta la famiglia che le contiene
                    FamilySymbol sym = fi.Symbol;
                    Family fam = sym != null ? sym.Family : null;
                    bool isInPlace = fam != null && fam.IsInPlace;
                    bool isGeneric = genericIds.Contains(fi.Category.Id.Value);
                    if (!isInPlace && !isGeneric) continue;
                    rr.Checked++;
                    string option = "";
                    try { if (fi.DesignOption != null && !fi.DesignOption.IsPrimary) option = fi.DesignOption.Name ?? ""; } catch { }
                    string msg = isInPlace
                        ? (isGeneric ? L.T("famiglia in place (modello generico)") : L.T("famiglia in place"))
                        : L.T("modello generico: da controllare");
                    if (option.Length > 0) msg += " – " + L.F("opzione di progetto «{0}»", option);
                    Issue i = ControlIssue(rule, isInPlace ? error : false, L.T("Famiglia"), fam != null ? fam.Name ?? "" : "", msg, fi);
                    i.FamilyType = (fam != null ? fam.Name + " : " : "") + (sym != null ? sym.Name : "");
                    rr.Issues.Add(i);
                    if (isInPlace) inPlace++; else generic++;
                }
                catch { }
            }
            if (inPlace + generic > 0) rr.Note = L.F("{0} famiglie in place, {1} modelli generici", inPlace, generic);
        }

        // ------------------------------------------------------------------ sistemi impiantistici (istanze)

        /// <summary>
        /// Singoli sistemi di tubazioni e condotti (non i circuiti elettrici), come nel System Browser:
        /// «vuoti = si»: sistema senza elementi collegati (né componenti né rete), di solito un residuo;
        /// «nome_come_tipo = si»: il nome del sistema deve essere il nome del suo tipo, eventualmente seguito da uno
        /// spazio e altro (es. tipo AA_1: «AA_1», «AA_1 2» vanno bene, «Meccanico AA_1» no).
        /// </summary>
        /// <summary>
        /// Locali che sbordano: (1) due locali della stessa fase che occupano in parte lo stesso spazio (es. un'area esterna
        /// che scende dentro un locale interrato, o un locale che in altezza arriva nel piano sopra): Revit non lo
        /// impedisce tra livelli diversi; (2) scale (rampe e pianerottoli) dentro un locale che non è un vano scala (es. un
        /// bagno disegnato in pianta oltre la scala): avviso da controllare, perché gli elementi lì prendono quel locale e
        /// così si codificano. Vani scala riconosciuti dal nome («nomi_vano_scala = …», di base «scal»).
        /// </summary>
        private void CheckOverlappingRooms(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            var rooms = new List<Tuple<Room, BoundingBoxXYZ, long>>();
            foreach (Room r in new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
            {
                try
                {
                    if (r.Area <= 0 || r.Location == null) continue;
                    BoundingBoxXYZ bb = r.get_BoundingBox(null);
                    if (bb == null) continue;
                    Parameter ph = r.get_Parameter(BuiltInParameter.ROOM_PHASE);
                    rooms.Add(Tuple.Create(r, bb, ph != null ? ph.AsElementId().Value : -1L));
                }
                catch { }
            }
            rr.Checked = rooms.Count;

            // (1) locali sovrapposti: punti a griglia dentro ciascuno, provati negli altri il cui ingombro si sovrappone
            const double tol = 0.05;   // ~1,5 cm: ingombri che si toccano soltanto non contano
            var samples = new Dictionary<int, List<XYZ>>();
            Func<int, List<XYZ>> pts = k =>
            {
                List<XYZ> l;
                if (!samples.TryGetValue(k, out l)) samples[k] = l = RoomGrid(rooms[k].Item1, rooms[k].Item2);
                return l;
            };
            for (int i = 0; i < rooms.Count; i++)
                for (int j = i + 1; j < rooms.Count; j++)
                {
                    var a = rooms[i]; var b = rooms[j];
                    if (a.Item3 != b.Item3) continue;
                    BoundingBoxXYZ ba = a.Item2, bb2 = b.Item2;
                    if (ba.Max.X - tol <= bb2.Min.X || bb2.Max.X - tol <= ba.Min.X || ba.Max.Y - tol <= bb2.Min.Y || bb2.Max.Y - tol <= ba.Min.Y
                        || ba.Max.Z - tol <= bb2.Min.Z || bb2.Max.Z - tol <= ba.Min.Z) continue;
                    XYZ where = null;
                    try
                    {
                        where = pts(i).FirstOrDefault(p => b.Item1.IsPointInRoom(p)) ?? pts(j).FirstOrDefault(p => a.Item1.IsPointInRoom(p));
                    }
                    catch { continue; }
                    if (where == null) continue;
                    string z = Math.Round(UnitUtils.ConvertFromInternalUnits(where.Z, UnitTypeId.Meters), 2).ToString(CultureInfo.InvariantCulture);
                    Issue issue = ControlIssue(rule, error, L.T("locale"), a.Item1.Number + " / " + b.Item1.Number,
                        L.F("i locali «{0}» e «{1}» occupano in parte lo stesso spazio (a quota {2} m): uno dei due sborda, in pianta o in altezza; gli elementi lì prendono il locale sbagliato", a.Item1.Number, b.Item1.Number, z), a.Item1);
                    issue.RoomIds = new List<long> { a.Item1.Id.Value, b.Item1.Id.Value };
                    rr.Issues.Add(issue);
                }

            // (2) scale dentro locali che non sono vani scala
            var stairNames = rule.Get("nomi_vano_scala", "scal").Split(';').Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).ToList();
            List<Phase> phases = RoomPhases();
            foreach (Element st in new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_Stairs).WhereElementIsNotElementType())
            {
                if (!(st is Stairs)) continue;
                var count = new Dictionary<long, int>();
                var byId = new Dictionary<long, Room>();
                int total = 0;
                foreach (XYZ p in TopPoints(st))
                {
                    total++;
                    XYZ q = new XYZ(p.X, p.Y, p.Z + 1.0);   // 30 cm sopra il gradino o il pianerottolo
                    Room r = null;
                    try
                    {
                        if (phases.Count == 0) r = _doc.GetRoomAtPoint(q);
                        else foreach (Phase ph in phases) { r = _doc.GetRoomAtPoint(q, ph); if (r != null) break; }
                    }
                    catch { }
                    if (r == null) continue;
                    byId[r.Id.Value] = r;
                    int c;
                    count[r.Id.Value] = count.TryGetValue(r.Id.Value, out c) ? c + 1 : 1;
                }
                foreach (var kv in count)
                {
                    Room r = byId[kv.Key];
                    if (kv.Value < 5 && kv.Value * 10 < total) continue;   // solo un bordo che tocca il locale accanto
                    string name = "";
                    try { name = r.get_Parameter(BuiltInParameter.ROOM_NAME).AsString() ?? ""; } catch { }
                    if (stairNames.Any(t => name.ToLowerInvariant().Contains(t))) continue;
                    Issue issue = ControlIssue(rule, false, L.T("locale"), r.Number + " " + name,
                        L.F("scala dentro il locale «{0} {1}», che non è un vano scala: il locale sborda oltre la scala? (se è giusto, es. un soppalco, segnalo come falso positivo)", r.Number, name), st);
                    issue.RoomIds = new List<long> { r.Id.Value };
                    rr.Issues.Add(issue);
                }
            }
        }

        /// <summary>Punti a griglia dentro un locale (al più ~400 in pianta, almeno ogni 30 cm), a tre altezze.</summary>
        private static List<XYZ> RoomGrid(Room r, BoundingBoxXYZ bb)
        {
            var pts = new List<XYZ>();
            double h = bb.Max.Z - bb.Min.Z, dx = bb.Max.X - bb.Min.X, dy = bb.Max.Y - bb.Min.Y;
            double step = Math.Max(1.0, Math.Sqrt(dx * dy) / 20.0);
            int nx = (int)(dx / step), ny = (int)(dy / step);
            double[] zs = { bb.Min.Z + Math.Min(0.5, h / 4), (bb.Min.Z + bb.Max.Z) / 2.0, bb.Max.Z - Math.Min(0.5, h / 4) };
            try
            {
                for (int ix = 0; ix <= nx; ix++)
                    for (int iy = 0; iy <= ny; iy++)
                        foreach (double z in zs)
                        {
                            var p = new XYZ(bb.Min.X + (ix + 0.5) * dx / (nx + 1), bb.Min.Y + (iy + 0.5) * dy / (ny + 1), z);
                            if (r.IsPointInRoom(p)) pts.Add(p);
                        }
            }
            catch { }
            return pts;
        }

        /// <summary>Baricentri dei triangoli delle facce rivolte in alto (gradini, pianerottoli…), anche nelle sottoparti.</summary>
        private static List<XYZ> TopPoints(Element e)
        {
            var pts = new List<XYZ>();
            try
            {
                GeometryElement ge = e.get_Geometry(new Options { ComputeReferences = false });
                if (ge == null) return pts;
                Action<GeometryElement> scan = null;
                scan = g =>
                {
                    foreach (GeometryObject o in g)
                    {
                        var gi = o as GeometryInstance;
                        if (gi != null) { scan(gi.GetInstanceGeometry()); continue; }
                        var solid = o as Solid;
                        if (solid == null) continue;
                        foreach (Face f in solid.Faces)
                        {
                            var pf = f as PlanarFace;
                            if (pf == null || pf.FaceNormal.Z < 0.7) continue;
                            Mesh m = pf.Triangulate();
                            if (m == null) continue;
                            for (int i = 0; i < m.NumTriangles; i++)
                            {
                                MeshTriangle t = m.get_Triangle(i);
                                pts.Add((t.get_Vertex(0) + t.get_Vertex(1) + t.get_Vertex(2)) / 3.0);
                            }
                        }
                    }
                };
                scan(ge);
            }
            catch { }
            return pts;
        }

        private void CheckMepSystems(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            bool empty = Yes(rule.Get("vuoti", "si"));
            bool naming = Yes(rule.Get("nome_come_tipo", "si"));
            int nEmpty = 0, nName = 0;
            foreach (Autodesk.Revit.DB.MEPSystem sys in new FilteredElementCollector(_doc)
                         .OfClass(typeof(Autodesk.Revit.DB.MEPSystem)).Cast<Autodesk.Revit.DB.MEPSystem>())
            {
                try
                {
                    if (sys is Autodesk.Revit.DB.Electrical.ElectricalSystem) continue;
                    rr.Checked++;
                    string name = sys.Name ?? "";
                    Element st = _doc.GetElement(sys.GetTypeId());
                    string typeName = st != null ? st.Name ?? "" : "";
                    if (empty && IsEmptySystem(sys))
                    {
                        Issue i = ControlIssue(rule, error, L.T("Sistema"), name, L.T("sistema vuoto: nessun elemento collegato"), sys);
                        i.FamilyType = typeName + " : " + name;
                        rr.Issues.Add(i);
                        nEmpty++;
                    }
                    if (naming && typeName.Length > 0
                        && !(name == typeName || name.StartsWith(typeName + " ", StringComparison.Ordinal)))
                    {
                        Issue i = ControlIssue(rule, error, L.T("Sistema"), name,
                            L.F("il nome del sistema non inizia con il nome del suo tipo «{0}»", typeName), sys);
                        i.FamilyType = typeName + " : " + name;
                        rr.Issues.Add(i);
                        nName++;
                    }
                }
                catch { }
            }
            if (nEmpty + nName > 0) rr.Note = L.F("{0} sistemi vuoti, {1} sistemi con un nome diverso dal tipo", nEmpty, nName);
        }

        private static bool Yes(string v)
        {
            v = (v ?? "").Trim().ToLowerInvariant();
            return v == "si" || v == "sì" || v == "yes" || v == "true";
        }

        private static bool IsEmptySystem(Autodesk.Revit.DB.MEPSystem sys)
        {
            ElementSet comps = sys.Elements;
            if (comps != null && !comps.IsEmpty) return false;
            ElementSet net = null;
            var ms = sys as Autodesk.Revit.DB.Mechanical.MechanicalSystem;
            if (ms != null) net = ms.DuctNetwork;
            var ps = sys as Autodesk.Revit.DB.Plumbing.PipingSystem;
            if (ps != null) net = ps.PipingNetwork;
            return net == null || net.IsEmpty;
        }

        // ------------------------------------------------------------------ sistema IFC dei sistemi impiantistici

        /// <summary>
        /// Tipi di sistema impiantistico (tubazioni, condotti) e circuiti elettrici: dalla sigla del sistema nel nome
        /// (parte «parte_sistema», letta con la regola sul nome dei tipi di sistema impiantistico) si cerca nell'elenco
        /// il sistema IFC atteso («colonna_ifc») e le classificazioni Revit compatibili («colonna_classificazione»,
        /// separate da «;»: nomi di MEPSystemClassification o ElectricalSystemType, es. DomesticColdWater, PowerCircuit).
        /// Si controlla: 1) i parametri IFC del tipo (campi della regola), se compilati, indicano quel sistema;
        /// 2) la classificazione di Revit, da cui l'esportatore ricava il sistema quando i parametri sono vuoti, è tra
        /// quelle compatibili. Sigla non in elenco: lo segnala la regola sul nome; colonne vuote: aspetto non controllato.
        /// </summary>
        private void CheckIfcSystem(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            CodeList list = RuleList(rule, rr);
            if (list == null) return;
            int cCode = Column(rule, "colonna_codice", 1), cIfc = Column(rule, "colonna_ifc", 2), cCls = Column(rule, "colonna_classificazione", 4);
            string part = Part(rule, "parte_sistema", "SIS");
            Rule parser = _cfg.FindParser("tipi di sistema impiantistico", "Nome tipo");
            if (parser == null || parser.Regex == null || parser.Regex.GroupNumberFromName(part) < 0)
            {
                rr.Note = L.F("manca una regola sul «Nome tipo» dei tipi di sistema impiantistico con la parte {0}", "{" + part + "}");
                return;
            }
            var ifc = new Dictionary<string, string>(StringComparer.Ordinal);
            var cls = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (ConfigRow r in list.Rows)
            {
                string code = r.Cell(cCode - 1).Trim();
                if (code.Length == 0 || ifc.ContainsKey(code)) continue;
                ifc[code] = r.Cell(cIfc - 1).Trim();
                cls[code] = r.Cell(cCls - 1).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            }
            List<string> fields = rule.Fields.Count > 0 ? rule.Fields : new List<string> { "Export Type to IFC As", "Type IFC Predefined Type" };
            foreach (Target t in Targets("tipi di sistema impiantistico"))
            {
                string name = t.Type != null ? t.Type.Name ?? "" : t.El.Name ?? "";
                Match m = Parse(parser, name);
                if (!m.Success || !m.Groups[part].Success) continue;
                string code = m.Groups[part].Value;
                string expected;
                if (!ifc.TryGetValue(code, out expected)) continue;
                rr.Checked++;
                bool bad = false;

                // 1) parametri IFC del tipo (i circuiti non hanno un tipo)
                bool paramSaysIt = false;   // un parametro IFC indica proprio il sistema della sigla
                if (t.Type != null && expected.Length > 0)
                    foreach (string field in fields)
                    {
                        string value = RevitUtil.ValueOf(RevitUtil.FindParameter(t.Type, field), _doc);
                        if (string.IsNullOrWhiteSpace(value)) continue;
                        string v = value.Trim();
                        int dot = v.LastIndexOf('.');
                        string pre = dot >= 0 ? v.Substring(dot + 1) : v;
                        // una sola classe senza tipo predefinito (es. IfcDistributionSystem) non dice il sistema
                        if (dot < 0 && pre.StartsWith("Ifc", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(pre, expected, StringComparison.OrdinalIgnoreCase)) { paramSaysIt = true; continue; }
                        bad = true;
                        rr.Issues.Add(TypeIssue(rule, error, t, field, value,
                            L.F("la sigla «{0}» corrisponde al sistema IFC {1}, il parametro indica «{2}»", code, expected, value)));
                    }

                // 2) classificazione di Revit
                List<string> allowed = cls[code];
                string current = Classification(t.El);
                if (allowed.Count > 0 && current.Length > 0)
                {
                    bool generic = current.IndexOf("Other", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (allowed.Any(a => SameWord(a, current))) { }
                    else if (generic && paramSaysIt) { }   // classificazione generica, ma il sistema IFC lo dice il parametro
                    else if (generic)
                    {
                        bad = true;
                        string field = fields.Count > 1 ? fields[1] : fields[0];
                        rr.Issues.Add(TypeIssue(rule, error, t, L.T("Classificazione"), current,
                            L.F("classificazione generica «{0}»: all'export IFC il sistema non risulta {1}. Imposta la classificazione {2} oppure compila «{3}» = {1}",
                                current, expected, string.Join(" / ", allowed), field)));
                    }
                    else
                    {
                        bad = true;
                        rr.Issues.Add(TypeIssue(rule, error, t, L.T("Classificazione"), current,
                            L.F("la sigla «{0}» ({1}) non è compatibile con la classificazione «{2}» (compatibili: {3})",
                                code, expected, current, string.Join(", ", allowed))));
                    }
                }
                if (!bad)
                    rr.Issues.Add(MakeOkFor(rule, t, L.T("Classificazione"), current,
                        string.Format("{0}: {1}", code, expected.Length > 0 ? expected : "-")));
            }
        }

        /// <summary>Classificazione Revit di un tipo di tubazione/condotto o di un circuito elettrico ("" se assente).</summary>
        private static string Classification(Element e)
        {
            try
            {
                var mst = e as MEPSystemType;
                if (mst != null)
                    return mst.SystemClassification == MEPSystemClassification.UndefinedSystemClassification ? "" : mst.SystemClassification.ToString();
                var es = e as Autodesk.Revit.DB.Electrical.ElectricalSystem;
                if (es != null)
                    return es.SystemType == Autodesk.Revit.DB.Electrical.ElectricalSystemType.UndefinedSystemType ? "" : es.SystemType.ToString();
            }
            catch { }
            return "";
        }

        /// <summary>Stesso nome senza maiuscole, spazi e trattini (Domestic Cold Water = DomesticColdWater).</summary>
        private static bool SameWord(string a, string b)
        {
            Func<string, string> n = x => new string(x.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            return n(a) == n(b);
        }

        // ------------------------------------------------------------------ coerenza dei nomi tra tipi analoghi

        private static readonly Regex RxDim = new Regex(@"^\d+(?:[.,]\d+)?(?:[xX×]\d+(?:[.,]\d+)?)+$", RegexOptions.CultureInvariant);
        private static readonly Regex RxNum = new Regex(@"^\d+(?:[.,]\d+)?$", RegexOptions.CultureInvariant);
        private static readonly Regex RxCod = new Regex(@"^[A-Z]{1,3}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Struttura di un nome: le parti tra separatori (_ - . spazio) diventano DIM (misure come 85x214), N (numero),
        /// COD (1-3 lettere maiuscole), TXT (altro testo) o «·» (parte vuota); i separatori restano.
        /// Es. «AL_85x214» → «COD_DIM», «AC_95x210_REI» → «COD_DIM_COD».
        /// </summary>
        public static string NameShape(string name)
        {
            var sb = new System.Text.StringBuilder();
            var tok = new System.Text.StringBuilder();
            Action flush = () =>
            {
                string s = tok.ToString();
                sb.Append(s.Length == 0 ? "·" : RxDim.IsMatch(s) ? "DIM" : RxNum.IsMatch(s) ? "N" : RxCod.IsMatch(s) ? "COD" : "TXT");
                tok.Clear();
            };
            foreach (char ch in name ?? "")
            {
                if (ch == '_' || ch == '-' || ch == '.' || ch == ' ') { flush(); sb.Append(ch); }
                else tok.Append(ch);
            }
            flush();
            return sb.ToString();
        }

        /// <summary>
        /// Avviso «da attenzionare», non una regola: tra i tipi dello stesso gruppo (parti del nome indicate in
        /// «raggruppa», es. CAT fn: stessa categoria e funzione) il campo (di base il nome del tipo) dovrebbe avere la
        /// stessa struttura. Si cerca la struttura più comune del gruppo e si segnalano i tipi che ne hanno un'altra
        /// (es. le dimensioni in un altro punto, o mancanti). Solo gruppi con almeno «minimo» tipi (di base 3) e una
        /// struttura prevalente su almeno «soglia» % (di base 60).
        /// </summary>
        private void CheckNameConsistency(Rule rule, RuleResult rr)
        {
            string field = rule.Fields.Count > 0 ? rule.Fields[0] : "Nome tipo";
            var parts = rule.Get("raggruppa", "CAT fn").Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            int min = Column(rule, "minimo", 3);
            int threshold = Column(rule, "soglia", 60);
            var groups = new Dictionary<string, List<Tuple<Target, string, string>>>(StringComparer.Ordinal);
            foreach (Target t in Targets("tipi"))
            {
                string text;
                Match m = TypeNameMatch(t.Type, out text);
                string key;
                if (m.Success && parts.All(p => m.Groups[p].Success)) key = string.Join(".", parts.Select(p => m.Groups[p].Value));
                else continue;   // nome fuori formato: lo segnala la regola del nome
                bool exists;
                string value = ReadField("tipi", t, field, out exists);
                if (!exists || string.IsNullOrWhiteSpace(value)) continue;
                List<Tuple<Target, string, string>> l;
                if (!groups.TryGetValue(key, out l)) groups[key] = l = new List<Tuple<Target, string, string>>();
                l.Add(Tuple.Create(t, value, NameShape(value)));
            }
            foreach (var kv in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var items = kv.Value;
                if (items.Count < min) continue;
                var best = items.GroupBy(x => x.Item3).OrderByDescending(g => g.Count()).First();
                if (best.Count() * 100 < threshold * items.Count) continue;   // nessuna struttura prevalente: niente da dire
                string example = best.First().Item2;
                foreach (var x in items)
                {
                    rr.Checked++;
                    if (x.Item3 == best.Key)
                        rr.Issues.Add(MakeOkFor(rule, x.Item1, field, x.Item2, L.F("{0}: struttura «{1}» come {2} tipi su {3}", kv.Key, best.Key, best.Count(), items.Count)));
                    else
                        rr.Issues.Add(TypeIssue(rule, false, x.Item1, field, x.Item2,
                            L.F("{0}: struttura del nome «{1}» diversa da quella degli altri tipi «{2}» ({3} su {4}, es. «{5}»)",
                                kv.Key, x.Item3, best.Key, best.Count(), items.Count, example)));
                }
            }
        }

        /// <summary>Classe IFC senza tipo predefinito («.SOLIDWALL») e senza «Type» finale.</summary>
        private static string IfcBase(string s)
        {
            string v = (s ?? "").Trim();
            int dot = v.IndexOf('.');
            if (dot > 0) v = v.Substring(0, dot);
            if (v.EndsWith("Type", StringComparison.OrdinalIgnoreCase) && v.Length > 7) v = v.Substring(0, v.Length - 4);
            return v;
        }

        private Issue MakeOkFor(Rule rule, Target t, string field, string value, string message)
        {
            Issue i = MakeIssue(rule, t, false, IssueKind.Controllo, field, value, message.Length > 0 ? message : L.T("conforme"));
            i.Ok = true;
            return i;
        }

        // ------------------------------------------------------------------ funzione dei muri

        /// <summary>
        /// Muri con funzione esterna o interna nel nome (chiavi «esterne» e «interne», es. «ex ; re»): la Function di
        /// Revit del tipo deve concordare (errore, una volta per tipo); i locali ai due lati del muro, se si trovano,
        /// devono concordare (avviso per muro: un muro esterno con locali da entrambi i lati, o interno con un locale
        /// solo da un lato).
        /// </summary>
        private void CheckWallFunction(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            var outside = new HashSet<string>(ProjectConfig.SplitList(rule.Get("esterne"), ';'), StringComparer.Ordinal);
            var inside = new HashSet<string>(ProjectConfig.SplitList(rule.Get("interne"), ';'), StringComparer.Ordinal);
            // rivestimenti (es. «ri ; re»): stanno su un muro, quindi un locale da un lato solo è normale; i locali ai lati
            // non si controllano (la Function sì)
            var finishes = new HashSet<string>(ProjectConfig.SplitList(rule.Get("rivestimenti"), ';'), StringComparer.Ordinal);
            // locali che rappresentano l'esterno (es. aree esterne): ai lati del muro contano come «nessun locale»
            // chiave «locali_esterni = nome ; nome*» (nomi dei locali, con * e ?)
            _outdoorRooms = ProjectConfig.SplitList(rule.Get("locali_esterni"), ';')
                .Select(n => new Regex("^" + Regex.Escape(n.Trim()).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                .ToList();
            if (outside.Count == 0 && inside.Count == 0)
            {
                rr.Note = L.T("mancano «esterne» e «interne» (funzioni del nome da controllare)");
                return;
            }
            string pFun = Part(rule, "parte_funzione", "fn");
            Phase phase = LastPhase();
            var typeDone = new HashSet<long>();
            foreach (Wall w in _instances.OfType<Wall>())
            {
                var type = _doc.GetElement(w.GetTypeId()) as WallType;
                if (type == null) continue;
                string text;
                Match m = TypeNameMatch(type, out text);
                if (!m.Success || !m.Groups[pFun].Success) continue;
                string fu = m.Groups[pFun].Value;
                bool ext = outside.Contains(fu), inn = inside.Contains(fu);
                if (!ext && !inn) continue;
                rr.Checked++;
                var t = new Target { El = w, Type = type, Id = w.Id.Value, ShowId = w.Id.Value, Category = CatName(w), FamilyType = FamType(type) };

                // Function del tipo (una volta per tipo)
                if (typeDone.Add(type.Id.Value))
                {
                    WallFunction f = WallFunction.Interior;
                    bool known = false;
                    try { f = type.Function; known = true; } catch { }
                    if (known)
                    {
                        bool good = ext ? f == WallFunction.Exterior : f == WallFunction.Interior;
                        var tt = new Target { El = type, Type = type, Id = type.Id.Value, ShowId = w.Id.Value, Category = CatName(w), FamilyType = FamType(type) };
                        if (good) rr.Issues.Add(MakeOkFor(rule, tt, "Function", f.ToString(), L.F("«{0}» nel nome", fu)));
                        else rr.Issues.Add(TypeIssue(rule, error, tt, "Function", f.ToString(),
                            L.F("«{0}» nel nome indica un muro {1}, ma la Function del tipo è {2}", fu, ext ? L.T("esterno") : L.T("interno"), f)));
                    }
                }

                // locali ai due lati (non per i rivestimenti)
                if (finishes.Contains(fu)) continue;
                int sides = RoomSides(w, phase);
                if (sides == -2)
                {
                    rr.Issues.Add(MakeOkFor(rule, t, L.T("Locali ai lati"), "=", L.T("lo stesso locale da tutti e due i lati: non si valuta (es. veletta sopra un tetto)")));
                    continue;
                }
                if (sides == -3)
                {
                    rr.Issues.Add(MakeOkFor(rule, t, L.T("Locali ai lati"), "1", L.T("da un lato un altro muro (muro doppio o controparete): non si valuta")));
                    continue;
                }
                if (sides < 0) continue;   // geometria non leggibile
                string found = L.F("locali trovati: {0} lati su 2", sides);
                // (muro esterno con locali dai due lati in basso e più su un lato vuoto: resta segnalato. Può essere un
                // muro in parte interno e in parte esterno, da dividere nel modello, oppure un muro interno dove un locale
                // finisce più in basso: dai locali non si distinguono)
                // muro interno con un lato vuoto, ma oltre uno spazio di meno di 3 m un altro locale: cavedio, nicchia o
                // intercapedine non disegnati come locale
                if (inn && sides == 1 && RoomBeyondGap(w, phase))
                    rr.Issues.Add(MakeOkFor(rule, t, L.T("Locali ai lati"), "1", L.T("dal lato vuoto un altro locale a meno di 3 m (cavedio o nicchia senza locale)")));
                else if (ext && sides == 2)
                    rr.Issues.Add(TypeIssue(rule, false, t, L.T("Locali ai lati"), "2", L.F("muro esterno («{0}») con locali da entrambi i lati", fu)));
                else if (inn && sides == 1)
                    rr.Issues.Add(TypeIssue(rule, false, t, L.T("Locali ai lati"), "1", L.F("muro interno («{0}») con un locale da un solo lato", fu)));
                else
                    rr.Issues.Add(MakeOkFor(rule, t, L.T("Locali ai lati"), sides.ToString(), found));
            }
        }

        private readonly Dictionary<long, List<Room>> _roomCache = new Dictionary<long, List<Room>>();

        /// <summary>Lato di un elemento sottile in cui, a 30 cm dalla faccia, non c'è nessun locale.</summary>
        private sealed class EmptySide
        {
            public double CX, CY;      // centro dell'elemento in pianta
            public XYZ Dir;            // verso il lato
            public double Half;        // metà ingombro lungo Dir
            public double[] Zs;        // quote provate
        }

        private readonly Dictionary<long, List<EmptySide>> _emptySides = new Dictionary<long, List<EmptySide>>();

        /// <summary>
        /// Locali dell'elemento: quelli che Revit associa alle famiglie (Room, ToRoom, FromRoom) più, per gli elementi
        /// sottili che separano due ambienti (pannelli di facciata, porte, finestre, ringhiere, muri), quelli appena oltre
        /// i due lati, in tutte le fasi; se nessuno, il locale al centro dell'ingombro (o appena sopra/sotto).
        /// </summary>
        private bool _curtainSiblings;
        private readonly Dictionary<long, List<Room>> _curtainSystemRooms = new Dictionary<long, List<Room>>();

        private List<Room> RoomsOf(Element e)
        {
            List<Room> list;
            // durante la raccolta dei locali di un sistema di facciata continua non si usa la memoria: i pannelli lì
            // valgono senza i locali del sistema, e non devono restare così per il loro controllo
            if (!_curtainSiblings && _roomCache.TryGetValue(e.Id.Value, out list)) return list;
            list = new List<Room>();
            Action<Room> add = r => { if (r != null && !list.Any(x => x.Id == r.Id)) list.Add(r); };
            try
            {
                // montanti e pannelli di una facciata continua: valgono anche i locali di tutta la facciata (come il muro,
                // che non era segnalato mentre i suoi montanti in un locale vicino sì)
                Element curtainHost = e is Mullion ? ((Mullion)e).Host : e is Panel ? ((Panel)e).Host : null;
                var hw = curtainHost as Wall;
                if (hw != null && hw.Id != e.Id && hw.WallType != null && hw.WallType.Kind == WallKind.Curtain)
                    foreach (Room r in RoomsOf(hw)) add(r);
                // sistema di facciata continua (non è un muro): i locali attorno a tutti i suoi pannelli e montanti
                var cs = curtainHost as CurtainSystem;
                if (cs != null && !_curtainSiblings)
                {
                    List<Room> shared;
                    if (!_curtainSystemRooms.TryGetValue(cs.Id.Value, out shared))
                    {
                        shared = new List<Room>();
                        _curtainSiblings = true;
                        try
                        {
                            foreach (CurtainGrid g in cs.CurtainGrids)
                                foreach (ElementId id in g.GetPanelIds().Concat(g.GetMullionIds()))
                                {
                                    Element sib = _doc.GetElement(id);
                                    if (sib != null && sib.Id != e.Id)
                                        foreach (Room r in RoomsOf(sib)) if (!shared.Any(x => x.Id == r.Id)) shared.Add(r);
                                }
                        }
                        catch { }
                        finally { _curtainSiblings = false; }
                        _curtainSystemRooms[cs.Id.Value] = shared;
                    }
                    foreach (Room r in shared) add(r);
                }
                var fi = e as FamilyInstance;
                if (fi != null)
                    foreach (Room r in new[] { fi.Room, fi.ToRoom, fi.FromRoom }) add(r);

                // elementi tra due ambienti (pannelli di facciata, porte, finestre, ringhiere, muri…): si cercano i
                // locali anche appena oltre i due lati, in tutte le fasi con locali
                BoundingBoxXYZ bb = e.get_BoundingBox(null);
                if (bb != null)
                {
                    XYZ c = (bb.Min + bb.Max) / 2.0;
                    // dentro l'elemento (scale, rampe, ringhiere in un vano scala): il locale in cui sta
                    if (e is Stairs || e is Railing || e.Category != null && e.Category.Id.Value == (long)BuiltInCategory.OST_Stairs)
                    {
                        List<Phase> inPh = RoomPhases();
                        double hh = bb.Max.Z - bb.Min.Z;
                        foreach (double z in new[] { bb.Min.Z + Math.Min(1.0, hh / 2.0), c.Z })
                        {
                            XYZ pt = new XYZ(c.X, c.Y, z);
                            if (inPh.Count == 0) add(_doc.GetRoomAtPoint(pt));
                            else foreach (Phase ph in inPh) add(_doc.GetRoomAtPoint(pt, ph));
                        }
                        // scale: anche 30 cm sopra gradini e pianerottoli. Il centro del riquadro può cadere fuori dal vano
                        // scala (nel pozzo tra le rampe, o di una scala a L), e allora si trovavano solo i locali attorno.
                        // Contano i locali in cui sta almeno un quinto dei punti (non un bordo che tocca il locale accanto)
                        if (e is Stairs)
                        {
                            var hits = new Dictionary<long, int>();
                            var rooms = new Dictionary<long, Room>();
                            int total = 0;
                            foreach (XYZ tp in TopPoints(e))
                            {
                                total++;
                                XYZ q = new XYZ(tp.X, tp.Y, tp.Z + 1.0);
                                Room r = null;
                                if (inPh.Count == 0) r = _doc.GetRoomAtPoint(q);
                                else foreach (Phase ph in inPh) { r = _doc.GetRoomAtPoint(q, ph); if (r != null) break; }
                                if (r == null) continue;
                                rooms[r.Id.Value] = r;
                                int n;
                                hits[r.Id.Value] = hits.TryGetValue(r.Id.Value, out n) ? n + 1 : 1;
                            }
                            foreach (var kv in hits)
                                if (kv.Value * 5 >= total) add(rooms[kv.Key]);
                        }
                    }
                    XYZ dir = SideDirection(e, bb);
                    if (dir != null)
                    {
                        // metà ingombro lungo la direzione dei lati, più 30 cm
                        // (spessore vero dell'elemento se si legge: in diagonale il riquadro allineato agli assi conta anche
                        // la larghezza e i punti finivano troppo lontano, anche fuori da un locale piccolo)
                        double depth;
                        if (TwoSided(fi))
                        {
                            // porte, finestre e pannelli: lo spessore del muro che li ospita (la geometria della famiglia
                            // non va bene: comprende l'anta aperta di una porta, o per un pannello misura metri)
                            depth = -1;
                            try { if (fi.Host is Wall) depth = ((Wall)fi.Host).Width; } catch { }
                            if (depth <= 0) depth = 0.5;
                        }
                        else
                        {
                            depth = fi != null ? LocalDepth(fi, dir) : e is Wall ? ((Wall)e).Width : -1;
                            if (fi != null && fi.Host is Wall) try { depth = Math.Max(depth, ((Wall)fi.Host).Width); } catch { }
                        }
                        double half = depth > 0 ? depth / 2.0 : (Math.Abs(dir.X) * (bb.Max.X - bb.Min.X) + Math.Abs(dir.Y) * (bb.Max.Y - bb.Min.Y)) / 2.0;
                        double off = half + 1.0;
                        double h = bb.Max.Z - bb.Min.Z;
                        double[] zs = { bb.Min.Z + Math.Min(1.0, h / 2.0), c.Z };
                        List<Phase> phases = RoomPhases();
                        var empty = new List<EmptySide>();
                        // elementi larghi (finestre a nastro, porte larghe, pannelli): anche lungo la larghezza, non solo al
                        // centro (una finestra di 6 m a cavallo di due locali, al centro non ne trovava nessuno)
                        XYZ tan = new XYZ(-dir.Y, dir.X, 0);
                        double wide = Math.Abs(tan.X) * (bb.Max.X - bb.Min.X) + Math.Abs(tan.Y) * (bb.Max.Y - bb.Min.Y);
                        double[] along = wide > 4.0 ? new[] { 0.0, -0.35, 0.35, -0.7, 0.7 } : new[] { 0.0 };
                        foreach (int sign in new[] { 1, -1 })
                        {
                            bool any = false;
                            foreach (double z in zs)
                            foreach (double u in along)
                            {
                                XYZ pt = new XYZ(c.X + sign * dir.X * off + tan.X * u * wide / 2.0, c.Y + sign * dir.Y * off + tan.Y * u * wide / 2.0, z);
                                Room r0 = null;
                                if (phases.Count == 0) { r0 = _doc.GetRoomAtPoint(pt); add(r0); any |= r0 != null; }
                                else foreach (Phase ph in phases) { r0 = _doc.GetRoomAtPoint(pt, ph); add(r0); any |= r0 != null; }
                            }
                            // nessun locale da questo lato: si ricorda, per spiegare un'eventuale differenza (vedi RoomHint)
                            if (!any) empty.Add(new EmptySide { CX = c.X, CY = c.Y, Dir = new XYZ(sign * dir.X, sign * dir.Y, 0), Half = half, Zs = zs });
                        }
                        if (empty.Count > 0) _emptySides[e.Id.Value] = empty;
                        // pezzi corti (fino a 60 cm, es. il risvolto del rivestimento di un bagno sulla spalletta della
                        // porta) con un lato senza locali: anche i locali tutt'intorno, come per gli elementi senza lati
                        double len = Math.Max(bb.Max.X - bb.Min.X, bb.Max.Y - bb.Min.Y);
                        if (empty.Count > 0 && len <= 2.0 && !(e is Floor || e is RoofBase || e is Ceiling))
                            foreach (double rr in new[] { len / 2.0 + 1.0, len / 2.0 + 3.0 })
                                foreach (double z in zs)
                                    for (int k = 0; k < 8; k++)
                                    {
                                        double ang = k * Math.PI / 4;
                                        XYZ pt = new XYZ(c.X + Math.Cos(ang) * rr, c.Y + Math.Sin(ang) * rr, z);
                                        if (phases.Count == 0) add(_doc.GetRoomAtPoint(pt));
                                        else foreach (Phase ph in phases) add(_doc.GetRoomAtPoint(pt, ph));
                                    }
                    }
                    // elementi orizzontali tra due piani (solai, tetti, controsoffitti e ciò che vi è ospitato: lucernari,
                    // botole…): stanno tra il locale sotto e quello sopra, come una porta tra due locali; vale l'uno o
                    // l'altro (prima si trovava solo quello sotto, con il numero di quello sopra segnalato come errore)
                    bool slab = e is Floor || e is RoofBase || e is Ceiling
                        || fi != null && (fi.Host is Floor || fi.Host is RoofBase || fi.Host is Ceiling);
                    // elementi senza due lati (lucernari, botole, arredi…): anche il locale in cui sta la loro parte alta
                    // (un lucernare ospitato al piano di sotto ma che sporge nel locale sopra)
                    if (slab || dir == null)
                    {
                        List<Phase> phases = RoomPhases();
                        Action<XYZ> probe = pt =>
                        {
                            if (phases.Count == 0) add(_doc.GetRoomAtPoint(pt));
                            else foreach (Phase ph in phases) add(_doc.GetRoomAtPoint(pt, ph));
                        };
                        // solai, tetti e controsoffitti veri e propri: punti sulle loro facce (sopra e sotto), non il centro
                        // del riquadro, che per una forma irregolare (es. una pavimentazione esterna intorno agli edifici)
                        // può cadere fuori dall'elemento, dentro un edificio
                        List<XYZ> top = e is Floor || e is RoofBase || e is Ceiling ? FacePoints(e, true) : new List<XYZ>();
                        List<XYZ> bottom = top.Count > 0 ? FacePoints(e, false) : new List<XYZ>();
                        if (top.Count > 0)
                        {
                            foreach (XYZ p in top) probe(new XYZ(p.X, p.Y, p.Z + 0.3));
                            foreach (XYZ p in bottom) probe(new XYZ(p.X, p.Y, p.Z - 0.3));
                        }
                        else
                            foreach (double z in slab ? new[] { bb.Max.Z + 0.3, bb.Min.Z - 0.3, bb.Max.Z - 0.1 } : new[] { bb.Max.Z - 0.1 })
                                probe(new XYZ(c.X, c.Y, z));
                    }
                    // elementi senza due lati (bordi solaio, ringhiere, piccoli pezzi di rivestimento…) o con i due lati
                    // senza locali alla loro quota: i locali tutt'intorno, appena oltre l'ingombro (8 direzioni, in basso,
                    // a metà e appena sopra). Prima si prendeva il locale al centro del riquadro (spesso quello sotto) o
                    // si scendeva in verticale, trovando locali di un altro piano
                    // (solo senza due lati: un elemento con due lati ma senza locali né da una parte né dall'altra, es. il
                    // muretto di una bocca di lupo contro terra, non si confronta: tutt'intorno si troverebbe il locale
                    // interrato oltre il muro, che non c'entra)
                    bool floorLike = e is Floor || e is RoofBase || e is Ceiling;
                    if (dir == null && !floorLike)
                    {
                        List<Phase> phases = RoomPhases();
                        double rad = Math.Max(bb.Max.X - bb.Min.X, bb.Max.Y - bb.Min.Y) / 2.0 + 1.0;
                        // secondo giro più largo (60 cm in più): un pilastro dentro un muro spesso, con il primo giro si
                        // finiva nel muro e si trovava il locale di un lato solo
                        foreach (double z in new[] { bb.Min.Z + 0.1, c.Z })
                            for (int k = 0; k < 8; k++)
                            {
                                double ang = k * Math.PI / 4;
                                XYZ pt = new XYZ(c.X + Math.Cos(ang) * (rad + 2.0), c.Y + Math.Sin(ang) * (rad + 2.0), z);
                                if (phases.Count == 0) add(_doc.GetRoomAtPoint(pt));
                                else foreach (Phase ph in phases) add(_doc.GetRoomAtPoint(pt, ph));
                            }
                        foreach (double z in new[] { bb.Min.Z + 0.1, c.Z, bb.Max.Z + 0.3 })
                        {
                            // anche il centro: un elemento dentro un locale (es. una scala) è di quel locale
                            if (phases.Count == 0) add(_doc.GetRoomAtPoint(new XYZ(c.X, c.Y, z)));
                            else foreach (Phase ph in phases) add(_doc.GetRoomAtPoint(new XYZ(c.X, c.Y, z), ph));
                            for (int k = 0; k < 8; k++)
                            {
                                double ang = k * Math.PI / 4;
                                XYZ pt = new XYZ(c.X + Math.Cos(ang) * rad, c.Y + Math.Sin(ang) * rad, z);
                                if (phases.Count == 0) add(_doc.GetRoomAtPoint(pt));
                                else foreach (Phase ph in phases) add(_doc.GetRoomAtPoint(pt, ph));
                            }
                        }
                        if (list.Count == 0)
                            foreach (double z in new[] { c.Z, bb.Max.Z + 0.3, bb.Min.Z + 0.3 })
                            {
                                Room r = _doc.GetRoomAtPoint(new XYZ(c.X, c.Y, z));
                                if (r != null) { add(r); break; }
                            }
                    }
                }
            }
            catch { }
            if (!_curtainSiblings) _roomCache[e.Id.Value] = list;
            return list;
        }

        /// <summary>
        /// Porte e finestre: il numero corrisponde a un locale trovato dal plugin, ma non a quelli che Revit associa
        /// all'elemento (From Room / To Room): il punto di calcolo di Revit non arriva al locale (porta più bassa del
        /// locale, sguincio…). Si segnala con un avviso, perché anche abachi ed export usano quei valori. Null se va bene.
        /// </summary>
        private string RevitRoomHint(Element e, Rule rule, Coherence c, string actual)
        {
            _hintRoom = null;
            var fi = e as FamilyInstance;
            if (fi == null || fi.Category == null) return null;
            long cat = fi.Category.Id.Value;
            if (cat != (long)BuiltInCategory.OST_Doors && cat != (long)BuiltInCategory.OST_Windows) return null;
            var revit = new List<Room>();
            try { foreach (Room r in new[] { fi.FromRoom, fi.ToRoom, fi.Room }) if (r != null && !revit.Any(x => x.Id == r.Id)) revit.Add(r); } catch { }
            var codes = new List<string>();
            foreach (Room r in revit)
                foreach (Rule parser in _cfg.ParsersFor("locale", rule.Object))
                    AddGroup(codes, parser, RevitUtil.ValueOf(RevitUtil.FindParameter(r, parser.Fields[0]), _doc), c.SourceGroup);
            if (codes.Contains(actual)) return null;
            return L.F("{0} è «{1}» e il locale «{1}» c'è, ma Revit non lo associa all'elemento (From Room / To Room: {2}): il punto di calcolo non arriva al locale (quota diversa o sguincio)",
                c.Group, actual, codes.Count > 0 ? "«" + string.Join("», «", codes.Distinct()) + "»" : L.T("vuoti"));
        }

        private List<Tuple<Room, BoundingBoxXYZ>> _allRooms;
        private Room _hintRoom;   // locale con il numero cercato trovato da RoomHint

        /// <summary>Locali da citare in un avviso sul locale: quelli trovati per l'elemento più quello con il numero cercato.</summary>
        private List<long> HintRoomIds(Element e)
        {
            var ids = RoomsOf(e).Select(r => r.Id.Value).ToList();
            if (_hintRoom != null && !ids.Contains(_hintRoom.Id.Value)) ids.Insert(0, _hintRoom.Id.Value);
            return ids;
        }

        /// <summary>
        /// Quando il numero della ZBS (o simile) non è tra i locali trovati e da un lato dell'elemento non c'era nessun
        /// locale: si cerca da quel lato un locale con quel numero, a un'altra quota (stessa posizione in pianta, il suo
        /// volume non arriva all'elemento) o poco più lontano (fino a 1,5 m, es. sguincio profondo). Si restituisce la
        /// spiegazione per un AVVISO; null se da entrambi i lati c'era un locale o se il locale con quel numero non c'è
        /// (allora resta l'errore).
        /// </summary>
        private string RoomHint(Element e, Rule rule, Coherence c, string actual, List<string> found)
        {
            _hintRoom = null;
            List<EmptySide> sides;
            if (!_emptySides.TryGetValue(e.Id.Value, out sides) || sides.Count == 0) return null;
            if (_allRooms == null)
            {
                _allRooms = new List<Tuple<Room, BoundingBoxXYZ>>();
                foreach (Room r in new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
                    try { if (r.Area > 0) { BoundingBoxXYZ bb = r.get_BoundingBox(null); if (bb != null) _allRooms.Add(Tuple.Create(r, bb)); } } catch { }
            }
            Func<Room, bool> matches = r =>
            {
                var vals = new List<string>();
                foreach (Rule parser in _cfg.ParsersFor("locale", rule.Object))
                    AddGroup(vals, parser, RevitUtil.ValueOf(RevitUtil.FindParameter(r, parser.Fields[0]), _doc), c.SourceGroup);
                return vals.Contains(actual);
            };
            List<Phase> phases = RoomPhases();
            foreach (EmptySide sd in sides)
            {
                // 1) stessa posizione (30 cm oltre la faccia), altra quota
                double off = sd.Half + 1.0;
                double x = sd.CX + sd.Dir.X * off, y = sd.CY + sd.Dir.Y * off;
                foreach (var rb in _allRooms)
                {
                    BoundingBoxXYZ bb = rb.Item2;
                    if (x < bb.Min.X || x > bb.Max.X || y < bb.Min.Y || y > bb.Max.Y) continue;
                    if (!matches(rb.Item1)) continue;
                    bool inside = false;
                    foreach (double z in new[] { bb.Min.Z + 0.3, (bb.Min.Z + bb.Max.Z) / 2.0 })
                        try { if (rb.Item1.IsPointInRoom(new XYZ(x, y, z))) { inside = true; break; } } catch { }
                    if (inside) _hintRoom = rb.Item1;
                    if (inside)
                        return L.F("{0} è «{1}»: il locale «{1}» è dall'altro lato ma a una quota diversa (il suo volume non arriva all'elemento); da questo lato «{2}»",
                            c.Group, actual, found.Count > 0 ? string.Join(", ", found) : "-");
                }
                // 2) stessa quota, più lontano (sguinci, intercapedini)
                foreach (double step in new[] { 2.0, 3.3, 4.9 })
                    foreach (double z in sd.Zs)
                    {
                        XYZ pt = new XYZ(sd.CX + sd.Dir.X * (sd.Half + step), sd.CY + sd.Dir.Y * (sd.Half + step), z);
                        var rooms = new List<Room>();
                        if (phases.Count == 0) rooms.Add(_doc.GetRoomAtPoint(pt));
                        else foreach (Phase ph in phases) rooms.Add(_doc.GetRoomAtPoint(pt, ph));
                        foreach (Room r in rooms)
                            if (r != null && matches(r) && (_hintRoom = r) != null)
                                return L.F("{0} è «{1}»: il locale «{1}» è dall'altro lato ma a circa {2} cm dalla faccia (oltre i 30 cm controllati, es. sguincio); da questo lato «{3}»",
                                    c.Group, actual, Math.Round(step * 30.48), found.Count > 0 ? string.Join(", ", found) : "-");
                    }
            }
            // nessun locale con quel numero nemmeno così: resta l'errore (es. muro esterno con la ZBS sbagliata)
            return null;
        }

        /// <summary>
        /// Direzione orizzontale verso i due lati di un elemento: orientamento della faccia (istanze), del muro che lo
        /// ospita o del muro stesso; se no il lato corto dell'ingombro, se l'elemento è sottile (sotto 60 cm). Null se
        /// l'elemento non ha due lati riconoscibili (es. arredi).
        /// </summary>
        /// <summary>
        /// Spessore di un'istanza lungo una direzione, misurato sulla sua geometria nel suo sistema di riferimento (non sul
        /// riquadro allineato agli assi, che per un elemento in diagonale conta anche la larghezza). -1 se non si legge.
        /// </summary>
        /// <summary>
        /// Punti sulle facce in alto (o in basso) di un elemento: i baricentri dei triangoli più grandi delle facce piane
        /// orizzontali (al più 8). Vuoto se la geometria non si legge.
        /// </summary>
        /// <summary>Normale (in pianta) della faccia verticale più grande di un pannello; null se non si legge.</summary>
        private static XYZ PanelNormal(FamilyInstance fi)
        {
            try
            {
                GeometryElement ge = fi.get_Geometry(new Options { ComputeReferences = false });
                if (ge == null) return null;
                PlanarFace best = null;
                Action<GeometryElement, Transform> scan = null;
                Transform bestT = Transform.Identity;
                scan = (g, t) =>
                {
                    foreach (GeometryObject o in g)
                    {
                        var gi = o as GeometryInstance;
                        if (gi != null) { scan(gi.GetSymbolGeometry(), t.Multiply(gi.Transform)); continue; }
                        var solid = o as Solid;
                        if (solid == null) continue;
                        foreach (Face f in solid.Faces)
                        {
                            var pf = f as PlanarFace;
                            if (pf == null) continue;
                            XYZ nn = t.OfVector(pf.FaceNormal);
                            if (Math.Abs(nn.Z) > 0.3) continue;
                            if (best == null || pf.Area > best.Area) { best = pf; bestT = t; }
                        }
                    }
                };
                scan(ge, Transform.Identity);
                return best != null ? Flat(bestT.OfVector(best.FaceNormal)) : null;
            }
            catch { return null; }
        }

        private static List<XYZ> FacePoints(Element e, bool up)
        {
            var tris = new List<Tuple<double, XYZ>>();
            try
            {
                GeometryElement ge = e.get_Geometry(new Options { ComputeReferences = false });
                if (ge == null) return new List<XYZ>();
                foreach (GeometryObject o in ge)
                {
                    var solid = o as Solid;
                    if (solid == null || solid.Faces.Size == 0) continue;
                    foreach (Face f in solid.Faces)
                    {
                        var pf = f as PlanarFace;
                        if (pf == null || (up ? pf.FaceNormal.Z < 0.7 : pf.FaceNormal.Z > -0.7)) continue;
                        Mesh m = pf.Triangulate();
                        if (m == null) continue;
                        for (int i = 0; i < m.NumTriangles; i++)
                        {
                            MeshTriangle t = m.get_Triangle(i);
                            XYZ a = t.get_Vertex(0), b = t.get_Vertex(1), cc = t.get_Vertex(2);
                            double area = (b - a).CrossProduct(cc - a).GetLength() / 2.0;
                            tris.Add(Tuple.Create(area, (a + b + cc) / 3.0));
                        }
                    }
                }
            }
            catch { }
            return tris.OrderByDescending(t => t.Item1).Take(8).Select(t => t.Item2).ToList();
        }

        /// <summary>Porte, finestre e pannelli di facciata continua: sempre tra due lati (anche in diagonale o con telai profondi).</summary>
        private static bool TwoSided(FamilyInstance fi)
        {
            if (fi == null || fi.Category == null) return false;
            long c = fi.Category.Id.Value;
            return c == (long)BuiltInCategory.OST_Doors || c == (long)BuiltInCategory.OST_Windows || c == (long)BuiltInCategory.OST_CurtainWallPanels;
        }

        private static double LocalDepth(FamilyInstance fi, XYZ dir)
        {
            try
            {
                GeometryElement ge = fi.get_Geometry(new Options { ComputeReferences = false });
                if (ge == null) return -1;
                foreach (GeometryObject o in ge)
                {
                    var gi = o as GeometryInstance;
                    if (gi == null) continue;
                    GeometryElement sg = gi.GetSymbolGeometry();
                    BoundingBoxXYZ sb = sg != null ? sg.GetBoundingBox() : null;
                    if (sb == null) continue;
                    XYZ l = gi.Transform.Inverse.OfVector(dir);
                    return Math.Abs(l.X) * (sb.Max.X - sb.Min.X) + Math.Abs(l.Y) * (sb.Max.Y - sb.Min.Y) + Math.Abs(l.Z) * (sb.Max.Z - sb.Min.Z);
                }
            }
            catch { }
            return -1;
        }

        private static XYZ SideDirection(Element e, BoundingBoxXYZ bb)
        {
            try
            {
                XYZ d = null;
                var fi = e as FamilyInstance;
                if (fi != null)
                {
                    try { d = fi.FacingOrientation; } catch { }
                    // pannelli di facciata continua: l'orientamento dell'istanza non è affidabile (può essere lungo la
                    // facciata) e quello del muro non vale per una facciata curva: la normale della faccia più grande
                    if (fi.Category != null && fi.Category.Id.Value == (long)BuiltInCategory.OST_CurtainWallPanels)
                    {
                        XYZ n = PanelNormal(fi);
                        if (n != null) d = n;
                        else if (fi.Host is Wall) d = ((Wall)fi.Host).Orientation;
                    }
                    if ((d == null || Flat(d) == null) && fi.Host is Wall) d = ((Wall)fi.Host).Orientation;
                }
                var w = e as Wall;
                if (w != null) d = w.Orientation;
                if (d != null && Flat(d) != null)
                {
                    // solo elementi sottili lungo quella direzione (una porta sì, un armadio largo no)
                    XYZ f = Flat(d);
                    // porte e finestre: hanno sempre due lati, anche con telai profondi, in un muro in diagonale (dove il
                    // riquadro allineato agli assi le fa sembrare spesse) o non ospitate in un muro
                    if (TwoSided(fi)) return f;
                    double depth = fi != null ? LocalDepth(fi, f) : -1;
                    if (fi != null && depth >= 2.0)
                    {
                        // l'orientamento della famiglia non è per forza il lato sottile (es. un rivestimento o un elemento
                        // lineare modellato «di lungo»): si prende la direzione in pianta in cui l'elemento è più sottile.
                        // Prima i punti finivano oltre le sue estremità, anche fuori dal muro, in altri locali
                        XYZ perp = new XYZ(-f.Y, f.X, 0);
                        double across = LocalDepth(fi, perp);
                        if (across > 0 && across < depth) { f = perp; depth = across; }
                    }
                    if (depth < 0) depth = Math.Abs(f.X) * (bb.Max.X - bb.Min.X) + Math.Abs(f.Y) * (bb.Max.Y - bb.Min.Y);
                    if (w != null || depth < 2.0) return f;
                }
                double dx = bb.Max.X - bb.Min.X, dy = bb.Max.Y - bb.Min.Y;
                if (Math.Min(dx, dy) < 2.0 && Math.Max(dx, dy) > 2.0 * Math.Min(dx, dy))
                    return dx < dy ? XYZ.BasisX : XYZ.BasisY;
            }
            catch { }
            return null;
        }

        private static XYZ Flat(XYZ v)
        {
            if (v == null) return null;
            var f = new XYZ(v.X, v.Y, 0);
            return f.GetLength() < 1e-6 ? null : f.Normalize();
        }

        private Phase LastPhase()
        {
            try
            {
                PhaseArray phases = _doc.Phases;
                return phases.Size > 0 ? phases.get_Item(phases.Size - 1) : null;
            }
            catch { return null; }
        }

        private List<Phase> _roomPhases;

        /// <summary>Fasi in cui esistono locali (i locali si cercano in tutte, non solo nell'ultima).</summary>
        private List<Phase> RoomPhases()
        {
            if (_roomPhases != null) return _roomPhases;
            var ids = new HashSet<long>();
            foreach (Room r in new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
                try { Parameter p = r.get_Parameter(BuiltInParameter.ROOM_PHASE); if (p != null) ids.Add(p.AsElementId().Value); } catch { }
            _roomPhases = new List<Phase>();
            foreach (long id in ids) { var ph = _doc.GetElement(new ElementId(id)) as Phase; if (ph != null) _roomPhases.Add(ph); }
            return _roomPhases;
        }

        /// <summary>
        /// Lati del muro (0, 1 o 2) che hanno almeno un locale: si guardano 5 punti lungo il muro (15-85% della
        /// lunghezza) a 1 m dalla base e a metà altezza, appena oltre lo spessore, in tutte le fasi con locali.
        /// Basta un punto con un locale perché il lato conti (muri con più locali per lato). -1 se non leggibile.
        /// </summary>
        private List<Regex> _outdoorRooms = new List<Regex>();

        /// <summary>Locale che rappresenta l'esterno (nome in «locali_esterni»): ai lati di un muro non conta.</summary>
        private bool IsOutdoor(Room r)
        {
            if (r == null || _outdoorRooms.Count == 0) return false;
            string name = "";
            try { Parameter p = r.get_Parameter(BuiltInParameter.ROOM_NAME); name = p != null ? p.AsString() ?? "" : ""; } catch { }
            string number = "";
            try { number = r.Number ?? ""; } catch { }
            // per nome o per numero (es. un vano scala esterno, che per nome non si distingue da quelli interni)
            return _outdoorRooms.Any(x => x.IsMatch(name.Trim()) || x.IsMatch(number.Trim()));
        }

        /// <summary>Un altro muro a non più di 30 cm dal punto (in pianta, dalla sua faccia; alla sua quota).</summary>
        private bool WallAt(Wall self, XYZ q)
        {
            try
            {
                double t = 1.2;
                var box = new Outline(new XYZ(q.X - t, q.Y - t, q.Z - t), new XYZ(q.X + t, q.Y + t, q.Z + t));
                foreach (Wall o in new FilteredElementCollector(_doc).OfClass(typeof(Wall)).WherePasses(new BoundingBoxIntersectsFilter(box)).Cast<Wall>())
                {
                    if (o.Id == self.Id) continue;
                    var lc = o.Location as LocationCurve;
                    if (lc == null || lc.Curve == null) continue;
                    IntersectionResult r = lc.Curve.Project(new XYZ(q.X, q.Y, lc.Curve.GetEndPoint(0).Z));
                    if (r == null) continue;
                    double dd = new XYZ(q.X - r.XYZPoint.X, q.Y - r.XYZPoint.Y, 0).GetLength() - o.Width / 2.0;
                    if (dd <= 0.30 / 0.3048) return true;
                }
            }
            catch { }
            return false;
        }

        private Room RoomAtAny(XYZ q, Phase phase)
        {
            List<Phase> phases = RoomPhases();
            if (phases.Count == 0 && phase != null) phases = new List<Phase> { phase };
            if (phases.Count == 0) { Room r = _doc.GetRoomAtPoint(q); return r != null && !IsOutdoor(r) ? r : null; }
            foreach (Phase ph in phases) { Room r = _doc.GetRoomAtPoint(q, ph); if (r != null && !IsOutdoor(r)) return r; }
            return null;
        }

        /// <summary>Punti di prova a metà muro: origine e normale (orizzontale).</summary>
        private static bool MidFrame(Wall w, out XYZ o, out XYZ n)
        {
            o = n = null;
            var lc = w.Location as LocationCurve;
            if (lc == null || lc.Curve == null) return false;
            Transform d = lc.Curve.ComputeDerivatives(0.5, true);
            XYZ tan = d.BasisX.Normalize();
            n = new XYZ(-tan.Y, tan.X, 0);
            if (n.IsZeroLength()) return false;
            n = n.Normalize();
            o = d.Origin;
            return true;
        }

        /// <summary>Dal lato senza locali, entro 3 m c'è un altro locale (dietro un cavedio o una nicchia).</summary>
        private bool RoomBeyondGap(Wall w, Phase phase)
        {
            try
            {
                XYZ o, n;
                BoundingBoxXYZ bb = w.get_BoundingBox(null);
                if (bb == null || !MidFrame(w, out o, out n)) return false;
                double h = bb.Max.Z - bb.Min.Z, z = bb.Min.Z + Math.Min(1.0 / 0.3048, h / 2.0), off = w.Width / 2.0 + 1.0;
                XYZ m = new XYZ(o.X, o.Y, z);
                bool plus = RoomAtAny(m + n * off, phase) != null, minus = RoomAtAny(m - n * off, phase) != null;
                if (plus == minus) return false;
                XYZ dir = plus ? -n : n;
                for (double dist = 1.5; dist <= 3.0; dist += 0.5)
                    if (RoomAtAny(m + dir * (w.Width / 2.0 + dist / 0.3048), phase) != null) return true;
            }
            catch { }
            return false;
        }

        private int RoomSides(Wall w, Phase phase)
        {
            try
            {
                var lc = w.Location as LocationCurve;
                BoundingBoxXYZ bb = w.get_BoundingBox(null);
                if (lc == null || lc.Curve == null || bb == null) return -1;
                Curve c = lc.Curve;
                double off = w.Width / 2.0 + 1.0;                                 // oltre lo spessore, 1 piede
                double h = bb.Max.Z - bb.Min.Z;
                double[] zs = { bb.Min.Z + Math.Min(1.0 / 0.3048, h / 2.0), bb.Min.Z + h / 2.0 };
                List<Phase> phases = RoomPhases();
                if (phases.Count == 0 && phase != null) phases = new List<Phase> { phase };
                var found = new bool[2];
                var ids = new long[2];
                foreach (double u in new[] { 0.15, 0.35, 0.5, 0.65, 0.85 })
                {
                    Transform d = c.ComputeDerivatives(u, true);
                    XYZ tan = d.BasisX.Normalize();
                    XYZ n = new XYZ(-tan.Y, tan.X, 0);
                    if (n.IsZeroLength()) continue;
                    n = n.Normalize();
                    XYZ m = d.Origin;
                    for (int side = 0; side < 2; side++)
                    {
                        if (found[side]) continue;
                        double s = side == 0 ? 1 : -1;
                        foreach (double z in zs)
                        {
                            XYZ q = new XYZ(m.X, m.Y, z) + n * (off * s);
                            bool hit = false;
                            long rid = -1;
                            if (phases.Count == 0) { Room r = _doc.GetRoomAtPoint(q); hit = r != null && !IsOutdoor(r); if (hit) rid = r.Id.Value; }
                            else foreach (Phase ph in phases) { Room r = _doc.GetRoomAtPoint(q, ph); if (r != null && !IsOutdoor(r)) { hit = true; rid = r.Id.Value; break; } }
                            if (hit) { found[side] = true; ids[side] = rid; break; }
                        }
                    }
                    if (found[0] && found[1]) break;
                }
                // lato senza locali alla quota del muro: appena sotto la sua base (es. un muro tipo architrave sopra
                // un'apertura). Vale solo se è lo stesso locale dell'altro lato (allora il muro non separa niente): sotto un
                // muro appoggiato al solaio si troverebbe il locale del piano sotto, che non c'entra
                for (int side = 0; side < 2; side++)
                {
                    if (found[side] || !found[1 - side]) continue;
                    Transform d = c.ComputeDerivatives(0.5, true);
                    XYZ tan = d.BasisX.Normalize();
                    XYZ n = new XYZ(-tan.Y, tan.X, 0);
                    if (n.IsZeroLength()) continue;
                    double s = side == 0 ? 1 : -1;
                    XYZ q = new XYZ(d.Origin.X, d.Origin.Y, bb.Min.Z - 0.3) + n.Normalize() * (off * s);
                    if (phases.Count == 0) { Room r = _doc.GetRoomAtPoint(q); if (r != null && r.Id.Value == ids[1 - side]) { found[side] = true; ids[side] = r.Id.Value; } }
                    else foreach (Phase ph in phases) { Room r = _doc.GetRoomAtPoint(q, ph); if (r != null && r.Id.Value == ids[1 - side]) { found[side] = true; ids[side] = r.Id.Value; break; } }
                }
                // lo stesso locale da tutti e due i lati: il muro non separa due ambienti (es. una veletta sopra un tetto,
                // dentro il volume del locale sotto): non si può dire se è esterno o interno
                if (found[0] && found[1] && ids[0] == ids[1]) return -2;
                // un lato senza locali perché contro un altro muro, a contatto o a meno di 30 cm (muro doppio, controparete):
                // dal lato vuoto non si sa cosa ci sia dietro, non si valuta
                if (found[0] != found[1])
                {
                    Transform d = c.ComputeDerivatives(0.5, true);
                    XYZ tan = d.BasisX.Normalize();
                    XYZ n = new XYZ(-tan.Y, tan.X, 0);
                    if (!n.IsZeroLength())
                    {
                        double s = found[0] ? -1 : 1;
                        XYZ q = new XYZ(d.Origin.X, d.Origin.Y, zs[0]) + n.Normalize() * ((w.Width / 2.0 + 0.05 / 0.3048) * s);
                        if (WallAt(w, q)) return -3;
                    }
                }
                return (found[0] ? 1 : 0) + (found[1] ? 1 : 0);
            }
            catch { return -1; }
        }
    }
}

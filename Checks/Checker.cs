using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using RxGroup = System.Text.RegularExpressions.Group;

namespace ModelProof
{
    /// <summary>Oggetto controllato da una regola di campi (livello, tipo, famiglia, istanza, locale, materiale…).</summary>
    internal sealed class Target
    {
        public Element El;             // elemento da cui si leggono i parametri
        public ElementType Type;       // tipo collegato (per le istanze il loro tipo, per i tipi se stessi)
        public bool Excluded;          // tipo di una categoria esclusa (conta solo nella numerazione)
        public string ExcludedValue;   // il suo valore (es. il type mark)
        public Level Level;            // livello di appartenenza
        public List<Level> Levels;     // più livelli (tipi di sistema impiantistico: livelli degli elementi che li usano)
        public long Id;
        public long ShowId;
        public string Category = "";
        public string FamilyType = "";
    }

    /// <summary>Modello collegato riconosciuto dal nome del file.</summary>
    internal sealed class LinkedModel
    {
        public RevitLinkInstance Instance;
        public Document Doc;
        public ModelInfo Info;
    }

    /// <summary>
    /// Verifica del modello aperto con le regole del file di configurazione. Solo lettura: non modifica il modello.
    /// Le regole di campi sono generiche (oggetto + campo + formato + coerenza + numerazione); i «controlli» sono
    /// scritti qui (coordinate, livelli, …).
    /// </summary>
    internal sealed partial class Checker
    {
        private readonly Document _doc;
        private readonly ProjectConfig _cfg;
        private ModelInfo _info;
        private Exclusions _excl;

        private List<Element> _instances;
        private readonly Dictionary<long, ElementType> _types = new Dictionary<long, ElementType>();
        // tipi degli elementi delle categorie escluse (es. rampe e pianerottoli delle scale): non si controllano, ma i
        // loro numeri contano nella numerazione dei gruppi (altrimenti risultano «mancanti» numeri che esistono)
        private readonly Dictionary<long, ElementType> _excludedTypes = new Dictionary<long, ElementType>();
        private readonly Dictionary<long, long> _excludedFirst = new Dictionary<long, long>();
        private readonly Dictionary<long, long> _typeFirstInstance = new Dictionary<long, long>();
        private List<Level> _levels;
        private List<LinkedModel> _links;
        private List<CoordinateRow> _coords;
        private readonly List<string> _linkNotes = new List<string>();
        private readonly Dictionary<string, Match> _parseCache = new Dictionary<string, Match>(StringComparer.Ordinal);

        public Checker(Document doc, ProjectConfig cfg)
        {
            _doc = doc;
            _cfg = cfg;
        }

        /// <summary>
        /// Ruoli scelti a mano per i file il cui nome non è coerente (nome del file → URS, ARC o IMP): valgono al posto del
        /// codice nel nome per tutte le regole; la regola sul nome del file segnala comunque l'incoerenza.
        /// </summary>
        public Dictionary<string, string> RoleChoices;

        private ModelInfo Chosen(ModelInfo info)
        {
            string r;
            if (RoleChoices != null && RoleChoices.TryGetValue(info.FileName, out r) && !string.IsNullOrEmpty(r))
            {
                info.Role = r;
                info.Chosen = true;
                if (r != info.CodeRole)
                {
                    string expected = _cfg.File.Find("MODELLI") != null ? _cfg.File.Find("MODELLI").Get(r + ".descrizione") : "";
                    info.DescriptionOk = expected.Length == 0 || string.Equals(expected, info.Description, StringComparison.OrdinalIgnoreCase);
                }
            }
            return info;
        }

        /// <summary>
        /// File (il modello aperto e i collegamenti caricati) il cui nome non dice con certezza che modello è: codice e
        /// descrizione indicano ruoli diversi, oppure il codice non è riconosciuto ma la descrizione sì.
        /// </summary>
        public static List<ModelInfo> Ambiguous(Document doc, ProjectConfig cfg)
        {
            var list = new List<ModelInfo>();
            var names = new List<string> { RevitUtil.FileName(doc) };
            foreach (RevitLinkInstance li in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                try { Document ld = li.GetLinkDocument(); if (ld != null) names.Add(RevitUtil.FileName(ld)); } catch { }
            foreach (string n in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ModelInfo i = Identify(n, cfg);
                if (i.DescriptionRole != null && i.DescriptionRole != i.CodeRole) list.Add(i);
            }
            return list;
        }

        // ================================================================== riconoscimento del modello

        /// <summary>Ruolo (URS, ARC, IMP), codice edificio e descrizione letti dai campi del nome del file.</summary>
        public static ModelInfo Identify(string fileName, ProjectConfig cfg)
        {
            var info = new ModelInfo { FileName = fileName };
            ConfigSection s = cfg.File.Find("MODELLI");
            if (s == null) return info;
            string[] fields = fileName.Split('_');
            int fEdif, fRole;
            int.TryParse(s.Get("campo_edificio", "1"), out fEdif);
            int.TryParse(s.Get("campo_ruolo", "4"), out fRole);
            if (fEdif >= 1 && fEdif <= fields.Length) info.Building = fields[fEdif - 1].Trim();
            info.Description = fields.Length > 0 ? fields[fields.Length - 1].Trim() : "";
            if (fRole >= 1 && fRole <= fields.Length)
            {
                string code = fields[fRole - 1].Trim();
                info.RoleCode = code;
                foreach (string role in ProjectConfig.Roles)
                    if (string.Equals(s.Get(role + ".codice"), code, StringComparison.OrdinalIgnoreCase)) { info.Role = role; break; }
            }
            if (info.Role != null)
            {
                string expected = s.Get(info.Role + ".descrizione");
                info.DescriptionOk = expected.Length == 0 || string.Equals(expected, info.Description, StringComparison.OrdinalIgnoreCase);
            }
            info.CodeRole = info.Role;
            // ruolo secondo la descrizione: il nome (con «_» letti come spazi) finisce con la descrizione di un ruolo
            string spaced = " " + string.Join(" ", fileName.Replace('_', ' ').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            foreach (string role in ProjectConfig.Roles)
            {
                string d = string.Join(" ", s.Get(role + ".descrizione").Split(new[] { ' ', '_' }, StringSplitOptions.RemoveEmptyEntries));
                if (d.Length > 0 && spaced.EndsWith(" " + d, StringComparison.OrdinalIgnoreCase)) { info.DescriptionRole = role; break; }
            }
            return info;
        }

        // ================================================================== verifica

        /// <summary>
        /// Righe che riguardano un tipo o una famiglia del file verificato: si aggiungono gli ID delle loro istanze (per
        /// copiarli o selezionarli tutti, o uno per tipo, dalla finestra dei risultati).
        /// </summary>
        private void AddInstanceIds(CheckRun run)
        {
            try
            {
                var byType = new Dictionary<long, List<long>>();
                foreach (Element e in new FilteredElementCollector(_doc).WhereElementIsNotElementType())
                {
                    ElementId t;
                    try { t = e.GetTypeId(); } catch { continue; }
                    if (t == null || t == ElementId.InvalidElementId) continue;
                    List<long> l;
                    if (!byType.TryGetValue(t.Value, out l)) byType[t.Value] = l = new List<long>();
                    l.Add(e.Id.Value);
                }
                var cache = new Dictionary<long, List<long>>();
                foreach (RuleResult rr in run.Results)
                    foreach (Issue i in rr.Issues)
                    {
                        if (i.ElementId < 0 || i.File != _info.FileName) continue;
                        List<long> ids;
                        if (!cache.TryGetValue(i.ElementId, out ids))
                        {
                            ids = null;
                            Element el = _doc.GetElement(new ElementId(i.ElementId));
                            if (el is ElementType)
                                ids = byType.TryGetValue(i.ElementId, out ids) ? ids : new List<long>();
                            else if (el is Family)
                            {
                                ids = new List<long>();
                                foreach (ElementId sid in ((Family)el).GetFamilySymbolIds())
                                {
                                    List<long> l;
                                    if (byType.TryGetValue(sid.Value, out l)) ids.AddRange(l);
                                }
                            }
                            cache[i.ElementId] = ids;
                        }
                        i.InstanceIds = ids;
                    }
            }
            catch (Exception ex) { Log.Error("ID delle istanze", ex); }
        }

        /// <summary>Avanzamento (cosa si sta facendo, passo, passi): per tenere vive le finestre del plugin.</summary>
        public Action<string, int, int> Progress;
        private string _pWhat = ""; private int _pStep, _pSteps, _pCount;

        /// <summary>Avanzamento anche dentro i passi lunghi (ogni 200 elementi): le finestre restano vive.</summary>
        private void Tick()
        {
            if (Progress != null && ++_pCount % 200 == 0) Progress(_pWhat, _pStep, _pSteps);
        }

        public CheckRun Run()
        {
            var total = Stopwatch.StartNew();
            var run = new CheckRun { ConfigPath = _cfg.File.Path, DocumentKey = DocumentKey(_doc), PartialThreshold = _cfg.PartialThreshold };
            _info = Chosen(Identify(RevitUtil.FileName(_doc), _cfg));
            run.Model = _info;
            if (_info.Role == null)
                run.Notes.Add(L.F("Ruolo del modello non riconosciuto dal nome del file «{0}»: le regole per URS, ARC e IMP non si applicano.", _info.FileName));
            else if (_info.Chosen && _info.Role != _info.CodeRole)
                run.Notes.Add(L.F("Verificato come {0} per tua scelta: il codice nel nome indica {1}.", _info.Role, _info.CodeRole ?? "?"));
            else if (!_info.DescriptionOk)
                run.Notes.Add(L.F("Il nome del file indica il modello {0} ma la descrizione finale è «{1}».", _info.Role, _info.Description));

            var sw = Stopwatch.StartNew();
            int step = 0, steps = _cfg.Rules.Count;
            _pWhat = L.T("raccolta degli elementi"); _pStep = 0; _pSteps = steps;
            if (Progress != null) Progress(_pWhat, 0, steps);
            Collect();
            run.Notes.AddRange(_linkNotes);
            BuildCoordinates(run);
            Log.Write("Verifica", string.Format("{0} ({1}, edificio {2}): {3} istanze, {4} tipi usati, {5} livelli, {6} collegamenti riconosciuti, raccolta {7} ms",
                _info.FileName, _info.RoleText, _info.Building ?? "?", _instances.Count, _types.Count, _levels.Count, _links.Count, sw.ElapsedMilliseconds));

            foreach (Rule rule in _cfg.Rules)
            {
                step++;
                _pWhat = rule.Name; _pStep = step;
                if (Progress != null) Progress(rule.Name, step, steps);
                var rr = new RuleResult { Rule = rule };
                run.Results.Add(rr);
                if (!rule.AppliesTo(_info.Role))
                {
                    rr.Skipped = true;
                    rr.Note = L.F("non si applica al modello {0}", _info.RoleText);
                    continue;
                }
                sw.Restart();
                try
                {
                    if (rule.IsControl) RunControl(rule, rr);
                    else RunFieldRule(rule, rr);
                }
                catch (Exception ex)
                {
                    Log.Error("Verifica " + rule.Name, ex);
                    rr.Note = L.F("interrotta da un errore: {0}", ex.Message);
                }
                foreach (Issue i in rr.Issues)
                    if (i.File.Length == 0) { i.File = _info.FileName; i.Role = _info.RoleText; }
                DropFailedOk(rr);
                Log.Write("Verifica", string.Format("{0}: {1} controllati, {2} errori, {3} avvisi, {4} ms{5}",
                    rule.Name, rr.Checked, rr.Errors, rr.Warnings, sw.ElapsedMilliseconds, rr.Note != null ? " (" + rr.Note + ")" : ""));
            }
            AddInstanceIds(run);
            run.Seconds = total.Elapsed.TotalSeconds;
            Log.Write("Verifica", string.Format("{0}: {1} errori, {2} avvisi in {3:F1} s", _info.FileName, run.Errors, run.Warnings, run.Seconds));
            return run;
        }

        public static string DocumentKey(Document doc)
        {
            try { return string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName; }
            catch { return doc.Title; }
        }

        // ================================================================== raccolta

        private void Collect()
        {
            _excl = RevitUtil.BuildExclusions(_cfg.Exclusions);
            _instances = new List<Element>();
            foreach (Element e in new FilteredElementCollector(_doc).WhereElementIsNotElementType().WhereElementIsViewIndependent())
            {
                Tick();
                try
                {
                    Category c = e.Category;
                    if (c == null || c.CategoryType != CategoryType.Model) continue;
                    if (_excl.Contains(c))
                    {
                        ElementId xt = e.GetTypeId();
                        if (xt != null && xt != ElementId.InvalidElementId && !_excludedTypes.ContainsKey(xt.Value))
                        {
                            var et = _doc.GetElement(xt) as ElementType;
                            if (et != null) { _excludedTypes[xt.Value] = et; _excludedFirst[xt.Value] = e.Id.Value; }
                        }
                        continue;
                    }
                    ElementId tid = e.GetTypeId();
                    if (tid == null || tid == ElementId.InvalidElementId) continue;
                    if (e is ImportInstance) continue;                             // DWG/DXF importati o collegati: non sono elementi del modello
                    var fi = e as FamilyInstance;
                    if (e.DesignOption != null && !e.DesignOption.IsPrimary) continue; // opzioni di progetto secondarie
                    var type = _doc.GetElement(tid) as ElementType;
                    if (type == null) continue;
                    // famiglie annidate condivise (es. un maniglione dentro un sanitario): non sono istanze da controllare
                    // (PBS, ZBS… stanno sulla famiglia che le contiene), ma i loro tipi e famiglie sono nel progetto e
                    // si controllano come gli altri
                    bool nested = fi != null && fi.SuperComponent != null;
                    if (!nested)
                    {
                        if (e.get_BoundingBox(null) == null) continue;             // senza geometria
                        _instances.Add(e);
                    }
                    long t = tid.Value;
                    if (!_types.ContainsKey(t))
                    {
                        _types[t] = type;
                        _typeFirstInstance[t] = e.Id.Value;
                    }
                }
                catch { }
            }

            _levels = new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.ProjectElevation).ToList();

            _links = new List<LinkedModel>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var described = new List<string>();
            foreach (RevitLinkInstance li in new FilteredElementCollector(_doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                try
                {
                    Document ld = li.GetLinkDocument();
                    if (ld == null)
                    {
                        // collegamento non caricato: lo si dice, perché i controlli che ne hanno bisogno non partono
                        var lt = _doc.GetElement(li.GetTypeId()) as RevitLinkType;
                        string ln = lt != null ? lt.Name : li.Name;
                        if (seen.Add(ln)) described.Add(L.F("{0} (non caricato)", ln));
                        continue;
                    }
                    string name = RevitUtil.FileName(ld);
                    if (!seen.Add(name)) continue;
                    var lm = new LinkedModel { Instance = li, Doc = ld, Info = Chosen(Identify(name, _cfg)) };
                    _links.Add(lm);
                    string roles = lm.Info.Role ?? L.T("ruolo non riconosciuto");
                    if (lm.Info.Chosen && lm.Info.Role != lm.Info.CodeRole)
                        roles += L.F(", scelto da te; dal codice: {0}", lm.Info.CodeRole ?? "?");
                    else if (lm.Info.DescriptionRole != null && lm.Info.DescriptionRole != lm.Info.Role)
                        roles += L.F("; dalla descrizione: {0}", lm.Info.DescriptionRole);
                    described.Add(name + " (" + roles + ")");
                }
                catch { }
            }
            _linkNotes.Add(described.Count > 0 ? L.F("Collegamenti: {0}.", string.Join("; ", described)) : L.T("Nessun modello Revit collegato."));
        }

        private LinkedModel Reference(Rule rule)
        {
            string role = rule.Reference.Length > 0 ? rule.Reference : "URS";
            // prima dal codice nel nome; se nessun collegamento ha quel codice, dalla descrizione (il nome sbagliato lo
            // segnala il controllo «nome file», ma intanto i confronti si possono fare)
            return _links.FirstOrDefault(l => l.Info.Role == role)
                ?? _links.FirstOrDefault(l => l.Info.DescriptionRole == role && !_links.Any(o => o != l && o.Info.Role == role));
        }

        // ================================================================== regole di campi

        // obbligatorio_se = Campo: valore ; valore  -> il campo va compilato solo se «Campo» ha uno di quei valori
        // (Sì/No: Sì, Si, Yes, 1 valgono uguale). Senza la chiave il campo va sempre compilato.
        private bool RequiredHere(Rule rule, Target t) { return ConditionHolds(rule, t, "obbligatorio_se"); }

        // solo_se = Campo: valore ; valore  -> la regola controlla solo gli elementi in cui «Campo» ha uno di quei valori
        private bool ConditionHolds(Rule rule, Target t, string key)
        {
            string cond = rule.Get(key).Trim();
            int colon = cond.IndexOf(':');
            if (cond.Length == 0 || colon <= 0) return true;
            string field = cond.Substring(0, colon).Trim();
            bool exists;
            string v = (ReadField(rule.Object, t, field, out exists) ?? "").Trim();
            if (!exists) return false;
            Func<string, string> norm = x =>
            {
                x = x.Trim().ToLowerInvariant();
                if (x == "sì" || x == "si" || x == "yes" || x == "1" || x == "true") return "1";
                if (x == "no" || x == "0" || x == "false") return "0";
                return x;
            };
            foreach (string want in ProjectConfig.SplitList(cond.Substring(colon + 1), ';'))
                if (norm(want) == norm(v)) return true;
            return false;
        }

        private void RunFieldRule(Rule rule, RuleResult rr)
        {
            List<Target> targets = Targets(rule.Object);
            // solo alcune categorie (es. un campo da controllare solo sulle porte): nomi inglesi o di Revit
            string onlyCats = rule.Get("solo_categorie");
            if (onlyCats.Trim().Length > 0)
            {
                var ids = new HashSet<long>();
                foreach (string cn in ProjectConfig.SplitList(onlyCats, ';'))
                {
                    var found = RevitUtil.CategoryIds(cn);
                    if (found.Count == 0)
                        foreach (Category dc in _doc.Settings.Categories)
                            if (string.Equals(dc.Name, cn, StringComparison.OrdinalIgnoreCase)) found.Add(dc.Id.Value);
                    foreach (long id in found) ids.Add(id);
                }
                targets = targets.Where(t => t.El != null && t.El.Category != null && ids.Contains(t.El.Category.Id.Value)).ToList();
            }
            if (rule.Get("solo_se").Trim().Length > 0)
                targets = targets.Where(t => ConditionHolds(rule, t, "solo_se")).ToList();
            var numbers = new List<Tuple<string, int, Target>>();
            bool error = rule.Severity == "errore";

            foreach (Target t in targets)
            {
                Tick();
                rr.Checked++;
                for (int fi = 0; fi < rule.Fields.Count; fi++)
                {
                    string field = rule.Fields[fi];
                    bool exists;
                    string value = ReadField(rule.Object, t, field, out exists);
                    if (!exists)
                    {
                        if (rule.Absent != "ignora" && !rule.OnlyCoherence)
                            rr.Issues.Add(MakeIssue(rule, t, error && rule.Absent == "errore", IssueKind.Mancante, field, "", L.F("parametro «{0}» assente", field)));
                        continue;
                    }
                    rr.Issues.Add(MakeOk(rule, t, field, value));
                    if (IsEmpty(value, rule))
                    {
                        if (rule.OnlyCoherence) { rr.Issues.RemoveAt(rr.Issues.Count - 1); continue; }
                        if (!RequiredHere(rule, t)) continue;   // obbligatorio_se: vuoto ammesso se la condizione non vale
                        rr.Issues.Add(MakeIssue(rule, t, error, IssueKind.Mancante, field, value, L.F("«{0}» non compilato", field)));
                        continue;
                    }
                    if (rule.ValidValues.Any(v => string.Equals(v, value.Trim(), StringComparison.OrdinalIgnoreCase))) continue;

                    if (!rule.OnlyCoherence) foreach (WarnFormat w in rule.WarnFormats)
                        if (string.Equals(w.Field, field, StringComparison.OrdinalIgnoreCase) && !SafeMatch(w.Regex, value).Success)
                            rr.Issues.Add(MakeIssue(rule, t, false, IssueKind.Formato, field, value, L.F("valore diverso dal formato atteso {0}", w.Format)));

                    if (rule.Regex == null) continue;
                    Match m = SafeMatch(rule.Regex, value);
                    if (!m.Success)
                    {
                        if (rule.OnlyCoherence) { rr.Issues.RemoveAt(rr.Issues.Count - 1); continue; }   // il formato lo segnala l'altra regola
                        List<string> unlisted = ProjectConfig.Unlisted(rule, value);
                        if (unlisted != null)
                            rr.Issues.Add(MakeIssue(rule, t, error, IssueKind.Elenco, field, value, string.Join("; ", unlisted)));
                        else
                        {
                            // perché: caratteri invisibili, oppure la prima parte del formato che non va
                            string why = InvisibleHint(rule.Regex, value);
                            if (why.Length == 0) { string d = _cfg.Diagnose(rule.Format, value); if (d != null) why = " – " + d; }
                            rr.Issues.Add(MakeIssue(rule, t, error, IssueKind.Formato, field, value,
                                L.F("non rispetta il formato {0}", rule.Format) + why));
                        }
                        continue;
                    }
                    if (!rule.OnlyCoherence) foreach (WarnFormat w in rule.WarnIfMatch)
                        if (string.Equals(w.Field, field, StringComparison.OrdinalIgnoreCase) && SafeMatch(w.Regex, value).Success)
                            rr.Issues.Add(MakeIssue(rule, t, false, IssueKind.Formato, field, value, L.F("nella forma minima {0}, senza descrizione: ammesso, da verificare", w.Format)));
                    if (fi > 0) continue;   // coerenza e numerazione sul primo campo

                    CheckCoherence(rule, rr, t, field, value, m, error);

                    if (rule.EqualTo != null && !rule.OnlyCoherence)
                    {
                        Parameter op = RevitUtil.FindParameter(t.El, rule.EqualTo);
                        string other = RevitUtil.ValueOf(op, _doc);
                        if (other == null)
                            rr.Issues.Add(MakeIssue(rule, t, error, IssueKind.Coerenza, field, value, L.F("parametro «{0}» assente: confronto impossibile", rule.EqualTo)));
                        else if (!string.Equals(other.Trim(), value.Trim(), StringComparison.Ordinal))
                            rr.Issues.Add(MakeIssue(rule, t, error, IssueKind.Coerenza, field, value, L.F("«{0}» è «{1}»: dovrebbe essere uguale", rule.EqualTo, other)));
                    }

                    if (rule.NumberGroup != null && !rule.OnlyCoherence)
                    {
                        int n;
                        RxGroup g = m.Groups[rule.NumberGroup];
                        if (g.Success && int.TryParse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture, out n))
                        {
                            string key = string.Join(".", rule.NumberBy.Select(b => m.Groups[b].Success ? m.Groups[b].Value : ""));
                            numbers.Add(Tuple.Create(key, n, t));
                            NotePrefix(rule, key, value, g.Index);
                        }
                    }
                }
            }

            if (rule.NumberGroup != null)
            {
                AddExcludedNumbers(rule, numbers);
                CheckNumbering(rule, rr, numbers);
            }
        }

        /// <summary>
        /// Numeri usati dai tipi delle categorie escluse (es. pianerottoli e rampe delle scale): entrano
        /// nella numerazione del loro gruppo, così non risultano mancanti e i doppioni con loro si vedono.
        /// </summary>
        private void AddExcludedNumbers(Rule rule, List<Tuple<string, int, Target>> numbers)
        {
            if (rule.Regex == null || rule.OnlyCoherence) return;
            if (rule.Object != "tipi" && rule.Object != "tipi di sistema" && rule.Object != "tipi caricabili") return;
            foreach (var kv in _excludedTypes)
            {
                try
                {
                    if (_types.ContainsKey(kv.Key)) continue;
                    ElementType type = kv.Value;
                    bool loadable = RevitUtil.IsLoadable(type);
                    if (rule.Object == "tipi di sistema" && loadable) continue;
                    if (rule.Object == "tipi caricabili" && !loadable) continue;
                    var t = new Target { El = type, Type = type, Id = kv.Key, ShowId = _excludedFirst[kv.Key], Category = CatName(type), FamilyType = FamType(type), Excluded = true };
                    bool exists;
                    string value = ReadField(rule.Object, t, rule.Fields[0], out exists);
                    if (!exists || string.IsNullOrWhiteSpace(value)) continue;
                    Match m = SafeMatch(rule.Regex, value);
                    if (!m.Success) continue;
                    t.ExcludedValue = value;
                    RxGroup g = m.Groups[rule.NumberGroup];
                    int n;
                    if (g.Success && int.TryParse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture, out n))
                    {
                        string key = string.Join(".", rule.NumberBy.Select(b => m.Groups[b].Success ? m.Groups[b].Value : ""));
                        numbers.Add(Tuple.Create(key, n, t));
                        NotePrefix(rule, key, value, g.Index);
                    }
                }
                catch { }
            }
        }

        private void CheckCoherence(Rule rule, RuleResult rr, Target t, string field, string value, Match m, bool error)
        {
            foreach (Coherence c in rule.Coherence)
            {
                RxGroup g = m.Groups[c.Group];
                if (!g.Success) continue;
                string actual = g.Value;
                bool isError = error && !c.Warning;
                if (isError && c.WarnIfGroup != null)
                {
                    RxGroup w = m.Groups[c.WarnIfGroup];
                    if (w.Success && w.Value == c.WarnIfValue) isError = false;
                }
                if (c.Source == null)
                {
                    if (actual != c.Literal)
                        rr.Issues.Add(MakeIssue(rule, t, isError, IssueKind.Coerenza, field, value, L.F("{0} è «{1}», atteso «{2}»", c.Group, actual, c.Literal)));
                    continue;
                }
                List<string> expected = SourceValues(c, rule, t);
                if (expected.Count == 0) continue;   // fonte non leggibile: niente confronto
                if (c.Source == "locale" && expected.Contains(actual))   // porte e finestre: basta uno dei due locali
                {
                    string dh = RevitRoomHint(t.El, rule, c, actual);
                    if (dh != null)
                    {
                        Issue di = MakeIssue(rule, t, false, IssueKind.Coerenza, field, value, dh);
                        di.RoomIds = HintRoomIds(t.El);
                        rr.Issues.Add(di);
                    }
                    continue;
                }
                var different = expected.Where(e => e != actual).Distinct().ToList();
                if (different.Count == 0) continue;
                if (c.Source == "locale")
                {
                    // da un lato nessun locale: avviso con la spiegazione (locale con quel numero a un'altra quota o
                    // poco più lontano, oppure trovato solo da un lato); da entrambi i lati locali diversi: errore
                    string hint = RoomHint(t.El, rule, c, actual, different);
                    if (hint != null)
                    {
                        Issue hi = MakeIssue(rule, t, false, IssueKind.Coerenza, field, value, hint);
                        hi.RoomIds = HintRoomIds(t.El);
                        rr.Issues.Add(hi);
                        continue;
                    }
                }
                string src = c.Source == "livello" && t.Levels != null ? L.T("livelli degli elementi") : SourceText(c.Source);
                rr.Issues.Add(MakeIssue(rule, t, isError, IssueKind.Coerenza, field, value,
                    L.F("{0} è «{1}», ma in {2} è «{3}»", c.Group, actual, src, string.Join(", ", different))));
            }
        }

        // gruppo della numerazione come si legge nei codici: la parte del valore prima del numero (es. «003_1_2» per i
        // codici locale 003_1_2_15), se è la stessa per tutto il gruppo; altrimenti le parti del gruppo unite da «.»
        private readonly Dictionary<string, string> _numberPrefix = new Dictionary<string, string>();

        private void NotePrefix(Rule rule, string key, string value, int numberAt)
        {
            if (value == null || numberAt <= 0 || numberAt > value.Length) return;
            string pre = value.Substring(0, numberAt).TrimEnd('_', '.', '-', ' ');
            string k = rule.Name + "\u0001" + key, old;
            if (!_numberPrefix.TryGetValue(k, out old)) _numberPrefix[k] = pre;
            else if (old != null && old != pre) _numberPrefix[k] = null;
        }

        private void CheckNumbering(Rule rule, RuleResult rr, List<Tuple<string, int, Target>> numbers)
        {
            foreach (var group in numbers.GroupBy(x => x.Item1))
            {
                string pre;
                string label = _numberPrefix.TryGetValue(rule.Name + "\u0001" + group.Key, out pre) && !string.IsNullOrEmpty(pre) ? pre
                    : group.Key.Length > 0 ? group.Key : L.T("(tutti)");
                if (rule.Duplicates != "no")
                    foreach (var same in group.GroupBy(x => x.Item2).Where(x => x.Select(y => y.Item3.Id).Distinct().Count() > 1))
                        foreach (var item in same)
                            rr.Issues.Add(MakeIssue(rule, item.Item3, rule.Duplicates == "errore", IssueKind.Numerazione, rule.Fields[0], "",
                                L.F("numero {0} usato più volte nel gruppo {1}", same.Key, label)));
                // numeri usati da tipi di categorie escluse (es. componenti delle scale): contano nella progressione, ma si
                // segnala con un avviso, perché è strano che un componente abbia la numerazione del gruppo
                foreach (var item in group.Where(x => x.Item3.Excluded))
                    rr.Issues.Add(MakeIssue(rule, item.Item3, false, IssueKind.Numerazione, rule.Fields[0], item.Item3.ExcludedValue ?? "",
                        L.F("il numero {0} del gruppo {1} è usato da un tipo di {2}, categoria esclusa dal controllo: la progressione lo conta", item.Item2, label, item.Item3.Category)));
                if (rule.Gaps != "no")
                {
                    var present = new HashSet<int>(group.Select(x => x.Item2));
                    int max = present.Max();
                    var missing = Enumerable.Range(1, max).Where(i => !present.Contains(i)).ToList();
                    if (missing.Count > 0)
                        rr.Issues.Add(new Issue
                        {
                            Rule = rule.Name, Error = rule.Gaps == "errore", Kind = IssueKind.Numerazione, Field = rule.Fields[0],
                            Message = missing.Count == 1
                                ? L.F("gruppo {0}: manca il numero {1} (ultimo {2})", label, Shorten(missing), max)
                                : L.F("gruppo {0}: mancano i numeri {1} (ultimo {2})", label, Shorten(missing), max)
                        });
                }
            }
        }

        private static string Shorten(List<int> list)
        {
            if (list.Count <= 12) return string.Join(", ", list);
            return string.Join(", ", list.Take(12)) + L.F(" e altri {0}", list.Count - 12);
        }

        // ------------------------------------------------------------------ oggetti di una regola

        private readonly Dictionary<string, List<Target>> _targets = new Dictionary<string, List<Target>>();

        private List<Target> Targets(string obj)
        {
            List<Target> list;
            if (_targets.TryGetValue(obj, out list)) return list;
            list = new List<Target>();
            switch (obj)
            {
                case "livelli":
                    foreach (Level l in _levels)
                        list.Add(new Target { El = l, Level = l, Id = l.Id.Value, ShowId = l.Id.Value, Category = CatName(l), FamilyType = l.Name });
                    break;

                case "istanze":
                    foreach (Element e in _instances)
                    {
                        var type = _types[e.GetTypeId().Value];
                        list.Add(new Target { El = e, Type = type, Level = RevitUtil.LevelOf(e), Id = e.Id.Value, ShowId = e.Id.Value, Category = CatName(e), FamilyType = FamType(type) });
                    }
                    break;

                case "tipi":
                case "tipi di sistema":
                case "tipi caricabili":
                    foreach (var kv in _types)
                    {
                        ElementType type = kv.Value;
                        bool loadable = RevitUtil.IsLoadable(type);
                        if (obj == "tipi di sistema" && loadable) continue;
                        if (obj == "tipi caricabili" && !loadable) continue;
                        list.Add(new Target { El = type, Type = type, Id = kv.Key, ShowId = _typeFirstInstance[kv.Key], Category = CatName(type), FamilyType = FamType(type) });
                    }
                    break;

                case "famiglie caricabili":
                    {
                        var done = new HashSet<long>();
                        foreach (var kv in _types)
                        {
                            var fs = kv.Value as FamilySymbol;
                            if (fs == null || !RevitUtil.IsLoadable(fs) || fs.Family == null || !done.Add(fs.Family.Id.Value)) continue;
                            list.Add(new Target { El = fs.Family, Type = fs, Id = fs.Family.Id.Value, ShowId = _typeFirstInstance[kv.Key], Category = CatName(fs), FamilyType = fs.Family.Name });
                        }
                    }
                    break;

                case "locali":
                    foreach (Element e in new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType())
                    {
                        var room = e as Room;
                        if (room == null || room.Location == null || room.Area <= 0) continue;   // non posizionati o non chiusi
                        if (room.DesignOption != null && !room.DesignOption.IsPrimary) continue;
                        list.Add(new Target { El = room, Level = room.Level, Id = room.Id.Value, ShowId = room.Id.Value, Category = CatName(room), FamilyType = room.Number + " " + RoomName(room) });
                    }
                    break;

                case "materiali":
                    {
                        var first = new Dictionary<long, long>();
                        foreach (Element e in _instances)
                        {
                            ICollection<ElementId> ids;
                            try { ids = e.GetMaterialIds(false); } catch { continue; }
                            foreach (ElementId id in ids)
                                if (!first.ContainsKey(id.Value)) first[id.Value] = e.Id.Value;
                        }
                        foreach (var kv in first)
                        {
                            var mat = _doc.GetElement(new ElementId(kv.Key)) as Material;
                            if (mat == null) continue;
                            list.Add(new Target { El = mat, Id = kv.Key, ShowId = kv.Value, Category = L.T("Materiali"), FamilyType = mat.Name });
                        }
                    }
                    break;

                case "tipi di sistema impiantistico":
                    {
                        var levels = new Dictionary<long, Dictionary<long, Level>>();
                        var first = new Dictionary<long, long>();
                        foreach (Element e in _instances)
                            foreach (BuiltInParameter bip in SystemTypeParameters)
                            {
                                Parameter p = e.get_Parameter(bip);
                                if (p == null || p.StorageType != StorageType.ElementId) continue;
                                ElementId sid = p.AsElementId();
                                if (sid == null || sid == ElementId.InvalidElementId) continue;
                                long k = sid.Value;
                                if (!levels.ContainsKey(k)) { levels[k] = new Dictionary<long, Level>(); first[k] = e.Id.Value; }
                                Level l = RevitUtil.LevelOf(e);
                                if (l != null) levels[k][l.Id.Value] = l;
                            }
                        foreach (var kv in levels)
                        {
                            var st = _doc.GetElement(new ElementId(kv.Key)) as ElementType;
                            if (st == null) continue;
                            list.Add(new Target { El = st, Type = st, Levels = kv.Value.Values.ToList(), Id = kv.Key, ShowId = first[kv.Key], Category = CatName(st), FamilyType = st.Name });
                        }
                        // circuiti elettrici: non hanno un tipo di sistema, si controllano loro (nome del circuito) con i
                        // livelli degli elementi collegati
                        foreach (Autodesk.Revit.DB.Electrical.ElectricalSystem es in new FilteredElementCollector(_doc)
                                     .OfClass(typeof(Autodesk.Revit.DB.Electrical.ElectricalSystem)).Cast<Autodesk.Revit.DB.Electrical.ElectricalSystem>())
                        {
                            try
                            {
                                var lv = new Dictionary<long, Level>();
                                long show = -1;
                                foreach (Element m in es.Elements)
                                {
                                    if (show < 0) show = m.Id.Value;
                                    Level l = RevitUtil.LevelOf(m);
                                    if (l != null) lv[l.Id.Value] = l;
                                }
                                // livelli vuoti: la zona di un circuito dipende dal quadro, non dagli elementi collegati
                                list.Add(new Target { El = es, Type = null, Levels = new List<Level>(), Id = es.Id.Value, ShowId = show, Category = CatName(es), FamilyType = es.Name ?? "" });
                            }
                            catch { }
                        }
                    }
                    break;
            }
            _targets[obj] = list;
            return list;
        }

        private static readonly BuiltInParameter[] SystemTypeParameters =
        {
            BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM,
            BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM
        };

        // ------------------------------------------------------------------ lettura dei campi

        private string ReadField(string obj, Target t, string field, out bool exists)
        {
            exists = true;
            string f = field.Trim().ToLowerInvariant();
            if (f == "nome" || f == "name")
                return obj == "locali" ? RoomName((Room)t.El) : (t.El.Name ?? "");
            if (f == "nome tipo")
                return t.Type != null ? t.Type.Name ?? "" : t.El.Name ?? "";
            if (f == "nome famiglia")
            {
                var fs = t.Type as FamilySymbol;
                if (fs != null && fs.Family != null) return fs.Family.Name ?? "";
                var fam = t.El as Family;
                if (fam != null) return fam.Name ?? "";
                exists = false;
                return null;
            }
            Parameter p = RevitUtil.FindParameter(t.El, field);
            if (p == null && obj == "istanze" && t.Type != null) p = RevitUtil.FindParameter(t.Type, field);   // parametro di tipo
            if (p == null)
            {
                exists = false;
                return null;
            }
            return RevitUtil.ValueOf(p, _doc);
        }

        private static bool IsEmpty(string value, Rule rule)
        {
            if (string.IsNullOrWhiteSpace(value)) return true;
            foreach (string e in rule.EmptyValues)
                if (string.Equals(e, value, StringComparison.Ordinal) || (e.Trim().Length > 0 && string.Equals(e.Trim(), value.Trim(), StringComparison.Ordinal)))
                    return true;
            return false;
        }

        // ------------------------------------------------------------------ fonti della coerenza

        private List<string> SourceValues(Coherence c, Rule rule, Target t)
        {
            var values = new List<string>();
            switch (c.Source)
            {
                case "file":
                    if (!string.IsNullOrEmpty(_info.Building)) values.Add(_info.Building);
                    break;

                case "livello":
                    {
                        Rule parser = _cfg.FindParser("livelli", "Nome");
                        IEnumerable<Level> levels = t.Levels ?? (t.Level != null ? new List<Level> { t.Level } : new List<Level>());
                        foreach (Level l in levels) AddGroup(values, parser, l.Name, c.SourceGroup);
                    }
                    break;

                case "nome":
                    if (rule.Object == "materiali") AddGroup(values, _cfg.FindParser("materiali", "Nome"), t.El.Name, c.SourceGroup);
                    else if (RevitUtil.IsLoadable(t.Type)) AddGroup(values, _cfg.FindParser("famiglie caricabili", "Nome famiglia"), FamilyNameOf(t.Type), c.SourceGroup);
                    else if (t.Type != null) AddGroup(values, _cfg.FindParser("tipi di sistema", "Nome tipo"), t.Type.Name, c.SourceGroup);
                    break;

                case "nome tipo":
                    if (RevitUtil.IsLoadable(t.Type)) AddGroup(values, _cfg.FindParser("tipi caricabili", "Nome tipo"), t.Type.Name, c.SourceGroup);
                    else if (t.Type != null) AddGroup(values, _cfg.FindParser("tipi di sistema", "Nome tipo"), t.Type.Name, c.SourceGroup);
                    break;

                case "nome famiglia":
                    if (RevitUtil.IsLoadable(t.Type)) AddGroup(values, _cfg.FindParser("famiglie caricabili", "Nome famiglia"), FamilyNameOf(t.Type), c.SourceGroup);
                    break;

                case "locale":
                    {
                        foreach (Room room in RoomsOf(t.El))
                            foreach (Rule parser in _cfg.ParsersFor("locale", rule.Object))
                                AddGroup(values, parser, RevitUtil.ValueOf(RevitUtil.FindParameter(room, parser.Fields[0]), _doc), c.SourceGroup);
                    }
                    break;

                case "type mark":
                    if (t.Type != null)
                    {
                        Rule parser = _cfg.FindParser("tipi", "Type Mark");
                        string tm = RevitUtil.ValueOf(RevitUtil.FindParameter(t.Type, "Type Mark"), _doc);
                        if (!string.IsNullOrEmpty(tm)) AddGroup(values, parser, tm, c.SourceGroup);
                    }
                    break;
            }
            return values;
        }

        private static string FamilyNameOf(ElementType t)
        {
            var fs = t as FamilySymbol;
            return fs != null && fs.Family != null ? fs.Family.Name : t != null ? t.FamilyName : null;
        }

        private void AddGroup(List<string> values, Rule parser, string text, string group)
        {
            if (parser == null || string.IsNullOrEmpty(text)) return;
            Match m = Parse(parser, text);
            if (m.Success && m.Groups[group].Success) values.Add(m.Groups[group].Value);
        }

        /// <summary>
        /// Perché un valore che a vista sembra giusto non rispetta il formato: spazi all'inizio o alla fine, spazi
        /// speciali, a capo o altri caratteri invisibili ("" se non è questo il motivo).
        /// </summary>
        private static string InvisibleHint(Regex rx, string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string clean = new string(value.Where(c => !IsInvisible(c)).ToArray()).Trim();
            bool edges = char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[value.Length - 1]);
            bool hidden = value.Any(IsInvisible);
            if (!edges && !hidden) return "";
            string what = edges && !hidden ? L.T("spazi all'inizio o alla fine")
                : hidden && !edges ? L.T("caratteri invisibili (spazio speciale, a capo…)")
                : L.T("spazi all'inizio o alla fine e caratteri invisibili");
            bool fixes = rx != null && SafeMatch(rx, clean).Success;
            return " – " + (fixes ? L.F("il valore «{0}» contiene {1}: senza, il formato è rispettato", Visible(value), what)
                                  : L.F("il valore «{0}» contiene {1}", Visible(value), what));
        }

        /// <summary>
        /// Carattere che non si vede o non è uno spazio normale: caratteri di controllo (a capo, tabulazioni…), di
        /// formato (spazio di larghezza zero, trattino morbido, segni di direzione…) e spazi speciali (es. non separabile).
        /// </summary>
        private static bool IsInvisible(char c)
        {
            if (c == ' ') return false;
            UnicodeCategory k = char.GetUnicodeCategory(c);
            return k == UnicodeCategory.Control || k == UnicodeCategory.Format || k == UnicodeCategory.SpaceSeparator
                || k == UnicodeCategory.LineSeparator || k == UnicodeCategory.ParagraphSeparator;
        }

        /// <summary>
        /// Valore da mostrare con i caratteri invisibili resi visibili: · per gli spazi ai bordi, ⏎ per gli a capo,
        /// ¤ per gli altri (con il codice, es. ¤U+00AD).
        /// </summary>
        private static string Visible(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            var sb = new System.Text.StringBuilder();
            int first = 0, last = value.Length - 1;
            while (first < value.Length && char.IsWhiteSpace(value[first])) first++;
            while (last >= 0 && char.IsWhiteSpace(value[last])) last--;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\n' || c == '\r') sb.Append('⏎');
                else if (IsInvisible(c)) sb.Append("¤U+").Append(((int)c).ToString("X4"));
                else if (c == ' ' && (i < first || i > last)) sb.Append('·');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private Match Parse(Rule parser, string text)
        {
            string key = parser.Name + "\n" + text;
            Match m;
            if (!_parseCache.TryGetValue(key, out m))
            {
                m = SafeMatch(parser.Regex, text);
                _parseCache[key] = m;
            }
            return m;
        }

        private static Match SafeMatch(Regex rx, string text)
        {
            try { return rx.Match(text ?? ""); }
            catch (RegexMatchTimeoutException) { return Match.Empty; }
        }

        // ================================================================== controlli già pronti

        private void RunControl(Rule rule, RuleResult rr)
        {
            switch (rule.Control)
            {
                case "nome file": CheckFileNames(rule, rr); break;
                case "stesso edificio": CheckSameBuilding(rule, rr); break;
                case "coordinate": CheckCoordinates(rule, rr); break;
                case "livelli uguali al riferimento": CheckLevelsAsReference(rule, rr); break;
                case "copy monitor livelli": CheckCopyMonitor(rule, rr); break;
                case "parametri condivisi": CheckSharedParameters(rule, rr); break;
                case "codice categoria": CheckCategoryCode(rule, rr); break;
                case "funzione ammessa": CheckAllowedFunction(rule, rr); break;
                case "categoria ammessa": CheckAllowedCategory(rule, rr); break;
                case "funzione muri": CheckWallFunction(rule, rr); break;
                case "classe ifc": CheckIfcClass(rule, rr); break;
                case "sistema ifc": CheckIfcSystem(rule, rr); break;
                case "generici e in place": CheckGenericAndInPlace(rule, rr); break;
                case "abachi per categoria": CheckCategorySchedules(rule, rr); break;
                case "coerenza nomi": CheckNameConsistency(rule, rr); break;
                case "sistemi impiantistici": CheckMepSystems(rule, rr); break;
                case "locali che sbordano": CheckOverlappingRooms(rule, rr); break;
                default: rr.Note = L.T("controllo non ancora disponibile in questa versione del plugin"); break;
            }
        }

        private Issue ControlIssue(Rule rule, bool error, string field, string value, string message, Element e = null)
        {
            var i = new Issue { Rule = rule.Name, Error = error, Kind = IssueKind.Controllo, Field = field ?? "", Value = value ?? "", Message = message };
            if (e != null)
            {
                i.ElementId = e.Id.Value;
                i.ShowId = e.Id.Value;
                i.Category = CatName(e);
                i.FamilyType = e.Name ?? "";
            }
            return i;
        }

        /// <summary>
        /// Nome di questo file e dei collegamenti: codice del modello riconosciuto, coerente con la descrizione finale,
        /// un solo modello per ruolo.
        /// </summary>
        private void CheckFileNames(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            var all = new List<ModelInfo> { _info };
            all.AddRange(_links.Select(l => l.Info));
            foreach (ModelInfo m in all)
            {
                rr.Checked++;
                int before = rr.Issues.Count;
                string who = m == _info ? L.T("questo modello") : L.T("collegamento");
                rr.Issues.Add(OkRow(rule, m.FileName, m.RoleText, who, m.RoleCode + " / " + m.Description,
                    L.F("dal codice: {0}; dalla descrizione: {1}", m.CodeRole ?? "?", m.DescriptionRole ?? "?")
                    + (m.Chosen && m.Role != m.CodeRole ? "; " + L.F("verificato come {0} (scelto da te)", m.Role) : "")));
                if (m.CodeRole == null)
                {
                    string guess = m.DescriptionRole != null ? L.F(" (dalla descrizione sembra {0})", m.DescriptionRole) : "";
                    rr.Issues.Add(ControlIssue(rule, error, who, m.FileName, L.F("codice del modello «{0}» non riconosciuto{1}", m.RoleCode, guess)));
                }
                else if (m.DescriptionRole != null && m.DescriptionRole != m.CodeRole)
                    rr.Issues.Add(ControlIssue(rule, error, who, m.FileName,
                        L.F("nome sbagliato: il codice «{0}» indica {1}, ma la descrizione indica {2}", m.RoleCode, m.CodeRole, m.DescriptionRole)));
                else if (m.DescriptionRole == null)
                    rr.Issues.Add(ControlIssue(rule, false, who, m.FileName,
                        L.F("descrizione «{0}» diversa da quella attesa per {1}", m.Description, m.CodeRole)));
                else if (!m.DescriptionOk)
                    rr.Issues.Add(ControlIssue(rule, false, who, m.FileName, L.T("nella descrizione c'è «_» al posto dello spazio")));
                for (int k = before; k < rr.Issues.Count; k++) { rr.Issues[k].File = m.FileName; rr.Issues[k].Role = m.RoleText; }
            }
            foreach (var g in all.Where(m => m.CodeRole != null).GroupBy(m => m.CodeRole).Where(g => g.Count() > 1))
                rr.Issues.Add(ControlIssue(rule, error, L.T("nome file"), string.Join("; ", g.Select(m => m.FileName)),
                    L.F("{0} modelli riconosciuti come {1}: almeno un nome è sbagliato", g.Count(), g.Key)));
        }

        private void CheckSameBuilding(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            rr.Checked = 1;
            if (string.IsNullOrEmpty(_info.Building))
            {
                rr.Issues.Add(ControlIssue(rule, error, L.T("nome file"), _info.FileName, L.T("codice edificio non letto dal nome del file")));
                return;
            }
            rr.Issues.Add(OkRow(rule, _info.FileName, _info.RoleText, L.T("Codice edificio"), _info.Building, L.T("file verificato")));
            foreach (LinkedModel l in _links.Where(x => x.Info.Role != null))
            {
                rr.Checked++;
                rr.Issues.Add(OkRow(rule, l.Info.FileName, l.Info.RoleText, L.T("Codice edificio"), l.Info.Building ?? "", L.T("collegamento")));
                if (!string.Equals(l.Info.Building, _info.Building, StringComparison.Ordinal))
                {
                    Issue i = ControlIssue(rule, error, L.T("Codice edificio"), l.Info.Building ?? "",
                        L.F("il collegamento {0} ha codice edificio «{1}», questo modello «{2}»", l.Info.Role, l.Info.Building, _info.Building));
                    i.File = l.Info.FileName;
                    i.Role = l.Info.RoleText;
                    rr.Issues.Add(i);
                }
            }
        }

        private const double FeetToMm = 304.8;

        /// <summary>Coordinate di un punto base (E/W, N/S, quota) come le mostra Revit, in piedi.</summary>
        private static XYZ BasePointCoordinates(Document doc, bool survey)
        {
            BasePoint bp = new FilteredElementCollector(doc).OfClass(typeof(BasePoint)).Cast<BasePoint>().FirstOrDefault(b => b.IsShared == survey);
            if (bp == null) return null;
            Parameter ew = bp.get_Parameter(BuiltInParameter.BASEPOINT_EASTWEST_PARAM);
            Parameter ns = bp.get_Parameter(BuiltInParameter.BASEPOINT_NORTHSOUTH_PARAM);
            Parameter el = bp.get_Parameter(BuiltInParameter.BASEPOINT_ELEVATION_PARAM);
            if (ew != null && ns != null && el != null) return new XYZ(ew.AsDouble(), ns.AsDouble(), el.AsDouble());
            return bp.SharedPosition;
        }

        private static double TrueNorthDegrees(Document doc)
        {
            return Degrees(doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero).Angle);
        }

        private static double Degrees(double rad)
        {
            double deg = rad * 180.0 / Math.PI % 360.0;
            return deg < 0 ? deg + 360.0 : deg;
        }

        public static string Deg(double d)
        {
            return double.IsNaN(d) ? "" : d.ToString("F4", CultureInfo.InvariantCulture) + "°";
        }

        private static double AngleDiff(double a, double b)
        {
            return Math.Abs((a - b + 540.0) % 360.0 - 180.0);
        }

        /// <summary>Riga conforme (valore letto), mostrata in verde anche quando la regola è conforme.</summary>
        private static Issue OkRow(Rule rule, string file, string role, string field, string value, string message, Element e = null)
        {
            var i = new Issue { Rule = rule.Name, Ok = true, Kind = IssueKind.Controllo, File = file ?? "", Role = role ?? "", Field = field ?? "", Value = value ?? "", Message = message ?? "" };
            if (e != null) { i.ElementId = e.Id.Value; i.ShowId = e.Id.Value; i.FamilyType = e.Name ?? ""; try { i.Category = e.Category != null ? e.Category.Name : ""; } catch { } }
            return i;
        }


        private static double[] Meters(XYZ p)
        {
            return p == null ? null : new[] { p.X * 0.3048, p.Y * 0.3048, p.Z * 0.3048 };
        }

        private static double DistMm(double[] a, double[] b)
        {
            double dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz) * 1000.0;
        }

        public static string Coord(double[] p)
        {
            return p == null ? "" : string.Format(CultureInfo.InvariantCulture, "E/W {0:F3}  N/S {1:F3}  Q {2:F3} m", p[0], p[1], p[2]);
        }

        private static CoordinateRow CoordinatesOf(Document doc, ModelInfo info, bool host)
        {
            var row = new CoordinateRow { File = info.FileName, Role = info.RoleText, Host = host };
            row.Survey = Meters(BasePointCoordinates(doc, true));
            row.BasePoint = Meters(BasePointCoordinates(doc, false));
            try { row.North = TrueNorthDegrees(doc); } catch { }
            // senza coordinate condivise la posizione attiva coincide con il sistema interno (nessuno spostamento né rotazione)
            try
            {
                Transform t = doc.ActiveProjectLocation.GetTotalTransform();
                row.SharedDefined = t.Origin.GetLength() * FeetToMm > 0.5 || t.BasisX.AngleTo(XYZ.BasisX) > 1e-9;
            }
            catch { }
            return row;
        }

        private static void Aspect(CoordinateRow row, string field, string value, bool ok, string message, bool linkPosition = false)
        {
            row.Aspects.Add(new CoordinateAspect { Field = field, Value = value ?? "", Ok = ok, Message = ok ? "" : message, LinkPosition = linkPosition });
        }

        /// <summary>
        /// Dettaglio delle coordinate: il file verificato e ogni collegamento caricato, ogni aspetto conforme o no
        /// rispetto al riferimento (URS) se c'è, altrimenti al file verificato (tolleranze della regola «coordinate»).
        /// </summary>
        private void BuildCoordinates(CheckRun run)
        {
            Rule cr = _cfg.Rules.FirstOrDefault(r => r.Control == "coordinate");
            double tolMm = cr != null ? cr.ToleranceMm : 1, tolDeg = cr != null ? cr.ToleranceDeg : 0.001;
            _coords = run.Coordinates;
            CoordinateRow me;
            try { me = CoordinatesOf(_doc, _info, true); }
            catch (Exception ex) { Log.Error("Coordinate", ex); return; }
            string noShared = L.T("nessun sistema di coordinate condivise: coincide con quello interno");
            Aspect(me, L.T("Coordinate condivise nel file"), me.SharedDefined ? L.T("sì") : L.T("no"), me.SharedDefined, noShared);
            Aspect(me, "Survey Point", Coord(me.Survey), me.Survey != null, L.T("punto non trovato"));
            Aspect(me, "Project Base Point", Coord(me.BasePoint), me.BasePoint != null, L.T("punto non trovato"));
            Aspect(me, L.T("Nord reale"), Deg(me.North), !double.IsNaN(me.North), L.T("angolo non letto"));
            _coords.Add(me);
            Transform tHost = _doc.ActiveProjectLocation.GetTotalTransform();
            var linkRows = new List<CoordinateRow>();
            foreach (LinkedModel l in _links)
            {
                CoordinateRow row;
                try { row = CoordinatesOf(l.Doc, l.Info, false); }
                catch (Exception ex) { Log.Error("Coordinate " + l.Info.FileName, ex); continue; }
                Aspect(row, L.T("Coordinate condivise nel file"), row.SharedDefined ? L.T("sì") : L.T("no"), row.SharedDefined, noShared);
                try
                {
                    // in coordinate condivise se la posizione del collegamento è T(questo) · T(collegato)^-1
                    Transform expected = tHost.Multiply(l.Doc.ActiveProjectLocation.GetTotalTransform().Inverse);
                    Transform actual = l.Instance.GetTotalTransform();
                    row.LinkOffsetMm = actual.Origin.DistanceTo(expected.Origin) * FeetToMm;
                    row.LinkRotDeg = actual.BasisX.AngleTo(expected.BasisX) * 180.0 / Math.PI;
                    row.LinkShared = row.LinkOffsetMm <= tolMm && row.LinkRotDeg <= tolDeg;
                }
                catch { }
                linkRows.Add(row);
            }

            // Confronto con il riferimento (di solito l'URS): se è il file verificato o un collegamento caricato, tutti i
            // file si confrontano con lui, compreso il file verificato. Prima si confrontava tutto con il file
            // verificato, e verificando un file con le coordinate sbagliate risultava sbagliato l'URS.
            string refRole = cr != null ? RefName(cr) : "URS";
            CoordinateRow baseRow = me;
            if (_info.Role != refRole)
            {
                LinkedModel refLink = cr != null ? Reference(cr) : _links.FirstOrDefault(l => l.Info.Role == refRole);
                if (refLink != null) baseRow = linkRows.FirstOrDefault(r => r.File == refLink.Info.FileName) ?? me;
            }
            string baseName = baseRow == me ? L.T("file verificato") : refRole;
            bool hostOff = false;   // il file verificato ha coordinate diverse dal riferimento
            foreach (CoordinateRow row in new[] { me }.Concat(linkRows))
            {
                if (row == baseRow) continue;
                bool bad = Compare(row, baseRow, baseName, tolMm, tolDeg);
                if (row == me) hostOff = bad;
            }
            foreach (CoordinateRow row in linkRows)
            {
                if (row.LinkShared != null)
                {
                    string msg = L.T("collegamento non posizionato in coordinate condivise");
                    // se è il file verificato ad avere le coordinate sbagliate, la posizione dei collegamenti non torna
                    // per colpa sua: si dice
                    if (hostOff) msg += " – " + L.F("probabile causa: le coordinate del file verificato sono diverse da {0}", refRole);
                    Aspect(row, L.T("Collegato in coordinate condivise"),
                        (row.LinkShared.Value ? L.T("sì") : L.T("no")) + L.F(" (scarto {0:F1} mm, rotazione {1})", row.LinkOffsetMm, Deg(row.LinkRotDeg)),
                        row.LinkShared.Value, msg, true);
                }
                if (row == baseRow && baseRow != me)
                    Aspect(row, L.T("Riferimento delle coordinate"), refRole, true, "");
                _coords.Add(row);
            }
        }

        /// <summary>Survey Point, Project Base Point e nord reale di un file confrontati con quelli del riferimento; true se qualcosa è diverso.</summary>
        private static bool Compare(CoordinateRow row, CoordinateRow baseRow, string baseName, double tolMm, double tolDeg)
        {
            bool bad = false;
            // il file verificato ha già le righe «punto trovato»: diventano il confronto con il riferimento
            row.Aspects.RemoveAll(x => x.Ok && (x.Field == "Survey Point" || x.Field == "Project Base Point" || x.Field == L.T("Nord reale")));
            if (row.Survey != null && baseRow.Survey != null)
            {
                double d = DistMm(row.Survey, baseRow.Survey);
                bad |= d > tolMm;
                Aspect(row, "Survey Point", Coord(row.Survey), d <= tolMm, L.F("diverso da {0}: scarto {1:F1} mm", baseName, d));
            }
            if (row.BasePoint != null && baseRow.BasePoint != null)
            {
                double d = DistMm(row.BasePoint, baseRow.BasePoint);
                bad |= d > tolMm;
                Aspect(row, "Project Base Point", Coord(row.BasePoint), d <= tolMm, L.F("diverso da {0}: scarto {1:F1} mm", baseName, d));
            }
            if (!double.IsNaN(row.North) && !double.IsNaN(baseRow.North))
            {
                double da = AngleDiff(row.North, baseRow.North);
                bad |= da > tolDeg;
                Aspect(row, L.T("Nord reale"), Deg(row.North), da <= tolDeg, L.F("diverso da {0}: scarto {1}", baseName, Deg(da)));
            }
            return bad;
        }

        private void CheckCoordinates(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            if (_info.Role != null && _info.Role != RefName(rule) && Reference(rule) == null)
                rr.Issues.Add(ControlIssue(rule, error, "", "", L.F("modello {0} non collegato o non caricato: manca il confronto con il riferimento", RefName(rule))));
            if (_coords == null) return;
            foreach (CoordinateRow row in _coords)
            {
                rr.Checked++;
                LinkedModel link = row.Host ? null : _links.FirstOrDefault(l => l.Info.FileName == row.File);
                string who = row.Host ? L.T("file verificato") : L.T("collegamento");
                foreach (CoordinateAspect a in row.Aspects)
                {
                    Element el = a.LinkPosition && link != null ? link.Instance : null;
                    Issue i = a.Ok ? OkRow(rule, row.File, row.Role, a.Field, a.Value, who, el)
                                   : ControlIssue(rule, error, a.Field, a.Value, a.Message, el);
                    i.File = row.File;
                    i.Role = row.Role;
                    rr.Issues.Add(i);
                }
            }
        }

        /// <summary>Quota dei livelli in coordinate condivise (m), per nome.</summary>
        private static Dictionary<string, double> SharedLevelElevations(Document doc)
        {
            Transform toShared = doc.ActiveProjectLocation.GetTotalTransform().Inverse;
            var map = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (Level l in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>())
                map[l.Name] = toShared.OfPoint(new XYZ(0, 0, l.ProjectElevation)).Z;
            return map;
        }

        private void CheckLevelsAsReference(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            LinkedModel reference = Reference(rule);
            if (reference == null)
            {
                rr.Issues.Add(ControlIssue(rule, error, "", "", L.F("modello {0} non collegato o non caricato: livelli non confrontabili", RefName(rule))));
                return;
            }
            Dictionary<string, double> theirs = SharedLevelElevations(reference.Doc);
            Transform toShared = _doc.ActiveProjectLocation.GetTotalTransform().Inverse;
            // livelli con nome diverso ma alla stessa quota: è lo stesso livello codificato in due modi. Quale nome è giusto
            // lo dice la regola del formato dei nomi dei livelli (oggetto livelli, campo Nome), se uno solo lo rispetta
            var mineNames = new HashSet<string>(_levels.Select(x => x.Name), StringComparer.Ordinal);
            var freeTheirs = theirs.Where(x => !mineNames.Contains(x.Key)).ToList();
            var renamed = new Dictionary<string, string>(StringComparer.Ordinal);   // nome qui → nome nel riferimento
            foreach (Level l in _levels.Where(x => !theirs.ContainsKey(x.Name)))
            {
                double z = toShared.OfPoint(new XYZ(0, 0, l.ProjectElevation)).Z;
                var same = freeTheirs.Where(t => Math.Abs(t.Value - z) * FeetToMm <= rule.ToleranceMm && !renamed.ContainsValue(t.Key)).ToList();
                var mineSame = _levels.Where(x => !theirs.ContainsKey(x.Name) && Math.Abs(toShared.OfPoint(new XYZ(0, 0, x.ProjectElevation)).Z - z) * FeetToMm <= rule.ToleranceMm).ToList();
                if (same.Count == 1 && mineSame.Count == 1) renamed[l.Name] = same[0].Key;
            }
            Rule nameRule = _cfg.Rules.FirstOrDefault(r => !r.IsControl && string.Equals(r.Object, "livelli", StringComparison.OrdinalIgnoreCase)
                && r.Fields.Any(f => string.Equals(f, "Nome", StringComparison.OrdinalIgnoreCase) || string.Equals(f, "Name", StringComparison.OrdinalIgnoreCase)) && r.Regex != null);
            foreach (Level l in _levels)
            {
                rr.Checked++;
                double z = toShared.OfPoint(new XYZ(0, 0, l.ProjectElevation)).Z;
                double other;
                string refName;
                if (renamed.TryGetValue(l.Name, out refName))
                {
                    bool mineOk = nameRule != null && SafeMatch(nameRule.Regex, l.Name).Success, refOk = nameRule != null && SafeMatch(nameRule.Regex, refName).Success;
                    string msg = mineOk && !refOk
                        ? L.F("stesso livello (stessa quota) in {0} con nome «{1}»: va corretto il nome in {0}, giusto quello del file {2}", RefName(rule), refName, _info.RoleText)
                        : refOk && !mineOk
                        ? L.F("stesso livello (stessa quota) in {0} con nome «{1}»: va corretto il nome in questo modello", RefName(rule), refName)
                        : L.F("stesso livello (stessa quota) in {0} con nome «{1}»: nomi diversi", RefName(rule), refName);
                    rr.Issues.Add(ControlIssue(rule, error, L.T("Nome"), l.Name, msg, l));
                    continue;
                }
                if (!theirs.TryGetValue(l.Name, out other))
                {
                    rr.Issues.Add(ControlIssue(rule, error, L.T("Nome"), l.Name, L.F("livello non presente in {0}", RefName(rule)), l));
                    continue;
                }
                double d = Math.Abs(z - other) * FeetToMm;
                rr.Issues.Add(OkRow(rule, _info.FileName, _info.RoleText, L.T("Quota"), (z * 0.3048).ToString("F3", CultureInfo.InvariantCulture) + " m",
                    L.F("{0}: in {1} {2} m", l.Name, RefName(rule), (other * 0.3048).ToString("F3", CultureInfo.InvariantCulture)), l));
                if (d > rule.ToleranceMm)
                    rr.Issues.Add(ControlIssue(rule, error, L.T("Quota"), (z * 0.3048).ToString("F3", CultureInfo.InvariantCulture) + " m",
                        L.F("in {0} la quota è {1} m: scarto {2:F1} mm", RefName(rule), (other * 0.3048).ToString("F3", CultureInfo.InvariantCulture), d), l));
            }
            var mine = new HashSet<string>(_levels.Select(l => l.Name), StringComparer.Ordinal);
            foreach (var kv in theirs.Where(x => !mine.Contains(x.Key) && !renamed.ContainsValue(x.Key)))
                rr.Issues.Add(ControlIssue(rule, error, L.T("Nome"), kv.Key, L.F("livello di {0} mancante in questo modello", RefName(rule))));
        }

        private void CheckCopyMonitor(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            foreach (Level l in _levels)
            {
                rr.Checked++;
                bool monitored = false;
                try { monitored = l.IsMonitoringLinkElement(); } catch { }
                if (!monitored)
                    rr.Issues.Add(ControlIssue(rule, error, L.T("Nome"), l.Name, L.F("livello non controllato (copy/monitor) da un collegamento {0}", RefName(rule)), l));
                else
                    rr.Issues.Add(OkRow(rule, _info.FileName, _info.RoleText, L.T("Nome"), l.Name, L.T("controllato con copy/monitor"), l));
            }
        }

        private static string RefName(Rule rule)
        {
            return rule.Reference.Length > 0 ? rule.Reference : "URS";
        }

        // ================================================================== descrizioni

        private Issue MakeIssue(Rule rule, Target t, bool error, IssueKind kind, string field, string value, string message)
        {
            return new Issue
            {
                Rule = rule.Name, Error = error, Kind = kind, ElementId = t.Id, ShowId = t.ShowId, Category = t.Category,
                FamilyType = t.FamilyType, Field = L.T(field ?? ""), Value = value ?? "", Message = message
            };
        }

        /// <summary>Nome della fonte della coerenza nella lingua dell'interfaccia (nel file è sempre in italiano).</summary>
        private static string SourceText(string source)
        {
            switch (source)
            {
                case "livello": return L.T("livello");
                case "nome": return L.T("nome");
                case "nome tipo": return L.T("nome del tipo");
                case "nome famiglia": return L.T("nome della famiglia");
                case "type mark": return "Type Mark";
                case "locale": return L.T("locale");
                case "file": return L.T("nome del file");
                default: return source;
            }
        }

        private Issue MakeOk(Rule rule, Target t, string field, string value)
        {
            Issue i = MakeIssue(rule, t, false, IssueKind.Controllo, field, value, L.T("conforme"));
            i.Ok = true;
            return i;
        }

        /// <summary>
        /// Toglie le righe OK di ciò che ha anche un'anomalia (stesso file, elemento e campo): resta verde solo
        /// quello che ha passato tutti i controlli della regola.
        /// </summary>
        private static void DropFailedOk(RuleResult rr)
        {
            var failed = new HashSet<string>(rr.Issues.Where(i => !i.Ok).Select(OkKey), StringComparer.Ordinal);
            if (failed.Count == 0) return;
            rr.Issues.RemoveAll(i => i.Ok && failed.Contains(OkKey(i)));
        }

        private static string OkKey(Issue i)
        {
            return i.File + "|" + i.ElementId.ToString(CultureInfo.InvariantCulture) + "|" + i.Field;
        }

        private static string CatName(Element e)
        {
            try { return e.Category != null ? e.Category.Name : ""; } catch { return ""; }
        }

        private static string FamType(ElementType t)
        {
            if (t == null) return "";
            try
            {
                var fs = t as FamilySymbol;
                string fam = fs != null && fs.Family != null ? fs.Family.Name : t.FamilyName;
                return string.IsNullOrEmpty(fam) ? t.Name : fam + " : " + t.Name;
            }
            catch { return t.Name ?? ""; }
        }

        private static string RoomName(Room r)
        {
            try
            {
                Parameter p = r.get_Parameter(BuiltInParameter.ROOM_NAME);
                return p != null ? p.AsString() ?? "" : r.Name ?? "";
            }
            catch { return ""; }
        }
    }
}

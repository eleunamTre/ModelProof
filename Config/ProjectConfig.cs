using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ModelProof
{
    /// <summary>Errore nella descrizione di un formato o di un segnaposto.</summary>
    internal sealed class ConfigException : Exception
    {
        public ConfigException(string message) : base(message) { }
    }

    /// <summary>Segnaposto {NOME}: descrizione scritta nel file e modello (regex) ricavato.</summary>
    internal sealed class Placeholder
    {
        public string Name;
        public string Description;
        public string Comment = "";   // commento della riga in [SEGNAPOSTO], es. «spessore in cm, es. 5, 30, 2,5»
        public int Line;
        public string Pattern;   // null finché non è compilato
        public string Error;
    }

    /// <summary>Elenco di codici (sezione con sole righe, es. MATERIALI).</summary>
    internal sealed class CodeList
    {
        public string Name;
        public int Line;
        public List<ConfigRow> Rows;
        /// <summary>Colonne usate come codice dai segnaposto (1 = prima); per il controllo dei doppioni.</summary>
        public int KeyColumns = 1;
        /// <summary>Usato da almeno un segnaposto: solo allora i codici ripetuti contano.</summary>
        public bool Referenced;

        public IEnumerable<string> Codes(int column)
        {
            foreach (ConfigRow r in Rows)
            {
                string c = r.Cell(column - 1);
                if (c.Length > 0) yield return c;
            }
        }
    }

    /// <summary>Parte del formato che deve coincidere con un'altra fonte (riga «coerenza»).</summary>
    internal sealed class Coherence
    {
        public string Group;           // parte del valore controllato, es. CAT
        public string Source;          // nome, nome tipo, nome famiglia, type mark, livello, locale, file (null se testo fisso)
        public string SourceGroup;     // parte della fonte, es. CAT
        public string Literal;         // testo fisso atteso (se Source è null)
        public bool Warning;           // «(avviso)»: segnalato come avviso anche se la regola è un errore
        public string WarnIfGroup;     // «(avviso se PARTE = "testo")»: avviso solo quando quella parte vale il testo
        public string WarnIfValue;

        public override string ToString()
        {
            return Group + " = " + (Source == null ? "\"" + Literal + "\"" : Source + "." + SourceGroup) +
                (Warning ? " (avviso)" : WarnIfGroup != null ? " (avviso se " + WarnIfGroup + " = \"" + WarnIfValue + "\")" : "");
        }
    }

    /// <summary>Formato atteso solo come avviso per un campo (riga «formato_avviso»).</summary>
    internal sealed class WarnFormat
    {
        public string Field;
        public string Format;
        public Regex Regex;
    }

    /// <summary>Regola [REGOLA nome]: controllo già pronto («controllo») o controllo di campi («oggetto» + «campo»).</summary>
    internal sealed class Rule
    {
        public string Name;
        public int Line;
        public ConfigSection Section;
        public string Chapter;         // «sezione» del report (raggruppa le regole); se manca, il nome della regola
        public List<string> Models = new List<string>();
        public string Control;         // controllo già pronto (minuscolo), null se è una regola di campi
        public string Object;          // oggetto (minuscolo), null se è un controllo già pronto
        public List<string> Fields = new List<string>();
        public string Format;          // testo del formato, vuoto = basta che sia compilato
        public Regex Regex;            // formato compilato (null se non c'è o non è valido)
        public Regex LooseRegex;       // stesso formato con gli elenchi sostituiti dalla sola forma dei codici (null se non ha elenchi)
        public List<ListSlot> LooseLists = new List<ListSlot>();   // elenchi del formato largo: gruppo «__L0», «__L1»…
        public string Severity;        // errore | avviso
        public List<string> TestYes = new List<string>();
        public List<string> TestNo = new List<string>();
        public List<Coherence> Coherence = new List<Coherence>();
        public string EqualTo;         // parametro che deve avere lo stesso valore
        public string NumberGroup;     // parte numerata (es. N)
        public List<string> NumberBy = new List<string>();   // parti che formano il gruppo della numerazione
        public string Duplicates = "no";                     // errore | avviso | no
        public string Gaps = "no";
        public string Absent = "errore";                     // parametro assente: errore | avviso | ignora
        public List<WarnFormat> WarnFormats = new List<WarnFormat>();
        public List<WarnFormat> WarnIfMatch = new List<WarnFormat>();   // «avviso_se»: valori che rispettano il formato ma vanno segnalati
        public List<string> EmptyValues = new List<string>();
        public List<string> ValidValues = new List<string>();
        public string Reference;       // modello di riferimento (es. URS)
        public string ListName = "";   // elenco usato da un controllo pronto («elenco = NOME»)
        public bool OnlyCoherence;     // «solo_coerenza = si»: la regola segnala solo la coerenza (formato, vuoti e numerazione li segnala un'altra regola)
        public double ToleranceMm = 1;
        public double ToleranceDeg = 0.001;

        public bool IsControl { get { return Control != null; } }
        public bool AppliesTo(string role) { return role != null && Models.Contains(role); }
        public string Get(string key) { return Section.Get(key); }
        public string Get(string key, string fallback) { return Section.Get(key, fallback); }
    }

    /// <summary>Elenco usato in un formato: nel formato largo il codice letto finisce nel gruppo «__L» + indice.</summary>
    internal sealed class ListSlot
    {
        public string List;
        public HashSet<string> Codes;
    }

    /// <summary>Abaco da creare nel modello ([ABACO nome]).</summary>
    internal sealed class ScheduleSpec
    {
        public string Name;
        public int Line;
        public string Kind = "multicategoria";    // multicategoria | computo materiali | categoria
        public string Category = "";              // nome inglese della categoria (tipo = categoria)
        public List<string> Fields = new List<string>();   // nomi dei campi; «PREFISSO*» = tutti i campi che iniziano così
        public List<ScheduleSort> Sorts = new List<ScheduleSort>();
        public bool Itemize = true;               // una riga per ogni istanza
        public bool GrandTotal;
        public bool Overwrite = true;             // sostituisce l'abaco con lo stesso nome
    }

    internal sealed class ScheduleSort
    {
        public string Field;
        public bool Header, Footer, Blank, Descending;
    }

    /// <summary>Riga della sezione [CHECKLIST]: dove va l'esito delle regole.</summary>
    internal sealed class ChecklistLink
    {
        public string Row;             // es. 6.4
        public string Title;
        public List<string> Rules = new List<string>();
        /// <summary>Regola → aspetto tra parentesi, es. «coordinate (nord reale)»: la voce vale solo per quel campo.</summary>
        public Dictionary<string, string> Aspects = new Dictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        public string Part;            // -, mancanti, formato
        public List<string> Models = new List<string>();
        public List<string> Refs = new List<string>();   // rimandi «Vedasi punto …»
        public int Line;
    }

    /// <summary>
    /// Configurazione del progetto letta dal file di testo: segnaposto, elenchi, regole, collegamento alla checklist.
    /// Load controlla anche il file e raccoglie errori e avvisi in Issues.
    /// </summary>
    internal sealed class ProjectConfig
    {
        public static readonly string[] Roles = { "URS", "ARC", "IMP" };
        private static readonly string[] NonListSections = { "PROGETTO", "MODELLI", "SEGNAPOSTO", "CHECKLIST", "ESCLUSIONI" };

        public ConfigFile File;
        public readonly Dictionary<string, Placeholder> Placeholders = new Dictionary<string, Placeholder>(StringComparer.Ordinal);
        public readonly Dictionary<string, CodeList> Lists = new Dictionary<string, CodeList>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Rule> Rules = new List<Rule>();
        public readonly List<ChecklistLink> Checklist = new List<ChecklistLink>();
        public readonly List<string> Exclusions = new List<string>();
        public double PartialThreshold = 20;

        public List<ConfigIssue> Issues { get { return File.Issues; } }
        public int ErrorCount { get { return Issues.Count(i => i.Level == IssueLevel.Errore); } }
        public int WarningCount { get { return Issues.Count(i => i.Level == IssueLevel.Avviso); } }

        public Rule FindRule(string name)
        {
            foreach (Rule r in Rules)
                if (string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) return r;
            return null;
        }

        private void Add(IssueLevel level, int line, string where, string message)
        {
            File.Issues.Add(new ConfigIssue { Level = level, Line = line, Where = where, Message = message });
        }

        // ================================================================== lettura

        public static ProjectConfig Load(string path)
        {
            return Build(ConfigFile.Load(path));
        }

        public static ProjectConfig Build(ConfigFile file)
        {
            var c = new ProjectConfig { File = file };
            c.ReadLists();
            c.ReadPlaceholders();
            c.ReadRules();
            c.ReadChecklist();
            c.ReadExclusions();
            c.ReadSchedules();
            c.CheckModels();
            c.CheckDuplicates();
            return c;
        }

        private void ReadLists()
        {
            foreach (ConfigSection s in File.Sections)
            {
                if (s.IsRule || s.IsSchedule || NonListSections.Any(n => string.Equals(n, s.Name, StringComparison.OrdinalIgnoreCase))) continue;
                if (s.Rows.Count == 0)
                {
                    Add(IssueLevel.Avviso, s.Line, "[" + s.Name + "]", L.T("sezione sconosciuta o elenco vuoto"));
                    continue;
                }
                if (Lists.ContainsKey(s.Name))
                {
                    Add(IssueLevel.Errore, s.Line, "[" + s.Name + "]", L.T("elenco ripetuto: vale solo il primo"));
                    continue;
                }
                Lists[s.Name] = new CodeList { Name = s.Name, Line = s.Line, Rows = s.Rows };
            }
        }

        private void ReadPlaceholders()
        {
            ConfigSection s = File.Find("SEGNAPOSTO");
            if (s == null)
            {
                Add(IssueLevel.Errore, 0, "[SEGNAPOSTO]", L.T("sezione mancante"));
                return;
            }
            foreach (ConfigEntry e in s.Entries)
            {
                if (Placeholders.ContainsKey(e.Key))
                {
                    Add(IssueLevel.Errore, e.Line, "[SEGNAPOSTO]", L.F("segnaposto {0} definito due volte", e.Key));
                    continue;
                }
                Placeholders[e.Key] = new Placeholder { Name = e.Key, Description = e.Value, Line = e.Line, Comment = e.Comment ?? "" };
            }
            foreach (Placeholder p in Placeholders.Values)
            {
                try { CompilePlaceholder(p.Name, new HashSet<string>(StringComparer.Ordinal)); }
                catch (ConfigException ex)
                {
                    p.Error = ex.Message;
                    Add(IssueLevel.Errore, p.Line, "{" + p.Name + "}", ex.Message);
                }
            }
            foreach (Placeholder p in Placeholders.Values)
                if (p.Pattern != null) Log.Debug("Configurazione", "{" + p.Name + "} = " + p.Pattern);
        }

        /// <summary>Controlli già pronti nel plugin (valore di «controllo»).</summary>
        public static readonly string[] Controls =
        {
            "nome file", "stesso edificio", "coordinate", "livelli uguali al riferimento", "copy monitor livelli",
            "parametri condivisi", "codice categoria", "funzione ammessa", "categoria ammessa", "funzione muri", "classe ifc", "sistema ifc", "generici e in place", "abachi per categoria", "coerenza nomi", "sistemi impiantistici", "locali che sbordano"
        };

        /// <summary>Controlli pronti che leggono un elenco del file (chiave «elenco»).</summary>
        public static readonly string[] ControlsWithList = { "parametri condivisi", "codice categoria", "funzione ammessa", "categoria ammessa", "classe ifc", "sistema ifc" };

        /// <summary>Oggetti controllabili con le regole di campi (valore di «oggetto»).</summary>
        public static readonly string[] Objects =
        {
            "livelli", "tipi di sistema", "famiglie caricabili", "tipi caricabili", "tipi", "istanze", "locali",
            "materiali", "tipi di sistema impiantistico"
        };

        /// <summary>Fonti ammesse nella coerenza.</summary>
        public static readonly string[] Sources = { "nome", "nome tipo", "nome famiglia", "type mark", "livello", "locale", "file" };

        private static readonly Regex RxCoherence = new Regex("^(\\w+)\\s*=\\s*(?:\"([^\"]*)\"|([^.]+?)\\.(\\w+))\\s*(?:\\(avviso(?:\\s+se\\s+(\\w+)\\s*=\\s*\"([^\"]*)\")?\\))?$", RegexOptions.CultureInvariant);
        private static readonly Regex RxNumbering = new Regex(@"^(\w+)(?:\s+per\s+(.+))?$", RegexOptions.CultureInvariant);

        private void ReadRules()
        {
            foreach (ConfigSection s in File.Sections)
            {
                if (!s.IsRule) continue;
                string where = s.RuleName;
                if (FindRule(where) != null)
                {
                    Add(IssueLevel.Errore, s.Line, where, L.T("regola con lo stesso nome di un'altra"));
                    continue;
                }
                var r = new Rule { Name = where, Line = s.Line, Section = s };
                r.Models = SplitList(s.Get("modelli"), ',');
                r.Chapter = s.Get("sezione").Trim();
                if (r.Chapter.Length == 0) r.Chapter = r.Name;
                string control = s.Get("controllo").Trim().ToLowerInvariant();
                string obj = s.Get("oggetto").Trim().ToLowerInvariant();
                r.Control = control.Length > 0 ? control : null;
                r.Object = obj.Length > 0 ? obj : null;
                r.Fields = SplitList(s.Get("campo"), ';');
                r.Format = s.Get("formato");
                r.Severity = s.Get("gravita").ToLowerInvariant();
                r.TestYes = SplitList(s.Get("prova_si"), ';');
                r.TestNo = SplitList(s.Get("prova_no"), ';');
                r.EqualTo = s.Get("uguale_a").Trim();
                if (r.EqualTo.Length == 0) r.EqualTo = null;
                r.Reference = s.Get("riferimento").Trim();
                r.Duplicates = s.Get("doppioni", "no").Trim().ToLowerInvariant();
                r.Gaps = s.Get("salti", "no").Trim().ToLowerInvariant();
                r.Absent = s.Get("se_assente", "errore").Trim().ToLowerInvariant();
                if (r.Absent != "errore" && r.Absent != "avviso" && r.Absent != "ignora")
                    Add(IssueLevel.Errore, s.Find("se_assente").Line, where, L.T("«se_assente» deve essere errore, avviso o ignora"));
                foreach (string v in SplitList(s.Get("valori_vuoti"), ';')) r.EmptyValues.Add(Unquote(v));
                foreach (string v in SplitList(s.Get("valori_validi"), ';')) r.ValidValues.Add(Unquote(v));
                r.ToleranceMm = ReadNumber(s, "tolleranza_mm", r.ToleranceMm, where);
                r.ToleranceDeg = ReadNumber(s, "tolleranza_gradi", r.ToleranceDeg, where);
                r.ListName = s.Get("elenco").Trim();
                r.OnlyCoherence = s.Get("solo_coerenza").Trim().ToLowerInvariant().StartsWith("s");
                if (r.ListName.Length > 0)
                {
                    CodeList used;
                    if (!Lists.TryGetValue(r.ListName, out used))
                        Add(IssueLevel.Errore, s.Find("elenco").Line, where, L.F("elenco [{0}] non trovato", r.ListName));
                    else
                    {
                        used.Referenced = true;
                        // codice ripetuto = stessa chiave: per gli elenchi di funzioni la chiave è codice + funzione
                        int kc;
                        if (int.TryParse(s.Get("colonna_funzione", r.Control == "funzione ammessa" ? "2" : "0").Trim(), out kc))
                            used.KeyColumns = Math.Max(used.KeyColumns, kc);
                    }
                }
                else if (r.Control != null && ControlsWithList.Contains(r.Control))
                    Add(IssueLevel.Errore, s.Line, where, L.F("il controllo «{0}» ha bisogno di «elenco = NOME»", r.Control));
                Rules.Add(r);

                if (r.Models.Count == 0) Add(IssueLevel.Errore, s.Line, where, L.T("manca «modelli»"));
                foreach (string m in r.Models)
                    if (!Roles.Contains(m)) Add(IssueLevel.Errore, s.Line, where, L.F("modello «{0}» sconosciuto (ammessi: URS, ARC, IMP)", m));
                if (r.Severity != "errore" && r.Severity != "avviso")
                    Add(IssueLevel.Errore, s.Line, where, L.T("«gravita» deve essere «errore» o «avviso»"));
                if (r.Control == null && r.Object == null)
                    Add(IssueLevel.Errore, s.Line, where, L.T("serve «controllo» oppure «oggetto»"));
                else if (r.Control != null && r.Object != null)
                    Add(IssueLevel.Errore, s.Line, where, L.T("«controllo» e «oggetto» insieme: va scelto uno dei due"));
                else if (r.Control != null && !Controls.Contains(r.Control))
                    Add(IssueLevel.Errore, s.Find("controllo").Line, where, L.F("controllo «{0}» sconosciuto (ammessi: {1})", r.Control, string.Join(", ", Controls)));
                else if (r.Object != null && !Objects.Contains(r.Object))
                    Add(IssueLevel.Errore, s.Find("oggetto").Line, where, L.F("oggetto «{0}» sconosciuto (ammessi: {1})", r.Object, string.Join(", ", Objects)));
                if (r.Object != null && r.Fields.Count == 0)
                    Add(IssueLevel.Errore, s.Line, where, L.T("manca «campo»"));
                foreach (string k in new[] { r.Duplicates, r.Gaps })
                    if (k != "errore" && k != "avviso" && k != "no")
                        Add(IssueLevel.Errore, s.Line, where, L.T("«doppioni» e «salti» devono essere errore, avviso o no"));

                if (r.Format.Length > 0)
                {
                    try
                    {
                        string pattern = CompileFormat(r.Format, new HashSet<string>(StringComparer.Ordinal));
                        r.Regex = new Regex("^" + pattern + "$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                        Log.Debug("Configurazione", where + ": ^" + pattern + "$");
                        CompileLoose(r);
                    }
                    catch (ConfigException ex) { Add(IssueLevel.Errore, s.Find("formato").Line, where, ex.Message); }
                    catch (ArgumentException ex) { Add(IssueLevel.Errore, s.Find("formato").Line, where, L.F("formato non valido: {0}", ex.Message)); }
                }
                else if (r.TestYes.Count > 0 || r.TestNo.Count > 0)
                    Add(IssueLevel.Avviso, s.Line, where, L.T("ci sono esempi di prova ma la regola non ha un formato"));

                if (r.Regex != null)
                {
                    try
                    {
                        foreach (string v in r.TestYes)
                            if (!r.Regex.IsMatch(v)) Add(IssueLevel.Errore, s.Find("prova_si").Line, where, L.F("l'esempio «{0}» dovrebbe essere giusto ma non rispetta il formato", v));
                        foreach (string v in r.TestNo)
                            if (r.Regex.IsMatch(v)) Add(IssueLevel.Errore, s.Find("prova_no").Line, where, L.F("l'esempio «{0}» dovrebbe essere sbagliato ma rispetta il formato", v));
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        Add(IssueLevel.Errore, s.Line, where, L.T("formato troppo complesso: la prova degli esempi non finisce"));
                    }
                }

                // formato solo come avviso, per singoli campi
                ConfigEntry wf = s.Find("formato_avviso");
                if (wf != null)
                    foreach (string item in SplitList(wf.Value, ';'))
                    {
                        int colon = item.IndexOf(':');
                        if (colon <= 0)
                        {
                            Add(IssueLevel.Errore, wf.Line, where, L.F("«formato_avviso»: manca «campo:» in «{0}»", item));
                            continue;
                        }
                        var w = new WarnFormat { Field = item.Substring(0, colon).Trim(), Format = item.Substring(colon + 1).Trim() };
                        if (!r.Fields.Any(f => string.Equals(f, w.Field, StringComparison.OrdinalIgnoreCase)))
                            Add(IssueLevel.Errore, wf.Line, where, L.F("«formato_avviso»: «{0}» non è tra i campi della regola", w.Field));
                        try
                        {
                            w.Regex = new Regex("^" + CompileFormat(w.Format, new HashSet<string>(StringComparer.Ordinal)) + "$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                            r.WarnFormats.Add(w);
                        }
                        catch (ConfigException ex) { Add(IssueLevel.Errore, wf.Line, where, ex.Message); }
                        catch (ArgumentException ex) { Add(IssueLevel.Errore, wf.Line, where, L.F("formato non valido: {0}", ex.Message)); }
                    }

                // valori nella forma indicata: avviso anche se rispettano il formato (es. nome di famiglia solo «CAT.fn»)
                ConfigEntry ws = s.Find("avviso_se");
                if (ws != null)
                    foreach (string item in SplitList(ws.Value, ';'))
                    {
                        int colon = item.IndexOf(':');
                        if (colon <= 0)
                        {
                            Add(IssueLevel.Errore, ws.Line, where, L.F("«avviso_se»: manca «campo:» in «{0}»", item));
                            continue;
                        }
                        var w = new WarnFormat { Field = item.Substring(0, colon).Trim(), Format = item.Substring(colon + 1).Trim() };
                        if (!r.Fields.Any(f => string.Equals(f, w.Field, StringComparison.OrdinalIgnoreCase)))
                            Add(IssueLevel.Errore, ws.Line, where, L.F("«avviso_se»: «{0}» non è tra i campi della regola", w.Field));
                        try
                        {
                            w.Regex = new Regex("^" + CompileFormat(w.Format, new HashSet<string>(StringComparer.Ordinal)) + "$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                            r.WarnIfMatch.Add(w);
                        }
                        catch (ConfigException ex) { Add(IssueLevel.Errore, ws.Line, where, ex.Message); }
                        catch (ArgumentException ex) { Add(IssueLevel.Errore, ws.Line, where, L.F("formato non valido: {0}", ex.Message)); }
                    }
            }
            if (Rules.Count == 0) Add(IssueLevel.Avviso, 0, null, L.T("nessuna regola [REGOLA …] nel file"));

            // seconda passata: coerenza e numerazione rimandano ad altre regole
            foreach (Rule r in Rules) ReadCoherence(r);
        }

        private void ReadCoherence(Rule r)
        {
            string where = r.Name;
            ConfigEntry ce = r.Section.Find("coerenza");
            if (ce != null)
                foreach (string clause in SplitList(ce.Value, ';'))
                {
                    Match m = RxCoherence.Match(clause);
                    if (!m.Success)
                    {
                        Add(IssueLevel.Errore, ce.Line, where, L.F("coerenza «{0}» non riconosciuta: si scrive PARTE = fonte.PARTE oppure PARTE = \"testo\"", clause));
                        continue;
                    }
                    var c = new Coherence { Group = m.Groups[1].Value };
                    if (m.Groups[5].Success) { c.WarnIfGroup = m.Groups[5].Value; c.WarnIfValue = m.Groups[6].Value; }
                    else c.Warning = clause.TrimEnd().EndsWith("(avviso)", StringComparison.Ordinal);
                    if (c.WarnIfGroup != null && r.Regex != null && !HasGroup(r.Regex, c.WarnIfGroup))
                        Add(IssueLevel.Errore, ce.Line, where, L.F("coerenza: il formato non ha la parte {{{0}}}", c.WarnIfGroup));
                    if (m.Groups[2].Success) c.Literal = m.Groups[2].Value;
                    else
                    {
                        c.Source = m.Groups[3].Value.Trim().ToLowerInvariant();
                        c.SourceGroup = m.Groups[4].Value;
                    }
                    r.Coherence.Add(c);
                    if (r.Regex != null && !HasGroup(r.Regex, c.Group))
                        Add(IssueLevel.Errore, ce.Line, where, L.F("coerenza: il formato non ha la parte {{{0}}}", c.Group));
                    if (c.Source == null) continue;
                    if (!Sources.Contains(c.Source))
                    {
                        Add(IssueLevel.Errore, ce.Line, where, L.F("coerenza: fonte «{0}» sconosciuta (ammesse: {1})", c.Source, string.Join(", ", Sources)));
                        continue;
                    }
                    if (c.Source == "file")
                    {
                        if (c.SourceGroup != "EDIF") Add(IssueLevel.Errore, ce.Line, where, L.T("coerenza: dal nome file si legge solo EDIF"));
                        continue;
                    }
                    List<Rule> parsers = ParsersFor(c.Source, r.Object);
                    if (parsers.Count == 0)
                        Add(IssueLevel.Errore, ce.Line, where, L.F("coerenza: nessuna regola con formato legge «{0}»", c.Source));
                    else if (!parsers.Any(p => HasGroup(p.Regex, c.SourceGroup)))
                        Add(IssueLevel.Errore, ce.Line, where, L.F("coerenza: il formato di «{0}» non ha la parte {{{1}}}", c.Source, c.SourceGroup));
                }

            ConfigEntry ne = r.Section.Find("numerazione");
            if (ne != null && ne.Value.Length > 0)
            {
                Match m = RxNumbering.Match(ne.Value.Trim());
                if (!m.Success) Add(IssueLevel.Errore, ne.Line, where, L.T("numerazione: si scrive PARTE per PARTE PARTE…"));
                else
                {
                    r.NumberGroup = m.Groups[1].Value;
                    if (m.Groups[2].Success)
                        foreach (string g in m.Groups[2].Value.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries)) r.NumberBy.Add(g);
                    if (r.Regex == null) Add(IssueLevel.Errore, ne.Line, where, L.T("numerazione senza formato"));
                    else
                        foreach (string g in new[] { r.NumberGroup }.Concat(r.NumberBy))
                            if (!HasGroup(r.Regex, g)) Add(IssueLevel.Errore, ne.Line, where, L.F("numerazione: il formato non ha la parte {{{0}}}", g));
                }
            }
            else if (r.Duplicates != "no" || r.Gaps != "no")
                Add(IssueLevel.Avviso, r.Line, where, L.T("«doppioni» o «salti» senza «numerazione»: ignorati"));
        }

        /// <summary>
        /// Regole che leggono una fonte di coerenza, secondo l'oggetto controllato: per «nome» di un tipo il nome della
        /// famiglia (caricabili) o del tipo (sistema); per i materiali il nome del materiale.
        /// </summary>
        public List<Rule> ParsersFor(string source, string targetObject)
        {
            var list = new List<Rule>();
            switch (source)
            {
                case "nome":
                    if (targetObject == "materiali") AddParser(list, "materiali", "Nome");
                    else { AddParser(list, "famiglie caricabili", "Nome famiglia"); AddParser(list, "tipi di sistema", "Nome tipo"); }
                    break;
                case "nome tipo":
                    AddParser(list, "tipi caricabili", "Nome tipo"); AddParser(list, "tipi di sistema", "Nome tipo");
                    break;
                case "nome famiglia":
                    AddParser(list, "famiglie caricabili", "Nome famiglia");
                    break;
                case "type mark":
                    AddParser(list, "tipi", "Type Mark");
                    break;
                case "livello":
                    AddParser(list, "livelli", "Nome");
                    break;
                case "locale":
                    // locale che contiene l'elemento: si legge con le regole con formato sui locali
                    foreach (Rule r in Rules)
                        if (r.Object == "locali" && r.Regex != null && r.Fields.Count > 0) list.Add(r);
                    break;
            }
            return list;
        }

        /// <summary>Prima regola con formato per quell'oggetto e quel campo (null se non c'è).</summary>
        public Rule FindParser(string obj, string field)
        {
            foreach (Rule r in Rules)
                if (r.Object == obj && r.Regex != null && r.Fields.Count > 0 && string.Equals(r.Fields[0], field, StringComparison.OrdinalIgnoreCase))
                    return r;
            return null;
        }

        private void AddParser(List<Rule> list, string obj, string field)
        {
            Rule r = FindParser(obj, field);
            if (r != null) list.Add(r);
        }

        private static bool HasGroup(Regex rx, string group)
        {
            return rx != null && rx.GroupNumberFromName(group) >= 0;
        }

        private double ReadNumber(ConfigSection s, string key, double fallback, string where)
        {
            ConfigEntry e = s.Find(key);
            if (e == null) return fallback;
            double v;
            if (double.TryParse(e.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0) return v;
            Add(IssueLevel.Errore, e.Line, where, L.F("«{0}» deve essere un numero", key));
            return fallback;
        }

        private static string Unquote(string v)
        {
            v = v.Trim();
            return v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"' ? v.Substring(1, v.Length - 2) : v;
        }

        private void ReadChecklist()
        {
            ConfigSection s = File.Find("CHECKLIST");
            if (s == null)
            {
                Add(IssueLevel.Avviso, 0, "[CHECKLIST]", L.T("sezione mancante: la checklist non verrà compilata"));
                return;
            }
            string t = s.Get("soglia_parziale", "20");
            double v;
            if (double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0 && v <= 100) PartialThreshold = v;
            else Add(IssueLevel.Errore, s.Line, "[CHECKLIST]", L.T("«soglia_parziale» deve essere un numero tra 0 e 100"));

            foreach (ConfigRow row in s.Rows)
            {
                var link = new ChecklistLink
                {
                    Row = row.Cell(0),
                    Title = row.Cell(1),
                    Part = row.Cell(3).Length == 0 ? "-" : row.Cell(3).ToLowerInvariant(),
                    Line = row.Line
                };
                string where = L.F("checklist {0}", link.Row);
                foreach (string name in SplitList(row.Cell(2), ';'))
                {
                    if (name == "-") continue;
                    string clean = StripParenthesis(name);
                    link.Rules.Add(clean);
                    int p = name.IndexOf('(');
                    if (p > 0) link.Aspects[clean] = name.Substring(p + 1).Trim().TrimEnd(')').Trim();
                    if (FindRule(clean) == null) Add(IssueLevel.Errore, row.Line, where, L.F("regola «{0}» non trovata", clean));
                }
                // la stessa voce può avere più righe (es. una per i parametri «mancanti», una per un altro controllo); ripetuta
                // è solo se una regola c'è già nella stessa voce con la stessa parte
                if (Checklist.Any(c => c.Row == link.Row && c.Part == link.Part
                        && c.Rules.Intersect(link.Rules, StringComparer.CurrentCultureIgnoreCase).Any()))
                    Add(IssueLevel.Errore, row.Line, where, L.T("riga della checklist ripetuta"));
                if (link.Part != "-" && link.Part != "mancanti" && link.Part != "formato")
                    Add(IssueLevel.Errore, row.Line, where, L.T("la colonna «parte» deve essere -, mancanti o formato"));
                string models = row.Cell(4);
                if (models.Length > 0 && models != "-" && !string.Equals(models, "tutti", StringComparison.OrdinalIgnoreCase))
                    foreach (string m in SplitList(models, ','))
                    {
                        link.Models.Add(m);
                        if (!Roles.Contains(m)) Add(IssueLevel.Errore, row.Line, where, L.F("modello «{0}» sconosciuto (ammessi: URS, ARC, IMP)", m));
                    }
                string refs = row.Cell(5);
                if (refs.Length > 0 && refs != "-") link.Refs = SplitList(refs, ',');
                if (link.Rules.Count == 0 && link.Refs.Count == 0)
                    Add(IssueLevel.Avviso, row.Line, where, L.T("né regole né rimandi: la riga resterà vuota"));
                Checklist.Add(link);
            }
            foreach (ChecklistLink link in Checklist)
                foreach (string r in link.Refs)
                    if (!Checklist.Any(c => c.Row == r))
                        Add(IssueLevel.Errore, link.Line, L.F("checklist {0}", link.Row), L.F("rimando a «{0}», che non è nella sezione", r));
        }

        /// <summary>Abachi da creare nel modello (sezioni [ABACO nome]).</summary>
        public readonly List<ScheduleSpec> Schedules = new List<ScheduleSpec>();

        private static readonly Regex RxSort = new Regex(@"^(.+?)\s*(?:\((.*)\))?$", RegexOptions.CultureInvariant);

        private void ReadSchedules()
        {
            foreach (ConfigSection s in File.Sections)
            {
                if (!s.IsSchedule) continue;
                string where = "[" + s.Name + "]";
                var a = new ScheduleSpec { Name = s.ScheduleName, Line = s.Line };
                if (a.Name.Length == 0) { Add(IssueLevel.Errore, s.Line, where, L.T("manca il nome dell'abaco")); continue; }
                if (Schedules.Any(x => string.Equals(x.Name, a.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    Add(IssueLevel.Errore, s.Line, where, L.T("abaco con lo stesso nome di un altro"));
                    continue;
                }
                a.Kind = s.Get("tipo", "multicategoria").Trim().ToLowerInvariant();
                if (a.Kind != "multicategoria" && a.Kind != "computo materiali" && a.Kind != "categoria")
                    Add(IssueLevel.Errore, s.Line, where, L.T("«tipo» deve essere multicategoria, computo materiali o categoria"));
                a.Category = s.Get("categoria").Trim();
                if (a.Kind == "categoria" && a.Category.Length == 0)
                    Add(IssueLevel.Errore, s.Line, where, L.T("con «tipo = categoria» serve «categoria» (nome inglese, es. Rooms)"));
                a.Fields = SplitList(s.Get("campi"), ';');
                if (a.Fields.Count == 0) Add(IssueLevel.Errore, s.Line, where, L.T("manca «campi»"));
                foreach (string item in SplitList(s.Get("ordina"), ';'))
                {
                    Match m = RxSort.Match(item);
                    var o = new ScheduleSort { Field = m.Groups[1].Value.Trim() };
                    foreach (string opt in SplitList(m.Groups[2].Value, ','))
                    {
                        string k = opt.ToLowerInvariant();
                        if (k == "intestazione") o.Header = true;
                        else if (k == "piede") o.Footer = true;
                        else if (k == "riga vuota") o.Blank = true;
                        else if (k == "decrescente") o.Descending = true;
                        else Add(IssueLevel.Errore, s.Find("ordina").Line, where, L.F("opzione di ordinamento «{0}» sconosciuta (ammesse: intestazione, piede, riga vuota, decrescente)", opt));
                    }
                    if (!a.Fields.Any(f => string.Equals(f, o.Field, StringComparison.OrdinalIgnoreCase)))
                        Add(IssueLevel.Errore, s.Find("ordina").Line, where, L.F("si ordina per «{0}», che non è tra i campi", o.Field));
                    a.Sorts.Add(o);
                }
                a.Itemize = YesNo(s, "dettaglio", true, where);
                a.GrandTotal = YesNo(s, "totale", false, where);
                a.Overwrite = YesNo(s, "sovrascrivi", true, where);
                Schedules.Add(a);
            }
        }

        private bool YesNo(ConfigSection s, string key, bool fallback, string where)
        {
            string v = s.Get(key).Trim().ToLowerInvariant();
            if (v.Length == 0) return fallback;
            if (v == "si" || v == "sì") return true;
            if (v == "no") return false;
            Add(IssueLevel.Errore, s.Find(key).Line, where, L.F("«{0}» deve essere si o no", key));
            return fallback;
        }

        private void ReadExclusions()
        {
            ConfigSection s = File.Find("ESCLUSIONI");
            if (s == null) return;
            foreach (ConfigRow r in s.Rows) if (r.Cell(0).Length > 0) Exclusions.Add(r.Cell(0));
        }

        private void CheckModels()
        {
            ConfigSection s = File.Find("MODELLI");
            if (s == null)
            {
                Add(IssueLevel.Errore, 0, "[MODELLI]", L.T("sezione mancante"));
                return;
            }
            foreach (string key in new[] { "campo_edificio", "campo_ruolo" })
            {
                int n;
                ConfigEntry e = s.Find(key);
                if (e == null) Add(IssueLevel.Errore, s.Line, "[MODELLI]", L.F("manca «{0}»", key));
                else if (!int.TryParse(e.Value, out n) || n < 1) Add(IssueLevel.Errore, e.Line, "[MODELLI]", L.F("«{0}» deve essere un numero di campo (1 = primo)", key));
            }
            foreach (string role in Roles)
                if (s.Get(role + ".codice").Length == 0) Add(IssueLevel.Errore, s.Line, "[MODELLI]", L.F("manca «{0}.codice»", role));
        }

        private void CheckDuplicates()
        {
            foreach (CodeList list in Lists.Values)
            {
                if (!list.Referenced) continue;
                var seen = new Dictionary<string, int>(StringComparer.Ordinal);
                var dup = new List<string>();
                foreach (ConfigRow r in list.Rows)
                {
                    var key = new StringBuilder();
                    for (int c = 0; c < list.KeyColumns; c++) key.Append(c > 0 ? "." : "").Append(r.Cell(c));
                    string k = key.ToString();
                    if (k.Replace(".", "").Length == 0) continue;
                    if (seen.ContainsKey(k)) { if (!dup.Contains(k)) dup.Add(k); }
                    else seen[k] = r.Line;
                }
                if (dup.Count > 0)
                    Add(IssueLevel.Avviso, list.Line, "[" + list.Name + "]", L.F("codici ripetuti: {0}", string.Join(", ", dup)));
            }
        }

        // ================================================================== segnaposto e formati

        // Formato «largo»: ogni elenco diventa la sola forma dei suoi codici (lettere/cifre e lunghezza), dentro un gruppo
        // «__L» + indice. Un valore che non rispetta il formato ma rispetta quello largo ha la struttura giusta e un
        // codice che non è nell'elenco del file: va segnalato a parte (codice sbagliato o elenco da completare).
        private List<ListSlot> _loose;

        private void CompileLoose(Rule r)
        {
            _loose = new List<ListSlot>();
            try
            {
                string pattern = CompileFormat(r.Format, new HashSet<string>(StringComparer.Ordinal));
                if (_loose.Count == 0) return;
                r.LooseRegex = new Regex("^" + pattern + "$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                r.LooseLists = _loose;
            }
            catch (Exception ex) when (ex is ConfigException || ex is ArgumentException)
            {
                Log.Debug("Configurazione", r.Name + ": formato largo non disponibile (" + ex.Message + ")");
            }
            finally { _loose = null; }
        }

        /// <summary>Forma dei codici: classi di caratteri e lunghezze; i codici con altri caratteri restano tali e quali.</summary>
        private static string CodeShape(List<string> codes)
        {
            var alnum = codes.Where(c => c.All(ch => (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))).ToList();
            var parts = new List<string>();
            if (alnum.Count > 0)
            {
                var cls = new StringBuilder("[");
                if (alnum.Any(c => c.Any(ch => ch >= 'A' && ch <= 'Z'))) cls.Append("A-Z");
                if (alnum.Any(c => c.Any(ch => ch >= 'a' && ch <= 'z'))) cls.Append("a-z");
                if (alnum.Any(c => c.Any(ch => ch >= '0' && ch <= '9'))) cls.Append("0-9");
                int min = alnum.Min(c => c.Length), max = alnum.Max(c => c.Length);
                parts.Add(cls.Append(']').ToString() + (min == max ? (min == 1 ? "" : "{" + min + "}") : "{" + min + "," + max + "}"));
            }
            foreach (string c in codes.Except(alnum)) parts.Add(Regex.Escape(c));
            return "(?:" + string.Join("|", parts) + ")";
        }

        /// <summary>Modello (regex senza ancore) del segnaposto, compilato una volta sola.</summary>
        public string CompilePlaceholder(string name, HashSet<string> stack)
        {
            Placeholder p;
            if (!Placeholders.TryGetValue(name, out p)) throw new ConfigException(L.F("segnaposto {{{0}}} non definito in [SEGNAPOSTO]", name));
            if (p.Pattern != null && _loose == null) return p.Pattern;
            if (p.Error != null) throw new ConfigException(L.F("segnaposto {{{0}}} non valido", name));
            if (!stack.Add(name)) throw new ConfigException(L.F("il segnaposto {{{0}}} rimanda a se stesso", name));
            try
            {
                string pattern = CompileDescription(p.Description, stack);
                new Regex(pattern, RegexOptions.CultureInvariant);   // verifica
                if (_loose == null) p.Pattern = pattern;
                return pattern;
            }
            catch (ArgumentException ex)
            {
                throw new ConfigException(L.F("modello non valido: {0}", ex.Message));
            }
            finally { stack.Remove(name); }
        }

        /// <summary>
        /// Formato con segnaposto: {NOME} = segnaposto (diventa un gruppo con quel nome), [ … ] = parte facoltativa,
        /// tutto il resto è testo fisso. Più formati ammessi si uniscono con « oppure » (es. il formato completo oppure
        /// una forma ridotta per un caso particolare).
        /// </summary>
        public string CompileFormat(string format, HashSet<string> stack)
        {
            List<string> alts = SplitOutsideQuotes(format, " oppure ");
            if (alts.Count > 1)
                return "(?:" + string.Join("|", alts.Select(a => CompileFormat(a.Trim(), stack))) + ")";
            var sb = new StringBuilder();
            int depth = 0;
            for (int i = 0; i < format.Length; i++)
            {
                char c = format[i];
                if (c == '{')
                {
                    int j = format.IndexOf('}', i + 1);
                    if (j < 0) throw new ConfigException(L.T("parentesi { senza }"));
                    string name = format.Substring(i + 1, j - i - 1).Trim();
                    string inner = CompilePlaceholder(name, stack);
                    sb.Append(IsGroupName(name) ? "(?<" + name + ">" + inner + ")" : "(?:" + inner + ")");
                    i = j;
                }
                else if (c == '}') throw new ConfigException(L.T("parentesi } senza {"));
                else if (c == '[') { sb.Append("(?:"); depth++; }
                else if (c == ']')
                {
                    if (depth == 0) throw new ConfigException(L.T("parentesi ] senza ["));
                    sb.Append(")?");
                    depth--;
                }
                else sb.Append(Regex.Escape(c.ToString()));
            }
            if (depth != 0) throw new ConfigException(L.T("parentesi [ senza ]"));
            return sb.ToString();
        }

        private static readonly Regex RxList = new Regex(@"^elenco\s+(\S+)(?:\s+colonna\s+(\d+))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RxCount = new Regex(@"^(\d+)\s+(cifre|cifra|lettere maiuscole|lettera maiuscola|lettere minuscole|lettera minuscola|lettere|lettera|caratteri|carattere)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RxChars = new Regex(@"^(\d+)\s+caratter[ei]\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RxFields = new Regex("^campi separati da \"(.)\"$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RxText = new Regex("^testo libero(?:\\s+senza\\s+(.+))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RxQuoted = new Regex("^\"(.*)\"$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Descrizione di un segnaposto (vedi l'intestazione del file di configurazione):
        ///   regex: …                            modello scritto direttamente
        ///   {A}_{B}                             composizione di altri segnaposto
        ///   elenco NOME [colonna N]             uno dei codici dell'elenco (colonna 1 se non indicata)
        ///   3 cifre / 2 lettere maiuscole / 2 lettere minuscole / 2 lettere / 2 caratteri
        ///   1 carattere: cifra o X              caratteri ammessi: cifra, lettera maiuscola, lettera minuscola, lettera, o un carattere
        ///   numero progressivo                  1, 2, 3 … (senza zeri iniziali)
        ///   campi separati da "_"               uno o più campi non vuoti separati da quel carattere
        ///   testo libero [senza "." ","]        qualsiasi testo non vuoto, eventualmente senza quei caratteri
        ///   "_"                                 testo fisso
        /// Le alternative si uniscono con « oppure ».
        /// </summary>
        private string CompileDescription(string description, HashSet<string> stack)
        {
            string d = description.Trim();
            if (d.Length == 0) throw new ConfigException(L.T("descrizione vuota"));
            if (d.StartsWith("regex:", StringComparison.OrdinalIgnoreCase)) return d.Substring(6).Trim();
            List<string> alts = SplitOutsideQuotes(d, " oppure ");
            if (alts.Count > 1)
            {
                var parts = new List<string>();
                foreach (string a in alts) parts.Add(CompileAtom(a.Trim(), stack));
                return "(?:" + string.Join("|", parts) + ")";
            }
            return CompileAtom(d, stack);
        }

        private string CompileAtom(string a, HashSet<string> stack)
        {
            Match m = RxQuoted.Match(a);
            if (m.Success)
            {
                if (m.Groups[1].Value.Length == 0) throw new ConfigException(L.T("testo fisso vuoto"));
                return Regex.Escape(m.Groups[1].Value);
            }

            if (a.IndexOf('{') >= 0) return CompileFormat(a, stack);

            m = RxList.Match(a);
            if (m.Success)
            {
                string name = m.Groups[1].Value;
                int column = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 1;
                CodeList list;
                if (!Lists.TryGetValue(name, out list)) throw new ConfigException(L.F("elenco [{0}] non trovato", name));
                if (column < 1) throw new ConfigException(L.T("la colonna parte da 1"));
                list.KeyColumns = Math.Max(list.KeyColumns, column);
                list.Referenced = true;
                List<string> codes = list.Codes(column).Distinct(StringComparer.Ordinal).OrderByDescending(c => c.Length).ToList();
                if (codes.Count == 0) throw new ConfigException(L.F("l'elenco [{0}] non ha codici nella colonna {1}", name, column));
                if (_loose != null)
                {
                    _loose.Add(new ListSlot { List = name, Codes = new HashSet<string>(codes, StringComparer.Ordinal) });
                    return "(?<__L" + (_loose.Count - 1) + ">" + CodeShape(codes) + ")";
                }
                return "(?:" + string.Join("|", codes.Select(c => Regex.Escape(c))) + ")";
            }

            m = RxCount.Match(a);
            if (m.Success)
            {
                string cls;
                string what = m.Groups[2].Value.ToLowerInvariant();
                if (what.StartsWith("cifr")) cls = "[0-9]";
                else if (what.EndsWith("maiuscole") || what.EndsWith("maiuscola")) cls = "[A-Z]";
                else if (what.EndsWith("minuscole") || what.EndsWith("minuscola")) cls = "[a-z]";
                else if (what.StartsWith("letter")) cls = "[A-Za-z]";
                else cls = "[^\\r\\n]";
                return cls + Count(m.Groups[1].Value);
            }

            m = RxChars.Match(a);
            if (m.Success)
            {
                var cls = new StringBuilder("[");
                foreach (string item in Regex.Split(m.Groups[2].Value, @"\s+o\s+|\s*,\s*"))
                {
                    string it = item.Trim();
                    string low = it.ToLowerInvariant();
                    Match q = RxQuoted.Match(it);
                    if (q.Success) it = q.Groups[1].Value;
                    if (low == "cifra" || low == "cifre") cls.Append("0-9");
                    else if (low == "lettera maiuscola" || low == "lettere maiuscole") cls.Append("A-Z");
                    else if (low == "lettera minuscola" || low == "lettere minuscole") cls.Append("a-z");
                    else if (low == "lettera" || low == "lettere") cls.Append("A-Za-z");
                    else if (it.Length == 1) cls.Append(EscapeClass(it[0]));
                    else throw new ConfigException(L.F("carattere ammesso non riconosciuto: «{0}»", item.Trim()));
                }
                return cls.Append(']').ToString() + Count(m.Groups[1].Value);
            }

            if (string.Equals(a, "numero progressivo", StringComparison.OrdinalIgnoreCase)) return "[1-9][0-9]*";

            m = RxFields.Match(a);
            if (m.Success)
            {
                string sep = Regex.Escape(m.Groups[1].Value);
                string not = "[^" + EscapeClass(m.Groups[1].Value[0]) + "]+";
                return not + "(?:" + sep + not + ")*";
            }

            m = RxText.Match(a);
            if (m.Success)
            {
                if (!m.Groups[1].Success) return ".+";
                var cls = new StringBuilder("[^");
                foreach (Match q in Regex.Matches(m.Groups[1].Value, "\"(.)\""))
                    cls.Append(EscapeClass(q.Groups[1].Value[0]));
                if (cls.Length == 2) throw new ConfigException(L.T("dopo «senza» vanno i caratteri tra virgolette, es. senza \".\""));
                return cls.Append("]+").ToString();
            }

            throw new ConfigException(L.F("descrizione non riconosciuta: «{0}»", a));
        }

        private static string Count(string n)
        {
            int k = int.Parse(n, CultureInfo.InvariantCulture);
            if (k < 1) throw new ConfigException(L.T("il numero di caratteri deve essere almeno 1"));
            return k == 1 ? "" : "{" + k + "}";
        }

        private static string EscapeClass(char c)
        {
            return c == '\\' || c == ']' || c == '[' || c == '^' || c == '-' ? "\\" + c : c.ToString();
        }

        private static bool IsGroupName(string name)
        {
            if (name.Length == 0 || char.IsDigit(name[0])) return false;
            foreach (char c in name) if (!(char.IsLetterOrDigit(c) || c == '_')) return false;
            return true;
        }

        // ================================================================== utilità

        /// <summary>Divide per il separatore, togliendo spazi e voci vuote.</summary>
        public static List<string> SplitList(string text, char sep)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (string s in text.Replace("\n", " ").Split(sep))
            {
                string t = s.Trim();
                if (t.Length > 0) list.Add(t);
            }
            return list;
        }

        private static List<string> SplitOutsideQuotes(string text, string sep)
        {
            var parts = new List<string>();
            bool quoted = false;
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '"') quoted = !quoted;
                else if (!quoted && string.CompareOrdinal(text, i, sep, 0, sep.Length) == 0)
                {
                    parts.Add(text.Substring(start, i - start));
                    start = i + sep.Length;
                    i = start - 1;
                }
            }
            parts.Add(text.Substring(start));
            return parts;
        }

        private static string StripParenthesis(string name)
        {
            int p = name.IndexOf('(');
            return (p > 0 ? name.Substring(0, p) : name).Trim();
        }

        /// <summary>
        /// Per un valore che non rispetta il formato: se la struttura è giusta e mancano solo codici dagli elenchi,
        /// i messaggi ««XX» non è nell'elenco NOME»; altrimenti null (struttura sbagliata).
        /// </summary>
        public static List<string> Unlisted(Rule rule, string value)
        {
            if (rule.LooseRegex == null) return null;
            Match m;
            try { m = rule.LooseRegex.Match(value ?? ""); }
            catch (RegexMatchTimeoutException) { return null; }
            if (!m.Success) return null;
            var msgs = new List<string>();
            for (int k = 0; k < rule.LooseLists.Count; k++)
            {
                Group g = m.Groups["__L" + k];
                if (!g.Success) continue;
                foreach (Capture cap in g.Captures)
                {
                    if (rule.LooseLists[k].Codes.Contains(cap.Value)) continue;
                    string msg = L.F("«{0}» non è nell'elenco {1}", cap.Value, rule.LooseLists[k].List);
                    if (!msgs.Contains(msg)) msgs.Add(msg);
                }
            }
            return msgs.Count > 0 ? msgs : null;
        }

        /// <summary>
        /// Perché un valore non rispetta un formato: si confrontano le parti del formato una alla volta (i segnaposto
        /// composti, es. {LIV} = {EDIF}_{ZONA}_{PIANO}, si aprono nelle loro parti) e si dice la prima che non va, con il
        /// suo testo e cosa ammette, es. «la parte {PIANO} è «X»: ammesso 1 carattere: cifra o A». Null se non si riesce
        /// a dirlo (formati con parti facoltative o non scomponibili).
        /// </summary>
        public string Diagnose(string format, string value)
        {
            try
            {
                if (string.IsNullOrEmpty(format) || value == null) return null;
                // più formati ammessi: si spiega rispetto al primo (quello completo)
                List<string> alts = SplitOutsideQuotes(format, " oppure ");
                if (alts.Count > 1) format = alts[0].Trim();
                string expanded = Expand(format, 0);
                if (expanded == null) return null;
                // parti facoltative [ … ] (non annidate): si provano tutte le combinazioni (con e senza) e si tiene la
                // spiegazione della combinazione che arriva più avanti nel valore
                if (expanded.IndexOf('[') >= 0)
                {
                    List<string> variants = OptionalVariants(expanded);
                    if (variants == null) return null;
                    string best = null; int bestAt = -1;
                    foreach (string v in variants)
                    {
                        int at;
                        string d = DiagnoseExpanded(v, value, out at);
                        if (d != null && at > bestAt) { best = d; bestAt = at; }
                    }
                    return best;
                }
                string bySep = DiagnoseSeparated(expanded, value);
                if (bySep != null) return bySep;
                int ignored;
                return DiagnoseExpanded(expanded, value, out ignored);
            }
            catch { return null; }
        }

        /// <summary>Formato con le parti facoltative [ … ] messe e tolte, in tutte le combinazioni (al massimo 16). Null se annidate.</summary>
        private static List<string> OptionalVariants(string expanded)
        {
            var res = new List<string> { "" };
            int i = 0;
            while (i < expanded.Length)
            {
                int open = expanded.IndexOf('[', i);
                if (open < 0) { for (int k = 0; k < res.Count; k++) res[k] += expanded.Substring(i); break; }
                int close = expanded.IndexOf(']', open + 1);
                if (close < 0 || expanded.IndexOf('[', open + 1, close - open - 1) >= 0) return null;
                string before = expanded.Substring(i, open - i), inner = expanded.Substring(open + 1, close - open - 1);
                var next = new List<string>();
                foreach (string r in res) { next.Add(r + before + inner); next.Add(r + before); }
                res = next;
                if (res.Count > 16) return null;
                i = close + 1;
            }
            return res;
        }

        /// <summary>Spiegazione per un formato senza parti facoltative; <paramref name="reached"/> = fin dove il valore torna.</summary>
        private string DiagnoseExpanded(string expanded, string value, out int reached)
        {
            reached = 0;
            try
            {
                var tokens = new List<string>();
                var lit = new StringBuilder();
                for (int i = 0; i < expanded.Length; i++)
                {
                    if (expanded[i] == '{')
                    {
                        int j = expanded.IndexOf('}', i + 1);
                        if (j < 0) return null;
                        if (lit.Length > 0) { tokens.Add(lit.ToString()); lit.Clear(); }
                        tokens.Add(expanded.Substring(i, j - i + 1));
                        i = j;
                    }
                    else lit.Append(expanded[i]);
                }
                if (lit.Length > 0) tokens.Add(lit.ToString());

                var prefix = new StringBuilder("^");
                int matched = 0;
                int prevStart = -1; string prevName = null, prevPiece = null;   // ultimo segnaposto riconosciuto
                for (int k = 0; k < tokens.Count; k++)
                {
                    string tk = tokens[k];
                    bool ph = tk.StartsWith("{", StringComparison.Ordinal);
                    string name = ph ? tk.Substring(1, tk.Length - 2).Trim() : null;
                    string piece = ph ? "(?:" + CompilePlaceholder(name, new HashSet<string>(StringComparer.Ordinal)) + ")" : Regex.Escape(tk);
                    Match m = new Regex(prefix + piece, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(300)).Match(value);
                    if (!m.Success)
                    {
                        reached = matched;
                        string done = value.Substring(0, matched), rest = value.Substring(matched);
                        if (!ph)
                        {
                            // il segnaposto prima ha preso solo l'inizio della sua parte (es. {fn} di 2 caratteri in «14e»):
                            // è quella parte che non va, non il separatore che manca
                            if (prevName != null && prevStart >= 0)
                            {
                                string from = value.Substring(prevStart);
                                int sep = from.IndexOf(tk, StringComparison.Ordinal);
                                string seg = sep >= 0 ? from.Substring(0, sep) : from;
                                if (seg.Length > 0 && !new Regex("^" + prevPiece + "$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(300)).IsMatch(seg))
                                {
                                    reached = prevStart;
                                    Placeholder pp;
                                    string pwhat = "";
                                    if (Placeholders.TryGetValue(prevName, out pp))
                                        pwhat = Readable(pp);
                                    return L.F("la parte {0} è «{1}»: ammesso {2}", "{" + prevName + "}", seg, pwhat);
                                }
                            }
                            // il valore finisce qui e dopo il separatore c'è una parte: manca quella parte (es. lo spessore)
                            if (rest.Length == 0 && done.Length > 0 && k + 1 < tokens.Count && tokens[k + 1].StartsWith("{", StringComparison.Ordinal))
                            {
                                string nn = tokens[k + 1].Substring(1, tokens[k + 1].Length - 2).Trim();
                                Placeholder np;
                                string nwhat = "";
                                if (Placeholders.TryGetValue(nn, out np))
                                    nwhat = Readable(np);
                                reached = matched;
                                return L.F("manca la parte {0} ({1})", "{" + nn + "}", nwhat);
                            }
                            return done.Length > 0 ? L.F("dopo «{0}» manca «{1}»", done, tk) : L.F("manca «{0}» all'inizio", tk);
                        }
                        string part = rest;
                        if (k + 1 < tokens.Count && !tokens[k + 1].StartsWith("{", StringComparison.Ordinal))
                        {
                            int at = rest.IndexOf(tokens[k + 1], StringComparison.Ordinal);
                            if (at >= 0) part = rest.Substring(0, at);
                        }
                        Placeholder p;
                        // cosa ammette: la descrizione, o il commento della riga se la descrizione è un'espressione regolare
                        string what = "";
                        if (Placeholders.TryGetValue(name, out p))
                            what = Readable(p);
                        return part.Length == 0
                            ? L.F("manca la parte {0} ({1})", "{" + name + "}", what)
                            : L.F("la parte {0} è «{1}»: ammesso {2}", "{" + name + "}", part, what);
                    }
                    if (ph) { prevStart = matched; prevName = name; prevPiece = piece; }
                    else prevName = null;
                    prefix.Append(piece);
                    matched = m.Length;
                }
                reached = matched;
                if (matched < value.Length && prevName != null && prevStart >= 0)
                {
                    // l'ultimo segnaposto ha preso solo l'inizio del resto: è lui che non va (es. «14e» per {fn} di 2 caratteri)
                    string seg = value.Substring(prevStart);
                    Placeholder pp;
                    string pwhat = "";
                    if (Placeholders.TryGetValue(prevName, out pp))
                        pwhat = Readable(pp);
                    if (seg.IndexOfAny(new[] { '_', '.', '-', ' ' }) < 0)
                        return L.F("la parte {0} è «{1}»: ammesso {2}", "{" + prevName + "}", seg, pwhat);
                }
                if (matched < value.Length)
                {
                    // fin dove torna: con un segnaposto alla fine, il suo inizio (forse è lui che non va: a parità vince la
                    // combinazione che spiega la parte)
                    if (prevName != null && prevStart >= 0) reached = prevStart;
                    return L.F("testo in più alla fine: «{0}»", value.Substring(matched));
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Formati fatti solo di parti separate dallo stesso carattere (es. {A}.{B}.{C}.{D}): si controlla ogni parte per
        /// conto suo e si dicono tutti i problemi, separati da «; » (es. «la parte {B} è «__»: …; manca la parte {D} (…)»).
        /// Null se il formato non è di questo tipo o se così non si trova niente.
        /// </summary>
        private string DiagnoseSeparated(string expanded, string value)
        {
            var names = new List<string>();
            string sep = null;
            int i = 0;
            while (i < expanded.Length)
            {
                if (expanded[i] != '{') return null;
                int j = expanded.IndexOf('}', i + 1);
                if (j < 0) return null;
                names.Add(expanded.Substring(i + 1, j - i - 1).Trim());
                i = j + 1;
                if (i >= expanded.Length) break;
                int next = expanded.IndexOf('{', i);
                if (next < 0) return null;
                string lit = expanded.Substring(i, next - i);
                if (lit.Length != 1 || (sep != null && lit != sep)) return null;
                sep = lit;
                i = next;
            }
            if (sep == null || names.Count < 2) return null;
            string[] parts = value.Split(sep[0]);
            var probs = new List<string>();
            for (int k = 0; k < names.Count; k++)
            {
                Placeholder p;
                string what = Placeholders.TryGetValue(names[k], out p) ? Readable(p) : "";
                if (k >= parts.Length || parts[k].Length == 0) { probs.Add(L.F("manca la parte {0} ({1})", "{" + names[k] + "}", what)); continue; }
                string piece = CompilePlaceholder(names[k], new HashSet<string>(StringComparer.Ordinal));
                if (piece == null) return null;
                if (!new Regex("^(?:" + piece + ")$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(300)).IsMatch(parts[k]))
                    probs.Add(L.F("la parte {0} è «{1}»: ammesso {2}", "{" + names[k] + "}", parts[k], what));
            }
            if (parts.Length > names.Count)
                probs.Add(L.F("testo in più alla fine: «{0}»", sep + string.Join(sep, parts.Skip(names.Count))));
            return probs.Count > 0 ? string.Join("; ", probs) : null;
        }

        /// <summary>Cosa ammette un segnaposto, detto a parole: il commento se la descrizione è un'espressione regolare;
        /// «elenco X» → «un codice dell'elenco X».</summary>
        private static string Readable(Placeholder p)
        {
            string d = p.Description.StartsWith("regex:", StringComparison.OrdinalIgnoreCase) && p.Comment.Length > 0 ? p.Comment : p.Description;
            return Regex.Replace(d, @"\belenco (\w+)", m => L.F("un codice dell'elenco {0}", m.Groups[1].Value));
        }

        /// <summary>Formato con i segnaposto composti (solo altri segnaposto e testo fisso) sostituiti dalle loro parti.</summary>
        private string Expand(string format, int depth)
        {
            if (depth > 6) return null;
            var sb = new StringBuilder();
            for (int i = 0; i < format.Length; i++)
            {
                if (format[i] != '{') { sb.Append(format[i]); continue; }
                int j = format.IndexOf('}', i + 1);
                if (j < 0) return null;
                string name = format.Substring(i + 1, j - i - 1).Trim();
                Placeholder p;
                string d = Placeholders.TryGetValue(name, out p) ? (p.Description ?? "").Trim() : "";
                bool composite = d.IndexOf('{') >= 0 && d.IndexOf(" oppure ", StringComparison.OrdinalIgnoreCase) < 0
                    && !d.StartsWith("regex:", StringComparison.OrdinalIgnoreCase) && d.IndexOf('"') < 0 && d.IndexOf('[') < 0;
                if (composite)
                {
                    string inner = Expand(d, depth + 1);
                    if (inner == null) return null;
                    sb.Append(inner);
                }
                else sb.Append('{').Append(name).Append('}');
                i = j;
            }
            return sb.ToString();
        }

        /// <summary>Prova un valore con una regola: esito e parti riconosciute (per la finestra di prova).</summary>
        public static string Explain(Rule rule, string value)
        {
            if (rule == null || rule.Regex == null) return L.T("La regola non ha un formato da provare.");
            value = value ?? "";
            Match m;
            try { m = rule.Regex.Match(value ?? ""); }
            catch (RegexMatchTimeoutException) { return L.T("Prova interrotta: il formato è troppo complesso per questo valore."); }
            if (!m.Success)
            {
                List<string> unlisted = Unlisted(rule, value);
                return unlisted != null
                    ? L.F("Struttura giusta, ma {0}", string.Join("; ", unlisted))
                    : L.F("NON rispetta il formato {0}", rule.Format);
            }
            var parts = new List<string>();
            foreach (string g in rule.Regex.GetGroupNames())
            {
                if (char.IsDigit(g[0]) || g.StartsWith("__L", StringComparison.Ordinal)) continue;
                Group grp = m.Groups[g];
                if (grp.Success) parts.Add(g + " = " + grp.Value);
            }
            return L.T("Rispetta il formato.") + (parts.Count > 0 ? "  " + string.Join("   ", parts) : "");
        }
    }
}

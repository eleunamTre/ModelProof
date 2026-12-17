using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace ModelProof
{
    /// <summary>Pezzo di testo di una cella con formattazione (apice per i numeri delle note).</summary>
    internal sealed class TextRun
    {
        public string Text = "";
        public bool Superscript;
        public XElement RawProps;   // formattazione originale di un pezzo già presente nella cella (si conserva)
        public string Color = "";   // colore del testo scelto per l'annotazione («RRGGBB»; vuoto = normale)
        public bool Generated;      // pezzo composto dal plugin (non testo già presente nella cella)
        public bool Uncolor;        // annotazione rimessa a «normale» nel plugin: nell'Excel torna del colore normale
        public bool Bold;           // in grassetto (es. il numero della nota a cui si rimanda: «Vedasi nota 2»)
        public TextRun() { }
        public TextRun(string text, bool sup = false) { Text = text ?? ""; Superscript = sup; }
    }

    /// <summary>Riga della checklist letta dal foglio: ID (es. 8.6) e descrizione.</summary>
    internal sealed class ChecklistItem
    {
        public string Id = "";
        public int Row;
        public string Area = "", Activity = "", Check = "";
        public override string ToString()
        {
            return Id + " – " + string.Join(" – ", new[] { Area, Activity, Check }.Where(x => x.Length > 0));
        }
    }

    /// <summary>
    /// Lettura e scrittura della checklist Excel dell'utente SENZA librerie e senza toccare il resto del file: si
    /// modificano solo le celle richieste del foglio della checklist (testo come «inline string», con la formattazione
    /// dei pezzi già presenti). Il testo scritto a mano nelle celle resta: il plugin aggiunge in coda.
    /// </summary>
    internal sealed class ChecklistXlsx
    {
        private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace PR = "http://schemas.openxmlformats.org/package/2006/relationships";

        public readonly string Path;
        public string SheetName = "";
        private string _sheetPart;
        private XDocument _sheet;
        private List<XElement> _shared = new List<XElement>();   // <si> dei testi condivisi
        public readonly List<ChecklistItem> Items = new List<ChecklistItem>();

        /// <summary>Testo delle celle letto dall'Excel aperto («riga|colonna»): ha la precedenza su quello del file.</summary>
        public Dictionary<string, string> Live;
        /// <summary>Excel aperto: pezzi di testo delle celle dei commenti e delle note con i numeri in apice (se letti).</summary>
        public Dictionary<string, List<TextRun>> LiveRuns;
        /// <summary>Excel aperto: celle di cui apici e colori si sono letti davvero (anche «tutta uguale»).</summary>
        public HashSet<string> LiveReliable;
        /// <summary>Celle cambiate (per scriverle anche nell'Excel aperto).</summary>
        public readonly List<CellChange> Changes = new List<CellChange>();
        /// <summary>Pezzi delle celle com'erano nel file prima delle modifiche («riga|colonna»): apici sicuri anche nell'Excel aperto.</summary>
        public readonly Dictionary<string, List<TextRun>> Original = new Dictionary<string, List<TextRun>>(StringComparer.Ordinal);

        private ChecklistXlsx(string path) { Path = path; }

        /// <summary>Apre il file in sola lettura (va bene anche se è aperto in Excel).</summary>
        public static ChecklistXlsx Read(string path)
        {
            var x = new ChecklistXlsx(path);
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                x.Load(zip);
            return x;
        }

        private static XDocument Part(ZipArchive zip, string name)
        {
            ZipArchiveEntry e = zip.GetEntry(name);
            if (e == null) return null;
            using (Stream s = e.Open()) return XDocument.Load(s, LoadOptions.PreserveWhitespace);
        }

        private void Load(ZipArchive zip)
        {
            XDocument wb = Part(zip, "xl/workbook.xml");
            XDocument rels = Part(zip, "xl/_rels/workbook.xml.rels");
            if (wb == null || rels == null) throw new InvalidDataException(L.T("il file non è un Excel valido"));
            XDocument ss = Part(zip, "xl/sharedStrings.xml");
            if (ss != null) _shared = ss.Root.Elements(S + "si").ToList();

            // foglio: quello che ha «ID» in A2 (la checklist), altrimenti il primo
            var sheets = wb.Root.Element(S + "sheets").Elements(S + "sheet").ToList();
            foreach (XElement sh in sheets)
            {
                string rid = (string)sh.Attribute(R + "id");
                XElement rel = rels.Root.Elements(PR + "Relationship").FirstOrDefault(r => (string)r.Attribute("Id") == rid);
                if (rel == null) continue;
                string target = ((string)rel.Attribute("Target") ?? "").TrimStart('/');
                string part = target.StartsWith("xl/") ? target : "xl/" + target;
                XDocument doc = Part(zip, part);
                if (doc == null) continue;
                bool isChecklist = string.Equals(CellText(doc, "A2").Trim(), "ID", StringComparison.OrdinalIgnoreCase);
                if (_sheet == null || isChecklist)
                {
                    _sheet = doc; _sheetPart = part; SheetName = (string)sh.Attribute("name") ?? "";
                    if (isChecklist) break;
                }
            }
            if (_sheet == null) throw new InvalidDataException(L.T("nessun foglio trovato"));

            foreach (XElement row in Rows())
            {
                int r = (int?)row.Attribute("r") ?? 0;
                if (r < 3) continue;
                string id = Text(Cell(row, "A", r));
                if (id.Trim().Length == 0) continue;
                Items.Add(new ChecklistItem
                {
                    Id = NormId(id), Row = r,
                    Area = Text(Cell(row, "C", r)).Trim(), Activity = Text(Cell(row, "D", r)).Trim(), Check = Text(Cell(row, "E", r)).Trim()
                });
            }
        }

        /// <summary>«8.6», anche se nella cella è un numero (8.6000000001) o ha spazi.</summary>
        public static string NormId(string s)
        {
            s = (s ?? "").Trim();
            double d;
            if (s.Contains('.') && s.Length > 6 && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return Math.Round(d, 3).ToString(CultureInfo.InvariantCulture);
            return s;
        }

        private IEnumerable<XElement> Rows()
        {
            XElement data = _sheet.Root.Element(S + "sheetData");
            return data == null ? Enumerable.Empty<XElement>() : data.Elements(S + "row");
        }

        private static XElement Cell(XElement row, string col, int r)
        {
            string a = col + r.ToString(CultureInfo.InvariantCulture);
            return row.Elements(S + "c").FirstOrDefault(c => (string)c.Attribute("r") == a);
        }

        private string CellText(XDocument doc, string address)
        {
            XElement data = doc.Root.Element(S + "sheetData");
            if (data == null) return "";
            XElement c = data.Descendants(S + "c").FirstOrDefault(x => (string)x.Attribute("r") == address);
            return Text(c);
        }

        /// <summary>Testo di una cella (testo condiviso, in linea, numero).</summary>
        private string Text(XElement c)
        {
            return string.Concat(Runs(c).Select(r => r.Text));
        }

        /// <summary>Pezzi di testo di una cella, con la loro formattazione.</summary>
        private List<TextRun> Runs(XElement c)
        {
            var list = new List<TextRun>();
            if (c == null) return list;
            string t = (string)c.Attribute("t");
            XElement container = null;
            if (t == "s")
            {
                int i;
                if (int.TryParse((string)c.Element(S + "v"), out i) && i >= 0 && i < _shared.Count) container = _shared[i];
            }
            else if (t == "inlineStr") container = c.Element(S + "is");
            else
            {
                string v = (string)c.Element(S + "v");
                if (v != null) list.Add(new TextRun(v));
                return list;
            }
            if (container == null) return list;
            foreach (XElement e in container.Elements())
            {
                if (e.Name == S + "t") list.Add(new TextRun((string)e));
                else if (e.Name == S + "r")
                {
                    var run = new TextRun((string)e.Element(S + "t"));
                    XElement rp = e.Element(S + "rPr");
                    if (rp != null) run.RawProps = new XElement(rp);
                    list.Add(run);
                }
            }
            return list;
        }

        private XElement RowOf(int r)
        {
            return Rows().FirstOrDefault(x => (int?)x.Attribute("r") == r);
        }

        /// <summary>Testo attuale di una cella (per sapere cosa c'è già).</summary>
        public string GetText(int row, string col)
        {
            string live;
            if (Live != null && Live.TryGetValue(row.ToString(CultureInfo.InvariantCulture) + "|" + col, out live)) return live;
            XElement x = RowOf(row);
            return x == null ? "" : Text(Cell(x, col, row));
        }

        /// <summary>Come GetRuns, ma con l'Excel aperto anche i numeri in apice e i colori già nella cella (per l'anteprima).</summary>
        public List<TextRun> GetRunsRich(int row, string col)
        {
            List<TextRun> rich;
            if (Live != null && LiveRuns != null && LiveRuns.TryGetValue(row.ToString(CultureInfo.InvariantCulture) + "|" + col, out rich))
                return rich.Select(r => new TextRun(r.Text, r.Superscript) { Color = r.Color ?? "" }).ToList();
            return GetRuns(row, col);
        }

        public List<TextRun> GetRuns(int row, string col)
        {
            string live;
            if (Live != null && Live.TryGetValue(row.ToString(CultureInfo.InvariantCulture) + "|" + col, out live))
                return live.Length > 0 ? new List<TextRun> { new TextRun(live) } : new List<TextRun>();
            XElement x = RowOf(row);
            return x == null ? new List<TextRun>() : Runs(Cell(x, col, row));
        }

        private static int ColIndex(string address)
        {
            int n = 0;
            foreach (char ch in address)
            {
                if (ch < 'A' || ch > 'Z') break;
                n = n * 26 + (ch - 'A' + 1);
            }
            return n;
        }

        /// <summary>Cella della riga (creata al posto giusto, in ordine di colonna, se non c'è).</summary>
        private XElement EnsureCell(int r, string col)
        {
            XElement data = _sheet.Root.Element(S + "sheetData");
            XElement row = RowOf(r);
            if (row == null)
            {
                row = new XElement(S + "row", new XAttribute("r", r));
                XElement after = data.Elements(S + "row").LastOrDefault(x => ((int?)x.Attribute("r") ?? 0) < r);
                if (after != null) after.AddAfterSelf(row); else data.AddFirst(row);
            }
            string a = col + r.ToString(CultureInfo.InvariantCulture);
            XElement c = Cell(row, col, r);
            if (c != null) return c;
            c = new XElement(S + "c", new XAttribute("r", a));
            int ci = ColIndex(col);
            XElement prev = row.Elements(S + "c").LastOrDefault(x => ColIndex((string)x.Attribute("r") ?? "") < ci);
            if (prev != null) prev.AddAfterSelf(c); else row.AddFirst(c);
            // stile della colonna nelle righe vicine (bordi, a capo, formato data)
            string style = StyleNear(col, r);
            if (style != null) c.SetAttributeValue("s", style);
            return c;
        }

        private string StyleNear(string col, int r)
        {
            foreach (XElement row in Rows().OrderBy(x => Math.Abs(((int?)x.Attribute("r") ?? 0) - r)))
            {
                int rr = (int?)row.Attribute("r") ?? 0;
                if (rr < 3 || rr == r) continue;
                XElement c = Cell(row, col, rr);
                if (c != null && c.Attribute("s") != null) return (string)c.Attribute("s");
            }
            return null;
        }

        /// <summary>Scrive pezzi di testo in una cella (testo in linea, formattazione dei pezzi conservata).</summary>
        public void SetRuns(int r, string col, List<TextRun> runs)
        {
            string key = r.ToString(CultureInfo.InvariantCulture) + "|" + col;
            if (!Original.ContainsKey(key))
            {
                XElement row = RowOf(r);
                Original[key] = row == null ? new List<TextRun>() : Runs(Cell(row, col, r));
            }
            Changes.Add(new CellChange { Row = r, Col = col, Runs = runs.Select(x => new TextRun { Text = x.Text, Superscript = x.Superscript || IsSuperscript(x.RawProps),
                Color = (x.Color ?? "").Length > 0 ? x.Color : ColorOf(x.RawProps), Generated = x.Generated, Uncolor = x.Uncolor,
                Bold = x.Bold || IsBoldProps(x.RawProps) }).ToList() });
            SetRunsXml(r, col, runs);
        }

        /// <summary>Colore esplicito di un pezzo già nella cella («RRGGBB»), vuoto se normale o colore del tema.</summary>
        public static string ColorOf(XElement rPr)
        {
            XElement c = rPr != null ? rPr.Element(S + "color") : null;
            string rgb = c != null ? (string)c.Attribute("rgb") ?? "" : "";
            if (rgb.Length == 8) rgb = rgb.Substring(2);
            return rgb.Length == 6 && rgb != "000000" ? rgb.ToUpperInvariant() : "";
        }

        public static bool IsSuperscriptProps(XElement rPr) { return IsSuperscript(rPr); }

        /// <summary>Pezzo in grassetto («b» senza val, o val diverso da 0/false).</summary>
        public static bool IsBoldProps(XElement rPr)
        {
            XElement b = rPr != null ? rPr.Element(S + "b") : null;
            if (b == null) return false;
            string v = (string)b.Attribute("val") ?? "1";
            return v != "0" && v != "false";
        }

        private static bool IsSuperscript(XElement rPr)
        {
            XElement va = rPr != null ? rPr.Element(S + "vertAlign") : null;
            return va != null && (string)va.Attribute("val") == "superscript";
        }

        private void SetRunsXml(int r, string col, List<TextRun> runs)
        {
            XElement c = EnsureCell(r, col);
            c.Elements().Remove();
            if (runs.All(x => x.Text.Length == 0)) { c.SetAttributeValue("t", null); return; }
            c.SetAttributeValue("t", "inlineStr");
            var isEl = new XElement(S + "is");
            foreach (TextRun run in runs.Where(x => x.Text.Length > 0))
            {
                var rEl = new XElement(S + "r");
                if (run.RawProps != null) rEl.Add(new XElement(run.RawProps));
                else if (run.Superscript)   // numero della nota: in apice e rosso
                    rEl.Add(new XElement(S + "rPr", new XElement(S + "color", new XAttribute("rgb", "FFFF0000")),
                        new XElement(S + "vertAlign", new XAttribute("val", "superscript"))));
                else if ((run.Color ?? "").Length == 6 || run.Bold)   // annotazione colorata (es. provvisoria in rosso) e/o grassetto
                {
                    var pr = new XElement(S + "rPr");
                    if (run.Bold) pr.Add(new XElement(S + "b"));
                    if ((run.Color ?? "").Length == 6) pr.Add(new XElement(S + "color", new XAttribute("rgb", "FF" + run.Color)));
                    rEl.Add(pr);
                }
                var t = new XElement(S + "t", run.Text);
                t.SetAttributeValue(XNamespace.Xml + "space", "preserve");
                rEl.Add(t);
                isEl.Add(rEl);
            }
            c.Add(isEl);
        }

        public void SetText(int r, string col, string text)
        {
            SetRuns(r, col, new List<TextRun> { new TextRun(text) });
        }

        /// <summary>Data come numero di Excel (stile della colonna: formato data delle righe vicine).</summary>
        public void SetDate(int r, string col, DateTime date)
        {
            Changes.Add(new CellChange { Row = r, Col = col, Date = date.Date });
            XElement c = EnsureCell(r, col);
            c.Elements().Remove();
            c.SetAttributeValue("t", null);
            double serial = (date.Date - new DateTime(1899, 12, 30)).TotalDays;
            c.Add(new XElement(S + "v", serial.ToString(CultureInfo.InvariantCulture)));
            // stile con il formato data: quello di un'altra cella della colonna che contiene già una data (le celle
            // vuote hanno spesso lo stile «generale» e la data comparirebbe come numero)
            string dateStyle = DateStyle(col, r);
            if (dateStyle != null) c.SetAttributeValue("s", dateStyle);
            else SetRunsXml(r, col, new List<TextRun> { new TextRun(date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)) });   // nessuna data di esempio: come testo
        }

        private string DateStyle(string col, int r)
        {
            foreach (XElement row in Rows())
            {
                int rr = (int?)row.Attribute("r") ?? 0;
                if (rr < 3 || rr == r) continue;
                XElement c = Cell(row, col, rr);
                if (c == null || c.Attribute("s") == null || (string)c.Attribute("t") != null) continue;
                double v;
                if (double.TryParse((string)c.Element(S + "v"), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 30000 && v < 80000)
                    return (string)c.Attribute("s");
            }
            return null;
        }

        /// <summary>
        /// Salva le modifiche nel file: prima una copia di sicurezza in %LOCALAPPDATA%\ModelProof\checklist\copie, poi
        /// si sostituisce solo la parte del foglio. Se il file è aperto in Excel non si può scrivere: eccezione IOException.
        /// </summary>
        public string Save()
        {
            string backup = Backup();
            using (var fs = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Update))
            {
                ZipArchiveEntry old = zip.GetEntry(_sheetPart);
                if (old != null) old.Delete();
                ZipArchiveEntry e = zip.CreateEntry(_sheetPart, CompressionLevel.Optimal);
                using (Stream s = e.Open())
                using (var w = new StreamWriter(s, new UTF8Encoding(false)))
                    _sheet.Save(w, SaveOptions.DisableFormatting);
            }
            return backup;
        }

        /// <summary>Copia di sicurezza del file (com'è salvato su disco) in %LOCALAPPDATA%\ModelProof\checklist\copie.</summary>
        /// <summary>Cartella delle copie scelta per questa checklist (vuota = quella del plugin).</summary>
        public string BackupDir = "";

        public string Backup() { return BackupFile(Path, BackupDir); }

        /// <summary>Cartella delle copie del plugin (se non se ne sceglie un'altra).</summary>
        public static string BackupFolder { get { return System.IO.Path.Combine(Log.Folder, "checklist", "copie"); } }

        public static string FolderOrDefault(string dir) { return string.IsNullOrWhiteSpace(dir) ? BackupFolder : dir; }

        /// <summary>Copia di un file (Excel o Word) con data e ora nel nome: una per ogni scrittura, mai sovrascritte.</summary>
        public static string BackupFile(string path, string dir)
        {
            dir = FolderOrDefault(dir);
            Directory.CreateDirectory(dir);
            string stem = System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(path) + "_" +
                DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
            string ext = System.IO.Path.GetExtension(path), backup = stem + ext;
            for (int i = 2; File.Exists(backup); i++) backup = stem + "_" + i.ToString(CultureInfo.InvariantCulture) + ext;
            // copia leggendo con condivisione: File.Copy rifiuta un file aperto in Excel (o in Word)
            using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(backup, FileMode.CreateNew, FileAccess.Write))
                src.CopyTo(dst);
            Prune(path, dir);
            return backup;
        }

        /// <summary>
        /// Nome per una copia con un'etichetta (es. «_a_mano»), data e ora: non rientra nel conteggio delle ultime N copie,
        /// quindi non si cancella da sola.
        /// </summary>
        public static string TaggedBackupName(string path, string dir, string tag)
        {
            dir = FolderOrDefault(dir);
            Directory.CreateDirectory(dir);
            string stem = System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(path) + "_" +
                DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + tag);
            string ext = System.IO.Path.GetExtension(path), name = stem + ext;
            for (int i = 2; File.Exists(name); i++) name = stem + "_" + i.ToString(CultureInfo.InvariantCulture) + ext;
            return name;
        }

        /// <summary>Tiene solo le ultime N copie di quel file (impostazione «BackupMax», di base 20; negativo = tutte).</summary>
        private static void Prune(string path, string dir)
        {
            try
            {
                int max = Settings.Current.BackupMax;
                if (max == 0) max = 20;     // non impostato (impostazioni vecchie): 20
                if (max < 0) return;        // negativo = tienile tutte
                var rx = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(System.IO.Path.GetFileNameWithoutExtension(path)) +
                    @"_\d{8}_\d{6}(_\d+)?" + System.Text.RegularExpressions.Regex.Escape(System.IO.Path.GetExtension(path)) + "$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                var mine = new DirectoryInfo(dir).GetFiles()
                    .Where(f => rx.IsMatch(f.Name)).OrderByDescending(f => f.CreationTimeUtc).ThenByDescending(f => f.Name).ToList();
                foreach (FileInfo old in mine.Skip(max)) { try { old.Delete(); } catch { } }
            }
            catch (Exception ex) { Log.Error("Copie di sicurezza", ex); }
        }
    }

    /// <summary>Cella cambiata: testo (con i pezzi in apice) oppure data.</summary>
    internal sealed class CellChange
    {
        public int Row;
        public string Col = "";
        public List<TextRun> Runs;
        public DateTime? Date;
    }
}

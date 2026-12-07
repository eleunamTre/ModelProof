using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ModelProof
{
    /// <summary>
    /// Collegamento a Word ed Excel già aperti (COM, senza riferimenti a Office: chiamate per nome come le macro).
    /// Se il programma non è aperto, o il file non è tra quelli aperti, le funzioni restituiscono null e si lavora sul
    /// file come prima.
    /// </summary>
    internal static class Com
    {
        /// <summary>
        /// Lascia subito Word ed Excel: i riferimenti COM rimasti in memoria si chiudono adesso e non alla chiusura di
        /// Revit (dove potevano tenerlo appeso in background).
        /// </summary>
        public static void Release()
        {
            try { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); GC.WaitForPendingFinalizers(); }
            catch (Exception) { }
        }

        [DllImport("ole32.dll")]
        private static extern int CLSIDFromProgID([MarshalAs(UnmanagedType.LPWStr)] string progId, out Guid clsid);

        [DllImport("oleaut32.dll")]
        private static extern int GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object obj);

        /// <summary>Programma aperto (es. «Excel.Application»), oppure null.</summary>
        public static object Active(string progId)
        {
            try
            {
                Guid g;
                if (CLSIDFromProgID(progId, out g) != 0) return null;
                object o;
                return GetActiveObject(ref g, IntPtr.Zero, out o) == 0 ? o : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// Lingua passata a Excel e Word nelle chiamate: deve essere en-US. Con la lingua «neutra» Excel risponde
        /// 0x80028018 (TYPE_E_INVDATAREAD, «formato vecchio o libreria di tipo non valida»).
        /// </summary>
        private static readonly CultureInfo ComCulture = new CultureInfo("en-US");

        public static object Get(object o, string name, params object[] args)
        {
            // proprietà o metodo (es. «Item» è l'una o l'altro a seconda del programma): si chiede entrambi
            return o.GetType().InvokeMember(name, BindingFlags.GetProperty | BindingFlags.InvokeMethod, null, o, args, ComCulture);
        }

        public static void Set(object o, string name, params object[] args)
        {
            o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, args, ComCulture);
        }

        public static object Call(object o, string name, params object[] args)
        {
            return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, o, args, ComCulture);
        }

        public static int Int(object v) { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }

        [DllImport("ole32.dll")]
        private static extern int GetRunningObjectTable(int reserved, out System.Runtime.InteropServices.ComTypes.IRunningObjectTable rot);

        [DllImport("ole32.dll")]
        private static extern int CreateBindCtx(int reserved, out System.Runtime.InteropServices.ComTypes.IBindCtx ctx);

        /// <summary>
        /// File aperto (cartella di Excel, documento di Word) cercato per percorso tra gli oggetti registrati da Windows:
        /// lo trova in qualunque istanza del programma, anche quando il programma non risulta «attivo».
        /// </summary>
        public static object OpenFile(string path)
        {
            try
            {
                System.Runtime.InteropServices.ComTypes.IRunningObjectTable rot;
                System.Runtime.InteropServices.ComTypes.IBindCtx ctx;
                if (GetRunningObjectTable(0, out rot) != 0 || CreateBindCtx(0, out ctx) != 0) return null;
                System.Runtime.InteropServices.ComTypes.IEnumMoniker en;
                rot.EnumRunning(out en);
                var one = new System.Runtime.InteropServices.ComTypes.IMoniker[1];
                while (en.Next(1, one, IntPtr.Zero) == 0)
                {
                    try
                    {
                        string name;
                        one[0].GetDisplayName(ctx, null, out name);
                        if (string.IsNullOrEmpty(name) || !SamePath(name, path)) continue;
                        object o;
                        rot.GetObject(one[0], out o);
                        if (o != null) return o;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        public static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a ?? ""), Path.GetFullPath(b ?? ""), StringComparison.OrdinalIgnoreCase); }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>Programma occupato (es. Excel con una cella in modifica): messaggio comprensibile.</summary>
        public static bool IsBusy(Exception ex)
        {
            Exception e = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            var ce = e as COMException;
            return ce != null && (ce.ErrorCode == unchecked((int)0x80010001) || ce.ErrorCode == unchecked((int)0x8001010A));
        }
    }

    /// <summary>Word o Excel occupati: il messaggio dice cosa fare.</summary>
    internal sealed class OfficeBusyException : Exception
    {
        public OfficeBusyException(string message) : base(message) { }
    }

    /// <summary>Checklist aperta in Excel: lettura delle celle (anche non salvate) e scrittura delle modifiche.</summary>
    internal static class ExcelLive
    {
        private static readonly string[] Cols = { "K", "L", "M", "N" };

        /// <summary>Cartella di lavoro aperta con quel percorso, oppure null.</summary>
        public static object Workbook(string path)
        {
            object byPath = Com.OpenFile(path);
            if (byPath != null && IsMember(byPath, "Worksheets")) return byPath;
            object app = Com.Active("Excel.Application");
            if (app == null) return null;
            try
            {
                object books = Com.Get(app, "Workbooks");
                int n = Com.Int(Com.Get(books, "Count"));
                for (int i = 1; i <= n; i++)
                {
                    object wb = Com.Get(books, "Item", i);
                    if (Com.SamePath((string)Com.Get(wb, "FullName"), path)) return wb;
                }
            }
            catch (Exception ex)
            {
                if (Com.IsBusy(ex)) throw new OfficeBusyException(L.T("Excel è occupato (una cella in modifica?): premi Invio o Esc in Excel e riprova."));
                Log.Error("Excel aperto", ex);
            }
            return null;
        }

        /// <summary>L'oggetto ha quella proprietà (per distinguere una cartella di Excel da un documento di Word).</summary>
        public static bool IsMember(object o, string name)
        {
            try { Com.Get(o, name); return true; } catch { return false; }
        }

        /// <summary>Numero della nota: in apice e rosso (Color di Excel è BGR: 255 = rosso).</summary>
        private static void NoteNumber(object font)
        {
            Com.Set(font, "Superscript", true);
            Com.Set(font, "Color", 255);
        }

        private static object Sheet(object wb, string name)
        {
            return Com.Get(Com.Get(wb, "Worksheets"), "Item", name);
        }

        /// <summary>
        /// Legge dall'Excel aperto le colonne K–N delle voci (un'unica lettura del blocco) e le mette in x.Live.
        /// false = file non aperto in Excel (x.Live resta null).
        /// </summary>
        public static bool FillLive(ChecklistXlsx x)
        {
            x.Live = null;
            if (x.Items.Count == 0) return false;
            object wb = Workbook(x.Path);
            if (wb == null) return false;
            int first = x.Items.Min(i => i.Row), last = x.Items.Max(i => i.Row);
            object range = Com.Get(Sheet(wb, x.SheetName), "Range", "K" + first + ":N" + last);
            var values = Com.Get(range, "Value2") as object[,];
            if (values == null) return false;
            var live = new Dictionary<string, string>();
            int r0 = values.GetLowerBound(0), c0 = values.GetLowerBound(1);
            foreach (ChecklistItem it in x.Items)
                for (int c = 0; c < Cols.Length; c++)
                {
                    object v = values[r0 + it.Row - first, c0 + c];
                    string t = v == null ? "" : v is double ? ((double)v).ToString(CultureInfo.InvariantCulture) : Convert.ToString(v, CultureInfo.InvariantCulture);
                    live[it.Row.ToString(CultureInfo.InvariantCulture) + "|" + Cols[c]] = (t ?? "").Replace("\r\n", "\n");
                }
            x.Live = live;
            x.LiveRuns = null;
            try { x.LiveRuns = SuperscriptRuns(Sheet(wb, x.SheetName), x.Items.Select(it => it.Row).ToList(), first, last, live); }
            catch (Exception ex) { Log.Error("Apici dall'Excel aperto", ex); }   // senza: l'anteprima li riconosce dalla posizione
            return true;
        }

        /// <summary>
        /// Numeri in apice già nelle celle dei commenti e delle note: si guarda solo nelle celle con formattazione mista
        /// (Font.Superscript = null), e lì solo i numeri di una o due cifre (le note; gli ID sono più lunghi). Il risultato
        /// si ricorda finché il testo della cella non cambia, così l'anteprima non rifà le letture ogni volta.
        /// </summary>
        private static readonly Dictionary<string, Tuple<string, List<TextRun>>> _supCache = new Dictionary<string, Tuple<string, List<TextRun>>>();
        private static readonly System.Text.RegularExpressions.Regex RxSmallNumber = new System.Text.RegularExpressions.Regex(@"(?<!\d)\d{1,2}(?!\d)");

        private static Dictionary<string, List<TextRun>> SuperscriptRuns(object ws, List<int> rows, int first, int last, Dictionary<string, string> plain)
        {
            var res = new Dictionary<string, List<TextRun>>();
            foreach (string col in new[] { "M", "N" })
            {
                object colRange = Com.Get(ws, "Range", col + first + ":" + col + last);
                object all = Com.Get(Com.Get(colRange, "Font"), "Superscript");
                if (all != null && !(all is DBNull)) continue;   // nessuna cella con apici in questa colonna
                foreach (int row in rows)
                {
                    string key = row.ToString(CultureInfo.InvariantCulture) + "|" + col;
                    string text;
                    if (!plain.TryGetValue(key, out text) || text.Length == 0 || !RxSmallNumber.IsMatch(text)) continue;
                    Tuple<string, List<TextRun>> cached;
                    if (_supCache.TryGetValue(key, out cached) && cached.Item1 == text)
                    {
                        if (cached.Item2 != null) res[key] = cached.Item2;
                        continue;
                    }
                    object cell = Com.Get(ws, "Range", col + row.ToString(CultureInfo.InvariantCulture));
                    object mixed = Com.Get(Com.Get(cell, "Font"), "Superscript");
                    List<TextRun> runs = null;
                    if (mixed == null || mixed is DBNull)
                    {
                        // Excel conta i caratteri con «\r\n» come due: si legge il testo com'è nella cella
                        string raw = Convert.ToString(Com.Get(cell, "Value2"), CultureInfo.InvariantCulture) ?? "";
                        var supAt = new List<Tuple<int, int>>();   // posizione e lunghezza nel testo con «\n»
                        int shift = 0, rawPos = 0;
                        foreach (System.Text.RegularExpressions.Match m in RxSmallNumber.Matches(raw))
                        {
                            for (; rawPos < m.Index; rawPos++) if (raw[rawPos] == '\r' && rawPos + 1 < raw.Length && raw[rawPos + 1] == '\n') shift++;
                            if (true.Equals(Com.Get(Com.Get(Com.Get(cell, "Characters", m.Index + 1, m.Length), "Font"), "Superscript")))
                                supAt.Add(Tuple.Create(m.Index - shift, m.Length));
                        }
                        if (supAt.Count > 0)
                        {
                            runs = new List<TextRun>();
                            int at = 0;
                            foreach (var sp in supAt)
                            {
                                if (sp.Item1 > at) runs.Add(new TextRun(text.Substring(at, sp.Item1 - at)));
                                runs.Add(new TextRun(text.Substring(sp.Item1, sp.Item2), true));
                                at = sp.Item1 + sp.Item2;
                            }
                            if (at < text.Length) runs.Add(new TextRun(text.Substring(at)));
                            if (string.Concat(runs.Select(r => r.Text)) != text) runs = null;   // non torna: meglio niente
                        }
                    }
                    _supCache[key] = Tuple.Create(text, runs);
                    if (runs != null) res[key] = runs;
                }
            }
            return res;
        }

        /// <summary>
        /// Scrive le celle cambiate nell'Excel aperto e salva subito (se Excel si chiudesse senza salvare, le annotazioni
        /// risulterebbero scritte ma non ci sarebbero). Il testo già presente che resta
        /// conserva i pezzi in apice; quelli nuovi in apice (numeri delle note) si impostano.
        /// </summary>
        public static void Apply(ChecklistXlsx x)
        {
            object wb = Workbook(x.Path);
            if (wb == null) throw new InvalidOperationException(L.T("La checklist non è più aperta in Excel."));
            object ws = Sheet(wb, x.SheetName);
            foreach (CellChange ch in x.Changes)
            {
                object cell = Com.Get(ws, "Range", ch.Col + ch.Row.ToString(CultureInfo.InvariantCulture));
                if (ch.Date.HasValue)
                {
                    string fmt = Convert.ToString(Com.Get(cell, "NumberFormat"), CultureInfo.InvariantCulture) ?? "";
                    Com.Set(cell, "Value2", ch.Date.Value.ToOADate());
                    if (fmt.Length == 0 || fmt.Equals("General", StringComparison.OrdinalIgnoreCase)) Com.Set(cell, "NumberFormat", "dd/mm/yyyy");
                    continue;
                }
                string text = string.Concat(ch.Runs.Select(r => r.Text));
                string old = Convert.ToString(Com.Get(cell, "Value2"), CultureInfo.InvariantCulture) ?? "";
                old = old.Replace("\r\n", "\n");
                // apici del testo che resta (solo se la cella li ha: Font.Superscript misto = null)
                var keepSup = new List<int>();
                int common = 0;
                while (common < old.Length && common < text.Length && old[common] == text[common]) common++;
                object sup = Com.Get(Com.Get(cell, "Font"), "Superscript");
                if (common > 0 && (sup == null || sup is DBNull))
                    for (int i = 1; i <= common; i++)
                        if (char.IsDigit(old[i - 1]) && true.Equals(Com.Get(Com.Get(Com.Get(cell, "Characters", i, 1), "Font"), "Superscript"))) keepSup.Add(i);
                Com.Set(cell, "Value2", text);
                if (text.Length == 0) continue;
                Com.Set(Com.Get(cell, "Font"), "Superscript", false);
                foreach (int i in keepSup) NoteNumber(Com.Get(Com.Get(cell, "Characters", i, 1), "Font"));
                int pos = 1;
                foreach (TextRun r in ch.Runs)
                {
                    if (r.Superscript && r.Text.Length > 0 && pos > common)
                        NoteNumber(Com.Get(Com.Get(cell, "Characters", pos, r.Text.Length), "Font"));
                    pos += r.Text.Length;
                }
            }
            Com.Call(wb, "Save");
        }
    }

    /// <summary>Word aperto: inserimento al cursore e inserimento in ordine (voce → file) nel documento scelto.</summary>
    internal static class WordLive
    {
        private const int StyleNormal = -1, StyleHeading1 = -2, StyleHeading2 = -3, StyleListParagraph = -180, PageBreak = 7;
        private const float MaxWidthPt = 467f;    // circa 16,5 cm
        private static float MaxHeightPt = 314f;  // due annotazioni per pagina (A4, margini 2 cm); si ricalcola dal documento

        /// <summary>Altezza massima delle immagini: metà della pagina utile del documento, meno lo spazio per il testo.</summary>
        private static void SetHalfPage(object doc)
        {
            try
            {
                object ps = Com.Get(doc, "PageSetup");
                float h = Convert.ToSingle(Com.Get(ps, "PageHeight"), CultureInfo.InvariantCulture);
                float top = Math.Abs(Convert.ToSingle(Com.Get(ps, "TopMargin"), CultureInfo.InvariantCulture));
                float bottom = Math.Abs(Convert.ToSingle(Com.Get(ps, "BottomMargin"), CultureInfo.InvariantCulture));
                float usable = h - top - bottom;
                if (usable > 150) MaxHeightPt = Math.Max(120f, usable / 2 - 50f);
            }
            catch { }
        }

        public static object App() { return Com.Active("Word.Application"); }

        /// <summary>Documento aperto con quel percorso, oppure null.</summary>
        public static object Document(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            object byPath = Com.OpenFile(path);
            if (byPath != null && ExcelLive.IsMember(byPath, "Paragraphs")) return byPath;
            object app = App();
            if (app == null) return null;
            try
            {
                object docs = Com.Get(app, "Documents");
                int n = Com.Int(Com.Get(docs, "Count"));
                for (int i = 1; i <= n; i++)
                {
                    object d = Com.Get(docs, "Item", i);
                    if (Com.SamePath((string)Com.Get(d, "FullName"), path)) return d;
                }
            }
            catch (Exception ex)
            {
                if (Com.IsBusy(ex)) throw new OfficeBusyException(L.T("Word è occupato (una finestra aperta in Word?): chiudila e riprova."));
                Log.Error("Word aperto", ex);
            }
            return null;
        }

        private static void Undo(object app, bool start)
        {
            try
            {
                object u = Com.Get(app, "UndoRecord");
                if (start) Com.Call(u, "StartCustomRecord", "ModelProof"); else Com.Call(u, "EndCustomRecord");
            }
            catch { }
        }

        public static string EntryText(NoteEntry e) { return DocxReport.EntryText(e); }

        private static void FitPicture(object shape)
        {
            try
            {
                Com.Set(shape, "LockAspectRatio", -1);
                float w = Convert.ToSingle(Com.Get(shape, "Width"), CultureInfo.InvariantCulture);
                if (w > MaxWidthPt) Com.Set(shape, "Width", MaxWidthPt);
                float h = Convert.ToSingle(Com.Get(shape, "Height"), CultureInfo.InvariantCulture);
                if (h > MaxHeightPt) Com.Set(shape, "Height", MaxHeightPt);   // proporzioni bloccate: si riduce anche la larghezza
            }
            catch { }
        }

        /// <summary>Immagine «sopra e sotto» (come nei report dell'utente), ancorata al suo paragrafo, a sinistra.</summary>
        private static void TopAndBottom(object inlineShape)
        {
            FitPicture(inlineShape);
            try
            {
                object shape = Com.Call(inlineShape, "ConvertToShape");
                Com.Set(Com.Get(shape, "WrapFormat"), "Type", 4);         // wdWrapTopBottom
                try { Com.Set(Com.Get(shape, "WrapFormat"), "AllowOverlap", 0); } catch { }   // non sopra altre immagini
                Com.Set(shape, "RelativeHorizontalPosition", 2);         // colonna
                Com.Set(shape, "Left", -999995f);                        // wdShapeCenter: centrata nella colonna
                Com.Set(shape, "RelativeVerticalPosition", 2);           // paragrafo
                Com.Set(shape, "Top", 0f);
            }
            catch (Exception ex) { Log.Error("Immagine nel Word", ex); }   // resta in linea
        }

        /// <summary>
        /// Paragrafo del cursore puntato o no. Puntato: se non è già in un elenco (es. dopo «File ARC»), stile Paragrafo
        /// elenco e punto; se il cursore era in un elenco dell'utente si resta in quello. Non puntato: tolto il punto.
        /// </summary>
        private static void Bulleted(object sel, bool bullet)
        {
            try
            {
                object r = Com.Get(Com.Call(Com.Get(sel, "Paragraphs"), "Item", 1), "Range");
                object lf = Com.Get(r, "ListFormat");
                int listType = Com.Int(Com.Get(lf, "ListType"));
                if (bullet && listType == 0)
                {
                    Com.Set(r, "Style", StyleListParagraph);
                    Com.Call(Com.Get(r, "ListFormat"), "ApplyBulletDefault");
                }
                else if (!bullet && listType != 0) Com.Call(lf, "RemoveNumbers");
            }
            catch (Exception ex) { Log.Error("Word al cursore", ex); }
        }

        /// <summary>Il paragrafo che contiene «pos» resta nella stessa pagina del successivo.</summary>
        private static void KeepWithNext(object doc, int pos)
        {
            try
            {
                object p = Com.Call(Com.Get(Com.Call(doc, "Range", Math.Max(0, pos), Math.Max(0, pos)), "Paragraphs"), "Item", 1);
                Com.Set(p, "KeepWithNext", true);
            }
            catch { }
        }

        private sealed class Head { public int Start, End; public string Label; }

        private static readonly System.Text.RegularExpressions.Regex RxFileTitle =
            new System.Text.RegularExpressions.Regex(@"^File [A-Za-z0-9_.\-]{1,20}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// Titoli di file nel documento («File ARC»…): paragrafi brevi con quel testo (scritti dal plugin o a mano),
        /// in ordine di posizione.
        /// </summary>
        private static List<Head> FileHeads(object doc)
        {
            var list = new List<Head>();
            object paras = Com.Get(doc, "Paragraphs");
            int n = Com.Int(Com.Get(paras, "Count"));
            for (int i = 1; i <= n; i++)
            {
                object r = Com.Get(Com.Call(paras, "Item", i), "Range");
                string t = (Com.Get(r, "Text") as string ?? "").Trim('\r', '\n', '\a', ' ', '\t');
                if (t.Length == 0 || t.Length > 30 || !RxFileTitle.IsMatch(t)) continue;
                list.Add(new Head { Start = Com.Int(Com.Get(r, "Start")), End = Com.Int(Com.Get(r, "End")), Label = t });
            }
            return list;
        }

        /// <summary>
        /// Inserisce le annotazioni dove c'è il cursore nel Word attivo. Per file come nei report: se nel documento non
        /// c'è ancora il titolo del file («File ARC»), lo scrive prima. Un paragrafo per annotazione, l'immagine sotto
        /// («sopra e sotto»). Un solo Ctrl+Z in Word le toglie tutte. false = Word non aperto.
        /// </summary>
        public static bool InsertAtCursor(IEnumerable<NoteEntry> entries, string backupDir, out bool saved)
        {
            saved = false;
            object app = App();
            if (app == null || Com.Int(Com.Get(Com.Get(app, "Documents"), "Count")) == 0) return false;
            object doc = Com.Get(app, "ActiveDocument");
            // documento già salvato su disco: copia di sicurezza prima, salvataggio dopo (Ctrl+Z in Word resta possibile)
            string full = (Com.Get(doc, "Path") as string ?? "").Length > 0 ? Com.Get(doc, "FullName") as string ?? "" : "";
            if (full.Length > 0 && File.Exists(full))
                try { ChecklistXlsx.BackupFile(full, backupDir); } catch (Exception ex) { Log.Error("Copia del Word", ex); }
            object sel = Com.Get(app, "Selection");
            SetHalfPage(doc);   // due annotazioni per pagina
            var have = new HashSet<string>(FileHeads(doc).Select(h => h.Label), StringComparer.OrdinalIgnoreCase);
            Undo(app, true);
            try
            {
                foreach (var file in entries.GroupBy(e => e.File ?? "").OrderBy(g => ChecklistNotes.FileRank(g.Key)))
                {
                    if (file.Key.Length > 0 && have.Add(file.Key))
                    {
                        Com.Call(sel, "TypeText", file.Key);
                        Bulleted(sel, false);   // titolo del file: paragrafo normale
                        Com.Call(sel, "TypeParagraph");
                    }
                    foreach (NoteEntry e in file)
                    {
                        Com.Call(sel, "TypeText", EntryText(e));
                        Bulleted(sel, true);    // annotazione: elenco puntato (anche dopo il titolo del file)
                        if (e.Image.Length > 0 && File.Exists(e.Image)) KeepWithNext(doc, Com.Int(Com.Get(sel, "Start")) - 1);
                        Com.Call(sel, "TypeParagraph");
                        if (e.Image.Length > 0 && File.Exists(e.Image))
                        {
                            Bulleted(sel, false);   // il paragrafo dell'immagine senza punto
                            object shape = Com.Call(Com.Get(sel, "InlineShapes"), "AddPicture", e.Image, false, true);
                            TopAndBottom(shape);
                            Com.Call(sel, "TypeParagraph");
                        }
                    }
                }
            }
            finally { Undo(app, false); }
            if (full.Length > 0) { Com.Call(doc, "Save"); saved = true; }
            return true;
        }

        // ------------------------------------------------------------------ in ordine, nel documento aperto

        private static bool IsEmptyPara(object para)
        {
            object r = Com.Get(para, "Range");
            string t = (Com.Get(r, "Text") as string ?? "").Trim('\r', '\n', '\f', '\a', ' ', '\t', '\v');
            if (t.Length > 0) return false;
            if (Com.Int(Com.Get(Com.Get(r, "InlineShapes"), "Count")) > 0) return false;
            if (Com.Int(Com.Get(Com.Get(r, "Tables"), "Count")) > 0) return false;
            // immagini «sopra e sotto» (non in linea): il paragrafo a cui sono ancorate non è vuoto
            try { if (Com.Int(Com.Get(Com.Get(r, "ShapeRange"), "Count")) > 0) return false; } catch { }
            return true;
        }

        /// <summary>
        /// Dopo l'ultimo paragrafo con contenuto: inizio del paragrafo successivo (creato se serve). Se dopo il contenuto
        /// c'è già un'interruzione di pagina, «pageBreakAfter» e la posizione è subito dopo di essa (prima pagina libera).
        /// </summary>
        private static int AfterContent(object doc, out bool pageBreakAfter, out bool any)
        {
            object paras = Com.Get(doc, "Paragraphs");
            int n = Com.Int(Com.Get(paras, "Count"));
            pageBreakAfter = false;
            any = false;
            int i = n, breakAt = -1;
            for (; i >= 1; i--)
            {
                object p = Com.Call(paras, "Item", i);
                if (!IsEmptyPara(p)) { any = true; break; }
                string t = Com.Get(Com.Get(p, "Range"), "Text") as string ?? "";
                if (t.IndexOf('\f') >= 0) breakAt = i;   // si tiene il primo dopo il contenuto
            }
            if (!any) return 0;
            pageBreakAfter = breakAt > 0;
            int end = Com.Int(Com.Get(Com.Get(Com.Call(paras, "Item", pageBreakAfter ? breakAt : i), "Range"), "End"));
            object content = Com.Get(doc, "Content");
            if (end >= Com.Int(Com.Get(content, "End")))
            {
                Com.Call(content, "InsertParagraphAfter");
                end = Com.Int(Com.Get(Com.Get(doc, "Content"), "End")) - 1;
            }
            return end;
        }

        /// <summary>Paragrafo nuovo a «pos» (inizio di un paragrafo): testo, stile, puntato, segnalibro. Restituisce la fine.</summary>
        private static int Para(object doc, int pos, string text, int style, bool bullet, string bookmark)
        {
            object r = Com.Call(doc, "Range", pos, pos);
            Com.Call(r, "InsertBefore", text + "\r");
            object pr = Com.Get(Com.Call(Com.Get(r, "Paragraphs"), "Item", 1), "Range");
            Com.Set(pr, "Style", style);
            object lf = Com.Get(pr, "ListFormat");
            int listType = Com.Int(Com.Get(lf, "ListType"));
            if (bullet && listType == 0) Com.Call(lf, "ApplyBulletDefault");
            else if (!bullet && listType != 0) Com.Call(lf, "RemoveNumbers");
            if (bookmark != null)
            {
                object tr = Com.Call(doc, "Range", pos, pos + text.Length);
                object bms = Com.Get(doc, "Bookmarks");
                try { Com.Call(bms, "Add", bookmark, tr); }
                catch { Com.Call(bms, "Add", "MP" + bookmark.Substring(3, 1) + "_" + bookmark.Substring(4), tr); }
            }
            return Com.Int(Com.Get(pr, "End"));
        }

        private static int Picture(object doc, int pos, string file)
        {
            object r = Com.Call(doc, "Range", pos, pos);
            Com.Call(r, "InsertBefore", "\r");
            object at = Com.Call(doc, "Range", pos, pos);
            object pr = Com.Get(Com.Call(Com.Get(at, "Paragraphs"), "Item", 1), "Range");
            Com.Set(pr, "Style", StyleNormal);
            object lf = Com.Get(pr, "ListFormat");
            if (Com.Int(Com.Get(lf, "ListType")) != 0) Com.Call(lf, "RemoveNumbers");
            object shape = Com.Call(Com.Get(doc, "InlineShapes"), "AddPicture", file, false, true, at);
            TopAndBottom(shape);
            return Com.Int(Com.Get(Com.Get(Com.Call(Com.Get(Com.Call(doc, "Range", pos, pos), "Paragraphs"), "Item", 1), "Range"), "End"));
        }

        /// <summary>Fine della parte del file che inizia al titolo «h»: inizio del titolo di file successivo, altrimenti dopo l'ultimo contenuto.</summary>
        private static int FileEnd(object doc, List<Head> heads, Head h)
        {
            Head next = heads.FirstOrDefault(x => x.Start > h.Start);
            if (next != null) return next.Start;
            bool pb, any;
            return AfterContent(doc, out pb, out any);
        }

        /// <summary>
        /// Come la scrittura nel file chiuso (DocxReport.Insert), ma nel documento aperto: per file («File ARC», sotto le
        /// sue annotazioni), la prima volta dalla prima pagina libera, poi le annotazioni nuove in fondo alla parte del
        /// loro file; un file nuovo al suo posto (ARC, MEP, URS, altri). Un solo Ctrl+Z. Alla fine si salva il documento
        /// (come per l'Excel: annotazioni segnate come scritte = davvero nel file).
        /// </summary>
        public static void InsertOrdered(object doc, List<IGrouping<string, NoteEntry>> byFile)
        {
            object app = Com.Get(doc, "Application");
            SetHalfPage(doc);   // due annotazioni per pagina
            Undo(app, true);
            try
            {
                foreach (var file in byFile)
                {
                    List<Head> heads = FileHeads(doc);
                    Head mine = file.Key.Length > 0 ? heads.FirstOrDefault(h => string.Equals(h.Label, file.Key, StringComparison.OrdinalIgnoreCase)) : null;
                    int pos;
                    if (mine != null) pos = FileEnd(doc, heads, mine);
                    else
                    {
                        int rank = ChecklistNotes.FileRank(file.Key);
                        Head before = file.Key.Length == 0 ? null : heads.FirstOrDefault(h => ChecklistNotes.FileRank(h.Label) > rank);
                        if (before != null) pos = before.Start;
                        else if (heads.Count > 0) pos = FileEnd(doc, heads, heads[heads.Count - 1]);
                        else
                        {
                            bool pb, any;
                            pos = AfterContent(doc, out pb, out any);
                            if (any && !pb)
                            {
                                // nessuna pagina libera: interruzione di pagina, poi si parte subito dopo
                                Com.Call(Com.Call(doc, "Range", pos, pos), "InsertBreak", PageBreak);
                                pos = AfterContent(doc, out pb, out any);
                            }
                        }
                        if (file.Key.Length > 0) pos = Para(doc, pos, file.Key, StyleNormal, false, null);
                    }
                    foreach (NoteEntry e in file)
                    {
                        int start = pos;
                        pos = Para(doc, pos, EntryText(e), StyleListParagraph, true, null);
                        if (e.Image.Length > 0 && File.Exists(e.Image))
                        {
                            KeepWithNext(doc, start);   // l'annotazione va nella pagina della sua immagine
                            pos = Picture(doc, pos, e.Image);
                        }
                    }
                }
            }
            finally { Undo(app, false); }
            Com.Call(doc, "Save");
        }
    }
}

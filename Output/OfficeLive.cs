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
            return true;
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
        private const float MaxWidthPt = 467f;   // circa 16,5 cm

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

        public static string EntryText(NoteEntry e)
        {
            return e.Theme.Length > 0 ? e.Theme + " (" + e.Text.TrimEnd(';', ' ') + ")" : e.Text;
        }

        private static void FitPicture(object shape)
        {
            try
            {
                Com.Set(shape, "LockAspectRatio", -1);
                float w = Convert.ToSingle(Com.Get(shape, "Width"), CultureInfo.InvariantCulture);
                if (w > MaxWidthPt) Com.Set(shape, "Width", MaxWidthPt);
            }
            catch { }
        }

        /// <summary>
        /// Inserisce le annotazioni dove c'è il cursore nel Word attivo (un paragrafo per annotazione, l'immagine
        /// sotto). Un solo Ctrl+Z in Word le toglie tutte. false = Word non aperto.
        /// </summary>
        public static bool InsertAtCursor(IEnumerable<NoteEntry> entries)
        {
            object app = App();
            if (app == null || Com.Int(Com.Get(Com.Get(app, "Documents"), "Count")) == 0) return false;
            object sel = Com.Get(app, "Selection");
            Undo(app, true);
            try
            {
                foreach (NoteEntry e in entries)
                {
                    Com.Call(sel, "TypeText", EntryText(e));
                    Com.Call(sel, "TypeParagraph");
                    if (e.Image.Length > 0 && File.Exists(e.Image))
                    {
                        object shape = Com.Call(Com.Get(sel, "InlineShapes"), "AddPicture", e.Image, false, true);
                        FitPicture(shape);
                        Com.Call(sel, "TypeParagraph");
                    }
                }
            }
            finally { Undo(app, false); }
            return true;
        }

        // ------------------------------------------------------------------ in ordine, nel documento aperto

        private sealed class Mark { public string Name; public int Start; }

        private static bool IsMine(string name, string kind)
        {
            return name.StartsWith("_MP" + kind, StringComparison.Ordinal) || name.StartsWith("MP" + kind + "_", StringComparison.Ordinal);
        }

        /// <summary>Segnalibri del plugin (titoli di voce «v» e file «f»), ordinati per posizione (inizio del paragrafo).</summary>
        private static List<Mark> Marks(object doc)
        {
            var list = new List<Mark>();
            object bms = Com.Get(doc, "Bookmarks");
            int n = Com.Int(Com.Get(bms, "Count"));
            for (int i = 1; i <= n; i++)
            {
                object b = Com.Call(bms, "Item", i);
                string name = (string)Com.Get(b, "Name");
                if (!IsMine(name, "v") && !IsMine(name, "f")) continue;
                object para = Com.Call(Com.Get(Com.Get(b, "Range"), "Paragraphs"), "Item", 1);
                list.Add(new Mark { Name = name, Start = Com.Int(Com.Get(Com.Get(para, "Range"), "Start")) });
            }
            return list.OrderBy(m => m.Start).ToList();
        }

        private static Mark Find(List<Mark> marks, string hiddenName)
        {
            string alt = "MP" + hiddenName.Substring(3, 1) + "_" + hiddenName.Substring(4);
            return marks.FirstOrDefault(m => m.Name == hiddenName || m.Name == alt);
        }

        private static bool IsEmptyPara(object para)
        {
            object r = Com.Get(para, "Range");
            string t = (Com.Get(r, "Text") as string ?? "").Trim('\r', '\n', '\f', '\a', ' ', '\t', '\v');
            if (t.Length > 0) return false;
            if (Com.Int(Com.Get(Com.Get(r, "InlineShapes"), "Count")) > 0) return false;
            if (Com.Int(Com.Get(Com.Get(r, "Tables"), "Count")) > 0) return false;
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
            FitPicture(shape);
            return Com.Int(Com.Get(Com.Get(Com.Call(Com.Get(Com.Call(doc, "Range", pos, pos), "Paragraphs"), "Item", 1), "Range"), "End"));
        }

        /// <summary>Fine della sezione che inizia a «start»: inizio del titolo successivo del plugin (dei tipi dati), altrimenti dopo l'ultimo contenuto.</summary>
        private static int SectionEnd(object doc, List<Mark> marks, int start, int limit, params string[] kinds)
        {
            Mark next = marks.FirstOrDefault(m => m.Start > start && kinds.Any(k => IsMine(m.Name, k)));
            if (next != null && next.Start < limit) return next.Start;
            if (limit < int.MaxValue) return limit;
            bool pb, any;
            return AfterContent(doc, out pb, out any);
        }

        /// <summary>
        /// Stesso ordine della scrittura nel file chiuso (DocxReport.Insert), ma nel documento aperto: la prima volta
        /// dalla prima pagina libera, poi le annotazioni nuove in fondo alla loro voce e al loro file. Un solo Ctrl+Z.
        /// Alla fine si salva il documento (come per l'Excel: annotazioni segnate come scritte = davvero nel file).
        /// </summary>
        public static void InsertOrdered(object doc, IEnumerable<IGrouping<string, NoteEntry>> byVoce, Func<string, string> voceTitle, IList<string> voceOrder)
        {
            object app = Com.Get(doc, "Application");
            object bms = Com.Get(doc, "Bookmarks");
            object shown = Com.Get(bms, "ShowHidden");
            Com.Set(bms, "ShowHidden", true);
            Undo(app, true);
            try
            {
                foreach (var voce in byVoce)
                {
                    string vMark = "_MPv" + DocxReport.Hash(voce.Key);
                    List<Mark> marks = Marks(doc);
                    if (Find(marks, vMark) == null)
                    {
                        int myPos = voceOrder.IndexOf(voce.Key);
                        Mark before = marks.Where(m => IsMine(m.Name, "v")).FirstOrDefault(m =>
                        {
                            string key = voceOrder.FirstOrDefault(v => Find(new List<Mark> { m }, "_MPv" + DocxReport.Hash(v)) != null);
                            return key != null && myPos >= 0 && voceOrder.IndexOf(key) > myPos;
                        });
                        int pos;
                        if (before != null) pos = before.Start;
                        else if (marks.Any(m => IsMine(m.Name, "v"))) pos = SectionEnd(doc, marks, marks.Last(m => IsMine(m.Name, "v")).Start, int.MaxValue, "v");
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
                        Para(doc, pos, voceTitle(voce.Key), StyleHeading1, false, vMark);
                    }

                    foreach (var file in voce.GroupBy(e => e.File).OrderBy(g => g.Min(e => e.Order)))
                    {
                        marks = Marks(doc);
                        int vStart = Find(marks, vMark).Start;
                        int vEnd = SectionEnd(doc, marks, vStart, int.MaxValue, "v");
                        int pos;
                        if (file.Key.Length == 0) pos = vEnd;
                        else
                        {
                            string fMark = "_MPf" + DocxReport.Hash(voce.Key + "|" + file.Key);
                            Mark f = Find(marks, fMark);
                            if (f != null && f.Start > vStart && f.Start < vEnd) pos = SectionEnd(doc, marks, f.Start, vEnd, "v", "f");
                            else pos = Para(doc, vEnd, file.Key, StyleHeading2, false, fMark);
                        }
                        foreach (NoteEntry e in file.OrderBy(x => x.Order))
                        {
                            pos = Para(doc, pos, EntryText(e), StyleListParagraph, true, null);
                            if (e.Image.Length > 0 && File.Exists(e.Image)) pos = Picture(doc, pos, e.Image);
                        }
                    }
                }
            }
            finally
            {
                Undo(app, false);
                try { Com.Set(bms, "ShowHidden", shown); } catch { }
            }
            Com.Call(doc, "Save");
        }
    }
}

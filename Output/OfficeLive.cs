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

        /// <summary>
        /// Excel risponde? Con una cella in modifica Excel non risponde alle chiamate finché non si preme Invio o Esc, e
        /// Revit (che aspetta) si blocca. Si chiede «Ready» da un altro thread e si aspetta al massimo un secondo e mezzo.
        /// </summary>
        public static bool Responsive(string path = null)
        {
            // una prova ancora in attesa (Excel non risponde) o fallita da poco: occupato subito, senza aspettare di nuovo
            if (_probe != null && _probe.IsAlive) return false;
            if (DateTime.Now < _busyUntil) return false;
            if (DateTime.Now < _okUntil && string.Equals(path, _okPath, StringComparison.OrdinalIgnoreCase)) return true;
            bool? ok = null;
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    // l'Excel attivo e, se c'è, quello che ha aperto il file (possono essere due Excel diversi): con una
                    // cella in modifica in qualsiasi cartella di quell'Excel le chiamate restano in attesa
                    object app = Com.Active("Excel.Application");
                    if (app != null)
                    {
                        object ready = Com.Get(app, "Ready");
                        if (ready is bool && !(bool)ready) { ok = false; return; }
                    }
                    if (path != null)
                    {
                        object wb = Com.OpenFile(path);
                        if (wb != null && IsMember(wb, "Worksheets"))
                        {
                            object ready = Com.Get(Com.Get(wb, "Application"), "Ready");
                            if (ready is bool && !(bool)ready) { ok = false; return; }
                        }
                    }
                    ok = true;
                }
                catch (Exception ex) { ok = !Com.IsBusy(ex); }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.IsBackground = true;   // se Excel non risponde il thread resta lì in attesa, senza bloccare Revit
            t.Start();
            _probe = t;
            if (!t.Join(1500)) { _busyUntil = DateTime.Now.AddSeconds(4); return false; }
            if (ok == false) { _busyUntil = DateTime.Now.AddSeconds(2); return false; }
            _okUntil = DateTime.Now.AddMilliseconds(800);
            _okPath = path;
            return true;
        }

        private static System.Threading.Thread _probe;
        private static DateTime _busyUntil = DateTime.MinValue, _okUntil = DateTime.MinValue;
        private static string _okPath;

        /// <summary>Cartella di lavoro aperta con quel percorso, oppure null.</summary>
        public static object Workbook(string path)
        {
            if (!Responsive(path)) throw new OfficeBusyException(L.T("Excel è occupato (una cella in modifica?): premi Invio o Esc in Excel e riprova."));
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

        /// <summary>
        /// Colore «normale» della cella: il nero se c'è; altrimenti quello dello stile della cella se c'è nel testo; altrimenti
        /// il più usato che non sia rosso (il rosso è delle annotazioni provvisorie: non deve diventare il colore di tutto).
        /// </summary>
        private static int BaseColor(List<int[]> segs, object cell = null)
        {
            if (segs.Any(c => c[2] == 0)) return 0;
            int style = cell != null ? StyleColor(cell) : 0;
            if (segs.Any(c => c[2] == style)) return style;
            var byUse = segs.GroupBy(c => c[2]).OrderByDescending(g => g.Sum(c => c[1])).Select(g => g.Key).ToList();
            foreach (int v in byUse) if (!IsReddish(v)) return v;
            return style;
        }

        /// <summary>Rosso o quasi (Color di Excel è BGR): mai il colore «normale» di una cella.</summary>
        internal static bool IsReddish(int bgr)
        {
            int r = bgr & 0xFF, g = (bgr >> 8) & 0xFF, b = (bgr >> 16) & 0xFF;
            return r >= 150 && g < 110 && b < 110;
        }

        /// <summary>Colore del carattere dello stile della cella (di solito nero); 0 se non si legge.</summary>
        private static int StyleColor(object cell)
        {
            try
            {
                object c = Com.Get(Com.Get(Com.Get(cell, "Style"), "Font"), "Color");
                int v = c != null && !(c is DBNull) ? Convert.ToInt32(c, CultureInfo.InvariantCulture) : 0;
                return IsReddish(v) ? 0 : v;
            }
            catch (Exception) { return 0; }
        }

        /// <summary>«RRGGBB» → colore di Excel (BGR).</summary>
        internal static int Bgr(string rgb)
        {
            int v = int.Parse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return ((v & 0xFF) << 16) | (v & 0xFF00) | ((v >> 16) & 0xFF);
        }

        /// <summary>Colore di Excel (BGR) → «RRGGBB».</summary>
        internal static string Rgb(int bgr)
        {
            return ((bgr & 0xFF) << 16 | (bgr & 0xFF00) | ((bgr >> 16) & 0xFF)).ToString("X6", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Pezzi di testo dello stesso colore ({inizio da 1, lunghezza, colore BGR}): si divide a metà solo dove il colore
        /// è misto, quindi poche letture anche nelle celle lunghe.
        /// </summary>
        private static void ColorSegments(object cell, int start, int len, List<int[]> segs)
        {
            if (len <= 0) return;
            // celle lunghe: a pezzi di al massimo 250 caratteri (oltre i 255 Excel può dare colori sbagliati)
            if (len > 250)
            {
                for (int a = start; a < start + len; a += 250) ColorSegments(cell, a, Math.Min(250, start + len - a), segs);
                return;
            }
            object c = Com.Get(Com.Get(Com.Get(cell, "Characters", start, len), "Font"), "Color");
            if (c != null && !(c is DBNull))
            {
                int v = Convert.ToInt32(c, CultureInfo.InvariantCulture);
                int[] last = segs.Count > 0 ? segs[segs.Count - 1] : null;
                if (last != null && last[2] == v && last[0] + last[1] == start) last[1] += len;
                else segs.Add(new[] { start, len, v });
                return;
            }
            if (len == 1) return;
            int h = len / 2;
            ColorSegments(cell, start, h, segs);
            ColorSegments(cell, start + h, len - h, segs);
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
            x.LiveReliable = new HashSet<string>();
            try { x.LiveRuns = SuperscriptRuns(Sheet(wb, x.SheetName), x.Items.Select(it => it.Row).ToList(), first, last, live, x.LiveReliable); }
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

        /// <summary>Dimentica apici e colori letti: alla prossima lettura si rileggono (colori cambiati a mano).</summary>
        public static void ClearRichCache() { _supCache.Clear(); }

        private static Dictionary<string, List<TextRun>> SuperscriptRuns(object ws, List<int> rows, int first, int last, Dictionary<string, string> plain,
            HashSet<string> reliable)
        {
            var res = new Dictionary<string, List<TextRun>>();
            foreach (string colName in new[] { "M", "N" })
            {
                object colFont = Com.Get(Com.Get(ws, "Range", colName + first + ":" + colName + last), "Font");
                object allSup = Com.Get(colFont, "Superscript"), allColor = Com.Get(colFont, "Color");
                bool anySup = allSup == null || allSup is DBNull, anyColor = allColor == null || allColor is DBNull;
                if (!anySup && !anyColor)
                {
                    // nessuna cella con apici o colori in questa colonna: formattazione nota per tutte
                    foreach (int row in rows) reliable.Add(row.ToString(CultureInfo.InvariantCulture) + "|" + colName);
                    continue;
                }
                foreach (int row in rows)
                {
                    string key = row.ToString(CultureInfo.InvariantCulture) + "|" + colName;
                    string text;
                    if (!plain.TryGetValue(key, out text) || text.Length == 0) continue;
                    Tuple<string, List<TextRun>> cached;
                    if (_supCache.TryGetValue(key, out cached) && cached.Item1 == text)
                    {
                        reliable.Add(key);
                        if (cached.Item2 != null) res[key] = cached.Item2;
                        continue;
                    }
                    List<TextRun> runs = null;
                    bool ok;
                    try { runs = RichRuns(Com.Get(ws, "Range", colName + row.ToString(CultureInfo.InvariantCulture)), text, anySup, anyColor, out ok); }
                    catch (Exception ex) { Log.Error("Apici e colori della cella " + key, ex); runs = null; ok = false; }
                    if (!ok) continue;   // lettura non riuscita: né in memoria né affidabile
                    reliable.Add(key);
                    _supCache[key] = Tuple.Create(text, runs);
                    if (runs != null) res[key] = runs;
                }
            }
            return res;
        }

        /// <summary>Pezzi di una cella con apici e colori (null se la cella è tutta uguale o se qualcosa non torna).</summary>
        private static List<TextRun> RichRuns(object cell, string text, bool checkSup, bool checkColor, out bool ok)
        {
            ok = false;
            object font = Com.Get(cell, "Font");
            object mixedSup = checkSup ? Com.Get(font, "Superscript") : false, mixedColor = checkColor ? Com.Get(font, "Color") : 0;
            bool supMixed = mixedSup == null || mixedSup is DBNull, colorMixed = mixedColor == null || mixedColor is DBNull;
            if (!supMixed && !colorMixed) { ok = true; return null; }   // cella tutta uguale
            string raw = Convert.ToString(Com.Get(cell, "Value2"), CultureInfo.InvariantCulture) ?? "";
            if (raw.Replace("\r\n", "\n") != text || raw.Length != text.Length) return null;   // posizioni sicure solo con «\n»
            var sup = new bool[text.Length];
            var color = new string[text.Length];
            if (supMixed)
                foreach (System.Text.RegularExpressions.Match m in RxSmallNumber.Matches(text))
                    if (true.Equals(Com.Get(Com.Get(Com.Get(cell, "Characters", m.Index + 1, m.Length), "Font"), "Superscript")))
                        for (int i = 0; i < m.Length; i++) sup[m.Index + i] = true;
            if (colorMixed)
            {
                var segs = new List<int[]>();
                ColorSegments(cell, 1, text.Length, segs);
                int baseColor = BaseColor(segs, cell);
                foreach (int[] sg in segs)
                    if (sg[2] != baseColor)
                        for (int i = 0; i < sg[1] && sg[0] - 1 + i < text.Length; i++) color[sg[0] - 1 + i] = Rgb(sg[2]);
            }
            var runs = new List<TextRun>();
            int start = 0;
            for (int i = 1; i <= text.Length; i++)
            {
                if (i < text.Length && sup[i] == sup[start] && color[i] == color[start]) continue;
                runs.Add(new TextRun(text.Substring(start, i - start), sup[start]) { Color = sup[start] ? "" : color[start] ?? "" });
                start = i;
            }
            ok = true;
            return runs.Any(r => r.Superscript || r.Color.Length > 0) ? runs : null;
        }

        /// <summary>
        /// Copia della cartella com'è ora nell'Excel aperto (anche le modifiche non salvate). <paramref name="unsaved"/>:
        /// c'erano modifiche non salvate.
        /// </summary>
        public static string CopyLive(ChecklistXlsx x, string target, out bool unsaved)
        {
            unsaved = false;
            object wb = Workbook(x.Path);
            if (wb == null) return null;
            try { unsaved = !true.Equals(Com.Get(wb, "Saved")); } catch (Exception) { }
            Com.Call(wb, "SaveCopyAs", target);
            return target;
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
                int common = 0;
                while (common < old.Length && common < text.Length && old[common] == text[common]) common++;
                // formattazione del testo che resta: apici (solo i numeri di una o due cifre) e colori (es. testo in rosso
                // messo a mano o annotazioni colorate), solo se la cella li ha (valore misto = null)
                var keepSup = new List<int[]>();
                // apici: dal file salvato se la cella è ancora com'era lì (sicuro); altrimenti letti dall'Excel
                List<TextRun> orig;
                string origText = x.Original.TryGetValue(ch.Row.ToString(CultureInfo.InvariantCulture) + "|" + ch.Col, out orig)
                    ? string.Concat(orig.Select(t => t.Text)).Replace("\r\n", "\n") : null;
                object sup = origText == old ? (object)false : Com.Get(Com.Get(cell, "Font"), "Superscript");
                if (origText == old)
                {
                    int p0 = 1;
                    foreach (TextRun t in orig)
                    {
                        string tt = (t.Text ?? "").Replace("\r\n", "\n");
                        if (tt.Length > 0 && ChecklistXlsx.IsSuperscriptProps(t.RawProps) && System.Text.RegularExpressions.Regex.IsMatch(tt, @"^\d{1,2}$"))
                            keepSup.Add(new[] { p0, tt.Length });
                        p0 += tt.Length;
                    }
                }
                else if (old.Length > 0 && (sup == null || sup is DBNull))
                    foreach (System.Text.RegularExpressions.Match m in RxSmallNumber.Matches(old))
                        if (true.Equals(Com.Get(Com.Get(Com.Get(cell, "Characters", m.Index + 1, m.Length), "Font"), "Superscript")))
                            keepSup.Add(new[] { m.Index + 1, m.Length });
                var colors = new List<int[]>();
                int baseColor;
                object col = Com.Get(Com.Get(cell, "Font"), "Color");
                if (old.Length > 0 && origText == old && (col == null || col is DBNull))
                {
                    // colori dal file salvato (la cella è ancora com'era): esatti, senza leggere l'Excel pezzo per pezzo
                    int p0 = 1;
                    foreach (TextRun t in orig)
                    {
                        string tt = (t.Text ?? "").Replace("\r\n", "\n");
                        string rgb = ChecklistXlsx.ColorOf(t.RawProps);
                        if (tt.Length > 0 && rgb.Length == 6) colors.Add(new[] { p0, tt.Length, Bgr(rgb) });
                        p0 += tt.Length;
                    }
                    baseColor = StyleColor(cell);
                }
                else if (old.Length > 0 && (col == null || col is DBNull))
                {
                    ColorSegments(cell, 1, old.Length, colors);
                    baseColor = BaseColor(colors, cell);
                }
                else
                {
                    // cella tutta di un colore: quello, salvo il rosso delle note (una cella delle note tutta rossa viene da
                    // una scrittura in cui il testo aveva preso il colore del numero): allora il colore dello stile della cella
                    baseColor = col != null && !(col is DBNull) ? Convert.ToInt32(col, CultureInfo.InvariantCulture) : 0;
                    if (IsReddish(baseColor))
                    {
                        baseColor = StyleColor(cell);
                        // nei commenti una cella tutta rossa è voluta (tutto provvisorio): il testo che resta rimane rosso
                        if (ch.Col != "N" && old.Length > 0) colors.Add(new[] { 1, old.Length, Convert.ToInt32(col, CultureInfo.InvariantCulture) });
                    }
                }
                // parte finale uguale (dopo il punto in cui il testo cambia)
                int suffix = 0;
                while (suffix < old.Length - common && suffix < text.Length - common && old[old.Length - 1 - suffix] == text[text.Length - 1 - suffix]) suffix++;
                object oldBold = Com.Get(Com.Get(cell, "Font"), "Bold");   // true = tutta in grassetto (stile della cella)
                Com.Set(cell, "Value2", text);
                if (text.Length == 0) continue;
                Com.Set(Com.Get(cell, "Font"), "Superscript", false);
                // grassetto: i pezzi in grassetto (es. il numero della nota a cui si rimanda) e il resto normale, salvo
                // una cella tutta in grassetto per stile
                if (!true.Equals(oldBold) && (ch.Runs.Any(r => r.Bold) || oldBold == null || oldBold is DBNull))
                {
                    try
                    {
                        Com.Set(Com.Get(cell, "Font"), "Bold", false);
                        int pb = 1;
                        foreach (TextRun r in ch.Runs)
                        {
                            if (r.Bold && r.Text.Length > 0) Com.Set(Com.Get(Com.Get(cell, "Characters", pb, r.Text.Length), "Font"), "Bold", true);
                            pb += r.Text.Length;
                        }
                    }
                    catch (Exception ex) { Log.Error("Grassetto nella cella", ex); }
                }
                // Excel dà a tutto il testo nuovo il formato del primo carattere (spesso il numero rosso della nota):
                // si rimette il colore normale, poi i colori che c'erano (anche quelli messi a mano, es. il rosso delle
                // cose provvisorie) al loro posto: nella parte iniziale e finale rimasta uguale e, per i pezzi spostati,
                // dove si ritrova lo stesso testo
                Com.Set(Com.Get(cell, "Font"), "Color", baseColor);
                Action<int, int, int> paint = (from0, len, color) =>
                {
                    if (len <= 0 || from0 < 0 || from0 + len > text.Length) return;
                    Com.Set(Com.Get(Com.Get(cell, "Characters", from0 + 1, len), "Font"), "Color", color);
                };
                int sufStart = old.Length - suffix, shift = text.Length - old.Length;
                foreach (int[] c in colors)
                {
                    if (c[2] == baseColor) continue;
                    int s0 = c[0] - 1, e0 = s0 + c[1];
                    paint(s0, Math.Min(e0, common) - s0, c[2]);                                   // parte iniziale
                    int a2 = Math.Max(s0, sufStart);
                    paint(a2 + shift, e0 - a2, c[2]);                                              // parte finale
                    int a3 = Math.Max(s0, common), b3 = Math.Min(e0, sufStart);                     // pezzo spostato
                    if (b3 - a3 >= 6)
                    {
                        string piece = old.Substring(a3, b3 - a3);
                        int at = text.IndexOf(piece, Math.Min(common, text.Length), StringComparison.Ordinal);
                        if (at >= 0) paint(at, piece.Length, c[2]);
                    }
                }
                // apici che c'erano: al loro posto nella parte iniziale uguale, spostati nella parte finale uguale
                foreach (int[] k in keepSup)
                {
                    int s0 = k[0] - 1, e0 = s0 + k[1];
                    int at = e0 <= common ? s0 : s0 >= sufStart ? s0 + shift : -1;
                    if (at >= 0 && at + k[1] <= text.Length) NoteNumber(Com.Get(Com.Get(cell, "Characters", at + 1, k[1]), "Font"));
                }
                // diagnostica: come si è letta la cella (colore normale e pezzi colorati)
                Log.Write("Checklist", "cella " + ch.Col + ch.Row + ": colore normale " + Rgb(baseColor) + ", pezzi " +
                    string.Join(" ", colors.Select(c => c[0] + "+" + c[1] + "=" + Rgb(c[2]))) + ", uguale " + common + "/" + suffix);
                int pos = 1;
                foreach (TextRun r in ch.Runs)
                {
                    int n = r.Text.Length;
                    if (n > 0 && r.Superscript)
                    {
                        if (pos > common) NoteNumber(Com.Get(Com.Get(cell, "Characters", pos, n), "Font"));
                    }
                    else if (n > 0 && (r.Color ?? "").Length == 6)
                        Com.Set(Com.Get(Com.Get(cell, "Characters", pos, n), "Font"), "Color", Bgr(r.Color));   // annotazione colorata
                    else if (n > 0 && r.Uncolor)
                        Com.Set(Com.Get(Com.Get(cell, "Characters", pos, n), "Font"), "Color", baseColor);    // colore tolto nel plugin
                    pos += n;
                }
                // controllo: se alla fine la cella è tutta rossa ma non doveva (Excel ha dato a tutto il formato del primo
                // carattere, il numero rosso), si rimette il colore normale e si ricolorano solo i pezzi rossi
                try
                {
                    object after = Com.Get(Com.Get(cell, "Font"), "Color");
                    bool allRed = after != null && !(after is DBNull) && IsReddish(Convert.ToInt32(after, CultureInfo.InvariantCulture));
                    bool wantAllRed = IsReddish(baseColor) || ch.Runs.Where(r => r.Text.Length > 0).All(r => r.Superscript || r.Color == "FF0000");
                    if (allRed && !wantAllRed)
                    {
                        Log.Write("Checklist", "cella " + ch.Col + ch.Row + " tutta rossa dopo la scrittura: colore normale rimesso");
                        Com.Set(Com.Get(cell, "Font"), "Color", IsReddish(baseColor) ? 0 : baseColor);
                        int p2 = 1;
                        foreach (TextRun r in ch.Runs)
                        {
                            int n = r.Text.Length;
                            if (n > 0 && (r.Superscript || r.Color == "FF0000")) Com.Set(Com.Get(Com.Get(cell, "Characters", p2, n), "Font"), "Color", 255);
                            p2 += n;
                        }
                    }
                }
                catch (Exception ex) { Log.Error("Colori della cella", ex); }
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

        /// <summary>
        /// Apre il documento in Word (avviandolo se è chiuso) e lo lascia aperto e visibile, così le annotazioni si
        /// inseriscono come nel Word aperto. null se Word non c'è o non riesce ad aprirlo.
        /// </summary>
        public static object Open(string path)
        {
            try
            {
                object app = App();
                if (app == null)
                {
                    Type t = Type.GetTypeFromProgID("Word.Application");
                    if (t == null) return null;
                    app = Activator.CreateInstance(t);
                }
                Com.Set(app, "Visible", true);
                object doc = Com.Call(Com.Get(app, "Documents"), "Open", path);
                if (doc != null && true.Equals(Com.Get(doc, "ReadOnly")))
                {
                    try { Com.Call(doc, "Close", false); } catch { }
                    throw new OfficeBusyException(L.T("Il Word si apre solo in lettura (bloccato da un altro programma o da un altro utente)."));
                }
                return doc;
            }
            catch (OfficeBusyException) { throw; }
            catch (Exception ex)
            {
                if (Com.IsBusy(ex)) throw new OfficeBusyException(L.T("Word è occupato (una finestra aperta in Word?): chiudila e riprova."));
                Log.Error("Apertura del Word", ex);
                return null;
            }
        }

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
            Log.Write("Word", L.F("al cursore: {0} annotazioni in «{1}»", entries.Count(), Com.Get(doc, "Name") as string ?? ""));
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
                        List<string> imgs = ChecklistNotes.Images(e);
                        if (imgs.Count > 0) KeepWithNext(doc, Com.Int(Com.Get(sel, "Start")) - 1);
                        Com.Call(sel, "TypeParagraph");
                        if (imgs.Count == 1 || (imgs.Count == 2 && e.ImagesStacked))   // una o due, una sotto l'altra
                        {
                            foreach (string img in imgs)
                            {
                                Bulleted(sel, false);   // il paragrafo dell'immagine senza punto
                                object shape = Com.Call(Com.Get(sel, "InlineShapes"), "AddPicture", img, false, true);
                                TopAndBottom(shape);
                                Com.Call(sel, "TypeParagraph");
                            }
                        }
                        else if (imgs.Count == 2)
                        {
                            Bulleted(sel, false);
                            int end = PicturePair(doc, Com.Int(Com.Get(sel, "Start")), imgs[0], imgs[1]);
                            Com.Call(sel, "SetRange", end, end);   // dopo le immagini, nel paragrafo che segue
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
        /// <summary>
        /// Versione vecchia di un'annotazione da riscrivere: il paragrafo con esattamente quel testo e, subito dopo, il
        /// paragrafo della sua immagine (senza testo, con un'immagine in linea o ancorata).
        /// </summary>
        private static void RemoveOld(object doc, string text)
        {
            string want = text.Trim();
            object paras = Com.Get(doc, "Paragraphs");
            int n = Com.Int(Com.Get(paras, "Count"));
            for (int i = 1; i <= n; i++)
            {
                object p = Com.Get(paras, "Item", i);
                object r = Com.Get(p, "Range");
                if (((Com.Get(r, "Text") as string) ?? "").Trim() != want) continue;
                if (i < n)
                {
                    object nr = Com.Get(Com.Get(paras, "Item", i + 1), "Range");
                    bool hasImage = Com.Int(Com.Get(Com.Get(nr, "InlineShapes"), "Count")) > 0 || Com.Int(Com.Get(Com.Get(nr, "ShapeRange"), "Count")) > 0;
                    if (hasImage && ((Com.Get(nr, "Text") as string) ?? "").Trim().Trim('\u0001', '\a').Trim().Length == 0) Com.Call(nr, "Delete");
                }
                Com.Call(r, "Delete");
                return;
            }
            Log.Write("Word", L.F("versione vecchia non trovata nel Word: «{0}»", want.Length > 50 ? want.Substring(0, 50) + "…" : want));
        }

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

        /// <summary>
        /// Due immagini affiancate e centrate in un paragrafo nuovo a «pos» (in linea, stessa altezza, ridotte insieme per
        /// stare nella larghezza e in mezza pagina). Restituisce la fine del paragrafo delle immagini.
        /// </summary>
        private static int PicturePair(object doc, int pos, string file1, string file2)
        {
            object r = Com.Call(doc, "Range", pos, pos);
            Com.Call(r, "InsertBefore", "\r");
            object pr = Com.Get(Com.Call(Com.Get(Com.Call(doc, "Range", pos, pos), "Paragraphs"), "Item", 1), "Range");
            Com.Set(pr, "Style", StyleNormal);
            object lf = Com.Get(pr, "ListFormat");
            if (Com.Int(Com.Get(lf, "ListType")) != 0) Com.Call(lf, "RemoveNumbers");
            Com.Set(Com.Get(pr, "ParagraphFormat"), "Alignment", 1);   // centrato
            object s1 = Com.Call(Com.Get(doc, "InlineShapes"), "AddPicture", file1, false, true, Com.Call(doc, "Range", pos, pos));
            Com.Call(Com.Call(doc, "Range", pos + 1, pos + 1), "InsertAfter", "  ");
            object s2 = Com.Call(Com.Get(doc, "InlineShapes"), "AddPicture", file2, false, true, Com.Call(doc, "Range", pos + 3, pos + 3));
            try
            {
                Com.Set(s1, "LockAspectRatio", -1);
                Com.Set(s2, "LockAspectRatio", -1);
                float w1 = Convert.ToSingle(Com.Get(s1, "Width"), CultureInfo.InvariantCulture), h1 = Convert.ToSingle(Com.Get(s1, "Height"), CultureInfo.InvariantCulture);
                float w2 = Convert.ToSingle(Com.Get(s2, "Width"), CultureInfo.InvariantCulture), h2 = Convert.ToSingle(Com.Get(s2, "Height"), CultureInfo.InvariantCulture);
                double a1 = w1 / Math.Max(1f, h1), a2 = w2 / Math.Max(1f, h2);
                double h = Math.Min(Math.Max(h1, h2), Math.Min(MaxHeightPt, (MaxWidthPt - 15) / (a1 + a2)));
                Com.Set(s1, "Height", (float)h);
                Com.Set(s2, "Height", (float)h);
            }
            catch (Exception ex) { Log.Error("Immagini affiancate nel Word", ex); }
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
        public static void InsertOrdered(object doc, List<IGrouping<string, NoteEntry>> byFile, List<string> remove = null)
        {
            object app = Com.Get(doc, "Application");
            SetHalfPage(doc);   // due annotazioni per pagina
            Undo(app, true);
            try
            {
                if (remove != null) foreach (string t in remove) RemoveOld(doc, t);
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
                        List<string> imgs = ChecklistNotes.Images(e);
                        if (imgs.Count > 0) KeepWithNext(doc, start);   // l'annotazione va nella pagina della sua immagine
                        if (imgs.Count == 1 || (imgs.Count == 2 && e.ImagesStacked)) foreach (string img in imgs) pos = Picture(doc, pos, img);
                        else if (imgs.Count == 2) pos = PicturePair(doc, pos, imgs[0], imgs[1]);
                    }
                }
            }
            finally { Undo(app, false); }
            Com.Call(doc, "Save");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Risultati della verifica: in alto l'esito di ogni regola raggruppato per sezione, in basso le anomalie delle
    /// regole selezionate raggruppate per regola. Selezionando anomalie, gli elementi vengono selezionati in Revit;
    /// doppio clic li inquadra; «Isola nella vista» li isola temporaneamente. L'ultima verifica di ogni progetto resta
    /// in memoria finché Revit è aperto; chiudendo la finestra si nasconde soltanto.
    /// </summary>
    internal sealed class ResultsForm : MpForm
    {
        private const int MaxRows = 5000;

        private static ResultsForm _instance;
        private static readonly Dictionary<string, CheckRun> _runs = new Dictionary<string, CheckRun>(StringComparer.OrdinalIgnoreCase);

        private readonly Label _summary;
        private readonly Label _notes;
        private readonly ListView _rules;
        private readonly ListView _issues;
        private readonly CheckBox _onlyErrors;
        private readonly CheckBox _showFalse;     // mostra anche le anomalie segnate come falsi positivi
        private readonly CheckBox _follow;
        private readonly Label _count;
        private readonly SplitContainer _split;
        private readonly Timer _selectTimer;
        private CheckRun _run;
        private bool _shown;
        private bool _splitSet;
        private bool _filling;
        private readonly TableLayoutPanel _root;      // tutto il contenuto: si sposta nella finestra delle annotazioni
        private readonly RoundButton _dockButton;
        private FlowLayoutPanel _buttons, _bar;
        private static IntPtr _owner;                 // finestra di Revit (per la prima comparsa dopo la barra)
        private static Control _dockHost;             // barra della finestra delle annotazioni che lo ospita (null = qui)
        // ordinamento delle anomalie: colonne in ordine di importanza (colonna, crescente); vuoto = priorità e poi
        // l'ordine della verifica. Clic su un'intestazione: solo quella colonna; Maiusc+clic: aggiunge la colonna
        private readonly List<KeyValuePair<int, bool>> _sort = new List<KeyValuePair<int, bool>>();
        private string[] _issueHeaders;
        private int _clickColumn = 6;   // colonna dell'ultimo clic sulle righe (di base «Valore»): la copia la usa

        public static CheckRun LastRun(string documentKey)
        {
            CheckRun r;
            return documentKey != null && _runs.TryGetValue(documentKey, out r) ? r : null;
        }

        public static void ShowRun(CheckRun run, IntPtr owner)
        {
            if (run == null) return;
            _runs[run.DocumentKey] = run;
            if (owner != IntPtr.Zero) _owner = owner;
            if (_instance == null || _instance.IsDisposed) _instance = new ResultsForm();
            _instance.Fill(run);
            ChecklistNotesForm.ResultsSelectionChanged();   // valori da inserire nelle annotazioni
            // aperti come barra nelle annotazioni: si mostrano lì
            if (Settings.Current.ResultsInNotes && ChecklistNotesForm.IsOpen && ChecklistNotesForm.ShowResultsBar()) return;
            Undock(false);   // barra chiusa o finestra delle annotazioni chiusa: i risultati tornano nella loro finestra
            if (!_instance.Visible)
            {
                if (owner != IntPtr.Zero && !_instance._shown) _instance.Show(new RevitWindow(owner));
                else _instance.Show();
                _instance._shown = true;
            }
            _instance.BringBack();
        }

        private ResultsForm()
        {
            Text = L.T("ModelProof – Risultati della verifica");
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1150, 780);
            MinimumSize = new Size(780, 500);
            ShowInTaskbar = false;

            var root = _root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            _summary = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Margin = new Padding(0, 0, 0, 4) };
            root.Controls.Add(_summary, 0, 0);
            _notes = new Label { AutoSize = true, ForeColor = Color.FromArgb(160, 90, 0), MaximumSize = new Size(1100, 0), Margin = new Padding(0, 0, 0, 6) };
            root.Controls.Add(_notes, 0, 1);

            _split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            _rules = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, ShowGroups = true };
            UiTheme.NoFlicker(_rules);
            _rules.Columns.Add(L.T("Regola"), 280);
            _rules.Columns.Add(L.T("Esito"), 110);
            _rules.Columns.Add(L.T("Controllati"), 85, HorizontalAlignment.Right);
            _rules.Columns.Add(L.T("Errori"), 70, HorizontalAlignment.Right);
            _rules.Columns.Add(L.T("Avvisi"), 70, HorizontalAlignment.Right);
            _rules.Columns.Add(L.T("Note"), 450);
            // cambiando regola la ListView manda due eventi (tolta la vecchia, scelta la nuova): senza attesa si riempiva
            // l'elenco due volte, la prima con TUTTE le anomalie (lento). Si aspetta che la selezione sia ferma.
            var rulesTimer = new Timer { Interval = 60 };
            _rules.SelectedIndexChanged += (s, e) => { if (_filling) return; rulesTimer.Stop(); rulesTimer.Start(); };
            rulesTimer.Tick += (s, e) =>
            {
                rulesTimer.Stop();
                if (_filling) return;
                FillIssues();
                // con le annotazioni aperte la voce della checklist segue la regola scelta ([CHECKLIST] del file regole)
                var rows = new List<Issue>();
                foreach (ListViewItem it in _rules.SelectedItems)
                {
                    var r = it.Tag as RuleResult;
                    if (r == null) continue;
                    List<Issue> bad = r.Issues.Where(i => !i.Ok && !i.FalsePositive).ToList();
                    rows.AddRange(bad.Count > 0 ? bad : r.Issues.Take(1).DefaultIfEmpty(new Issue { Rule = r.Rule.Name }));
                }
                if (rows.Count > 0) ChecklistNotesForm.VoceFromResults(rows);
                ChecklistNotesForm.ResultsSelectionChanged();
            };
            _split.Panel1.Controls.Add(_rules);

            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var bar = _bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true, Margin = new Padding(0, 6, 0, 2) };
            _onlyErrors = new CheckBox { Text = L.T("Solo errori"), AutoSize = true, Margin = new Padding(0, 4, 16, 0) };
            _onlyErrors.CheckedChanged += (s, e) => FillIssues();
            _follow = new CheckBox { Text = L.T("Seleziona nel modello"), AutoSize = true, Checked = true, Margin = new Padding(0, 4, 16, 0) };
            _count = new Label { AutoSize = true, Margin = new Padding(0, 6, 0, 0), ForeColor = UiTheme.Muted };
            // falsi positivi visibili di base (in grigio, in fondo a ogni regola): si tolgono dall'elenco solo a richiesta
            _showFalse = new CheckBox { Text = L.T("Mostra falsi positivi"), AutoSize = true, Margin = new Padding(0, 4, 16, 0), Visible = false, Checked = true };
            _showFalse.CheckedChanged += (s, e) => FillIssues();
            bar.Controls.Add(_onlyErrors);
            bar.Controls.Add(_showFalse);
            bar.Controls.Add(_follow);
            bar.Controls.Add(_count);
            bottom.Controls.Add(bar, 0, 0);

            _issues = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, ShowGroups = true, ShowItemToolTips = true };
            UiTheme.NoFlicker(_issues);
            _issues.Columns.Add(L.T("Gravità"), 70);
            _issues.Columns.Add(L.T("Modello"), 60);
            _issues.Columns.Add("ID", 80, HorizontalAlignment.Right);
            _issues.Columns.Add(L.T("Categoria"), 140);
            _issues.Columns.Add(L.T("Famiglia / tipo"), 240);
            _issues.Columns.Add(L.T("Campo"), 120);
            _issues.Columns.Add(L.T("Valore"), 160);
            _issues.Columns.Add(L.T("Stato"), 380);
            _issues.Columns.Add(L.T("File"), 300);
            _issueHeaders = _issues.Columns.Cast<ColumnHeader>().Select(h => h.Text).ToArray();
            _issues.ColumnClick += (s, e) =>
            {
                // clic: ordina solo per quella colonna (secondo clic: ordine inverso); Maiusc o Ctrl + clic: la aggiunge
                // come criterio successivo (se c'è già, ne inverte l'ordine)
                bool add = (Control.ModifierKeys & (Keys.Shift | Keys.Control)) != 0;
                int at = _sort.FindIndex(k => k.Key == e.Column);
                if (add)
                {
                    if (at >= 0) _sort[at] = new KeyValuePair<int, bool>(e.Column, !_sort[at].Value);
                    else _sort.Add(new KeyValuePair<int, bool>(e.Column, true));
                }
                else
                {
                    bool asc = !(_sort.Count == 1 && at == 0 && _sort[0].Value);
                    _sort.Clear();
                    _sort.Add(new KeyValuePair<int, bool>(e.Column, asc));
                }
                for (int c = 0; c < _issues.Columns.Count; c++)
                {
                    int k = _sort.FindIndex(x => x.Key == c);
                    _issues.Columns[c].Text = _issueHeaders[c] + (k < 0 ? "" : (_sort[k].Value ? " ▲" : " ▼") + (_sort.Count > 1 ? (k + 1).ToString() : ""));
                }
                FillIssues();
            };
            _issues.DoubleClick += (s, e) => Send(SelectedIssues(), ShowMode.Zoom);
            // le righe si trascinano nella finestra «Annotazioni checklist»
            _issues.ItemDrag += (s, e) =>
            {
                List<Issue> sel = SelectedIssues().Where(i => !i.Ok).ToList();
                if (sel.Count == 0) return;
                var data = new DataObject();
                data.SetData(ChecklistNotesForm.DragFormat, sel);
                ChecklistNotesForm.LastDrag = sel;   // per i campi WPF, che non leggono l'oggetto trascinato
                data.SetText(string.Join("\r\n", sel.Select(i => i.Message)));
                _issues.DoDragDrop(data, DragDropEffects.Copy);
            };
            // copia: clic destro su una cella → «Copia <colonna>» copia quella cella delle righe selezionate;
            // Ctrl+C copia la colonna dell'ultimo clic
            _issues.MouseDown += (s, e) =>
            {
                ListViewHitTestInfo hit = _issues.HitTest(e.Location);
                if (hit.Item == null) return;
                if (hit.SubItem != null) _clickColumn = hit.Item.SubItems.IndexOf(hit.SubItem);
                if (e.Button == MouseButtons.Right && !hit.Item.Selected)
                {
                    _issues.SelectedItems.Clear();
                    hit.Item.Selected = true;
                    hit.Item.Focused = true;
                }
            };
            var issueMenu = UiTheme.NewMenu();
            var copyCell = new ToolStripMenuItem();
            copyCell.Click += (s, e) => CopyColumn(_clickColumn, false);
            var copyInline = new ToolStripMenuItem();
            copyInline.Click += (s, e) => CopyColumn(_clickColumn, true);
            var copyRows = new ToolStripMenuItem(L.T("Copia righe"));
            copyRows.Click += (s, e) => CopyIssueRows();
            var copyIds = new ToolStripMenuItem(L.T("Copia ID (per «Seleziona per ID» di Revit)"));
            copyIds.Click += (s, e) => CopyIds();
            // righe di tipi e famiglie: gli ID dei tipi in Revit servono a poco, si copiano/selezionano le istanze
            var instAll = new ToolStripMenuItem(L.T("Copia ID di tutte le istanze"));
            instAll.Click += (s, e) => SetClipboard(string.Join(", ", InstanceIds(false)));
            var instOne = new ToolStripMenuItem(L.T("Copia ID di un'istanza per tipo"));
            instOne.Click += (s, e) => SetClipboard(string.Join(", ", InstanceIds(true)));
            var instSel = new ToolStripMenuItem(L.T("Seleziona tutte le istanze nel modello"));
            instSel.Click += (s, e) =>
            {
                List<long> ids = InstanceIds(false);
                if (_run == null || ids.Count == 0) return;
                _lastSent = new HashSet<long>(ids);
                ShowElementHandler.Request(_run.DocumentKey, ids, ShowMode.Select);
            };
            var instSep = new ToolStripSeparator();
            // avvisi sul locale (quota diversa, sguincio, From/To Room): ID dei locali citati
            var roomCopy = new ToolStripMenuItem(L.T("Copia ID dei locali citati"));
            roomCopy.Click += (s, e) => SetClipboard(string.Join(", ", RoomIdsOfSelection()));
            var roomSel = new ToolStripMenuItem(L.T("Seleziona i locali citati nel modello"));
            roomSel.Click += (s, e) =>
            {
                List<long> ids = RoomIdsOfSelection();
                if (_run == null || ids.Count == 0) return;
                _lastSent = new HashSet<long>(ids);
                ShowElementHandler.Request(_run.DocumentKey, ids, ShowMode.Select);
            };
            var zoomItem = new ToolStripMenuItem(L.T("Inquadra"));
            zoomItem.Click += (s, e) => Send(SelectedIssues(), ShowMode.Zoom);
            // falsi positivi: si ricordano per il modello finché il controllo dà lo stesso risultato
            var fpMark = new ToolStripMenuItem(L.T("Segna come falso positivo…"));
            fpMark.Click += (s, e) => MarkFalsePositive(true);
            var fpUnmark = new ToolStripMenuItem(L.T("Non è un falso positivo"));
            fpUnmark.Click += (s, e) => MarkFalsePositive(false);
            var fpElement = new ToolStripMenuItem(L.T("Escludi l'elemento da tutti i controlli…"));
            fpElement.Click += (s, e) => ExcludeElements();
            issueMenu.Items.AddRange(new ToolStripItem[] { copyCell, copyInline, copyRows, copyIds, instSep, instAll, instOne, instSel, roomCopy, roomSel, new ToolStripSeparator(), zoomItem,
                new ToolStripSeparator(), fpMark, fpUnmark, fpElement });
            issueMenu.Opening += (s, e) =>
            {
                if (_issues.SelectedItems.Count == 0) { e.Cancel = true; return; }
                int c = Math.Max(0, Math.Min(_clickColumn, _issueHeaders.Length - 1));
                string head = _issueHeaders[c];
                string cell = _issues.SelectedItems.Count == 1 && c < _issues.SelectedItems[0].SubItems.Count ? _issues.SelectedItems[0].SubItems[c].Text : "";
                bool many = _issues.SelectedItems.Count > 1;
                copyCell.Text = !many
                    ? L.F("Copia «{0}»", cell.Length > 50 ? cell.Substring(0, 50) + "…" : cell)
                    : L.F("Copia «{0}» in colonna (uno per riga)", head);
                copyCell.Enabled = many || cell.Length > 0;
                copyInline.Text = L.F("Copia «{0}» in riga (separati da virgola)", head);
                copyInline.Visible = many;
                var selIssues = SelectedIssues().Where(i => !i.Ok).ToList();
                fpMark.Visible = selIssues.Any(i => !i.FalsePositive);
                fpUnmark.Visible = selIssues.Any(i => i.FalsePositive);
                fpMark.Text = selIssues.Count(i => !i.FalsePositive) > 1 ? L.F("Segna {0} anomalie come falsi positivi…", selIssues.Count(i => !i.FalsePositive)) : L.T("Segna come falso positivo…");
                int elems = selIssues.Where(FalsePositives.CanExclude).Select(i => i.File + "|" + i.ElementId).Distinct().Count();
                fpElement.Visible = elems > 0;
                fpElement.Text = elems > 1 ? L.F("Escludi {0} elementi da tutti i controlli…", elems) : L.T("Escludi l'elemento da tutti i controlli…");
                bool types = SelectedIssues().Any(i => i.InstanceIds != null);
                int rooms = RoomIdsOfSelection().Count;
                roomCopy.Visible = roomSel.Visible = rooms > 0;
                roomCopy.Text = L.F("Copia ID dei locali citati ({0})", rooms);
                instAll.Visible = instOne.Visible = instSel.Visible = types;
                instSep.Visible = types || rooms > 0;
                if (types)
                {
                    int n = InstanceIds(false).Count;
                    instAll.Text = L.F("Copia ID di tutte le istanze ({0})", n);
                    instOne.Text = L.F("Copia ID di un'istanza per tipo ({0})", InstanceIds(true).Count);
                    instAll.Enabled = instOne.Enabled = instSel.Enabled = n > 0;
                }
            };
            _issues.ContextMenuStrip = issueMenu;
            _issues.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.C) { CopyColumn(_clickColumn, e.Shift); e.Handled = true; return; }
                if (e.KeyCode == Keys.Enter) Send(SelectedIssues(), ShowMode.Zoom);
                else if (e.Control && e.KeyCode == Keys.A) { foreach (ListViewItem it in _issues.Items) it.Selected = true; }
            };
            // selezionando righe gli elementi si selezionano anche in Revit (con un attimo di ritardo, per non
            // mandare una richiesta a ogni riga mentre si scorre con le frecce)
            _selectTimer = new Timer { Interval = 300 };
            _selectTimer.Tick += (s, e) =>
            {
                _selectTimer.Stop();
                if (_follow.Checked && _issues.SelectedItems.Count > 0) Send(SelectedIssues(), ShowMode.Select);
                if (_issues.SelectedItems.Count > 0) ChecklistNotesForm.VoceFromResults(SelectedIssues().Where(i => !i.Ok).ToList());
                ChecklistNotesForm.ResultsSelectionChanged();
            };
            _issues.SelectedIndexChanged += (s, e) => { if (_filling) return; _selectTimer.Stop(); _selectTimer.Start(); };
            bottom.Controls.Add(_issues, 0, 1);
            _split.Panel2.Controls.Add(bottom);
            root.Controls.Add(_split, 0, 2);

            var buttons = _buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.RightToLeft, WrapContents = true, Margin = new Padding(0, 8, 0, 0) };
            var close = new RoundButton { Text = L.T("Chiudi"), AutoSize = true };
            close.Click += (s, e) => { if (_dockHost != null) ChecklistNotesForm.HideResultsBar(); else Hide(); };
            // da finestra a barra nelle annotazioni e viceversa
            _dockButton = new RoundButton { AutoSize = true };
            _dockButton.Click += (s, e) =>
            {
                if (_dockHost != null) { ChecklistNotesForm.HideResultsBar(); Undock(true); Settings.Current.ResultsInNotes = false; Settings.Current.Save(); }
                else if (!ChecklistNotesForm.ShowResultsBar()) MessageBox.Show(DialogOwner, L.T("Apri prima la finestra delle annotazioni della checklist."), "ModelProof", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            UpdateDockButton();
            var excel = new RoundButton { Text = L.T("Esporta Excel..."), AutoSize = true };
            excel.Click += (s, e) => ExportExcel();
            var csv = new RoundButton { Text = L.T("CSV..."), AutoSize = true };
            csv.Click += (s, e) => ExportCsv();
            var reset = new RoundButton { Text = L.T("Ripristina vista"), AutoSize = true };
            reset.Click += (s, e) => { if (_run != null) ShowElementHandler.Request(_run.DocumentKey, new long[0], ShowMode.Reset); };
            var isolate = new RoundButton { Text = L.T("Isola nella vista"), AutoSize = true };
            isolate.Click += (s, e) => Send(SelectedOrVisible(), ShowMode.Isolate);
            var zoom = new RoundButton { Text = L.T("Inquadra"), AutoSize = true };
            zoom.Click += (s, e) => Send(SelectedOrVisible(), ShowMode.Zoom);
            var coords = new RoundButton { Text = L.T("Coordinate..."), AutoSize = true };
            coords.Click += (s, e) => { if (_run != null) using (var f = new CoordinatesForm(_run)) f.ShowDialog(DialogOwner); };
            var select = new RoundButton { Text = L.T("Seleziona tutte"), AutoSize = true };
            select.Click += (s, e) => Send(VisibleIssues(), ShowMode.Select);
            buttons.Controls.Add(close);
            buttons.Controls.Add(_dockButton);
            buttons.Controls.Add(excel);
            buttons.Controls.Add(csv);
            buttons.Controls.Add(coords);
            buttons.Controls.Add(reset);
            buttons.Controls.Add(isolate);
            buttons.Controls.Add(zoom);
            buttons.Controls.Add(select);
            root.Controls.Add(buttons, 0, 3);
            CancelButton = close;

            // si adatta alla larghezza (finestra o barra nelle annotazioni): testi che vanno a capo, pulsanti su più
            // righe, colonne che si stringono e, se non basta, si nascondono le meno importanti
            root.Resize += (s, e) => FitWidth();
            _rules.Resize += (s, e) => FitColumns(_rules, RuleCols, RuleMin, 5, RuleDrop);
            _issues.Resize += (s, e) => FitColumns(_issues, IssueCols, IssueMin, 7, IssueDrop);

            UiTheme.Apply(this);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // la divisione si imposta quando la finestra ha la sua altezza (prima darebbe errore)
            SetSplit();
        }

        // ------------------------------------------------------------------ adattamento alla larghezza

        private static readonly int[] RuleCols = { 280, 110, 85, 70, 70, 450 }, RuleMin = { 150, 50, 62, 48, 52, 120 };
        private static readonly int[] IssueCols = { 70, 60, 80, 140, 240, 120, 160, 380, 300 }, IssueMin = { 48, 44, 62, 90, 120, 80, 90, 180, 120 };
        private static readonly int[] RuleDrop = { }, IssueDrop = { 8, 0, 1, 5 };
        private bool _fitting;
        private readonly Dictionary<ListView, int> _contentWidth = new Dictionary<ListView, int>();

        /// <summary>Larghezza che serve al testo più lungo della colonna (per non tagliare messaggi e note).</summary>
        private int ContentWidth(ListView lv, int col)
        {
            int w;
            if (_contentWidth.TryGetValue(lv, out w)) return w;
            w = 0;
            // si misurano solo i testi diversi, dai più lunghi (i messaggi si ripetono: prima si misuravano migliaia di righe)
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ListViewItem it in lv.Items)
                if (col < it.SubItems.Count) seen.Add(it.SubItems[col].Text ?? "");
            foreach (string t in seen.OrderByDescending(x => x.Length).Take(40))
                w = Math.Max(w, TextRenderer.MeasureText(t, lv.Font).Width + 14);
            w = Math.Min(w, 1400);
            _contentWidth[lv] = w;
            return w;
        }

        private void FitWidth()
        {
            int w = _root.ClientSize.Width - _root.Padding.Horizontal - 4;
            if (w < 100) return;
            _summary.MaximumSize = new Size(w, 0);
            _notes.MaximumSize = new Size(w, 0);
            _buttons.MaximumSize = new Size(w, 0);
            _bar.MaximumSize = new Size(w, 0);
        }

        /// <summary>
        /// Colonne come sempre (larghezze di base, niente di tagliato o nascosto); la colonna <paramref name="fill"/>
        /// (messaggi, note) è larga quanto il testo più lungo e, se avanza spazio, lo prende tutto. Se non ci sta tutto
        /// c'è la barra per scorrere in orizzontale.
        /// </summary>
        private void FitColumns(ListView lv, int[] design, int[] min, int fill, int[] drop)
        {
            if (_fitting || lv.Columns.Count != design.Length) return;
            // larghezza senza contare la barra di scorrimento verticale (c'è o non c'è a seconda delle righe): se dipendesse
            // dalla barra, cambiare la colonna farebbe comparire o sparire le barre e così via, all'infinito (sfarfallio)
            int avail = lv.Width - SystemInformation.VerticalScrollBarWidth - SystemInformation.Border3DSize.Width * 2 - 4;
            if (avail < 100) return;
            _fitting = true;
            try
            {
                int others = 0;
                for (int i = 0; i < design.Length; i++) if (i != fill) others += design[i];
                int w = Math.Max(design[fill], Math.Max(ContentWidth(lv, fill), avail - others));
                if (Math.Abs(lv.Columns[fill].Width - w) > 2)
                {
                    lv.BeginUpdate();
                    lv.Columns[fill].Width = w;
                    lv.EndUpdate();
                }
            }
            finally { _fitting = false; }
        }

        // ------------------------------------------------------------------ barra nella finestra delle annotazioni

        /// <summary>Verifica mostrata ora (null se nessuna).</summary>
        public static CheckRun CurrentRun { get { return _instance != null && !_instance.IsDisposed ? _instance._run : null; } }

        /// <summary>Righe selezionate ora nell'elenco delle anomalie (vuoto se nessuna).</summary>
        public static List<Issue> SelectedRows()
        {
            if (_instance == null || _instance.IsDisposed) return new List<Issue>();
            return _instance.SelectedIssues().Where(i => !i.Ok).ToList();
        }

        public static bool HasRun { get { return _instance != null && !_instance.IsDisposed && _instance._run != null; } }
        public static bool Docked { get { return _dockHost != null; } }

        /// <summary>Sposta il contenuto nella barra delle annotazioni (la finestra si nasconde). False se non c'è una verifica.</summary>
        internal static bool DockInto(Control host)
        {
            if (!HasRun || host == null) return false;
            ResultsForm f = _instance;
            if (_dockHost == host) return true;
            f.Hide();
            f._root.Padding = new Padding(8, 8, 6, 8);
            host.Controls.Add(f._root);
            _dockHost = host;
            f.UpdateDockButton();
            if (!f._splitSet) host.Resize += (s, e) => { if (_dockHost == host) f.SetSplit(); };
            f.SetSplit();
            return true;
        }

        /// <summary>Riporta il contenuto nella sua finestra (mostrata se <paramref name="show"/>).</summary>
        internal static void Undock(bool show)
        {
            if (_dockHost == null) return;
            _dockHost = null;
            ResultsForm f = _instance;
            if (f == null || f.IsDisposed) return;
            f._root.Padding = new Padding(10);
            f.Controls.Add(f._root);
            f.UpdateDockButton();
            if (show)
            {
                if (!f.Visible)
                {
                    if (_owner != IntPtr.Zero && !f._shown) f.Show(new RevitWindow(_owner)); else f.Show();
                    f._shown = true;
                }
                f.BringBack();
            }
        }

        private void SetSplit()
        {
            if (_splitSet || _split.Height < 200) return;
            _splitSet = true;
            try { _split.SplitterDistance = Math.Max(140, Math.Min(300, _split.Height * 2 / 5)); } catch { }
        }

        private void UpdateDockButton()
        {
            _dockButton.Text = _dockHost != null ? L.T("⧉ In una finestra a parte") : L.T("⇤ Nelle annotazioni");
        }

        /// <summary>Proprietario delle finestre di dialogo: la finestra delle annotazioni quando il contenuto è lì.</summary>
        private IWin32Window DialogOwner { get { Form f = _dockHost != null ? _dockHost.FindForm() : null; return f ?? (IWin32Window)this; } }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------------ riempimento

        private void Fill(CheckRun run)
        {
            _run = run;
            ModelInfo m = run.Model;
            _summary.Text = L.F("{0}  –  modello {1}, edificio {2}  –  {3} errori, {4} avvisi  –  {5:dd/MM/yyyy HH:mm}, {6:F1} s",
                m.FileName, m.RoleText, m.Building ?? "?", run.Errors, run.Warnings, run.When, run.Seconds)
                + (run.FalsePositives > 0 ? "  –  " + L.F("{0} falsi positivi", run.FalsePositives) : "");
            _showFalse.Visible = run.FalsePositives > 0;
            _showFalse.Text = L.F("Mostra falsi positivi ({0})", run.FalsePositives);
            _summary.ForeColor = run.Errors == 0 ? Color.FromArgb(30, 120, 60) : Color.FromArgb(190, 40, 40);
            _notes.Text = string.Join("\n", run.Notes);
            _notes.Visible = run.Notes.Count > 0;

            _filling = true;
            _rules.BeginUpdate();
            _rules.Items.Clear();
            _rules.Groups.Clear();
            var groups = new Dictionary<string, ListViewGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (RuleResult r in run.Results)
            {
                string chapter = r.Rule.Chapter ?? r.Rule.Name;
                ListViewGroup g;
                if (!groups.TryGetValue(chapter, out g))
                {
                    g = new ListViewGroup(chapter, chapter);
                    groups[chapter] = g;
                    _rules.Groups.Add(g);
                }
                var it = new ListViewItem(r.Rule.Name, g) { Tag = r };
                it.SubItems.Add(Outcome(r));
                it.SubItems.Add(r.Skipped ? "" : r.Checked.ToString());
                it.SubItems.Add(r.Skipped ? "" : r.Errors.ToString());
                it.SubItems.Add(r.Skipped ? "" : r.Warnings.ToString());
                it.SubItems.Add(r.Note ?? "");
                if (r.Skipped || (r.Note != null && r.Checked == 0)) it.ForeColor = UiTheme.Muted;
                else if (r.Errors > 0) it.ForeColor = Color.FromArgb(190, 40, 40);
                else if (r.Warnings > 0) it.ForeColor = Color.FromArgb(160, 90, 0);
                else it.ForeColor = Color.FromArgb(30, 120, 60);
                _rules.Items.Add(it);
            }
            // intestazioni delle sezioni con i totali
            foreach (var kv in groups)
            {
                var results = run.Results.Where(r => string.Equals(r.Rule.Chapter ?? r.Rule.Name, kv.Key, StringComparison.OrdinalIgnoreCase)).ToList();
                kv.Value.Header = L.F("{0}  –  {1} errori, {2} avvisi", kv.Key, results.Sum(r => r.Errors), results.Sum(r => r.Warnings));
            }
            _rules.EndUpdate();
            _filling = false;
            _contentWidth.Remove(_rules);
            FitColumns(_rules, RuleCols, RuleMin, 5, RuleDrop);
            FillIssues();
        }

        /// <summary>Esito della regola come nella checklist: SI, PARZIALE (pochi oggetti con errori), NO.</summary>
        private string Outcome(RuleResult r)
        {
            return OutcomeText(r, _run != null ? _run.PartialThreshold : 20);
        }

        public static string OutcomeText(RuleResult r, double threshold)
        {
            if (r.Skipped) return L.T("non si applica");
            if (r.Note != null && r.Checked == 0 && r.Issues.Count == 0) return L.T("non eseguita");
            if (r.Errors == 0) return r.Warnings > 0 ? L.T("SI (avvisi)") : "SI";
            if (r.Checked == 0) return "NO";
            double share = 100.0 * r.FailedObjects / r.Checked;
            return share < threshold ? "PARZIALE" : "NO";
        }

        private List<Issue> VisibleIssues()
        {
            if (_run == null) return new List<Issue>();
            var selected = _rules.SelectedItems.Cast<ListViewItem>().Select(i => (RuleResult)i.Tag).ToList();
            IEnumerable<RuleResult> source = selected.Count > 0 ? selected : _run.Results;
            IEnumerable<Issue> all = source.SelectMany(r => r.Issues);
            if (_onlyErrors.Checked) all = all.Where(i => i.Error);
            if (!_showFalse.Checked) all = all.Where(i => !i.FalsePositive);
            // criteri scelti nell'ordine; se la gravità non è tra questi viene prima di tutti (errori, non in elenco,
            // avvisi, OK). OrderBy è stabile: a parità resta l'ordine della verifica
            var keys = new List<KeyValuePair<int, bool>>(_sort);
            if (!keys.Any(k => k.Key == 0)) keys.Insert(0, new KeyValuePair<int, bool>(0, true));
            IOrderedEnumerable<Issue> ordered = null;
            foreach (var k in keys)
                ordered = Then(ordered, all, k.Key, k.Value);
            // anomalie, poi falsi positivi, poi le righe OK (ordine stabile: dentro ognuno resta quello scelto)
            return ordered.OrderBy(i => i.Ok ? 2 : i.FalsePositive ? 1 : 0).ToList();
        }

        private static IOrderedEnumerable<Issue> Then(IOrderedEnumerable<Issue> sofar, IEnumerable<Issue> all, int column, bool asc)
        {
            if (column == 0)
            {
                Func<Issue, int> k = i => i.Priority;
                return sofar == null ? (asc ? all.OrderBy(k) : all.OrderByDescending(k)) : (asc ? sofar.ThenBy(k) : sofar.ThenByDescending(k));
            }
            if (column == 2)
            {
                Func<Issue, long> k = i => i.ElementId;
                return sofar == null ? (asc ? all.OrderBy(k) : all.OrderByDescending(k)) : (asc ? sofar.ThenBy(k) : sofar.ThenByDescending(k));
            }
            Func<Issue, string> key = SortKey(column);
            StringComparer cmp = StringComparer.CurrentCultureIgnoreCase;
            return sofar == null ? (asc ? all.OrderBy(key, cmp) : all.OrderByDescending(key, cmp))
                                 : (asc ? sofar.ThenBy(key, cmp) : sofar.ThenByDescending(key, cmp));
        }

        private static Func<Issue, string> SortKey(int column)
        {
            switch (column)
            {
                case 1: return i => i.Role ?? "";
                case 3: return i => i.Category ?? "";
                case 4: return i => i.FamilyType ?? "";
                case 5: return i => i.Field ?? "";
                case 6: return i => i.Value ?? "";
                case 8: return i => i.File ?? "";
                default: return i => i.Message ?? "";
            }
        }

        /// <summary>
        /// Testo di una colonna delle righe selezionate (vuote escluse): in colonna uno per riga, nell'ordine delle righe;
        /// in riga separati da virgola e senza doppioni (come gli ID per «Seleziona per ID» di Revit).
        /// </summary>
        private void CopyColumn(int column, bool inline)
        {
            var values = _issues.SelectedItems.Cast<ListViewItem>()
                .Select(it => column >= 0 && column < it.SubItems.Count ? it.SubItems[column].Text : "")
                .Where(v => v.Length > 0).ToList();
            SetClipboard(inline ? string.Join(", ", values.Distinct()) : string.Join(Environment.NewLine, values));
        }

        /// <summary>
        /// ID degli elementi delle righe selezionate, senza doppioni e separati da virgola: si incollano così come sono in
        /// Gestisci → ID di selezione → Seleziona per ID.
        /// </summary>
        private void CopyIds()
        {
            var ids = SelectedIssues().Where(i => i.ElementId >= 0).Select(i => i.ElementId).Distinct().ToList();
            SetClipboard(string.Join(", ", ids));
        }

        private List<long> RoomIdsOfSelection()
        {
            return SelectedIssues().Where(i => i.RoomIds != null).SelectMany(i => i.RoomIds).Distinct().ToList();
        }

        /// <summary>Istanze dei tipi/famiglie delle righe selezionate (una per tipo o tutte), senza doppioni.</summary>
        private List<long> InstanceIds(bool onePerType)
        {
            var ids = new List<long>();
            var seen = new HashSet<long>();
            foreach (Issue i in SelectedIssues())
            {
                if (i.InstanceIds == null || i.InstanceIds.Count == 0) continue;
                IEnumerable<long> take = onePerType ? new[] { i.ShowId >= 0 && i.InstanceIds.Contains(i.ShowId) ? i.ShowId : i.InstanceIds[0] } : (IEnumerable<long>)i.InstanceIds;
                foreach (long id in take) if (seen.Add(id)) ids.Add(id);
            }
            return ids;
        }

        /// <summary>Righe selezionate con tutte le colonne, separate da tabulazioni (si incollano in Excel).</summary>
        private void CopyIssueRows()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(string.Join("\t", _issueHeaders));
            foreach (ListViewItem it in _issues.SelectedItems)
                sb.AppendLine(string.Join("\t", it.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(x => x.Text)));
            SetClipboard(sb.ToString());
        }

        private static void SetClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); }
            catch (Exception ex) { Log.Error("Copia", ex); }
        }

        private List<Issue> SelectedIssues()
        {
            return _issues.SelectedItems.Cast<ListViewItem>().Select(i => (Issue)i.Tag).ToList();
        }

        private List<Issue> SelectedOrVisible()
        {
            List<Issue> sel = SelectedIssues();
            return sel.Count > 0 ? sel : VisibleIssues();
        }

        private void Send(List<Issue> issues, ShowMode mode)
        {
            if (_run == null || issues.Count == 0) return;
            _lastSent = new HashSet<long>(issues.Select(i => i.ShowId).Where(id => id >= 0));
            ShowElementHandler.Request(_run.DocumentKey, issues.Select(i => i.ShowId), mode);
        }

        private HashSet<long> _lastSent = new HashSet<long>();

        /// <summary>
        /// Selezione cambiata in Revit: si selezionano le righe degli stessi elementi (per ID dell'elemento o di quello
        /// mostrato) e si porta in vista la prima. Si ignora la selezione fatta da questa finestra.
        /// </summary>
        public static void SyncFromRevit(string documentKey, ICollection<long> ids)
        {
            ResultsForm f = _instance;
            if (f == null || f.IsDisposed || !f.Visible || f._run == null || ids == null || ids.Count == 0) return;
            if (!string.Equals(f._run.DocumentKey, documentKey, StringComparison.OrdinalIgnoreCase)) return;
            if (f._lastSent.SetEquals(ids)) return;
            var set = new HashSet<long>(ids);
            var hits = f._issues.Items.Cast<ListViewItem>().Where(it =>
            {
                var i = (Issue)it.Tag;
                return set.Contains(i.ElementId) || set.Contains(i.ShowId);
            }).ToList();
            if (hits.Count == 0) return;
            f._filling = true;
            try
            {
                f._issues.SelectedItems.Clear();
                foreach (ListViewItem it in hits) it.Selected = true;
                hits[0].Focused = true;
                hits[0].EnsureVisible();
            }
            finally { f._filling = false; }
        }

        private void FillIssues()
        {
            List<Issue> list = VisibleIssues();
            _filling = true;
            _issues.BeginUpdate();
            _issues.Items.Clear();
            _issues.Groups.Clear();
            var groups = new Dictionary<string, ListViewGroup>(StringComparer.Ordinal);
            foreach (Issue i in list.Take(MaxRows))
            {
                ListViewGroup g;
                if (!groups.TryGetValue(i.Rule, out g))
                {
                    int n = list.Count(x => x.Rule == i.Rule && !x.Ok && !x.FalsePositive);
                    int d = list.Count(x => x.Rule == i.Rule && x.Ok);
                    int fp = list.Count(x => x.Rule == i.Rule && !x.Ok && x.FalsePositive);
                    g = new ListViewGroup(i.Rule, (d == 0 ? L.F("{0}  –  {1} anomalie", i.Rule, n) : L.F("{0}  –  {1} anomalie, {2} OK", i.Rule, n, d))
                        + (fp > 0 ? ", " + L.F("{0} falsi positivi", fp) : ""));
                    groups[i.Rule] = g;
                    _issues.Groups.Add(g);
                }
                var it = new ListViewItem(i.FalsePositive ? L.F("{0} – falso positivo", i.LevelText) : i.LevelText, g) { Tag = i,
                    ToolTipText = i.Message + (string.IsNullOrEmpty(i.File) ? "" : "\n" + i.File)
                        + (i.FalsePositive ? "\n" + L.T("Falso positivo") + ((i.FalseReason ?? "").Length > 0 ? ": " + i.FalseReason : "") : "") };
                it.SubItems.Add(i.Role);
                it.SubItems.Add(i.ElementId >= 0 ? i.ElementId.ToString() : "");
                it.SubItems.Add(i.Category);
                it.SubItems.Add(i.FamilyType);
                it.SubItems.Add(i.Field);
                it.SubItems.Add(i.Value);
                it.SubItems.Add(i.Message);
                it.SubItems.Add(i.File);
                it.ForeColor = i.FalsePositive ? UiTheme.Muted : i.Priority == 0 ? Color.FromArgb(190, 40, 40) : i.Priority == 1 ? Color.FromArgb(120, 60, 170) : i.Priority == 2 ? Color.FromArgb(160, 90, 0) : Color.FromArgb(30, 120, 60);
                _issues.Items.Add(it);
            }
            _issues.EndUpdate();
            _filling = false;
            _contentWidth.Remove(_issues);
            FitColumns(_issues, IssueCols, IssueMin, 7, IssueDrop);
            _count.Text = list.Count > MaxRows
                ? L.F("{0} anomalie, mostrate le prime {1} (tutte nell'Excel). Doppio clic: inquadra.", list.Count, MaxRows)
                : L.F("{0} anomalie. Doppio clic: inquadra; Ctrl+A: tutte; Maiusc+clic su un'intestazione: ordina anche per quella colonna.", list.Count);
        }

        /// <summary>
        /// Segna (o toglie) come falso positivo le anomalie selezionate: si ricordano per questo modello e alle prossime
        /// verifiche restano segnate finché il controllo dà lo stesso risultato (valore e messaggio uguali).
        /// </summary>
        private void MarkFalsePositive(bool mark)
        {
            if (_run == null) return;
            List<Issue> sel = SelectedIssues().Where(i => !i.Ok && i.FalsePositive != mark).ToList();
            if (sel.Count == 0) return;
            string reason = "";
            if (mark)
            {
                reason = AskReason(sel.Count);
                if (reason == null) return;
            }
            try { FalsePositives.Set(_run, sel, mark, reason); }
            catch (Exception ex) { Log.Error("Falsi positivi", ex); return; }
            Log.Write("Verifica", (mark ? "segnate come falsi positivi: " : "tolte dai falsi positivi: ") + sel.Count);
            // totali, esiti e righe aggiornati; le regole scelte restano scelte
            var chosen = new HashSet<object>(_rules.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag));
            int top = _issues.TopItem != null ? _issues.TopItem.Index : 0;
            Fill(_run);
            if (chosen.Count > 0)
            {
                _filling = true;
                foreach (ListViewItem it in _rules.Items) it.Selected = chosen.Contains(it.Tag);
                _filling = false;
                FillIssues();
            }
            if (_issues.Items.Count > 0) try { _issues.TopItem = _issues.Items[Math.Min(top, _issues.Items.Count - 1)]; } catch { }
        }

        /// <summary>Esclude da tutti i controlli gli elementi delle anomalie selezionate (falso positivo per ogni regola).</summary>
        private void ExcludeElements()
        {
            if (_run == null) return;
            List<Issue> sel = SelectedIssues().Where(FalsePositives.CanExclude).ToList();
            if (sel.Count == 0) return;
            string reason = AskReason(sel.Select(i => i.File + "|" + i.ElementId).Distinct().Count());
            if (reason == null) return;
            int n;
            try { n = FalsePositives.ExcludeElements(_run, sel, reason); }
            catch (Exception ex) { Log.Error("Falsi positivi", ex); return; }
            Log.Write("Verifica", "elementi esclusi da tutti i controlli: " + n);
            var chosen = new HashSet<object>(_rules.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag));
            int top = _issues.TopItem != null ? _issues.TopItem.Index : 0;
            Fill(_run);
            if (chosen.Count > 0)
            {
                _filling = true;
                foreach (ListViewItem it in _rules.Items) it.Selected = chosen.Contains(it.Tag);
                _filling = false;
                FillIssues();
            }
            if (_issues.Items.Count > 0) try { _issues.TopItem = _issues.Items[Math.Min(top, _issues.Items.Count - 1)]; } catch { }
        }

        /// <summary>Motivo (facoltativo) del falso positivo; null = annullato.</summary>
        private string AskReason(int count)
        {
            using (var dlg = new MpForm { Text = L.T("ModelProof – Falso positivo"), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink })
            {
                var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Padding = new Padding(14), WrapContents = false };
                root.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(0, 0, 0, 8),
                    Text = L.F("{0} anomalie come falsi positivi: non contano negli errori e avvisi e alle prossime verifiche restano segnate, finché il controllo dà lo stesso risultato (se cambia il valore o il messaggio, tornano anomalie).", count) });
                root.Controls.Add(new Label { AutoSize = true, Text = L.T("Motivo (facoltativo, va anche nell'Excel):") });
                var box = new TextBox { Width = 460 };
                root.Controls.Add(box);
                var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Width = 460, Margin = new Padding(0, 10, 0, 0) };
                var ok = new RoundButton { Text = L.T("Segna"), AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new RoundButton { Text = L.T("Annulla"), AutoSize = true, DialogResult = DialogResult.Cancel };
                buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
                root.Controls.Add(buttons);
                dlg.Controls.Add(root);
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                UiTheme.Apply(dlg, ok);
                return dlg.ShowDialog(DialogOwner) == DialogResult.OK ? box.Text.Trim() : null;
            }
        }

        // ------------------------------------------------------------------ esportazione

        private string DefaultName(string ext)
        {
            return _run.Model.FileName + "_ModelProof_" + _run.When.ToString("yyyyMMdd_HHmm") + ext;
        }

        /// <summary>Excel con un foglio di sintesi e un foglio per ogni sezione con anomalie.</summary>
        private void ExportExcel()
        {
            if (_run == null) return;
            using (var dlg = new SaveFileDialog { Title = L.T("Esporta i risultati"), Filter = "Excel (*.xlsx)|*.xlsx", FileName = DefaultName(".xlsx") })
            {
                if (dlg.ShowDialog(DialogOwner) != DialogResult.OK) return;
                try
                {
                    ReportWriter.WriteExcel(_run, dlg.FileName);
                    Log.Write("Verifica", "esportato " + Path.GetFileName(dlg.FileName));
                }
                catch (Exception ex)
                {
                    Log.Error("Esporta Excel", ex);
                    MessageBox.Show(DialogOwner, ex.Message, "ModelProof", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void ExportCsv()
        {
            if (_run == null) return;
            using (var dlg = new SaveFileDialog { Title = L.T("Esporta le anomalie"), Filter = "CSV (*.csv)|*.csv", FileName = DefaultName(".csv") })
            {
                if (dlg.ShowDialog(DialogOwner) != DialogResult.OK) return;
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine(string.Join(";", new[] { L.T("Sezione"), L.T("Regola"), L.T("Gravità"), L.T("Tipo"), L.T("Modello"), L.T("File"), "ID", L.T("Categoria"), L.T("Famiglia / tipo"), L.T("Campo"), L.T("Valore"), L.T("Stato"), L.T("Falso positivo") }.Select(Csv)));
                    foreach (RuleResult r in _run.Results)
                        foreach (Issue i in r.Issues.Where(x => !x.Ok))
                            sb.AppendLine(string.Join(";", new[]
                            {
                                r.Rule.Chapter, i.Rule, i.LevelText, ReportWriter.KindText(i.Kind), i.Role, i.File, i.ElementId >= 0 ? i.ElementId.ToString() : "",
                                i.Category, i.FamilyType, i.Field, i.Value, i.Message,
                                i.FalsePositive ? (i.FalseReason ?? "").Length > 0 ? i.FalseReason : L.T("sì") : ""
                            }.Select(Csv)));
                    File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                    Log.Write("Verifica", "esportate " + _run.Results.Sum(r => r.Issues.Count(x => !x.Ok)) + " anomalie in " + Path.GetFileName(dlg.FileName));
                }
                catch (Exception ex)
                {
                    Log.Error("Esporta CSV", ex);
                    MessageBox.Show(DialogOwner, ex is IOException ? L.F("Non riesco a scrivere «{0}»: forse è aperto in Excel. Chiudilo o scegli un altro nome e riprova.", Path.GetFileName(dlg.FileName)) : ex.Message, "ModelProof", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private static string Csv(string s)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ");
            return s.IndexOfAny(new[] { ';', '"' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        private sealed class RevitWindow : IWin32Window
        {
            public RevitWindow(IntPtr h) { Handle = h; }
            public IntPtr Handle { get; private set; }
        }
    }
}

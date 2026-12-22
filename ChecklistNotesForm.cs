using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Finestra flottante «Annotazioni checklist»: resta aperta sopra Revit mentre si seleziona nel modello. Si sceglie
    /// la voce della checklist, il tema e il file; gli elementi selezionati (anche nei collegamenti) o le righe
    /// trascinate dai risultati della verifica diventano annotazioni («muri ID: …»), raggruppate per file e tema come le
    /// scrive l'utente. «Scrivi nella checklist» le aggiunge in coda alle celle del file Excel (testo a mano conservato).
    /// </summary>
    internal sealed partial class ChecklistNotesForm : MpForm
    {
        public const string DragFormat = "ModelProof.Issues";
        /// <summary>Ultime righe trascinate dai risultati.</summary>
        public static List<Issue> LastDrag;

        private static ChecklistNotesForm _instance;
        /// <summary>Chiusura di Revit: chiude la finestra e lascia Word ed Excel.</summary>
        public static void Shutdown()
        {
            try { ResultsForm.Undock(false); } catch (Exception) { }   // il contenuto dei risultati non va distrutto con questa finestra
            try { if (_instance != null && !_instance.IsDisposed) _instance.Dispose(); } catch (Exception) { }
            _instance = null;
            Com.Release();
        }

        /// <summary>
        /// Modello attivo in Revit cambiato (vista di un altro documento) con la finestra aperta: si segue il nuovo
        /// modello (etichetta del file e checklist), dopo l'evento di Revit.
        /// </summary>
        private static string _activeModel = "";

        public static void ActiveModelChanged(string modelPath, string fileName)
        {
            ChecklistNotesForm f = _instance;
            // solo al passaggio a un altro documento (non a ogni vista dello stesso: con «Più tardi» si richiederebbe sempre)
            if (string.Equals(modelPath, _activeModel, StringComparison.OrdinalIgnoreCase)) return;
            _activeModel = modelPath;
            if (f == null || f.IsDisposed || string.Equals(modelPath, f._modelPath, StringComparison.OrdinalIgnoreCase)) return;
            f.BeginInvoke((Action)(() =>
            {
                try
                {
                    if (f.IsDisposed) return;
                    f._hostLabel = ChecklistNaming.FileLabel(fileName, f._cfg) ?? "";
                    f.FollowModel(modelPath);
                }
                catch (Exception ex) { Log.Error("Cambio di modello", ex); }
            }));
        }

        public static bool IsOpen { get { return _instance != null && !_instance.IsDisposed && _instance.Visible; } }

        /// <summary>Annotazioni della checklist aperta nella finestra (per «Impostazioni» → «Checklist aperta»); null se nessuna.</summary>
        internal static ChecklistNotes OpenNotes { get { return _instance != null && !_instance.IsDisposed ? _instance._notes : null; } }
        public static ProjectConfig Config { get { return _instance != null ? _instance._cfg : null; } }

        private ProjectConfig _cfg;
        private ChecklistNotes _notes;
        private List<ChecklistItem> _items = new List<ChecklistItem>();
        private List<PickedElement> _picked = new List<PickedElement>();
        private List<Issue> _dropped;               // righe trascinate dai risultati (al posto della selezione)
        private string _hostLabel = "";
        private bool _filling;
        private bool _themeChosen;   // tema scelto dall'utente dopo l'ultima aggiunta (vale anche per le righe trascinate)

        private readonly Label _path, _selection, _status;
        private readonly ComboBox _voce, _esito, _theme, _file;
        private readonly CheckBox _toWord;
        private readonly Button _wordFile;
        private readonly ToolTip _wordTip = new ToolTip();
        private readonly NumericUpDown _note;
        private readonly FreeTextBox _free;      // testo libero con il controllo ortografico
        private readonly TextBox _preview;
        private readonly ListView _list;
        private readonly SplitContainer _split;
        private readonly ChecklistSheetView _sheet;
        private readonly CheckBox _onlyFilled, _replace;
        private readonly Button _pane;
        private readonly Label _source, _pending;
        private readonly Button _addText;
        private Button _capture;
        private bool _draftOnly;                    // ridisegno per la sola bozza (mentre si scrive)
        private NoteEntry _editing;                 // annotazione riaperta nei campi in alto per modificarla
        private string _editFile, _editTheme, _editText, _editColor; private int _editNote; private bool _editWord;   // campi com'erano prima
        private string _color = "";                 // colore delle annotazioni nuove nell'Excel («RRGGBB», vuoto = normale)
        private RoundButton _colorBtn;
        private RoundButton _add, _cancelEdit;
        private List<NoteEntry> _select;   // annotazioni da selezionare nell'elenco al prossimo riempimento
        private readonly List<CheckBox> _esitoButtons = new List<CheckBox>();
        private ChecklistXlsx _xlsx;                                         // checklist letta (per la vista a destra)
        private const int LeftWidth = 620, RightWidth = 560;

        public static void ShowWindow(IntPtr owner, ProjectConfig cfg, string hostLabel, List<PickedElement> picked, string modelPath = null)
        {
            if (_instance == null || _instance.IsDisposed)
            {
                Log.Write("Apertura", "creazione della finestra");
                _startModel = modelPath ?? "";
                _instance = new ChecklistNotesForm();
                // barra dei risultati com'era l'ultima volta: aperta prima di mostrare la finestra (così compare già
                // larga e al suo posto, senza aprirsi al centro e poi spostarsi)
                if (Settings.Current.ResultsInNotes && ResultsForm.HasRun)
                    try { _instance.ExpandResults(); } catch (Exception ex) { Log.Error("Barra dei risultati", ex); }
                Log.Write("Apertura", "finestra creata, ora si mostra");
                if (owner != IntPtr.Zero) _instance.Show(new OwnerWindow(owner)); else _instance.Show();
            }
            else if (!_instance.Visible)
            {
                if (Settings.Current.ResultsInNotes && ResultsForm.HasRun && !_instance._resultsHost.Visible)
                    try { _instance.ExpandResults(); } catch (Exception ex) { Log.Error("Barra dei risultati", ex); }
                _instance.Show();
            }
            Log.Write("Apertura", "finestra mostrata");
            _instance._cfg = cfg;
            ChecklistNotes.ReadNoFile(cfg);
            _instance._hostLabel = hostLabel ?? "";
            _instance.VoceChanged();   // temi dal file regole
            if (picked != null) _instance.SetSelection(picked);
            if (!string.IsNullOrEmpty(modelPath)) { _activeModel = modelPath; _instance.FollowModel(modelPath); }
            // barra dei risultati com'era l'ultima volta
            if (Settings.Current.ResultsInNotes && !_instance._resultsHost.Visible && ResultsForm.HasRun)
                _instance.ExpandResults();
            Log.Write("Apertura", "portata in primo piano");
            _instance.BringBack();
        }

        /// <summary>
        /// Checklist senza annotazioni: se ce ne sono di una checklist con lo stesso nome in un'altra cartella (file
        /// spostato o copiato), si chiede se riprenderle. Solo con il sì: lo stesso nome può essere di un altro progetto.
        /// </summary>
        private void OfferSameName(string path)
        {
            List<ChecklistNotes.Candidate> found = ChecklistNotes.SameName(path);
            if (found.Count == 0) return;
            ChecklistNotes.Candidate c = found[0];
            string msg = L.F("Questa checklist non ha annotazioni, ma ce ne sono {0} di una checklist con lo stesso nome in un'altra cartella:\n\n{1}\n(ultima modifica {2})\n\nÈ lo stesso file, spostato o copiato? Riprendo quelle annotazioni?",
                c.Entries, c.OldPath, c.Modified.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
            if (MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                _notes.Save();   // risposta ricordata: questa checklist parte da zero, non lo si richiede più
                return;
            }
            try
            {
                _notes = ChecklistNotes.Adopt(c, path);
                _status.Text = L.F("Riprese {0} annotazioni da {1}.", c.Entries, c.OldPath);
            }
            catch (Exception ex) { Log.Error("Annotazioni checklist", ex); _status.Text = L.F("Non riesco a riprendere le annotazioni: {0}", ex.Message); }
        }

        /// <summary>Dopo una scelta in Revit: la finestra torna davanti.</summary>
        public static void BackAfterPick()
        {
            if (IsOpen) try { _instance.Activate(); } catch { }
        }

        /// <summary>Messaggio nella barra di stato della finestra (da Revit).</summary>
        public static void ShowStatus(string text)
        {
            if (IsOpen) try { _instance._status.Text = text; } catch { }
        }

        /// <summary>Selezione cambiata in Revit (dal gestore dell'evento, già tradotta in elementi con file e categoria).</summary>
        /// <summary>Selezione arrivata da Revit. explicitPick = scelta apposta per la finestra (collegamenti, apertura):
        /// vale anche con «📌 Tieni la selezione» acceso (che si spegne).</summary>
        public static void OnRevitSelection(List<PickedElement> picked, bool explicitPick = false)
        {
            UiWatch.Mark("OnRevitSelection");
            if (!IsOpen) return;
            try
            {
                if (_instance._pin != null && _instance._pin.Checked)
                {
                    if (!explicitPick)
                    {
                        // selezione tenuta: quella di Revit si ricorda e vale quando si toglie il 📌
                        _instance._revitWhilePinned = picked ?? new List<PickedElement>();
                        return;
                    }
                    _instance.Unpin(false);
                }
                _instance.SetSelection(picked);
            }
            catch (Exception ex) { Log.Error("Annotazioni checklist", ex); }
        }

        private bool _closeForGood;
        private const int WM_SYSCOMMAND = 0x0112, SC_CLOSE_FOR_GOOD = 0x1F10;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern bool AppendMenu(IntPtr hMenu, int uFlags, int uIDNewItem, string lpNewItem);

        /// <summary>Menu della barra del titolo (clic destro, anche sulla X): «Chiudi del tutto».</summary>
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                IntPtr m = GetSystemMenu(Handle, false);
                if (m != IntPtr.Zero)
                {
                    AppendMenu(m, 0x800, 0, null);   // separatore
                    AppendMenu(m, 0, SC_CLOSE_FOR_GOOD, L.T("Chiudi del tutto (alla prossima apertura riparte da capo)"));
                }
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_SYSCOMMAND && ((int)m.WParam.ToInt64() & 0xFFF0) == SC_CLOSE_FOR_GOOD)
            {
                _closeForGood = true;
                Close();
                return;
            }
            base.WndProc(ref m);
        }

        private RoundToggle _pin;                          // 📌 Tieni la selezione
        private List<PickedElement> _revitWhilePinned;     // selezione di Revit arrivata mentre era tenuta

        /// <summary>Spegne «📌 Tieni la selezione»; applyRevit = si prende la selezione attuale di Revit.</summary>
        private void Unpin(bool applyRevit)
        {
            if (_pin == null) return;
            if (_pin.Checked)
            {
                _filling = true;
                try { _pin.Checked = false; } finally { _filling = false; }
            }
            List<PickedElement> r = _revitWhilePinned;
            _revitWhilePinned = null;
            if (applyRevit && r != null) SetSelection(r);
            UpdateSelectionLabel();
        }

        private ChecklistNotesForm()
        {
            // un'altra sessione di Revit può aver salvato sulla stessa checklist: si riprendono le sue annotazioni
            Activated += (s0, e0) => { try { SyncOnActivate(); } catch (Exception ex) { Log.Error("Annotazioni checklist", ex); } };
            Text = L.T("ModelProof – Annotazioni checklist");
            StartPosition = FormStartPosition.Manual;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(LeftWidth + (Settings.Current.ChecklistPaneHidden ? 0 : RightWidth), Math.Min(880, wa.Height - 100));
            Location = new Point(wa.Right - Width - 20, wa.Top + 80);
            MinimumSize = new Size(460, 600);
            ShowInTaskbar = false;
            AllowDrop = true;

            BackColor = UiTheme.Panel;
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10, 8, 6, 8), BackColor = UiTheme.Panel };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // una colonna larga quanto il contenitore
            for (int i = 0; i < 4; i++)
                root.RowStyles.Add(i == 3 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));

            // intestazione: file della checklist e pannello di destra
            var head = Grid(3, 1);
            head.BackColor = UiTheme.Panel;
            var choose = new RoundButton { Text = L.T("Checklist…"), AutoSize = true };
            choose.Click += (s, e) => ChooseChecklist();
            _path = new Label { AutoSize = false, Dock = DockStyle.Fill, Height = 24, Margin = new Padding(6, 7, 6, 0), ForeColor = UiTheme.Muted, AutoEllipsis = true };
            _pane = new RoundButton { AutoSize = true };
            _pane.Click += (s, e) => TogglePane();
            head.Controls.Add(choose); head.Controls.Add(_path); head.Controls.Add(_pane);
            root.Controls.Add(head);

            // voce ed esito
            _voce = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, DropDownWidth = 560, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 18 };
            // voci con annotazioni: ● da scrivere (blu), ○ già scritte; disegnate a ogni ridisegno, quindi sempre aggiornate
            _voce.DrawItem += (s, e) =>
            {
                e.DrawBackground();
                if (e.Index < 0) return;
                var it = _voce.Items[e.Index] as ChecklistItem;
                string text = it != null ? it.ToString() : Convert.ToString(_voce.Items[e.Index]);
                string mark = "";
                if (it != null && _notes != null)
                {
                    var mine = _notes.Entries.Where(x => x.Voce == it.Id).ToList();
                    if (mine.Count > 0) mark = mine.Any(x => !x.Written) ? "● " : "○ ";
                }
                bool sel = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                Color fore = sel ? SystemColors.HighlightText : UiTheme.Ink;
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
                Rectangle r = e.Bounds;
                if (mark.Length > 0)
                {
                    TextRenderer.DrawText(e.Graphics, mark, e.Font, r, sel ? fore : UiTheme.Accent, flags);
                    int w = TextRenderer.MeasureText(e.Graphics, mark, e.Font, r.Size, TextFormatFlags.NoPadding).Width;
                    r = new Rectangle(r.X + w, r.Y, r.Width - w, r.Height);
                }
                TextRenderer.DrawText(e.Graphics, text, e.Font, r, fore, flags);
            };
            _esito = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };   // non mostrata: stato dei pulsanti
            _esito.Items.AddRange(new object[] { "", "SI", "NO", "PARZIALE", "NA" });
            var esitoRow = Flow();
            esitoRow.Controls.Add(Lbl(L.T("Esito")));
            foreach (string v in new[] { "SI", "NO", "PARZIALE", "NA" })
            {
                var b = new RoundToggle { Text = v, AutoSize = false, Size = new Size(v.Length > 2 ? 78 : 44, 24), TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, 2, 6, 0), Tag = v };
                b.Click += (s, e) => _esito.SelectedItem = ((CheckBox)s).Checked ? (string)((CheckBox)s).Tag : "";
                _esitoButtons.Add(b);
                esitoRow.Controls.Add(b);
            }
            _esito.SelectedIndexChanged += (s, e) => ShowEsito();
            var voceBody = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1 };
            voceBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // una colonna larga quanto il contenitore
            voceBody.Controls.Add(_voce); voceBody.Controls.Add(esitoRow);
            root.Controls.Add(Card(L.T("Voce"), voceBody, null, false));

            // annotazione: tema, file, nota, selezione, testo libero
            var ann = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1 };
            ann.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // una colonna larga quanto il contenitore
            var r2 = Grid(9, 1);
            _theme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, DropDownWidth = 480 };
            _file = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 96 };
            _note = new NumericUpDown { Minimum = 0, Maximum = 30, Width = 44 };
            var notes = new RoundButton { Text = L.T("Note…"), AutoSize = true };
            notes.Click += (s, e) => { if (CurrentVoce != null) EditVoceNotes(CurrentVoce); else EditNotes(); };
            new ToolTip().SetToolTip(notes, L.T("Testi delle note usate nella voce scelta: per tutte le voci o solo per questa (es. un rimando). Da lì «Tutte le note…» per la tabella completa."));
            var star = new RoundButton { Text = "★", Size = new Size(28, 24), AutoSize = false, Margin = new Padding(2, 2, 6, 0) };
            new ToolTip().SetToolTip(star, L.T("Salva il tema scritto (con la nota) per questa voce: lo ritrovi nell'elenco dei temi in ogni checklist. Tasto destro per toglierlo."));
            star.Click += (s, e) => SaveTheme();
            var starMenu = UiTheme.NewMenu();
            starMenu.Items.Add(L.T("Modifica il tema salvato…"), null, (s, e) => EditSavedTheme());
            starMenu.Items.Add(L.T("Togli il tema scritto dai temi salvati"), null, (s, e) => RemoveSavedTheme());
            star.ContextMenuStrip = starMenu;
            // ✕: svuota tema e nota (tasto destro: svuotali sempre dopo «Nuova annotazione»)
            var clear = new RoundButton { Text = "✕", Size = new Size(28, 24), AutoSize = false, Margin = new Padding(0, 2, 6, 0) };
            new ToolTip().SetToolTip(clear, L.T("Svuota tema e nota. Tasto destro: svuotali da soli dopo ogni «Nuova annotazione»."));
            clear.Click += (s, e) => ClearThemeAndNote();
            var clearMenu = UiTheme.NewMenu();
            var always = new ToolStripMenuItem(L.T("Svuota tema e nota dopo ogni «Nuova annotazione»")) { CheckOnClick = true, Checked = Settings.Current.ChecklistClearAfterAdd };
            always.CheckedChanged += (s, e) => { Settings.Current.ChecklistClearAfterAdd = always.Checked; Settings.Current.Save(); };
            clearMenu.Items.Add(always);
            clearMenu.Opening += (s, e) => { if (always.Checked != Settings.Current.ChecklistClearAfterAdd) always.Checked = Settings.Current.ChecklistClearAfterAdd; };   // cambiata in Impostazioni
            clear.ContextMenuStrip = clearMenu;
            r2.Controls.Add(Lbl(L.T("Tema"))); r2.Controls.Add(_theme); r2.Controls.Add(star); r2.Controls.Add(clear); r2.Controls.Add(Lbl(L.T("File"))); r2.Controls.Add(_file);
            // nota nel punto del testo dove si trova il cursore (es. solo dopo il primo muro) invece che in fondo
            var noteHere = new RoundButton { Text = L.T("al cursore"), AutoSize = true };
            new ToolTip().SetToolTip(noteHere, L.T("Mette la nota scelta nel testo, dove hai il cursore (es. dopo l'ID a cui si riferisce): nel testo compare come «^2», nell'Excel come 2 in apice e rosso. Allora non va più in fondo all'annotazione."));
            noteHere.Click += (s, e) => InsertNoteMark();
            // colore del testo nell'Excel: rosso = provvisoria (da riprendere), o un colore per attirare l'attenzione
            _colorBtn = new RoundButton { Text = L.T("● Colore"), AutoSize = true };
            new ToolTip().SetToolTip(_colorBtn, L.T("Colore del testo dell'annotazione nell'Excel: rosso per segnarla come provvisoria (da riprendere), o un colore a scelta per attirare l'attenzione. Vale per le nuove annotazioni e per quella in modifica; per quelle già fatte: tasto destro nell'elenco, «Colore»."));
            var colorMenu = UiTheme.NewMenu();
            FillColorMenu(colorMenu.Items, c => SetColor(c));
            _colorBtn.Click += (s, e) => colorMenu.Show(_colorBtn, new Point(0, _colorBtn.Height));
            r2.Controls.Add(Lbl(L.T("Nota"))); r2.Controls.Add(_note); r2.Controls.Add(noteHere); r2.Controls.Add(notes); r2.Controls.Add(_colorBtn);
            ann.Controls.Add(r2);
            var r3 = Grid(2, 0);
            // al massimo tre righe (con molti elementi la finestra si allungava): il testo intero passando il mouse
            _selection = new Label { AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(440, 3 * 16 + 2), AutoEllipsis = true, Margin = new Padding(0, 7, 6, 0), ForeColor = UiTheme.Muted };
            var selTip = new ToolTip { AutoPopDelay = 30000 };
            _selection.MouseHover += (s, e) => selTip.SetToolTip(_selection, WrapForTip(_selection.Text, 100));
            var pickLinks = new RoundButton { Text = L.T("Dai collegamenti…"), AutoSize = true };
            new ToolTip().SetToolTip(pickLinks, L.T("Scegli in Revit elementi dei modelli collegati (riquadro o clic, poi «Fine»), come in «Interroga modelli collegati»: diventano la selezione da aggiungere."));
            pickLinks.Click += (s, e) =>
            {
                if (!ChecklistLinkPick.Request()) { _status.Text = L.T("Riapri la finestra dal pulsante della barra di Revit e riprova."); return; }
                _status.Text = L.T("Scegli gli elementi in Revit, poi «Fine» nella barra delle opzioni (Esc per annullare).");
            };
            var search = new RoundButton { Text = L.T("🔍 Cerca…"), AutoSize = true };
            new ToolTip().SetToolTip(search, L.T("Cerca gli ID selezionati (o un testo) nelle annotazioni di tutte le voci e nei commenti dell'Excel: dove sono già stati scritti e cosa (Ctrl+F)."));
            search.Click += (s, e) => SearchNotes();
            // 📌 Tieni la selezione: gli elementi scelti restano anche togliendo la selezione in Revit (Esc). Con certi
            // elementi selezionati Revit rallenta ogni tasto: così si scrive con Revit senza selezione
            _pin = new RoundToggle { Text = "📌", AutoSize = false, Size = new Size(30, 24), TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(4, 2, 0, 0) };
            new ToolTip().SetToolTip(_pin, L.T("Tieni la selezione: gli elementi scelti restano qui e in Revit la selezione si toglie (con certi elementi selezionati Revit rende lenta la scrittura). Si spegne da solo dopo l'aggiunta dell'annotazione."));
            _pin.CheckedChanged += (s, e) =>
            {
                if (_filling) return;
                if (_pin.Checked && _picked.Count == 0)
                {
                    _filling = true; try { _pin.Checked = false; } finally { _filling = false; }
                    _status.Text = L.T("Seleziona prima gli elementi in Revit, poi premi 📌.");
                    return;
                }
                if (_pin.Checked)
                {
                    _revitWhilePinned = null;
                    // la selezione in Revit si toglie da qui (come Esc): la casella torna veloce, gli elementi restano qui
                    bool cleared = ChecklistDeselect.Request();
                    _status.Text = cleared ? L.F("📌 Selezione tenuta ({0} elementi) e tolta in Revit: scrivi pure, «Inserisci ID nel testo» e la nuova annotazione usano questi elementi.", _picked.Count)
                        : L.F("📌 Selezione tenuta ({0} elementi): ora puoi premere Esc in Revit e scrivere.", _picked.Count);
                }
                else Unpin(true);
                UpdateSelectionLabel();
            };
            var pickBox = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            pickLinks.Margin = new Padding(0, 0, 0, 2); search.Margin = new Padding(0, 2, 0, 0);
            search.MinimumSize = new Size(Math.Max(40, pickLinks.PreferredSize.Width - _pin.Width - _pin.Margin.Left), 0);
            var searchRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
            searchRow.Controls.Add(search); searchRow.Controls.Add(_pin);
            pickBox.Controls.Add(pickLinks); pickBox.Controls.Add(searchRow);
            r3.Controls.Add(_selection); r3.Controls.Add(pickBox);
            WrapIn(_selection, ann, 150);
            ann.Controls.Add(r3);
            _free = new FreeTextBox { Height = 62, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 2), Padding = new Padding(1) };
            // dopo il rilascio (la domanda sugli ID non deve bloccare il trascinamento ancora in corso)
            _free.ResultsDropped += () => { var d = LastDrag; BeginInvoke(new Action(() => DropIssues(d))); };
            // bozza nella vista a destra mentre si scrive (un attimo dopo l'ultima battuta)
            var draftTimer = new Timer { Interval = 700 };
            draftTimer.Tick += (s, e) => { draftTimer.Stop(); RedrawDraft(); };
            EventHandler draftChanged = (s, e) =>
            {
                if (_filling) return;
                if (_drafts != null && _free.Text.Trim().Length == 0) { _drafts = null; _draftIds = null; _textFromDrop = false; _free.Height = 62; UpdateSelectionLabel(); }
                draftTimer.Stop(); draftTimer.Start();
            };
            _free.TextChanged += draftChanged;
            _theme.TextChanged += draftChanged;
            _theme.TextChanged += (s, e) => { if (!_filling) _themeChosen = true; };
            _file.TextChanged += draftChanged;
            _note.ValueChanged += draftChanged;
            ann.Controls.Add(_free);
            // valori dai risultati della voce (o dalle righe selezionate): un clic li mette nel testo, al cursore
            _chips = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right, WrapContents = true, Margin = new Padding(0, 0, 0, 2), Visible = false };
            ann.Controls.Add(_chips);
            // larghezza massima come il riquadro: così l'altezza calcolata conta le righe a capo e i pulsanti sotto
            // non vengono tagliati
            EventHandler fitChips = (s, e) =>
            {
                int w = ann.ClientSize.Width - ann.Padding.Horizontal - 8;
                if (w > 80) _chips.MaximumSize = new Size(w, 0);
            };
            ann.Resize += fitChips;
            ann.HandleCreated += fitChips;
            var r5 = Flow();
            var add = _add = new RoundButton { Text = L.T("＋ Nuova annotazione"), AutoSize = true, Font = new Font("Segoe UI Semibold", 9f) };
            new ToolTip().SetToolTip(add, L.T("Crea un'annotazione con gli elementi selezionati in Revit (se ci sono) e il testo del riquadro (se c'è). Se gli ID sono già scritti nel testo non si ripetono. Ctrl+clic o tasto destro: solo il testo, senza gli elementi selezionati."));
            add.Click += (s, e) =>
            {
                if (_editing != null) { SaveEdit(); return; }
                int before = _notes != null ? _notes.Entries.Count : 0;
                AddAnnotation((ModifierKeys & Keys.Control) != 0);
                // annotazione aggiunta: la selezione tenuta ha fatto il suo lavoro
                if (_notes != null && _notes.Entries.Count > before && _pin.Checked) Unpin(true);
            };
            // solo il testo, anche con elementi selezionati in Revit (Ctrl+clic o tasto destro)
            var addMenu = UiTheme.NewMenu();
            addMenu.Items.Add(L.T("＋ Solo il testo (senza gli elementi selezionati)"), null, (s, e) => { if (_editing == null) AddAnnotation(true); });
            // elementi di più file (es. intersezioni con un file collegato): un'annotazione sola; nel menu, non nella riga
            // dei pulsanti (che con la finestra stretta andava a capo e tagliava il riquadro)
            var oneAcross = new ToolStripMenuItem(L.T("Una sola annotazione per elementi di più file")) { CheckOnClick = true, Checked = Settings.Current.ChecklistOneAcrossFiles,
                ToolTipText = L.T("Con elementi di più file selezionati (es. del modello aperto e di un file collegato, per le intersezioni) si fa un'annotazione sola, nel file del modello aperto, con il file degli altri elementi tra parentesi. Senza: un'annotazione per ogni file.") };
            oneAcross.CheckedChanged += (s, e) => { Settings.Current.ChecklistOneAcrossFiles = oneAcross.Checked; Settings.Current.Save(); UpdateSelectionLabel(); };
            addMenu.Items.Add(oneAcross);
            add.ContextMenuStrip = addMenu;
            _cancelEdit = new RoundButton { Text = L.T("✕ Annulla modifica"), AutoSize = true, Visible = false };
            _cancelEdit.Click += (s, e) => { EndEdit(); _status.Text = L.T("Modifica annullata."); };
            var insertSel = new RoundButton { Text = L.T("Inserisci ID nel testo"), AutoSize = true };
            new ToolTip().SetToolTip(insertSel, L.T("Scrive gli elementi selezionati (es. «muro ID: 123») nel riquadro, dove hai il cursore: per comporre la frase."));
            insertSel.Click += (s, e) => InsertSelection();
            var append = _addText = new RoundButton { Text = L.T("Aggiungi alla riga selezionata"), AutoSize = true };
            new ToolTip().SetToolTip(append, L.T("Aggiunge il testo del riquadro in coda all'annotazione selezionata nell'elenco (un commento a quegli ID)."));
            append.Click += (s, e) => AppendToSelected();
            r5.Controls.Add(add); r5.Controls.Add(_cancelEdit); r5.Controls.Add(insertSel); r5.Controls.Add(append);
            ann.Controls.Add(r5);
            root.Controls.Add(Card(L.T("Annotazione"), ann, L.T("Seleziona gli elementi in Revit (o trascina righe dai risultati), scrivi se vuoi un commento, poi «Nuova annotazione»."), false));

            // Word
            _toWord = new CheckBox { Text = L.T("Invia al Word"), AutoSize = true, Margin = new Padding(0, 6, 8, 0) };
            new ToolTip().SetToolTip(_toWord, L.T("Le annotazioni aggiunte vanno anche nel report Word, con l'immagine della vista di Revit come la vedi in quel momento (con la selezione evidenziata). Il Word si crea con «Scrivi nella checklist»."));
            _toWord.Checked = Settings.Current.ChecklistToWord;
            _toWord.CheckedChanged += (s, e) =>
            {
                if (_editing != null) return;
                Settings.Current.ChecklistToWord = _toWord.Checked;
                Settings.Current.Save();
                // tolto «Invia al Word» subito dopo l'aggiunta: le annotazioni appena fatte non vanno più nel Word e non
                // aspettano più l'immagine
                if (!_toWord.Checked && _awaitCapture != null && _awaitCapture.Count > 0 && _notes != null)
                {
                    foreach (NoteEntry x in _awaitCapture) x.ToWord = false;
                    _awaitCapture = null;
                    Commit();
                    FillList();
                    _status.Text = L.T("Le annotazioni appena aggiunte non vanno più nel Word: niente immagine da catturare.");
                }
                ShowCaptureButton();
            };
            _wordFile = new RoundButton { Text = L.T("Word…"), AutoSize = true, Margin = new Padding(0, 2, 4, 0) };
            _wordFile.Click += (s, e) => ChooseWord();
            var atCursor = new RoundButton { Text = L.T("Al cursore"), AutoSize = true, Margin = new Padding(0, 2, 4, 0) };
            new ToolTip().SetToolTip(atCursor, L.T("Inserisce le annotazioni selezionate nell'elenco dove hai il cursore nel Word aperto (con l'immagine, se c'è). Ctrl+Z in Word le toglie."));
            atCursor.Click += (s, e) => InsertAtCursor();
            _capture = new RoundButton { Text = L.T("📷 Cattura"), AutoSize = true, Margin = new Padding(0, 2, 4, 0) };
            new ToolTip().SetToolTip(_capture, L.T("Cattura l'immagine della vista di Revit per le annotazioni appena aggiunte (o quelle selezionate nell'elenco). Prima sistema in Revit selezione, rotazione e zoom."));
            _capture.Click += (s, e) => CaptureNow();
            _toWord.Margin = new Padding(16, 6, 6, 0);
            r5.Controls.Add(_toWord); r5.Controls.Add(_capture); r5.Controls.Add(_wordFile); r5.Controls.Add(atCursor);   // Word: sulla stessa riga

            // annotazioni della voce
            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, AllowDrop = true, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Clickable };
            UiTheme.NoFlicker(_list);
            // clic sul titolo di una colonna: ordina (crescente, decrescente, poi di nuovo l'ordine di scrittura).
            // Cambia solo la vista: l'ordine con cui le annotazioni vanno nell'Excel resta quello dell'elenco
            _list.ColumnClick += (s, e) =>
            {
                if (_sortCol != e.Column) { _sortCol = e.Column; _sortDir = 1; }
                else if (_sortDir == 1) _sortDir = -1;
                else { _sortCol = -1; _sortDir = 0; }
                ApplySort();
            };
            _list.SmallImageList = new ImageList { ImageSize = new Size(1, 22) };   // righe più alte
            _list.Columns.Add(L.T("File"), 70);
            _list.Columns.Add(L.T("Tema"), 160);
            _list.Columns.Add(L.T("Testo"), 240);
            _list.Columns.Add(L.T("Nota"), 40);
            _list.Columns.Add(L.T("Scritta"), 50);
            _list.Columns.Add(L.T("Word"), 70);
            _list.DoubleClick += (s, e) => EditEntry();
            // testo intero della colonna sotto il mouse (quando nella colonna non si legge tutto)
            var cellTip = new ToolTip { AutoPopDelay = 30000, InitialDelay = 400, ReshowDelay = 100 };
            ListViewItem.ListViewSubItem tipSub = null;
            _list.MouseMove += (s, e) =>
            {
                ListViewHitTestInfo hit = _list.HitTest(e.Location);
                ListViewItem.ListViewSubItem sub = hit.SubItem;
                if (sub == tipSub) return;
                tipSub = sub;
                cellTip.Hide(_list);
                if (sub == null || sub.Text.Length == 0) return;
                // testi lunghissimi (migliaia di ID): misurarli e mostrarli interi bloccava la finestra
                int width = sub.Text.Length > 400 ? int.MaxValue / 2 : TextRenderer.MeasureText(sub.Text, _list.Font).Width;
                int idx = hit.Item.SubItems.IndexOf(sub);
                int colW = idx == 0 ? _list.Columns[0].Width : sub.Bounds.Width;   // la prima colonna: Bounds è tutta la riga
                if (width + 8 <= colW) return;   // si legge già tutto
                cellTip.Show(WrapForTip(sub.Text, 90), _list, e.X + 12, e.Y + 18, 30000);
            };
            _list.MouseLeave += (s, e) => { tipSub = null; cellTip.Hide(_list); };
            _list.SelectedIndexChanged += (s, e) => UpdateAddTextButton();
            // annotazioni selezionate: i loro elementi (ID nel testo) si selezionano anche in Revit (un attimo dopo,
            // così scorrendo l'elenco non si chiede a Revit a ogni riga)
            var showTimer = new Timer { Interval = 300 };
            showTimer.Tick += (s, e) => { showTimer.Stop(); SelectInRevit(false); };
            // clic destro: si sceglie la riga per il menu (es. eliminarla), senza selezionare in Revit
            bool rightPick = false;
            _list.MouseDown += (s, e) => { rightPick = e.Button == MouseButtons.Right; if (rightPick) showTimer.Stop(); };
            _list.MouseUp += (s, e) => { if (e.Button != MouseButtons.Right) rightPick = false; };
            _list.SelectedIndexChanged += (s, e) =>
            {
                if (_filling || Settings.Current.ChecklistNoSelectInRevit) return;
                showTimer.Stop();
                if (rightPick) return;
                if (_list.SelectedItems.Count > 0) showTimer.Start();
            };
            var menu = UiTheme.NewMenu();
            menu.Items.Add(L.T("Modifica annotazione…"), null, (s, e) => EditEntry());
            menu.Items.Add(L.T("Seleziona in Revit"), null, (s, e) => SelectInRevit(true));
            menu.Items.Add(L.T("Unisci in una frase"), null, (s, e) => MergeSelected());
            menu.Items.Add(L.T("Sposta nel tema scelto sopra"), null, (s, e) => ForSelected(x => { x.Theme = _theme.Text.Trim(); x.Written = false; }));
            menu.Items.Add(L.T("Togli dal tema (frase singola)"), null, (s, e) => ForSelected(x => { x.Theme = ""; x.Written = false; }));
            menu.Items.Add(L.T("Imposta la nota scelta sopra"), null, (s, e) => { ForSelected(x => { x.Note = (int)_note.Value; x.Written = false; }); CheckNoteTexts(); });
            menu.Items.Add(L.T("Imposta il file scelto sopra"), null, (s, e) => ForSelected(x => { x.File = _file.Text.Trim(); x.Written = false; }));
            var colorItem = new ToolStripMenuItem(L.T("Colore"));
            FillColorMenu(colorItem.DropDownItems, c => ForSelected(x =>
            {
                if ((x.Color ?? "") == c) return;
                if (x.Written && string.IsNullOrEmpty(x.OldText)) x.OldText = x.Text;   // nell'Excel si ricolora al suo posto
                x.Uncolor = c.Length == 0 && (x.Color ?? "").Length > 0;   // tolto il colore: nell'Excel torna normale
                x.Color = c;
                x.Written = false;
            }));
            menu.Items.Add(colorItem);
            menu.Items.Add(L.T("Collega a un testo già nell'Excel…"), null, (s, e) => LinkToExcelText());
            var selInRevit = new ToolStripMenuItem(L.T("Seleziona in Revit gli elementi dell'annotazione scelta")) { CheckOnClick = true, Checked = !Settings.Current.ChecklistNoSelectInRevit };
            selInRevit.CheckedChanged += (s, e) =>
            {
                Settings.Current.ChecklistNoSelectInRevit = !selInRevit.Checked;
                Settings.Current.Save();
                if (selInRevit.Checked) SelectInRevit(false);
            };
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(selInRevit);
            menu.Opening += (s, e) => { if (selInRevit.Checked == Settings.Current.ChecklistNoSelectInRevit) selInRevit.Checked = !Settings.Current.ChecklistNoSelectInRevit; };   // cambiata in Impostazioni
            menu.Items.Add(L.T("Segna per il Word (senza nuova immagine)"), null, (s, e) =>
            {
                ForSelected(x => x.ToWord = true);
                _status.Text = L.T("Segnata per il Word: ci va con «Scrivi nella checklist», oppure subito con «Inserisci nel Word al cursore».");
            });
            menu.Items.Add(L.T("Togli dal Word"), null, (s, e) => ForSelected(x => x.ToWord = false));
            menu.Items.Add(L.T("Riscrivi nel Word"), null, (s, e) =>
            {
                // già nel Word (es. con un'immagine rifatta): alla scrittura la versione vecchia si toglie e quella attuale
                // va nel primo punto libero della parte del suo file
                ForSelected(x =>
                {
                    if (x.InWord && string.IsNullOrEmpty(x.WordText)) x.WordText = DocxReport.EntryText(x);
                    x.ReplaceInWord = x.InWord;
                    x.ToWord = true;
                    x.InWord = false;
                });
                _status.Text = L.T("Con «Scrivi nella checklist» la versione vecchia si toglie dal Word (testo e immagine sotto) e quella attuale va in fondo alla parte del suo file.");
            });
            menu.Items.Add(L.T("Inserisci nel Word al cursore"), null, (s, e) => InsertAtCursor());
            menu.Items.Add(L.T("Nuova immagine della vista"), null, (s, e) =>
            {
                var sel = SelectedEntries();
                if (sel.Count == 0) return;
                foreach (NoteEntry x in sel) x.ToWord = true;
                Commit();   // passo a sé: Ctrl+Z rimette l'immagine di prima
                _awaitCapture = sel;
                _captureSecond = false;
                ShowCaptureButton();
                _status.Text = L.T("Sistema la vista in Revit (selezione, rotazione, zoom), poi «📷 Cattura» per l'immagine del Word.");
                FillList();
            });
            Action<bool> addSecond = stacked =>
            {
                var sel = SelectedEntries().Where(x => !string.IsNullOrEmpty(x.Image)).ToList();
                if (sel.Count == 0) { _status.Text = L.T("Prima serve la prima immagine: «Nuova immagine della vista»."); return; }
                foreach (NoteEntry x in sel) { x.ToWord = true; x.ImagesStacked = stacked; }
                Commit();   // passo a sé: Ctrl+Z toglie la seconda immagine
                _awaitCapture = sel;
                _captureSecond = true;
                ShowCaptureButton();
                _status.Text = stacked
                    ? L.T("Sistema la vista in Revit, poi «📷 Cattura» per la seconda immagine: nel Word va sotto la prima.")
                    : L.T("Sistema la vista in Revit, poi «📷 Cattura» per la seconda immagine: nel Word va accanto alla prima, centrate.");
                FillList();
            };
            menu.Items.Add(L.T("Aggiungi una seconda immagine (affiancata)"), null, (s, e) => addSecond(false));
            menu.Items.Add(L.T("Aggiungi una seconda immagine (sotto la prima)"), null, (s, e) => addSecond(true));
            menu.Items.Add(L.T("Due immagini: affiancate ↔ una sotto l'altra"), null, (s, e) =>
            {
                var sel = SelectedEntries().Where(x => !string.IsNullOrEmpty(x.Image2)).ToList();
                if (sel.Count == 0) { _status.Text = L.T("Le annotazioni scelte non hanno una seconda immagine."); return; }
                bool stacked = !sel.All(x => x.ImagesStacked);   // se miste, tutte una sotto l'altra
                foreach (NoteEntry x in sel) x.ImagesStacked = stacked;
                Commit();
                FillList();
                _status.Text = (stacked ? L.F("Immagini una sotto l'altra per {0} annotazioni.", sel.Count)
                    : L.F("Immagini affiancate per {0} annotazioni.", sel.Count)) +
                    (sel.Any(x => x.InWord) ? " " + L.T("Quelle già nel Word si aggiornano con «Riscrivi nel Word».") : "");
            });
            menu.Items.Add(L.T("Togli la seconda immagine"), null, (s, e) =>
            {
                var sel = SelectedEntries().Where(x => !string.IsNullOrEmpty(x.Image2)).ToList();
                if (sel.Count == 0) { _status.Text = L.T("Le annotazioni scelte non hanno una seconda immagine."); return; }
                foreach (NoteEntry x in sel) x.Image2 = "";
                Commit();
                FillList();
                _status.Text = L.F("Seconda immagine tolta da {0} annotazioni (nel Word dopo «Riscrivi nel Word»).", sel.Count);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Sposta su"), null, (s, e) => MoveEntry(-1));
            menu.Items.Add(L.T("Sposta giù"), null, (s, e) => MoveEntry(1));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Elimina"), null, (s, e) => ForSelected(null));
            _list.ContextMenuStrip = menu;
            _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) ForSelected(null); };
            _list.Resize += (s, e) => FitColumns();
            Control listCard = Card(L.T("Annotazioni della voce"), _list, null, true);
            listCard.MinimumSize = new Size(0, 170);   // l'elenco resta leggibile: se non c'è posto la colonna scorre
            root.Controls.Add(listCard);
            root.AutoScroll = true;
            // rotellina sopra il campo del testo (che non ha da scorrere): scorre la colonna
            TableLayoutPanel leftColumn = root;
            _free.WheelOut += delta =>
            {
                if (!leftColumn.VerticalScroll.Visible) return;
                int step = Math.Max(1, SystemInformation.MouseWheelScrollLines) * 16 * Math.Sign(delta) * Math.Max(1, Math.Abs(delta) / 120);
                int y = Math.Max(0, -leftColumn.AutoScrollPosition.Y - step);
                leftColumn.AutoScrollPosition = new Point(0, y);
            };
            // la riga dell'elenco è «il resto dello spazio»: da sola non tiene l'altezza minima. Si dà alla colonna
            // un'altezza minima (tutto il resto + 170 per l'elenco), così se la finestra è bassa compare la barra per
            // scorrere invece di schiacciare l'elenco a una riga
            bool sizing = false;
            root.Layout += (s, e) =>
            {
                if (sizing) return;
                sizing = true;
                try
                {
                    int need = root.Padding.Vertical;
                    foreach (Control c in root.Controls)
                        if (c.Visible) need += (c == listCard ? listCard.MinimumSize.Height : c.Height) + c.Margin.Vertical;
                    if (Math.Abs(root.AutoScrollMinSize.Height - need) > 2) root.AutoScrollMinSize = new Size(0, need);
                }
                finally { sizing = false; }
            };

            _preview = new TextBox { Multiline = true, ReadOnly = true };   // testo composto (ora mostrato a destra)

            // scrittura
            var r8 = Flow();
            r8.BackColor = UiTheme.Panel;
            var write = new RoundButton { Text = L.T("Scrivi nella checklist"), AutoSize = true };
            write.Click += (s, e) => Write();
            var open = new RoundButton { Text = L.T("Apri checklist"), AutoSize = true };
            open.Click += (s, e) => { try { if (_notes != null && File.Exists(_notes.ChecklistPath)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_notes.ChecklistPath) { UseShellExecute = true }); } catch (Exception ex) { Log.Error("Apri checklist", ex); } };
            var copies = new RoundButton { Text = L.T("Copie di sicurezza ▾"), AutoSize = true };
            new ToolTip().SetToolTip(copies, L.T("Copie di Excel e Word fatte prima di ogni scrittura (data e ora nel nome): apri la cartella o scegline un'altra per questa checklist."));
            var copiesMenu = UiTheme.NewMenu();
            copiesMenu.Items.Add(L.T("Apri la cartella delle copie"), null, (s, e) =>
            {
                try
                {
                    string dir = ChecklistXlsx.FolderOrDefault(_notes != null ? _notes.BackupDir : "");
                    Directory.CreateDirectory(dir);
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
                }
                catch (Exception ex) { Log.Error("Copie di sicurezza", ex); }
            });
            copiesMenu.Items.Add(L.T("Scegli la cartella delle copie…"), null, (s, e) => ChooseBackupDir());
            copiesMenu.Items.Add(new ToolStripSeparator());
            copiesMenu.Items.Add(L.T("Gestisci annotazioni salvate…"), null, (s, e) => ManageSaved());
            copiesMenu.Items.Add(L.T("Usa la cartella del plugin"), null, (s, e) =>
            {
                if (_notes == null) return;
                _notes.BackupDir = "";
                _notes.Save();
                _status.Text = L.F("Copie di sicurezza in {0}.", ChecklistXlsx.BackupFolder);
            });
            copies.Click += (s, e) => copiesMenu.Show(copies, new Point(0, copies.Height));
            _pending = new Label { AutoSize = true, Margin = new Padding(8, 7, 0, 0), ForeColor = UiTheme.Accent, Cursor = Cursors.Hand };
            new ToolTip().SetToolTip(_pending, L.T("Vai alla prossima voce con annotazioni da scrivere"));
            _pending.Click += (s, e) => GoToPending();
            var undo = new RoundButton { Text = L.T("↶ Annulla"), AutoSize = true };
            new ToolTip().SetToolTip(undo, L.T("Annulla l'ultima modifica alle annotazioni (Ctrl+Z): aggiunta, testo, unione, eliminazione, immagine, esito…"));
            undo.Click += (s, e) => UndoLast();
            r8.Controls.Add(write); r8.Controls.Add(open); r8.Controls.Add(copies); r8.Controls.Add(undo); r8.Controls.Add(_pending);
            // piede fisso in basso (sempre visibile, anche con la finestra bassa)
            var foot = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(10, 2, 6, 6), BackColor = UiTheme.Panel };
            foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // una colonna larga quanto il contenitore
            foot.Controls.Add(r8);
            // messaggi: una riga, testo intero nel suggerimento
            _status = new Label { AutoSize = false, Dock = DockStyle.Fill, Height = 34, AutoEllipsis = true, Margin = new Padding(2, 2, 0, 0), ForeColor = UiTheme.Muted, BackColor = UiTheme.Panel };
            var statusTip = new ToolTip();
            _status.TextChanged += (s, e) => statusTip.SetToolTip(_status, _status.Text);
            foot.Controls.Add(_status);

            // checklist a destra: cosa c'è nel file e cosa verrà scritto
            // le due parti si dividono lo spazio in proporzione quando si ridimensiona la finestra
            _split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, FixedPanel = FixedPanel.None, BackColor = UiTheme.Panel };
            _split.Panel1.Controls.Add(root);
            _split.Panel1.Controls.Add(foot);   // aggiunto dopo: si aggancia in basso prima che «root» riempia il resto
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(4, 8, 10, 8), BackColor = UiTheme.Panel };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // una colonna larga quanto il contenitore
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            // pulsanti e opzioni sopra la checklist: vanno a capo quando la colonna è stretta (niente sovrapposizioni)
            var bar = Flow();
            bar.BackColor = UiTheme.Panel;
            var reload = new RoundButton { Text = L.T("Ricarica"), AutoSize = true };
            reload.Click += (s, e) => { ExcelLive.ClearRichCache(); ReloadSheet(); };
            _onlyFilled = new CheckBox { Text = L.T("Solo voci compilate"), AutoSize = true, Margin = new Padding(8, 6, 0, 0) };
            _onlyFilled.CheckedChanged += (s, e) => RenderSheet();
            _replace = new CheckBox { Text = L.T("Sostituisci il contenuto della voce"), AutoSize = true, Margin = new Padding(8, 6, 0, 0) };
            new ToolTip().SetToolTip(_replace, L.T("Alla prossima «Scrivi nella checklist» le celle della voce scelta (commenti e note) diventano solo il testo delle annotazioni: quello che c'è ora si perde (barrato qui sotto). Vale una volta sola."));
            _replace.CheckedChanged += (s, e) =>
            {
                if (_filling || _notes == null || CurrentVoce == null) return;
                _notes.SetReplace(CurrentVoce, _replace.Checked);
                Commit();
                RenderSheet();
            };
            _source = new Label { AutoSize = true, Margin = new Padding(8, 7, 0, 0), ForeColor = UiTheme.Muted };
            var rewriteAll = new RoundButton { Text = L.T("Riscrivi tutto…"), AutoSize = true, Margin = new Padding(4, 3, 0, 0) };
            new ToolTip().SetToolTip(rewriteAll, L.T("Rimette nella checklist tutte le annotazioni, anche quelle già scritte (es. Excel nuovo o celle svuotate). Tasto destro su una voce per riscrivere solo quella."));
            rewriteAll.Click += (s, e) => RewriteAll();
            var importHand = new RoundButton { Text = L.T("Acquisisci dall'Excel…"), AutoSize = true, Margin = new Padding(4, 3, 0, 0) };
            new ToolTip().SetToolTip(importHand, L.T("Il testo scritto a mano nei commenti diventa annotazioni del plugin (già scritte: nell'Excel non cambia niente). Scegli tu quali pezzi."));
            importHand.Click += (s, e) => ImportHandWritten(false);
            var package = new RoundButton { Text = L.T("Esporta / importa ▾"), AutoSize = true, Margin = new Padding(4, 3, 0, 0) };
            new ToolTip().SetToolTip(package, L.T("Le annotazioni di questa checklist in un file solo (con note, colori e immagini), per portarle su un altro PC. Una copia si aggiorna da sola accanto all'Excel («.mpnotes»)."));
            package.Click += (s, e) =>
            {
                var m = UiTheme.NewMenu();
                m.Items.Add(L.T("Esporta annotazioni…"), null, (s2, e2) => ExportNotes());
                m.Items.Add(L.T("Importa annotazioni…"), null, (s2, e2) => ImportNotes(null));
                m.Items.Add(new ToolStripSeparator());
                bool custom = _notes != null && !string.IsNullOrEmpty(_notes.SidecarDir);
                m.Items.Add(L.T("Copia automatica in un'altra cartella…"), null, (s2, e2) => ChooseSidecarDir());
                var here = new ToolStripMenuItem(L.T("Copia automatica accanto alla checklist")) { Checked = _notes != null && !custom, Enabled = custom };
                here.Click += (s2, e2) => { _notes.SidecarDir = ""; Commit(false); _notes.UpdateSidecar(); _status.Text = L.T("Copia automatica delle annotazioni: accanto alla checklist."); };
                m.Items.Add(here);
                m.Show(package, new Point(0, package.Height));
            };
            var checkNotes = new RoundButton { Text = L.T("Incongruenze"), AutoSize = true, Margin = new Padding(4, 3, 0, 0) };
            new ToolTip().SetToolTip(checkNotes, L.T("Tutto quello che tra annotazioni ed Excel non torna: annotazioni non più nell'Excel o tolte, corrette o scritte a mano, note incoerenti, da scrivere, doppioni."));
            checkNotes.Click += (s, e) => ShowIssues();
            bar.Controls.Add(reload); bar.Controls.Add(rewriteAll); bar.Controls.Add(importHand); bar.Controls.Add(checkNotes); bar.Controls.Add(package); bar.Controls.Add(_onlyFilled); bar.Controls.Add(_replace); bar.Controls.Add(_source);
            right.Controls.Add(bar);
            _sheet = new ChecklistSheetView { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) };
            _sheet.VoceClicked += PickVoce;
            _sheet.VoceRightClicked += (id, pt) =>
            {
                PickVoce(id);
                var m = UiTheme.NewMenu();
                m.Items.Add(L.T("Acquisisci il testo scritto a mano…"), null, (s, e) => ImportHandWritten(false));
                m.Items.Add(L.F("Note della voce {0}…", id), null, (s, e) => EditVoceNotes(id));
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add(L.T("Riscrivi commenti e note"), null, (s, e) => Rewrite(id, "M", "N"));
                m.Items.Add(L.T("Riscrivi solo i commenti"), null, (s, e) => Rewrite(id, "M"));
                m.Items.Add(L.T("Riscrivi solo le note"), null, (s, e) => Rewrite(id, "N"));
                m.Show(_sheet, pt);
            };
            ChecklistSheetView.EsitoColors = v => { Color b, f; EsitoColors(v, out b, out f); return Tuple.Create(b, f); };
            right.Controls.Add(_sheet);
            _split.Panel2.Controls.Add(right);
            _split.Panel2Collapsed = Settings.Current.ChecklistPaneHidden;
            Controls.Add(_split);
            // risultati della verifica come barra a sinistra, apribile con la freccia (la finestra dei risultati resta)
            _resultsSplitter = new Splitter { Dock = DockStyle.Left, Width = 5, Visible = false, BackColor = UiTheme.Panel, MinSize = ResultsMin, MinExtra = 400 };
            _resultsSplitter.SplitterMoved += (s, e) => { Settings.Current.ResultsInNotesWidth = _resultsHost.Width; Settings.Current.Save(); };
            _resultsHost = new Panel { Dock = DockStyle.Left, Width = ResultsBarWidth, Visible = false, BackColor = UiTheme.Panel };
            _resultsStrip = new ResultsStrip { Dock = DockStyle.Left, Width = 22 };
            new ToolTip().SetToolTip(_resultsStrip, L.T("Risultati della verifica: apri o chiudi la barra a sinistra"));
            _resultsStrip.Click += (s, e) => ToggleResultsBar();
            Controls.Add(_resultsSplitter);   // aggiunti dopo: si agganciano a sinistra prima che la parte destra riempia il resto
            Controls.Add(_resultsHost);
            Controls.Add(_resultsStrip);
            VisibleChanged += (s, e) => { if (!Visible && _resultsHost.Visible) CollapseResults(false); };
            Resize += (s, e) => KeepNotesWidth();
            _resultsSplitter.SplitterMoved += (s, e) => KeepNotesWidth();
            Load += (s, e) =>
            {
                try
                {
                    _split.Panel1MinSize = 380;
                    _split.Panel2MinSize = 240;
                    if (!_split.Panel2Collapsed) _split.SplitterDistance = Math.Max(380, _split.Width * LeftWidth / (LeftWidth + RightWidth));
                }
                catch { }
            };
            UpdatePaneButton();

            _voce.SelectedIndexChanged += (s, e) => { if (!_filling) VoceChanged(); };
            _esito.SelectedIndexChanged += (s, e) =>
            {
                if (_filling || _notes == null || CurrentVoce == null) return;
                _notes.SetOutcome(CurrentVoce, (string)_esito.SelectedItem);
                Commit();
                RenderSheet();
            };
            _theme.SelectedIndexChanged += (s, e) =>
            {
                // tema dal file regole con il suo numero di nota
                var t = _theme.SelectedItem as ThemeOption;
                if (t != null && t.Note > 0) _note.Value = Math.Min(_note.Maximum, t.Note);
            };
            DragEnter += OnDragEnter; DragDrop += OnDragDrop;
            _list.DragEnter += OnDragEnter; _list.DragDrop += OnDragDrop;
            FormClosing += (s, e) =>
            {
                if (_notes != null) _notes.UpdateSidecar();   // copia accanto all'Excel aggiornata
                // X: la finestra si nasconde (si riapre subito, con testo in sospeso e annulla). Chiusura vera, per farla
                // ripartire da capo: Maiusc + X, oppure clic destro sulla barra del titolo (o sulla X) → «Chiudi del tutto»
                bool forGood = _closeForGood || (ModifierKeys & Keys.Shift) == Keys.Shift;
                if (e.CloseReason == CloseReason.UserClosing && !forGood) { e.Cancel = true; Hide(); return; }
                if (forGood) Log.Write("Apertura", "finestra chiusa del tutto: alla prossima apertura si ricrea");
            };
            // Ctrl+Z: nei campi di testo annulla la scrittura come sempre, altrove le modifiche alle annotazioni
            KeyPreview = true;
            KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.Z && !(ActiveControl is TextBoxBase) && !(ActiveControl is FreeTextBox) && !_free.ContainsFocus && !(ActiveControl is ComboBox && ((ComboBox)ActiveControl).DropDownStyle == ComboBoxStyle.DropDown))
                {
                    UndoLast();
                    e.Handled = e.SuppressKeyPress = true;
                }
                else if (e.Control && e.KeyCode == Keys.F) { SearchNotes(); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape && _editing != null) { EndEdit(); _status.Text = L.T("Modifica annullata."); e.Handled = e.SuppressKeyPress = true; }
            };

            Log.Write("Apertura", "controlli creati, si applica il tema");
            UiTheme.Apply(this, write);
            // menu a tendina con il bordo normale (quelli piatti, su fondo bianco, non si vedevano)
            foreach (ComboBox c in new[] { _voce, _theme, _file }) c.FlatStyle = FlatStyle.Standard;
            Shown += (s, e) => ActiveControl = _list;   // la voce non resta evidenziata in blu
            // registro dei blocchi dell'interfaccia: solo se acceso a mano in settings.json («UiWatch»: true). Spento di base:
            // i suoi messaggi ogni 50 ms fanno lavorare Revit di continuo e rallentano tutto
            if (Settings.Current.UiWatch) HandleCreated += (s, e) => UiWatch.Start(this);
            Log.Write("Apertura", "tema applicato, si carica la checklist");
            // checklist: quella usata con questo modello; altrimenti l'ultima, ma se è di un'altra cartella (un altro
            // edificio) senza le domande sulle sue annotazioni: prima si chiede se tenerla (FollowModel)
            string last = Settings.Current.ChecklistPath;
            bool hold = false;
            if (_startModel.Length > 0)
            {
                string mapped = ChecklistFor(_startModel);
                if (mapped.Length > 0 && File.Exists(mapped)) last = mapped;
                else if (!string.IsNullOrEmpty(last) && !Related(_startModel, last)) hold = true;
            }
            if (!string.IsNullOrEmpty(last) && File.Exists(last)) LoadChecklist(last, hold);
            else _path.Text = L.T("scegli il file Excel della checklist");
            UpdateSelectionLabel();
            ShowEsito();
        }

        /// <summary>
        /// Riga di pulsanti che va a capo quando la finestra è stretta. Non «AutoSize»: una riga AutoSize si allarga per
        /// stare su una riga sola (e allargava tutta la finestra); qui la larghezza è quella della colonna e l'altezza
        /// si ricalcola da quanto serve a quella larghezza.
        /// </summary>
        private static FlowLayoutPanel Flow()
        {
            var f = new FlowLayoutPanel { AutoSize = false, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, WrapContents = true, Margin = new Padding(0, 2, 0, 2), Height = 30 };
            EventHandler fit = (s, e) =>
            {
                if (f.Width <= 0) return;
                int h = f.GetPreferredSize(new Size(f.Width, 0)).Height;
                if (h > 0 && Math.Abs(h - f.Height) > 1) f.Height = h;
            };
            f.SizeChanged += fit;
            f.ControlAdded += (s, e) => fit(s, e);
            f.Layout += (s, e) => fit(s, e);
            return f;
        }
        /// <summary>Riga a colonne: «stretch» è la colonna che si allarga con la finestra.</summary>
        private static TableLayoutPanel Grid(int cols, int stretch)
        {
            var t = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = cols, Margin = new Padding(0, 2, 0, 2) };
            for (int i = 0; i < cols; i++) t.ColumnStyles.Add(i == stretch ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
            return t;
        }
        /// <summary>Riquadro bianco con bordo sottile, titolo e (facoltativa) una riga di spiegazione.</summary>
        private static Control Card(string title, Control content, string hint, bool fill)
        {
            var card = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 10), Margin = new Padding(0, 4, 0, 4), BackColor = UiTheme.Panel };
            if (!fill) { card.AutoSize = true; card.AutoSizeMode = AutoSizeMode.GrowAndShrink; }
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = !fill, ColumnCount = 1, BackColor = Color.White };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // una colonna larga quanto il contenitore
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            t.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI Semibold", 9f), ForeColor = UiTheme.Ink, Margin = new Padding(0, 0, 0, 2) }, 0, 0);
            if (!string.IsNullOrEmpty(hint))
            {
                var h = new Label { Text = hint, AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = UiTheme.Muted, Font = new Font("Segoe UI", 8.25f), Margin = new Padding(0, 0, 0, 4) };
                t.Controls.Add(h, 0, 1);
                WrapIn(h, t, 4);
            }
            if (fill) card.MinimumSize = new Size(0, 140);
            content.Dock = DockStyle.Fill;
            t.Controls.Add(content, 0, 2);
            card.Controls.Add(t);
            return card;
        }

        /// <summary>Colonne dell'elenco: la colonna del testo prende lo spazio che resta (niente scorrimento di lato).</summary>
        private void FitColumns()
        {
            if (_list.Columns.Count < 6) return;
            int[] fixedW = { 60, 140, 0, 40, 55, 75 };
            int others = 0;
            for (int i = 0; i < fixedW.Length; i++) if (i != 2) { _list.Columns[i].Width = fixedW[i]; others += fixedW[i]; }
            _list.Columns[2].Width = Math.Max(120, _list.ClientSize.Width - others - 4);
        }

        /// <summary>Testo che va a capo alla larghezza del contenitore (meno «reserve» pixel), anche ridimensionando.</summary>
        private static void WrapIn(Label l, Control host, int reserve)
        {
            EventHandler fit = (s, e) => { int w = host.ClientSize.Width - reserve; if (w > 80) l.MaximumSize = new Size(w, l.MaximumSize.Height); };   // altezza massima com'era
            host.Resize += fit;
            host.HandleCreated += fit;
        }

        /// <summary>Colori dell'esito (sfondo, testo): SI verde, NO rosso, PARZIALE ambra, NA grigio.</summary>
        private static void EsitoColors(string v, out Color back, out Color fore)
        {
            switch (v)
            {
                case "SI": back = Color.FromArgb(234, 243, 222); fore = Color.FromArgb(59, 109, 17); break;
                case "NO": back = Color.FromArgb(252, 235, 235); fore = Color.FromArgb(163, 45, 45); break;
                case "PARZIALE": back = Color.FromArgb(250, 238, 218); fore = Color.FromArgb(133, 79, 11); break;
                default: back = Color.FromArgb(241, 239, 232); fore = Color.FromArgb(95, 94, 90); break;
            }
        }

        /// <summary>Pulsanti dell'esito come l'esito scelto (colorato quello attivo).</summary>
        private void ShowEsito()
        {
            string v = _esito.SelectedItem as string ?? "";
            foreach (CheckBox b in _esitoButtons)
            {
                bool on = (string)b.Tag == v;
                b.Checked = on;
                Color back, fore;
                EsitoColors((string)b.Tag, out back, out fore);
                b.BackColor = on ? back : Color.White;
                b.ForeColor = on ? fore : UiTheme.Muted;
                b.FlatAppearance.BorderColor = on ? fore : UiTheme.Border;
                b.FlatAppearance.CheckedBackColor = back;
                b.FlatAppearance.MouseOverBackColor = on ? back : UiTheme.Hover;
                b.Font = on ? new Font("Segoe UI Semibold", 8.5f) : new Font("Segoe UI", 8.5f);
            }
        }

        private static Label Lbl(string t) { return new Label { Text = t, AutoSize = true, Margin = new Padding(0, 7, 4, 0) }; }

        private sealed class ThemeOption
        {
            public string Text; public int Note;
            public override string ToString() { return Text; }
        }

        private string CurrentVoce { get { var i = _voce.SelectedItem as ChecklistItem; return i != null ? i.Id : null; } }

        // ------------------------------------------------------------------ checklist

        // ------------------------------------------------------------------ esporta / importa le annotazioni

        private void ExportNotes()
        {
            if (_notes == null) { _status.Text = L.T("Scegli prima la checklist."); return; }
            using (var d = new SaveFileDialog
            {
                Filter = L.T("Annotazioni ModelProof") + " (*" + ChecklistNotes.PackageExtension + ")|*" + ChecklistNotes.PackageExtension,
                Title = L.T("Esporta annotazioni"),
                FileName = Path.GetFileNameWithoutExtension(_notes.ChecklistPath) + "_annotazioni" + ChecklistNotes.PackageExtension
            })
            {
                if (File.Exists(_notes.ChecklistPath)) d.InitialDirectory = Path.GetDirectoryName(_notes.ChecklistPath);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    _notes.ExportPackage(d.FileName);
                    _status.Text = L.F("Annotazioni esportate: {0} ({1} annotazioni).", Path.GetFileName(d.FileName), _notes.Entries.Count);
                    Log.Write("Checklist", "annotazioni esportate in " + d.FileName);
                }
                catch (Exception ex) { Log.Error("Esporta annotazioni", ex); _status.Text = L.F("Esportazione non riuscita: {0}", ex.Message); }
            }
        }

        private void ChooseSidecarDir()
        {
            if (_notes == null) { _status.Text = L.T("Scegli prima la checklist."); return; }
            using (var d = new FolderBrowserDialog { Description = L.T("Cartella della copia automatica delle annotazioni (.mpnotes)") })
            {
                d.SelectedPath = !string.IsNullOrEmpty(_notes.SidecarDir) ? _notes.SidecarDir : Path.GetDirectoryName(_notes.ChecklistPath);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                _notes.SidecarDir = d.SelectedPath;
                Commit(false);
                _notes.UpdateSidecar();
                _status.Text = L.F("Copia automatica delle annotazioni in: {0}", d.SelectedPath);
            }
        }

        /// <summary>Importa un pacchetto (file scelto, o «package» dato): sostituisce le annotazioni o aggiunge le mancanti.</summary>
        private void ImportNotes(string package, bool askMode = true)
        {
            if (_notes == null) { _status.Text = L.T("Scegli prima la checklist in cui importare le annotazioni."); return; }
            if (package == null)
                using (var d = new OpenFileDialog
                {
                    Filter = L.T("Annotazioni ModelProof") + " (*" + ChecklistNotes.PackageExtension + ")|*" + ChecklistNotes.PackageExtension,
                    Title = L.T("Importa annotazioni")
                })
                {
                    if (File.Exists(_notes.ChecklistPath)) d.InitialDirectory = Path.GetDirectoryName(_notes.ChecklistPath);
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    package = d.FileName;
                }
            try
            {
                ChecklistNotes imp = ChecklistNotes.ReadPackage(package, _notes.ChecklistPath);
                bool replace = true;
                if (askMode && _notes.Entries.Count > 0)
                {
                    int c = Choice(L.F("Il file contiene {0} annotazioni; questa checklist ne ha già {1}.", imp.Entries.Count, _notes.Entries.Count),
                        L.T("Aggiungi le mancanti"), L.T("Sostituisci tutto"), L.T("Annulla"));
                    if (c < 0 || c == 2) return;
                    replace = c == 1;
                }
                if (replace)
                {
                    _notes = imp;
                    Commit();   // Ctrl+Z torna alle annotazioni di prima
                    _status.Text = L.F("Annotazioni caricate da {0}: {1}.", Path.GetFileName(package), imp.Entries.Count);
                }
                else
                {
                    int added = _notes.MergeFrom(imp);
                    Commit();
                    _status.Text = L.F("Aggiunte {0} annotazioni da {1} (da scrivere nell'Excel).", added, Path.GetFileName(package));
                }
                Log.Write("Checklist", "annotazioni importate da " + package + (replace ? " (sostituite)" : " (aggiunte le mancanti)"));
                ShowWordTarget();
                FillList();
                _lastSig = null;
                RenderSheet();
            }
            catch (Exception ex) { Log.Error("Importa annotazioni", ex); _status.Text = L.F("Importazione non riuscita: {0}", ex.Message); }
        }

        /// <summary>
        /// Copia delle annotazioni accanto all'Excel («nome.mpnotes»): se su questo PC non ce ne sono, o se quella copia è
        /// più recente e diversa (es. aggiornata su un altro PC), si chiede se caricarla. true = domanda fatta.
        /// </summary>
        private bool OfferSidecar(string checklist)
        {
            try
            {
                string side = _notes.SidecarFile();
                if (side.Length == 0 || !File.Exists(side)) return false;
                DateTime saved; string hash;
                ChecklistNotes.PackageInfo(side, out saved, out hash);
                bool none = _notes.Entries.Count == 0;
                if (!none)
                {
                    if (hash.Length == 0 || hash == _notes.ContentHash()) return false;
                    if (saved <= ChecklistNotes.SavedUtc(checklist).AddMinutes(1)) return false;   // le mie sono più recenti
                }
                string when = saved > DateTime.MinValue ? saved.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : "?";
                int c = none
                    ? Choice(L.F("Accanto alla checklist c'è il file delle annotazioni «{0}» (salvato il {1}), ma su questo PC non ce ne sono. Lo carico?", Path.GetFileName(side), when),
                        L.T("Carica le annotazioni"), L.T("No"))
                    : Choice(L.F("Accanto alla checklist c'è il file delle annotazioni «{0}», salvato il {1}: è più recente e diverso da quelle di questo PC (forse aggiornato su un altro PC).", Path.GetFileName(side), when),
                        L.T("Carica quelle (sostituisce)"), L.T("Aggiungi le mancanti"), L.T("Tieni le mie"));
                if (c == 0) ImportNotes(side, false);
                else if (c == 1 && !none)
                {
                    ChecklistNotes imp = ChecklistNotes.ReadPackage(side, checklist);
                    int added = _notes.MergeFrom(imp);
                    Commit();
                    _status.Text = L.F("Aggiunte {0} annotazioni da {1} (da scrivere nell'Excel).", added, Path.GetFileName(side));
                }
                return true;
            }
            catch (Exception ex) { Log.Error("Annotazioni accanto all'Excel", ex); return false; }
        }

        private string _modelPath = "";   // modello di Revit da cui si è aperta la finestra
        private static string _startModel = "";   // modello con cui si crea la finestra (per scegliere la checklist)
        private string _heldOffers = "";  // checklist caricata senza le domande (di un altro modello): si fanno se la si tiene

        /// <summary>
        /// Checklist del modello: quella usata l'ultima volta con questo modello; se non ce n'è una e quella caricata
        /// sta in un'altra cartella (es. un altro edificio), si chiede se sceglierne un'altra, così le annotazioni del
        /// nuovo modello non finiscono nella checklist di prima.
        /// </summary>
        private void FollowModel(string model)
        {
            if (string.Equals(model, _modelPath, StringComparison.OrdinalIgnoreCase)) return;
            _modelPath = model;
            try
            {
                string mapped = ChecklistFor(model);
                string current = _notes != null ? _notes.ChecklistPath ?? "" : "";
                if (mapped.Length > 0 && File.Exists(mapped))
                {
                    if (!string.Equals(mapped, current, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadChecklist(mapped);
                        _status.Text = L.F("Checklist di questo modello: {0}", Path.GetFileName(mapped));
                    }
                    return;
                }
                if (current.Length == 0 || !File.Exists(current)) return;
                if (Related(model, current)) { RememberChecklist(model, current); return; }
                int c = Choice(L.F("La checklist caricata è in un'altra cartella rispetto al modello aperto:\n\nmodello: {0}\nchecklist: {1}\n\nLe annotazioni nuove andrebbero in questa checklist. Ne scegli un'altra per questo modello?",
                        model, current),
                    L.T("Scegli la checklist…"), L.T("Usa questa"), L.T("Più tardi"));
                if (c == 0) ChooseChecklist();
                else if (c == 1)
                {
                    RememberChecklist(model, current);
                    if (string.Equals(_heldOffers, current, StringComparison.OrdinalIgnoreCase))
                    {
                        _heldOffers = "";
                        OfferSidecar(current);
                        OfferHandWritten();
                    }
                }
                else _modelPath = "";   // si richiede la prossima volta
            }
            catch (Exception ex) { Log.Error("Checklist del modello", ex); }
        }

        /// <summary>
        /// La checklist è dello stesso progetto o edificio del modello: sta nella cartella del modello (o sotto), oppure
        /// sotto la cartella superiore ma in una sottocartella senza modelli (es. «edificio\MODELLI» e
        /// «edificio\DOCUMENTI»). Con i modelli direttamente nella cartella dell'edificio, la superiore contiene gli
        /// altri edifici: la cartella di un altro edificio ha i suoi .rvt, quindi non è dello stesso progetto.
        /// </summary>
        private static bool Related(string model, string checklist)
        {
            string dir = (Path.GetDirectoryName(model) ?? "").TrimEnd('\\');
            if (dir.Length == 0) return false;
            if (checklist.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            string up = (Path.GetDirectoryName(dir) ?? "").TrimEnd('\\');
            if (up.Length < 3 || !checklist.StartsWith(up + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            string rest = checklist.Substring(up.Length + 1);
            int k = rest.IndexOf('\\');
            if (k <= 0) return true;   // checklist direttamente nella cartella superiore
            string sub = Path.Combine(up, rest.Substring(0, k));
            try
            {
                // modelli nella sottocartella o un livello sotto (es. «altro edificio\MODELLI»)
                if (Directory.EnumerateFiles(sub, "*.rvt").Any()) return false;
                foreach (string d in Directory.EnumerateDirectories(sub))
                    if (Directory.EnumerateFiles(d, "*.rvt").Any()) return false;
                return true;
            }
            catch (Exception) { return false; }
        }

        private static string ChecklistFor(string model)
        {
            var list = Settings.Current.ChecklistByModel ?? new List<string>();
            string line = list.FirstOrDefault(l => l.StartsWith(model + "\t", StringComparison.OrdinalIgnoreCase));
            return line == null ? "" : line.Substring(model.Length + 1);
        }

        private static void RememberChecklist(string model, string checklist)
        {
            if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(checklist)) return;
            if (Settings.Current.ChecklistByModel == null) Settings.Current.ChecklistByModel = new List<string>();
            Settings.Current.ChecklistByModel.RemoveAll(l => l.StartsWith(model + "\t", StringComparison.OrdinalIgnoreCase));
            Settings.Current.ChecklistByModel.Add(model + "\t" + checklist);
            while (Settings.Current.ChecklistByModel.Count > 200) Settings.Current.ChecklistByModel.RemoveAt(0);
            Settings.Current.Save();
        }

        private void ChooseChecklist()
        {
            using (var d = new OpenFileDialog { Filter = L.T("Excel") + " (*.xlsx)|*.xlsx", Title = L.T("Checklist da compilare") })
            {
                if (_notes != null && File.Exists(_notes.ChecklistPath)) d.InitialDirectory = Path.GetDirectoryName(_notes.ChecklistPath);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                LoadChecklist(d.FileName);
            }
        }

        private void LoadChecklist(string path, bool holdOffers = false)
        {
            _heldOffers = holdOffers ? path : "";
            try
            {
                Log.Write("Apertura", "lettura della checklist");
                ChecklistXlsx x = ChecklistXlsx.Read(path);
                _items = x.Items;
                Log.Write("Apertura", "checklist letta, si leggono le annotazioni");
                _notes = ChecklistNotes.Load(path);
                // con il file delle annotazioni accanto all'Excel si propone quello (dopo, a finestra aggiornata)
                if (!holdOffers && !ChecklistNotes.HasSaved(path) && !File.Exists(_notes.SidecarFile())) OfferSameName(path);
                ResetUndo();
                Settings.Current.ChecklistPath = path;
                Settings.Current.Save();
                if (_modelPath.Length > 0) RememberChecklist(_modelPath, path);
                _path.Text = Path.GetFileName(path);
                Log.Write("Apertura", "annotazioni lette, si riempie la finestra");
                _xlsx = x;
                ShowWordTarget();
                string keep = CurrentVoce;
                _filling = true;
                _voce.Items.Clear();
                foreach (ChecklistItem i in _items) _voce.Items.Add(i);
                _filling = false;
                ChecklistItem sel = _items.FirstOrDefault(i => i.Id == keep) ?? _items.FirstOrDefault();
                if (sel != null) _voce.SelectedItem = sel; else VoceChanged();
                _status.Text = L.F("{0} voci lette dal foglio «{1}».", _items.Count, x.SheetName);
                // dopo che la finestra si è aggiornata (all'avvio: quando compare)
                Action after = () => { if (holdOffers) return; if (_notes != null && string.Equals(_notes.ChecklistPath, path, StringComparison.OrdinalIgnoreCase)) OfferSidecar(path); OfferHandWritten(); };
                if (IsHandleCreated) BeginInvoke(after);
                else { EventHandler once = null; once = (s, e) => { Shown -= once; after(); }; Shown += once; }
            }
            catch (Exception ex)
            {
                Log.Error("Checklist", ex);
                _status.Text = L.F("Non riesco a leggere la checklist: {0}", ex.Message);
            }
        }

        private void VoceChanged()
        {
            UiWatch.Mark("VoceChanged");
            string voce = CurrentVoce;
            try { UpdateChips(); } catch (Exception ex) { Log.Error("Valori dai risultati", ex); }
            _filling = true;
            _esito.SelectedItem = _notes != null && voce != null ? _notes.Outcome(voce) : "";
            _filling = false;
            // temi: dal file regole ([TEMI_CHECKLIST]: voce, tema, nota) e quelli già usati nella voce
            string keep = _theme.Text;
            bool chosen = _themeChosen;   // rifare l'elenco dei temi non è «scegliere» il tema (valeva poi per le righe trascinate)
            _theme.Items.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CodeList list;
            if (_cfg != null && voce != null && _cfg.Lists.TryGetValue("TEMI_CHECKLIST", out list))
                foreach (ConfigRow r in list.Rows.Where(r => ChecklistXlsx.NormId(r.Cell(0)) == voce))
                {
                    int n; int.TryParse(r.Cell(2).Trim(), out n);
                    if (r.Cell(1).Trim().Length > 0 && seen.Add(r.Cell(1).Trim())) _theme.Items.Add(new ThemeOption { Text = r.Cell(1).Trim(), Note = n });
                }
            if (_notes != null && voce != null)
                foreach (NoteEntry e in _notes.Entries.Where(x => x.Voce == voce && x.Theme.Length > 0))
                    if (seen.Add(e.Theme)) _theme.Items.Add(new ThemeOption { Text = e.Theme, Note = e.Note });
            // temi salvati con ★ per questa voce
            if (voce != null)
                foreach (SavedTheme t in ChecklistNotes.LoadThemes().Where(x => x.Voce == voce))
                    if (seen.Add(t.Theme)) _theme.Items.Add(new ThemeOption { Text = t.Theme, Note = t.Note });
            _theme.Text = keep;
            _themeChosen = chosen;
            // file proposti
            _file.Items.Clear();
            foreach (string f in new[] { "File ARC", "File MEP", "File URS", "" }) _file.Items.Add(f);
            if (_file.Text.Length == 0 && _hostLabel.Length > 0) _file.Text = _hostLabel;
            FillList();
            // in modifica si può scegliere un'altra voce: l'annotazione ci passa al salvataggio
            if (_editing != null)
                _status.Text = _editing.Voce != voce
                    ? L.F("Al salvataggio l'annotazione passa dalla voce {0} alla voce {1} (con la sua immagine).", _editing.Voce, voce)
                    : L.T("Modifica dell'annotazione nei campi in alto: cambia testo, ID, tema o nota, poi «✓ Salva modifica» (Esc per annullare).");
        }

        // ------------------------------------------------------------------ selezione

        private void SetSelection(List<PickedElement> picked)
        {
            _picked = picked ?? new List<PickedElement>();
            bool hadDrop = _dropped != null;
            _dropped = null;
            if (_picked.Count > 0 && _editing == null) _file.Text = _picked.Select(p => p.File).Distinct().Count() == 1 ? _picked[0].File : _file.Text;
            UpdateSelectionLabel();
            if (hadDrop || _free.Text.Trim().Length > 0) RedrawDraft();   // la bozza a destra segue la selezione
        }

        private List<SheetBlock> _lastBlocks;   // ultima vista disegnata (per cambiare solo la bozza)
        private string _lastSig;                // annotazioni com'erano all'ultimo disegno completo
        private DateTime _lastFullRender = DateTime.MinValue;

        /// <summary>Impronta delle annotazioni e degli esiti: se non cambia, la vista a destra non va ricalcolata.</summary>
        private string NotesSignature()
        {
            if (_notes == null) return "";
            unchecked
            {
                int h = 17;
                foreach (NoteEntry e in _notes.Entries)
                {
                    h = h * 31 + (e.Voce ?? "").GetHashCode();
                    h = h * 31 + (e.Text ?? "").GetHashCode();
                    h = h * 31 + (e.Theme ?? "").GetHashCode();
                    h = h * 31 + (e.File ?? "").GetHashCode();
                    h = h * 31 + (e.Color ?? "").GetHashCode();
                    h = h * 31 + e.Note + (e.Written ? 7 : 3) + (int)e.Order * 13;
                }
                if (_notes.Notes != null)
                    foreach (FootNote f in _notes.Notes) h = h * 31 + f.Number + (f.Text ?? "").GetHashCode() + (f.Voce ?? "").GetHashCode();
                return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_xlsx) + "|" + _notes.Entries.Count + "|" + h + "|" + _onlyFilled.Checked + "|" + string.Join(",", _xlsx != null ? _xlsx.Items.Select(i => _notes.Outcome(i.Id)) : new string[0]);
            }
        }
        private string _lastBlocksVoce;

        /// <summary>
        /// Ridisegna la vista a destra per la sola bozza: si cambiano solo le righe della bozza nella voce scelta (prima si
        /// ricalcolavano tutte le voci a ogni pausa nella scrittura, e con checklist grandi la casella diventava lenta).
        /// </summary>
        private void RedrawDraft()
        {
            if (_split.Panel2Collapsed) return;   // checklist a destra nascosta: niente da ridisegnare
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try { RedrawDraftCore(); }
            finally
            {
                // ridisegno lento = scrittura a scatti: nel registro, per capire con quanti elementi succede
                if (watch.ElapsedMilliseconds > 150)
                    Log.Write("Checklist", "bozza ridisegnata in " + watch.ElapsedMilliseconds + " ms (" + _picked.Count + " elementi selezionati, " +
                        (_dropped != null ? _dropped.Count : 0) + " righe dei risultati)");
            }
        }

        private void RedrawDraftCore()
        {
            UiWatch.Mark("RedrawDraft");
            if (_lastBlocks != null && _lastBlocksVoce == CurrentVoce)
            {
                SheetBlock b = _lastBlocks.Find(x => x.Id == _lastBlocksVoce);
                if (b != null && b.DraftAt >= 0)
                {
                    try
                    {
                        b.Lines.RemoveAll(l => l.DraftPart);
                        var tmp = new List<SheetLine>();
                        AddDraft(tmp);
                        b.Lines.InsertRange(Math.Min(b.DraftAt, b.Lines.Count), tmp);
                        _sheet.SetBlocks(_lastBlocks, null);
                        return;
                    }
                    catch (Exception ex) { Log.Error("Bozza", ex); }
                }
            }
            _draftOnly = true;
            try { RenderSheet(); } finally { _draftOnly = false; }
        }

        private void UpdateSelectionLabel()
        {
            UiWatch.Mark("UpdateSelectionLabel");
            if (_dropped != null)
            {
                int msgs = _dropped.Select(i => i.Message).Distinct().Count();
                int phrased = _dropped.Count(i => Phrase(i) != null);
                _selection.Text = L.F("Dai risultati: {0} righe ({1} messaggi diversi). «Aggiungi selezione» crea un'annotazione per messaggio.", _dropped.Count, msgs) +
                    (phrased > 0 ? " " + L.F("{0} con una frase del file regole: un'annotazione per frase.", phrased) : "");
                return;
            }
            if (_picked.Count == 0) { _selection.Text = L.T("Nessun elemento selezionato in Revit (o trascina qui righe dai risultati della verifica)."); return; }
            _selection.Text = (_pin != null && _pin.Checked ? "📌 " : "") + string.Join("\n", _picked.GroupBy(p => p.File).Select(g => g.Key + ": " + ChecklistNaming.ItemText(g, _cfg)));
            if (_selection.Text.Length > 400) _selection.Text = _selection.Text.Substring(0, 400) + "…";
            if (_picked.Select(p => p.File).Distinct().Count() > 1)
                _selection.Text += "\n" + (Settings.Current.ChecklistOneAcrossFiles
                    ? L.T("→ un'annotazione sola per tutti i file (tasto destro su «Nuova annotazione» per cambiare)")
                    : L.T("→ un'annotazione per file (tasto destro su «Nuova annotazione» per farne una sola)"));
        }

        private sealed class DropNote { public string File = "", Theme = "", Text = ""; public int Note; }

        /// <summary>
        /// Annotazioni che nascono dalle righe trascinate: con una frase del file regole ([FRASI_CHECKLIST]) una per
        /// frase, nella forma dell'utente; le altre una per messaggio (in italiano), con gli elementi.
        /// </summary>
        private List<DropNote> BuildDropped(string theme, string extra, int note)
        {
            var res = new List<DropNote>();
            if (_dropped == null) return res;
            foreach (var byFile0 in _dropped.GroupBy(i => i.File))
            {
                var byFile = CombineSameElement(byFile0).GroupBy(i => byFile0.Key).First();
                foreach (var g in byFile.Where(i => Phrase(i) != null).GroupBy(i => PhraseKey(i)))
                {
                    ChecklistPhrase ph = Phrase(g.First());
                    var rows = g.ToList();
                    string text = ExpandPhrase(ph.Text, rows, byFile.Key);
                    if (extra.Length > 0) text += " " + extra;
                    res.Add(new DropNote { File = PhraseFile(ph.File, rows, byFile.Key), Theme = ph.Theme.Length > 0 ? ExpandPhrase(ph.Theme, rows, byFile.Key) : theme, Text = text, Note = ph.Note > 0 ? ph.Note : note });
                }
                foreach (var byMsg in byFile.Where(i => Phrase(i) == null).GroupBy(i => ItalianMessage(i)))
                {
                    var els = byMsg.Where(i => i.ElementId >= 0).Select(i => new PickedElement { File = byFile.Key, Category = i.Category, Id = i.ElementId }).ToList();
                    string items = els.Count > 0 ? ChecklistNaming.ItemText(els, _cfg) : "";
                    bool themeIsMsg = string.Equals(theme, byMsg.Key, StringComparison.CurrentCulture);
                    string text = extra.Length > 0 && MentionsAll(extra, els.Select(x => x.Id)) ? extra
                        : extra.Length > 0 && items.Length > 0 ? items + " " + extra
                        : items.Length == 0 ? byMsg.Key
                        : theme.Length > 0 && themeIsMsg ? items : items + " – " + byMsg.Key;
                    res.Add(new DropNote { File = byFile.Key, Theme = theme, Text = text, Note = note });
                }
            }
            return res;
        }

        /// <summary>
        /// Stesso elemento con più problemi della stessa regola (es. codice livello e codice zona): se in [FRASI_CHECKLIST]
        /// c'è una frase con «contiene» = «a + b» che torna solo con i messaggi messi insieme, le righe diventano una
        /// (messaggi uniti con « – »), così la frase comune raccoglie gli elementi con tutti e due i problemi e le altre
        /// frasi quelli con uno solo.
        /// </summary>
        private List<Issue> CombineSameElement(IEnumerable<Issue> issues)
        {
            var list = issues.ToList();
            var res = new List<Issue>();
            foreach (var g in list.GroupBy(i => (i.Rule ?? "") + "|" + i.ElementId))
            {
                var rows = g.GroupBy(i => i.Message ?? "").Select(x => x.First()).ToList();
                if (rows.Count < 2 || g.First().ElementId < 0) { res.AddRange(g); continue; }
                Issue f = rows[0];
                var joined = new Issue
                {
                    File = f.File, Category = f.Category, ElementId = f.ElementId, Rule = f.Rule, Role = f.Role, Value = f.Value,
                    Kind = f.Kind, Field = f.Field, FamilyType = f.FamilyType, Error = rows.Any(r => r.Error),
                    Message = string.Join(" – ", rows.Select(r => r.Message ?? ""))
                };
                ChecklistPhrase ph = Phrase(joined);
                bool combined = ph != null && ph.Contains.Contains(" + ") &&
                    !rows.Any(r => { ChecklistPhrase one = Phrase(r); return one != null && one.Index == ph.Index; });
                if (combined) res.Add(joined); else res.AddRange(g);
            }
            return res;
        }

        // ------------------------------------------------------------------ frasi per le righe dei risultati

        private sealed class ChecklistPhrase
        {
            public int Index;
            public string Rule = "", Contains = "", Theme = "", Text = "", File = "";   // File: etichetta del file al posto di quella della riga
            public int Note;
        }

        /// <summary>
        /// [FRASI_CHECKLIST] del file regole: regola, il messaggio contiene (vuoto o «-» = qualsiasi; «a + b» = tutti e due),
        /// tema, frase, nota, file (facoltativo: etichetta del file al posto di quella della riga; «{entrambi}» = il file
        /// della riga e l'altro citato nel messaggio, per i confronti tra due file).
        /// Segnaposto: {elementi} (muri ID: 1,2 e porte ID: 3), {ids} (ID: 1,2,3), {campo}, {modello} (ARC, IMP, URS), {valore}, {valori} (valori
        /// diversi delle righe, separati da virgole), {categoria}, {categorie} (nomi italiani delle categorie delle righe, separati
        /// da virgole: righe di categorie diverse in un'annotazione sola), {categorie_revit} (le stesse con il nome di Revit, in
        /// ordine alfabetico), {messaggi} (messaggi diversi delle righe), {1*} {2*} (valori diversi di quella parte del
        /// messaggio in tutte le righe; {2*"} tra virgolette, l'ultimo con «e»), {messaggio}, {1} {2} {3} (parti del messaggio),
        /// {parte} (il testo tra « » del messaggio: la parte che non va o il codice non in elenco), {motivi} (tutti i
        /// problemi del messaggio detti a parole, dalle righe della stessa regola con la frase che comincia con «+»),
        /// {plurale|singolare} (es. {le categorie|la categoria}: il singolare quando la lista ha un valore solo).
        /// </summary>
        private List<ChecklistPhrase> Phrases()
        {
            var res = new List<ChecklistPhrase>();
            CodeList list;
            if (_cfg == null || !_cfg.Lists.TryGetValue("FRASI_CHECKLIST", out list)) return res;
            foreach (ConfigRow r in list.Rows)
            {
                if (r.Cell(0).Trim().Length == 0 || r.Cell(3).Trim().Length == 0) continue;
                int n; int.TryParse(r.Cell(4).Trim(), out n);
                string c = r.Cell(1).Trim();
                res.Add(new ChecklistPhrase { Index = res.Count, Rule = r.Cell(0).Trim(), Contains = c == "-" ? "" : c, Theme = r.Cell(2).Trim() == "-" ? "" : r.Cell(2).Trim(), Text = r.Cell(3).Trim(), Note = n,
                    File = r.Cell(5).Trim() == "-" ? "" : r.Cell(5).Trim() });
            }
            return res;
        }

        /// <summary>
        /// File dell'annotazione da una frase: vuoto = quello delle righe; «{entrambi}» = quello delle righe e l'altro
        /// file citato nel messaggio (confronti tra due file: «File ARC e MEP»); altrimenti il testo scritto.
        /// </summary>
        private string PhraseFile(string spec, List<Issue> rows, string rowFile)
        {
            if (string.IsNullOrEmpty(spec)) return rowFile;
            if (!spec.Contains("{entrambi}"))
            {
                // segnaposto della frase (es. «File {1}»: il file da correggere citato nel messaggio)
                if (spec.IndexOf('{') < 0) return spec;
                string f = ExpandPhrase(spec, rows, rowFile).Trim();
                if (f.Length == 0) return rowFile;
                return f.StartsWith("File ", StringComparison.OrdinalIgnoreCase) ? f : "File " + f;
            }
            var labels = new List<string> { rowFile };
            foreach (Issue i in rows)
            {
                string[] a;
                L.Italian(i.Message ?? "", out a);
                // il messaggio del confronto cita l'altro modello (ruolo e nome del file)
                for (int k = 0; k + 1 < a.Length; k++)
                {
                    string other = RoleLabel(a[k], a[k + 1]);
                    if (other.Length > 0 && !other.StartsWith("File " + a[k + 1], StringComparison.Ordinal) && !labels.Contains(other)) { labels.Add(other); break; }
                }
            }
            labels = labels.Where(l => l.Length > 0).OrderBy(l => ChecklistNotes.FileRank(l)).ToList();
            string joined = labels.Count <= 1 ? (labels.FirstOrDefault() ?? "")
                : labels.All(l => l.StartsWith("File ", StringComparison.Ordinal))
                    ? "File " + string.Join(", ", labels.Take(labels.Count - 1).Select(l => l.Substring(5))) + " e " + labels.Last().Substring(5)
                    : string.Join(", ", labels.Take(labels.Count - 1)) + " e " + labels.Last();
            return spec.Replace("{entrambi}", joined);
        }

        private static string ItalianMessage(Issue i)
        {
            string[] args;
            return L.Italian(i.Message ?? "", out args);
        }

        private ChecklistPhrase Phrase(Issue i)
        {
            // «contiene» guarda anche il campo (in italiano), es. «Survey Point + diverso da»: lo stesso messaggio vale
            // per campi diversi
            string[] fa;
            string msg = ItalianMessage(i) + " | " + L.Italian(i.Field ?? "", out fa);
            return Phrases().FirstOrDefault(p => !p.Text.StartsWith("+", StringComparison.Ordinal) && string.Equals(p.Rule, i.Rule ?? "", StringComparison.OrdinalIgnoreCase) &&
                (p.Contains.Length == 0 || p.Contains.Split(new[] { " + " }, StringSplitOptions.RemoveEmptyEntries)
                    .All(part => msg.IndexOf(part.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)));   // «a + b» = deve contenere a e b
        }

        /// <summary>Righe che vanno nella stessa frase: stessa frase e stessi valori dei segnaposto non raccolti.</summary>
        private string PhraseKey(Issue i)
        {
            ChecklistPhrase p = Phrase(i);
            string all = OptionalParts(p.Theme) + "|" + OptionalParts(p.Text);
            string[] args;
            L.Italian(i.Message ?? "", out args);
            var key = new System.Text.StringBuilder(p.Index.ToString(CultureInfo.InvariantCulture));
            if (all.Contains("{campo}")) key.Append('|').Append(i.Field);
            if (all.Contains("{valore}")) key.Append('|').Append(i.Value);
            if (all.Contains("{categoria}")) key.Append('|').Append(i.Category);
            if (all.Contains("{messaggio}") || all.Contains("{motivi}") || all.Contains("{parte}")) key.Append('|').Append(ItalianMessage(i));
            for (int k = 1; k <= 4; k++)
                if (all.Contains("{" + k + "}")) key.Append('|').Append(args.Length >= k ? args[k - 1] : "");
            return key.ToString();
        }

        private static readonly System.Text.RegularExpressions.Regex RxOptional =
            new System.Text.RegularExpressions.Regex(@"\[\[(.*?)\]\]", System.Text.RegularExpressions.RegexOptions.Singleline);

        /// <summary>
        /// Parti facoltative delle frasi del file regole, tra [[ ]] (es. il valore trovato): con l'impostazione «dettagli
        /// nelle frasi» restano (senza le parentesi), altrimenti si tolgono. Valgono anche per come si raggruppano le righe.
        /// </summary>
        private static string OptionalParts(string t)
        {
            if (string.IsNullOrEmpty(t) || t.IndexOf("[[", StringComparison.Ordinal) < 0) return t ?? "";
            return RxOptional.Replace(t, Settings.Current.ChecklistPhraseDetails ? "$1" : "");
        }

        private string ExpandPhrase(string template, List<Issue> rows, string file)
        {
            template = OptionalParts(template);
            Issue first = rows[0];
            string[] args;
            string msg = L.Italian(first.Message ?? "", out args);
            var els = rows.Where(i => i.ElementId >= 0).GroupBy(i => i.ElementId).Select(g => g.First())
                .Select(i => new PickedElement { File = file, Category = i.Category, Id = i.ElementId }).ToList();
            string items = els.Count > 0 ? ChecklistNaming.ItemText(els, _cfg) : "";
            // {plurale|singolare}: si sceglie dal numero di valori della lista nella frase (categorie o {k*}), altrimenti
            // dal numero di elementi (o di righe)
            int count = template.Contains("{categorie") ? rows.Select(i => i.Category ?? "").Where(c => c.Length > 0).Distinct().Count()
                : els.Count > 0 ? els.Count : rows.Count;
            for (int k = 1; k <= 4; k++)
                if (template.Contains("{" + k + "*"))
                {
                    int idx = k - 1;
                    count = rows.Select(i => { string[] a; L.Italian(i.Message ?? "", out a); return a.Length > idx ? a[idx] : ""; })
                        .Where(v => v.Length > 0).Distinct().Count();
                    break;
                }
            // {plurale|singolare} subito prima di {k}: si conta l'elenco di quella parte del messaggio (es. «2, 5» = 2)
            template = System.Text.RegularExpressions.Regex.Replace(template, @"\{([^{}|]*)\|([^{}|]*)\}(\s*)(?=\{(\d)\})", m =>
            {
                int kk = m.Groups[4].Value[0] - '0';
                string v = args.Length >= kk && kk > 0 ? args[kk - 1] : "";
                bool one = v.Length > 0 && !v.Contains(", ") && !v.Contains(" e ");
                return (one ? m.Groups[2].Value : m.Groups[1].Value) + m.Groups[3].Value;
            });
            template = System.Text.RegularExpressions.Regex.Replace(template, @"\{([^{}|]*)\|([^{}|]*)\}",
                m => count == 1 ? m.Groups[2].Value : m.Groups[1].Value);
            string t = template
                .Replace("{Elementi}", items.Length > 0 ? char.ToUpper(items[0], CultureInfo.CurrentCulture) + items.Substring(1) : "")   // con la maiuscola (a inizio frase)
                .Replace("{elementi}", items)
                // {ids_nomi}: ID e nome (tipo, materiale, locale…) di ogni elemento, es. ID: 12 "A", 15 "B"
                .Replace("{ids_nomi}", els.Count > 0 ? "ID: " + string.Join(", ", els.Select(e =>
                {
                    Issue r = rows.FirstOrDefault(x => x.ElementId == e.Id && (x.FamilyType ?? "").Length > 0);
                    string id = e.Id.ToString(CultureInfo.InvariantCulture);
                    return r != null ? id + " \"" + r.FamilyType + "\"" : id;
                })) : "")
                .Replace("{ids}", els.Count > 0 ? "ID: " + string.Join(",", els.Select(e => e.Id.ToString(CultureInfo.InvariantCulture))) : "")
                .Replace("{valori}", string.Join(", ", rows.Select(i => (i.Value ?? "").Length > 0 ? i.Value : i.Field ?? "").Where(v => v.Length > 0).Distinct()))
                .Replace("{campo}", first.Field ?? "")
                .Replace("{modello}", first.Role ?? "")   // ruolo del file della riga (ARC, IMP, URS)
                .Replace("{valore}", first.Value ?? "")
                .Replace("{categorie_revit}", string.Join(", ", rows.Select(i => i.Category ?? "").Where(c => c.Length > 0).Distinct()
                    .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase)))
                .Replace("{categorie}", string.Join(", ", rows.Select(i => i.Category ?? "").Where(c => c.Length > 0).Distinct()
                    .Select(c => ChecklistNaming.ItalianName(c, _cfg, false)).Distinct()))
                .Replace("{categoria}", ChecklistNaming.ItalianName(first.Category, _cfg, els.Count == 1))
                .Replace("{messaggio}", msg)
                // {parte} = il primo testo tra « » del messaggio: la parte che non va («la parte {X} è «…»») o il codice
                // non in elenco («… non è nell'elenco»)
                .Replace("{parte}", System.Text.RegularExpressions.Regex.Match(msg, "«([^»]*)»").Groups[1].Value);
            if (t.Contains("{motivi}"))
            {
                string why = Reasons(first.Rule, msg);
                t = why.Length > 0 ? t.Replace("{motivi}", why)
                    : System.Text.RegularExpressions.Regex.Replace(t, @"\s*[:,;–-]?\s*\(?\{motivi\}\)?", "");   // nessun motivo riconosciuto: si toglie
            }
            // segnaposto su tutte le righe: {messaggi} = messaggi diversi; {1*} {2*}… = valori diversi di quella parte
            if (t.Contains("{messaggi}"))
                t = t.Replace("{messaggi}", string.Join("; ", rows.Select(i => { string[] a; return L.Italian(i.Message ?? "", out a); }).Where(m => m.Length > 0).Distinct()));
            for (int k = 1; k <= 4; k++)
            {
                int idx = k - 1;
                string all = "{" + k + "*}", quoted = "{" + k + "*\"}";
                if (!t.Contains(all) && !t.Contains(quoted)) continue;
                var vals = rows.Select(i => { string[] a; L.Italian(i.Message ?? "", out a); return a.Length > idx ? a[idx] : ""; })
                    .Where(v => v.Length > 0).Distinct().OrderBy(v => v, StringComparer.CurrentCultureIgnoreCase).ToList();
                t = t.Replace(all, string.Join(", ", vals));
                // {2*"} = tra virgolette, l'ultimo con «e»: "A" e "B"
                var q = vals.Select(v => "\"" + v + "\"").ToList();
                t = t.Replace(quoted, q.Count <= 1 ? string.Join("", q) : string.Join(", ", q.Take(q.Count - 1)) + " e " + q[q.Count - 1]);
            }
            for (int k = 1; k <= 4; k++) t = t.Replace("{" + k + "}", args.Length >= k ? args[k - 1] : "");
            return System.Text.RegularExpressions.Regex.Replace(t, @"\s{2,}", " ").Trim();
        }

        /// <summary>
        /// {motivi}: per ogni problema del messaggio (dopo « – », separati da «; ») la prima riga di [FRASI_CHECKLIST] della
        /// regola con la frase che comincia con «+» e il cui «contiene» c'è nel problema; i testi (senza «+», con {parte} =
        /// il testo tra « » di quel problema) separati da virgole.
        /// </summary>
        private string Reasons(string rule, string msg)
        {
            var frags = Phrases().Where(p => p.Text.StartsWith("+", StringComparison.Ordinal) && string.Equals(p.Rule, rule ?? "", StringComparison.OrdinalIgnoreCase)).ToList();
            if (frags.Count == 0) return "";
            var res = new List<string>();
            foreach (string part in msg.Split(new[] { " – " }, StringSplitOptions.None).SelectMany(x => x.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries)))
            {
                ChecklistPhrase f = frags.FirstOrDefault(p => p.Contains.Length == 0 || p.Contains.Split(new[] { " + " }, StringSplitOptions.RemoveEmptyEntries)
                    .All(c => part.IndexOf(c.Trim(), StringComparison.OrdinalIgnoreCase) >= 0));
                if (f == null || (f.Contains.Length == 0 && part == msg)) continue;
                string s = f.Text.Substring(1).Trim().Replace("{parte}", System.Text.RegularExpressions.Regex.Match(part, "«([^»]*)»").Groups[1].Value);
                if (s.Length > 0 && !res.Contains(s)) res.Add(s);
            }
            return string.Join(", ", res);
        }

        private bool Ready()
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return false; }
            if (CurrentVoce == null) { _status.Text = L.T("Scegli la voce della checklist."); return false; }
            _notes.NewColor = _color;   // le annotazioni nuove prendono il colore scelto
            return true;
        }

        private static readonly string[][] Colors =
        {
            new[] { "FF0000", "Rosso: provvisoria, da riprendere" },
            new[] { "ED7D31", "Arancione" },
            new[] { "0070C0", "Blu" },
            new[] { "00B050", "Verde" },
            new[] { "7030A0", "Viola" },
        };

        /// <summary>Voci del menu dei colori: normale, i colori proposti, «Altro colore…».</summary>
        private void FillColorMenu(ToolStripItemCollection items, Action<string> pick)
        {
            items.Add(L.T("Normale (nessun colore)"), null, (s, e) => pick(""));
            foreach (string[] c in Colors)
            {
                string hex = c[0];
                var it = new ToolStripMenuItem(L.T(c[1]), ColorSwatch(hex), (s, e) => pick(hex));
                items.Add(it);
            }
            items.Add(L.T("Altro colore…"), null, (s, e) =>
            {
                using (var d = new ColorDialog { FullOpen = true, AnyColor = true })
                {
                    if (_color.Length == 6) d.Color = ChecklistColor(_color);
                    if (d.ShowDialog(this) == DialogResult.OK) pick((d.Color.R << 16 | d.Color.G << 8 | d.Color.B).ToString("X6", CultureInfo.InvariantCulture));
                }
            });
        }

        private static Image ColorSwatch(string hex)
        {
            var b = new Bitmap(12, 12);
            using (var g = Graphics.FromImage(b))
            using (var br = new SolidBrush(ChecklistColor(hex)))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(br, 1, 1, 10, 10);
            }
            return b;
        }

        internal static Color ChecklistColor(string hex)
        {
            int v;
            if (string.IsNullOrEmpty(hex) || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return UiTheme.Ink;
            return Color.FromArgb((v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
        }

        /// <summary>Colore scelto per le annotazioni nuove (o per quella in modifica): il pallino del pulsante lo mostra.</summary>
        private void SetColor(string hex)
        {
            _color = hex ?? "";
            _colorBtn.ForeColor = _color.Length == 6 ? ChecklistColor(_color) : UiTheme.Ink;
            _colorBtn.Text = _color.Length == 6 ? (_color == "FF0000" ? L.T("● Provvisoria") : L.T("● Colorata")) : L.T("● Colore");
            _colorBtn.Invalidate();
        }

        /// <summary>
        /// «Nuova annotazione»: elementi selezionati (o righe trascinate) + testo del riquadro; senza elementi, solo il
        /// testo. Se il testo contiene già gli ID degli elementi (scritti con «Inserisci ID nel testo»), non si ripetono.
        /// </summary>
        private void AddAnnotation(bool textOnly = false)
        {
            if (!Ready()) return;
            if (textOnly && _free.Text.Trim().Length == 0 && _drafts == null) { _status.Text = L.T("Scrivi prima il testo del commento."); return; }
            bool hasElements = !textOnly && !_textFromDrop && (_dropped != null || _picked.Count > 0);
            // ID scritti a mano nel testo: vale il testo così com'è, senza gli elementi selezionati in Revit (o delle righe
            // trascinate) davanti divisi per categoria
            bool ownIds = hasElements && !Settings.Current.ChecklistSelectionWithOwnIds &&
                System.Text.RegularExpressions.Regex.IsMatch(_free.Text ?? "", @"\bID\s*:?\s*\d{4,}");   // «ID: 123456» nel testo
            if (ownIds) hasElements = false;
            _textFromDrop = false;
            int before = _notes.Entries.Count;
            if (_drafts != null) AddDrafts();
            else if (!hasElements)
            {
                if (_free.Text.Trim().Length == 0) { _status.Text = L.T("Seleziona elementi in Revit o scrivi un testo, poi «Nuova annotazione»."); return; }
                AddText();
            }
            else AddSelection();
            if (ownIds && _notes.Entries.Count > before) _status.Text = L.T("Aggiunto il testo con i tuoi ID, senza gli elementi selezionati in Revit.");
            if (ownIds) _dropped = null;
            if (Settings.Current.ChecklistClearAfterAdd && _notes != null && _notes.Entries.Count > before) ClearThemeAndNote();
            // il colore vale per l'annotazione appena aggiunta: dopo si torna al normale (se restasse acceso, tutte le
            // annotazioni seguenti diventerebbero rosse senza accorgersene)
            if (_notes != null && _notes.Entries.Count > before && _color.Length > 0)
            {
                SetColor("");
                _status.Text += (_status.Text.Length > 0 ? " " : "") + L.T("Colore tornato normale per le prossime.");
            }
            CheckNoteTexts();
        }

        /// <summary>
        /// Note usate nella voce senza testo (es. numero dal file regole): se il numero è già nella colonna delle note
        /// della voce nell'Excel («2 Relativo a…») va bene (non si ripete); altrimenti si avvisa: il testo si aggiunge con
        /// «Note…». Il testo non si riprende dall'Excel: le note valgono per tutta la checklist e una nota scritta per una
        /// voce («relativo al punto 6.5») finirebbe nelle altre.
        /// </summary>
        private void CheckNoteTexts()
        {
            string voce = CurrentVoce;
            if (_notes == null || voce == null) return;
            string cell = "";
            try
            {
                ChecklistItem item = _items.FirstOrDefault(i => i.Id == voce);
                if (item != null && _xlsx != null) cell = _xlsx.GetText(item.Row, "N");
            }
            catch { }
            HashSet<int> inCell = ChecklistNotes.NotesIn(cell);
            var missing = _notes.Entries.Where(e => e.Voce == voce).SelectMany(e => e.AllNotes()).Distinct()
                .Where(n => _notes.NoteText(n, voce).Length == 0 && !inCell.Contains(n)).OrderBy(n => n).ToList();
            if (missing.Count > 0)
                _status.Text = L.F("La nota {0} non ha un testo: aggiungilo con «Note…» (altrimenti nell'Excel c'è solo il numero).", string.Join(", ", missing));
        }

        private static readonly System.Text.RegularExpressions.Regex RxId = new System.Text.RegularExpressions.Regex(@"(?<!\d)\d{4,9}(?!\d)");

        private static HashSet<long> IdsIn(string text)
        {
            var set = new HashSet<long>();
            foreach (System.Text.RegularExpressions.Match m in RxId.Matches(text ?? ""))
            {
                long v;
                if (long.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) set.Add(v);
            }
            return set;
        }

        /// <summary>
        /// Elementi già citati nella voce: in un'annotazione con lo stesso tema (probabile doppione), con un altro tema,
        /// o nella cella dei commenti dell'Excel (anche scritti a mano). Se ce ne sono, si chiede se aggiungere comunque.
        /// </summary>
        private bool ConfirmDuplicates(string voce, string theme, List<Tuple<string, long>> ids)
        {
            if (_notes == null || ids.Count == 0) return true;
            var found = new List<string>();
            var reported = new HashSet<long>();
            foreach (NoteEntry e in _notes.Entries.Where(x => x.Voce == voce))
            {
                HashSet<long> inEntry = IdsIn(e.Text);
                var same = ids.Where(t => string.Equals(t.Item1, e.File, StringComparison.OrdinalIgnoreCase) && inEntry.Contains(t.Item2) && !reported.Contains(t.Item2))
                    .Select(t => t.Item2).Distinct().ToList();
                if (same.Count == 0) continue;
                foreach (long id in same) reported.Add(id);
                string where = string.Equals(e.Theme, theme, StringComparison.CurrentCultureIgnoreCase)
                    ? (theme.Length > 0 ? L.F("stesso tema «{0}»", theme) : L.T("stessa voce, senza tema"))
                    : (e.Theme.Length > 0 ? L.F("altro tema «{0}»", e.Theme) : L.T("frase senza tema"));
                found.Add(string.Join(", ", same) + " – " + where + (e.Written ? "" : " " + L.T("(da scrivere)")));
            }
            // cella dei commenti dell'Excel (testo dell'utente compreso)
            try
            {
                ChecklistItem item = _items.FirstOrDefault(i => i.Id == voce);
                if (item != null && _xlsx != null)
                {
                    HashSet<long> inCell = IdsIn(_xlsx.GetText(item.Row, "M"));
                    var cell = ids.Select(t => t.Item2).Where(id => inCell.Contains(id) && !reported.Contains(id)).Distinct().ToList();
                    if (cell.Count > 0) found.Add(string.Join(", ", cell) + " – " + L.T("già scritti nella cella della checklist"));
                }
            }
            catch (Exception ex) { Log.Debug("Doppioni", ex.Message); }
            if (found.Count == 0) return true;
            string msg = L.F("Nella voce {0} questi ID ci sono già:", voce) + "\n\n• " + string.Join("\n• ", found.Take(12)) +
                (found.Count > 12 ? "\n…" : "") + "\n\n" + L.T("Aggiungo comunque l'annotazione?");
            return MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) == DialogResult.Yes;
        }

        /// <summary>
        /// Testi quasi uguali (≥ 90%) ad annotazioni già nella voce: si chiede se aggiungerli lo stesso. True = aggiungi.
        /// </summary>
        private bool ConfirmSameText(string voce, IEnumerable<string> texts)
        {
            if (_notes == null) return true;
            var mine = _notes.Entries.Where(x => x.Voce == voce).ToList();
            var found = new List<string>();
            foreach (string t in texts)
            {
                string plain = NoteEntry.RxMark.Replace(t ?? "", "$1").Trim();
                if (plain.Length < 8) continue;
                NoteEntry same = mine.FirstOrDefault(x =>
                {
                    string p = NoteEntry.RxMark.Replace(x.Text ?? "", "$1").Trim().TrimEnd(';');
                    return p == plain || ChecklistNotes.Similarity(p, plain) >= 0.9;
                });
                if (same != null) found.Add("«" + (plain.Length > 120 ? plain.Substring(0, 120) + "…" : plain) + "»" + (same.Written ? "" : " " + L.T("(da scrivere)")));
            }
            if (found.Count == 0) return true;
            string msg = L.F("Nella voce {0} c'è già un'annotazione uguale o quasi:", voce) + "\n\n• " + string.Join("\n• ", found.Take(8)) +
                (found.Count > 8 ? "\n…" : "") + "\n\n" + L.T("Aggiungo comunque?");
            return MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        /// <summary>Il testo contiene già tutti gli ID: gli elementi non vanno ripetuti davanti.</summary>
        private static bool MentionsAll(string text, IEnumerable<long> ids)
        {
            var list = ids.ToList();
            return list.Count > 0 && list.All(id => System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<!\d)" + id.ToString(CultureInfo.InvariantCulture) + @"(?!\d)"));
        }

        private void AddSelection()
        {
            if (!Ready()) return;
            string voce = CurrentVoce, theme = _theme.Text.Trim();
            // testo scritto nel riquadro: fa parte della stessa annotazione («muri ID: … non correttamente allineati»)
            string extra = _free.Text.Trim().Replace("\r\n", " ").Replace("\n", " ");
            int note = (int)_note.Value;
            int added = 0;
            var created = new List<NoteEntry>();
            // ID già presenti nella voce: si chiede prima di aggiungere
            var newIds = _dropped != null
                ? _dropped.Where(i => i.ElementId >= 0).Select(i => Tuple.Create(i.File ?? "", i.ElementId)).ToList()
                : _picked.Select(p => Tuple.Create(p.File ?? "", p.Id)).ToList();
            if (!ConfirmDuplicates(voce, theme, newIds)) return;
            if (_dropped != null)
            {
                foreach (DropNote d in BuildDropped(theme, extra, note))
                {
                    created.Add(_notes.Add(voce, d.File, d.Theme, d.Text, d.Note));
                    added++;
                }
                _dropped = null;
            }
            else
            {
                if (_picked.Count == 0) { _status.Text = L.T("Seleziona prima gli elementi in Revit."); return; }
                var groups = _picked.GroupBy(p => p.File).ToList();
                if (groups.Count > 1 && Settings.Current.ChecklistOneAcrossFiles)
                {
                    // un'annotazione sola: nel file del modello aperto (o il primo), gli altri file tra parentesi
                    var main = groups.FirstOrDefault(x => x.Any(p => !p.Linked)) ?? groups[0];
                    var parts = new List<string> { ChecklistNaming.ItemText(main, _cfg) };
                    foreach (var g in groups.Where(x => x != main)) parts.Add(ChecklistNaming.ItemText(g, _cfg) + " (" + g.Key + ")");
                    string items = ChecklistNaming.JoinItalian(parts);
                    string text = extra.Length == 0 ? items : MentionsAll(extra, _picked.Select(x => x.Id)) ? extra : items + " " + extra;
                    created.Add(_notes.Add(voce, main.Key, theme, text, note));
                    added++;
                }
                else foreach (var g in groups)
                {
                    string items = ChecklistNaming.ItemText(g, _cfg);
                    string text = extra.Length == 0 ? items : MentionsAll(extra, g.Select(x => x.Id)) ? extra : items + " " + extra;
                    created.Add(_notes.Add(voce, g.Key, theme, text, note));
                    added++;
                }
            }
            Commit();
            if (extra.Length > 0) _free.Clear();
            _status.Text = L.F("Aggiunte {0} annotazioni alla voce {1}.", added, voce);
            _select = created;   // restano selezionate: «Aggiungi alla riga selezionata» ci aggiunge un commento
            VoceChanged();
            UpdateSelectionLabel();
            ToWord(created);
        }

        /// <summary>«Invia al Word»: le annotazioni vanno nel report e prendono l'immagine della vista attuale di Revit.</summary>
        /// <summary>
        /// «Invia al Word»: le annotazioni vanno nel report. L'immagine non si cattura subito: si lascia il tempo di
        /// sistemare la vista in Revit (selezione, rotazione, zoom), poi «📷 Cattura».
        /// </summary>
        private void ToWord(List<NoteEntry> created, bool undoStep = false)
        {
            if (!_toWord.Checked || created.Count == 0) return;
            foreach (NoteEntry e in created) e.ToWord = true;
            Commit(undoStep);
            _awaitCapture = created;
            ShowCaptureButton();
            _status.Text = L.T("Sistema la vista in Revit (selezione, rotazione, zoom), poi «📷 Cattura» per l'immagine del Word.");
            FillList();
        }

        private List<NoteEntry> _awaitCapture;   // annotazioni che aspettano la loro immagine

        /// <summary>Annotazioni della voce che vanno nel Word, non ancora inserite e senza immagine (in ordine).</summary>
        private List<NoteEntry> MissingImage()
        {
            string voce = CurrentVoce;
            if (_notes == null || voce == null) return new List<NoteEntry>();
            return _notes.Entries.Where(e => e.Voce == voce && e.ToWord && !e.InWord && string.IsNullOrEmpty(e.Image)).OrderBy(e => e.Order).ToList();
        }

        private void ShowCaptureButton()
        {
            if (_capture == null) return;
            // in attesa restano solo quelle che ci sono ancora e vanno nel Word (l'immagine può già esserci: «Nuova
            // immagine della vista» la rifà)
            if (_awaitCapture != null)
                _awaitCapture = _awaitCapture.Where(x => _notes != null && _notes.Entries.Contains(x) && x.ToWord).ToList();
            bool waiting = _awaitCapture != null && _awaitCapture.Count > 0 || MissingImage().Count > 0;
            _capture.Text = waiting ? L.T("📷 Cattura ora") : L.T("📷 Cattura");
            UiTheme.StyleButton(_capture, waiting);   // evidenziato quando un'annotazione per il Word aspetta l'immagine
            _capture.Invalidate();
        }

        /// <summary>
        /// «📷 Cattura»: per le annotazioni in attesa; altrimenti per quelle selezionate che vanno nel Word senza
        /// immagine, poi per la prima della voce senza immagine; altrimenti per quelle selezionate (nuova immagine).
        /// </summary>
        private void CaptureNow()
        {
            List<NoteEntry> targets;
            if (_awaitCapture != null && _awaitCapture.Count > 0) targets = _awaitCapture;
            else
            {
                List<NoteEntry> missing = MissingImage(), sel = SelectedEntries();
                List<NoteEntry> selMissing = sel.Where(missing.Contains).ToList();
                targets = selMissing.Count > 0 ? selMissing : missing.Count > 0 ? missing.Take(1).ToList() : sel;
                if (targets.Count > 0 && missing.Count > 0)
                {
                    _select = targets.ToList();   // si vede nell'elenco a quale annotazione va l'immagine
                    FillList();
                }
            }
            if (targets.Count == 0) { _status.Text = L.T("Seleziona nell'elenco le annotazioni a cui dare l'immagine."); return; }
            if (!ReferenceEquals(targets, _awaitCapture) && targets.Any(e => !e.ToWord))
            {
                foreach (NoteEntry e in targets) e.ToWord = true;
                Commit();   // passo a sé: Ctrl+Z rimette l'immagine di prima
            }
            bool second = _captureSecond && ReferenceEquals(targets, _awaitCapture);
            _captureSecond = false;
            _awaitCapture = null;
            ShowCaptureButton();
            CaptureView(targets, second);
        }

        private void CaptureView(List<NoteEntry> created, bool second = false)
        {
            // annullata o non riuscita: aspettano ancora (anche la seconda immagine)
            Action waiting = () => { if (second) _captureSecond = true; StillWaiting(created); };
            bool asked = ViewCapture.Request(this, (shot, view) =>
            {
                if (shot == null) { waiting(); _status.Text = L.T("Immagine della vista non riuscita: riprova con «📷 Cattura ora»."); return; }
                // strumento di cattura dopo che Revit ha finito l'evento: si sceglie la parte da tenere
                BeginInvoke(new Action(() =>
                {
                    string file = null;
                    try
                    {
                        using (shot)
                        using (System.Drawing.Bitmap part = SnipForm.Pick(shot, view))
                        {
                            if (part == null) { waiting(); _status.Text = L.T("Cattura annullata: «📷 Cattura ora» resta attivo finché non fai l'immagine."); return; }
                            Directory.CreateDirectory(ChecklistNotes.ImageFolder);
                            file = Path.Combine(ChecklistNotes.ImageFolder, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + ".png");
                            part.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    catch (Exception ex) { Log.Error("Cattura", ex); waiting(); _status.Text = L.F("Cattura non riuscita: {0}", ex.Message); return; }
                    foreach (NoteEntry e in created)
                    {
                        if (second && !string.IsNullOrEmpty(e.Image)) e.Image2 = file;   // affiancata alla prima
                        else e.Image = file;
                    }
                    Commit(false);
                    FillList();
                    _status.Text = second ? (created.Any(x => x.ImagesStacked) ? L.F("Seconda immagine salvata per {0} annotazioni: nel Word va sotto la prima.", created.Count)
                            : L.F("Seconda immagine salvata per {0} annotazioni: nel Word va accanto alla prima.", created.Count)) +
                            (created.Any(x => x.InWord) ? " " + L.T("Quelle già nel Word si aggiornano con «Riscrivi nel Word».") : "")
                        : L.F("Immagine salvata per {0} annotazioni.", created.Count);
                }));
            });
            if (!asked) { waiting(); _status.Text = L.T("Immagine della vista non disponibile: riapri la finestra dal pulsante della barra."); }
        }

        /// <summary>Cattura annullata o non riuscita: le annotazioni aspettano ancora l'immagine («📷 Cattura ora» resta attivo).</summary>
        private bool _captureSecond;   // la cattura in attesa è la seconda immagine (affiancata)

        private void StillWaiting(List<NoteEntry> created)
        {
            if (created == null || created.Count == 0) return;
            if (_awaitCapture == null || _awaitCapture.Count == 0) _awaitCapture = created;
            else _awaitCapture = _awaitCapture.Union(created).ToList();
            ShowCaptureButton();
        }

        private static readonly System.Text.RegularExpressions.Regex RxIdList =
            new System.Text.RegularExpressions.Regex(@"ID:\s*(\d+(?:\s*,\s*\d+)*)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>ID scritti nel testo di un'annotazione («muri ID: 1,2 … porta ID: 3»).</summary>
        internal static List<long> IdsListedIn(string text)
        {
            var ids = new List<long>();
            foreach (System.Text.RegularExpressions.Match m in RxIdList.Matches(text ?? ""))
                foreach (string part in m.Groups[1].Value.Split(','))
                {
                    long id;
                    if (long.TryParse(part.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0) ids.Add(id);
                }
            return ids.Distinct().ToList();
        }

        /// <summary>Elementi delle annotazioni selezionate nell'elenco → selezione di Revit (per file).</summary>
        /// <summary>Oltre questi elementi la selezione in Revit non parte da sola (Revit si blocca a lungo).</summary>
        private const int AutoSelectMax = 200;

        private void SelectInRevit(bool asked)
        {
            UiWatch.Mark("SelectInRevit");
            var sel = SelectedEntries();
            if (sel.Count == 0) return;
            // un file alla volta (Revit seleziona un insieme solo): quello della prima annotazione
            string file = sel[0].File ?? "";
            var ids = sel.Where(e => (e.File ?? "") == file).SelectMany(e => IdsListedIn(e.Text)).Distinct().ToList();
            if (ids.Count == 0) { if (asked) _status.Text = L.T("Nel testo dell'annotazione non ci sono ID da selezionare."); return; }
            if (!asked && ids.Count > AutoSelectMax)
            {
                _status.Text = L.F("{0} elementi: troppi per selezionarli da soli in Revit. Clic destro → «Seleziona in Revit» per farlo.", ids.Count);
                return;
            }
            if (!ChecklistShow.Request(file, ids)) _status.Text = L.T("Revit non risponde: riapri la finestra delle annotazioni dal comando.");
        }

        /// <summary>Domanda con pulsanti a scelta: restituisce l'indice del pulsante premuto (-1 = chiusa).</summary>
        private int Choice(string message, params string[] buttons)
        {
            int result = -1;
            using (var f = new MpForm { Text = Text, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink })
            {
                var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Padding = new Padding(14), WrapContents = false };
                f.BackColor = root.BackColor = UiTheme.Panel;
                var text = new Label { Text = message, AutoSize = true, MaximumSize = new Size(460, 0), MinimumSize = new Size(320, 0), Margin = Padding.Empty };
                root.Controls.Add(UiTheme.Card(null, text));
                var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = true, MaximumSize = new Size(620, 0), Margin = new Padding(0, 4, 0, 0) };
                for (int i = 0; i < buttons.Length; i++)
                {
                    int idx = i;
                    var b = new RoundButton { Text = buttons[i], AutoSize = true, Margin = new Padding(0, 0, 8, 4) };
                    b.Click += (s, e) => { result = idx; f.Close(); };
                    bar.Controls.Add(b);
                    if (i == 0) f.AcceptButton = b;
                }
                root.Controls.Add(bar);
                f.Controls.Add(root);
                f.KeyPreview = true;
                f.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
                UiTheme.Apply(f, null);
                f.ShowDialog(this);
            }
            return result;
        }

        /// <summary>«^n» nel testo al cursore: la nota va in apice in quel punto (e non più in fondo all'annotazione).</summary>
        private void InsertNoteMark()
        {
            int n = (int)_note.Value;
            if (n <= 0) { _status.Text = L.T("Scegli prima il numero della nota (accanto a «Nota»)."); return; }
            string t = "^" + n.ToString(CultureInfo.InvariantCulture);
            int at = Math.Max(0, Math.Min(_free.SelectionStart, _free.Text.Length));
            _free.Text = _free.Text.Insert(at, t);
            _free.SelectionStart = at + t.Length;
            _note.Value = 0;   // già nel testo: non si ripete in fondo
            _free.FocusText();
            _status.Text = L.F("Nota {0} messa nel testo: nell'Excel sarà in apice in quel punto.", n);
        }

        // ------------------------------------------------------------------ valori dai risultati da inserire al cursore

        private FlowLayoutPanel _chips;
        private readonly ToolTip _chipTip = new ToolTip();
        private string _chipsSig;   // righe da cui vengono i pulsanti ora
        private bool _chipsAll;   // tutti i valori singoli (altrimenti i primi tre e «＋ altri n»)

        public static void ResultsSelectionChanged()
        {
            UiWatch.Mark("ResultsSelectionChanged");
            if (!IsOpen) return;
            try { _instance.UpdateChips(); } catch (Exception ex) { Log.Error("Valori dai risultati", ex); }
        }

        /// <summary>Righe dei risultati da cui prendere i valori: solo quelle selezionate nei risultati.</summary>
        private List<Issue> RowsForChips()
        {
            return ResultsForm.SelectedRows();
        }

        /// <summary>
        /// Pulsanti con i valori utili delle righe (parti variabili dei messaggi come le sigle sbagliate, valori, campi,
        /// gli ID e gli elementi): un clic li scrive nel testo al cursore.
        /// </summary>
        private void UpdateChips()
        {
            UiWatch.Mark("UpdateChips");
            if (_chips == null) return;
            List<Issue> rows = RowsForChips();
            // stesse righe di prima: niente da rifare (rifare i pulsanti sposta tutta la colonna: sfarfallio)
            string sig = (_chipsAll ? "1" : "0") + "|" + string.Join("|", rows.Select(i => i.ElementId + "#" + i.Message));
            if (sig == _chipsSig) return;
            _chipsSig = sig;
            var values = new List<string>();
            var count = new Dictionary<string, int>(StringComparer.Ordinal);
            Action<string> add = v =>
            {
                v = (v ?? "").Trim();
                if (v.Length == 0 || v.Length > 60) return;
                int n;
                if (!count.TryGetValue(v, out n)) values.Add(v);
                count[v] = n + 1;
            };
            // parti variabili dei messaggi, pezzo per pezzo (i messaggi possono essere composti: «… – …», «…; …»); le stesse
            // parti di righe diverse si raccolgono anche in un elenco (es. le funzioni sbagliate: 14e, 13e, 11e)
            var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var groupLabel = new Dictionary<string, string>(StringComparer.Ordinal);
            var groupOrder = new List<string>();
            foreach (Issue i in rows.Take(3000))
            {
                foreach (string piece in (i.Message ?? "").Split(new[] { " – ", "; " }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] args;
                    string it = L.Italian(piece, out args);
                    if (args.Length == 0) continue;
                    for (int k = 0; k < args.Length; k++)
                    {
                        string a = args[k].Trim('«', '»', '"', ' ');
                        if (a.Length == 0 || a.IndexOf('{') >= 0 || a.Contains("elementi") || a.Contains("compilato")) continue;
                        if (a.Length > 40) continue;   // descrizioni di cosa è ammesso: troppo lunghe per un pulsante
                        add(a);
                        // gruppo: stesso tipo di messaggio, stessa posizione, stesse parti fisse (segnaposto, nome dell'elenco)
                        string fixedParts = string.Join("|", args.Where((x, j) => j != k && (x.IndexOf('{') >= 0 || (x.Length > 1 && x == x.ToUpperInvariant() && x.Any(char.IsLetter)))));
                        string key = piece.Length > 0 ? Pattern(it, args) + "#" + k + "#" + fixedParts : "";
                        List<string> g;
                        if (!groups.TryGetValue(key, out g)) { groups[key] = g = new List<string>(); groupOrder.Add(key); groupLabel[key] = fixedParts.Replace("|", " ").Trim(); }
                        if (!g.Contains(a)) g.Add(a);
                    }
                }
                add(i.Value);
                add(i.Field);
            }
            Control host = _chips.Parent;
            if (host != null) host.SuspendLayout();
            _chips.SuspendLayout();
            foreach (Control c in _chips.Controls.Cast<Control>().ToList()) { _chips.Controls.Remove(c); c.Dispose(); }
            _chipTip.RemoveAll();
            ToolTip tip = _chipTip;
            Font small = new Font("Segoe UI", 8f);
            Action<string, string, string> chip = (label, text, hint) =>
            {
                var b = new RoundButton { Text = label.Length > 34 ? label.Substring(0, 33) + "…" : label, AutoSize = true, Font = small,
                    Margin = new Padding(0, 2, 4, 2), Padding = new Padding(0), MinimumSize = new Size(0, 22) };
                tip.SetToolTip(b, hint ?? text);
                b.Click += (s, e) => InsertAtCursor(text);
                _chips.Controls.Add(b);
            };
            var els = rows.Where(i => i.ElementId >= 0).GroupBy(i => i.ElementId).Select(g => g.First()).ToList();
            if (rows.Count > 0)
                _chips.Controls.Add(new Label { Text = L.T("Inserisci:"), AutoSize = true, ForeColor = UiTheme.Muted, Margin = new Padding(0, 6, 4, 0) });
            if (els.Count > 0)
            {
                string ids = "ID: " + string.Join(",", els.Take(200).Select(i => i.ElementId.ToString(CultureInfo.InvariantCulture)));
                bool types = els.Any(i => i.InstanceIds != null && i.InstanceIds.Count > 0);
                chip(types ? L.F("ID tipi ({0})", els.Count) : L.F("ID ({0})", els.Count), ids, ids);
                string file = els[0].File ?? "";
                string items = ChecklistNaming.ItemText(els.Take(200).Select(i => new PickedElement { File = file, Category = i.Category, Id = i.ElementId }), _cfg);
                chip(types ? L.F("ID tipi per categoria ({0})", els.Count) : L.F("ID per categoria ({0})", els.Count), items, items);
            }
            // righe di tipi e famiglie: anche gli ID delle istanze, come nella copia e nel trascinamento
            var typed = rows.Where(i => i.InstanceIds != null && i.InstanceIds.Count > 0).GroupBy(i => i.ElementId).Select(g => g.First()).ToList();
            if (typed.Count > 0)
            {
                var one = typed.Select(i => i.ShowId >= 0 && i.InstanceIds.Contains(i.ShowId) ? i.ShowId : i.InstanceIds[0]).Distinct().ToList();
                var allInst = typed.SelectMany(i => i.InstanceIds).Distinct().ToList();
                string oneText = "ID: " + string.Join(",", one.Select(x => x.ToString(CultureInfo.InvariantCulture)));
                string allText = "ID: " + string.Join(",", allInst.Take(300).Select(x => x.ToString(CultureInfo.InvariantCulture)));
                chip(L.F("ID istanze, 1 per tipo ({0})", one.Count), oneText, oneText);
                chip(L.F("ID istanze, tutte ({0})", allInst.Count), allText, allText);
            }
            foreach (string key in groupOrder.Where(k => groups[k].Count > 1))
            {
                string list = string.Join(", ", groups[key]);
                string label = (groupLabel[key].Length > 0 ? groupLabel[key].Trim('{', '}') + ": " : "") + list;
                chip(label, list, list);
            }
            var single = values.OrderByDescending(v => count[v]).Take(20).ToList();
            // pochi pulsanti alla volta (la finestra non deve allungarsi): gli altri con «＋ altri n»
            int shownValues = _chipsAll ? single.Count : Math.Min(single.Count, 3);
            foreach (string v in single.Take(shownValues)) chip(v, v, null);
            if (single.Count > shownValues)
            {
                var more = new RoundButton { Text = L.F("＋ altri {0}", single.Count - shownValues), AutoSize = true, Font = small,
                    Margin = new Padding(0, 2, 4, 2), Padding = new Padding(0), MinimumSize = new Size(0, 22) };
                more.Click += (s, e) => { _chipsAll = true; UpdateChips(); };
                _chips.Controls.Add(more);
            }
            else if (_chipsAll && single.Count > 3)
            {
                var less = new RoundButton { Text = L.T("－ meno"), AutoSize = true, Font = small,
                    Margin = new Padding(0, 2, 4, 2), Padding = new Padding(0), MinimumSize = new Size(0, 22) };
                less.Click += (s, e) => { _chipsAll = false; UpdateChips(); };
                _chips.Controls.Add(less);
            }
            _chips.Visible = _chips.Controls.Count > 0;
            _chips.ResumeLayout(true);
            if (host != null) host.ResumeLayout(true);
        }

        /// <summary>Il messaggio con le parti variabili tolte (per riconoscere messaggi dello stesso tipo).</summary>
        private static string Pattern(string text, string[] args)
        {
            foreach (string a in args.Where(x => x.Length > 0).OrderByDescending(x => x.Length)) text = text.Replace(a, "\u0001");
            return text;
        }

        /// <summary>Testo nel riquadro al cursore, con uno spazio prima e dopo se serve.</summary>
        private void InsertAtCursor(string t)
        {
            string text = _free.Text;
            int at = Math.Max(0, Math.Min(_free.SelectionStart, text.Length));
            string ins = (at > 0 && !char.IsWhiteSpace(text[at - 1]) && text[at - 1] != '(' ? " " : "") + t +
                         (at < text.Length && !char.IsWhiteSpace(text[at]) && ",;.)".IndexOf(text[at]) < 0 ? " " : "");
            _free.Text = text.Insert(at, ins);
            _free.SelectionStart = at + ins.Length;
            _free.FocusText();
        }

        private void InsertSelection()
        {
            if (_picked.Count == 0) return;
            string t = ChecklistNaming.JoinItalian(_picked.GroupBy(p => p.File).Select(g => ChecklistNaming.ItemText(g, _cfg)).ToList());
            int at = _free.SelectionStart;
            string before = _free.Text.Substring(0, at);
            // «elementi» / «elemento» prima del cursore: tutti gli ID insieme, senza dividerli per categoria
            if (ChecklistNaming.EndsWithCategory(before, "elementi") || ChecklistNaming.EndsWithCategory(before, "elemento"))
            {
                t = "ID: " + string.Join(",", _picked.Select(p => p.Id).Distinct());
                if (at > 0 && !char.IsWhiteSpace(before[at - 1])) t = " " + t;
            }
            // categoria già scritta prima del cursore (es. «il muro» + «muro ID: …»): si inserisce solo da «ID:»
            int idAt = t.IndexOf(" ID: ", StringComparison.Ordinal);
            if (idAt > 0 && ChecklistNaming.EndsWithCategory(before, t.Substring(0, idAt)))
            {
                t = t.Substring(idAt + 1);
                if (at > 0 && !char.IsWhiteSpace(_free.Text[at - 1])) t = " " + t;
            }
            _free.Text = _free.Text.Insert(at, t);
            _free.SelectionStart = at + t.Length;
            _free.FocusText();
        }

        /// <summary>Annotazione segnata per il Word e non ancora inserita (solo con un Word scelto: senza, il report si rifà intero).</summary>
        private bool WaitsForWord(NoteEntry e)
        {
            return _notes != null && _notes.WordTarget.Length > 0 && e.ToWord && !e.InWord;
        }

        /// <summary>«Cerca»: ID selezionati (o testo) nelle annotazioni di tutte le voci e nei commenti dell'Excel.</summary>
        private void SearchNotes()
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            string initial = _picked.Count > 0 ? string.Join(" ", _picked.Select(p => p.Id.ToString(CultureInfo.InvariantCulture)).Distinct()) : "";
            using (var f = new SearchNotesForm(_notes, _xlsx, _items, initial))
            {
                if (f.ShowDialog(this) != DialogResult.OK || f.PickedVoce == null) return;
                ChecklistItem it = _items.FirstOrDefault(i => i.Id == f.PickedVoce);
                if (it == null) return;
                if (f.PickedEntry != null) _select = new List<NoteEntry> { f.PickedEntry };
                if (CurrentVoce != it.Id) _voce.SelectedItem = it;
                else FillList();
                _status.Text = L.F("Voce {0}.", it.Id);
            }
        }

        /// <summary>Prossima voce (dopo quella scelta, poi dall'inizio) con annotazioni non ancora scritte.</summary>
        private void GoToPending()
        {
            if (_notes == null || _items.Count == 0) return;
            var pending = new HashSet<string>(_notes.Entries.Where(x => !x.Written || WaitsForWord(x)).Select(x => x.Voce));
            if (pending.Count == 0) return;
            int start = Math.Max(0, _items.FindIndex(i => i.Id == CurrentVoce));
            for (int k = 1; k <= _items.Count; k++)
            {
                ChecklistItem it = _items[(start + k) % _items.Count];
                if (pending.Contains(it.Id)) { _voce.SelectedItem = it; return; }
            }
        }

        /// <summary>«Aggiungi alla riga selezionata» in evidenza solo con una riga selezionata nell'elenco.</summary>
        private void UpdateAddTextButton()
        {
            bool one = _list.SelectedItems.Count == 1;
            _addText.ForeColor = one ? UiTheme.Ink : UiTheme.Muted;
            _addText.Invalidate();
        }

        /// <summary>Testo del riquadro in coda all'annotazione selezionata nell'elenco (commento agli ID).</summary>
        private void AppendToSelected()
        {
            if (!Ready()) return;
            if (_editing != null) { _status.Text = L.T("Prima salva o annulla la modifica in corso."); return; }
            if (_list.SelectedItems.Count != 1) { _status.Text = L.T("Seleziona nell'elenco l'annotazione a cui aggiungere il testo."); return; }
            string t = _free.Text.Trim();
            if (t.Length == 0) { _status.Text = L.T("Scrivi nel riquadro il testo da aggiungere."); return; }
            {
                // commento all'annotazione selezionata: «muri ID: …» + «non allineati» → «muri ID: … non allineati»
                var target = (NoteEntry)_list.SelectedItems[0].Tag;
                target.Text = target.Text.Trim().TrimEnd(';', ' ') + " " + t.Replace("\r\n", " ").Replace("\n", " ");
                target.Written = false;
                Commit();
                _free.Clear();
                _select = new List<NoteEntry> { target };
                VoceChanged();
                _status.Text = L.T("Testo aggiunto all'annotazione selezionata.");
            }
        }

        /// <summary>Annotazione fatta solo di testo (frase libera).</summary>
        private void AddText()
        {
            if (!Ready()) return;
            string t = _free.Text.Trim();
            if (t.Length == 0) return;
            string voce = CurrentVoce, file = _file.Text.Trim(), theme = _theme.Text.Trim(), text = t.Replace("\r\n", " ").Replace("\n", " ");
            // doppioni: testo quasi uguale già nella voce, oppure ID già annotati (anche nella cella dell'Excel)
            if (!ConfirmSameText(voce, new[] { text })) return;
            var ids = IdsIn(text).Select(id => Tuple.Create(file, id)).ToList();
            if (_draftIds != null) ids.AddRange(_draftIds);   // ID delle righe trascinate (anche se il testo non li riporta)
            if (!ConfirmDuplicates(voce, theme, ids)) return;
            _draftIds = null;
            NoteEntry added = _notes.Add(voce, file, theme, text, (int)_note.Value);
            Commit();
            _free.Clear();
            VoceChanged();
            ToWord(new List<NoteEntry> { added });
        }

        // ------------------------------------------------------------------ trascinamento dai risultati

        /// <summary>
        /// Voce della checklist delle righe trascinate, dalla sezione [CHECKLIST] del file regole (regole della riga).
        /// Più voci per la stessa regola: si preferisce quella del modello della riga e della parte giusta («mancanti» se
        /// il valore è vuoto, «formato» altrimenti); più regole: la voce più frequente. Restituisce il messaggio per la
        /// barra di stato (null se nessuna voce trovata).
        /// </summary>
        private static string AspectOf(ChecklistLink c, string rule)
        {
            string a;
            return c.Aspects.TryGetValue(rule ?? "", out a) && a.Length > 0 ? a : null;
        }

        /// <summary>Aspetto della voce (scritto in italiano nelle regole) e campo della riga (anche tradotto).</summary>
        private static bool SameAspect(string aspect, string field)
        {
            if (string.IsNullOrEmpty(field)) return false;
            if (string.Equals(aspect, field, StringComparison.CurrentCultureIgnoreCase)) return true;
            string cap = char.ToUpper(aspect[0]) + aspect.Substring(1);
            return string.Equals(L.T(cap), field, StringComparison.CurrentCultureIgnoreCase);
        }

        private string PickVoceForRules(List<Issue> rows)
        {
            if (_cfg == null || _cfg.Checklist.Count == 0) return null;
            var votes = new Dictionary<string, int>();
            foreach (Issue i in rows)
            {
                if (string.IsNullOrEmpty(i.Rule)) continue;
                var links = _cfg.Checklist.Where(c => c.Rules.Any(r => string.Equals(r, i.Rule, StringComparison.CurrentCultureIgnoreCase))).ToList();
                // voci con l'aspetto tra parentesi (es. «coordinate (nord reale)»): valgono solo per quel campo; se una
                // corrisponde al campo della riga si sceglie quella, le altre con un aspetto diverso si scartano
                var aspectHit = links.Where(c => AspectOf(c, i.Rule) != null && SameAspect(AspectOf(c, i.Rule), i.Field)).ToList();
                if (aspectHit.Count > 0) links = aspectHit;
                else
                {
                    var plain = links.Where(c => AspectOf(c, i.Rule) == null).ToList();
                    if (plain.Count > 0) links = plain;
                }
                if (links.Count == 0) continue;
                // «mancanti» = parametro assente o non compilato; tutto il resto (formato, elenco, coerenza, doppioni…) è
                // «formato» (prima si guardava se il valore era vuoto: i doppioni, senza valore, finivano tra i mancanti)
                string part = i.Kind == IssueKind.Mancante ? "mancanti" : "formato";
                ChecklistLink best = links
                    .OrderByDescending(c => c.Models.Count == 0 || c.Models.Contains(i.Role) ? 1 : 0)
                    .ThenByDescending(c => c.Part == part ? 2 : c.Part == "-" ? 1 : 0)
                    .First();
                string id = ChecklistXlsx.NormId(best.Row);
                int n; votes.TryGetValue(id, out n); votes[id] = n + 1;
            }
            if (votes.Count == 0) return null;
            string voce = votes.OrderByDescending(v => v.Value).First().Key;
            ChecklistItem it = _items.FirstOrDefault(x => x.Id == voce);
            if (it == null) return null;
            if (CurrentVoce != voce) _voce.SelectedItem = it;
            return votes.Count == 1
                ? L.F("Voce {0} scelta dalla regola delle righe trascinate.", voce)
                : L.F("Voce {0} scelta dalla regola più frequente tra le righe trascinate (ne corrispondono {1}).", voce, votes.Count);
        }

        /// <summary>
        /// Regola o righe scelte nei risultati: la voce della checklist va su quella collegata alla regola ([CHECKLIST] del
        /// file regole). Non durante la modifica di un'annotazione (cambierebbe la sua voce).
        /// </summary>
        public static void VoceFromResults(List<Issue> rows)
        {
            if (!IsOpen || rows == null || rows.Count == 0 || _instance._editing != null || _instance._items == null) return;
            try
            {
                string before = _instance.CurrentVoce;
                string msg = _instance.PickVoceForRules(rows);
                if (msg != null && _instance.CurrentVoce != before)
                    _instance._status.Text = L.F("Voce {0} scelta dalla regola selezionata nei risultati.", _instance.CurrentVoce);
            }
            catch (Exception ex) { Log.Error("Annotazioni checklist", ex); }
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            var dropped = e.Data.GetData(DragFormat) as List<Issue> ?? LastDrag;
            BeginInvoke(new Action(() => DropIssues(dropped)));
        }

        /// <summary>Righe dei risultati lasciate sulla finestra (anche sul campo del testo): voce, tema, annotazioni.</summary>
        private void DropIssues(List<Issue> issues)
        {
            if (issues == null || issues.Count == 0) return;
            // righe di tipi e famiglie: come nella copia dei risultati, si sceglie quali ID usare
            int idMode = 0;   // 0 = ID del tipo, 1 = un'istanza per tipo, 2 = tutte le istanze
            var typed = issues.Where(i => i.InstanceIds != null && i.InstanceIds.Count > 0).ToList();
            if (typed.Count > 0)
            {
                int one = typed.Count, all = typed.Sum(i => i.InstanceIds.Count);
                idMode = Choice(L.F("{0} righe trascinate sono tipi o famiglie. Quali ID metto nelle annotazioni?", typed.Count),
                    L.T("ID del tipo"), L.F("Un'istanza per tipo ({0})", one), L.F("Tutte le istanze ({0})", all));
                if (idMode < 0) return;
            }
            // file: etichetta dal nome del file della riga (o dal suo ruolo); le righe dei risultati non si toccano
            _dropped = new List<Issue>();
            foreach (Issue i in issues)
            {
                IEnumerable<long> ids = new[] { i.ElementId };
                if (idMode > 0 && i.InstanceIds != null && i.InstanceIds.Count > 0)
                    ids = idMode == 1 ? new[] { i.ShowId >= 0 && i.InstanceIds.Contains(i.ShowId) ? i.ShowId : i.InstanceIds[0] } : (IEnumerable<long>)i.InstanceIds;
                foreach (long id in ids)
                    _dropped.Add(new Issue
                    {
                        File = RoleLabel(i.Role, i.File), Category = i.Category, ElementId = id, Message = i.Message,
                        Rule = i.Rule, Role = i.Role ?? "", Value = i.Value ?? "", Kind = i.Kind, Field = i.Field ?? "", FamilyType = i.FamilyType ?? ""
                    });
            }
            string voceNote = PickVoceForRules(_dropped);
            // (prima qui si proponeva come tema il messaggio o il NOME DELLA REGOLA, es. il nome del parametro: tolto, il
            // tema lo sceglie l'utente o viene dalla frase del file regole)
            // si vede subito cosa diventa: un'annotazione sola → nei campi in alto (si ritocca, poi «＋ Nuova annotazione»);
            // più annotazioni → elenco nella riga sopra il testo
            // il tema rimasto nel campo dall'annotazione di prima non vale per le righe trascinate (es. il tema di un altro
            // parametro): solo un tema scelto apposta dopo l'ultima aggiunta
            List<DropNote> preview = BuildDropped(_themeChosen ? _theme.Text.Trim() : "", "", (int)_note.Value);
            if (preview.Count == 1 && _free.Text.Trim().Length == 0)
            {
                DropNote d = preview[0];
                if (d.File.Length > 0) _file.Text = d.File;
                _theme.Text = d.Theme;
                _themeChosen = false;   // messo dal trascinamento, non scelto dall'utente
                if (d.Note > 0) _note.Value = Math.Max(_note.Minimum, Math.Min(_note.Maximum, d.Note));
                _free.Text = d.Text;
                _draftIds = _dropped.Where(i => i.ElementId >= 0).Select(i => Tuple.Create(i.File ?? "", i.ElementId)).ToList();
                _dropped = null;
                _textFromDrop = true;   // «＋ Nuova annotazione» usa il testo, non la selezione di Revit
                UpdateSelectionLabel();
                _status.Text = (voceNote != null ? voceNote + " " : "") + L.T("Testo pronto nel riquadro: ritoccalo se serve, poi «＋ Nuova annotazione».");
                _free.FocusText();
                _free.SelectionStart = _free.Text.Length;
            }
            else if (preview.Count > 1 && _free.Text.Trim().Length == 0)
            {
                // più annotazioni: una per riga nel riquadro, da ritoccare; tema, file e nota restano quelli di ciascuna
                _drafts = preview;
                _draftIds = _dropped.Where(i => i.ElementId >= 0).Select(i => Tuple.Create(i.File ?? "", i.ElementId)).ToList();
                _dropped = null;
                _textFromDrop = true;
                _filling = true;
                try
                {
                    _free.Text = string.Join("\r\n", preview.Select(d => d.Text));
                    // stesso tema per tutte: si vede nel campo (non conta come scelto: ogni riga tiene il suo)
                    var themes = preview.Select(d => d.Theme ?? "").Distinct().ToList();
                    _theme.Text = themes.Count == 1 ? themes[0] : "";
                }
                finally { _filling = false; }
                _themeChosen = false;
                _free.Height = 150;   // più righe: il riquadro si allarga
                _selection.Text = L.F("Dai risultati: {0} annotazioni, una per riga nel riquadro sotto. Ritoccale lì (cancella una riga per toglierla); a destra si vede come finiranno nella cella.", preview.Count);
                _status.Text = (voceNote != null ? voceNote + " " : "") + L.T("Ritocca le righe se serve, poi «＋ Nuova annotazione».");
                _free.FocusText();
            }
            else
            {
                UpdateSelectionLabel();
                _status.Text = (voceNote != null ? voceNote + " " : "") + L.T("Premi «＋ Nuova annotazione» per aggiungerle (puoi prima scegliere il tema o scrivere un commento).");
            }
            RedrawDraft();   // bozza nella vista a destra
            Activate();
        }

        private bool _textFromDrop;   // il testo nel riquadro viene da righe trascinate
        private List<DropNote> _drafts;                       // annotazioni dalle righe trascinate, una per riga del riquadro
        private List<Tuple<string, long>> _draftIds;          // i loro ID, per l'avviso dei doppioni

        /// <summary>
        /// Righe del riquadro → annotazioni: ogni riga prende tema, file e nota dell'annotazione trascinata a cui somiglia
        /// di più (così si possono ritoccare, togliere o riordinare); una riga nuova prende i campi in alto.
        /// </summary>
        private List<DropNote> DraftLines()
        {
            var res = new List<DropNote>();
            var free = new List<DropNote>(_drafts ?? new List<DropNote>());
            foreach (string raw in _free.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                DropNote best = null; double score = 0;
                foreach (DropNote d in free)
                {
                    double sc = ChecklistNotes.Similarity(line, d.Text);
                    if (sc > score) { score = sc; best = d; }
                }
                if (best != null && score >= 0.35)
                {
                    free.Remove(best);
                    // un tema scelto apposta dopo il trascinamento vale per tutte le righe
                    res.Add(new DropNote { File = best.File, Theme = _themeChosen ? _theme.Text.Trim() : best.Theme, Text = line, Note = best.Note });
                }
                else res.Add(new DropNote { File = _file.Text.Trim(), Theme = _theme.Text.Trim(), Text = line, Note = (int)_note.Value });
            }
            return res;
        }

        private void AddDrafts()
        {
            if (!Ready()) return;
            List<DropNote> list = DraftLines();
            if (list.Count == 0) { _drafts = null; return; }
            string voce = CurrentVoce;
            if (!ConfirmSameText(voce, list.Select(d => d.Text))) return;
            if (!ConfirmDuplicates(voce, _theme.Text.Trim(), _draftIds ?? new List<Tuple<string, long>>())) return;
            var created = list.Select(d => _notes.Add(voce, d.File, d.Theme, d.Text, d.Note)).ToList();
            _drafts = null; _draftIds = null;
            _free.Height = 62;
            Commit();
            _free.Clear();
            _status.Text = L.F("Aggiunte {0} annotazioni alla voce {1}.", created.Count, voce);
            _select = created;
            VoceChanged();
            UpdateSelectionLabel();
            ToWord(created);
        }

        private string RoleLabel(string role, string fileName)
        {
            string fromName = ChecklistNaming.FileLabel(fileName, _cfg);
            if (!fromName.StartsWith("File " + fileName, StringComparison.Ordinal)) return fromName;
            return role == "ARC" ? "File ARC" : role == "IMP" ? "File MEP" : role == "URS" ? "File URS" : "File " + fileName;
        }

        // ------------------------------------------------------------------ elenco e anteprima

        private void FillList()
        {
            UiWatch.Mark("FillList");
            _list.BeginUpdate();
            _list.Items.Clear();
            string voce = CurrentVoce;
            if (_notes != null && voce != null)
                foreach (NoteEntry e in _notes.Entries.Where(x => x.Voce == voce).OrderBy(x => x.Order))
                {
                    bool waits = WaitsForWord(e);
                    string word = !e.ToWord ? "" : e.InWord ? L.T("inserita") : waits ? (e.Image2.Length > 0 ? (e.ImagesStacked ? L.T("da inserire, con 2 immagini una sotto l'altra") : L.T("da inserire, con 2 immagini affiancate")) : e.Image.Length > 0 ? L.T("da inserire, con immagine") : L.T("da inserire"))
                        : e.Image2.Length > 0 ? (e.ImagesStacked ? L.T("con 2 immagini una sotto l'altra") : L.T("con 2 immagini affiancate")) : e.Image.Length > 0 ? L.T("con immagine") : L.T("sì");
                    // nell'elenco al massimo 600 caratteri: un'annotazione con migliaia di ID rendeva lenta la lista
                    string shown = e.Text != null && e.Text.Length > 600 ? e.Text.Substring(0, 600) + " …" : e.Text;
                    var it = new ListViewItem(new[] { e.File, e.Theme, shown, string.Join(",", e.AllNotes().Distinct()), e.Written ? (_notes.IsLeftOut(e) ? L.T("tolta dall'Excel") : L.T("sì")) : L.T("da scrivere"), word }) { Tag = e };
                    // colori come nella vista a destra: blu = ancora da scrivere, verde = già nel file
                    it.UseItemStyleForSubItems = false;
                    Color pendingBlue = Color.FromArgb(24, 95, 165), doneGreen = Color.FromArgb(59, 109, 17);
                    Color rowColor = e.Written ? UiTheme.Ink : pendingBlue;
                    for (int c = 0; c < 4; c++) it.SubItems[c].ForeColor = rowColor;
                    if ((e.Color ?? "").Length == 6) it.SubItems[2].ForeColor = ChecklistColor(e.Color);   // colore scelto per l'annotazione
                    it.SubItems[4].ForeColor = e.Written ? doneGreen : pendingBlue;
                    it.SubItems[5].ForeColor = e.InWord ? doneGreen : waits ? pendingBlue : UiTheme.Muted;
                    _list.Items.Add(it);
                    if (_select != null && _select.Contains(e)) { it.Selected = true; it.EnsureVisible(); }
                }
            if (_sortCol >= 0 && _list.ListViewItemSorter != null) _list.Sort();
            _list.EndUpdate();
            _select = null;
            UpdateAddTextButton();
            int pending = _notes != null ? _notes.Entries.Count(e => !e.Written) : 0;
            int forWord = _notes != null ? _notes.Entries.Count(WaitsForWord) : 0;
            _voce.Invalidate();   // pallini delle voci con annotazioni
            string p = pending == 0 ? "" : pending == 1 ? L.T("1 annotazione da scrivere") : L.F("{0} annotazioni da scrivere", pending);
            if (forWord > 0) p += (p.Length > 0 ? " · " : "") + L.F("{0} per il Word", forWord);
            _pending.Text = p;
            ShowCaptureButton();   // annotazioni per il Word senza immagine: «📷 Cattura ora»
            UpdatePreview();
            RenderSheet();
        }

        private void UpdatePreview()
        {
            UiWatch.Mark("UpdatePreview");
            string voce = CurrentVoce;
            if (_notes == null || voce == null) { _preview.Text = ""; return; }
            string m = ChecklistNotes.Plain(_notes.Compose(voce));
            string n = ChecklistNotes.Plain(_notes.ComposeNotes(voce));
            _preview.Text = (m + (n.Length > 0 ? "\n\n— " + L.T("Note") + " —\n" + n : "")).Replace("\n", "\r\n");
        }

        private List<NoteEntry> SelectedEntries() { return _list.SelectedItems.Cast<ListViewItem>().Select(i => (NoteEntry)i.Tag).ToList(); }

        /// <summary>
        /// Annotazioni selezionate → una sola, con i testi uno dopo l'altro nell'ordine dell'elenco (es. «muri ID: …» e
        /// «non correttamente allineati» → «muri ID: … non correttamente allineati»). Tiene file, tema e nota della prima.
        /// </summary>
        private void MergeSelected()
        {
            var sel = SelectedEntries().OrderBy(x => x.Order).ToList();
            if (sel.Count < 2 || _notes == null) { _status.Text = L.T("Seleziona almeno due annotazioni da unire."); return; }
            NoteEntry first = sel[0];
            first.Text = string.Join(" ", sel.Select(x => x.Text.Trim().TrimEnd(';', ' ')).Where(x => x.Length > 0));
            first.Note = sel.Max(x => x.Note);
            first.Written = false;
            if (first.Image.Length == 0) first.Image = sel.Select(x => x.Image).FirstOrDefault(x => x.Length > 0) ?? "";
            if (first.Image2.Length == 0) { first.Image2 = sel.Select(x => x.Image2).FirstOrDefault(x => x.Length > 0) ?? ""; first.ImagesStacked = sel.Any(x => x.Image2.Length > 0 && x.ImagesStacked); }
            first.ToWord = sel.Any(x => x.ToWord);
            foreach (NoteEntry x in sel.Skip(1)) _notes.Entries.Remove(x);
            Commit();
            VoceChanged();
            _status.Text = L.F("{0} annotazioni unite in una.", sel.Count);
        }

        /// <summary>Applica a ogni annotazione selezionata (null = elimina) e salva.</summary>
        private void ForSelected(Action<NoteEntry> action)
        {
            var sel = SelectedEntries();
            if (sel.Count == 0 || _notes == null) return;
            foreach (NoteEntry e in sel)
            {
                if (action == null) { _notes.ForgetWritten(e); _notes.Entries.Remove(e); }   // si toglie anche dall'Excel
                else action(e);
            }
            Commit();
            VoceChanged();
        }

        private int _sortCol = -1, _sortDir;
        private string[] _colTitles;

        /// <summary>Ordine della vista dell'elenco (colonna e verso), con ▲/▼ nel titolo; -1 = ordine di scrittura.</summary>
        private void ApplySort()
        {
            if (_colTitles == null) _colTitles = _list.Columns.Cast<ColumnHeader>().Select(c => c.Text).ToArray();
            for (int i = 0; i < _list.Columns.Count; i++)
                _list.Columns[i].Text = _colTitles[i] + (i == _sortCol ? (_sortDir > 0 ? " ▲" : " ▼") : "");
            int col = _sortCol, dir = _sortDir;
            _list.ListViewItemSorter = col < 0 ? null : new RowSorter(col, dir);
            if (col < 0) FillList(); else _list.Sort();
        }

        private sealed class RowSorter : System.Collections.IComparer
        {
            private readonly int _col, _dir;
            public RowSorter(int col, int dir) { _col = col; _dir = dir; }

            public int Compare(object a, object b)
            {
                var x = (ListViewItem)a; var y = (ListViewItem)b;
                string sx = _col < x.SubItems.Count ? x.SubItems[_col].Text : "", sy = _col < y.SubItems.Count ? y.SubItems[_col].Text : "";
                double nx, ny;
                int r = double.TryParse(sx, NumberStyles.Float, CultureInfo.InvariantCulture, out nx) && double.TryParse(sy, NumberStyles.Float, CultureInfo.InvariantCulture, out ny)
                    ? nx.CompareTo(ny) : string.Compare(sx, sy, StringComparison.CurrentCultureIgnoreCase);
                if (r == 0) r = ((NoteEntry)x.Tag).Order.CompareTo(((NoteEntry)y.Tag).Order);   // a parità, ordine di scrittura
                return r * _dir;
            }
        }

        private void MoveEntry(int dir)
        {
            var sel = SelectedEntries();
            if (sel.Count != 1 || _notes == null) return;
            var list = _notes.Entries.Where(x => x.Voce == sel[0].Voce).OrderBy(x => x.Order).ToList();
            int i = list.IndexOf(sel[0]), j = i + dir;
            if (j < 0 || j >= list.Count) return;
            long t = list[i].Order; list[i].Order = list[j].Order; list[j].Order = t;
            Commit();
            FillList();
            foreach (ListViewItem it in _list.Items) if (it.Tag == sel[0]) it.Selected = true;
        }

        private void ClearThemeAndNote()
        {
            _theme.Text = "";
            _themeChosen = false;
            _note.Value = 0;
        }

        /// <summary>
        /// Modifica di un'annotazione: si riapre nei campi in alto (file, tema, nota, testo, Word) e lì si lavora come per
        /// una nuova (cursore, «Inserisci ID nel testo», controllo ortografico); «✓ Salva modifica» la aggiorna al suo
        /// posto, «✕ Annulla modifica» o Esc rimette i campi com'erano. Dopo torna «da scrivere».
        /// </summary>
        private void EditEntry()
        {
            var sel = SelectedEntries();
            if (sel.Count != 1) return;
            if (_editing != null) EndEdit();
            NoteEntry e = sel[0];
            _drafts = null; _draftIds = null; _free.Height = 62;
            _editFile = _file.Text; _editTheme = _theme.Text; _editText = _free.Text; _editNote = (int)_note.Value; _editWord = _toWord.Checked; _editColor = _color;
            _editing = e;
            _file.Text = e.File;
            _theme.Text = e.Theme;
            _themeChosen = false;   // tema dell'annotazione aperta, non scelto per le prossime righe
            _note.Value = Math.Max(_note.Minimum, Math.Min(_note.Maximum, e.Note));
            _toWord.Checked = e.ToWord;
            SetColor(e.Color);
            _free.Text = e.Text;
            _add.Text = L.T("✓ Salva modifica");
            _cancelEdit.Visible = true;
            _status.Text = L.T("Modifica dell'annotazione nei campi in alto: cambia testo, ID, tema o nota, poi «✓ Salva modifica» (Esc per annullare).");
            _free.FocusText();
            _free.SelectionStart = _free.Text.Length;
        }

        private void SaveEdit()
        {
            NoteEntry e = _editing;
            if (e == null) return;
            // dopo un Ctrl+Z le annotazioni sono copie nuove: si ritrova la stessa
            if (_notes == null || !_notes.Entries.Contains(e))
                e = _notes == null ? null : _notes.Entries.FirstOrDefault(x => x.Voce == _editing.Voce && x.Order == _editing.Order);
            if (e == null) { EndEdit(); _status.Text = L.T("L'annotazione non c'è più: modifica annullata."); return; }
            string text = _free.Text.Trim().Replace("\r\n", " ").Replace("\n", " ");
            if (text.Length == 0) { _status.Text = L.T("Il testo è vuoto: scrivi qualcosa o annulla la modifica."); return; }
            string file = _file.Text.Trim(), theme = _theme.Text.Trim();
            // già nell'Excel: si ricorda il testo scritto, per correggerlo lì al suo posto (stessi file e tema)
            if (e.Written && string.IsNullOrEmpty(e.OldText)) e.OldText = e.Text;
            string written = e.OldText ?? "";   // testo com'è nell'Excel (vuoto se non ancora scritta)
            string from = e.Voce, to = CurrentVoce;
            bool moved = to != null && to != from;
            if (!moved && (file != e.File || theme != e.Theme) && written.Length > 0)
            {
                // cambia gruppo nella cella: il vecchio testo si toglie e il nuovo si aggiunge nel gruppo giusto
                _notes.ForgetWritten(new NoteEntry { Voce = e.Voce, Text = written, OldText = written });
                e.OldText = "";
            }
            e.File = file;
            e.Theme = theme;
            e.Text = text;
            e.Note = (int)_note.Value;
            bool wantsImage = _toWord.Checked && (!e.ToWord || string.IsNullOrEmpty(e.Image));   // per il Word, ancora senza immagine
            if (_toWord.Checked && !e.ToWord) e.InWord = false;
            e.ToWord = _toWord.Checked;
            if (_color.Length == 0 && (e.Color ?? "").Length > 0) e.Uncolor = true;
            e.Color = _color;
            e.Written = false;   // la correzione deve ancora arrivare nell'Excel: torna «da scrivere»
            bool wasInWord = e.InWord;
            if (moved) _notes.MoveToVoce(e, to);   // nella voce di prima il testo si toglie alla prossima scrittura
            EndEdit();
            Commit();
            _select = new List<NoteEntry> { e };
            VoceChanged();
            CheckNoteTexts();
            _status.Text = moved
                ? L.F("Annotazione spostata dalla voce {0} alla {1}: alla prossima scrittura si toglie dalla {0} e si aggiunge alla {1}.", from, to) +
                  (wasInWord ? " " + L.T("Nel Word era già inserita: lì resta dov'è (spostala a mano se serve).") : "")
                : L.T("Annotazione modificata (resta al suo posto).");
            if (wantsImage && string.IsNullOrEmpty(e.Image))
            {
                StillWaiting(new List<NoteEntry> { e });   // «📷 Cattura ora» attivo per la sua immagine
                _status.Text = L.T("Annotazione modificata: sistema la vista in Revit e premi «📷 Cattura ora» per l'immagine del Word.");
            }
        }

        /// <summary>Fine della modifica: i campi in alto tornano com'erano prima.</summary>
        private void EndEdit()
        {
            if (_editing == null) return;
            _editing = null;
            _file.Text = _editFile ?? "";
            _theme.Text = _editTheme ?? "";
            _themeChosen = false;
            _note.Value = Math.Max(_note.Minimum, Math.Min(_note.Maximum, _editNote));
            _toWord.Checked = _editWord;
            SetColor(_editColor);
            _free.Text = _editText ?? "";
            _add.Text = L.T("＋ Nuova annotazione");
            _cancelEdit.Visible = false;
        }

        /// <summary>Testo lungo a capo ogni circa «width» caratteri (tra le parole), per i suggerimenti.</summary>
        private static string WrapForTip(string t, int width)
        {
            // al massimo ~1200 caratteri, e si va a capo anche dopo le virgole (le liste di ID non hanno spazi)
            const int max = 1200;
            if (t.Length > max) t = t.Substring(0, max) + " … (+" + (t.Length - max).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
            t = t.Replace(",", ", ");
            var sb = new System.Text.StringBuilder();
            int line = 0;
            foreach (string w in t.Split(' '))
            {
                if (line > 0 && line + w.Length + 1 > width) { sb.Append('\n'); line = 0; }
                else if (line > 0) { sb.Append(' '); line++; }
                sb.Append(w);
                line += w.Length;
            }
            return sb.ToString();
        }

        private static string NotesText(IEnumerable<FootNote> notes)
        {
            return string.Join("\r\n", notes.OrderBy(n => n.Number).Select(n => n.Number + " = " + n.Text));
        }

        private static List<FootNote> ParseNotes(string t)
        {
            var list = new List<FootNote>();
            foreach (string line in (t ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                int i = line.IndexOf('=');
                int n;
                if (i > 0 && int.TryParse(line.Substring(0, i).Trim(), out n) && n > 0 && !list.Any(x => x.Number == n))
                    list.Add(new FootNote { Number = n, Text = line.Substring(i + 1).Trim() });
            }
            return list;
        }

        /// <summary>
        /// Note della colonna N di questa checklist, con le note salvate (valgono per tutte le checklist): si caricano,
        /// si salvano quelle scritte qui; una checklist nuova parte già con le note salvate.
        /// </summary>
        /// <summary>
        /// Note della colonna N in una tabella: numero, testo, voci dove sono usate. Le note usate nelle annotazioni ma
        /// senza testo compaiono già, evidenziate. Righe nuove in fondo, Canc per togliere.
        /// </summary>
        /// <summary>
        /// Note della voce: per ogni nota usata nella voce (e quella scelta in alto) il testo che avrà qui, con «Solo in
        /// questa voce» per un testo diverso dalle altre voci (es. un rimando); senza, il testo vale per tutte le voci
        /// e si dice dove altro cambia.
        /// </summary>
        private void EditVoceNotes(string voce)
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            var numbers = _notes.Entries.Where(e => e.Voce == voce).SelectMany(e => e.AllNotes()).ToList();
            if (_note.Value > 0 && voce == CurrentVoce) numbers.Add((int)_note.Value);
            numbers = numbers.Distinct().OrderBy(n => n).ToList();
            var usedIn = _notes.Entries.SelectMany(e => e.AllNotes().Distinct().Select(n => new { N = n, e.Voce })).GroupBy(x => x.N)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Voce).Distinct().ToList());
            using (var f = new MpForm { Text = L.F("Note della voce {0}", voce), StartPosition = FormStartPosition.CenterParent, Size = new Size(760, 420), MinimumSize = new Size(520, 260), MinimizeBox = false, ShowInTaskbar = false })
            {
                var help = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 8, 8, 4), MaximumSize = new Size(720, 0), ForeColor = UiTheme.Muted,
                    Text = numbers.Count == 0
                        ? L.T("In questa voce non ci sono note: scegli il numero nella casella «Nota» in alto, poi riapri.")
                        : L.T("Testo di ogni nota in questa voce. «Solo in questa voce»: un testo diverso dalle altre voci (es. «vedi voce 8.6»); le altre voci tengono il loro. Senza la spunta il testo vale per tutte le voci che usano la nota.") };
                var rowsPanel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 3, Padding = new Padding(8, 4, 8, 4) };
                rowsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                rowsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                rowsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var rows = new List<Tuple<int, TextBox, CheckBox>>();
                foreach (int n in numbers)
                {
                    bool specific = _notes.Notes.Any(x => x.Number == n && (x.Voce ?? "") == voce && (x.Text ?? "").Length > 0);
                    string general = _notes.NoteText(n);
                    List<string> others;
                    usedIn.TryGetValue(n, out others);
                    others = (others ?? new List<string>()).Where(v => v != voce && !_notes.Notes.Any(x => x.Number == n && (x.Voce ?? "") == v && (x.Text ?? "").Length > 0)).ToList();
                    var num = new Label { Text = n.ToString(CultureInfo.InvariantCulture), AutoSize = true, Font = new Font(Font.FontFamily, 11f, FontStyle.Bold), Margin = new Padding(0, 6, 8, 0) };
                    var box = new TextBox { Text = _notes.NoteText(n, voce), Multiline = true, Height = 52, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Margin = new Padding(0, 3, 6, 0) };
                    var only = new CheckBox { Text = L.T("Solo in questa voce"), AutoSize = true, Checked = specific, Margin = new Padding(0, 6, 0, 0) };
                    var info = new Label { AutoSize = true, ForeColor = UiTheme.Muted, Margin = new Padding(0, 0, 0, 8), MaximumSize = new Size(560, 0) };
                    Action showInfo = () =>
                    {
                        if (only.Checked)
                            info.Text = general.Length > 0 ? L.F("Nelle altre voci resta: «{0}»", general) : L.T("Nelle altre voci la nota non ha testo.");
                        else
                            info.Text = others.Count > 0 ? L.F("Il testo vale anche per le voci {0}.", string.Join(", ", others)) : L.T("Testo per tutte le voci (ora è usata solo qui).");
                    };
                    only.CheckedChanged += (s, e) =>
                    {
                        // togliendo la spunta si torna al testo generale (quello scritto per la voce si perde all'OK)
                        if (!only.Checked && specific) box.Text = general;
                        showInfo();
                    };
                    showInfo();
                    int r = rowsPanel.RowCount;
                    rowsPanel.Controls.Add(num, 0, r);
                    rowsPanel.Controls.Add(box, 1, r);
                    rowsPanel.Controls.Add(only, 2, r);
                    rowsPanel.Controls.Add(info, 1, r + 1);
                    rowsPanel.RowCount = r + 2;
                    rows.Add(Tuple.Create(n, box, only));
                }
                var ok = new RoundButton { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
                var cancel = new RoundButton { Text = L.T("Annulla"), DialogResult = DialogResult.Cancel, AutoSize = true };
                var all = new RoundButton { Text = L.T("Tutte le note…"), AutoSize = true };
                bool openAll = false;
                all.Click += (s, e) => { openAll = true; f.DialogResult = DialogResult.OK; };
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
                bar.Controls.Add(cancel); bar.Controls.Add(ok); bar.Controls.Add(all);
                f.Controls.Add(rowsPanel); f.Controls.Add(help); f.Controls.Add(bar);
                f.CancelButton = cancel;
                UiTheme.Apply(f, ok);
                if (f.ShowDialog(this) != DialogResult.OK) return;
                foreach (var t in rows)
                {
                    int n = t.Item1;
                    string text = t.Item2.Text.Trim().Replace("\r\n", " ").Replace("\n", " ");
                    if (t.Item3.Checked)
                    {
                        _notes.Notes.RemoveAll(x => x.Number == n && (x.Voce ?? "") == voce);
                        if (text.Length > 0) _notes.Notes.Add(new FootNote { Number = n, Voce = voce, Text = text });
                    }
                    else
                    {
                        _notes.Notes.RemoveAll(x => x.Number == n && (x.Voce ?? "") == voce);
                        if (text.Length > 0)
                        {
                            _notes.Notes.RemoveAll(x => x.Number == n && string.IsNullOrEmpty(x.Voce));
                            _notes.Notes.Add(new FootNote { Number = n, Voce = "", Text = text });
                        }
                    }
                }
                Commit();
                UpdatePreview();
                RenderSheet();
                CheckNoteTexts();
                if (openAll) EditNotes();
            }
        }

        private void EditNotes()
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            using (var f = new MpForm { Text = L.T("Note della colonna N"), StartPosition = FormStartPosition.CenterParent, Size = new Size(880, 460), MinimumSize = new Size(600, 300), MinimizeBox = false, ShowInTaskbar = false })
            {
                var help = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 8, 8, 4), MaximumSize = new Size(840, 0), ForeColor = UiTheme.Muted,
                    Text = L.T("Il numero è quello in apice nei commenti, il testo va nella colonna delle note. Voce vuota = testo per tutte le voci; con una voce (es. 6.5) il testo vale solo lì, al posto di quello generale (per esempio un rimando a un'altra voce). In giallo le note usate ma ancora senza testo. Le note salvate (solo quelle per tutte le voci) valgono per tutte le checklist.") };
                var grid = new DataGridView
                {
                    Dock = DockStyle.Fill, BackgroundColor = Color.White, BorderStyle = BorderStyle.None, RowHeadersVisible = false,
                    AllowUserToAddRows = true, AllowUserToDeleteRows = true, AllowUserToResizeRows = false,
                    AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells, SelectionMode = DataGridViewSelectionMode.CellSelect,
                    EditMode = DataGridViewEditMode.EditOnEnter, GridColor = UiTheme.Border, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
                };
                var colN = new DataGridViewTextBoxColumn { HeaderText = L.T("N."), Width = 50 };
                var colVoce = new DataGridViewTextBoxColumn { HeaderText = L.T("Solo per la voce"), Width = 110 };
                var colText = new DataGridViewTextBoxColumn { HeaderText = L.T("Testo"), AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill };
                colText.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                var colUsed = new DataGridViewTextBoxColumn { HeaderText = L.T("Usata in"), Width = 130, ReadOnly = true };
                colUsed.DefaultCellStyle.ForeColor = UiTheme.Muted;
                grid.Columns.AddRange(colN, colVoce, colText, colUsed);
                var missingBack = Color.FromArgb(250, 238, 218);

                // voci in cui è usata ogni nota
                var usedIn = _notes.Entries.SelectMany(e => e.AllNotes().Distinct().Select(n => new { N = n, e.Voce })).GroupBy(x => x.N)
                    .ToDictionary(g => g.Key, g => g.Select(x => x.Voce).Distinct().ToList());
                Action<List<FootNote>> fill = list =>
                {
                    grid.Rows.Clear();
                    var numbers = list.Select(n => n.Number).Union(usedIn.Keys).Distinct().OrderBy(n => n).ToList();
                    foreach (int n in numbers)
                    {
                        List<string> used;
                        usedIn.TryGetValue(n, out used);
                        used = used ?? new List<string>();
                        var specific = list.Where(x => x.Number == n && !string.IsNullOrEmpty(x.Voce)).OrderBy(x => x.Voce, StringComparer.Ordinal).ToList();
                        FootNote general = list.FirstOrDefault(x => x.Number == n && string.IsNullOrEmpty(x.Voce));
                        // voci dove la nota è usata senza un testo suo: prendono quello generale
                        var usesGeneral = used.Where(v => !specific.Any(x => x.Voce == v && (x.Text ?? "").Length > 0)).ToList();
                        if (general != null || usesGeneral.Count > 0 || specific.Count == 0)
                        {
                            int r = grid.Rows.Add(n.ToString(CultureInfo.InvariantCulture), "", general != null ? general.Text : "", string.Join(", ", usesGeneral));
                            if ((general == null || general.Text.Trim().Length == 0) && usesGeneral.Count > 0) grid.Rows[r].Cells[2].Style.BackColor = missingBack;
                        }
                        foreach (FootNote sp in specific)
                            grid.Rows.Add(n.ToString(CultureInfo.InvariantCulture), sp.Voce, sp.Text, used.Contains(sp.Voce) ? sp.Voce : "");
                    }
                };
                Func<List<FootNote>> read = () =>
                {
                    var list = new List<FootNote>();
                    foreach (DataGridViewRow row in grid.Rows)
                    {
                        if (row.IsNewRow) continue;
                        int n;
                        string voce = ChecklistXlsx.NormId(Convert.ToString(row.Cells[1].Value ?? "").Trim());
                        string text = Convert.ToString(row.Cells[2].Value ?? "").Trim();
                        if (!int.TryParse(Convert.ToString(row.Cells[0].Value ?? "").Trim(), out n) || n <= 0 || text.Length == 0) continue;
                        list.RemoveAll(x => x.Number == n && (x.Voce ?? "") == voce);   // stessa nota e voce ripetuta: vale l'ultima riga
                        list.Add(new FootNote { Number = n, Voce = voce, Text = text.Replace("\r\n", " ").Replace("\n", " ") });
                    }
                    return list;
                };
                fill(_notes.Notes);
                grid.CellEndEdit += (s, e) =>
                {
                    if (e.ColumnIndex == 2 && e.RowIndex >= 0)
                        grid.Rows[e.RowIndex].Cells[2].Style.BackColor = Convert.ToString(grid.Rows[e.RowIndex].Cells[2].Value ?? "").Trim().Length > 0 ? Color.White : missingBack;
                };

                // testo della nota solo per la voce scelta (es. «vedi voce 8.6» nella 6.5): riga nuova con numero e voce
                string here = CurrentVoce ?? "";
                var forVoce = new RoundButton { Text = L.F("＋ Testo solo per la voce {0}", here), AutoSize = true, Enabled = here.Length > 0 };
                new ToolTip().SetToolTip(forVoce, L.T("Aggiunge una riga per la nota selezionata con la voce scelta: il testo che scrivi vale solo in quella voce, le altre voci tengono il testo generale."));
                forVoce.Click += (s, e) =>
                {
                    try
                    {
                        // la tabella non deve essere in modifica (né sulla riga nuova) mentre si aggiunge una riga
                        string num = "";
                        if (grid.CurrentRow != null && !grid.CurrentRow.IsNewRow) num = Convert.ToString(grid.CurrentRow.Cells[0].Value ?? "");
                        grid.EndEdit();
                        grid.CurrentCell = null;
                        int r = grid.Rows.Add(num, here, "", "");
                        int col = num.Length > 0 ? 2 : 0;
                        // la cella da scrivere si sceglie dopo, a evento finito
                        f.BeginInvoke(new Action(() =>
                        {
                            try { grid.CurrentCell = grid.Rows[r].Cells[col]; grid.Focus(); }
                            catch (Exception ex) { Log.Error("Note per voce", ex); }
                        }));
                    }
                    catch (Exception ex) { Log.Error("Note per voce", ex); }
                };

                var ok = new RoundButton { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
                var cancel = new RoundButton { Text = L.T("Annulla"), DialogResult = DialogResult.Cancel, AutoSize = true };
                var load = new RoundButton { Text = L.T("Aggiungi le note salvate"), AutoSize = true };
                load.Click += (s, e) =>
                {
                    grid.EndEdit();
                    List<FootNote> cur = read();
                    foreach (FootNote n in ChecklistNotes.LoadLibrary())
                        if (!cur.Any(x => x.Number == n.Number && string.IsNullOrEmpty(x.Voce)))
                            cur.Add(new FootNote { Number = n.Number, Text = n.Text, Voce = "" });   // i numeri già usati qui restano
                    fill(cur);
                };
                var save = new RoundButton { Text = L.T("Salva queste note"), AutoSize = true };
                new ToolTip().SetToolTip(save, L.T("Salva le note della tabella per le altre checklist (una checklist nuova parte con quelle)."));
                save.Click += (s, e) =>
                {
                    grid.EndEdit();
                    List<FootNote> lib = ChecklistNotes.LoadLibrary();
                    foreach (FootNote n in read().Where(x => string.IsNullOrEmpty(x.Voce)))   // i testi per una voce restano qui
                    {
                        lib.RemoveAll(x => x.Number == n.Number);
                        lib.Add(n);
                    }
                    ChecklistNotes.SaveLibrary(lib);
                    _status.Text = L.F("Note salvate: {0}.", lib.Count);
                };
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
                bar.Controls.Add(cancel); bar.Controls.Add(ok); bar.Controls.Add(save); bar.Controls.Add(load); bar.Controls.Add(forVoce);
                var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
                pad.Controls.Add(grid);
                f.Controls.Add(pad); f.Controls.Add(help); f.Controls.Add(bar);
                f.CancelButton = cancel;
                UiTheme.Apply(f, ok);
                if (f.ShowDialog(this) != DialogResult.OK) return;
                grid.EndEdit();
                _notes.Notes = read();
            }
            Commit();
            UpdatePreview();
            RenderSheet();
            CheckNoteTexts();
        }

        private string Prompt(string title, string value, bool multi)
        {
            using (var f = new MpForm { Text = title, StartPosition = FormStartPosition.CenterParent, Size = new Size(560, multi ? 320 : 170), MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
            {
                f.BackColor = UiTheme.Panel;
                f.MinimumSize = new Size(360, multi ? 220 : 160);
                var box = new TextBox { Text = value, Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, AcceptsReturn = multi, BorderStyle = BorderStyle.None };
                var ok = new RoundButton { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
                var cancel = new RoundButton { Text = L.T("Annulla"), DialogResult = DialogResult.Cancel, AutoSize = true };
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
                bar.Controls.Add(cancel); bar.Controls.Add(ok);
                var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
                pad.Controls.Add(UiTheme.FillCard(box));
                f.Controls.Add(pad); f.Controls.Add(bar);
                f.AcceptButton = multi ? null : ok; f.CancelButton = cancel;
                UiTheme.Apply(f, ok);
                return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
            }
        }

        // ------------------------------------------------------------------ risultati della verifica a sinistra

        private Panel _resultsHost;
        private Splitter _resultsSplitter;
        private ResultsStrip _resultsStrip;

        private static int ResultsBarWidth { get { int w = Settings.Current.ResultsInNotesWidth; return w >= ResultsMin ? w : 640; } }
        private const int ResultsMin = 320;

        /// <summary>
        /// Con la barra dei risultati aperta le annotazioni (e la checklist a destra, se aperta) tengono almeno la loro
        /// larghezza minima: a stringersi è la barra, fino al suo minimo.
        /// </summary>
        private void KeepNotesWidth()
        {
            if (_resultsHost == null || !_resultsHost.Visible) return;
            int notesMin = _split.Panel1MinSize + (_split.Panel2Collapsed ? 0 : _split.Panel2MinSize + _split.SplitterWidth) + 8;
            int max = ClientSize.Width - _resultsStrip.Width - _resultsSplitter.Width - notesMin;
            int w = Math.Max(ResultsMin, Math.Min(_resultsHost.Width, max));
            if (w != _resultsHost.Width) _resultsHost.Width = w;
        }

        /// <summary>Apre la barra dei risultati nella finestra delle annotazioni (se aperta e c'è una verifica).</summary>
        public static bool ShowResultsBar()
        {
            if (!IsOpen) return false;
            _instance._checking = false;
            _instance._resultsStrip.Busy = false;
            if (!_instance._resultsHost.Visible && !_instance.ExpandResults()) return false;
            _instance.BringBack();
            return true;
        }

        public static void HideResultsBar()
        {
            if (_instance != null && !_instance.IsDisposed && _instance._resultsHost.Visible) _instance.CollapseResults(true);
        }

        private void ToggleResultsBar()
        {
            if (_resultsHost.Visible) { CollapseResults(true); return; }
            if (ExpandResults()) return;
            if (_checking) return;
            // nessuna verifica ancora: si fa ora, e i risultati arrivano nella barra
            Settings.Current.ResultsInNotes = true;
            Settings.Current.Save();
            if (CheckModel.Request())
            {
                _checking = true;
                _resultsStrip.Busy = true;
                _status.Text = L.T("Verifica del modello in corso… i risultati compaiono qui a sinistra.");
            }
            else _status.Text = L.T("Nessuna verifica da mostrare: esegui prima un controllo del modello.");
        }

        private bool _checking;   // verifica chiesta dalla barra, in attesa

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PeekMessage(out NativeMsg msg, IntPtr hWnd, uint min, uint max, uint remove);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct NativeMsg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        private static readonly System.Diagnostics.Stopwatch _pumpClock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>
        /// Durante la verifica (che tiene occupato Revit e quindi anche questa finestra): avanzamento nella barra in basso e
        /// ridisegno della finestra, senza far passare clic o tasti (niente azioni a metà verifica). Così Windows non la
        /// considera bloccata («Non risponde») e non compaiono immagini sdoppiate.
        /// </summary>
        public static void CheckProgress(string what, int step, int steps)
        {
            if (_pumpClock.ElapsedMilliseconds < 150 && step < steps) return;
            _pumpClock.Restart();
            try
            {
                NativeMsg m;
                PeekMessage(out m, IntPtr.Zero, 0, 0, 0);   // PM_NOREMOVE: il programma risulta vivo, i messaggi restano lì
                if (!IsOpen) return;
                _instance._status.Text = steps > 0 ? L.F("Verifica in corso: {0} ({1}/{2})…", what, step, steps) : L.F("Verifica in corso: {0}…", what);
                _instance.Update();
            }
            catch (Exception) { }
        }

        /// <summary>La verifica chiesta dalla barra non è andata (o è stata annullata): messaggio, se c'è.</summary>
        public static void CheckFailed(string message)
        {
            if (_instance == null || _instance.IsDisposed) return;
            _instance._checking = false;
            _instance._resultsStrip.Busy = false;
            if (!string.IsNullOrEmpty(message)) _instance._status.Text = L.F("Verifica non riuscita: {0}", message);
            else if (!ResultsForm.HasRun) _instance._status.Text = "";
        }

        /// <summary>Sposta i risultati nella barra e allarga la finestra verso sinistra (la parte delle annotazioni resta dov'è).</summary>
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr rect, IntPtr rgn, uint flags);

        /// <summary>
        /// Ridisegno sospeso mentre la finestra cambia forma (barra aperta o chiusa): senza, Windows mostrava i pezzi a metà
        /// (colonna centrale doppia) mentre gli elenchi dei risultati si spostavano.
        /// </summary>
        private void Redraw(bool on)
        {
            if (!IsHandleCreated) return;
            SendMessage(Handle, 0x000B, on ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);   // WM_SETREDRAW
            if (on) RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0400 | 0x0100);   // invalida, cancella, figli, cornice, subito (niente nero in attesa)
        }

        private bool ExpandResults()
        {
            // prima si spostano i risultati nella barra ancora nascosta (la parte lenta: niente si vede a metà), poi con il
            // ridisegno sospeso solo per l'istante dell'allargamento (se sospeso più a lungo Windows mostra il nero)
            if (!_resultsHost.Visible && !ResultsForm.DockInto(_resultsHost)) return false;
            Redraw(false);
            try { return ExpandResultsCore(); }
            finally { Redraw(true); }
        }

        private bool ExpandResultsCore()
        {
            if (!ResultsForm.DockInto(_resultsHost)) return false;   // già dentro: immediato
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            // la barra prende lo spazio libero dello schermo; le annotazioni non si stringono
            _resultsHost.Width = Math.Max(ResultsMin, Math.Min(ResultsBarWidth, wa.Width - Width - _resultsSplitter.Width));
            int add = _resultsHost.Width + _resultsSplitter.Width;
            int right = Right;
            int width = Math.Min(wa.Width, Width + add);
            int left = Math.Max(wa.Left, right - width);
            if (left + width > wa.Right) left = Math.Max(wa.Left, wa.Right - width);
            SuspendLayout();
            Bounds = new Rectangle(left, Top, width, Height);
            _resultsHost.Visible = _resultsSplitter.Visible = true;
            ResumeLayout(true);
            KeepNotesWidth();
            _resultsStrip.Open = true;
            Settings.Current.ResultsInNotes = true;
            Settings.Current.Save();
            return true;
        }

        /// <summary>Chiude la barra: i risultati tornano nella loro finestra (nascosta) e la finestra si stringe da sinistra.</summary>
        private void CollapseResults(bool remember)
        {
            int remove = _resultsHost.Width + _resultsSplitter.Width;
            // i risultati restano dentro (nascosti): riaprire la barra è immediato, senza rispostare gli elenchi
            Redraw(false);
            try
            {
                SuspendLayout();
                _resultsHost.Visible = _resultsSplitter.Visible = false;
                if (Visible) Bounds = new Rectangle(Left + remove, Top, Math.Max(MinimumSize.Width, Width - remove), Height);
                ResumeLayout(true);
            }
            finally { Redraw(true); }
            _resultsStrip.Open = false;
            if (remember) { Settings.Current.ResultsInNotes = false; Settings.Current.Save(); }
        }

        /// <summary>Barretta verticale a sinistra: freccia e scritta «Risultati della verifica»; clic per aprire o chiudere.</summary>
        private sealed class ResultsStrip : Control
        {
            private bool _open, _hover, _busy;
            public bool Open { get { return _open; } set { _open = value; Invalidate(); } }
            public bool Busy { get { return _busy; } set { _busy = value; Cursor = value ? Cursors.WaitCursor : Cursors.Hand; Invalidate(); } }

            public ResultsStrip()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
                BackColor = Color.FromArgb(232, 236, 241);
            }

            protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(_hover ? UiTheme.Hover : BackColor);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                using (var arrow = new Font("Segoe UI Semibold", 11f))
                using (var ink = new SolidBrush(UiTheme.Accent))
                {
                    string a = _busy ? "…" : _open ? "‹" : "›";
                    SizeF sz = g.MeasureString(a, arrow);
                    g.DrawString(a, arrow, ink, (Width - sz.Width) / 2f, 8);
                }
                using (var font = new Font("Segoe UI", 8.5f))
                using (var ink = new SolidBrush(UiTheme.Ink))
                {
                    string t = _busy ? L.T("Verifica in corso…") : L.T("Risultati della verifica");
                    SizeF sz = g.MeasureString(t, font);
                    var state = g.Save();
                    g.TranslateTransform((Width - sz.Height) / 2f, 36 + sz.Width);
                    g.RotateTransform(-90);
                    g.DrawString(t, font, ink, 0, 0);
                    g.Restore(state);
                }
                using (var pen = new Pen(UiTheme.Border)) g.DrawLine(pen, Width - 1, 0, Width - 1, Height);
            }
        }

        // ------------------------------------------------------------------ checklist a destra

        private void TogglePane()
        {
            bool hide = !_split.Panel2Collapsed;
            if (hide)
            {
                int pane = _split.Width - _split.SplitterDistance;
                _split.Panel2Collapsed = true;
                Width = Math.Max(MinimumSize.Width, Width - pane);
            }
            else
            {
                int left = _split.Width;
                Rectangle wa = Screen.FromControl(this).WorkingArea;
                Width = Math.Min(wa.Width, Width + RightWidth);
                if (Right > wa.Right) Left = Math.Max(wa.Left, wa.Right - Width);
                _split.Panel2Collapsed = false;
                try { _split.SplitterDistance = Math.Min(left, _split.Width - 100); } catch { }
            }
            Settings.Current.ChecklistPaneHidden = hide;
            Settings.Current.Save();
            UpdatePaneButton();
            if (!hide) RenderSheet();
        }

        private void UpdatePaneButton()
        {
            _pane.Text = _split.Panel2Collapsed ? L.T("Mostra checklist ▸") : L.T("Nascondi checklist ◂");
        }

        private void ReloadSheet()
        {
            if (_notes == null) return;
            try { _xlsx = ChecklistXlsx.Read(_notes.ChecklistPath); _status.Text = L.T("Checklist ricaricata."); }
            catch (Exception ex) { Log.Error("Checklist", ex); _status.Text = L.F("Non riesco a leggere la checklist: {0}", ex.Message); }
            _lastSig = null;   // «Ricarica»: tutto da capo, Excel compreso
            AdoptExcelColors();
            RenderSheet();
            OfferHandWritten();
        }

        /// <summary>
        /// Al caricamento e a «Ricarica»: se nei commenti c'è testo scritto a mano nuovo (non annotazioni del plugin e non
        /// già lasciato a mano), si chiede se acquisirlo, così il plugin lo riconosce e non lo ripete scrivendo.
        /// </summary>
        /// <summary>
        /// Annotazioni già scritte che nell'Excel non ci sono più (cancellate o riscritte a mano, o checklist rimessa da
        /// una copia): si chiede se rimetterle, eliminarle dal plugin o lasciarle come sono. false = annullato.
        /// </summary>
        private bool AskMissing(ChecklistXlsx x, bool beforeWrite)
        {
            List<NoteEntry> missing = _notes.MissingFromExcel(x);
            if (missing.Count == 0) return true;
            // l'elenco di cosa manca (voce, file, testo); tutto nel registro, le prime nella domanda
            Func<NoteEntry, string> line = e =>
            {
                string t = NoteEntry.RxMark.Replace((e.Text ?? "").TrimEnd(';', ' '), "$1");
                if ((e.Theme ?? "").Length > 0) t = e.Theme + " (" + t + ")";
                return "• " + e.Voce + ((e.File ?? "").Length > 0 ? "  " + e.File : "") + "  " + t;
            };
            var ordered = missing.OrderBy(e => _items.FindIndex(i => i.Id == e.Voce)).ThenBy(e => e.Order).ToList();
            foreach (NoteEntry e in ordered) Log.Write("Checklist", L.T("non più nell'Excel:") + " " + line(e).Substring(2));
            const int shown = 10;
            string list = string.Join("\n", ordered.Take(shown).Select(e => { string l = line(e); return l.Length > 110 ? l.Substring(0, 110) + "…" : l; }))
                + (ordered.Count > shown ? "\n" + L.F("… e altre {0} (l'elenco completo è nel registro)", ordered.Count - shown) : "");
            int c = Choice(L.F("{0} annotazioni risultano già scritte ma nell'Excel non ci sono più: per esempio il testo è stato cancellato o riscritto a mano, o la checklist è stata rimessa da una copia.", missing.Count) + "\n\n" + list + "\n\n" +
                L.T("Cosa ne faccio? «Rimettile» le riscrive nell'Excel (solo quelle che mancano); «Eliminale dal plugin» le toglie dalle annotazioni (es. le hai riscritte a mano e le hai appena acquisite); «Lasciale» le tiene nel plugin senza riscriverle."),
                L.T("Rimettile"), L.T("Eliminale dal plugin"), L.T("Lasciale"), beforeWrite ? L.T("Annulla") : L.T("Più tardi"));
            if (c < 0 || c == 3) { _status.Text = L.T("Le trovi quando vuoi in «Incongruenze»."); return !beforeWrite; }
            if (c == 0) foreach (NoteEntry e in missing) e.Written = false;
            else if (c == 1)
            {
                foreach (NoteEntry e in missing) _notes.Entries.Remove(e);
                Log.Write("Checklist", missing.Count + " annotazioni non più nell'Excel eliminate dal plugin");
            }
            else
            {
                if (_notes.LeftOut == null) _notes.LeftOut = new List<string>();
                foreach (NoteEntry e in missing) _notes.LeftOut.Add(e.Voce + "\t" + NoteEntry.RxMark.Replace((e.Text ?? "").TrimEnd(';', ' '), "$1"));
            }
            Commit();
            FillList();
            return true;
        }

        private void OfferHandWritten()
        {
            if (_notes == null || _xlsx == null) return;
            List<ChecklistNotes.HandPart> parts;
            var fixes = new List<ChecklistNotes.HandFix>();
            try { parts = _notes.HandWritten(_xlsx, _xlsx.Items, fixes); }
            catch (Exception ex) { Log.Error("Testo scritto a mano", ex); return; }
            if (_notes.HandIgnored == null) _notes.HandIgnored = new List<string>();
            if (!OfferFixes(fixes)) return;
            parts = parts.Where(p => !_notes.HandIgnored.Contains(HandKey(p))).ToList();
            if (parts.Count == 0) return;
            string voci = string.Join(", ", parts.Select(p => p.Voce).Distinct().Take(10));
            int c = Choice(L.F("Nei commenti c'è testo scritto a mano nuovo: {0} pezzi (voci {1}).", parts.Count, voci) + "\n\n" +
                L.T("Lo acquisisco come annotazioni? Così il plugin lo riconosce: non lo riscrive e puoi modificarlo, colorarlo e spostarlo."),
                L.T("Scegli quali…"), L.T("No, lascialo a mano"), L.T("Più tardi"));
            if (c == 0) ImportHandWritten(true);
            else if (c != 1) _status.Text = L.T("Le trovi quando vuoi in «Incongruenze».");
            else if (c == 1)
            {
                foreach (var p in parts) _notes.HandIgnored.Add(HandKey(p));
                Commit();
            }
            // annotazioni il cui testo non c'è più (es. riscritte a mano e appena acquisite): si chiede se toglierle
            if (c == 0 && _xlsx != null)
                try { AskMissing(_xlsx, false); }
                catch (Exception ex) { Log.Error("Annotazioni non più nell'Excel", ex); }
        }

        /// <summary>
        /// «Ricarica»: colori messi a mano nell'Excel (anche aperto e non salvato) sul testo del plugin → colore delle
        /// annotazioni, così si vede subito nel plugin. Togliere il colore invece si conferma scrivendo.
        /// </summary>
        private void AdoptExcelColors()
        {
            if (_notes == null) return;
            try
            {
                ChecklistXlsx x = ChecklistXlsx.Read(_notes.ChecklistPath);
                if (ExcelLive.Responsive(_notes.ChecklistPath)) ExcelLive.FillLive(x);
                List<NoteEntry> changed = _notes.AdoptExcelColors(x);
                if (changed.Count == 0) return;
                Commit();
                FillList();
                _status.Text = L.F("Colori presi dall'Excel per {0} annotazioni.", changed.Count);
            }
            catch (Exception ex) { Log.Error("Colori dall'Excel", ex); }
        }

        /// <summary>
        /// Annotazioni del plugin corrette a mano nell'Excel: si elencano e si chiede se aggiornarle nel plugin.
        /// false = finestra chiusa (si lascia perdere quello che si stava facendo).
        /// </summary>
        private bool OfferFixes(List<ChecklistNotes.HandFix> fixes)
        {
            // annotazioni del plugin corrette a mano nell'Excel: si dice e si chiede se aggiornarle nel plugin
            if (_notes.HandIgnored == null) _notes.HandIgnored = new List<string>();
            fixes = fixes.Where(f => !_notes.HandIgnored.Contains(FixKey(f))).ToList();
            if (fixes.Count > 0)
            {
                string list = string.Join("\n\n", fixes.Take(5).Select(f =>
                    "• " + f.Entry.Voce + "  «" + Short(NoteEntry.RxMark.Replace((f.Entry.Text ?? "").TrimEnd(';', ' '), "$1")) + "»\n     → «" + Short(NoteEntry.RxMark.Replace(f.NewText, "$1")) + "»"))
                    + (fixes.Count > 5 ? "\n" + L.F("… e altre {0}", fixes.Count - 5) : "");
                int fc = Choice(L.F("{0} annotazioni sono state corrette a mano nell'Excel:", fixes.Count) + "\n\n" + list + "\n\n" +
                    L.T("Aggiorno il testo nel plugin? Così resta collegato alla cella (colore, modifiche, Word)."),
                    L.T("Aggiorna nel plugin"), L.T("Lascia com'è"), L.T("Più tardi"));
                if (fc < 0 || fc == 2) _status.Text = L.T("Le trovi quando vuoi in «Incongruenze».");
                if (fc < 0) return false;
                if (fc == 0) { _notes.AdoptFixes(fixes); Commit(); FillList(); RenderSheet(); }
                else if (fc == 1) { foreach (var f in fixes) _notes.HandIgnored.Add(FixKey(f)); Commit(); }
            }
            return true;
        }

        private static string FixKey(ChecklistNotes.HandFix f)
        {
            return "fix\t" + f.Entry.Voce + "\t" + (f.Entry.Text ?? "") + "\t" + f.NewText;
        }

        private static string Short(string t)
        {
            t = t ?? "";
            return t.Length > 90 ? t.Substring(0, 90) + "…" : t;
        }

        private static string HandKey(ChecklistNotes.HandPart p)
        {
            return p.Voce + "\t" + p.File + "\t" + NoteEntry.RxMark.Replace(p.Text ?? "", "$1").Trim();
        }

        private void PickVoce(string voce)
        {
            if (voce == null || voce == CurrentVoce) return;
            ChecklistItem it = _items.FirstOrDefault(i => i.Id == voce);
            if (it != null) _voce.SelectedItem = it;
        }

        private static readonly System.Text.RegularExpressions.Regex RxFileHead =
            new System.Text.RegularExpressions.Regex(@"^(File [^\-–\n]{1,24}?)\s+[-–]\s+(.*)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// Testo di una cella diviso per la lettura (solo nella vista, nell'Excel resta com'è): un gruppo per riga (dopo
        /// «);»), «File ARC – …» con il nome del file come sottotitolo.
        /// </summary>
        private static void AddLines(List<SheetLine> lines, string t, SheetLineKind kind, bool notes = false)
        {
            t = (t ?? "").Replace("\r\n", "\n").Trim();
            if (t.Length == 0) return;
            t = System.Text.RegularExpressions.Regex.Replace(t, @"\)(\u0001?\d{0,2}\u0002?);[ \t]+", ")$1;\n");   // un tema per riga (anche con la nota)
            foreach (string raw in t.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                System.Text.RegularExpressions.Match m = RxFileHead.Match(line);
                if (m.Success)
                {
                    lines.Add(new SheetLine(SheetLineKind.File, m.Groups[1].Value));
                    line = m.Groups[2].Value;
                }
                lines.Add(new SheetLine(kind, (kind == SheetLineKind.Added ? "+ " : "") + line) { Notes = notes });
            }
        }

        private static void AddCell(List<SheetLine> lines, string title, string kept, string add, bool changed, string lost, bool notes = false)
        {
            if (kept.Trim().Length == 0 && add.Length == 0 && lost.Length == 0) return;
            lines.Add(new SheetLine(SheetLineKind.Label, title));
            if (lost.Length > 0) AddLines(lines, lost, SheetLineKind.Lost, notes);
            if (!changed) AddLines(lines, kept.TrimEnd() + (kept.Trim().Length > 0 && add.Length > 0 ? "\n" : "") + add, SheetLineKind.Text, notes);
            else
            {
                AddLines(lines, kept, SheetLineKind.Text, notes);
                AddLines(lines, add, SheetLineKind.Added, notes);
            }
        }

        /// <summary>
        /// Bozza della voce scelta: il testo del riquadro (con tema e file) o le annotazioni pronte dalle righe trascinate,
        /// in arancione, prima di «＋ Nuova annotazione». Si vede come finirà nella cella e si ritocca nel riquadro.
        /// </summary>
        private void AddDraft(List<SheetLine> lines)
        {
            if (_notes == null || _editing != null && _free.Text.Trim().Length == 0) return;
            var drafts = new List<string>();
            string theme = _theme.Text.Trim(), file = _file.Text.Trim(), extra = _free.Text.Trim().Replace("\r\n", " ").Replace("\n", " ");
            if (_drafts != null)
                foreach (DropNote d in DraftLines())
                    drafts.Add((d.File.Length > 0 ? d.File + " - " : "") + (d.Theme.Length > 0 ? d.Theme + " (" + d.Text + ")" : d.Text) + Sup(d.Note));
            else if (_dropped != null)
                foreach (DropNote d in BuildDropped(theme, extra, (int)_note.Value))
                    drafts.Add((d.File.Length > 0 ? d.File + " - " : "") + (d.Theme.Length > 0 ? d.Theme + " (" + d.Text + ")" : d.Text) + Sup(d.Note));
            else if (extra.Length > 0)
            {
                string text = extra;
                if (_picked.Count > 0 && !_textFromDrop)
                    text = string.Join("; ", _picked.GroupBy(p => p.File).Select(g => ChecklistNaming.ItemText(g, _cfg) + " " + extra));
                drafts.Add((file.Length > 0 ? file + " - " : "") + (theme.Length > 0 ? theme + " (" + text + ")" : text) + Sup((int)_note.Value));
            }
            if (drafts.Count == 0) return;
            lines.Add(new SheetLine(SheetLineKind.Label, _editing != null ? L.T("Bozza della modifica") : L.T("Bozza (non ancora aggiunta)")) { DraftPart = true });
            // elenchi di ID lunghi accorciati nella sola anteprima (con migliaia di ID impaginarla rallentava la scrittura)
            foreach (string d in drafts) lines.Add(new SheetLine(SheetLineKind.Draft, "✎ " + ShortIdLists(d)) { DraftPart = true });
        }

        private static readonly System.Text.RegularExpressions.Regex RxLongIdList = new System.Text.RegularExpressions.Regex(@"\d{4,9}(?:\s*,\s*\d{4,9}){30,}");

        /// <summary>Anteprima: un elenco di più di 30 ID diventa i primi 30 e «… e altri N».</summary>
        private static string ShortIdLists(string text)
        {
            return RxLongIdList.Replace(text ?? "", m =>
            {
                string[] ids = m.Value.Split(',');
                return string.Join(",", ids.Take(30).Select(x => x.Trim())) + " " + L.F("… e altri {0}", ids.Length - 30);
            });
        }

        private static string Sup(int note) { return note > 0 ? "\u0001" + note + "\u0002" : ""; }   // nota in apice, come nella cella

        private string _lastShown;   // voce mostrata l'ultima volta: si scorre fino alla voce solo quando cambia

        /// <summary>
        /// Una voce per riquadro: titolo (blu la voce scelta) con l'esito come pillola colorata, poi commenti (M) e note
        /// (N) divisi per gruppo. Nero = già nel file, blu con «+» = verrà scritto, barrato = si perde. Voci vuote: una
        /// riga grigia.
        /// </summary>
        private void RenderSheet()
        {
            UiWatch.Mark("RenderSheet");
            if (_split == null || _split.Panel2Collapsed) return;
            bool wasFilling = _filling;
            _filling = true;
            _replace.Checked = _notes != null && CurrentVoce != null && _notes.IsReplace(CurrentVoce);
            _replace.Enabled = _notes != null && CurrentVoce != null;
            _filling = wasFilling;
            if (_xlsx == null || _notes == null) { _sheet.ShowMessage(L.T("Scegli il file Excel della checklist.")); _source.Text = ""; return; }
            // solo la voce è cambiata (es. navigando nei risultati), annotazioni uguali e lettura dell'Excel recente: si
            // sposta la voce evidenziata e la bozza senza ricalcolare tutta la checklist né rileggere l'Excel
            string sig = NotesSignature();
            if (!_draftOnly && _lastBlocks != null && sig == _lastSig && (DateTime.Now - _lastFullRender).TotalSeconds < 30)
            {
                try
                {
                    string cur0 = CurrentVoce;
                    if (_lastBlocks.Any(b => b.Id == cur0) || !_onlyFilled.Checked)
                    {
                        foreach (SheetBlock b in _lastBlocks)
                        {
                            b.Current = b.Id == cur0;
                            b.Lines.RemoveAll(l => l.DraftPart);
                        }
                        SheetBlock cb = _lastBlocks.Find(b => b.Id == cur0);
                        if (cb != null && cb.DraftAt >= 0)
                        {
                            var tmp = new List<SheetLine>();
                            AddDraft(tmp);
                            cb.Lines.InsertRange(Math.Min(cb.DraftAt, cb.Lines.Count), tmp);
                        }
                        _lastBlocksVoce = cur0;
                        _sheet.SetBlocks(_lastBlocks, cur0 != _lastShown ? cur0 : null);
                        _lastShown = cur0;
                        return;
                    }
                }
                catch (Exception ex) { Log.Error("Checklist", ex); }
            }
            _lastSig = sig;
            if (!_draftOnly) _lastFullRender = DateTime.Now;
            try
            {
                bool live, busy = false;
                if (_draftOnly) live = _xlsx.Live != null;   // solo la bozza è cambiata: niente nuova lettura dell'Excel
                else try { live = ExcelLive.FillLive(_xlsx); }
                catch (OfficeBusyException) { _xlsx.Live = null; live = false; busy = true; }
                catch (Exception) { _xlsx.Live = null; live = false; }
                _source.Text = (live ? "● " : "○ ") + (live ? L.T("dall'Excel aperto") : busy ? L.T("Excel occupato (cella in modifica): dal file salvato") : L.T("dal file salvato"));
                _source.ForeColor = live ? Color.FromArgb(59, 109, 17) : UiTheme.Muted;
                string cur = CurrentVoce;
                var blocks = new List<SheetBlock>();
                foreach (ChecklistItem item in _xlsx.Items)
                {
                    string mKept, mAdd, mLost, nKept, nAdd, nLost;
                    bool mChanged, nChanged;
                    _notes.PreviewCell(_xlsx, item.Row, item.Id, "M", out mKept, out mAdd, out mChanged, out mLost);
                    _notes.PreviewCell(_xlsx, item.Row, item.Id, "N", out nKept, out nAdd, out nChanged, out nLost);
                    string esito = _xlsx.GetText(item.Row, "K").Trim(), newEsito = _notes.Outcome(item.Id);
                    bool filled = esito.Length + newEsito.Length + mKept.Trim().Length + nKept.Trim().Length > 0 || mChanged || nChanged;
                    if (_onlyFilled.Checked && !filled && item.Id != cur) continue;
                    var b = new SheetBlock { Id = item.Id, Title = item.ToString(), Current = item.Id == cur, Filled = filled };
                    bool esitoChanges = newEsito.Length > 0 && newEsito != esito;
                    b.Esito = esitoChanges ? newEsito : esito;
                    b.OldEsito = esitoChanges && esito.Length > 0 ? esito : "";
                    AddCell(b.Lines, L.T("Commenti"), mKept, mAdd, mChanged, mLost);
                    b.DraftAt = b.Lines.Count;
                    if (item.Id == cur) AddDraft(b.Lines);   // quello che si sta per aggiungere, com'è ora nei campi
                    AddCell(b.Lines, L.T("Note"), nKept, nAdd, nChanged, nLost, true);
                    blocks.Add(b);
                }
                _lastBlocks = blocks;
                _lastBlocksVoce = cur;
                if (blocks.Count == 0) _sheet.ShowMessage(L.T("Nessuna voce compilata."));
                else _sheet.SetBlocks(blocks, cur != _lastShown ? cur : null);
                _lastShown = cur;
                if (!_askingEdits && !_draftOnly && IsHandleCreated) BeginInvoke(new Action(AskEditedInExcel));   // a disegno finito
            }
            catch (Exception ex) { Log.Error("Checklist", ex); }
        }

        /// <summary>
        /// Collegamento a mano: l'annotazione selezionata corrisponde a questo pezzo del testo nell'Excel (corretto a mano,
        /// o scritto prima a mano). Il pezzo diventa il testo dell'annotazione, che risulta già scritta.
        /// </summary>
        private void LinkToExcelText()
        {
            var sel = SelectedEntries();
            if (sel.Count != 1) { _status.Text = L.T("Seleziona una sola annotazione."); return; }
            NoteEntry entry = sel[0];
            ChecklistItem item = _xlsx != null ? _xlsx.Items.FirstOrDefault(i => i.Id == entry.Voce) : null;
            if (item == null) { _status.Text = L.T("Voce non trovata nella checklist."); return; }
            List<string> pieces;
            try { pieces = ChecklistNotes.PiecesOfCell(_xlsx, item.Row); }
            catch (Exception ex) { Log.Error("Collega al testo dell'Excel", ex); _status.Text = ex.Message; return; }
            if (pieces.Count == 0) { _status.Text = L.F("Nella cella dei commenti della voce {0} non c'è testo.", entry.Voce); return; }
            using (var dlg = new MpForm { Text = L.T("ModelProof – Collega a un testo dell'Excel"), StartPosition = FormStartPosition.CenterParent,
                Size = new Size(820, 420), MinimumSize = new Size(520, 280), MinimizeBox = false, ShowInTaskbar = false })
            {
                var help = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 10, 10, 6), MaximumSize = new Size(780, 0),
                    Text = L.F("Annotazione: «{0}». Scegli il pezzo del testo della voce {1} che le corrisponde (puoi ritoccarlo sotto): diventa il testo dell'annotazione, che risulta già scritta.", entry.Text, entry.Voce) };
                var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
                foreach (string p in pieces) list.Items.Add(p);
                var edit = new TextBox { Dock = DockStyle.Bottom, Multiline = true, Height = 54, ScrollBars = ScrollBars.Vertical };
                list.SelectedIndexChanged += (s, e) => { if (list.SelectedItem != null) edit.Text = (string)list.SelectedItem; };
                list.DoubleClick += (s, e) => { if (list.SelectedItem != null) dlg.DialogResult = DialogResult.OK; };
                // proposta: il pezzo più simile
                string plain = NoteEntry.RxMark.Replace(entry.Text ?? "", "$1");
                int best = 0, bestScore = int.MaxValue;
                for (int i = 0; i < pieces.Count; i++)
                {
                    int d = Math.Abs(pieces[i].Length - plain.Length) + (pieces[i].IndexOf(plain.Length > 12 ? plain.Substring(0, 12) : plain, StringComparison.Ordinal) >= 0 ? 0 : 1000);
                    if (d < bestScore) { bestScore = d; best = i; }
                }
                list.SelectedIndex = best;
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
                var ok = new RoundButton { Text = L.T("Collega"), AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new RoundButton { Text = L.T("Annulla"), AutoSize = true, DialogResult = DialogResult.Cancel };
                bar.Controls.Add(cancel); bar.Controls.Add(ok);
                dlg.Controls.Add(list); dlg.Controls.Add(edit); dlg.Controls.Add(help); dlg.Controls.Add(bar);
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                UiTheme.Apply(dlg, ok);
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string chosen = edit.Text.Trim().Replace("\r\n", " ").Replace("\n", " ");
                if (chosen.Length == 0) return;
                _notes.AdoptEdited(new ChecklistNotes.EditedInExcel { Entry = entry, Voce = entry.Voce, Old = entry.Text, New = chosen, Row = item.Row }, _xlsx);
                Commit();
                _select = new List<NoteEntry> { entry };
                FillList();
                _status.Text = L.F("Annotazione collegata al testo dell'Excel della voce {0}.", entry.Voce);
            }
        }

        private bool _askingEdits;
        private readonly HashSet<string> _askedEdits = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Testi delle annotazioni corretti a mano nell'Excel (una lettera, una parola): il plugin non li trova più uguali
        /// ma trova un pezzo molto simile nella cella e chiede se è la stessa annotazione; se sì, prende il testo
        /// dell'Excel (e riconosce di nuovo il suo blocco). Le risposte «no» non si richiedono finché la finestra è aperta.
        /// </summary>
        private void AskEditedInExcel()
        {
            if (_askingEdits || _notes == null || _xlsx == null || IsDisposed) return;
            List<ChecklistNotes.EditedInExcel> found;
            try { found = _notes.FindEditedInExcel(_xlsx); }
            catch (Exception ex) { Log.Error("Testi corretti nell'Excel", ex); return; }
            found = found.Where(f => !_askedEdits.Contains(f.Entry.Order + "|" + f.New)).ToList();
            if (found.Count == 0) return;
            _askingEdits = true;
            try
            {
                foreach (var f in found) _askedEdits.Add(f.Entry.Order + "|" + f.New);
                using (var dlg = new MpForm { Text = L.T("ModelProof – Testi corretti nell'Excel"), StartPosition = FormStartPosition.CenterParent,
                    Size = new Size(900, 380), MinimumSize = new Size(560, 240), MinimizeBox = false, ShowInTaskbar = false })
                {
                    var help = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 10, 10, 6), MaximumSize = new Size(860, 0),
                        Text = L.T("Nella checklist alcuni testi scritti dal plugin sono stati modificati a mano e non coincidono più con le annotazioni. Questi pezzi dell'Excel si somigliano molto: sono le stesse annotazioni? Spuntate = il plugin prende il testo dell'Excel.") };
                    var list = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, ShowItemToolTips = true };
                    list.Columns.Add(L.T("Voce"), 55);
                    list.Columns.Add(L.T("Testo del plugin"), 390);
                    list.Columns.Add(L.T("Testo nell'Excel"), 390);
                    foreach (var f in found)
                        list.Items.Add(new ListViewItem(new[] { f.Voce, f.Old, f.New }) { Checked = true, Tag = f, ToolTipText = f.Old + "\n→\n" + f.New });
                    var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
                    var yes = new RoundButton { Text = L.T("Sì, sono le stesse"), AutoSize = true, DialogResult = DialogResult.OK };
                    var no = new RoundButton { Text = L.T("No"), AutoSize = true, DialogResult = DialogResult.Cancel };
                    bar.Controls.Add(no); bar.Controls.Add(yes);
                    dlg.Controls.Add(list); dlg.Controls.Add(help); dlg.Controls.Add(bar);
                    dlg.AcceptButton = yes; dlg.CancelButton = no;
                    UiTheme.Apply(dlg, yes);
                    if (dlg.ShowDialog(this) != DialogResult.OK) { _status.Text = L.T("Testi dell'Excel lasciati come sono: le annotazioni non cambiano."); return; }
                    int n = 0;
                    foreach (ListViewItem it in list.Items)
                        if (it.Checked) { _notes.AdoptEdited((ChecklistNotes.EditedInExcel)it.Tag, _xlsx); n++; }
                    if (n == 0) return;
                    Commit();
                    FillList();
                    _status.Text = L.F("{0} annotazioni aggiornate con il testo dell'Excel.", n);
                }
            }
            finally { _askingEdits = false; }
        }

        // ------------------------------------------------------------------ annulla (Ctrl+Z)

        private readonly List<string> _undo = new List<string>();   // stati precedenti, il più recente in fondo
        private string _saved;                                       // stato dopo l'ultima modifica salvata

        /// <summary>Salva le annotazioni; con «undoStep» lo stato di prima si può riprendere con Ctrl+Z.</summary>
        private void Commit(bool undoStep = true)
        {
            _themeChosen = false;   // dopo un'aggiunta il tema rimasto non vale più per le prossime righe trascinate
            if (_notes == null) return;
            if (undoStep && _saved != null)
            {
                _undo.Add(_saved);
                if (_undo.Count > 30) _undo.RemoveAt(0);
            }
            bool merged = MergeFromOther();
            _notes.Save();
            MarkSynced();
            _saved = _notes.Snapshot();
            if (merged) { FillList(); _status.Text = L.T("Unite le annotazioni salvate da un'altra finestra di Revit sulla stessa checklist."); }
        }

        // ------------------------------------------------------------------ due finestre sulla stessa checklist

        private string _syncPath, _syncBase;     // checklist e annotazioni com'erano all'ultima lettura o salvataggio
        private DateTime _syncStamp;             // data del salvataggio su disco a quel momento

        private void MarkSynced()
        {
            if (_notes == null) return;
            _syncPath = _notes.ChecklistPath;
            _syncBase = _notes.Snapshot();
            _syncStamp = ChecklistNotes.SavedUtc(_notes.ChecklistPath);
        }

        /// <summary>
        /// Un'altra finestra (un'altra sessione di Revit) ha salvato le annotazioni di questa checklist dopo di noi: si
        /// uniscono le sue con le modifiche fatte qui, invece di sovrascriverle. true se si è unito qualcosa.
        /// </summary>
        private bool MergeFromOther()
        {
            if (_notes == null) return false;
            if (_syncPath == null || !string.Equals(_syncPath, _notes.ChecklistPath, StringComparison.OrdinalIgnoreCase)) { MarkSynced(); return false; }
            DateTime disk = ChecklistNotes.SavedUtc(_notes.ChecklistPath);
            if (disk <= _syncStamp) return false;
            try
            {
                ChecklistNotes other = ChecklistNotes.Load(_notes.ChecklistPath);
                _notes = ChecklistNotes.Merge(_syncBase, _notes, other);
                Log.Write("Annotazioni checklist", "unite con quelle salvate da un'altra finestra: " + _notes.Entries.Count + " annotazioni");
                return true;
            }
            catch (Exception ex) { Log.Error("Annotazioni checklist", ex); return false; }
        }

        /// <summary>Finestra di nuovo attiva: se un'altra sessione ha salvato nel frattempo, si riprendono le sue annotazioni.</summary>
        private void SyncOnActivate()
        {
            if (_notes == null || _editing != null) return;
            if (!MergeFromOther()) return;
            _notes.Save();
            MarkSynced();
            ResetUndo();
            FillList();
            _status.Text = L.T("Annotazioni aggiornate: un'altra finestra di Revit ha salvato sulla stessa checklist.");
        }

        private void ResetUndo()
        {
            _undo.Clear();
            _saved = _notes != null ? _notes.Snapshot() : null;
            MarkSynced();   // annotazioni appena lette o salvate: base per l'unione con un'altra finestra
        }

        /// <summary>Riporta le annotazioni a com'erano prima dell'ultima modifica (fino a 30 passi, non oltre l'ultima scrittura).</summary>
        private void UndoLast()
        {
            if (_notes == null || _undo.Count == 0) { _status.Text = L.T("Niente da annullare (dopo «Scrivi nella checklist» non si torna indietro)."); return; }
            string state = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            _notes = ChecklistNotes.FromSnapshot(state, _notes.ChecklistPath);
            _notes.Save();
            _saved = state;
            VoceChanged();
            _status.Text = L.F("Annullata l'ultima modifica ({0} passi ancora annullabili).", _undo.Count);
        }

        // ------------------------------------------------------------------ temi salvati

        private void SaveTheme()
        {
            string voce = CurrentVoce, theme = _theme.Text.Trim();
            if (voce == null) return;
            if (theme.Length == 0) { _status.Text = L.T("Scrivi prima il tema da salvare."); return; }
            List<SavedTheme> all = ChecklistNotes.LoadThemes();
            all.RemoveAll(t => t.Voce == voce && string.Equals(t.Theme, theme, StringComparison.CurrentCultureIgnoreCase));
            all.Add(new SavedTheme { Voce = voce, Theme = theme, Note = (int)_note.Value });
            ChecklistNotes.SaveThemes(all);
            VoceChanged();
            _theme.Text = theme;
            _status.Text = L.F("Tema salvato per la voce {0}: «{1}».", voce, theme);
        }

        /// <summary>
        /// Cambia il testo (e la nota) di un tema salvato della voce; se le annotazioni della voce lo usano, si chiede se
        /// cambiarlo anche lì (tornano «da scrivere» e nell'Excel si corregge al suo posto).
        /// </summary>
        private void EditSavedTheme()
        {
            string voce = CurrentVoce, theme = _theme.Text.Trim();
            if (voce == null || theme.Length == 0) { _status.Text = L.T("Scegli prima nel campo il tema salvato da modificare."); return; }
            List<SavedTheme> all = ChecklistNotes.LoadThemes();
            SavedTheme st = all.FirstOrDefault(t => t.Voce == voce && string.Equals(t.Theme, theme, StringComparison.CurrentCultureIgnoreCase));
            if (st == null) { _status.Text = L.T("Questo tema non è tra quelli salvati (può venire dal file delle regole o da annotazioni della voce)."); return; }
            string now = Prompt(L.F("Nuovo testo del tema «{0}»", theme), theme, false);
            if (now == null) return;
            now = now.Trim();
            if (now.Length == 0 || now == theme) return;
            st.Theme = now;
            st.Note = (int)_note.Value > 0 ? (int)_note.Value : st.Note;
            ChecklistNotes.SaveThemes(all);
            var users = _notes != null ? _notes.Entries.Where(x => x.Voce == voce && string.Equals(x.Theme, theme, StringComparison.CurrentCultureIgnoreCase)).ToList() : new List<NoteEntry>();
            if (users.Count > 0 && MessageBox.Show(this, L.F("{0} annotazioni della voce usano «{1}». Cambio il tema anche lì?", users.Count, theme), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                foreach (NoteEntry x in users)
                {
                    if (x.Written) _notes.ForgetWritten(x);   // il vecchio testo si toglie dalla cella, quello nuovo si riscrive
                    x.Theme = now;
                    x.Written = false;
                }
                Commit();
                FillList();
            }
            VoceChanged();
            _theme.Text = now;
            _status.Text = L.F("Tema salvato cambiato: «{0}» → «{1}».", theme, now);
        }

        private void RemoveSavedTheme()
        {
            string voce = CurrentVoce, theme = _theme.Text.Trim();
            if (voce == null || theme.Length == 0) return;
            List<SavedTheme> all = ChecklistNotes.LoadThemes();
            int n = all.RemoveAll(t => t.Voce == voce && string.Equals(t.Theme, theme, StringComparison.CurrentCultureIgnoreCase));
            if (n == 0) { _status.Text = L.T("Questo tema non è tra quelli salvati (può venire dal file delle regole o da annotazioni della voce)."); return; }
            ChecklistNotes.SaveThemes(all);
            VoceChanged();
            _status.Text = L.F("Tema tolto dai salvati: «{0}».", theme);
        }

        // ------------------------------------------------------------------ riscrittura e dati salvati

        /// <summary>Alla prossima scrittura le annotazioni della voce tornano nelle celle indicate (anteprima in blu a destra).</summary>
        private void Rewrite(string voce, params string[] cols)
        {
            if (_notes == null) return;
            if (!_notes.Entries.Any(e => e.Voce == voce)) { _status.Text = L.T("Questa voce non ha annotazioni del plugin da riscrivere."); return; }
            _notes.Rewrite(voce, cols);
            Commit();
            FillList();
            _status.Text = L.T("Pronta da riscrivere: controlla a destra (in blu) e poi «Scrivi nella checklist».");
        }

        private void RewriteAll()
        {
            if (_notes == null || _notes.Entries.Count == 0) return;
            string msg = L.T("Rimetto nella checklist tutte le annotazioni del plugin, anche quelle già scritte?\n\nSi aggiungono dopo il testo che c'è nelle celle: utile con un Excel nuovo o con celle svuotate. Prima di scrivere le vedi in blu a destra.");
            if (MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _notes.RewriteAll();
            Commit();
            FillList();
            _status.Text = L.T("Pronta da riscrivere: controlla a destra (in blu) e poi «Scrivi nella checklist».");
        }

        /// <summary>
        /// «Acquisisci dall'Excel…»: i pezzi di testo scritti a mano nei commenti (della voce scelta o di tutte) diventano
        /// annotazioni del plugin, già scritte. Si sceglie quali; file, tema, nota e colore si leggono dalla cella.
        /// </summary>
        private void ImportHandWritten(bool allVoci)
        {
            if (_notes == null || _xlsx == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            string voce = CurrentVoce;
            using (var dlg = new MpForm { Text = L.T("ModelProof – Acquisisci il testo scritto a mano"), StartPosition = FormStartPosition.CenterParent,
                Size = new Size(980, 520), MinimumSize = new Size(600, 320), MinimizeBox = false, ShowInTaskbar = false })
            {
                var help = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 10, 10, 6), MaximumSize = new Size(940, 0),
                    Text = L.T("Pezzi di testo dei commenti che non sono annotazioni del plugin, divisi come le annotazioni (file, tema, testo, nota). Quelli spuntati diventano annotazioni già scritte: nell'Excel non cambia niente, ma da ora le gestisce il plugin (modifica, colore, Word, spostamento).") };
                var all = new CheckBox { Text = L.T("Tutte le voci"), AutoSize = true, Checked = allVoci, Dock = DockStyle.Top, Padding = new Padding(10, 0, 0, 4) };
                var list = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, ShowItemToolTips = true };
                list.Columns.Add(L.T("Voce"), 55); list.Columns.Add(L.T("File"), 80); list.Columns.Add(L.T("Tema"), 220);
                list.Columns.Add(L.T("Testo"), 520); list.Columns.Add(L.T("Nota"), 45);
                List<ChecklistNotes.HandPart> parts = null;
                Action fill = () =>
                {
                    var items = _xlsx.Items.Where(i => all.Checked || i.Id == voce).ToList();
                    try { parts = _notes.HandWritten(_xlsx, items); }
                    catch (Exception ex) { Log.Error("Acquisisci dall'Excel", ex); parts = new List<ChecklistNotes.HandPart>(); }
                    list.BeginUpdate();
                    list.Items.Clear();
                    foreach (var p in parts)
                    {
                        var it = new ListViewItem(p.Voce) { Checked = true, Tag = p, ToolTipText = p.Text };
                        it.SubItems.Add(p.File); it.SubItems.Add(p.Theme); it.SubItems.Add(p.Text);
                        it.SubItems.Add(p.Note > 0 ? p.Note.ToString(CultureInfo.InvariantCulture) : "");
                        if (p.Color.Length == 6) it.ForeColor = ChecklistColor(p.Color);
                        list.Items.Add(it);
                    }
                    list.EndUpdate();
                    help.ForeColor = parts.Count == 0 ? UiTheme.Muted : UiTheme.Ink;
                    if (parts.Count == 0) dlg.Text = L.T("ModelProof – Acquisisci il testo scritto a mano") + " – " + L.T("niente da acquisire");
                };
                all.CheckedChanged += (s, e) => fill();
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
                var ok = new RoundButton { Text = L.T("Acquisisci"), AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new RoundButton { Text = L.T("Annulla"), AutoSize = true, DialogResult = DialogResult.Cancel };
                var none = new RoundButton { Text = L.T("Nessuno"), AutoSize = true };
                none.Click += (s, e) => { foreach (ListViewItem it in list.Items) it.Checked = false; };
                var every = new RoundButton { Text = L.T("Tutti"), AutoSize = true };
                every.Click += (s, e) => { foreach (ListViewItem it in list.Items) it.Checked = true; };
                bar.Controls.Add(cancel); bar.Controls.Add(ok); bar.Controls.Add(none); bar.Controls.Add(every);
                dlg.Controls.Add(list); dlg.Controls.Add(all); dlg.Controls.Add(help); dlg.Controls.Add(bar);
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                UiTheme.Apply(dlg, ok);
                fill();
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var chosen = list.Items.Cast<ListViewItem>().Where(it => it.Checked).Select(it => (ChecklistNotes.HandPart)it.Tag).ToList();
                // quelli non spuntati restano a mano: non si propongono più da soli
                if (_notes.HandIgnored == null) _notes.HandIgnored = new List<string>();
                foreach (ListViewItem it in list.Items)
                    if (!it.Checked) { string k = HandKey((ChecklistNotes.HandPart)it.Tag); if (!_notes.HandIgnored.Contains(k)) _notes.HandIgnored.Add(k); }
                if (chosen.Count == 0) { Commit(); return; }
                List<NoteEntry> added = _notes.AdoptHandWritten(chosen);
                Commit();
                _select = added.Where(e => e.Voce == CurrentVoce).ToList();
                FillList();
                RenderSheet();
                _status.Text = L.F("Acquisite {0} annotazioni dal testo scritto a mano (già scritte: nell'Excel non cambia niente).", added.Count);
            }
        }

        /// <summary>«Verifica note»: elenco dei problemi di coerenza delle note; doppio clic porta alla voce.</summary>
        private void CheckNotesCoherence()
        {
            if (_notes == null || _xlsx == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            List<ChecklistNotes.NoteIssue> issues;
            int unreadable;
            try { issues = _notes.CheckNotes(_xlsx, out unreadable); }
            catch (Exception ex) { Log.Error("Verifica note", ex); _status.Text = L.T("Verifica delle note non riuscita (vedi registro)."); return; }
            string extra = unreadable > 0 ? " " + L.F("In {0} voci ci sono note che le annotazioni del plugin non richiamano: forse da numeri scritti a mano, che con l'Excel aperto non si leggono (salva l'Excel e «Ricarica» per verificarle).", unreadable) : "";
            if (issues.Count == 0) { _status.Text = L.T("Note coerenti: nessun problema trovato.") + extra; return; }
            using (var dlg = new MpForm { Text = L.F("ModelProof – Verifica note ({0})", issues.Count), StartPosition = FormStartPosition.CenterParent,
                Size = new Size(820, 420), MinimumSize = new Size(500, 260), MinimizeBox = false, ShowInTaskbar = false })
            {
                var help = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 10, 10, 6), MaximumSize = new Size(780, 0),
                    Text = L.T("Doppio clic su una riga per andare alla voce. Sono contate anche le annotazioni del plugin non ancora scritte.") + extra };
                var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true };
                list.Columns.Add(L.T("Voce"), 60); list.Columns.Add(L.T("Nota"), 45); list.Columns.Add(L.T("Problema"), 660);
                foreach (var i in issues)
                {
                    var it = new ListViewItem(i.Voce) { Tag = i.Voce, ToolTipText = i.Text };
                    it.SubItems.Add(i.Number > 0 ? i.Number.ToString(CultureInfo.InvariantCulture) : "");
                    it.SubItems.Add(i.Text);
                    list.Items.Add(it);
                }
                list.DoubleClick += (s, e) =>
                {
                    if (list.SelectedItems.Count == 0) return;
                    PickVoce((string)list.SelectedItems[0].Tag);
                };
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
                var close = new RoundButton { Text = L.T("Chiudi"), AutoSize = true, DialogResult = DialogResult.Cancel };
                bar.Controls.Add(close);
                dlg.Controls.Add(list); dlg.Controls.Add(help); dlg.Controls.Add(bar);
                dlg.CancelButton = close;
                UiTheme.Apply(dlg, close);
                dlg.ShowDialog(this);
            }
        }

        private void ManageSaved()
        {
            using (var f = new NotesManagerForm())
            {
                f.ShowDialog(this);
                if (!f.Changed || _notes == null) return;
            }
            string path = _notes.ChecklistPath;
            _notes = ChecklistNotes.Load(path);
            ResetUndo();
            VoceChanged();
        }

        // ------------------------------------------------------------------ copie di sicurezza

        private void ChooseBackupDir()
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            using (var d = new FolderBrowserDialog { Description = L.T("Cartella delle copie di sicurezza di questa checklist"), ShowNewFolderButton = true })
            {
                d.SelectedPath = _notes.BackupDir.Length > 0 ? _notes.BackupDir : Path.GetDirectoryName(_notes.ChecklistPath);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                _notes.BackupDir = d.SelectedPath;
            }
            _notes.Save();
            _status.Text = L.F("Copie di sicurezza in {0}.", _notes.BackupDir);
        }

        // ------------------------------------------------------------------ Word dell'utente

        /// <summary>Annotazioni selezionate nell'elenco → Word aperto, dove c'è il cursore.</summary>
        private void InsertAtCursor()
        {
            try { InsertAtCursorCore(); } finally { Com.Release(); }
        }

        private void InsertAtCursorCore()
        {
            var sel = SelectedEntries();
            if (sel.Count == 0) { _status.Text = L.T("Seleziona nell'elenco le annotazioni da inserire."); return; }
            try
            {
                bool saved;
                if (!WordLive.InsertAtCursor(sel, _notes.BackupDir, out saved)) { _status.Text = L.T("Word non è aperto (o non ha documenti aperti)."); return; }
                foreach (NoteEntry e in sel) { e.ToWord = true; e.InWord = true; e.ReplaceInWord = false; e.WordText = DocxReport.EntryText(e); }   // la scrittura in ordine non le ripete
                Commit();
                FillList();
                _status.Text = saved ? L.F("{0} annotazioni inserite nel Word al cursore e salvato (Ctrl+Z in Word per toglierle).", sel.Count)
                    : L.F("{0} annotazioni inserite nel Word al cursore (Ctrl+Z in Word per toglierle).", sel.Count);
            }
            catch (Exception ex)
            {
                if (Com.IsBusy(ex) || ex is OfficeBusyException) { _status.Text = L.T("Word è occupato (una finestra aperta in Word?): chiudila e riprova."); return; }
                Log.Error("Word al cursore", ex);
                _status.Text = L.F("Word: {0}", ex.InnerException != null ? ex.InnerException.Message : ex.Message);
            }
        }

        /// <summary>Sceglie il Word in cui aggiungere le annotazioni (dalla prima pagina libera); annulla = report creato dal plugin.</summary>
        private void ChooseWord()
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            using (var d = new OpenFileDialog { Filter = "Word (*.docx)|*.docx", Title = L.T("Word in cui aggiungere le annotazioni") })
            {
                if (_notes.WordTarget.Length > 0) { d.InitialDirectory = Path.GetDirectoryName(_notes.WordTarget); d.FileName = Path.GetFileName(_notes.WordTarget); }
                else d.InitialDirectory = Path.GetDirectoryName(_notes.ChecklistPath);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                _notes.SetWordTarget(d.FileName);
            }
            _notes.Save();
            ShowWordTarget();
            FillList();
        }

        private void ShowWordTarget()
        {
            string t = _notes != null && _notes.WordTarget.Length > 0
                ? L.F("Le annotazioni «Invia al Word» si aggiungono a {0}, dalla prima pagina libera, con «Scrivi nella checklist».", _notes.WordTarget)
                : L.T("Nessun Word scelto: con «Scrivi nella checklist» si crea un report Word accanto alla checklist.");
            _wordTip.SetToolTip(_wordFile, t);
            _wordFile.Text = _notes != null && _notes.WordTarget.Length > 0 ? L.T("Word ✓") : L.T("Word…");   // il nome del file nel suggerimento
        }

        // ------------------------------------------------------------------ scrittura

        private void Write()
        {
            try { WriteCore(); } finally { Com.Release(); }
        }

        private void WriteCore()
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            // annotazioni per il Word senza immagine: nel Word non hanno senso da sole
            _notes.SkipWithoutImage = false;
            List<NoteEntry> noImage = _notes.ForWordWithoutImage();
            if (noImage.Count > 0)
            {
                string voci = string.Join(", ", noImage.Select(e => e.Voce).Distinct().Take(8));
                int choice = Choice(L.F("{0} annotazioni per il Word non hanno ancora l'immagine (voci {1}).", noImage.Count, voci) + "\n\n" +
                    L.T("Nel Word andrebbero solo come testo. Cosa vuoi fare?"),
                    L.T("📷 Prima le immagini"), L.T("Scrivi, nel Word solo quelle con immagine"), L.T("Annulla"));
                if (choice == 0)
                {
                    // alla prima senza immagine: voce, annotazione selezionata, «📷 Cattura ora» acceso
                    NoteEntry first = noImage.OrderBy(e => _items.FindIndex(i => i.Id == e.Voce)).ThenBy(e => e.Order).First();
                    ChecklistItem it = _items.FirstOrDefault(i => i.Id == first.Voce);
                    _select = new List<NoteEntry> { first };
                    if (it != null && CurrentVoce != it.Id) _voce.SelectedItem = it; else FillList();
                    _status.Text = L.T("Sistema la vista in Revit e premi «📷 Cattura ora»; poi di nuovo «Scrivi».");
                    return;
                }
                if (choice != 1) return;
                _notes.SkipWithoutImage = true;   // restano per il Word: ci vanno quando avranno l'immagine
            }
            try
            {
                ChecklistXlsx x = ChecklistXlsx.Read(_notes.ChecklistPath);
                // aperto in Excel: si legge e si scrive lì (l'utente salva); altrimenti nel file
                ExcelLive.ClearRichCache();   // colori cambiati a mano nell'Excel: si rileggono
                bool live = ExcelLive.FillLive(x);
                // annotazioni scritte che nell'Excel non ci sono più (es. file rimesso da una copia): si chiede se rimetterle,
                // solo quelle (le altre ci sono già: niente doppioni)
                if (!AskMissing(x, true)) return;
                // correzioni fatte a mano nell'Excel sul testo del plugin (es. un errore di battitura): si dice prima di scrivere
                try
                {
                    var fixes = new List<ChecklistNotes.HandFix>();
                    _notes.HandWritten(x, x.Items, fixes);
                    if (!OfferFixes(fixes)) return;
                }
                catch (Exception ex) { Log.Error("Correzioni a mano", ex); }
                // annotazioni colorate (es. rosse = provvisorie) che nell'Excel risultano normali: lo ha fatto l'utente o
                // è rimasta a metà una scrittura? si chiede, invece di togliere il colore da soli
                _notes.ApprovedUncolor = new HashSet<NoteEntry>();
                List<NoteEntry> uncolored = new List<NoteEntry>();
                try { uncolored = _notes.UncolorCandidates(x); }
                catch (Exception ex) { Log.Error("Colori nell'Excel", ex); }
                if (uncolored.Count > 0)
                {
                    string list = string.Join("\n", uncolored.Take(6).Select(e =>
                    {
                        string t = NoteEntry.RxMark.Replace((e.Text ?? "").TrimEnd(';', ' '), "$1");
                        return "• " + e.Voce + "  " + (t.Length > 70 ? t.Substring(0, 70) + "…" : t);
                    })) + (uncolored.Count > 6 ? "\n" + L.F("… e altre {0}", uncolored.Count - 6) : "");
                    int c = Choice(L.F("{0} annotazioni colorate (es. rosse = provvisorie) nell'Excel risultano di colore normale:", uncolored.Count) + "\n\n" + list + "\n\n" +
                        L.T("Il colore l'hai tolto tu (sono definitive)? Se no, può essere una scrittura precedente non finita: lo rimetto."),
                        L.T("No, rimetti il colore"), L.T("Sì, l'ho tolto io"), L.T("Annulla"));
                    if (c < 0 || c == 2) return;
                    if (c == 1) foreach (NoteEntry e in uncolored) _notes.ApprovedUncolor.Add(e);
                }
                // note già nella cella delle note con lo stesso numero ma un testo diverso: si chiede se sostituirle
                _notes.ApprovedNoteReplace = new HashSet<string>();
                List<ChecklistNotes.NoteConflict> conflicts = new List<ChecklistNotes.NoteConflict>();
                try { conflicts = _notes.NoteConflicts(x); }
                catch (Exception ex) { Log.Error("Note nell'Excel", ex); }
                if (conflicts.Count > 0)
                {
                    Func<string, string> cut = t => t.Length > 90 ? t.Substring(0, 90) + "…" : t;
                    string list = string.Join("\n\n", conflicts.Take(5).Select(k =>
                        L.F("Voce {0}, nota {1}", k.Voce, k.Number) + "\n   " + L.T("nell'Excel:") + " " + cut(k.InCell) + "\n   " + L.T("nel plugin:") + " " + cut(k.Ours)))
                        + (conflicts.Count > 5 ? "\n\n" + L.F("… e altre {0}", conflicts.Count - 5) : "");
                    int c = Choice(L.F("{0} note sono già nell'Excel con lo stesso numero ma un testo diverso:", conflicts.Count) + "\n\n" + list + "\n\n" +
                        L.T("Le sostituisco con il testo del plugin (al loro posto nella cella)?"),
                        L.T("Sostituisci"), L.T("Lascia quelle dell'Excel"), L.T("Annulla"));
                    if (c < 0 || c == 2) return;
                    if (c == 0) foreach (var k in conflicts) _notes.ApprovedNoteReplace.Add(k.Voce + "|" + k.Number.ToString(CultureInfo.InvariantCulture));
                }
                int voci;
                string problems = _notes.WriteTo(x, out voci);
                string backup;
                x.BackupDir = _notes.BackupDir;
                string manualCopy = null;
                if (live)
                {
                    backup = x.Backup();
                    // modifiche fatte a mano nell'Excel dopo l'ultima scrittura del plugin (salvate o no): un'altra copia,
                    // dell'Excel com'è ora, che non si cancella da sola
                    try
                    {
                        bool unsaved;
                        string target = ChecklistXlsx.TaggedBackupName(_notes.ChecklistPath, _notes.BackupDir, "_a_mano");
                        DateTime fileTime = File.GetLastWriteTime(_notes.ChecklistPath);
                        bool savedByHand = _notes.ExcelWritten > DateTime.MinValue && fileTime > _notes.ExcelWritten.AddSeconds(5);
                        // si guarda prima se ci sono modifiche non salvate, senza copiare
                        object wb = ExcelLive.Workbook(x.Path);
                        bool dirty = wb != null && !true.Equals(Com.Get(wb, "Saved"));
                        if (dirty || savedByHand) manualCopy = ExcelLive.CopyLive(x, target, out unsaved);
                    }
                    catch (OfficeBusyException) { throw; }
                    catch (Exception ex) { Log.Error("Copia delle modifiche a mano", ex); }
                    ExcelLive.Apply(x);
                }
                else backup = x.Save();
                try { _notes.ExcelWritten = File.GetLastWriteTime(_notes.ChecklistPath); } catch (Exception) { }
                try { _xlsx = ChecklistXlsx.Read(_notes.ChecklistPath); } catch (Exception ex) { Log.Error("Checklist", ex); }
                string word = null, wordError = null;
                try { word = _notes.WriteWord(_items); }
                catch (OfficeBusyException ex) { wordError = ex.Message; }
                catch (FileNotFoundException ex) { Log.Error("Report Word", ex); wordError = ex.Message; }
                catch (IOException ex) { Log.Error("Report Word", ex); wordError = L.T("Il Word è aperto: chiudilo e riprova."); }
                catch (Exception ex) when (ex is InvalidDataException || ex is System.Xml.XmlException) { Log.Error("Report Word", ex); wordError = L.T("Il Word scelto non si riesce a leggere: è un .docx valido?"); }
                catch (Exception ex) { Log.Error("Report Word", ex); wordError = L.F("Word: {0}", ex.Message); }
                _notes.Save();
                _notes.UpdateSidecar();   // copia delle annotazioni accanto all'Excel
                ResetUndo();   // dopo la scrittura nei file non si torna indietro con Ctrl+Z
                Log.Write("Checklist", L.F("scritte {0} voci in {1} (copia di sicurezza: {2})", voci, Path.GetFileName(_notes.ChecklistPath), backup));
                if (manualCopy != null) Log.Write("Checklist", "copia delle modifiche a mano: " + manualCopy);
                _status.Text = (live ? L.F("Scritte e salvate {0} voci nell'Excel aperto. Copia del file com'era in {1}.", voci, Path.GetDirectoryName(backup))
                                     : L.F("Scritte {0} voci. Copia del file precedente in {1}.", voci, Path.GetDirectoryName(backup))) +
                    (word != null ? " " + (_notes.WordOpened ? L.F("Word aperto e aggiornato ({0}), salvato.", Path.GetFileName(word)) : _notes.WordWasOpen ? L.F("Word aperto aggiornato e salvato ({0}).", Path.GetFileName(word)) : L.F("Report Word: {0}", Path.GetFileName(word))) : "") +
                    (wordError != null ? " " + wordError : "") + (problems.Length > 0 ? " " + problems.Trim() : "") +
                    (manualCopy != null ? " " + L.F("C'erano modifiche fatte a mano nell'Excel: copia in più, che non si cancella, «{0}».", Path.GetFileName(manualCopy)) : "");
                if (_notes.SkipWithoutImage)
                {
                    int waiting = _notes.ForWordWithoutImage().Count;
                    if (waiting > 0) _status.Text += " " + L.F("{0} annotazioni restano per il Word: ci andranno quando avranno l'immagine.", waiting);
                    _notes.SkipWithoutImage = false;
                }
                FillList();
            }
            catch (OfficeBusyException ex) { DiscardUnsaved(); _status.Text = ex.Message; }
            catch (IOException ex)
            {
                Log.Error("Checklist", ex);
                DiscardUnsaved();
                _status.Text = L.T("Il file è aperto in Excel (o non si può scrivere): chiudilo e riprova.");
            }
            catch (Exception ex)
            {
                Log.Error("Checklist", ex);
                DiscardUnsaved();
                _status.Text = L.F("Errore nella scrittura: {0}", ex.InnerException != null ? ex.InnerException.Message : ex.Message);
            }
        }

        /// <summary>Scrittura non riuscita: le annotazioni tornano come salvate prima (non risultano scritte).</summary>
        private void DiscardUnsaved()
        {
            try { if (_notes != null) _notes = ChecklistNotes.Load(_notes.ChecklistPath); ResetUndo(); FillList(); }
            catch (Exception ex) { Log.Error("Checklist", ex); }
        }
    }

    /// <summary>Riquadro bianco arrotondato con bordo sottile (sezioni) su fondo grigio chiaro.</summary>
    internal sealed class CardPanel : Panel
    {
        public CardPanel() { DoubleBuffered = true; ResizeRedraw = true; }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = RoundPaint.Path(new Rectangle(0, 0, Width - 1, Height - 1), 12))
            {
                using (var b = new SolidBrush(Color.White)) e.Graphics.FillPath(b, path);
                using (var pen = new Pen(UiTheme.Border)) e.Graphics.DrawPath(pen, path);
            }
        }
    }
}

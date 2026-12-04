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
    internal sealed class ChecklistNotesForm : MpForm
    {
        public const string DragFormat = "ModelProof.Issues";

        private static ChecklistNotesForm _instance;
        public static bool IsOpen { get { return _instance != null && !_instance.IsDisposed && _instance.Visible; } }
        public static ProjectConfig Config { get { return _instance != null ? _instance._cfg : null; } }

        private ProjectConfig _cfg;
        private ChecklistNotes _notes;
        private List<ChecklistItem> _items = new List<ChecklistItem>();
        private List<PickedElement> _picked = new List<PickedElement>();
        private List<Issue> _dropped;               // righe trascinate dai risultati (al posto della selezione)
        private string _hostLabel = "";
        private bool _filling;

        private readonly Label _path, _selection, _status;
        private readonly ComboBox _voce, _esito, _theme, _file;
        private readonly CheckBox _toWord;
        private readonly Button _wordFile;
        private readonly ToolTip _wordTip = new ToolTip();
        private readonly NumericUpDown _note;
        private readonly TextBox _free, _preview;
        private readonly ListView _list;
        private readonly SplitContainer _split;
        private readonly RichTextBox _sheet;
        private readonly CheckBox _onlyFilled, _replace;
        private readonly Button _pane;
        private readonly Label _source;
        private ChecklistXlsx _xlsx;                                         // checklist letta (per la vista a destra)
        private readonly List<KeyValuePair<int, string>> _blocks = new List<KeyValuePair<int, string>>();   // inizio testo → voce
        private const int LeftWidth = 620, RightWidth = 560;

        public static void ShowWindow(IntPtr owner, ProjectConfig cfg, string hostLabel, List<PickedElement> picked)
        {
            if (_instance == null || _instance.IsDisposed)
            {
                _instance = new ChecklistNotesForm();
                if (owner != IntPtr.Zero) _instance.Show(new OwnerWindow(owner)); else _instance.Show();
            }
            else if (!_instance.Visible) _instance.Show();
            _instance._cfg = cfg;
            _instance._hostLabel = hostLabel ?? "";
            _instance.VoceChanged();   // temi dal file regole
            if (picked != null) _instance.SetSelection(picked);
            _instance.Activate();
        }

        /// <summary>Selezione cambiata in Revit (dal gestore dell'evento, già tradotta in elementi con file e categoria).</summary>
        public static void OnRevitSelection(List<PickedElement> picked)
        {
            if (!IsOpen) return;
            try { _instance.SetSelection(picked); } catch (Exception ex) { Log.Error("Annotazioni checklist", ex); }
        }

        private ChecklistNotesForm()
        {
            Text = L.T("ModelProof – Annotazioni checklist");
            StartPosition = FormStartPosition.Manual;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(LeftWidth + (Settings.Current.ChecklistPaneHidden ? 0 : RightWidth), 720);
            Location = new Point(wa.Right - Width - 20, wa.Top + 80);
            MinimumSize = new Size(520, 560);
            ShowInTaskbar = false;
            AllowDrop = true;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8) };
            for (int i = 0; i < 9; i++)
                root.RowStyles.Add(i == 6 ? new RowStyle(SizeType.Percent, 60) : i == 7 ? new RowStyle(SizeType.Percent, 40) : new RowStyle(SizeType.AutoSize));

            // checklist
            var r0 = Flow();
            var choose = new Button { Text = L.T("Checklist…"), AutoSize = true };
            choose.Click += (s, e) => ChooseChecklist();
            _path = new Label { AutoSize = true, Margin = new Padding(6, 8, 0, 0), ForeColor = Color.DimGray };
            _pane = new Button { AutoSize = true };
            _pane.Click += (s, e) => TogglePane();
            r0.Controls.Add(choose); r0.Controls.Add(_pane); r0.Controls.Add(_path);
            root.Controls.Add(r0);

            // voce ed esito
            var r1 = Grid(4, 1);
            _voce = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, DropDownWidth = 560 };
            _esito = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
            _esito.Items.AddRange(new object[] { "", "SI", "NO", "PARZIALE", "NA" });
            r1.Controls.Add(Lbl(L.T("Voce"))); r1.Controls.Add(_voce); r1.Controls.Add(Lbl(L.T("Esito"))); r1.Controls.Add(_esito);
            root.Controls.Add(r1);

            // tema, file, nota
            var r2 = Grid(7, 1);
            _theme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, DropDownWidth = 480 };
            _file = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 100 };
            _note = new NumericUpDown { Minimum = 0, Maximum = 30, Width = 44 };
            var notes = new Button { Text = L.T("Note…"), AutoSize = true };
            notes.Click += (s, e) => EditNotes();
            r2.Controls.Add(Lbl(L.T("Tema"))); r2.Controls.Add(_theme); r2.Controls.Add(Lbl(L.T("File"))); r2.Controls.Add(_file);
            r2.Controls.Add(Lbl(L.T("Nota"))); r2.Controls.Add(_note); r2.Controls.Add(notes);
            root.Controls.Add(r2);

            // selezione
            var r3 = Grid(5, 0);
            _selection = new Label { AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(470, 0), Margin = new Padding(0, 6, 6, 0) };
            var addSel = new Button { Text = L.T("Aggiungi selezione"), AutoSize = true };
            addSel.Click += (s, e) => AddSelection();
            _toWord = new CheckBox { Text = L.T("Invia al Word"), AutoSize = true, Margin = new Padding(8, 6, 0, 0) };
            new ToolTip().SetToolTip(_toWord, L.T("Le annotazioni aggiunte vanno anche nel report Word, con l'immagine della vista di Revit come la vedi in quel momento (con la selezione evidenziata). Il Word si crea con «Scrivi nella checklist»."));
            _toWord.Checked = Settings.Current.ChecklistToWord;
            _toWord.CheckedChanged += (s, e) => { Settings.Current.ChecklistToWord = _toWord.Checked; Settings.Current.Save(); };
            _wordFile = new Button { Text = L.T("Word…"), AutoSize = true, Margin = new Padding(4, 2, 0, 0) };
            _wordFile.Click += (s, e) => ChooseWord();
            var atCursor = new Button { Text = L.T("Al cursore"), AutoSize = true, Margin = new Padding(4, 2, 0, 0) };
            new ToolTip().SetToolTip(atCursor, L.T("Inserisce le annotazioni selezionate nell'elenco dove hai il cursore nel Word aperto (con l'immagine, se c'è). Ctrl+Z in Word le toglie."));
            atCursor.Click += (s, e) => InsertAtCursor();
            r3.Controls.Add(_selection); r3.Controls.Add(addSel); r3.Controls.Add(_toWord); r3.Controls.Add(_wordFile); r3.Controls.Add(atCursor);
            root.Controls.Add(r3);

            // testo libero
            var r4 = Grid(1, 0);
            _free = new TextBox { Multiline = true, Height = 46, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
            r4.Controls.Add(_free);
            root.Controls.Add(r4);
            var r5 = Flow();
            var insertSel = new Button { Text = L.T("Inserisci selezione nel testo"), AutoSize = true };
            insertSel.Click += (s, e) => InsertSelection();
            var addText = new Button { Text = L.T("Aggiungi testo"), AutoSize = true };
            addText.Click += (s, e) => AddText();
            r5.Controls.Add(addText); r5.Controls.Add(insertSel);
            root.Controls.Add(r5);

            // annotazioni della voce
            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, AllowDrop = true };
            _list.Columns.Add(L.T("File"), 80);
            _list.Columns.Add(L.T("Tema"), 170);
            _list.Columns.Add(L.T("Testo"), 260);
            _list.Columns.Add(L.T("Nota"), 40);
            _list.Columns.Add(L.T("Scritta"), 50);
            _list.Columns.Add(L.T("Word"), 50);
            _list.DoubleClick += (s, e) => EditText();
            var menu = new ContextMenuStrip();
            menu.Items.Add(L.T("Modifica testo"), null, (s, e) => EditText());
            menu.Items.Add(L.T("Sposta nel tema scelto sopra"), null, (s, e) => ForSelected(x => x.Theme = _theme.Text.Trim()));
            menu.Items.Add(L.T("Togli dal tema (frase singola)"), null, (s, e) => ForSelected(x => x.Theme = ""));
            menu.Items.Add(L.T("Imposta la nota scelta sopra"), null, (s, e) => ForSelected(x => x.Note = (int)_note.Value));
            menu.Items.Add(L.T("Imposta il file scelto sopra"), null, (s, e) => ForSelected(x => x.File = _file.Text.Trim()));
            menu.Items.Add(L.T("Invia al Word (senza nuova immagine)"), null, (s, e) => ForSelected(x => x.ToWord = true));
            menu.Items.Add(L.T("Togli dal Word"), null, (s, e) => ForSelected(x => x.ToWord = false));
            menu.Items.Add(L.T("Inserisci nel Word al cursore"), null, (s, e) => InsertAtCursor());
            menu.Items.Add(L.T("Nuova immagine della vista"), null, (s, e) =>
            {
                var sel = SelectedEntries();
                if (sel.Count == 0) return;
                bool old = _toWord.Checked;
                _toWord.Checked = true;
                ToWord(sel);
                _toWord.Checked = old;
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Sposta su"), null, (s, e) => Move(-1));
            menu.Items.Add(L.T("Sposta giù"), null, (s, e) => Move(1));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Elimina"), null, (s, e) => ForSelected(null));
            _list.ContextMenuStrip = menu;
            _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) ForSelected(null); };
            root.Controls.Add(_list);

            _preview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window };
            root.Controls.Add(_preview);

            var r8 = Flow();
            var write = new Button { Text = L.T("Scrivi nella checklist"), AutoSize = true };
            write.Click += (s, e) => Write();
            var open = new Button { Text = L.T("Apri checklist"), AutoSize = true };
            open.Click += (s, e) => { try { if (_notes != null && File.Exists(_notes.ChecklistPath)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_notes.ChecklistPath) { UseShellExecute = true }); } catch (Exception ex) { Log.Error("Apri checklist", ex); } };
            _status = new Label { AutoSize = true, Margin = new Padding(6, 8, 0, 0), ForeColor = Color.DimGray, MaximumSize = new Size(380, 0) };
            var copies = new Button { Text = L.T("Copie di sicurezza ▾"), AutoSize = true };
            new ToolTip().SetToolTip(copies, L.T("Copie di Excel e Word fatte prima di ogni scrittura (data e ora nel nome): apri la cartella o scegline un'altra per questa checklist."));
            var copiesMenu = new ContextMenuStrip();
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
            copiesMenu.Items.Add(L.T("Usa la cartella del plugin"), null, (s, e) =>
            {
                if (_notes == null) return;
                _notes.BackupDir = "";
                _notes.Save();
                _status.Text = L.F("Copie di sicurezza in {0}.", ChecklistXlsx.BackupFolder);
            });
            copies.Click += (s, e) => copiesMenu.Show(copies, new Point(0, copies.Height));
            r8.Controls.Add(write); r8.Controls.Add(open); r8.Controls.Add(copies); r8.Controls.Add(_status);
            root.Controls.Add(r8);

            // checklist a destra: cosa c'è nel file e cosa verrà scritto
            _split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, FixedPanel = FixedPanel.Panel1 };
            _split.Panel1.Controls.Add(root);
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(4, 8, 8, 8) };
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var bar = Flow();
            var reload = new Button { Text = L.T("Ricarica"), AutoSize = true };
            reload.Click += (s, e) => ReloadSheet();
            _onlyFilled = new CheckBox { Text = L.T("Solo voci compilate"), AutoSize = true, Margin = new Padding(8, 6, 0, 0) };
            _onlyFilled.CheckedChanged += (s, e) => RenderSheet();
            _replace = new CheckBox { Text = L.T("Sostituisci il contenuto della voce"), AutoSize = true, Margin = new Padding(8, 6, 0, 0) };
            new ToolTip().SetToolTip(_replace, L.T("Alla prossima «Scrivi nella checklist» le celle della voce scelta (commenti e note) diventano solo il testo delle annotazioni: quello che c'è ora si perde (barrato qui sotto). Vale una volta sola."));
            _replace.CheckedChanged += (s, e) =>
            {
                if (_filling || _notes == null || CurrentVoce == null) return;
                _notes.SetReplace(CurrentVoce, _replace.Checked);
                _notes.Save();
                RenderSheet();
            };
            _source = new Label { AutoSize = true, Margin = new Padding(8, 8, 0, 0), ForeColor = Color.DimGray };
            bar.Controls.Add(reload); bar.Controls.Add(_onlyFilled); bar.Controls.Add(_replace); bar.Controls.Add(_source);
            right.Controls.Add(bar);
            _sheet = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BackColor = SystemColors.Window, DetectUrls = false, WordWrap = true, HideSelection = true };
            _sheet.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left && _sheet.SelectionLength == 0) PickVoceAt(_sheet.GetCharIndexFromPosition(e.Location)); };
            right.Controls.Add(_sheet);
            _split.Panel2.Controls.Add(right);
            _split.Panel2Collapsed = Settings.Current.ChecklistPaneHidden;
            Controls.Add(_split);
            Load += (s, e) => { try { if (!_split.Panel2Collapsed) _split.SplitterDistance = LeftWidth; } catch { } };
            UpdatePaneButton();

            _voce.SelectedIndexChanged += (s, e) => { if (!_filling) VoceChanged(); };
            _esito.SelectedIndexChanged += (s, e) =>
            {
                if (_filling || _notes == null || CurrentVoce == null) return;
                _notes.SetOutcome(CurrentVoce, (string)_esito.SelectedItem);
                _notes.Save();
            };
            _theme.SelectedIndexChanged += (s, e) =>
            {
                // tema dal file regole con il suo numero di nota
                var t = _theme.SelectedItem as ThemeOption;
                if (t != null && t.Note > 0) _note.Value = Math.Min(_note.Maximum, t.Note);
            };
            DragEnter += OnDragEnter; DragDrop += OnDragDrop;
            _list.DragEnter += OnDragEnter; _list.DragDrop += OnDragDrop;
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };

            UiTheme.Apply(this, write);
            string last = Settings.Current.ChecklistPath;
            if (!string.IsNullOrEmpty(last) && File.Exists(last)) LoadChecklist(last);
            else _path.Text = L.T("scegli il file Excel della checklist");
            UpdateSelectionLabel();
        }

        private static FlowLayoutPanel Flow() { return new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 2, 0, 2) }; }
        /// <summary>Riga a colonne: «stretch» è la colonna che si allarga con la finestra.</summary>
        private static TableLayoutPanel Grid(int cols, int stretch)
        {
            var t = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = cols, Margin = new Padding(0, 2, 0, 2) };
            for (int i = 0; i < cols; i++) t.ColumnStyles.Add(i == stretch ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
            return t;
        }
        private static Label Lbl(string t) { return new Label { Text = t, AutoSize = true, Margin = new Padding(0, 7, 4, 0) }; }

        private sealed class ThemeOption
        {
            public string Text; public int Note;
            public override string ToString() { return Text; }
        }

        private string CurrentVoce { get { var i = _voce.SelectedItem as ChecklistItem; return i != null ? i.Id : null; } }

        // ------------------------------------------------------------------ checklist

        private void ChooseChecklist()
        {
            using (var d = new OpenFileDialog { Filter = L.T("Excel") + " (*.xlsx)|*.xlsx", Title = L.T("Checklist da compilare") })
            {
                if (_notes != null && File.Exists(_notes.ChecklistPath)) d.InitialDirectory = Path.GetDirectoryName(_notes.ChecklistPath);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                LoadChecklist(d.FileName);
            }
        }

        private void LoadChecklist(string path)
        {
            try
            {
                ChecklistXlsx x = ChecklistXlsx.Read(path);
                _items = x.Items;
                _notes = ChecklistNotes.Load(path);
                Settings.Current.ChecklistPath = path;
                Settings.Current.Save();
                _path.Text = Path.GetFileName(path);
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
            }
            catch (Exception ex)
            {
                Log.Error("Checklist", ex);
                _status.Text = L.F("Non riesco a leggere la checklist: {0}", ex.Message);
            }
        }

        private void VoceChanged()
        {
            string voce = CurrentVoce;
            _filling = true;
            _esito.SelectedItem = _notes != null && voce != null ? _notes.Outcome(voce) : "";
            _filling = false;
            // temi: dal file regole ([TEMI_CHECKLIST]: voce, tema, nota) e quelli già usati nella voce
            string keep = _theme.Text;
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
            _theme.Text = keep;
            // file proposti
            _file.Items.Clear();
            foreach (string f in new[] { "File ARC", "File MEP", "File URS", "" }) _file.Items.Add(f);
            if (_file.Text.Length == 0 && _hostLabel.Length > 0) _file.Text = _hostLabel;
            FillList();
        }

        // ------------------------------------------------------------------ selezione

        private void SetSelection(List<PickedElement> picked)
        {
            _picked = picked ?? new List<PickedElement>();
            _dropped = null;
            if (_picked.Count > 0) _file.Text = _picked.Select(p => p.File).Distinct().Count() == 1 ? _picked[0].File : _file.Text;
            UpdateSelectionLabel();
        }

        private void UpdateSelectionLabel()
        {
            if (_dropped != null)
            {
                int msgs = _dropped.Select(i => i.Message).Distinct().Count();
                _selection.Text = L.F("Dai risultati: {0} righe ({1} messaggi diversi). «Aggiungi selezione» crea un'annotazione per messaggio.", _dropped.Count, msgs);
                return;
            }
            if (_picked.Count == 0) { _selection.Text = L.T("Nessun elemento selezionato in Revit (o trascina qui righe dai risultati della verifica)."); return; }
            _selection.Text = string.Join("\n", _picked.GroupBy(p => p.File).Select(g => g.Key + ": " + ChecklistNaming.ItemText(g, _cfg)));
            if (_selection.Text.Length > 400) _selection.Text = _selection.Text.Substring(0, 400) + "…";
        }

        private bool Ready()
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return false; }
            if (CurrentVoce == null) { _status.Text = L.T("Scegli la voce della checklist."); return false; }
            return true;
        }

        private void AddSelection()
        {
            if (!Ready()) return;
            string voce = CurrentVoce, theme = _theme.Text.Trim();
            int note = (int)_note.Value;
            int added = 0;
            var created = new List<NoteEntry>();
            if (_dropped != null)
            {
                foreach (var byFile in _dropped.GroupBy(i => i.File))
                    foreach (var byMsg in byFile.GroupBy(i => i.Message))
                    {
                        var els = byMsg.Where(i => i.ElementId >= 0).Select(i => new PickedElement { File = byFile.Key, Category = i.Category, Id = i.ElementId }).ToList();
                        string items = els.Count > 0 ? ChecklistNaming.ItemText(els, _cfg) : "";
                        string text = theme.Length > 0 && items.Length > 0 ? items : (items.Length > 0 ? items + " – " + byMsg.Key : byMsg.Key);
                        created.Add(_notes.Add(voce, byFile.Key, theme, text, note));
                        added++;
                    }
                _dropped = null;
            }
            else
            {
                if (_picked.Count == 0) { _status.Text = L.T("Seleziona prima gli elementi in Revit."); return; }
                foreach (var g in _picked.GroupBy(p => p.File))
                {
                    created.Add(_notes.Add(voce, g.Key, theme, ChecklistNaming.ItemText(g, _cfg), note));
                    added++;
                }
            }
            _notes.Save();
            _status.Text = L.F("Aggiunte {0} annotazioni alla voce {1}.", added, voce);
            VoceChanged();
            UpdateSelectionLabel();
            ToWord(created);
        }

        /// <summary>«Invia al Word»: le annotazioni vanno nel report e prendono l'immagine della vista attuale di Revit.</summary>
        private void ToWord(List<NoteEntry> created)
        {
            if (!_toWord.Checked || created.Count == 0) return;
            foreach (NoteEntry e in created) e.ToWord = true;
            _notes.Save();
            bool asked = ViewCapture.Request(this, (shot, view) =>
            {
                if (shot == null) { _status.Text = L.T("Immagine della vista non riuscita: l'annotazione va nel Word senza immagine."); return; }
                // strumento di cattura dopo che Revit ha finito l'evento: si sceglie la parte da tenere
                BeginInvoke(new Action(() =>
                {
                    string file = null;
                    try
                    {
                        using (shot)
                        using (System.Drawing.Bitmap part = SnipForm.Pick(shot, view))
                        {
                            if (part == null) { _status.Text = L.T("Cattura annullata: l'annotazione va nel Word senza immagine."); return; }
                            Directory.CreateDirectory(ChecklistNotes.ImageFolder);
                            file = Path.Combine(ChecklistNotes.ImageFolder, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + ".png");
                            part.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    catch (Exception ex) { Log.Error("Cattura", ex); _status.Text = L.F("Cattura non riuscita: {0}", ex.Message); return; }
                    foreach (NoteEntry e in created) e.Image = file;
                    _notes.Save();
                    FillList();
                    _status.Text = L.F("Immagine salvata per {0} annotazioni.", created.Count);
                }));
            });
            if (!asked) _status.Text = L.T("Immagine della vista non disponibile: riapri la finestra dal pulsante della barra.");
            FillList();
        }

        private void InsertSelection()
        {
            if (_picked.Count == 0) return;
            string t = string.Join(" e ", _picked.GroupBy(p => p.File).Select(g => ChecklistNaming.ItemText(g, _cfg)));
            int at = _free.SelectionStart;
            _free.Text = _free.Text.Insert(at, t);
            _free.SelectionStart = at + t.Length;
            _free.Focus();
        }

        private void AddText()
        {
            if (!Ready()) return;
            string t = _free.Text.Trim();
            if (t.Length == 0) return;
            NoteEntry added = _notes.Add(CurrentVoce, _file.Text.Trim(), _theme.Text.Trim(), t.Replace("\r\n", " ").Replace("\n", " "), (int)_note.Value);
            _notes.Save();
            _free.Clear();
            VoceChanged();
            ToWord(new List<NoteEntry> { added });
        }

        // ------------------------------------------------------------------ trascinamento dai risultati

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            var issues = e.Data.GetData(DragFormat) as List<Issue>;
            if (issues == null || issues.Count == 0) return;
            // file: etichetta dal nome del file della riga (o dal suo ruolo); le righe dei risultati non si toccano
            _dropped = issues.Select(i => new Issue
            {
                File = RoleLabel(i.Role, i.File), Category = i.Category, ElementId = i.ElementId, Message = i.Message
            }).ToList();
            if (_theme.Text.Trim().Length == 0 && _dropped.Select(x => x.Message).Distinct().Count() == 1) _free.Text = _dropped[0].Message;
            UpdateSelectionLabel();
            Activate();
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
            _list.BeginUpdate();
            _list.Items.Clear();
            string voce = CurrentVoce;
            if (_notes != null && voce != null)
                foreach (NoteEntry e in _notes.Entries.Where(x => x.Voce == voce).OrderBy(x => x.Order))
                {
                    string word = !e.ToWord ? "" : e.InWord ? L.T("inserita") : e.Image.Length > 0 ? L.T("con immagine") : L.T("sì");
                    var it = new ListViewItem(new[] { e.File, e.Theme, e.Text, e.Note > 0 ? e.Note.ToString(CultureInfo.InvariantCulture) : "", e.Written ? L.T("sì") : "", word }) { Tag = e };
                    _list.Items.Add(it);
                }
            _list.EndUpdate();
            UpdatePreview();
            RenderSheet();
        }

        private void UpdatePreview()
        {
            string voce = CurrentVoce;
            if (_notes == null || voce == null) { _preview.Text = ""; return; }
            string m = ChecklistNotes.Plain(_notes.Compose(voce));
            string n = ChecklistNotes.Plain(_notes.ComposeNotes(voce));
            _preview.Text = (m + (n.Length > 0 ? "\n\n— " + L.T("Note") + " —\n" + n : "")).Replace("\n", "\r\n");
        }

        private List<NoteEntry> SelectedEntries() { return _list.SelectedItems.Cast<ListViewItem>().Select(i => (NoteEntry)i.Tag).ToList(); }

        /// <summary>Applica a ogni annotazione selezionata (null = elimina) e salva.</summary>
        private void ForSelected(Action<NoteEntry> action)
        {
            var sel = SelectedEntries();
            if (sel.Count == 0 || _notes == null) return;
            foreach (NoteEntry e in sel)
            {
                if (action == null) _notes.Entries.Remove(e);
                else action(e);
            }
            _notes.Save();
            VoceChanged();
        }

        private void Move(int dir)
        {
            var sel = SelectedEntries();
            if (sel.Count != 1 || _notes == null) return;
            var list = _notes.Entries.Where(x => x.Voce == sel[0].Voce).OrderBy(x => x.Order).ToList();
            int i = list.IndexOf(sel[0]), j = i + dir;
            if (j < 0 || j >= list.Count) return;
            long t = list[i].Order; list[i].Order = list[j].Order; list[j].Order = t;
            _notes.Save();
            FillList();
            foreach (ListViewItem it in _list.Items) if (it.Tag == sel[0]) it.Selected = true;
        }

        private void EditText()
        {
            var sel = SelectedEntries();
            if (sel.Count != 1) return;
            string t = Prompt(L.T("Modifica testo"), sel[0].Text, false);
            if (t == null) return;
            sel[0].Text = t.Trim();
            _notes.Save();
            FillList();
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
        private void EditNotes()
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            using (var f = new MpForm { Text = L.T("Note della colonna N"), StartPosition = FormStartPosition.CenterParent, Size = new Size(640, 380), MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
            {
                var help = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 8, 8, 4), MaximumSize = new Size(620, 0),
                    Text = L.T("Una nota per riga, «numero = testo». Le note salvate valgono per tutte le checklist: una checklist nuova parte con quelle.") };
                var box = new TextBox { Text = NotesText(_notes.Notes), Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
                var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
                pad.Controls.Add(box);
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
                var cancel = new Button { Text = L.T("Annulla"), DialogResult = DialogResult.Cancel, AutoSize = true };
                var load = new Button { Text = L.T("Aggiungi le note salvate"), AutoSize = true };
                load.Click += (s, e) =>
                {
                    List<FootNote> cur = ParseNotes(box.Text);
                    foreach (FootNote n in ChecklistNotes.LoadLibrary())
                        if (!cur.Any(x => x.Number == n.Number)) cur.Add(n);   // i numeri già usati qui restano
                    box.Text = NotesText(cur);
                };
                var save = new Button { Text = L.T("Salva queste note"), AutoSize = true };
                save.Click += (s, e) =>
                {
                    List<FootNote> lib = ChecklistNotes.LoadLibrary();
                    foreach (FootNote n in ParseNotes(box.Text))
                    {
                        lib.RemoveAll(x => x.Number == n.Number);
                        lib.Add(n);
                    }
                    ChecklistNotes.SaveLibrary(lib);
                    _status.Text = L.F("Note salvate: {0}.", lib.Count);
                };
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
                bar.Controls.Add(cancel); bar.Controls.Add(ok); bar.Controls.Add(save); bar.Controls.Add(load);
                f.Controls.Add(pad); f.Controls.Add(help); f.Controls.Add(bar);
                f.CancelButton = cancel;
                UiTheme.Apply(f, ok);
                if (f.ShowDialog(this) != DialogResult.OK) return;
                _notes.Notes = ParseNotes(box.Text);
            }
            _notes.Save();
            UpdatePreview();
        }

        private string Prompt(string title, string value, bool multi)
        {
            using (var f = new MpForm { Text = title, StartPosition = FormStartPosition.CenterParent, Size = new Size(560, multi ? 320 : 170), MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
            {
                var box = new TextBox { Text = value, Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, AcceptsReturn = multi };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
                var cancel = new Button { Text = L.T("Annulla"), DialogResult = DialogResult.Cancel, AutoSize = true };
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
                bar.Controls.Add(cancel); bar.Controls.Add(ok);
                var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
                pad.Controls.Add(box);
                f.Controls.Add(pad); f.Controls.Add(bar);
                f.AcceptButton = multi ? null : ok; f.CancelButton = cancel;
                UiTheme.Apply(f, ok);
                return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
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
            RenderSheet();
        }

        private void PickVoceAt(int index)
        {
            string voce = null;
            foreach (var b in _blocks) { if (b.Key <= index) voce = b.Value; else break; }
            if (voce == null || voce == CurrentVoce) return;
            ChecklistItem it = _items.FirstOrDefault(i => i.Id == voce);
            if (it != null) _voce.SelectedItem = it;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private Font _bold, _strike, _small;

        private void Put(string text, Font font, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            _sheet.SelectionStart = _sheet.TextLength;
            _sheet.SelectionLength = 0;
            _sheet.SelectionFont = font ?? _sheet.Font;
            _sheet.SelectionColor = color;
            _sheet.SelectionBackColor = _sheet.BackColor;
            _sheet.SelectedText = text.Replace("\r\n", "\n");
        }

        /// <summary>
        /// Una voce per blocco: descrizione, esito, commenti (colonna M) e note (N). Nero = già nel file, blu = verrà
        /// scritto con «Scrivi nella checklist», barrato = si perde con «sostituisci». La voce scelta è evidenziata.
        /// </summary>
        private void RenderSheet()
        {
            if (_split == null || _split.Panel2Collapsed) return;
            bool wasFilling = _filling;
            _filling = true;
            _replace.Checked = _notes != null && CurrentVoce != null && _notes.IsReplace(CurrentVoce);
            _replace.Enabled = _notes != null && CurrentVoce != null;
            _filling = wasFilling;
            if (_bold == null)
            {
                _bold = new Font(_sheet.Font, FontStyle.Bold);
                _strike = new Font(_sheet.Font, FontStyle.Strikeout);
                _small = new Font(_sheet.Font.FontFamily, _sheet.Font.Size - 1f, FontStyle.Italic);
            }
            Color added = Color.FromArgb(0, 90, 200), label = Color.Gray, text = SystemColors.WindowText;
            SendMessage(_sheet.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);   // WM_SETREDRAW off
            _sheet.ReadOnly = false;   // il testo si inserisce da codice; l'utente non può scrivere
            try
            {
                _sheet.Clear();
                _blocks.Clear();
                if (_xlsx == null || _notes == null) { Put(L.T("Scegli il file Excel della checklist."), _small, label); _source.Text = ""; return; }
                bool live;
                try { live = ExcelLive.FillLive(_xlsx); } catch (Exception) { _xlsx.Live = null; live = false; }
                _source.Text = live ? L.T("dall'Excel aperto") : L.T("dal file salvato");
                string cur = CurrentVoce;
                int curStart = -1, curEnd = -1;
                foreach (ChecklistItem item in _xlsx.Items)
                {
                    string mKept, mAdd, mLost, nKept, nAdd, nLost;
                    bool mChanged, nChanged;
                    _notes.PreviewCell(_xlsx, item.Row, item.Id, "M", out mKept, out mAdd, out mChanged, out mLost);
                    _notes.PreviewCell(_xlsx, item.Row, item.Id, "N", out nKept, out nAdd, out nChanged, out nLost);
                    string esito = _xlsx.GetText(item.Row, "K").Trim(), newEsito = _notes.Outcome(item.Id);
                    bool filled = esito.Length + newEsito.Length + mKept.Trim().Length + nKept.Trim().Length > 0 || mChanged || nChanged;
                    if (_onlyFilled.Checked && !filled && item.Id != cur) continue;

                    int start = _sheet.TextLength;
                    _blocks.Add(new KeyValuePair<int, string>(start, item.Id));
                    Put(item + "\n", _bold, text);
                    Put(L.T("Esito") + ": ", _small, label);
                    if (newEsito.Length > 0 && newEsito != esito)
                    {
                        if (esito.Length > 0) Put(esito, _strike, label);
                        Put((esito.Length > 0 ? " → " : "") + newEsito, _bold, added);
                    }
                    else Put(esito.Length > 0 ? esito : "–", null, text);
                    Put("\n", null, text);
                    Cell(L.T("Commenti"), mKept, mAdd, mChanged, mLost, added, label, text);
                    Cell(L.T("Note"), nKept, nAdd, nChanged, nLost, added, label, text);
                    Put("\n", null, text);
                    if (item.Id == cur) { curStart = start; curEnd = _sheet.TextLength; }
                }
                if (_blocks.Count == 0) Put(L.T("Nessuna voce compilata."), _small, label);
                if (curStart >= 0)
                {
                    _sheet.Select(curStart, curEnd - curStart);
                    _sheet.SelectionBackColor = Color.FromArgb(255, 246, 200);
                    _sheet.Select(Math.Max(curStart, curEnd - 1), 0);
                    _sheet.ScrollToCaret();
                    _sheet.Select(curStart, 0);
                    _sheet.ScrollToCaret();
                }
            }
            catch (Exception ex) { Log.Error("Checklist", ex); }
            finally
            {
                _sheet.ReadOnly = true;
                SendMessage(_sheet.Handle, 0x000B, new IntPtr(1), IntPtr.Zero);   // WM_SETREDRAW on
                _sheet.Invalidate();
            }
        }

        private void Cell(string title, string kept, string add, bool changed, string lost, Color added, Color label, Color text)
        {
            if (kept.Trim().Length == 0 && add.Length == 0 && lost.Length == 0) return;
            Put(title + ": ", _small, label);
            if (lost.Length > 0) { Put(lost.Trim(), _strike, label); Put("\n", null, text); }
            if (!changed)
            {
                Put((kept.TrimEnd() + (kept.Trim().Length > 0 && add.Length > 0 ? "\n\n" : "") + add).Trim(), null, text);
            }
            else
            {
                if (kept.Trim().Length > 0) Put(kept.TrimEnd() + "\n\n", null, text);
                Put(add, null, added);
            }
            Put("\n", null, text);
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
            var sel = SelectedEntries();
            if (sel.Count == 0) { _status.Text = L.T("Seleziona nell'elenco le annotazioni da inserire."); return; }
            try
            {
                if (!WordLive.InsertAtCursor(sel)) { _status.Text = L.T("Word non è aperto (o non ha documenti aperti)."); return; }
                foreach (NoteEntry e in sel) { e.ToWord = true; e.InWord = true; }   // la scrittura in ordine non le ripete
                _notes.Save();
                FillList();
                _status.Text = L.F("{0} annotazioni inserite nel Word al cursore (Ctrl+Z in Word per toglierle).", sel.Count);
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
            _wordFile.Text = _notes != null && _notes.WordTarget.Length > 0 ? "Word: " + Path.GetFileName(_notes.WordTarget) : L.T("Word…");
        }

        // ------------------------------------------------------------------ scrittura

        private void Write()
        {
            if (_notes == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            try
            {
                ChecklistXlsx x = ChecklistXlsx.Read(_notes.ChecklistPath);
                // aperto in Excel: si legge e si scrive lì (l'utente salva); altrimenti nel file
                bool live = ExcelLive.FillLive(x);
                int voci;
                string problems = _notes.WriteTo(x, out voci);
                string backup;
                x.BackupDir = _notes.BackupDir;
                if (live) { backup = x.Backup(); ExcelLive.Apply(x); }
                else backup = x.Save();
                try { _xlsx = ChecklistXlsx.Read(_notes.ChecklistPath); } catch (Exception ex) { Log.Error("Checklist", ex); }
                string word = null, wordError = null;
                try { word = _notes.WriteWord(_items); }
                catch (OfficeBusyException ex) { wordError = ex.Message; }
                catch (FileNotFoundException ex) { Log.Error("Report Word", ex); wordError = ex.Message; }
                catch (IOException ex) { Log.Error("Report Word", ex); wordError = L.T("Il Word è aperto: chiudilo e riprova."); }
                catch (Exception ex) when (ex is InvalidDataException || ex is System.Xml.XmlException) { Log.Error("Report Word", ex); wordError = L.T("Il Word scelto non si riesce a leggere: è un .docx valido?"); }
                catch (Exception ex) { Log.Error("Report Word", ex); wordError = L.F("Word: {0}", ex.Message); }
                _notes.Save();
                Log.Write("Checklist", L.F("scritte {0} voci in {1} (copia di sicurezza: {2})", voci, Path.GetFileName(_notes.ChecklistPath), backup));
                _status.Text = (live ? L.F("Scritte e salvate {0} voci nell'Excel aperto. Copia del file com'era in {1}.", voci, Path.GetDirectoryName(backup))
                                     : L.F("Scritte {0} voci. Copia del file precedente in {1}.", voci, Path.GetDirectoryName(backup))) +
                    (word != null ? " " + (_notes.WordWasOpen ? L.F("Word aperto aggiornato e salvato ({0}).", Path.GetFileName(word)) : L.F("Report Word: {0}", Path.GetFileName(word))) : "") +
                    (wordError != null ? " " + wordError : "") + (problems.Length > 0 ? " " + problems.Trim() : "");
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
            try { if (_notes != null) _notes = ChecklistNotes.Load(_notes.ChecklistPath); FillList(); }
            catch (Exception ex) { Log.Error("Checklist", ex); }
        }
    }
}

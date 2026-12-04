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
            Size = new Size(620, 720);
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
            r0.Controls.Add(choose); r0.Controls.Add(_path);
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
            var r3 = Grid(4, 0);
            _selection = new Label { AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(470, 0), Margin = new Padding(0, 6, 6, 0) };
            var addSel = new Button { Text = L.T("Aggiungi selezione"), AutoSize = true };
            addSel.Click += (s, e) => AddSelection();
            _toWord = new CheckBox { Text = L.T("Invia al Word"), AutoSize = true, Margin = new Padding(8, 6, 0, 0) };
            new ToolTip().SetToolTip(_toWord, L.T("Le annotazioni aggiunte vanno anche nel report Word, con l'immagine della vista di Revit come la vedi in quel momento (con la selezione evidenziata). Il Word si crea con «Scrivi nella checklist»."));
            _toWord.Checked = Settings.Current.ChecklistToWord;
            _toWord.CheckedChanged += (s, e) => { Settings.Current.ChecklistToWord = _toWord.Checked; Settings.Current.Save(); };
            _wordFile = new Button { Text = L.T("Word…"), AutoSize = true, Margin = new Padding(4, 2, 0, 0) };
            _wordFile.Click += (s, e) => ChooseWord();
            r3.Controls.Add(_selection); r3.Controls.Add(addSel); r3.Controls.Add(_toWord); r3.Controls.Add(_wordFile);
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
            r8.Controls.Add(write); r8.Controls.Add(open); r8.Controls.Add(_status);
            root.Controls.Add(r8);

            Controls.Add(root);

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
                    string word = !e.ToWord ? "" : e.Image.Length > 0 ? L.T("con immagine") : L.T("sì");
                    var it = new ListViewItem(new[] { e.File, e.Theme, e.Text, e.Note > 0 ? e.Note.ToString(CultureInfo.InvariantCulture) : "", e.Written ? L.T("sì") : "", word }) { Tag = e };
                    _list.Items.Add(it);
                }
            _list.EndUpdate();
            UpdatePreview();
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

        // ------------------------------------------------------------------ Word dell'utente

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
                int voci;
                string problems = _notes.WriteTo(x, out voci);
                string backup = x.Save();
                string word = null;
                try { word = _notes.WriteWord(_items); }
                catch (FileNotFoundException ex) { Log.Error("Report Word", ex); _status.Text = ex.Message; }
                catch (IOException ex) { Log.Error("Report Word", ex); _status.Text = L.T("Il Word è aperto: chiudilo e riprova."); }
                catch (Exception ex) when (ex is InvalidDataException || ex is System.Xml.XmlException) { Log.Error("Report Word", ex); _status.Text = L.T("Il Word scelto non si riesce a leggere: è un .docx valido?"); }
                _notes.Save();
                Log.Write("Checklist", L.F("scritte {0} voci in {1} (copia di sicurezza: {2})", voci, Path.GetFileName(_notes.ChecklistPath), backup));
                _status.Text = L.F("Scritte {0} voci. Copia del file precedente in {1}.", voci, Path.GetDirectoryName(backup)) +
                    (word != null ? " " + L.F("Report Word: {0}", Path.GetFileName(word)) : "") + (problems.Length > 0 ? " " + problems.Trim() : "");
                FillList();
            }
            catch (IOException ex)
            {
                Log.Error("Checklist", ex);
                _status.Text = L.T("Il file è aperto in Excel (o non si può scrivere): chiudilo e riprova.");
            }
            catch (Exception ex)
            {
                Log.Error("Checklist", ex);
                _status.Text = L.F("Errore nella scrittura: {0}", ex.Message);
            }
        }
    }
}

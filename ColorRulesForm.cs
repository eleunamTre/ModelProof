using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Finestra «Colori» (non modale): una riga per regola – occhio per accendere e spegnere, nome, categoria,
    /// condizione facoltativa su un parametro, colore, anche nei collegamenti. Le modifiche si salvano subito; una
    /// regola accesa si ricalcola quando cambia. Gli elementi si colorano nelle viste 3D, il modello non cambia.
    /// </summary>
    internal sealed class ColorRulesForm : MpForm
    {
        private static ColorRulesForm _instance;

        private readonly DataGridView _grid;
        private readonly Label _status;
        private readonly RoundButton _master;
        private List<KeyValuePair<string, string>> _cats;
        private Dictionary<string, List<string>> _pars;   // categoria → parametri dei suoi elementi
        private readonly List<ColorRule> _rules;
        private readonly HashSet<string> _busy = new HashSet<string>();
        private bool _filling;
        private const string None = "—";
        private static readonly Bitmap EyeOn = Eye(true), EyeOff = Eye(false);

        private static readonly Color[] Palette =
        {
            Color.FromArgb(230, 40, 40), Color.FromArgb(240, 160, 30), Color.FromArgb(40, 150, 220), Color.FromArgb(90, 180, 70),
            Color.FromArgb(170, 80, 200), Color.FromArgb(240, 210, 40), Color.FromArgb(30, 170, 160), Color.FromArgb(230, 110, 170)
        };

        public static void ShowWindow(IntPtr owner, List<KeyValuePair<string, string>> cats, Dictionary<string, List<string>> pars)
        {
            if (_instance != null && !_instance.IsDisposed)
            {
                _instance._cats = cats ?? _instance._cats;
                _instance._pars = pars ?? _instance._pars;
                _instance.FillCategoryList();
                if (_instance.WindowState == FormWindowState.Minimized) _instance.WindowState = FormWindowState.Normal;
                _instance.Activate();
                return;
            }
            _instance = new ColorRulesForm(cats, pars);
            _instance.Show(new OwnerWindow(owner));
        }

        /// <summary>Messaggio nella riga di stato della finestra aperta.</summary>
        public static void Say(string text)
        {
            ColorRulesForm f = _instance;
            if (f != null && !f.IsDisposed) f._status.Text = text;
        }

        /// <summary>
        /// Colori cambiati dalla barra («Spegni / Riaccendi colori»): null = tutti spenti, altrimenti gli esiti delle
        /// regole riaccese. La finestra aperta aggiorna gli occhi.
        /// </summary>
        public static void Refresh(List<ColorResult> results)
        {
            ColorRulesForm f = _instance;
            if (f == null || f.IsDisposed) return;
            f.PaintMaster();
            if (results != null) { f.Done(results); return; }
            f._status.Text = L.T("Colori spenti: gli occhi restano come sono, «Accendi colori» li riaccende.");
        }

        private ColorRulesForm(List<KeyValuePair<string, string>> categories, Dictionary<string, List<string>> parameters)
        {
            _cats = categories ?? new List<KeyValuePair<string, string>>();
            _pars = parameters ?? new Dictionary<string, List<string>>();
            _rules = ColorRules.Load();

            Text = L.T("ModelProof – Colori");
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = new Size(1040, 400);
            MinimumSize = new Size(780, 280);
            BackColor = UiTheme.Panel;

            // stile delle finestre nuove: fondo grigio chiaro, elenco in un riquadro bianco, pulsanti arrotondati
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12), BackColor = UiTheme.Panel };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var help = new Label
            {
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8),
                ForeColor = UiTheme.Muted,
                Text = L.T("Clic sull'occhio: gli elementi della regola si colorano nelle viste 3D (anche spostando il riquadro di sezione); altro clic: si spengono. Il modello non cambia. Parametro «—» = tutta la categoria. Le modifiche si salvano subito.")
            };
            root.Controls.Add(help);

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                EditMode = DataGridViewEditMode.EditOnEnter,
                BackgroundColor = UiTheme.Surface,
                BorderStyle = BorderStyle.None,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                GridColor = Color.FromArgb(232, 235, 239),
                EnableHeadersVisualStyles = false,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeight = 30,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing
            };
            _grid.ColumnHeadersDefaultCellStyle.BackColor = UiTheme.Surface;
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = UiTheme.Muted;
            _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = UiTheme.Surface;
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
            _grid.DefaultCellStyle.SelectionBackColor = UiTheme.Hover;
            _grid.DefaultCellStyle.SelectionForeColor = UiTheme.Ink;
            _grid.DefaultCellStyle.ForeColor = UiTheme.Ink;
            _grid.RowTemplate.Height = 30;

            var eye = new DataGridViewImageColumn { Name = "eye", HeaderText = "", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 40, ImageLayout = DataGridViewImageCellLayout.Normal };
            eye.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            eye.DefaultCellStyle.NullValue = null;
            _grid.Columns.Add(eye);
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "name", HeaderText = L.T("Nome"), FillWeight = 70 });
            _grid.Columns.Add(new DataGridViewComboBoxColumn { Name = "cat", HeaderText = L.T("Categoria"), FillWeight = 85, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton });
            _grid.Columns.Add(new DataGridViewComboBoxColumn { Name = "par", HeaderText = L.T("Parametro"), FillWeight = 80, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton });
            var cond = new DataGridViewComboBoxColumn { Name = "cond", HeaderText = L.T("Condizione"), FillWeight = 55, FlatStyle = FlatStyle.Flat };
            foreach (string c in ColorRules.Conditions) cond.Items.Add(ColorRules.ConditionText(c));
            _grid.Columns.Add(cond);
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "val", HeaderText = L.T("Valore"), FillWeight = 60 });
            _grid.Columns.Add(new DataGridViewButtonColumn { Name = "col", HeaderText = L.T("Colore"), FillWeight = 30, FlatStyle = FlatStyle.Flat });
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "lnk", HeaderText = L.T("Anche nei collegamenti"), FillWeight = 45 });
            FillCategoryList();
            foreach (ColorRule r in _rules) AddRow(r);

            _grid.CellContentClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                string col = _grid.Columns[e.ColumnIndex].Name;
                DataGridViewRow g = _grid.Rows[e.RowIndex];
                var r = (ColorRule)g.Tag;
                if (col == "col")
                {
                    using (var cd = new ColorDialog { Color = Color.FromArgb(r.R, r.G, r.B), FullOpen = true, AnyColor = true })
                        if (cd.ShowDialog(this) == DialogResult.OK) { r.R = cd.Color.R; r.G = cd.Color.G; r.B = cd.Color.B; PaintColor(g); Changed(g, true); }
                }
            };
            _grid.CellClick += (s, e) =>
            {
                if (e.RowIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "eye") Toggle(_grid.Rows[e.RowIndex]);
            };
            _grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty && (_grid.CurrentCell is DataGridViewCheckBoxCell || _grid.CurrentCell is DataGridViewComboBoxCell))
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.CellValueChanged += (s, e) =>
            {
                if (_filling || e.RowIndex < 0) return;
                DataGridViewRow g = _grid.Rows[e.RowIndex];
                string col = _grid.Columns[e.ColumnIndex].Name;
                if (col == "eye" || col == "col") return;   // disegno dell'occhio e del colore, non modifiche
                if (col == "cat")
                {
                    _filling = true;
                    try { FillParams(g, CatCode(S(g.Cells["cat"].Value), (ColorRule)g.Tag), ""); }
                    finally { _filling = false; }
                }
                Changed(g, col != "name");
            };
            _grid.DataError += (s, e) => { e.ThrowException = false; };
            root.Controls.Add(UiTheme.FillCard(_grid));

            var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 8, 0, 0), BackColor = UiTheme.Panel };
            var add = new RoundButton { Text = L.T("+ Nuova regola"), AutoSize = true };
            var remove = new RoundButton { Text = L.T("Elimina"), AutoSize = true };
            _master = new RoundButton { AutoSize = true };
            var close = new RoundButton { Text = L.T("Chiudi"), AutoSize = true };
            add.Click += (s, e) =>
            {
                var r = new ColorRule { Condition = "uguale" };
                Color c = Palette[_rules.Count % Palette.Length];
                r.R = c.R; r.G = c.G; r.B = c.B;
                _rules.Add(r);
                ColorRules.Save(_rules);
                DataGridViewRow g = AddRow(r);
                _grid.CurrentCell = g.Cells["cat"];
            };
            remove.Click += (s, e) =>
            {
                if (_grid.CurrentCell == null) return;
                DataGridViewRow g = _grid.Rows[_grid.CurrentCell.RowIndex];
                var r = (ColorRule)g.Tag;
                if (ColorOverlay.IsOn(r.Id, null)) ColorHandler.Request(r, false, Done);
                _rules.Remove(r);
                _grid.Rows.Remove(g);
                ColorRules.Save(_rules);
            };
            _master.Click += (s, e) =>
            {
                bool on = !ColorToggle.MasterOn;
                if (on && !_rules.Any(r => !r.IsEmpty)) { _status.Text = L.T("Nessuna regola: «+ Nuova regola» per aggiungerne una."); return; }
                if (on && !_rules.Any(r => r.Visible && !r.IsEmpty))
                {
                    // nessun occhio acceso: si accendono tutte
                    ColorRules.ShowAllIfNone(_rules);
                    foreach (DataGridViewRow g in _grid.Rows) PaintEye(g);
                }
                ColorToggle.MasterOn = on;
                PaintMaster();
                _status.Text = on ? L.T("Accendo i colori…") : L.T("Colori spenti: gli occhi restano come sono, «Accendi colori» li riaccende.");
                ColorHandler.Request(null, on, Done);
            };
            close.Click += (s, e) => Close();
            bar.Controls.Add(add); bar.Controls.Add(remove); bar.Controls.Add(_master); bar.Controls.Add(close);
            root.Controls.Add(bar);
            _status = new Label { AutoSize = true, ForeColor = UiTheme.Muted, Margin = new Padding(0, 6, 0, 0) };
            root.Controls.Add(_status);
            Controls.Add(root);
            CancelButton = close;
            UiTheme.FitWidth(help, root);
            UiTheme.FitWidth(bar, root);
            UiTheme.Apply(this, add);
            FormClosed += (s, e) => { if (_instance == this) _instance = null; };
            PaintMaster();
            if (_rules.Count == 0) _status.Text = L.T("Nessuna regola: «+ Nuova regola» per aggiungerne una.");
        }

        // ------------------------------------------------------------------ righe

        private DataGridViewRow AddRow(ColorRule r)
        {
            _filling = true;
            try
            {
                int i = _grid.Rows.Add();
                DataGridViewRow g = _grid.Rows[i];
                g.Tag = r;
                g.Cells["name"].Value = r.Name;
                g.Cells["cat"].Value = r.IsEmpty ? None : CatName(r);
                FillParams(g, r.IsEmpty ? null : r.Category, r.Parameter);
                g.Cells["cond"].Value = ColorRules.ConditionText(string.IsNullOrEmpty(r.Condition) ? "uguale" : r.Condition);
                g.Cells["val"].Value = r.Value;
                g.Cells["lnk"].Value = r.Links;
                PaintColor(g);
                PaintEye(g);
                return g;
            }
            finally { _filling = false; }
        }

        /// <summary>Menu delle categorie: quelle con elementi (più quelle delle regole, anche se qui non ci sono).</summary>
        private void FillCategoryList()
        {
            var cat = (DataGridViewComboBoxColumn)_grid.Columns["cat"];
            cat.Items.Clear();
            cat.Items.Add(None);
            foreach (var kv in _cats) cat.Items.Add(kv.Value);
            foreach (ColorRule r in _rules)
            {
                string n = CatName(r);
                if (!r.IsEmpty && !cat.Items.Contains(n)) cat.Items.Add(n);
            }
        }

        /// <summary>Menu dei parametri della riga: «—» (tutta la categoria) e i parametri della categoria.</summary>
        private void FillParams(DataGridViewRow g, string catCode, string current)
        {
            var cell = (DataGridViewComboBoxCell)g.Cells["par"];
            cell.Items.Clear();
            cell.Items.Add(None);
            List<string> names;
            if (catCode != null && _pars.TryGetValue(catCode, out names)) foreach (string n in names) cell.Items.Add(n);
            current = (current ?? "").Trim();
            if (current.Length > 0 && !cell.Items.Contains(current)) cell.Items.Add(current);
            cell.Value = current.Length > 0 ? current : None;
        }

        private string CatCode(string name, ColorRule r)
        {
            if (name.Length == 0 || name == None) return null;
            foreach (var kv in _cats) if (kv.Value == name) return kv.Key;
            return r.Category;   // categoria della regola non in questo modello
        }

        private string CatName(ColorRule r)
        {
            foreach (var kv in _cats) if (kv.Key == r.Category) return kv.Value;
            return r.CategoryName.Length > 0 ? r.CategoryName : r.Category;
        }

        private static string S(object o) { return (o == null ? "" : o.ToString()).Trim(); }

        /// <summary>Riga modificata: si aggiorna la regola, si salva, e se è accesa si ricalcola.</summary>
        private void Changed(DataGridViewRow g, bool redraw)
        {
            var r = (ColorRule)g.Tag;
            string cat = S(g.Cells["cat"].Value);
            string code = CatCode(cat, r);
            if (code == null) { r.Category = ""; r.CategoryName = ""; }
            else { r.Category = code; r.CategoryName = cat; }
            r.Name = S(g.Cells["name"].Value);
            r.Parameter = S(g.Cells["par"].Value);
            if (r.Parameter == None) r.Parameter = "";
            string condText = S(g.Cells["cond"].Value);
            r.Condition = ColorRules.Conditions.FirstOrDefault(c => ColorRules.ConditionText(c) == condText) ?? "uguale";
            r.Value = S(g.Cells["val"].Value);
            r.Links = g.Cells["lnk"].Value is bool && (bool)g.Cells["lnk"].Value;
            ColorRules.Save(_rules);
            if (redraw && r.Visible && ColorToggle.MasterOn) Request(g, true);
        }

        private void Toggle(DataGridViewRow g)
        {
            var r = (ColorRule)g.Tag;
            if (_busy.Contains(r.Id)) return;
            bool on = !r.Visible;
            if (on && r.IsEmpty) { _status.Text = L.F("«{0}»: scegli prima la categoria.", RuleName(r, g)); return; }
            r.Visible = on;
            ColorRules.Save(_rules);
            PaintEye(g);
            if (on && !ColorToggle.MasterOn)
            {
                // colori spenti: accendere un occhio li riaccende tutti (quelli con l'occhio acceso)
                ColorToggle.MasterOn = true;
                PaintMaster();
                _status.Text = L.T("Accendo i colori…");
                ColorHandler.Request(null, true, Done);
                return;
            }
            if (on || ColorOverlay.IsOn(r.Id, null)) Request(g, on);
        }

        private void Request(DataGridViewRow g, bool on)
        {
            var r = (ColorRule)g.Tag;
            _busy.Add(r.Id);
            _status.Text = on ? L.F("«{0}»: coloro gli elementi…", RuleName(r, g)) : "";
            ColorHandler.Request(r, on, Done);
        }

        private string RuleName(ColorRule r, DataGridViewRow g)
        {
            return r.Label.Length > 0 ? r.Label : L.F("riga {0}", g.Index + 1);
        }

        /// <summary>Esiti da Revit (sul suo thread): si aggiornano gli occhi e la riga di stato.</summary>
        private void Done(List<ColorResult> results)
        {
            if (IsDisposed) return;
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed) return;
                string msg = null;
                foreach (ColorResult res in results)
                {
                    _busy.Remove(res.Id);
                    DataGridViewRow g = _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(x => ((ColorRule)x.Tag).Id == res.Id);
                    if (g == null) continue;
                    if (res.On) ((ColorRule)g.Tag).Visible = true;   // accesa dalla barra con tutti gli occhi spenti
                    PaintEye(g);
                    string name = RuleName((ColorRule)g.Tag, g);
                    if (res.Error != null) msg = L.F("«{0}»: {1}.", name, res.Error);
                    else if (res.On)
                        msg = L.F("«{0}»: {1} elementi colorati.", name, res.Elements)
                            + (res.Cut ? " " + L.T("Troppi elementi: colorata solo una parte, restringi con un parametro.") : "")
                            + (res.Not3D ? " " + L.T("I colori si vedono nelle viste 3D.") : "");
                }
                PaintMaster();
                if (msg != null) _status.Text = msg;
                else if (results.Count > 0 && _status.Text.EndsWith("…")) _status.Text = "";
            }));
        }

        // ------------------------------------------------------------------ disegno

        private void PaintEye(DataGridViewRow g)
        {
            var r = (ColorRule)g.Tag;
            bool on = r.Visible;
            g.Cells["eye"].Value = on ? EyeOn : EyeOff;
            g.Cells["eye"].ToolTipText = on ? L.T("Acceso: clic per spegnere") : L.T("Spento: clic per accendere");
        }

        /// <summary>Pulsante dell'interruttore generale (come quello della barra).</summary>
        private void PaintMaster()
        {
            if (_master == null) return;
            _master.Text = ColorToggle.MasterOn ? L.T("Spegni colori") : L.T("Accendi colori");
            ColorToggle.Update();
        }

        private static void PaintColor(DataGridViewRow g)
        {
            var r = (ColorRule)g.Tag;
            Color c = Color.FromArgb(r.R, r.G, r.B);
            DataGridViewCell cell = g.Cells["col"];
            cell.Value = "";
            cell.Style.BackColor = c;
            cell.Style.SelectionBackColor = c;
        }

        /// <summary>Occhio aperto (blu) o chiuso (grigio, barrato).</summary>
        private static Bitmap Eye(bool open)
        {
            var bmp = new Bitmap(22, 22);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color c = open ? UiTheme.Accent : Color.FromArgb(170, 176, 184);
                using (var pen = new Pen(c, 1.6f))
                using (var path = new GraphicsPath())
                {
                    path.AddBezier(2, 11, 6, 4.5f, 16, 4.5f, 20, 11);
                    path.AddBezier(20, 11, 16, 17.5f, 6, 17.5f, 2, 11);
                    if (open) using (var b = new SolidBrush(Color.FromArgb(222, 235, 250))) g.FillPath(b, path);
                    g.DrawPath(pen, path);
                    if (open) using (var b = new SolidBrush(c)) g.FillEllipse(b, 8, 8, 6, 6);
                    else { g.DrawEllipse(pen, 8.5f, 8.5f, 5, 5); g.DrawLine(pen, 4, 18, 18, 4); }
                }
            }
            return bmp;
        }
    }
}

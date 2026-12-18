using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// «Configura colori»: per ognuno dei sei pulsanti nome, categoria, condizione facoltativa su un parametro, colore e
    /// collegamenti. Esempio: Muri, parametro «Function», uguale a «Exterior», rosso.
    /// </summary>
    internal sealed class ColorRulesForm : MpForm
    {
        public List<ColorRule> Rules { get; private set; }
        /// <summary>Pulsanti la cui regola è cambiata.</summary>
        public HashSet<int> Changed { get; private set; }

        private readonly List<ColorRule> _start;
        private readonly DataGridView _grid;
        private readonly List<KeyValuePair<string, string>> _cats;
        private readonly Dictionary<string, List<string>> _pars;   // categoria → parametri dei suoi elementi
        private const string None = "—";

        public ColorRulesForm(List<ColorRule> rules, List<KeyValuePair<string, string>> categories,
            Dictionary<string, List<string>> parameters, int focus)
        {
            _pars = parameters ?? new Dictionary<string, List<string>>();
            _start = rules.Select(Clone).ToList();
            _cats = categories ?? new List<KeyValuePair<string, string>>();
            Changed = new HashSet<int>();

            Text = L.T("ModelProof – Colori");
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = new Size(1000, 400);
            MinimumSize = new Size(760, 300);
            BackColor = UiTheme.Panel;

            // stile delle finestre nuove (Gestione annotazioni, Impostazioni): fondo grigio chiaro, elenco in un
            // riquadro bianco, pulsanti arrotondati
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12), BackColor = UiTheme.Panel };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var help = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(960, 0),
                Margin = new Padding(0, 0, 0, 8),
                ForeColor = UiTheme.Muted,
                Text = L.T("Ogni riga è un pulsante del pannello Colori: clic = gli elementi si colorano nelle viste 3D, altro clic = si spengono. Il modello non cambia. Nel menu solo le categorie presenti nel modello o nei collegamenti e, per ognuna, i parametri dei suoi elementi; parametro «—» = tutta la categoria.")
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
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "n", HeaderText = "#", FillWeight = 12, ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "name", HeaderText = L.T("Nome del pulsante"), FillWeight = 70 });
            var cat = new DataGridViewComboBoxColumn { Name = "cat", HeaderText = L.T("Categoria"), FillWeight = 85, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton };
            cat.ValueType = typeof(string);
            cat.Items.Add(None);
            foreach (var kv in _cats) cat.Items.Add(kv.Value);
            foreach (ColorRule r in rules)
                if (!r.IsEmpty && !_cats.Any(c => c.Key == r.Category)) cat.Items.Add(CatName(r));   // categoria non in questo modello
            _grid.Columns.Add(cat);
            _grid.Columns.Add(new DataGridViewComboBoxColumn { Name = "par", HeaderText = L.T("Parametro"), FillWeight = 80, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton });
            var cond = new DataGridViewComboBoxColumn { Name = "cond", HeaderText = L.T("Condizione"), FillWeight = 55, FlatStyle = FlatStyle.Flat };
            foreach (string c in ColorRules.Conditions) cond.Items.Add(ColorRules.ConditionText(c));
            _grid.Columns.Add(cond);
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "val", HeaderText = L.T("Valore"), FillWeight = 60 });
            _grid.Columns.Add(new DataGridViewButtonColumn { Name = "col", HeaderText = L.T("Colore"), FillWeight = 30, FlatStyle = FlatStyle.Flat });
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "lnk", HeaderText = L.T("Anche nei collegamenti"), FillWeight = 45 });

            for (int i = 0; i < rules.Count; i++)
            {
                ColorRule r = rules[i];
                int row = _grid.Rows.Add();
                DataGridViewRow g = _grid.Rows[row];
                g.Cells["n"].Value = (i + 1).ToString();
                g.Cells["name"].Value = r.Name;
                g.Cells["cat"].Value = r.IsEmpty ? None : CatName(r);
                FillParams(g, r.IsEmpty ? null : r.Category, r.Parameter);
                g.Cells["cond"].Value = ColorRules.ConditionText(string.IsNullOrEmpty(r.Condition) ? "uguale" : r.Condition);
                g.Cells["val"].Value = r.Value;
                g.Cells["lnk"].Value = r.Links;
                g.Tag = Color.FromArgb(r.R, r.G, r.B);
                PaintColor(g);
            }
            _grid.CellContentClick += (s, e) =>
            {
                if (e.RowIndex < 0 || _grid.Columns[e.ColumnIndex].Name != "col") return;
                DataGridViewRow g = _grid.Rows[e.RowIndex];
                using (var cd = new ColorDialog { Color = (Color)g.Tag, FullOpen = true, AnyColor = true })
                    if (cd.ShowDialog(this) == DialogResult.OK) { g.Tag = cd.Color; PaintColor(g); }
            };
            _grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty && (_grid.CurrentCell is DataGridViewCheckBoxCell || _grid.CurrentCell is DataGridViewComboBoxCell))
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            // categoria cambiata: nel menu dei parametri quelli dei suoi elementi
            _grid.CellValueChanged += (s, e) =>
            {
                if (e.RowIndex < 0 || _grid.Columns[e.ColumnIndex].Name != "cat") return;
                DataGridViewRow g = _grid.Rows[e.RowIndex];
                FillParams(g, CatCode(S(g.Cells["cat"].Value), g.Index), S(g.Cells["par"].Value));
            };
            _grid.DataError += (s, e) => { e.ThrowException = false; };
            root.Controls.Add(UiTheme.FillCard(_grid));

            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 8, 0, 0), BackColor = UiTheme.Panel };
            var ok = new RoundButton { Text = L.T("Salva"), AutoSize = true };
            var cancel = new RoundButton { Text = L.T("Annulla"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var clear = new RoundButton { Text = L.T("Svuota riga"), AutoSize = true };
            ok.Click += (s, e) => { if (Collect()) { DialogResult = DialogResult.OK; Close(); } };
            clear.Click += (s, e) =>
            {
                if (_grid.CurrentCell == null) return;
                DataGridViewRow g = _grid.Rows[_grid.CurrentCell.RowIndex];
                g.Cells["name"].Value = ""; g.Cells["cat"].Value = None; FillParams(g, null, "");
                g.Cells["val"].Value = ""; g.Cells["lnk"].Value = false;
            };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(clear);
            root.Controls.Add(buttons);
            Controls.Add(root);
            AcceptButton = ok;
            CancelButton = cancel;
            UiTheme.FitWidth(help, root);
            UiTheme.Apply(this, ok);
            if (focus >= 0 && focus < _grid.Rows.Count) Shown += (s, e) => { _grid.CurrentCell = _grid.Rows[focus].Cells["cat"]; };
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
            if (current.Length > 0 && !cell.Items.Contains(current)) cell.Items.Add(current);   // salvato ma non nei primi elementi
            cell.Value = current.Length > 0 ? current : None;
        }

        private string CatCode(string name, int row)
        {
            if (name.Length == 0 || name == None) return null;
            foreach (var kv in _cats) if (kv.Value == name) return kv.Key;
            return row >= 0 && row < _start.Count ? _start[row].Category : null;
        }

        private string CatName(ColorRule r)
        {
            foreach (var kv in _cats) if (kv.Key == r.Category) return kv.Value;
            return r.CategoryName.Length > 0 ? r.CategoryName : r.Category;
        }

        private static void PaintColor(DataGridViewRow g)
        {
            Color c = (Color)g.Tag;
            DataGridViewCell cell = g.Cells["col"];
            cell.Value = "";
            cell.Style.BackColor = c;
            cell.Style.SelectionBackColor = c;
        }

        private static ColorRule Clone(ColorRule r)
        {
            return new ColorRule
            {
                Name = r.Name, Category = r.Category, CategoryName = r.CategoryName, Parameter = r.Parameter,
                Condition = r.Condition, Value = r.Value, R = r.R, G = r.G, B = r.B, Links = r.Links
            };
        }

        private static string S(object o) { return (o == null ? "" : o.ToString()).Trim(); }

        private bool Collect()
        {
            _grid.EndEdit();
            var list = new List<ColorRule>();
            foreach (DataGridViewRow g in _grid.Rows)
            {
                var r = new ColorRule();
                string cat = S(g.Cells["cat"].Value);
                if (cat.Length > 0 && cat != None)
                {
                    var hit = _cats.FirstOrDefault(c => c.Value == cat);
                    ColorRule old = _start[g.Index];
                    if (hit.Key != null) { r.Category = hit.Key; r.CategoryName = hit.Value; }
                    else { r.Category = old.Category; r.CategoryName = old.CategoryName; }   // categoria non in questo modello
                }
                r.Name = S(g.Cells["name"].Value);
                r.Parameter = S(g.Cells["par"].Value);
                if (r.Parameter == None) r.Parameter = "";
                string condText = S(g.Cells["cond"].Value);
                r.Condition = ColorRules.Conditions.FirstOrDefault(c => ColorRules.ConditionText(c) == condText) ?? "uguale";
                r.Value = S(g.Cells["val"].Value);
                r.Links = g.Cells["lnk"].Value is bool && (bool)g.Cells["lnk"].Value;
                Color c2 = (Color)g.Tag;
                r.R = c2.R; r.G = c2.G; r.B = c2.B;
                if (r.IsEmpty && (r.Parameter.Length > 0 || r.Name.Length > 0))
                {
                    MessageBox.Show(this, L.F("Riga {0}: manca la categoria.", g.Index + 1), "ModelProof", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                if (!r.IsEmpty && r.Parameter.Length > 0 && ColorRules.NeedsValue(r.Condition) && r.Value.Length == 0 && r.Condition != "diverso")
                {
                    MessageBox.Show(this, L.F("Riga {0}: manca il valore da confrontare (oppure scegli «vuoto» / «non vuoto»).", g.Index + 1), "ModelProof", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                list.Add(r);
            }
            for (int i = 0; i < list.Count; i++)
            {
                ColorRule a = list[i], b = _start[i];
                if (a.Category != b.Category || a.Parameter != b.Parameter || a.Condition != b.Condition || a.Value != b.Value
                    || a.R != b.R || a.G != b.G || a.B != b.B || a.Links != b.Links) Changed.Add(i);
            }
            Rules = list;
            return true;
        }
    }
}

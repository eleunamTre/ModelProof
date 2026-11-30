using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Opzioni dei controlli geometrici: per ogni tipo di muro del progetto un menu a tendina con l'esclusione
    /// per «Contatto muri» (sommità, base o entrambe) e le soglie dei controlli.
    /// </summary>
    internal sealed class GeometryOptionsForm : MpForm
    {
        public sealed class TypeRow { public long Id; public string Name = ""; public int Walls; }

        private static readonly string[] Codes = { null, "sommita", "base", "entrambe" };

        /// <summary>Esclusioni scelte (id tipo → "sommita" / "base" / "entrambe").</summary>
        public Dictionary<long, string> Exclusions { get; private set; }

        private readonly List<TypeRow> _types;
        private readonly Dictionary<long, string> _choice;
        private readonly DataGridView _grid;
        private readonly TextBox _filter;
        private readonly CheckBox _onlyUsed, _onlyExcluded;
        private bool _filling;

        public GeometryOptionsForm(List<TypeRow> types, Dictionary<long, string> current)
        {
            _types = types ?? new List<TypeRow>();
            _choice = new Dictionary<long, string>();
            if (current != null)
                foreach (var kv in current) if (!string.IsNullOrEmpty(kv.Value)) _choice[kv.Key] = kv.Value;

            Text = L.T("ModelProof – Opzioni geometria");
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = new Size(760, 640);
            MinimumSize = new Size(560, 420);
            Padding = new Padding(12);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            root.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(720, 0),
                Margin = new Padding(0, 0, 0, 8),
                Text = L.T("Contatto muri: per ogni tipo di muro scegli cosa non controllare. Esempio: un rivestimento in ceramica che non arriva al solaio sopra → «Escludi sommità».")
            });

            var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 6) };
            bar.Controls.Add(new Label { Text = L.T("Filtro"), AutoSize = true, Margin = new Padding(0, 7, 6, 0) });
            _filter = new TextBox { Width = 220 };
            bar.Controls.Add(_filter);
            _onlyUsed = new CheckBox { Text = L.T("Solo tipi usati"), AutoSize = true, Checked = true, Margin = new Padding(14, 5, 0, 0) };
            bar.Controls.Add(_onlyUsed);
            _onlyExcluded = new CheckBox { Text = L.T("Solo tipi esclusi"), AutoSize = true, Margin = new Padding(14, 5, 0, 0) };
            bar.Controls.Add(_onlyExcluded);
            root.Controls.Add(bar);

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                EditMode = DataGridViewEditMode.EditOnEnter,
                BackgroundColor = SystemColors.Window,
                BorderStyle = BorderStyle.FixedSingle
            };
            var cName = new DataGridViewTextBoxColumn { HeaderText = L.T("Tipo di muro"), ReadOnly = true, FillWeight = 60 };
            var cWalls = new DataGridViewTextBoxColumn { HeaderText = L.T("Muri"), ReadOnly = true, FillWeight = 12 };
            cWalls.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            var cMode = new DataGridViewComboBoxColumn { HeaderText = L.T("Contatto muri"), FillWeight = 40, FlatStyle = FlatStyle.Flat };
            cMode.Items.AddRange(Labels());
            _grid.Columns.AddRange(new DataGridViewColumn[] { cName, cWalls, cMode });
            _grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.CellValueChanged += (s, e) =>
            {
                if (_filling || e.RowIndex < 0 || e.ColumnIndex != 2) return;
                var row = _grid.Rows[e.RowIndex];
                SetChoice((long)row.Tag, Array.IndexOf(Labels(), row.Cells[2].Value as string));
            };
            _grid.DataError += (s, e) => { e.ThrowException = false; };
            root.Controls.Add(_grid);

            // applica la scelta a tutte le righe selezionate
            var bulk = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
            bulk.Controls.Add(new Label { Text = L.T("Righe selezionate:"), AutoSize = true, Margin = new Padding(0, 7, 6, 0) });
            var bulkCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            bulkCombo.Items.AddRange(Labels());
            bulkCombo.SelectedIndex = 0;
            bulk.Controls.Add(bulkCombo);
            var bulkApply = new Button { Text = L.T("Applica"), AutoSize = true };
            bulkApply.Click += (s, e) =>
            {
                foreach (DataGridViewRow r in _grid.SelectedRows) SetChoice((long)r.Tag, bulkCombo.SelectedIndex);
                Fill();
            };
            bulk.Controls.Add(bulkApply);
            root.Controls.Add(bulk);

            // soglie
            Settings st = Settings.Current;
            var th = new GroupBox { Text = L.T("Soglie"), AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(8), Margin = new Padding(0, 10, 0, 0) };
            var tg = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, Dock = DockStyle.Fill };
            NumericUpDown contact = Num(st.ContactTolMm, 1, 1000, 0);
            NumericUpDown gap = Num(st.JoinGapCm, 1, 500, 0);
            NumericUpDown perTol = Num(st.PerimeterTolMm, 1, 1000, 0);
            NumericUpDown perAllowed = Num(st.PerimeterAllowedM, 0, 100, 2);
            AddRow(tg, L.T("Contatto muri: distanza massima da solaio/soffitto (mm)"), contact, L.T("Raccordi: distanza entro cui cercare un muro vicino (cm)"), gap);
            AddRow(tg, L.T("Perimetri: distanza massima dal muro (mm)"), perTol, L.T("Perimetri: lunghezza fuori dai muri tollerata (m)"), perAllowed);
            th.Controls.Add(tg);
            root.Controls.Add(th);

            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
            var cancel = new Button { Text = L.T("Annulla"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var ok = new Button { Text = "OK", AutoSize = true };
            ok.Click += (s, e) =>
            {
                _grid.EndEdit();
                Exclusions = new Dictionary<long, string>(_choice);
                st.ContactTolMm = (double)contact.Value;
                st.JoinGapCm = (double)gap.Value;
                st.PerimeterTolMm = (double)perTol.Value;
                st.PerimeterAllowedM = (double)perAllowed.Value;
                st.Save();
                Log.Write("Opzioni geometria", _choice.Count + " tipi di muro esclusi; soglie " +
                    string.Join(" / ", new[] { st.ContactTolMm, st.JoinGapCm, st.PerimeterTolMm, st.PerimeterAllowedM }.Select(v => v.ToString(CultureInfo.InvariantCulture))));
                DialogResult = DialogResult.OK;
                Close();
            };
            var reset = new Button { Text = L.T("Controlla tutti"), AutoSize = true };
            reset.Click += (s, e) => { _choice.Clear(); Fill(); };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            buttons.Controls.Add(reset);
            root.Controls.Add(buttons);

            Controls.Add(root);
            AcceptButton = ok;
            CancelButton = cancel;

            _filter.TextChanged += (s, e) => Fill();
            _onlyUsed.CheckedChanged += (s, e) => Fill();
            _onlyExcluded.CheckedChanged += (s, e) => Fill();
            UiTheme.Apply(this, ok);
            Fill();
        }

        private static string[] Labels()
        {
            return new[] { L.T("Controlla tutto"), L.T("Escludi sommità"), L.T("Escludi base"), L.T("Escludi base e sommità") };
        }

        private void SetChoice(long id, int index)
        {
            if (index <= 0 || index >= Codes.Length) _choice.Remove(id);
            else _choice[id] = Codes[index];
        }

        private void Fill()
        {
            _filling = true;
            try
            {
                string[] labels = Labels();
                string f = (_filter.Text ?? "").Trim();
                _grid.Rows.Clear();
                foreach (TypeRow t in _types)
                {
                    string code;
                    _choice.TryGetValue(t.Id, out code);
                    if (_onlyUsed.Checked && t.Walls == 0 && code == null) continue;
                    if (_onlyExcluded.Checked && code == null) continue;
                    if (f.Length > 0 && (t.Name ?? "").IndexOf(f, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                    int i = Math.Max(0, Array.IndexOf(Codes, code));
                    int r = _grid.Rows.Add(t.Name, t.Walls.ToString(CultureInfo.CurrentCulture), labels[i]);
                    _grid.Rows[r].Tag = t.Id;
                    if (i > 0) _grid.Rows[r].DefaultCellStyle.ForeColor = Color.FromArgb(150, 90, 0);
                }
            }
            finally { _filling = false; }
        }

        private static NumericUpDown Num(double value, decimal min, decimal max, int decimals)
        {
            var n = new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = decimals, Width = 80, Increment = decimals > 0 ? 0.05m : 1m };
            n.Value = Math.Max(min, Math.Min(max, (decimal)value));
            return n;
        }

        private static void AddRow(TableLayoutPanel t, string l1, Control c1, string l2, Control c2)
        {
            t.Controls.Add(new Label { Text = l1, AutoSize = true, MaximumSize = new Size(240, 0), Margin = new Padding(0, 6, 8, 6) });
            t.Controls.Add(c1);
            t.Controls.Add(new Label { Text = l2, AutoSize = true, MaximumSize = new Size(240, 0), Margin = new Padding(18, 6, 8, 6) });
            t.Controls.Add(c2);
        }
    }
}

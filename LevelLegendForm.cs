using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Legenda di «Colora per livello» (resta aperta accanto a Revit): colore di ogni fascia di livelli, quanti elementi
    /// vi sono associati e quanti hanno la base nella fascia di un altro livello; gli ID di questi si copiano.
    /// </summary>
    internal sealed class LevelLegendForm : MpForm
    {
        private static LevelLegendForm _instance;
        private readonly ListView _list;
        private List<LevelLegendRow> _rows = new List<LevelLegendRow>();

        public static void ShowLegend(List<LevelLegendRow> rows, bool onlyWrong, IntPtr owner)
        {
            if (_instance == null || _instance.IsDisposed)
            {
                _instance = new LevelLegendForm();
                if (owner != IntPtr.Zero) _instance.Show(new OwnerWindow(owner)); else _instance.Show();
            }
            _instance.Fill(rows, onlyWrong);
            if (!_instance.Visible) _instance.Show();
            _instance.Activate();
        }

        private LevelLegendForm()
        {
            Text = L.T("ModelProof – Colori per livello");
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(620, 420);
            ShowInTaskbar = false;
            Padding = new Padding(10);

            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, OwnerDraw = true, HideSelection = false };
            _list.Columns.Add(L.T("Colore"), 60);
            _list.Columns.Add(L.T("Livelli"), 290);
            _list.Columns.Add(L.T("Elementi"), 80, HorizontalAlignment.Right);
            _list.Columns.Add(L.T("Fuori fascia"), 100, HorizontalAlignment.Right);
            _list.DrawColumnHeader += (s, e) => e.DrawDefault = true;
            _list.DrawSubItem += (s, e) =>
            {
                if (e.ColumnIndex == 0)
                {
                    var r = (LevelLegendRow)e.Item.Tag;
                    e.DrawBackground();
                    var box = new Rectangle(e.Bounds.X + 6, e.Bounds.Y + 3, e.Bounds.Width - 12, e.Bounds.Height - 6);
                    using (var b = new SolidBrush(Color.FromArgb(r.R, r.G, r.B))) e.Graphics.FillRectangle(b, box);
                    e.Graphics.DrawRectangle(Pens.Gray, box);
                }
                else e.DrawDefault = true;
            };

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
            var close = new Button { Text = L.T("Chiudi"), AutoSize = true };
            close.Click += (s, e) => Close();
            var copy = new Button { Text = L.T("Copia ID fuori fascia"), AutoSize = true };
            copy.Click += (s, e) =>
            {
                var sel = _list.SelectedItems.Cast<ListViewItem>().Select(i => (LevelLegendRow)i.Tag).ToList();
                var ids = (sel.Count > 0 ? sel : _rows).SelectMany(r => r.WrongIds).Distinct().ToList();
                if (ids.Count == 0) return;
                try { Clipboard.SetText(string.Join(", ", ids)); } catch (Exception ex) { Log.Error("Copia", ex); }
            };
            buttons.Controls.Add(close);
            buttons.Controls.Add(copy);

            Controls.Add(_list);
            Controls.Add(buttons);
            CancelButton = close;
            UiTheme.Apply(this);
        }

        private void Fill(List<LevelLegendRow> rows, bool onlyWrong)
        {
            _rows = rows;
            Text = onlyWrong ? L.T("ModelProof – Elementi fuori dalla fascia del loro livello") : L.T("ModelProof – Colori per livello");
            _list.BeginUpdate();
            _list.Columns[0].Width = onlyWrong ? 0 : 60;   // con le sole incongruenze la vista è rossa/grigia
            _list.Items.Clear();
            for (int i = rows.Count - 1; i >= 0; i--)   // dall'alto in basso, come i piani
            {
                LevelLegendRow r = rows[i];
                var it = new ListViewItem("") { Tag = r };
                it.SubItems.Add(r.Name);
                it.SubItems.Add(r.Count.ToString());
                it.SubItems.Add(r.Wrong.ToString());
                if (r.Wrong > 0) it.ForeColor = Color.FromArgb(190, 40, 40);
                _list.Items.Add(it);
            }
            _list.EndUpdate();
        }
    }
}

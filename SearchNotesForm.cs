using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// «Cerca»: trova un ID (o un testo) nelle annotazioni di tutte le voci e nella colonna dei commenti dell'Excel, per
    /// vedere dove è già stato scritto e cosa, prima di aggiungere un'altra annotazione. Doppio clic = vai alla voce.
    /// </summary>
    internal sealed class SearchNotesForm : MpForm
    {
        private readonly ChecklistNotes _notes;
        private readonly ChecklistXlsx _xlsx;
        private readonly List<ChecklistItem> _items;
        private readonly TextBox _query;
        private readonly ListView _list;
        private readonly Label _count;

        /// <summary>Voce scelta (doppio clic o «Vai alla voce»); null = chiuso senza scegliere.</summary>
        public string PickedVoce;
        /// <summary>Annotazione scelta (null se il risultato era il testo dell'Excel).</summary>
        public NoteEntry PickedEntry;

        private sealed class Hit
        {
            public string Voce;
            public NoteEntry Entry;
        }

        public SearchNotesForm(ChecklistNotes notes, ChecklistXlsx xlsx, List<ChecklistItem> items, string initial)
        {
            _notes = notes;
            _xlsx = xlsx;
            _items = items ?? new List<ChecklistItem>();
            Text = L.T("ModelProof – Cerca nelle annotazioni");
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(900, 440);
            MinimumSize = new Size(560, 260);
            ShowInTaskbar = false;
            BackColor = UiTheme.Panel;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12), BackColor = UiTheme.Panel };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var help = new Label
            {
                Text = L.T("ID o testo da cercare in tutte le voci: annotazioni del plugin e commenti già nell'Excel. Più ID separati da spazio o virgola. Doppio clic: vai alla voce."),
                AutoSize = true, MaximumSize = new Size(860, 0), ForeColor = UiTheme.Muted, Margin = new Padding(0, 0, 0, 6)
            };
            root.Controls.Add(help);
            _query = new TextBox { Dock = DockStyle.Fill, Text = initial ?? "", Font = new Font("Segoe UI", 10f), Margin = new Padding(0, 0, 0, 6) };
            root.Controls.Add(_query);
            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true, BorderStyle = BorderStyle.None };
            _list.Columns.Add(L.T("Voce"), 60);
            _list.Columns.Add(L.T("Dove"), 90);
            _list.Columns.Add(L.T("File"), 70);
            _list.Columns.Add(L.T("Tema"), 170);
            _list.Columns.Add(L.T("Testo"), 380);
            _list.Columns.Add(L.T("Scritta"), 70);
            root.Controls.Add(UiTheme.FillCard(_list));
            var foot = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0, 8, 0, 0) };
            var go = new RoundButton { Text = L.T("Vai alla voce"), AutoSize = true };
            var close = new RoundButton { Text = L.T("Chiudi"), AutoSize = true };
            _count = new Label { AutoSize = true, ForeColor = UiTheme.Muted, Margin = new Padding(0, 6, 0, 0) };   // barra di stato
            foot.Controls.Add(go); foot.Controls.Add(close);
            root.Controls.Add(foot);
            root.Controls.Add(_count);
            Controls.Add(root);
            UiTheme.FitWidth(help, root);
            UiTheme.FitWidth(foot, root);
            UiTheme.Apply(this, go);

            _query.TextChanged += (s, e) => Fill();
            _query.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Pick(); }
                else if (e.KeyCode == Keys.Down && _list.Items.Count > 0) { e.SuppressKeyPress = true; _list.Focus(); _list.Items[0].Selected = true; }
            };
            _list.DoubleClick += (s, e) => Pick();
            _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Pick(); } };
            go.Click += (s, e) => Pick();
            close.Click += (s, e) => Close();
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            _list.SizeChanged += (s, e) => FitColumns();
            Shown += (s, e) => { FitColumns(); _query.Focus(); _query.SelectAll(); };
            Fill();
        }

        private void FitColumns()
        {
            int others = 0;
            for (int i = 0; i < _list.Columns.Count; i++) if (i != 4) others += _list.Columns[i].Width;
            _list.Columns[4].Width = Math.Max(150, _list.ClientSize.Width - others - 4);
        }

        /// <summary>Parole cercate: numeri interi (ID, non dentro numeri più lunghi) o testo (maiuscole indifferenti).</summary>
        private static List<Func<string, bool>> Matchers(string query)
        {
            var list = new List<Func<string, bool>>();
            foreach (string raw in (query ?? "").Split(new[] { ' ', ',', ';', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = raw.Trim();
                if (t.Length == 0) continue;
                if (t.All(char.IsDigit))
                {
                    var rx = new Regex("(?<!\\d)" + t + "(?!\\d)");
                    list.Add(s => s != null && rx.IsMatch(s));
                }
                else list.Add(s => s != null && s.IndexOf(t, StringComparison.CurrentCultureIgnoreCase) >= 0);
            }
            return list;
        }

        private int VocePos(string voce)
        {
            int i = _items.FindIndex(x => x.Id == voce);
            return i < 0 ? int.MaxValue : i;
        }

        private void Fill()
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            var match = Matchers(_query.Text);
            int found = 0;
            if (match.Count > 0)
            {
                Func<string, bool> any = s => match.Any(m => m(s));
                // annotazioni del plugin
                if (_notes != null)
                    foreach (NoteEntry e in _notes.Entries.Where(x => any(x.Text) || any(x.Theme)).OrderBy(x => VocePos(x.Voce)).ThenBy(x => x.Order))
                    {
                        var it = new ListViewItem(new[] { e.Voce, L.T("annotazione"), e.File, e.Theme, e.Text, e.Written ? L.T("sì") : L.T("da scrivere") })
                        { Tag = new Hit { Voce = e.Voce, Entry = e }, ToolTipText = e.Text };
                        if (!e.Written) it.ForeColor = Color.FromArgb(24, 95, 165);
                        _list.Items.Add(it);
                        found++;
                    }
                // testo già nella colonna dei commenti dell'Excel (scritto dal plugin o a mano)
                if (_xlsx != null)
                    foreach (ChecklistItem item in _xlsx.Items)
                    {
                        string cell;
                        try { cell = _xlsx.GetText(item.Row, "M") ?? ""; } catch (Exception) { continue; }
                        if (cell.Length == 0) continue;
                        foreach (string part in Parts(cell))
                        {
                            if (!any(part)) continue;
                            var it = new ListViewItem(new[] { item.Id, L.T("Excel"), "", "", part, "" })
                            { Tag = new Hit { Voce = item.Id }, ToolTipText = cell, ForeColor = UiTheme.Muted };
                            _list.Items.Add(it);
                            found++;
                        }
                    }
            }
            _list.EndUpdate();
            _count.Text = match.Count == 0 ? "" : found == 0 ? L.T("Nessun risultato: l'ID non è ancora in nessuna annotazione.") : L.F("{0} risultati", found);
        }

        /// <summary>Pezzi della cella: righe, e nelle righe lunghe le parti separate da «;» (es. «Tema (muri ID: …)»).</summary>
        private static IEnumerable<string> Parts(string cell)
        {
            foreach (string line in cell.Replace("\r", "").Split('\n'))
            {
                string l = line.Trim();
                if (l.Length == 0) continue;
                if (l.Length <= 160) { yield return l; continue; }
                // le parentesi dei temi contengono «;»: si spezza solo fuori dalle parentesi
                int depth = 0, start = 0;
                for (int i = 0; i < l.Length; i++)
                {
                    char c = l[i];
                    if (c == '(') depth++;
                    else if (c == ')' && depth > 0) depth--;
                    else if (c == ';' && depth == 0)
                    {
                        string p = l.Substring(start, i - start + 1).Trim();
                        if (p.Length > 0) yield return p;
                        start = i + 1;
                    }
                }
                string rest = l.Substring(start).Trim();
                if (rest.Length > 0) yield return rest;
            }
        }

        private void Pick()
        {
            if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0) _list.Items[0].Selected = true;
            if (_list.SelectedItems.Count == 0) return;
            var h = (Hit)_list.SelectedItems[0].Tag;
            PickedVoce = h.Voce;
            PickedEntry = h.Entry;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}

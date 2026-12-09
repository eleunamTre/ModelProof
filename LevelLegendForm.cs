using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Legenda di «Colora per livello» (resta aperta accanto a Revit). Sopra: colore di ogni piano, elementi associati e
    /// quanti hanno la base al piano di un altro livello (clic su un piano = elenco solo di quel piano). Sotto: gli
    /// elementi fuori fascia, con una casella ciascuno: si tolgono le spunte a quelli da escludere e si copiano gli ID
    /// spuntati (separati da virgola, per «Seleziona per ID»). Selezionando righe gli elementi si selezionano in Revit;
    /// doppio clic li inquadra.
    /// </summary>
    internal sealed class LevelLegendForm : MpForm
    {
        private static LevelLegendForm _instance;
        private readonly ListView _bands;
        private readonly ListView _items;
        private readonly Label _status;
        private readonly Timer _selectTimer = new Timer { Interval = 300 };
        private List<LevelLegendRow> _rows = new List<LevelLegendRow>();
        private HashSet<long> _excluded = new HashSet<long>();
        private string _docKey = "";
        private bool _filling;
        private string[] _itemHeaders;
        // ordinamento dell'elenco: colonne in ordine di importanza (colonna, crescente); clic = solo quella colonna,
        // Maiusc/Ctrl+clic = aggiunge la colonna
        private readonly List<KeyValuePair<int, bool>> _sort = new List<KeyValuePair<int, bool>>();

        /// <summary>Ultima analisi di ogni progetto (con le esclusioni), per riaprirla senza ricalcolare.</summary>
        private sealed class Saved
        {
            public List<LevelLegendRow> Rows;
            public bool OnlyWrong;
            public readonly HashSet<long> Excluded = new HashSet<long>();
        }
        private static readonly Dictionary<string, Saved> Last = new Dictionary<string, Saved>(StringComparer.OrdinalIgnoreCase);

        public static bool HasLast(string documentKey)
        {
            return documentKey != null && Last.ContainsKey(documentKey);
        }

        /// <summary>Nuova analisi: si mostra con le esclusioni salvate per il progetto.</summary>
        public static void ShowLegend(List<LevelLegendRow> rows, bool onlyWrong, string documentKey, IntPtr owner)
        {
            var saved = new Saved { Rows = rows, OnlyWrong = onlyWrong };
            saved.Excluded.UnionWith(LevelExclusions.Load(documentKey));
            Last[documentKey ?? ""] = saved;
            Open(saved, documentKey, owner);
        }

        /// <summary>Riapre l'ultima analisi del progetto, con le esclusioni fatte.</summary>
        public static void ShowLast(string documentKey, IntPtr owner)
        {
            Saved saved;
            if (Last.TryGetValue(documentKey ?? "", out saved)) Open(saved, documentKey, owner);
        }

        private static void Open(Saved saved, string documentKey, IntPtr owner)
        {
            if (_instance == null || _instance.IsDisposed)
            {
                _instance = new LevelLegendForm();
                if (owner != IntPtr.Zero) _instance.Show(new OwnerWindow(owner)); else _instance.Show();
            }
            _instance._excluded = saved.Excluded;
            _instance.Fill(saved.Rows, saved.OnlyWrong, documentKey);
            if (!_instance.Visible) _instance.Show();
            _instance.BringBack();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // chiudendo si nasconde soltanto: l'analisi resta e si riapre da «Colora per livello»
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
            base.OnFormClosing(e);
        }

        private LevelLegendForm()
        {
            Text = L.T("ModelProof – Colori per livello");
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(900, 620);
            MinimumSize = new Size(600, 400);
            ShowInTaskbar = false;
            Padding = new Padding(10);

            _bands = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, OwnerDraw = true, HideSelection = false };
            _bands.Columns.Add(L.T("Colore"), 60);
            _bands.Columns.Add(L.T("Livelli"), 380);
            _bands.Columns.Add(L.T("Elementi"), 80, HorizontalAlignment.Right);
            _bands.Columns.Add(L.T("Fuori fascia"), 100, HorizontalAlignment.Right);
            _bands.Columns.Add(L.T("Avvisi"), 80, HorizontalAlignment.Right);
            _bands.DrawColumnHeader += (s, e) => e.DrawDefault = true;
            _bands.DrawSubItem += (s, e) =>
            {
                if (e.ColumnIndex == 0)
                {
                    var r = (LevelLegendRow)e.Item.Tag;
                    e.DrawBackground();
                    if (e.Bounds.Width < 14) return;
                    var box = new Rectangle(e.Bounds.X + 6, e.Bounds.Y + 3, e.Bounds.Width - 12, e.Bounds.Height - 6);
                    using (var b = new SolidBrush(Color.FromArgb(r.R, r.G, r.B))) e.Graphics.FillRectangle(b, box);
                    e.Graphics.DrawRectangle(Pens.Gray, box);
                }
                else e.DrawDefault = true;
            };
            _bands.SelectedIndexChanged += (s, e) => FillItems();

            _items = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, CheckBoxes = true, HideSelection = false };
            _items.Columns.Add("ID", 100, HorizontalAlignment.Right);
            _items.Columns.Add(L.T("Categoria"), 150);
            _items.Columns.Add(L.T("Famiglia / tipo"), 260);
            _items.Columns.Add(L.T("Livello associato"), 150);
            _items.Columns.Add(L.T("Piano reale"), 150);
            _items.Columns.Add(L.T("Motivo"), 280);
            _itemHeaders = _items.Columns.Cast<ColumnHeader>().Select(h => h.Text).ToArray();
            _items.ColumnClick += (s, e) =>
            {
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
                for (int c = 0; c < _items.Columns.Count; c++)
                {
                    int k = _sort.FindIndex(x => x.Key == c);
                    _items.Columns[c].Text = _itemHeaders[c] + (k < 0 ? "" : (_sort[k].Value ? " ▲" : " ▼") + (_sort.Count > 1 ? (k + 1).ToString() : ""));
                }
                FillItems();
            };
            _items.ItemChecked += (s, e) =>
            {
                if (_filling) return;
                long id = ((LevelWrongItem)e.Item.Tag).Id;
                if (e.Item.Checked) _excluded.Remove(id); else _excluded.Add(id);
                LevelExclusions.Save(_docKey, _excluded);   // le esclusioni si ricordano per il progetto
                UpdateStatus();
            };
            _selectTimer.Tick += (s, e) => { _selectTimer.Stop(); ShowInRevit(ShowMode.Select); };
            _items.SelectedIndexChanged += (s, e) => { if (_filling) return; _selectTimer.Stop(); _selectTimer.Start(); };
            _items.DoubleClick += (s, e) => ShowInRevit(ShowMode.Zoom);
            _items.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.C) { CopyChecked(); e.Handled = true; }
                else if (e.Control && e.KeyCode == Keys.A) { foreach (ListViewItem it in _items.Items) it.Selected = true; e.Handled = true; }
            };
            var menu = new ContextMenuStrip();
            menu.Items.Add(L.T("Escludi le righe selezionate"), null, (s, e) => SetChecked(_items.SelectedItems.Cast<ListViewItem>(), false));
            menu.Items.Add(L.T("Includi le righe selezionate"), null, (s, e) => SetChecked(_items.SelectedItems.Cast<ListViewItem>(), true));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Copia ID spuntati"), null, (s, e) => CopyChecked());
            menu.Items.Add(L.T("Inquadra"), null, (s, e) => ShowInRevit(ShowMode.Zoom));
            _items.ContextMenuStrip = menu;

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(_bands);
            split.Panel2.Controls.Add(_items);
            Shown += (s, e) => { try { split.SplitterDistance = Math.Max(110, split.Height / 3); } catch { } };

            _status = new Label { AutoSize = true, Dock = DockStyle.Top, ForeColor = UiTheme.Muted, Padding = new Padding(0, 0, 0, 6) };

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
            var close = new Button { Text = L.T("Chiudi"), AutoSize = true };
            close.Click += (s, e) => Hide();
            var copy = new Button { Text = L.T("Copia ID spuntati"), AutoSize = true };
            copy.Click += (s, e) => CopyChecked();
            var none = new Button { Text = L.T("Togli tutte le spunte"), AutoSize = true };
            none.Click += (s, e) => SetChecked(_items.Items.Cast<ListViewItem>(), false);
            var all = new Button { Text = L.T("Spunta tutti"), AutoSize = true };
            all.Click += (s, e) => SetChecked(_items.Items.Cast<ListViewItem>(), true);
            var forget = new Button { Text = L.T("Azzera esclusioni salvate"), AutoSize = true };
            forget.Click += (s, e) =>
            {
                if (MessageBox.Show(this, L.F("Togliere tutte le {0} esclusioni salvate per questo progetto?", _excluded.Count), Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                _excluded.Clear();
                LevelExclusions.Save(_docKey, _excluded);
                FillItems();
            };
            buttons.Controls.Add(close);
            buttons.Controls.Add(copy);
            buttons.Controls.Add(none);
            buttons.Controls.Add(all);
            buttons.Controls.Add(forget);

            Controls.Add(split);
            Controls.Add(_status);
            Controls.Add(buttons);
            CancelButton = close;
            UiTheme.Apply(this);
        }

        private void Fill(List<LevelLegendRow> rows, bool onlyWrong, string documentKey)
        {
            _rows = rows;
            _docKey = documentKey ?? "";
            Text = onlyWrong ? L.T("ModelProof – Elementi fuori dalla fascia del loro livello") : L.T("ModelProof – Colori per livello");
            _bands.BeginUpdate();
            _bands.Columns[0].Width = onlyWrong ? 0 : 60;   // con le sole incongruenze la vista è rossa/grigia
            _bands.Items.Clear();
            for (int i = rows.Count - 1; i >= 0; i--)   // dall'alto in basso, come i piani
            {
                LevelLegendRow r = rows[i];
                var it = new ListViewItem("") { Tag = r };
                it.SubItems.Add(r.Name);
                it.SubItems.Add(r.Count.ToString());
                it.SubItems.Add(r.Wrong.ToString());
                it.SubItems.Add(r.Warnings.ToString());
                if (r.Wrong > 0) it.ForeColor = Color.FromArgb(190, 40, 40);
                else if (r.Warnings > 0) it.ForeColor = Color.FromArgb(160, 90, 0);
                _bands.Items.Add(it);
            }
            _bands.EndUpdate();
            FillItems();
        }

        /// <summary>Elementi fuori fascia dei piani selezionati sopra (tutti se nessuno); le esclusioni restano.</summary>
        private void FillItems()
        {
            var sel = _bands.SelectedItems.Cast<ListViewItem>().Select(i => (LevelLegendRow)i.Tag).ToList();
            IEnumerable<LevelWrongItem> list = (sel.Count > 0 ? sel : _rows).SelectMany(r => r.WrongItems);
            IOrderedEnumerable<LevelWrongItem> ordered = null;
            foreach (var k in _sort)
            {
                if (k.Key == 0)
                {
                    Func<LevelWrongItem, long> key = w => w.Id;
                    ordered = ordered == null ? (k.Value ? list.OrderBy(key) : list.OrderByDescending(key)) : (k.Value ? ordered.ThenBy(key) : ordered.ThenByDescending(key));
                }
                else
                {
                    int col = k.Key;
                    Func<LevelWrongItem, string> key = w => col == 1 ? w.Category : col == 2 ? w.FamilyType : col == 3 ? w.Level : col == 4 ? w.Storey : w.Reason;
                    StringComparer cmp = StringComparer.CurrentCultureIgnoreCase;
                    ordered = ordered == null ? (k.Value ? list.OrderBy(key, cmp) : list.OrderByDescending(key, cmp)) : (k.Value ? ordered.ThenBy(key, cmp) : ordered.ThenByDescending(key, cmp));
                }
            }
            if (ordered != null) list = ordered;
            _filling = true;
            _items.BeginUpdate();
            _items.Items.Clear();
            foreach (LevelWrongItem w in list)
            {
                var it = new ListViewItem(w.Id.ToString()) { Tag = w, Checked = !_excluded.Contains(w.Id) };
                it.SubItems.Add(w.Category);
                it.SubItems.Add(w.FamilyType);
                it.SubItems.Add(w.Level);
                it.SubItems.Add(w.Storey);
                it.SubItems.Add(w.Reason);
                if (w.Reason.Length > 0 && w.Reason != L.T("fuori dal piano del livello")) it.ForeColor = Color.FromArgb(160, 90, 0);
                _items.Items.Add(it);
            }
            _items.EndUpdate();
            _filling = false;
            UpdateStatus();
        }

        private void SetChecked(IEnumerable<ListViewItem> rows, bool check)
        {
            _filling = true;   // un solo salvataggio alla fine
            try
            {
                foreach (ListViewItem it in rows.ToList())
                {
                    it.Checked = check;
                    long id = ((LevelWrongItem)it.Tag).Id;
                    if (check) _excluded.Remove(id); else _excluded.Add(id);
                }
            }
            finally { _filling = false; }
            LevelExclusions.Save(_docKey, _excluded);
            UpdateStatus();
        }

        private List<long> CheckedIds()
        {
            return _items.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => ((LevelWrongItem)i.Tag).Id).Distinct().ToList();
        }

        private void CopyChecked()
        {
            List<long> ids = CheckedIds();
            if (ids.Count == 0) return;
            try { Clipboard.SetText(string.Join(", ", ids)); } catch (Exception ex) { Log.Error("Copia", ex); }
            _status.Text = L.F("Copiati {0} ID (separati da virgola, per «Seleziona per ID»).", ids.Count);
        }

        private void ShowInRevit(ShowMode mode)
        {
            var ids = _items.SelectedItems.Cast<ListViewItem>().Select(i => ((LevelWrongItem)i.Tag).Id).ToList();
            if (ids.Count == 0 || _docKey.Length == 0) return;
            _lastSent = new HashSet<long>(ids);
            ShowElementHandler.Request(_docKey, ids, mode);
        }

        private HashSet<long> _lastSent = new HashSet<long>();

        /// <summary>
        /// Selezione cambiata in Revit: si selezionano le righe degli stessi elementi (se sono nell'elenco mostrato) e si
        /// porta in vista la prima. Si ignora la selezione fatta da questa finestra.
        /// </summary>
        public static void SyncFromRevit(string documentKey, ICollection<long> ids)
        {
            LevelLegendForm f = _instance;
            if (f == null || f.IsDisposed || !f.Visible || ids == null || ids.Count == 0) return;
            if (!string.Equals(f._docKey, documentKey, StringComparison.OrdinalIgnoreCase)) return;
            if (f._lastSent.SetEquals(ids)) return;
            var set = new HashSet<long>(ids);
            var hits = f._items.Items.Cast<ListViewItem>().Where(it => set.Contains(((LevelWrongItem)it.Tag).Id)).ToList();
            if (hits.Count == 0) return;
            f._filling = true;
            try
            {
                f._items.SelectedItems.Clear();
                foreach (ListViewItem it in hits) it.Selected = true;
                hits[0].Focused = true;
                hits[0].EnsureVisible();
            }
            finally { f._filling = false; }
        }

        private void UpdateStatus()
        {
            int total = _items.Items.Count, on = CheckedIds().Count;
            _status.Text = total == 0
                ? L.T("Nessun elemento fuori dalla fascia del suo livello.")
                : L.F("{0} elementi fuori fascia, {1} spuntati. Togli la spunta a quelli da escludere, poi «Copia ID spuntati». Selezionando righe gli elementi si selezionano in Revit; doppio clic li inquadra.", total, on)
                  + " " + L.F("Esclusioni salvate per il progetto: {0}.", _excluded.Count);
        }
    }
}

namespace ModelProof
{
    /// <summary>
    /// Elementi esclusi dall'analisi dei livelli (fuori fascia ma corretti), ricordati per ogni progetto anche dopo la
    /// chiusura di Revit: %LOCALAPPDATA%\ModelProof\livelli\&lt;nome del file&gt;_&lt;codice del percorso&gt;.txt, un ID per riga.
    /// </summary>
    internal static class LevelExclusions
    {
        private static string PathFor(string documentKey, string kind)
        {
            string key = documentKey ?? "";
            string name = System.IO.Path.GetFileNameWithoutExtension(key);
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            uint h = 2166136261;
            foreach (char c in key.ToLowerInvariant()) { h ^= c; h *= 16777619; }
            return System.IO.Path.Combine(Log.Folder, kind, name + "_" + h.ToString("x8") + ".txt");
        }

        /// <summary>Esclusioni salvate di un'analisi («kind»: livelli, contatto muri, perimetri…) per il progetto.</summary>
        public static HashSet<long> Load(string documentKey, string kind = "livelli")
        {
            var set = new HashSet<long>();
            try
            {
                string p = PathFor(documentKey, kind);
                if (!System.IO.File.Exists(p)) return set;
                foreach (string line in System.IO.File.ReadAllLines(p))
                {
                    long id;
                    if (long.TryParse(line.Trim(), out id)) set.Add(id);
                }
            }
            catch (Exception ex) { Log.Error("Esclusioni livelli", ex); }
            return set;
        }

        public static void Save(string documentKey, IEnumerable<long> ids, string kind = "livelli")
        {
            try
            {
                string p = PathFor(documentKey, kind);
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
                System.IO.File.WriteAllLines(p, ids.OrderBy(x => x).Select(x => x.ToString()));
            }
            catch (Exception ex) { Log.Error("Esclusioni livelli", ex); }
        }
    }
}

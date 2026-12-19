using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Risultati di un controllo geometrico del pannello «Geometria» (una finestra per controllo, accanto a Revit):
    /// elenco degli elementi con una casella ciascuno. Si tolgono le spunte a quelli che vanno bene così (esclusioni
    /// salvate per il progetto e per il controllo, anche dopo la chiusura di Revit) e si copiano gli ID spuntati.
    /// Ordinamento cliccando le intestazioni (Maiusc+clic per più colonne); selezionando righe gli elementi si
    /// selezionano in Revit, doppio clic crea un riquadro di sezione attorno al problema; selezionando in Revit si selezionano le righe.
    /// </summary>
    internal sealed class GeometryResultsForm : MpForm
    {
        public const string KindWallContact = "contatto_muri";
        public const string KindPerimeter = "perimetri";
        public const string KindWallJoins = "raccordi_muri";
        public const string KindVoids = "vuoti";

        private sealed class Saved
        {
            public string Title;
            public List<GeoItem> Items;
        }

        private static readonly Dictionary<string, Saved> Last = new Dictionary<string, Saved>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, GeometryResultsForm> Open = new Dictionary<string, GeometryResultsForm>();

        private readonly string _kind;
        private string _docKey = "";
        private List<GeoItem> _all = new List<GeoItem>();
        private HashSet<long> _excluded = new HashSet<long>();
        private Dictionary<long, string> _typeEx = new Dictionary<long, string>();   // tipo → base | sommita | entrambe
        private readonly ListView _list;
        private readonly Label _status;
        private readonly CheckBox _hideExcluded;
        private readonly Timer _selectTimer = new Timer { Interval = 300 };
        private readonly Timer _paintTimer = new Timer { Interval = 700 };   // ricolora la vista dopo le spunte
        private readonly string[] _headers;
        private readonly List<KeyValuePair<int, bool>> _sort = new List<KeyValuePair<int, bool>>();
        private HashSet<long> _lastSent = new HashSet<long>();
        private bool _filling;

        private static string LastKey(string kind, string doc) { return kind + "|" + (doc ?? ""); }

        public static bool HasLast(string kind, string documentKey) { return Last.ContainsKey(LastKey(kind, documentKey)); }

        public static void ShowResults(string kind, string title, List<GeoItem> items, string documentKey, IntPtr owner)
        {
            var s = new Saved { Title = title, Items = items };
            Last[LastKey(kind, documentKey)] = s;
            OpenForm(kind, s, documentKey, owner);
        }

        public static void ShowLast(string kind, string documentKey, IntPtr owner)
        {
            Saved s;
            if (Last.TryGetValue(LastKey(kind, documentKey), out s)) OpenForm(kind, s, documentKey, owner);
        }

        private static void OpenForm(string kind, Saved s, string documentKey, IntPtr owner)
        {
            GeometryResultsForm f;
            if (!Open.TryGetValue(kind, out f) || f.IsDisposed)
            {
                f = new GeometryResultsForm(kind);
                Open[kind] = f;
                if (owner != IntPtr.Zero) f.Show(new OwnerWindow(owner)); else f.Show();
            }
            f.Fill(s, documentKey);
            if (!f.Visible) f.Show();
            f.BringBack();
        }

        /// <summary>Esclusioni cambiate (finestra delle opzioni): la finestra aperta del controllo si aggiorna.</summary>
        public static void Reload(string kind, string documentKey)
        {
            GeometryResultsForm f;
            if (!Open.TryGetValue(kind, out f) || f.IsDisposed || !string.Equals(f._docKey, documentKey, StringComparison.OrdinalIgnoreCase)) return;
            f._excluded = LevelExclusions.Load(f._docKey, f._kind);
            f._typeEx = TypeExclusions.Load(f._docKey, f._kind);
            f.FillList();
            f.Repaint(false);
        }

        /// <summary>Selezione cambiata in Revit: si selezionano le righe degli stessi elementi nelle finestre aperte.</summary>
        public static void SyncFromRevit(string documentKey, ICollection<long> ids)
        {
            foreach (GeometryResultsForm f in Open.Values.ToList())
            {
                if (f == null || f.IsDisposed || !f.Visible || ids == null || ids.Count == 0) continue;
                if (!string.Equals(f._docKey, documentKey, StringComparison.OrdinalIgnoreCase) || f._lastSent.SetEquals(ids)) continue;
                var set = new HashSet<long>(ids);
                var hits = f._list.Items.Cast<ListViewItem>().Where(it => set.Contains(((GeoItem)it.Tag).Id)).ToList();
                if (hits.Count == 0) continue;
                f._filling = true;
                try
                {
                    f._list.SelectedItems.Clear();
                    foreach (ListViewItem it in hits) it.Selected = true;
                    hits[0].Focused = true;
                    hits[0].EnsureVisible();
                }
                finally { f._filling = false; }
            }
        }

        private GeometryResultsForm(string kind)
        {
            _kind = kind;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(980, 560);
            MinimumSize = new Size(600, 360);
            ShowInTaskbar = false;
            Padding = new Padding(10);

            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, CheckBoxes = true, HideSelection = false };
            _list.Columns.Add("ID", 100, HorizontalAlignment.Right);
            _list.Columns.Add(L.T("Categoria"), 140);
            _list.Columns.Add(L.T("Famiglia / tipo"), 260);
            _list.Columns.Add(L.T("Livello"), 140);
            _list.Columns.Add(L.T("Problema"), 380);
            _headers = _list.Columns.Cast<ColumnHeader>().Select(h => h.Text).ToArray();
            _list.ColumnClick += (s, e) =>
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
                for (int c = 0; c < _list.Columns.Count; c++)
                {
                    int k = _sort.FindIndex(x => x.Key == c);
                    _list.Columns[c].Text = _headers[c] + (k < 0 ? "" : (_sort[k].Value ? " ▲" : " ▼") + (_sort.Count > 1 ? (k + 1).ToString() : ""));
                }
                FillList();
            };
            _list.ItemChecked += (s, e) =>
            {
                if (_filling) return;
                long id = ((GeoItem)e.Item.Tag).Id;
                if (e.Item.Checked) _excluded.Remove(id); else _excluded.Add(id);
                e.Item.ForeColor = e.Item.Checked ? SystemColors.WindowText : UiTheme.Muted;
                // più righe dello stesso elemento (tratti del perimetro): l'esclusione vale per l'elemento, tutte uguali
                _filling = true;
                try
                {
                    foreach (ListViewItem other in _list.Items)
                        if (other != e.Item && ((GeoItem)other.Tag).Id == id && other.Checked != e.Item.Checked)
                        {
                            other.Checked = e.Item.Checked;
                            other.ForeColor = e.Item.ForeColor;
                        }
                }
                finally { _filling = false; }
                LevelExclusions.Save(_docKey, _excluded, _kind);
                UpdateStatus();
                _paintTimer.Stop(); _paintTimer.Start();
            };
            _selectTimer.Tick += (s, e) => { _selectTimer.Stop(); ShowInRevit(ShowMode.Select); };
            _paintTimer.Tick += (s, e) => { _paintTimer.Stop(); Repaint(false); };
            _list.SelectedIndexChanged += (s, e) => { if (_filling) return; _selectTimer.Stop(); _selectTimer.Start(); };
            // doppio clic: riquadro di sezione attorno al problema (con gli elementi citati) e zoom nella vista 3D
            _list.MouseDoubleClick += (s, e) => SectionBox();
            _list.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.C) { CopyChecked(); e.Handled = true; }
                else if (e.Control && e.KeyCode == Keys.A) { foreach (ListViewItem it in _list.Items) it.Selected = true; e.Handled = true; }
            };
            var menu = UiTheme.NewMenu();
            menu.Items.Add(L.T("Escludi le righe selezionate"), null, (s, e) => SetChecked(_list.SelectedItems.Cast<ListViewItem>(), false));
            menu.Items.Add(L.T("Includi le righe selezionate"), null, (s, e) => SetChecked(_list.SelectedItems.Cast<ListViewItem>(), true));
            if (kind == KindWallContact)
            {
                // esclusione per tipo: tutti i muri di quel tipo, per la base, la sommità o entrambe
                var byType = new ToolStripMenuItem(L.T("Escludi questo tipo"));
                byType.DropDownItems.Add(L.T("solo sommità"), null, (s, e) => SetTypeExclusion("sommita"));
                byType.DropDownItems.Add(L.T("solo base"), null, (s, e) => SetTypeExclusion("base"));
                byType.DropDownItems.Add(L.T("base e sommità"), null, (s, e) => SetTypeExclusion("entrambe"));
                byType.DropDownItems.Add(new ToolStripSeparator());
                byType.DropDownItems.Add(L.T("non escludere più il tipo"), null, (s, e) => SetTypeExclusion(null));
                menu.Items.Add(byType);
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Copia ID spuntati"), null, (s, e) => CopyChecked());
            menu.Items.Add(L.T("Riquadro di sezione attorno al problema"), null, (s, e) => SectionBox());
            menu.Items.Add(L.T("Togli riquadro di sezione"), null, (s, e) => ShowElementHandler.Request(_docKey, new long[0], ShowMode.ClearBox));
            menu.Items.Add(L.T("Inquadra"), null, (s, e) => ShowInRevit(ShowMode.Zoom));
            // elementi citati nel problema («vicino a … #ID»): selezione e copia
            var mentionSep = new ToolStripSeparator();
            var mentionSelect = new ToolStripMenuItem("", null, (s, e) => ShowWithMentioned(ShowMode.Select));
            var mentionOnly = new ToolStripMenuItem("", null, (s, e) => ShowMentionedOnly());
            var mentionCopy = new ToolStripMenuItem("", null, (s, e) =>
            {
                List<long> ids = Mentioned(_list.SelectedItems.Cast<ListViewItem>());
                try { Clipboard.SetText(string.Join(", ", ids)); } catch (Exception ex) { Log.Error("Copia", ex); }
                _status.Text = L.F("Copiati {0} ID (separati da virgola, per «Seleziona per ID»).", ids.Count);
            });
            menu.Items.AddRange(new ToolStripItem[] { mentionSep, mentionSelect, mentionOnly, mentionCopy });
            menu.Opening += (s, e) =>
            {
                List<long> ids = Mentioned(_list.SelectedItems.Cast<ListViewItem>());
                string list = ids.Count == 0 ? "" : (ids.Count <= 3 ? string.Join(", ", ids.Select(i => "#" + i)) : L.F("{0} elementi", ids.Count));
                mentionSep.Visible = mentionSelect.Visible = mentionOnly.Visible = mentionCopy.Visible = ids.Count > 0;
                mentionSelect.Text = L.F("Seleziona con l'elemento citato ({0})", list);
                mentionOnly.Text = L.F("Seleziona solo l'elemento citato ({0})", list);
                mentionCopy.Text = L.F("Copia ID dell'elemento citato ({0})", list);
            };
            _list.ContextMenuStrip = menu;

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
            _hideExcluded = new CheckBox { Text = L.T("Nascondi esclusi"), AutoSize = true, Margin = new Padding(0, 4, 16, 0) };
            _hideExcluded.CheckedChanged += (s, e) => FillList();
            _status = new Label { AutoSize = true, ForeColor = UiTheme.Muted, Margin = new Padding(0, 6, 0, 0) };
            top.Controls.Add(_hideExcluded);
            top.Controls.Add(_status);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
            var close = new Button { Text = L.T("Chiudi"), AutoSize = true };
            close.Click += (s, e) => Hide();
            var copy = new Button { Text = L.T("Copia ID spuntati"), AutoSize = true };
            copy.Click += (s, e) => CopyChecked();
            var none = new Button { Text = L.T("Togli tutte le spunte"), AutoSize = true };
            none.Click += (s, e) => SetChecked(_list.Items.Cast<ListViewItem>(), false);
            var all = new Button { Text = L.T("Spunta tutti"), AutoSize = true };
            all.Click += (s, e) => SetChecked(_list.Items.Cast<ListViewItem>(), true);
            var forget = new Button { Text = L.T("Azzera esclusioni salvate"), AutoSize = true };
            forget.Click += (s, e) =>
            {
                if (MessageBox.Show(this, L.F("Togliere tutte le {0} esclusioni salvate per questo progetto?", _excluded.Count), Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                _excluded.Clear();
                LevelExclusions.Save(_docKey, _excluded, _kind);
                _typeEx.Clear();
                TypeExclusions.Save(_docKey, _kind, _typeEx);
                FillList();
                Repaint(false);
            };
            buttons.Controls.Add(close);
            buttons.Controls.Add(copy);
            buttons.Controls.Add(none);
            buttons.Controls.Add(all);
            buttons.Controls.Add(forget);

            Controls.Add(_list);
            Controls.Add(top);
            Controls.Add(buttons);
            CancelButton = close;
            UiTheme.Apply(this);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
            base.OnFormClosing(e);
        }

        private void Fill(Saved s, string documentKey)
        {
            Text = "ModelProof – " + s.Title;
            _docKey = documentKey ?? "";
            _all = s.Items;
            _excluded = LevelExclusions.Load(_docKey, _kind);
            _typeEx = TypeExclusions.Load(_docKey, _kind);
            FillList();
            Repaint(true);
        }

        /// <summary>
        /// Vista 3D del controllo in Revit: rossi solo gli elementi ancora segnalati qui (non esclusi a mano né per tipo),
        /// così la vista e l'elenco coincidono.
        /// </summary>
        private void Repaint(bool activate)
        {
            if (_all == null) return;
            // vuoti: si colorano gli elementi tagliati (il vuoto non si vede)
            IEnumerable<GeoItem> shown = _all.Where(g => !CoveredByType(g) && !_excluded.Contains(g.Id));
            GeometryPaint.Request(_kind, _docKey, shown.SelectMany(g => g.Cut != null && g.Cut.Length > 0 ? g.Cut.Concat(new[] { g.Id }) : new[] { g.Id }).Distinct(), activate);
        }

        private void FillList()
        {
            IEnumerable<GeoItem> list = _all.Where(g => !CoveredByType(g));   // esclusi per tipo: non si mostrano
            if (_hideExcluded.Checked) list = list.Where(g => !_excluded.Contains(g.Id));
            IOrderedEnumerable<GeoItem> ordered = null;
            foreach (var k in _sort)
            {
                int col = k.Key;
                if (col == 0 || col == 4)
                {
                    Func<GeoItem, double> key = g => col == 0 ? g.Id : g.Measure;
                    ordered = ordered == null ? (k.Value ? list.OrderBy(key) : list.OrderByDescending(key)) : (k.Value ? ordered.ThenBy(key) : ordered.ThenByDescending(key));
                }
                else
                {
                    Func<GeoItem, string> key = g => col == 1 ? g.Category : col == 2 ? g.FamilyType : g.Level;
                    StringComparer cmp = StringComparer.CurrentCultureIgnoreCase;
                    ordered = ordered == null ? (k.Value ? list.OrderBy(key, cmp) : list.OrderByDescending(key, cmp)) : (k.Value ? ordered.ThenBy(key, cmp) : ordered.ThenByDescending(key, cmp));
                }
            }
            if (ordered != null) list = ordered;

            _filling = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (GeoItem g in list)
            {
                bool on = !_excluded.Contains(g.Id);
                var it = new ListViewItem(g.Id.ToString()) { Tag = g, Checked = on, ForeColor = on ? SystemColors.WindowText : UiTheme.Muted };
                it.SubItems.Add(g.Category);
                it.SubItems.Add(g.FamilyType);
                it.SubItems.Add(g.Level);
                it.SubItems.Add(g.Problem);
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            _filling = false;
            UpdateStatus();
        }

        /// <summary>Il problema dell'elemento è solo sul lato (o sui lati) esclusi per il suo tipo.</summary>
        private bool CoveredByType(GeoItem g)
        {
            string m;
            if (g.TypeId < 0 || !_typeEx.TryGetValue(g.TypeId, out m)) return false;
            bool below = g.Below <= 0 || m == "base" || m == "entrambe";
            bool above = g.Above <= 0 || m == "sommita" || m == "entrambe";
            return below && above;
        }

        private void SetTypeExclusion(string mode)
        {
            var types = _list.SelectedItems.Cast<ListViewItem>().Select(i => ((GeoItem)i.Tag).TypeId).Where(id => id >= 0).Distinct().ToList();
            if (types.Count == 0) return;
            foreach (long t in types) { if (mode == null) _typeEx.Remove(t); else _typeEx[t] = mode; }
            TypeExclusions.Save(_docKey, _kind, _typeEx);
            FillList();
            Repaint(false);
        }

        private void SetChecked(IEnumerable<ListViewItem> rows, bool check)
        {
            _filling = true;
            try
            {
                foreach (ListViewItem it in rows.ToList())
                {
                    it.Checked = check;
                    it.ForeColor = check ? SystemColors.WindowText : UiTheme.Muted;
                    long id = ((GeoItem)it.Tag).Id;
                    if (check) _excluded.Remove(id); else _excluded.Add(id);
                }
            }
            finally { _filling = false; }
            LevelExclusions.Save(_docKey, _excluded, _kind);
            UpdateStatus();
            Repaint(false);
        }

        private void CopyChecked()
        {
            var ids = _list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => ((GeoItem)i.Tag).Id).Distinct().ToList();
            if (ids.Count == 0) return;
            try { Clipboard.SetText(string.Join(", ", ids)); } catch (Exception ex) { Log.Error("Copia", ex); }
            _status.Text = L.F("Copiati {0} ID (separati da virgola, per «Seleziona per ID»).", ids.Count);
        }

        /// <summary>ID citati nel testo del problema delle righe (es. «vicino a WA.xx #12345»), senza doppioni.</summary>
        private static List<long> Mentioned(IEnumerable<ListViewItem> rows)
        {
            var ids = new List<long>();
            foreach (ListViewItem it in rows)
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(((GeoItem)it.Tag).Problem ?? "", @"#(\d+)"))
                {
                    long v;
                    if (long.TryParse(m.Groups[1].Value, out v) && !ids.Contains(v)) ids.Add(v);
                }
            return ids;
        }

        /// <summary>Seleziona (o inquadra) gli elementi delle righe insieme a quelli citati nel problema.</summary>
        private void ShowWithMentioned(ShowMode mode)
        {
            var rows = _list.SelectedItems.Cast<ListViewItem>().ToList();
            var ids = rows.Select(i => ((GeoItem)i.Tag).Id).Concat(Mentioned(rows)).Distinct().ToList();
            if (ids.Count == 0 || _docKey.Length == 0) return;
            _lastSent = new HashSet<long>(ids);
            ShowElementHandler.Request(_docKey, ids, mode);
        }

        private void SectionBox()
        {
            var rows = _list.SelectedItems.Cast<ListViewItem>().ToList();
            var ids = rows.Select(i => ((GeoItem)i.Tag).Id).Distinct().ToList();
            if (ids.Count == 0 || _docKey.Length == 0) return;
            GeoItem one = rows.Count == 1 ? (GeoItem)rows[0].Tag : null;
            if (one != null && one.Box != null)
            {
                // tratto libero del perimetro: riquadro sul tratto e il tratto disegnato (senza isolare il muro citato)
                _lastSent = new HashSet<long>(ids);
                ShowElementHandler.PreviewPath = one.Path;
                ShowElementHandler.Request(_docKey, ids, ShowMode.SectionBox, null, one.Box);
                return;
            }
            ShowElementHandler.PreviewPath = null;
            List<long> others = Mentioned(rows);
            _lastSent = new HashSet<long>(ids.Concat(others));
            double[] spot = rows.Count == 1 ? ((GeoItem)rows[0].Tag).Spot : null;
            ShowElementHandler.Request(_docKey, ids, ShowMode.SectionBox, others, spot);
        }

        private void ShowMentionedOnly()
        {
            List<long> ids = Mentioned(_list.SelectedItems.Cast<ListViewItem>());
            if (ids.Count == 0 || _docKey.Length == 0) return;
            _lastSent = new HashSet<long>(ids);
            ShowElementHandler.Request(_docKey, ids, ShowMode.Select);
        }

        private void ShowInRevit(ShowMode mode)
        {
            // vuoti: con il vuoto anche gli elementi che taglia
            var ids = _list.SelectedItems.Cast<ListViewItem>().Select(i => (GeoItem)i.Tag)
                .SelectMany(g => g.Cut != null ? new[] { g.Id }.Concat(g.Cut) : new[] { g.Id }).Distinct().ToList();
            if (ids.Count == 0 || _docKey.Length == 0) return;
            _lastSent = new HashSet<long>(ids);
            ShowElementHandler.Request(_docKey, ids, mode);
        }

        private void UpdateStatus()
        {
            // elementi, non righe (il perimetro ha una riga per tratto libero)
            int total = _all.Where(g => !CoveredByType(g)).Select(g => g.Id).Distinct().Count(),
                excluded = _all.Where(g => !CoveredByType(g) && _excluded.Contains(g.Id)).Select(g => g.Id).Distinct().Count();
            _status.Text = total == 0
                ? L.T("Nessun problema trovato.")
                : L.F("{0} elementi segnalati, {1} esclusi (salvati per il progetto). Togli la spunta a quelli che vanno bene; selezionando righe gli elementi si selezionano in Revit, doppio clic: riquadro di sezione attorno al problema.", total, excluded);
            if (_typeEx.Count > 0) _status.Text += " " + L.F("Tipi esclusi: {0}.", _typeEx.Count);
        }
    }
}

namespace ModelProof
{
    /// <summary>
    /// Tipi esclusi da un controllo geometrico per un progetto (es. rivestimenti esclusi per la sommità): un file per
    /// progetto e controllo accanto alle esclusioni per elemento, una riga «idTipo;base|sommita|entrambe».
    /// </summary>
    internal static class TypeExclusions
    {
        public static Dictionary<long, string> Load(string documentKey, string kind)
        {
            var map = new Dictionary<long, string>();
            foreach (long packed in LevelExclusions.Load(documentKey, kind + "_tipi"))
            {
                long id = packed / 4;
                int m = (int)(packed % 4);
                map[id] = m == 1 ? "base" : m == 2 ? "sommita" : "entrambe";
            }
            return map;
        }

        public static void Save(string documentKey, string kind, Dictionary<long, string> map)
        {
            // stesso formato delle esclusioni per elemento: un numero per riga (id del tipo × 4 + lato)
            LevelExclusions.Save(documentKey, map.Select(kv => kv.Key * 4 + (kv.Value == "base" ? 1 : kv.Value == "sommita" ? 2 : 3)), kind + "_tipi");
        }
    }
}

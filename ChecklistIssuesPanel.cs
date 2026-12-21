using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// «Incongruenze»: tutto quello che tra annotazioni del plugin ed Excel non torna, in un posto solo e sempre
    /// consultabile (i messaggi all'apertura o prima di scrivere, se si risponde «più tardi», finiscono qui).
    /// </summary>
    internal sealed partial class ChecklistNotesForm
    {
        private enum PanelKind { Missing, LeftOut, Fix, Hand, Note, Unwritten, Duplicate }

        private sealed class PanelRow
        {
            public PanelKind Kind;
            public string Voce = "", File = "", Text = "";
            public NoteEntry Entry;
            public ChecklistNotes.HandFix Fix;
            public ChecklistNotes.HandPart Part;
        }

        private List<PanelRow> CollectIssues(out string extra)
        {
            extra = "";
            var rows = new List<PanelRow>();
            if (_notes == null || _xlsx == null) return rows;
            Func<NoteEntry, string> plain = n => NoteEntry.RxMark.Replace((n.Text ?? "").TrimEnd(';', ' '), "$1");
            try
            {
                foreach (NoteEntry e in _notes.MissingFromExcel(_xlsx))
                    rows.Add(new PanelRow { Kind = PanelKind.Missing, Voce = e.Voce, File = e.File, Text = plain(e), Entry = e });
            }
            catch (Exception ex) { Log.Error("Incongruenze: non più nell'Excel", ex); }
            foreach (NoteEntry e in _notes.Entries.Where(x => x.Written && _notes.IsLeftOut(x)))
                rows.Add(new PanelRow { Kind = PanelKind.LeftOut, Voce = e.Voce, File = e.File, Text = plain(e), Entry = e });
            try
            {
                if (_notes.HandIgnored == null) _notes.HandIgnored = new List<string>();
                var fixes = new List<ChecklistNotes.HandFix>();
                List<ChecklistNotes.HandPart> parts = _notes.HandWritten(_xlsx, _xlsx.Items, fixes);
                foreach (var f in fixes.Where(f => !_notes.HandIgnored.Contains(FixKey(f))))
                    rows.Add(new PanelRow { Kind = PanelKind.Fix, Voce = f.Entry.Voce, File = f.Entry.File, Fix = f, Entry = f.Entry,
                        Text = "«" + plain(f.Entry) + "» → «" + NoteEntry.RxMark.Replace(f.NewText, "$1") + "»" });
                foreach (var p in parts.Where(p => !_notes.HandIgnored.Contains(HandKey(p))))
                    rows.Add(new PanelRow { Kind = PanelKind.Hand, Voce = p.Voce, File = p.File, Part = p, Text = NoteEntry.RxMark.Replace(p.Text ?? "", "$1") });
            }
            catch (Exception ex) { Log.Error("Incongruenze: testo a mano", ex); }
            try
            {
                int unreadable;
                foreach (var i in _notes.CheckNotes(_xlsx, out unreadable))
                    rows.Add(new PanelRow { Kind = PanelKind.Note, Voce = i.Voce, Text = (i.Number > 0 ? L.F("nota {0}: ", i.Number) : "") + i.Text });
                if (unreadable > 0)
                    extra = L.F("In {0} voci ci sono note che le annotazioni del plugin non richiamano: forse da numeri scritti a mano, che con l'Excel aperto non si leggono (salva l'Excel e «Ricarica» per verificarle).", unreadable);
            }
            catch (Exception ex) { Log.Error("Incongruenze: note", ex); }
            foreach (NoteEntry e in _notes.Entries.Where(x => !x.Written))
                rows.Add(new PanelRow { Kind = PanelKind.Unwritten, Voce = e.Voce, File = e.File, Text = plain(e), Entry = e });
            foreach (var g in _notes.Entries.GroupBy(n => n.Voce + "\u0001" + (n.File ?? "") + "\u0001" + ChecklistNotes.SameTextKey(n)).Where(dg => dg.Count() > 1))
                foreach (NoteEntry e in g.OrderBy(x => x.Order).Skip(1))
                    rows.Add(new PanelRow { Kind = PanelKind.Duplicate, Voce = e.Voce, File = e.File, Text = plain(e), Entry = e });
            var order = _items.Select(i => i.Id).ToList();
            return rows.OrderBy(r => (int)r.Kind).ThenBy(r => { int k = order.IndexOf(r.Voce); return k < 0 ? int.MaxValue : k; }).ToList();
        }

        private static string KindTitle(PanelKind k)
        {
            switch (k)
            {
                case PanelKind.Missing: return L.T("Non più nell'Excel (scritte, ma nella cella non ci sono)");
                case PanelKind.LeftOut: return L.T("Tolte dall'Excel (tenute nel plugin con «Lasciale»)");
                case PanelKind.Fix: return L.T("Corrette a mano nell'Excel");
                case PanelKind.Hand: return L.T("Scritte a mano nell'Excel, non acquisite");
                case PanelKind.Note: return L.T("Note");
                case PanelKind.Unwritten: return L.T("Da scrivere");
                default: return L.T("Doppioni (stesso testo, stessa voce e file)");
            }
        }

        private void ShowIssues()
        {
            if (_notes == null || _xlsx == null) { _status.Text = L.T("Prima scegli il file della checklist."); return; }
            using (var dlg = new MpForm { Text = L.T("ModelProof – Incongruenze"), StartPosition = FormStartPosition.CenterParent,
                Size = new Size(980, 560), MinimumSize = new Size(620, 320), MinimizeBox = false, ShowInTaskbar = false })
            {
                var help = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 10, 10, 6), MaximumSize = new Size(940, 0) };
                var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true, HideSelection = false };
                list.Columns.Add(L.T("Voce"), 60); list.Columns.Add(L.T("File"), 90); list.Columns.Add(L.T("Testo"), 780);
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Padding = new Padding(8), WrapContents = true };
                Func<string, RoundButton> btn = t => { var b = new RoundButton { Text = t, AutoSize = true, Margin = new Padding(0, 0, 6, 0) }; bar.Controls.Add(b); return b; };
                var putBack = btn(L.T("Rimetti"));
                var adopt = btn(L.T("Aggiorna nel plugin"));
                var import = btn(L.T("Acquisisci"));
                var leave = btn(L.T("Lascia / ignora"));
                var delete = btn(L.T("Elimina dal plugin"));
                var write = btn(L.T("Scrivi nella checklist"));
                var go = btn(L.T("Vai alla voce"));
                var refresh = btn(L.T("Aggiorna"));
                var close = btn(L.T("Chiudi"));
                close.DialogResult = DialogResult.Cancel;

                Action fill = () =>
                {
                    string extra;
                    List<PanelRow> rows = CollectIssues(out extra);
                    list.BeginUpdate();
                    list.Items.Clear(); list.Groups.Clear();
                    foreach (var g in rows.GroupBy(pr => pr.Kind))
                    {
                        var grp = new ListViewGroup(KindTitle(g.Key) + "  (" + g.Count().ToString(CultureInfo.InvariantCulture) + ")");
                        list.Groups.Add(grp);
                        foreach (PanelRow r in g)
                        {
                            var it = new ListViewItem(new[] { r.Voce, r.File ?? "", r.Text }, grp) { Tag = r, ToolTipText = r.Text };
                            list.Items.Add(it);
                        }
                    }
                    list.EndUpdate();
                    help.Text = (rows.Count == 0 ? L.T("Nessuna incongruenza: annotazioni ed Excel tornano.")
                        : L.T("Seleziona una o più righe e scegli cosa fare (i pulsanti valgono per i gruppi a cui si applicano). Doppio clic: vai alla voce."))
                        + (extra.Length > 0 ? "\n" + extra : "");
                };
                Func<PanelKind[], List<PanelRow>> sel = kinds => list.SelectedItems.Cast<ListViewItem>().Select(i => (PanelRow)i.Tag)
                    .Where(r => kinds.Contains(r.Kind)).ToList();
                Action enable = () =>
                {
                    var k = new HashSet<PanelKind>(list.SelectedItems.Cast<ListViewItem>().Select(i => ((PanelRow)i.Tag).Kind));
                    putBack.Enabled = k.Contains(PanelKind.Missing) || k.Contains(PanelKind.LeftOut);
                    adopt.Enabled = k.Contains(PanelKind.Fix);
                    import.Enabled = k.Contains(PanelKind.Hand);
                    leave.Enabled = k.Contains(PanelKind.Missing) || k.Contains(PanelKind.Fix) || k.Contains(PanelKind.Hand);
                    delete.Enabled = k.Contains(PanelKind.Missing) || k.Contains(PanelKind.LeftOut) || k.Contains(PanelKind.Duplicate) || k.Contains(PanelKind.Unwritten);
                    go.Enabled = list.SelectedItems.Count == 1;
                };
                Action done = () => { Commit(); FillList(); RenderSheet(); fill(); enable(); };
                Func<NoteEntry, string> leftKey = n => n.Voce + "\t" + NoteEntry.RxMark.Replace((n.Text ?? "").TrimEnd(';', ' '), "$1");

                putBack.Click += (s, e) =>
                {
                    foreach (PanelRow r in sel(new[] { PanelKind.Missing, PanelKind.LeftOut }))
                    {
                        r.Entry.Written = false;
                        if (_notes.LeftOut != null) _notes.LeftOut.Remove(leftKey(r.Entry));
                    }
                    done();
                    _status.Text = L.T("Annotazioni da riscrivere: «Scrivi nella checklist» le rimette.");
                };
                adopt.Click += (s, e) => { _notes.AdoptFixes(sel(new[] { PanelKind.Fix }).Select(r => r.Fix).ToList()); done(); };
                import.Click += (s, e) => { _notes.AdoptHandWritten(sel(new[] { PanelKind.Hand }).Select(r => r.Part).ToList()); done(); };
                leave.Click += (s, e) =>
                {
                    if (_notes.LeftOut == null) _notes.LeftOut = new List<string>();
                    if (_notes.HandIgnored == null) _notes.HandIgnored = new List<string>();
                    foreach (PanelRow r in sel(new[] { PanelKind.Missing, PanelKind.Fix, PanelKind.Hand }))
                    {
                        if (r.Kind == PanelKind.Missing) _notes.LeftOut.Add(leftKey(r.Entry));
                        else if (r.Kind == PanelKind.Fix) _notes.HandIgnored.Add(FixKey(r.Fix));
                        else _notes.HandIgnored.Add(HandKey(r.Part));
                    }
                    done();
                };
                delete.Click += (s, e) =>
                {
                    var rows = sel(new[] { PanelKind.Missing, PanelKind.LeftOut, PanelKind.Duplicate, PanelKind.Unwritten });
                    if (rows.Count == 0) return;
                    foreach (PanelRow r in rows)
                    {
                        _notes.Entries.Remove(r.Entry);
                        if (_notes.LeftOut != null) _notes.LeftOut.Remove(leftKey(r.Entry));
                    }
                    Log.Write("Checklist", L.F("Incongruenze: {0} annotazioni eliminate dal plugin", rows.Count));
                    done();
                };
                write.Click += (s, e) => { dlg.Close(); Write(); };
                Action goTo = () =>
                {
                    if (list.SelectedItems.Count == 0) return;
                    var r = (PanelRow)list.SelectedItems[0].Tag;
                    if (r.Entry != null) _select = new List<NoteEntry> { r.Entry };
                    if (r.Voce == CurrentVoce) FillList(); else PickVoce(r.Voce);
                };
                go.Click += (s, e) => goTo();
                list.DoubleClick += (s, e) => goTo();
                refresh.Click += (s, e) => { ReloadSheet(); fill(); enable(); };
                list.SelectedIndexChanged += (s, e) => enable();

                dlg.Controls.Add(list); dlg.Controls.Add(help); dlg.Controls.Add(bar);
                dlg.CancelButton = close;
                UiTheme.Apply(dlg, close);
                fill(); enable();
                dlg.ShowDialog(this);
            }
        }
    }
}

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
    /// «Gestisci annotazioni salvate»: le checklist di cui il plugin tiene dati (annotazioni, immagini per il Word), con
    /// file presente o no, annotazioni scritte/totali e spazio delle immagini. Si possono eliminare tutti i dati di una
    /// checklist o togliere solo le annotazioni già scritte nell'Excel. L'Excel e il Word non si toccano mai.
    /// </summary>
    internal sealed class NotesManagerForm : MpForm
    {
        private readonly ListView _list;
        private readonly Label _total;
        public bool Changed;

        public NotesManagerForm()
        {
            Text = L.T("ModelProof – Annotazioni salvate");
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(860, 420);
            MinimumSize = new Size(600, 300);
            ShowInTaskbar = false;
            BackColor = UiTheme.Panel;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12), BackColor = UiTheme.Panel };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var help = new Label
            {
                Text = L.T("Dati che il plugin tiene per ogni checklist: annotazioni e immagini per il Word. Eliminarli non tocca l'Excel né il Word: quello che è già scritto lì resta."),
                AutoSize = true, MaximumSize = new Size(820, 0), ForeColor = UiTheme.Muted, Margin = new Padding(0, 0, 0, 8)
            };
            root.Controls.Add(help);

            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, BorderStyle = BorderStyle.None };
            _list.SmallImageList = new ImageList { ImageSize = new Size(1, 22) };
            _list.Columns.Add(L.T("Checklist"), 220);
            _list.Columns.Add(L.T("Cartella"), 250);
            _list.Columns.Add(L.T("File"), 70);
            _list.Columns.Add(L.T("Annotazioni"), 110);
            _list.Columns.Add(L.T("Immagini"), 90);
            _list.Columns.Add(L.T("Modificata"), 110);
            root.Controls.Add(UiTheme.FillCard(_list));

            var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, BackColor = UiTheme.Panel, Margin = new Padding(0, 8, 0, 0) };
            var removeWritten = new RoundButton { Text = L.T("Togli quelle già scritte"), AutoSize = true };
            new ToolTip().SetToolTip(removeWritten, L.T("Toglie dal plugin le annotazioni già scritte nell'Excel (restano nel file); restano quelle ancora da scrivere."));
            removeWritten.Click += (s, e) => RemoveWritten();
            var images = new RoundButton { Text = L.T("Elimina le immagini"), AutoSize = true };
            new ToolTip().SetToolTip(images, L.T("Toglie solo le immagini salvate dal plugin: annotazioni, temi e note restano. Le immagini già nel Word ci restano."));
            images.Click += (s, e) => RemoveImages();
            var delete = new RoundButton { Text = L.T("Elimina tutto"), AutoSize = true };
            delete.Click += (s, e) => DeleteSelected();
            var folder = new RoundButton { Text = L.T("Apri cartella"), AutoSize = true };
            folder.Click += (s, e) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Log.Folder, "checklist")) { UseShellExecute = true }); }
                catch (Exception ex) { Log.Error("Gestione annotazioni", ex); }
            };
            var close = new RoundButton { Text = L.T("Chiudi"), AutoSize = true, DialogResult = DialogResult.OK };
            _total = new Label { AutoSize = true, Margin = new Padding(0, 6, 0, 0), ForeColor = UiTheme.Muted };   // barra di stato
            bar.Controls.Add(removeWritten); bar.Controls.Add(images); bar.Controls.Add(delete); bar.Controls.Add(folder); bar.Controls.Add(close);
            root.Controls.Add(bar);
            root.Controls.Add(_total);
            Controls.Add(root);
            UiTheme.FitWidth(help, root);
            UiTheme.FitWidth(bar, root);
            CancelButton = close;
            UiTheme.Apply(this, close);
            Fill();
        }

        private static string FormatSize(long bytes)
        {
            return bytes >= 1024 * 1024 ? (bytes / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
                 : (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
        }

        private void Fill()
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            List<ChecklistNotes.SavedInfo> all = ChecklistNotes.AllSaved();
            foreach (ChecklistNotes.SavedInfo i in all)
            {
                var it = new ListViewItem(new[]
                {
                    Path.GetFileName(i.ChecklistPath), Path.GetDirectoryName(i.ChecklistPath) ?? "",
                    i.FileExists ? L.T("presente") : L.T("non trovato"),
                    L.F("{0} ({1} scritte)", i.Entries, i.Written),
                    i.Images > 0 ? i.Images + " · " + FormatSize(i.ImageBytes) : "",
                    i.Modified.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
                }) { Tag = i };
                if (!i.FileExists) it.ForeColor = UiTheme.Muted;
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            _total.Text = L.F("{0} checklist, immagini {1}", all.Count, FormatSize(all.Sum(i => i.ImageBytes)));
        }

        private List<ChecklistNotes.SavedInfo> Selected()
        {
            return _list.SelectedItems.Cast<ListViewItem>().Select(i => (ChecklistNotes.SavedInfo)i.Tag).ToList();
        }

        private void DeleteSelected()
        {
            var sel = Selected();
            if (sel.Count == 0) return;
            string msg = L.F("Elimino annotazioni e immagini salvate dal plugin per {0} checklist?\n\nL'Excel e il Word non si toccano: quello che è già scritto lì resta. Le annotazioni ancora da scrivere si perdono.",
                sel.Count);
            if (MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            foreach (var i in sel) ChecklistNotes.DeleteSaved(i);
            Changed = true;
            Fill();
        }

        private void RemoveImages()
        {
            var sel = Selected().Where(i => i.Images > 0).ToList();
            if (sel.Count == 0) return;
            int pending = 0;
            var loaded = new List<ChecklistNotes>();
            foreach (var i in sel)
                try { ChecklistNotes n = ChecklistNotes.Load(i.ChecklistPath); loaded.Add(n); pending += n.ImagesNotInWord(); }
                catch (Exception ex) { Log.Error("Gestione annotazioni", ex); }
            string msg = L.F("Elimino le immagini salvate dal plugin per {0} checklist? Annotazioni, temi e note restano.", sel.Count);
            if (pending > 0) msg += "\n\n" + L.F("Attenzione: {0} annotazioni non sono ancora nel Word e ci andranno senza immagine.", pending);
            if (MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, pending > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            int n2 = 0;
            foreach (ChecklistNotes n in loaded) n2 += n.RemoveImages();
            Changed = true;
            Fill();
            _total.Text = L.F("Eliminate {0} immagini.", n2) + "  " + _total.Text;
        }

        private void RemoveWritten()
        {
            var sel = Selected();
            if (sel.Count == 0) return;
            int n = 0;
            foreach (var i in sel)
            {
                try
                {
                    ChecklistNotes notes = ChecklistNotes.Load(i.ChecklistPath);
                    n += notes.RemoveWritten();
                }
                catch (Exception ex) { Log.Error("Gestione annotazioni", ex); }
            }
            Changed = true;
            Fill();
            _total.Text = L.F("Tolte {0} annotazioni già scritte.", n) + "  " + _total.Text;
        }
    }
}

using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Impostazioni del plugin, in schede: «Generale» (lingua, report, registro, copie di sicurezza), «Annotazioni»
    /// (comportamento della finestra delle annotazioni: le stesse scelte dei menu col tasto destro) e «Checklist aperta»
    /// (cartelle di quella checklist). Le «Opzioni geometria» restano a parte (dipendono dal modello).
    /// </summary>
    internal sealed class SettingsForm : MpForm
    {
        private static readonly string[] LanguageCodes = { "auto", "it", "en" };

        public SettingsForm()
        {
            Text = L.T("ModelProof – Impostazioni");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(10);
            BackColor = UiTheme.Panel;

            Settings st = Settings.Current;
            // schede: una riga di pulsanti sopra un riquadro, si vede una pagina per volta
            var tabs = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
            var pages = new CardPanel { Size = new Size(600, 330), BackColor = UiTheme.Panel, Padding = new Padding(12, 8, 12, 8), Margin = Padding.Empty };

            // ---------------------------------------------------------------- Generale
            var general = Page(tabs, pages, L.T("Generale"));
            var language = Combo(general, L.T("Lingua di finestre e messaggi"), L.T("Automatica (come Revit)"), "Italiano", "English");
            language.SelectedIndex = Math.Max(0, Array.IndexOf(LanguageCodes, st.Language));
            var reportLang = Combo(general, L.T("Lingua del report Excel"), L.T("Come i messaggi"), "Italiano", "English");
            reportLang.SelectedIndex = st.ReportLanguage == "it" ? 1 : st.ReportLanguage == "en" ? 2 : 0;
            var log = Combo(general, L.T("Dettaglio del registro"), L.T("Spento"), L.T("Solo errori"), L.T("Errori e avvisi"), L.T("Normale"), L.T("Diagnostica completa"));
            log.SelectedIndex = (int)st.LogLevel;
            general.Controls.Add(new Label { Text = L.T("Copie di sicurezza per file (checklist, Word)"), AutoSize = true, Margin = new Padding(0, 8, 12, 0) });
            var backups = new NumericUpDown { Minimum = 1, Maximum = 500, Width = 70, Value = st.BackupMax <= 0 ? 20 : Math.Min(500, st.BackupMax), Margin = new Padding(0, 4, 0, 0) };
            general.Controls.Add(backups);
            var watch = Check(general, L.T("Diagnostica: scrivi nel registro quando le finestre restano ferme (rallenta un po' Revit; dal prossimo avvio della finestra delle annotazioni)"), st.UiWatch);
            Note(general, L.T("La lingua vale per le finestre e i messaggi delle prossime verifiche; il report Excel può averne un'altra. I testi scritti nel file delle regole (descrizioni, elenchi) restano come sono. I pulsanti nella barra di Revit cambiano al prossimo avvio di Revit."));

            // ---------------------------------------------------------------- Annotazioni
            var notes = Page(tabs, pages, L.T("Annotazioni"));
            var clearAfter = Check(notes, L.T("Svuota tema e nota dopo ogni «Nuova annotazione» (anche dal tasto destro su ✕)"), st.ChecklistClearAfterAdd);
            var selectInRevit = Check(notes, L.T("Selezionando un'annotazione, seleziona in Revit i suoi elementi (anche dal tasto destro nell'elenco)"), !st.ChecklistNoSelectInRevit);
            var withIds = Check(notes, L.T("Con «ID: …» scritti nel testo, aggiungi lo stesso davanti gli elementi selezionati in Revit"), st.ChecklistSelectionWithOwnIds);
            var details = Check(notes, L.T("Frasi del file regole: scrivi anche i dettagli facoltativi tra [[ ]] (es. il valore trovato; le righe con dettagli diversi vanno in annotazioni separate)"), st.ChecklistPhraseDetails);
            var resultsIn = Check(notes, L.T("Risultati della verifica come barra a sinistra nella finestra delle annotazioni (altrimenti in una finestra a parte; anche con «⇤ Nelle annotazioni» / «⧉ In una finestra a parte»)"), st.ResultsInNotes);

            // ---------------------------------------------------------------- Checklist aperta
            ChecklistNotes open = ChecklistNotesForm.OpenNotes;
            var checklist = Page(tabs, pages, L.T("Checklist aperta"));
            string backupDir = open != null ? open.BackupDir ?? "" : "", sidecarDir = open != null ? open.SidecarDir ?? "" : "";
            if (open == null || string.IsNullOrEmpty(open.ChecklistPath))
                Note(checklist, L.T("Nessuna checklist aperta nella finestra delle annotazioni: qui si impostano le cartelle della checklist aperta."));
            else
            {
                var name = new Label { Text = Path.GetFileName(open.ChecklistPath), AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 4, 0, 8) };
                checklist.Controls.Add(name);
                checklist.SetFlowBreak(name, true);
                FolderRow(checklist, L.T("Copie di sicurezza (Excel e Word)"),
                    () => backupDir.Length > 0 ? backupDir : L.F("cartella del plugin ({0})", ChecklistXlsx.BackupFolder),
                    () => { string d = PickFolder(backupDir.Length > 0 ? backupDir : Path.GetDirectoryName(open.ChecklistPath)); if (d != null) backupDir = d; },
                    () => backupDir = "", L.T("Usa la cartella del plugin"));
                FolderRow(checklist, L.T("Copia automatica delle annotazioni (.mpnotes)"),
                    () => sidecarDir.Length > 0 ? sidecarDir : L.T("accanto alla checklist"),
                    () => { string d = PickFolder(sidecarDir.Length > 0 ? sidecarDir : Path.GetDirectoryName(open.ChecklistPath)); if (d != null) sidecarDir = d; },
                    () => sidecarDir = "", L.T("Accanto alla checklist"));
            }

            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Top, Margin = new Padding(0, 10, 0, 0) };
            var cancel = new RoundButton { Text = L.T("Annulla"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var ok = new RoundButton { Text = "OK", AutoSize = true };
            ok.Click += (s, e) =>
            {
                st.Language = LanguageCodes[Math.Max(0, language.SelectedIndex)];
                st.ReportLanguage = reportLang.SelectedIndex == 1 ? "it" : reportLang.SelectedIndex == 2 ? "en" : "";
                st.LogLevel = (LogLevel)Math.Max(0, log.SelectedIndex);
                st.BackupMax = (int)backups.Value;
                st.UiWatch = watch.Checked;
                st.ChecklistClearAfterAdd = clearAfter.Checked;
                st.ChecklistNoSelectInRevit = !selectInRevit.Checked;
                st.ChecklistSelectionWithOwnIds = withIds.Checked;
                st.ResultsInNotes = resultsIn.Checked;
                st.ChecklistPhraseDetails = details.Checked;
                st.Save();
                L.Apply(st.Language);
                if (open != null && !string.IsNullOrEmpty(open.ChecklistPath) &&
                    (backupDir != (open.BackupDir ?? "") || sidecarDir != (open.SidecarDir ?? "")))
                {
                    open.BackupDir = backupDir;
                    open.SidecarDir = sidecarDir;
                    open.Save();
                    open.UpdateSidecar();
                }
                Log.Write("Impostazioni", "lingua " + st.Language + ", report " + (st.ReportLanguage.Length > 0 ? st.ReportLanguage : "come i messaggi") + ", registro " + st.LogLevel);
                DialogResult = DialogResult.OK;
                Close();
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            // versione che gira in Revit: commit da cui è stata compilata e data della DLL caricata
            var build = new Label { AutoSize = true, ForeColor = UiTheme.Muted, Margin = new Padding(2, 8, 0, 0), MaximumSize = new Size(560, 0),
                Text = L.T("Versione:") + " " + BuildInfo.Text };
            new ToolTip().SetToolTip(build, BuildInfo.Location);
            var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
            root.Controls.Add(tabs);
            root.Controls.Add(pages);
            root.Controls.Add(build);
            root.Controls.Add(buttons);
            Controls.Add(root);
            AcceptButton = ok;
            CancelButton = cancel;
            UiTheme.Apply(this, ok);
            foreach (ComboBox c in new[] { language, reportLang, log }) c.FlatStyle = FlatStyle.Standard;   // piatti, su fondo bianco, non si vedono
        }

        private static FlowLayoutPanel Page(FlowLayoutPanel tabs, Control host, string title)
        {
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoScroll = true, BackColor = Color.White };
            var tab = new RoundToggle { Text = title, AutoCheck = false, AutoSize = false, Margin = new Padding(0, 0, 6, 0), BackColor = Color.White };
            tab.Size = new Size(TextRenderer.MeasureText(title, UiTheme.Base).Width + 28, 28);
            tab.FlatAppearance.BorderColor = UiTheme.Border;
            tab.FlatAppearance.CheckedBackColor = UiTheme.Accent;
            tab.CheckedChanged += (s, e) =>
            {
                tab.ForeColor = tab.Checked ? Color.White : UiTheme.Ink;
                flow.Visible = tab.Checked;
            };
            tab.Click += (s, e) => { foreach (RoundToggle t in tabs.Controls) t.Checked = t == tab; };
            tab.Checked = tabs.Controls.Count == 0;   // si apre sulla prima
            flow.Visible = tab.Checked;
            tabs.Controls.Add(tab);
            host.Controls.Add(flow);
            return flow;
        }

        private static ComboBox Combo(FlowLayoutPanel p, string label, params object[] items)
        {
            p.Controls.Add(new Label { Text = label, AutoSize = false, Width = 230, Height = 22, Margin = new Padding(0, 8, 8, 0) });
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, Margin = new Padding(0, 4, 0, 0) };
            c.Items.AddRange(items);
            p.Controls.Add(c);
            p.SetFlowBreak(c, true);
            return c;
        }

        private static CheckBox Check(FlowLayoutPanel p, string text, bool value)
        {
            var c = new CheckBox { Text = text, AutoSize = true, MaximumSize = new Size(540, 0), Checked = value, Margin = new Padding(0, 8, 0, 0) };
            p.Controls.Add(c);
            p.SetFlowBreak(c, true);
            return c;
        }

        private static void Note(FlowLayoutPanel p, string text)
        {
            var l = new Label { Text = text, AutoSize = true, MaximumSize = new Size(540, 0), ForeColor = UiTheme.Muted, Margin = new Padding(0, 12, 0, 0) };
            p.Controls.Add(l);
            p.SetFlowBreak(l, true);
        }

        /// <summary>Riga «titolo: cartella [Scegli…] [predefinita]»; il testo si aggiorna dopo ogni scelta.</summary>
        private static Label FolderRow(FlowLayoutPanel p, string title, Func<string> text, Action choose, Action reset, string resetText)
        {
            var t = new Label { Text = title, AutoSize = true, Font = new Font(p.Font, FontStyle.Bold), Margin = new Padding(0, 10, 0, 0) };
            p.Controls.Add(t);
            p.SetFlowBreak(t, true);
            var value = new Label { Text = text(), AutoSize = true, MaximumSize = new Size(540, 0), ForeColor = UiTheme.Muted, Margin = new Padding(0, 4, 0, 0) };
            p.Controls.Add(value);
            p.SetFlowBreak(value, true);
            var pick = new RoundButton { Text = L.T("Scegli…"), AutoSize = true, Margin = new Padding(0, 4, 6, 0) };
            pick.Click += (s, e) => { choose(); value.Text = text(); };
            var def = new RoundButton { Text = resetText, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            def.Click += (s, e) => { reset(); value.Text = text(); };
            p.Controls.Add(pick);
            p.Controls.Add(def);
            p.SetFlowBreak(def, true);
            return value;
        }

        private static string PickFolder(string start)
        {
            using (var d = new FolderBrowserDialog { ShowNewFolderButton = true })
            {
                if (!string.IsNullOrEmpty(start) && Directory.Exists(start)) d.SelectedPath = start;
                return d.ShowDialog() == DialogResult.OK ? d.SelectedPath : null;
            }
        }
    }
}

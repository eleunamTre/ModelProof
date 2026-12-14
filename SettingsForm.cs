using System;
using System.Drawing;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Impostazioni del plugin su questo computer: lingua di finestre, messaggi dei controlli e report Excel/CSV
    /// (automatica = come Revit, italiano, inglese) e dettaglio del registro di diagnostica.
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
            Padding = new Padding(14);

            Settings st = Settings.Current;
            var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };

            grid.Controls.Add(new Label { Text = L.T("Lingua di messaggi e report"), AutoSize = true, Margin = new Padding(0, 6, 12, 0) });
            var language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
            language.Items.AddRange(new object[] { L.T("Automatica (come Revit)"), "Italiano", "English" });
            language.SelectedIndex = Math.Max(0, Array.IndexOf(LanguageCodes, st.Language));
            grid.Controls.Add(language);

            grid.Controls.Add(new Label { Text = L.T("Lingua del report Excel"), AutoSize = true, Margin = new Padding(0, 6, 12, 0) });
            var reportLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
            reportLang.Items.AddRange(new object[] { L.T("Come i messaggi"), "Italiano", "English" });
            reportLang.SelectedIndex = st.ReportLanguage == "it" ? 1 : st.ReportLanguage == "en" ? 2 : 0;
            grid.Controls.Add(reportLang);

            grid.Controls.Add(new Label { Text = L.T("Dettaglio del registro"), AutoSize = true, Margin = new Padding(0, 6, 12, 0) });
            var log = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
            log.Items.AddRange(new object[] { L.T("Spento"), L.T("Solo errori"), L.T("Errori e avvisi"), L.T("Normale"), L.T("Diagnostica completa") });
            log.SelectedIndex = (int)st.LogLevel;
            grid.Controls.Add(log);

            grid.Controls.Add(new Label { Text = L.T("Copie di sicurezza per file (checklist, Word)"), AutoSize = true, Margin = new Padding(0, 6, 12, 0) });
            var backups = new NumericUpDown { Minimum = 1, Maximum = 500, Width = 70, Value = st.BackupMax <= 0 ? 20 : Math.Min(500, st.BackupMax) };
            grid.Controls.Add(backups);

            var withIds = new CheckBox { Text = L.T("Annotazioni: con «ID: …» scritti nel testo, aggiungi lo stesso davanti gli elementi selezionati in Revit"),
                AutoSize = true, Checked = st.ChecklistSelectionWithOwnIds, Margin = new Padding(0, 8, 0, 0) };
            grid.Controls.Add(withIds);
            grid.SetColumnSpan(withIds, 2);

            var note = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(520, 0),
                ForeColor = UiTheme.Muted,
                Margin = new Padding(0, 12, 0, 8),
                Text = L.T("La lingua vale per le finestre, i messaggi delle prossime verifiche e i report Excel e CSV. I testi scritti nel file delle regole (descrizioni, elenchi) restano come sono. I pulsanti nella barra di Revit cambiano al prossimo avvio di Revit.")
            };
            grid.Controls.Add(note);
            grid.SetColumnSpan(note, 2);

            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            var cancel = new Button { Text = L.T("Annulla"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var ok = new Button { Text = "OK", AutoSize = true };
            ok.Click += (s, e) =>
            {
                st.Language = LanguageCodes[Math.Max(0, language.SelectedIndex)];
                st.ReportLanguage = reportLang.SelectedIndex == 1 ? "it" : reportLang.SelectedIndex == 2 ? "en" : "";
                st.LogLevel = (LogLevel)Math.Max(0, log.SelectedIndex);
                st.BackupMax = (int)backups.Value;
                st.ChecklistSelectionWithOwnIds = withIds.Checked;
                st.Save();
                L.Apply(st.Language);
                Log.Write("Impostazioni", "lingua " + st.Language + ", registro " + st.LogLevel);
                DialogResult = DialogResult.OK;
                Close();
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            grid.Controls.Add(buttons);
            grid.SetColumnSpan(buttons, 2);

            Controls.Add(grid);
            AcceptButton = ok;
            CancelButton = cancel;
            UiTheme.Apply(this, ok);
        }
    }
}

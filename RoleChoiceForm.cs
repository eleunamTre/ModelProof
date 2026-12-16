using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>Finestra di Revit come proprietaria delle finestre modali dell'add-in.</summary>
    internal sealed class OwnerWindow : IWin32Window
    {
        public OwnerWindow(IntPtr h) { Handle = h; }
        public IntPtr Handle { get; private set; }
    }

    /// <summary>
    /// Prima della verifica, per i file il cui nome non dice con certezza che modello sono (il codice nel nome e la
    /// descrizione finale indicano ruoli diversi): si sceglie a mano se trattarli come URS, ARC o IMP. Proposta: la scelta
    /// fatta l'ultima volta per lo stesso file, altrimenti il ruolo della descrizione.
    /// </summary>
    internal sealed class RoleChoiceForm : MpForm
    {
        private static readonly Dictionary<string, string> Remembered = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Tuple<ModelInfo, ComboBox>> _rows = new List<Tuple<ModelInfo, ComboBox>>();

        /// <summary>Nome del file → ruolo scelto.</summary>
        public Dictionary<string, string> Choices { get; private set; }

        public RoleChoiceForm(List<ModelInfo> files)
        {
            Text = L.T("ModelProof – Che modello è?");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(12);
            BackColor = UiTheme.Panel;

            var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
            root.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(760, 0),
                Margin = new Padding(0, 0, 0, 10),
                ForeColor = UiTheme.Muted,
                Text = L.T("Per questi file il codice nel nome e la descrizione finale indicano modelli diversi. Scegli come verificarli: le regole si applicano secondo la tua scelta, e la regola sul nome del file segnala comunque l'incoerenza.")
            });

            var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Margin = Padding.Empty };
            grid.Controls.Add(Header(L.T("File")));
            grid.Controls.Add(Header(L.T("Dal nome")));
            grid.Controls.Add(Header(L.T("Verifica come")));
            foreach (ModelInfo m in files)
            {
                grid.Controls.Add(new Label { Text = m.FileName, AutoSize = true, Margin = new Padding(0, 6, 16, 0) });
                grid.Controls.Add(new Label
                {
                    Text = L.F("codice «{0}» = {1}; descrizione = {2}", m.RoleCode, m.CodeRole ?? "?", m.DescriptionRole ?? "?"),
                    AutoSize = true,
                    ForeColor = UiTheme.Muted,
                    Margin = new Padding(0, 6, 16, 0)
                });
                var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
                combo.Items.AddRange(ProjectConfig.Roles.Cast<object>().ToArray());
                string pick;
                if (!Remembered.TryGetValue(m.FileName, out pick)) pick = m.DescriptionRole ?? m.CodeRole;
                combo.SelectedItem = pick;
                grid.Controls.Add(combo);
                _rows.Add(Tuple.Create(m, combo));
            }
            CardPanel card = UiTheme.Card(null, grid);
            card.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            root.Controls.Add(card);

            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            var cancel = new RoundButton { Text = L.T("Annulla"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var ok = new RoundButton { Text = L.T("Verifica"), AutoSize = true };
            ok.Click += (s, e) =>
            {
                Choices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in _rows)
                {
                    string role = r.Item2.SelectedItem as string;
                    if (string.IsNullOrEmpty(role)) continue;
                    Choices[r.Item1.FileName] = role;
                    Remembered[r.Item1.FileName] = role;
                }
                DialogResult = DialogResult.OK;
                Close();
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            root.Controls.Add(buttons);

            Controls.Add(root);
            AcceptButton = ok;
            CancelButton = cancel;
            UiTheme.Apply(this, ok);
            foreach (var r in _rows) r.Item2.FlatStyle = FlatStyle.Standard;   // piatti, su fondo bianco, non si vedono
        }

        private static Label Header(string text)
        {
            return new Label { Text = text, AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold), Margin = new Padding(0, 0, 16, 4) };
        }
    }
}

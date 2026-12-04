using System;
using System.Drawing;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Campo del testo libero con il controllo ortografico di Windows (italiano): parole sbagliate sottolineate in rosso,
    /// suggerimenti col tasto destro. È una casella di testo WPF dentro la finestra; se non si riesce a crearla (o se la
    /// lingua non è installata in Windows) resta una casella di testo normale, senza controllo.
    /// </summary>
    internal sealed class FreeTextBox : Panel
    {
        private readonly System.Windows.Controls.TextBox _wpf;
        private readonly TextBox _plain;

        public FreeTextBox()
        {
            BackColor = Color.White;
            try
            {
                _wpf = new System.Windows.Controls.TextBox
                {
                    AcceptsReturn = true,
                    TextWrapping = System.Windows.TextWrapping.Wrap,
                    VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                    FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                    FontSize = 12,
                    Padding = new System.Windows.Thickness(2),
                    Language = System.Windows.Markup.XmlLanguage.GetLanguage("it-IT")
                };
                _wpf.SpellCheck.IsEnabled = true;
                var host = new System.Windows.Forms.Integration.ElementHost { Dock = DockStyle.Fill, Child = _wpf };
                Controls.Add(host);
            }
            catch (Exception ex)
            {
                Log.Error("Controllo ortografico", ex);
                _wpf = null;
                _plain = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None };
                Controls.Add(_plain);
            }
        }

        public override string Text
        {
            get { return _wpf != null ? _wpf.Text : _plain.Text; }
            set { if (_wpf != null) _wpf.Text = value ?? ""; else _plain.Text = value ?? ""; }
        }

        public int SelectionStart
        {
            get { return _wpf != null ? _wpf.SelectionStart : _plain.SelectionStart; }
            set
            {
                if (_wpf != null) { _wpf.SelectionStart = value; _wpf.SelectionLength = 0; }
                else { _plain.SelectionStart = value; _plain.SelectionLength = 0; }
            }
        }

        public void Clear() { Text = ""; }

        public void FocusText()
        {
            if (_wpf != null) { Focus(); _wpf.Focus(); } else _plain.Focus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(UiTheme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }
}

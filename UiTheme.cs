using System;
using System.Drawing;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Aspetto comune di tutte le finestre: stesso carattere, colori, pulsanti piatti con bordo sottile
    /// e un colore d'accento per l'azione principale. Si applica alla fine del costruttore di ogni finestra.
    /// </summary>
    internal static class UiTheme
    {
        /// <summary>
        /// Disegno senza sfarfallio per gli elenchi (ListView): la proprietà è protetta, si accende così. Senza, scorrere in
        /// orizzontale un elenco lungo con i gruppi lo ridisegna a pezzi (righe vuote, selezione che sparisce).
        /// </summary>
        public static void NoFlicker(Control c)
        {
            try
            {
                typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .SetValue(c, true, null);
            }
            catch { }
        }

        public static readonly Color Accent = Color.FromArgb(31, 114, 207);
        public static readonly Color AccentHover = Color.FromArgb(24, 94, 172);
        public static readonly Color Ink = Color.FromArgb(44, 62, 80);
        public static readonly Color Muted = Color.FromArgb(110, 120, 130);
        public static readonly Color Border = Color.FromArgb(200, 206, 214);
        public static readonly Color Surface = Color.White;
        public static readonly Color Panel = Color.FromArgb(244, 246, 248);
        public static readonly Color Hover = Color.FromArgb(232, 240, 250);

        public static Font Base { get { return new Font("Segoe UI", 9f); } }

        /// <summary>Applica il tema alla finestra e a tutti i controlli contenuti.</summary>
        public static void Apply(Form f, Button primary = null)
        {
            f.Font = Base;
            if (f.BackColor == SystemColors.Control) f.BackColor = Surface;
            f.ForeColor = Ink;
            ApplyTo(f.Controls, primary ?? f.AcceptButton as Button);
        }

        private static void ApplyTo(Control.ControlCollection controls, Button primary)
        {
            foreach (Control c in controls)
            {
                var b = c as Button;
                if (b != null && b.BackColor == SystemColors.Control || b != null && b.UseVisualStyleBackColor)
                    StyleButton(b, ReferenceEquals(b, primary));
                else if (c is Panel || c is TableLayoutPanel || c is FlowLayoutPanel)
                {
                    // sfondo pieno, mai trasparente: i TrackBar su sfondo trasparente entrano in un ciclo di
                    // ridisegno continuo che blocca la finestra e rallenta tutta l'interfaccia di Revit
                    if (c.BackColor == SystemColors.Control || c.BackColor == Color.Transparent) c.BackColor = Surface;
                }
                else if (c is TrackBar)
                {
                    c.BackColor = Surface;
                }
                else if (c is TextBox || c is NumericUpDown || c is ComboBox)
                {
                    if (c is ComboBox) ((ComboBox)c).FlatStyle = FlatStyle.Flat;
                }
                else if (c is Label && c.ForeColor == SystemColors.GrayText)
                {
                    c.ForeColor = Muted;
                }

                if (c.HasChildren) ApplyTo(c.Controls, primary);
            }
        }

        public static void StyleButton(Button b, bool primary)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.UseVisualStyleBackColor = false;
            b.FlatAppearance.BorderSize = 1;
            b.Cursor = Cursors.Hand;
            if (b.AutoSize) b.Padding = new Padding(8, 1, 8, 1);
            if (primary)
            {
                b.BackColor = Accent;
                b.ForeColor = Color.White;
                b.FlatAppearance.BorderColor = Accent;
                b.FlatAppearance.MouseOverBackColor = AccentHover;
                b.FlatAppearance.MouseDownBackColor = AccentHover;
            }
            else
            {
                b.BackColor = Surface;
                b.ForeColor = Ink;
                b.FlatAppearance.BorderColor = Border;
                b.FlatAppearance.MouseOverBackColor = Hover;
                b.FlatAppearance.MouseDownBackColor = Hover;
            }
        }

        /// <summary>
        /// Menu (tasto destro e a tendina) con l'aspetto del plugin. Tutti i menu si creano da qui. Il disegno vale solo
        /// per questi menu: non si tocca ToolStripManager, che cambierebbe anche quelli degli altri plug-in in Revit.
        /// </summary>
        public static ContextMenuStrip NewMenu()
        {
            var menu = new ContextMenuStrip { Renderer = Menus, BackColor = Surface, ForeColor = Ink };
            // sottomenu: le voci si aggiungono dopo la creazione, quindi il disegno si passa a menu aperto
            menu.Opened += (s, e) => StyleSubMenus(menu.Items);
            return menu;
        }

        private static readonly MenuRenderer Menus = new MenuRenderer();

        private static void StyleSubMenus(ToolStripItemCollection items)
        {
            foreach (ToolStripItem item in items)
            {
                var sub = item as ToolStripDropDownItem;
                if (sub == null || !sub.HasDropDownItems) continue;
                sub.DropDown.Renderer = Menus;
                sub.DropDown.BackColor = Surface;
                sub.DropDown.ForeColor = Ink;
                StyleSubMenus(sub.DropDownItems);
            }
        }

        /// <summary>
        /// Riquadro bianco (con titolo, se c'è) alto e largo quanto il contenuto: per le finestre che si dimensionano da
        /// sole. In una colonna di TableLayoutPanel con Anchor a sinistra e a destra si allarga come la colonna.
        /// </summary>
        public static CardPanel Card(string title, Control content)
        {
            var inner = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, BackColor = Surface, Location = new Point(12, 10), Margin = Padding.Empty };
            if (!string.IsNullOrEmpty(title))
                inner.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI Semibold", 9f), ForeColor = Ink, Margin = new Padding(0, 0, 0, 4) });
            inner.Controls.Add(content);
            var card = new CardPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Panel, Padding = new Padding(12, 10, 12, 10), Margin = new Padding(0, 0, 0, 8) };
            card.Controls.Add(inner);
            return card;
        }

        /// <summary>Riquadro bianco che riempie lo spazio disponibile (elenchi, caselle di testo grandi).</summary>
        public static CardPanel FillCard(Control content)
        {
            var card = new CardPanel { Dock = DockStyle.Fill, BackColor = Panel, Padding = new Padding(8), Margin = Padding.Empty };
            content.Dock = DockStyle.Fill;
            card.Controls.Add(content);
            return card;
        }

        /// <summary>Testo o riga di pulsanti che va a capo alla larghezza del contenitore, anche ridimensionando.</summary>
        public static void FitWidth(Control c, Control host)
        {
            EventHandler fit = (s, e) =>
            {
                int w = host.ClientSize.Width - host.Padding.Horizontal - c.Margin.Horizontal;
                if (w > 80) c.MaximumSize = new Size(w, 0);
            };
            host.Resize += fit;
            fit(host, EventArgs.Empty);
        }

        /// <summary>Etichetta di sezione (titoletto) usata nelle finestre con più gruppi di opzioni.</summary>
        public static Label Section(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9.5f),
                ForeColor = Ink,
                Margin = new Padding(0, 10, 0, 4)
            };
        }
    }

    /// <summary>
    /// Disegno dei menu: fondo bianco senza la striscia grigia a sinistra, riga azzurra al passaggio del mouse, bordo e
    /// separatori leggeri, spunte nel colore d'accento (grigie se la voce è disattivata).
    /// </summary>
    internal sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer()
        {
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(UiTheme.Surface);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var pen = new Pen(UiTheme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            using (var b = new SolidBrush(UiTheme.Hover))
                e.Graphics.FillRectangle(b, 2, 0, e.Item.Width - 4, e.Item.Height);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? UiTheme.Ink : UiTheme.Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item.Enabled ? UiTheme.Ink : UiTheme.Muted;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(UiTheme.Border))
                e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            var old = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var pen = new Pen(e.Item.Enabled ? UiTheme.Accent : UiTheme.Muted, Math.Max(2f, r.Width / 8f)))
                e.Graphics.DrawLines(pen, new[]
                {
                    new PointF(r.X + r.Width * 0.18f, r.Y + r.Height * 0.52f),
                    new PointF(r.X + r.Width * 0.42f, r.Y + r.Height * 0.75f),
                    new PointF(r.X + r.Width * 0.82f, r.Y + r.Height * 0.28f)
                });
            e.Graphics.SmoothingMode = old;
        }
    }

    /// <summary>
    /// Base delle finestre del plugin: si mostrano solo quando sono già disegnate per intero. Prima comparivano la
    /// cornice vuota e poi i contenuti uno alla volta (stile applicato dopo la creazione, elenchi disegnati riga per
    /// riga). Doppio buffer per tutta la finestra (WS_EX_COMPOSITED) (disegno fuori schermo, poi una sola copia).
    /// </summary>
    internal class MpForm : Form
    {
        private const int WS_EX_COMPOSITED = 0x02000000;

        public MpForm()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_COMPOSITED;
                return cp;
            }
        }

        // Prima comparsa: la finestra si apre fuori dallo schermo, si disegna per intero e solo allora si sposta al
        // suo posto. Su Windows 11 altrimenti compariva prima la cornice vuota (trasparente) e poi i contenuti.
        // (La trasparenza fino al primo disegno non funzionava: Windows mostra comunque cornice e ombra.)
        private Point? _target;

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e); // qui Windows Forms ha già calcolato la posizione (anche «al centro della finestra madre»)
            if (WindowState == FormWindowState.Normal && _target == null)
            {
                _target = Location;
                Location = new Point(-32000, -32000);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_target == null) return;
            try { Refresh(); } catch { }
            Location = _target.Value;
            _target = Point.Empty; // non nullo: la prossima volta (finestra nascosta e rimostrata) non si ripete
            if (!OnSomeScreen()) MoveToCursorScreen();
        }

        /// <summary>
        /// Rimostra la finestra dove si vede: ridotta a icona → di nuovo normale; finita fuori da tutti gli schermi
        /// (schermo staccato, spostata tra schermi con scale diverse, posizione di «nascosta» rimasta) → sullo schermo
        /// del mouse, cioè quello da cui si è premuto il comando in Revit. Poi in primo piano.
        /// </summary>
        public void BringBack()
        {
            try
            {
                if (!Visible) Show();
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                if (!OnSomeScreen()) MoveToCursorScreen();
                Activate();
                BringToFront();
            }
            catch { }
        }

        /// <summary>La barra del titolo si vede almeno in parte (120×20 pixel) su uno schermo.</summary>
        private bool OnSomeScreen()
        {
            if (WindowState != FormWindowState.Normal) return true;
            // appena mostrata la finestra è ancora fuori schermo apposta (si sposta al suo posto in OnShown): non è persa.
            // Prima qui la si spostava al centro e poi OnShown la rimetteva al suo posto (salto all'apertura)
            if (_target != null && _target.Value != Point.Empty) return true;
            var title = new Rectangle(Left, Top, Width, 30);
            foreach (Screen sc in Screen.AllScreens)
            {
                Rectangle r = Rectangle.Intersect(sc.WorkingArea, title);
                if (r.Width >= 120 && r.Height >= 20) return true;
            }
            return false;
        }

        private void MoveToCursorScreen()
        {
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int w = Math.Min(Width, wa.Width - 40), h = Math.Min(Height, wa.Height - 40);
            Bounds = new Rectangle(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h);
        }
    }
}

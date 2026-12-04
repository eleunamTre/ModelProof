using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>Disegno comune dei controlli arrotondati (pulsanti, interruttori, riquadri).</summary>
    internal static class RoundPaint
    {
        public static GraphicsPath Path(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = Math.Max(2, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Sfondo del contenitore, poi la forma arrotondata piena con il bordo e il testo al centro.</summary>
        public static void Control(Control c, Graphics g, Color back, Color border, Color fore, int radius)
        {
            g.Clear(c.Parent != null ? c.Parent.BackColor : SystemColors.Control);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, c.Width - 1, c.Height - 1);
            using (GraphicsPath p = Path(r, radius))
            {
                using (var b = new SolidBrush(back)) g.FillPath(b, p);
                using (var pen = new Pen(border)) g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, c.Text, c.Font, new Rectangle(0, 0, c.Width, c.Height), c.Enabled ? fore : UiTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Pulsante con gli angoli arrotondati (colori dal tema: sfondo, bordo, sfondo al passaggio del mouse).</summary>
    internal sealed class RoundButton : Button
    {
        private bool _hover;

        public RoundButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color over = FlatAppearance.MouseOverBackColor;
            Color back = _hover && !over.IsEmpty ? over : BackColor;
            Color border = FlatAppearance.BorderColor.IsEmpty ? UiTheme.Border : FlatAppearance.BorderColor;
            RoundPaint.Control(this, e.Graphics, back, border, ForeColor, 7);
        }
    }

    /// <summary>Interruttore a forma di pulsante arrotondato (esito): acceso = colori «Checked».</summary>
    internal sealed class RoundToggle : CheckBox
    {
        private bool _hover;

        public RoundToggle()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Appearance = Appearance.Button;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color back = Checked ? FlatAppearance.CheckedBackColor : _hover ? UiTheme.Hover : BackColor;
            Color border = FlatAppearance.BorderColor.IsEmpty ? UiTheme.Border : FlatAppearance.BorderColor;
            RoundPaint.Control(this, e.Graphics, back, border, ForeColor, 7);
        }
    }
}

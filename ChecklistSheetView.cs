using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>Riga di un blocco della vista: etichetta, nome del file, testo, aggiunta (blu), testo che si perde (barrato).</summary>
    internal enum SheetLineKind { Label, File, Text, Added, Lost }

    internal sealed class SheetLine
    {
        public SheetLineKind Kind;
        public string Text = "";
        public SheetLine(SheetLineKind kind, string text) { Kind = kind; Text = text ?? ""; }
    }

    /// <summary>Una voce della checklist nella vista: titolo, esito (con quello precedente se cambia), righe.</summary>
    internal sealed class SheetBlock
    {
        public string Id = "", Title = "", Esito = "", OldEsito = "";
        public bool Current, Filled;
        public readonly List<SheetLine> Lines = new List<SheetLine>();
        public Rectangle Bounds;   // calcolato dal disegno (coordinate del contenuto)
    }

    /// <summary>
    /// Vista della checklist disegnata a mano (come la bozza): un riquadro arrotondato per voce compilata, bordo blu per
    /// la voce scelta, esito come pillola colorata, aggiunte con la barretta blu a sinistra, voci vuote su una riga grigia.
    /// </summary>
    internal sealed class ChecklistSheetView : ScrollableControl
    {
        private List<SheetBlock> _blocks = new List<SheetBlock>();
        private string _message = "";
        private readonly Font _title = new Font("Segoe UI Semibold", 9.5f);
        private readonly Font _text = new Font("Segoe UI", 9f);
        private readonly Font _small = new Font("Segoe UI", 8.25f);
        private readonly Font _file = new Font("Segoe UI Semibold", 8.5f);
        private readonly Font _badge = new Font("Segoe UI Semibold", 8f);
        private readonly Font _strike = new Font("Segoe UI", 9f, FontStyle.Strikeout);
        private static readonly Color AddedColor = Color.FromArgb(24, 95, 165);
        private const int Pad = 10, Gap = 8, Indent = 4;
        private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

        /// <summary>Clic su una voce: id della voce.</summary>
        public event Action<string> VoceClicked;
        /// <summary>Clic destro su una voce: id della voce e punto (coordinate della vista).</summary>
        public event Action<string, Point> VoceRightClicked;

        /// <summary>Colori dell'esito (sfondo, testo).</summary>
        public static Func<string, Tuple<Color, Color>> EsitoColors = v => Tuple.Create(Color.FromArgb(241, 239, 232), Color.FromArgb(95, 94, 90));

        public ChecklistSheetView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AutoScroll = true;
            BackColor = UiTheme.Panel;
        }

        public void ShowMessage(string text)
        {
            _blocks = new List<SheetBlock>();
            _message = text ?? "";
            AutoScrollMinSize = Size.Empty;
            Invalidate();
        }

        /// <summary>Nuovi blocchi; «scrollTo» = voce da portare in vista (null = posizione invariata).</summary>
        public void SetBlocks(List<SheetBlock> blocks, string scrollTo)
        {
            _blocks = blocks ?? new List<SheetBlock>();
            _message = "";
            LayoutBlocks();
            if (scrollTo != null)
            {
                SheetBlock b = _blocks.Find(x => x.Id == scrollTo);
                if (b != null)
                {
                    int view = ClientSize.Height, top = -AutoScrollPosition.Y;
                    // si scorre solo se la voce non è già tutta visibile
                    if (b.Bounds.Top < top || b.Bounds.Bottom > top + view)
                        AutoScrollPosition = new Point(0, Math.Max(0, b.Bounds.Top - Gap));
                }
            }
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutBlocks();
            Invalidate();
        }

        private int ContentWidth { get { return Math.Max(120, ClientSize.Width - 2 * Gap - (VerticalScroll.Visible ? 0 : SystemInformation.VerticalScrollBarWidth)); } }

        private int TextHeight(string t, Font f, int width)
        {
            return TextRenderer.MeasureText(t.Length == 0 ? " " : t, f, new Size(width, int.MaxValue), Wrap).Height;
        }

        /// <summary>Calcola la posizione dei riquadri e l'altezza totale (per lo scorrimento).</summary>
        private void LayoutBlocks()
        {
            int y = Gap, w = ContentWidth;
            foreach (SheetBlock b in _blocks)
            {
                if (!b.Filled && !b.Current)
                {
                    int h = TextHeight(b.Title, _small, w - 2 * Pad) + 4;
                    b.Bounds = new Rectangle(Gap, y, w, h);
                    y += h + 2;
                    continue;
                }
                int inner = w - 2 * Pad, hh = Pad;
                hh += Math.Max(TextHeight(b.Title, _title, inner - 110), 20) + 4;
                foreach (SheetLine l in b.Lines) hh += LineHeight(l, inner) + (l.Kind == SheetLineKind.Label ? 2 : 1);
                hh += Pad - 2;
                b.Bounds = new Rectangle(Gap, y + 2, w, hh);
                y += hh + Gap;
            }
            AutoScrollMinSize = new Size(0, y + Gap);
        }

        private int LineHeight(SheetLine l, int inner)
        {
            switch (l.Kind)
            {
                case SheetLineKind.Label: return TextHeight(l.Text, _small, inner) + 2;
                case SheetLineKind.File: return TextHeight(l.Text, _file, inner);
                case SheetLineKind.Added: return TextHeight(l.Text, _text, inner - 12);
                case SheetLineKind.Lost: return TextHeight(l.Text, _strike, inner);
                default: return TextHeight(l.Text, _text, inner);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (_message.Length > 0)
            {
                TextRenderer.DrawText(g, _message, _small, new Rectangle(Gap, Gap, ContentWidth, 60), UiTheme.Muted, Wrap);
                return;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // niente TranslateTransform: TextRenderer (testo) non ne tiene conto e il testo resterebbe fermo mentre i
            // riquadri scorrono. Ogni posizione si sposta a mano dello scorrimento.
            int dy = AutoScrollPosition.Y, top = -dy, bottom = top + ClientSize.Height;
            foreach (SheetBlock b in _blocks)
            {
                if (b.Bounds.Bottom < top || b.Bounds.Top > bottom) continue;
                Rectangle r = new Rectangle(b.Bounds.X, b.Bounds.Y + dy, b.Bounds.Width, b.Bounds.Height);
                if (!b.Filled && !b.Current)
                {
                    TextRenderer.DrawText(g, b.Title, _small, new Rectangle(r.X + Pad, r.Y + 2, r.Width - 2 * Pad, r.Height), UiTheme.Muted, Wrap);
                    continue;
                }
                DrawBlock(g, b, r);
            }
        }

        private void DrawBlock(Graphics g, SheetBlock b, Rectangle r)
        {
            using (GraphicsPath path = RoundPaint.Path(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), 12))
            {
                using (var fill = new SolidBrush(Color.White)) g.FillPath(fill, path);
                using (var pen = new Pen(b.Current ? UiTheme.Accent : UiTheme.Border, b.Current ? 2f : 1f)) g.DrawPath(pen, path);
            }
            int x = r.X + Pad, inner = r.Width - 2 * Pad, y = r.Y + Pad;

            // titolo ed esito
            int titleW = inner - 110;
            Size ts = TextRenderer.MeasureText(b.Title, _title, new Size(titleW, int.MaxValue), Wrap);
            TextRenderer.DrawText(g, b.Title, _title, new Rectangle(x, y, titleW, ts.Height), b.Current ? UiTheme.Accent : UiTheme.Ink, Wrap);
            int bx = x + Math.Min(titleW, ts.Width) + 8;
            if (b.OldEsito.Length > 0)
            {
                Size os = TextRenderer.MeasureText(b.OldEsito, _small);
                TextRenderer.DrawText(g, b.OldEsito, new Font(_small, FontStyle.Strikeout), new Point(bx, y + 2), UiTheme.Muted);
                bx += os.Width;
                TextRenderer.DrawText(g, "→", _small, new Point(bx, y + 2), UiTheme.Muted);
                bx += TextRenderer.MeasureText("→", _small).Width;
            }
            if (b.Esito.Length > 0)
            {
                Tuple<Color, Color> c = EsitoColors(b.Esito.ToUpperInvariant());
                Size es = TextRenderer.MeasureText(b.Esito, _badge);
                var pill = new Rectangle(bx, y + 1, es.Width + 6, es.Height + 2);
                using (GraphicsPath pp = RoundPaint.Path(pill, 6))
                using (var br = new SolidBrush(c.Item1)) g.FillPath(br, pp);
                TextRenderer.DrawText(g, b.Esito, _badge, pill, c.Item2, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            y += Math.Max(ts.Height, 20) + 4;

            foreach (SheetLine l in b.Lines)
            {
                int h = LineHeight(l, inner);
                switch (l.Kind)
                {
                    case SheetLineKind.Label:
                        TextRenderer.DrawText(g, l.Text, _small, new Rectangle(x, y + 2, inner, h), UiTheme.Muted, Wrap);
                        break;
                    case SheetLineKind.File:
                        TextRenderer.DrawText(g, l.Text, _file, new Rectangle(x, y, inner, h), UiTheme.Ink, Wrap);
                        break;
                    case SheetLineKind.Added:
                        using (var bar = new SolidBrush(AddedColor)) g.FillRectangle(bar, x, y + 1, 2, h - 2);
                        TextRenderer.DrawText(g, l.Text, _text, new Rectangle(x + 10, y, inner - 12, h), AddedColor, Wrap);
                        break;
                    case SheetLineKind.Lost:
                        TextRenderer.DrawText(g, l.Text, _strike, new Rectangle(x, y, inner, h), UiTheme.Muted, Wrap);
                        break;
                    default:
                        TextRenderer.DrawText(g, l.Text, _text, new Rectangle(x, y, inner, h), UiTheme.Ink, Wrap);
                        break;
                }
                y += h + (l.Kind == SheetLineKind.Label ? 2 : 1);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();   // la rotellina scorre la vista
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            var p = new Point(e.X - AutoScrollPosition.X, e.Y - AutoScrollPosition.Y);
            SheetBlock hit = _blocks.Find(b => b.Bounds.Contains(p));
            if (hit == null) return;
            if (e.Button == MouseButtons.Left && VoceClicked != null) VoceClicked(hit.Id);
            if (e.Button == MouseButtons.Right && VoceRightClicked != null) VoceRightClicked(hit.Id, e.Location);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Invalidate();
            Update();
        }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            Invalidate();
            Update();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Cursor = Cursors.Hand;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>Riga di un blocco della vista: etichetta, nome del file, testo, aggiunta (blu), testo che si perde (barrato).</summary>
    internal enum SheetLineKind { Label, File, Text, Added, Lost, Draft }   // Draft = bozza nel riquadro, non ancora aggiunta

    internal sealed class SheetLine
    {
        public SheetLineKind Kind;
        public string Text = "";
        public bool Notes;   // riga della colonna delle note: il numero iniziale è quello della nota
        public bool DraftPart;   // riga della bozza (etichetta compresa): si sostituisce da sola mentre si scrive
        // impaginazione già calcolata (parole e posizioni): rifatta solo se cambiano larghezza, carattere o colore
        internal List<FlowItem> FlowItems;
        internal int FlowWidth = -1, FlowH;
        internal Font FlowFont;
        internal Color FlowColor;
        public SheetLine(SheetLineKind kind, string text) { Kind = kind; Text = text ?? ""; }
    }

    /// <summary>Una parola (o un pezzo) da disegnare in una riga impaginata.</summary>
    internal sealed class FlowItem
    {
        public string Text;
        public Font Font;
        public Color Color;
        public int X, Y;
    }

    /// <summary>Una voce della checklist nella vista: titolo, esito (con quello precedente se cambia), righe.</summary>
    internal sealed class SheetBlock
    {
        public string Id = "", Title = "", Esito = "", OldEsito = "";
        public bool Current, Filled;
        public int DraftAt = -1;   // dove va la bozza tra le righe (dopo i commenti)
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
        private static readonly Color DraftColor = Color.FromArgb(186, 117, 23);   // bozza: arancione, tratteggio a sinistra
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
            return Measure(t.Length == 0 ? " " : t, f, width).Height;
        }

        // misure dei testi a capo (titoli delle voci, etichette): le stesse a ogni ridisposizione, si ricordano
        private readonly Dictionary<string, Size> _measures = new Dictionary<string, Size>(StringComparer.Ordinal);

        private Size Measure(string t, Font f, int width)
        {
            string key = f.GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" +
                width.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + t;
            Size sz;
            if (_measures.TryGetValue(key, out sz)) return sz;
            if (_measures.Count > 4000) _measures.Clear();
            sz = TextRenderer.MeasureText(t, f, new Size(width, int.MaxValue), Wrap);
            _measures[key] = sz;
            return sz;
        }

        /// <summary>Calcola la posizione dei riquadri e l'altezza totale (per lo scorrimento).</summary>
        private void LayoutBlocks()
        {
            CountPaint(true);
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
                case SheetLineKind.Added: return Flow(null, l, l.Notes ? _small : _text, AddedColor, 0, 0, inner - 12, false);
                case SheetLineKind.Draft: return Flow(null, l, _text, DraftColor, 0, 0, inner - 12, false);
                case SheetLineKind.Lost: return Flow(null, l, _strike, UiTheme.Muted, 0, 0, inner, false);
                default: return Flow(null, l, l.Notes ? _small : _text, l.Notes ? UiTheme.Muted : UiTheme.Ink, 0, 0, inner, false);
            }
        }

        // ridisegni troppo frequenti (la finestra aperta che rallenta Revit): si contano e si scrive nel registro
        private int _paints, _layouts;
        private DateTime _paintFrom = DateTime.UtcNow, _paintLogged = DateTime.MinValue;

        private void CountPaint(bool layout)
        {
            if (layout) _layouts++; else _paints++;
            DateTime now = DateTime.UtcNow;
            double secs = (now - _paintFrom).TotalSeconds;
            if (secs < 3) return;
            if ((_paints + _layouts) / secs > 15 && (now - _paintLogged).TotalSeconds > 60)
            {
                _paintLogged = now;
                Log.Write("Checklist", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "anteprima della checklist ridisegnata di continuo: {0} ridisegni e {1} ridisposizioni in {2:0.0} s (riquadro {3}x{4}, contenuto {5}, barra {6})",
                    _paints, _layouts, secs, ClientSize.Width, ClientSize.Height, AutoScrollMinSize.Height, VerticalScroll.Visible));
            }
            _paints = _layouts = 0;
            _paintFrom = now;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            CountPaint(false);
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
            Size ts = Measure(b.Title, _title, titleW);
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
                        Flow(g, l, l.Notes ? _small : _text, AddedColor, x + 10, y, inner - 12, true);
                        break;
                    case SheetLineKind.Lost:
                        Flow(g, l, _strike, UiTheme.Muted, x, y, inner, true);
                        break;
                    case SheetLineKind.Draft:
                        using (var pen = new Pen(DraftColor, 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot }) g.DrawLine(pen, x + 1, y + 1, x + 1, y + h - 1);
                        Flow(g, l, _text, DraftColor, x + 10, y, inner - 12, true);
                        break;
                    default:   // note: più piccole e grigie, per distinguerle dai commenti
                        Flow(g, l, l.Notes ? _small : _text, l.Notes ? UiTheme.Muted : UiTheme.Ink, x, y, inner, true);
                        break;
                }
                y += h + (l.Kind == SheetLineKind.Label ? 2 : 1);
            }
        }

        // ------------------------------------------------------------------ testo con i numeri delle note

        private readonly Font _sup = new Font("Segoe UI", 6.75f);
        private static readonly Color NoteRed = Color.FromArgb(220, 38, 38);
        private const TextFormatFlags One = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        private static readonly System.Text.RegularExpressions.Regex RxWord = new System.Text.RegularExpressions.Regex(@"\S+|\s+");
        private static readonly System.Text.RegularExpressions.Regex RxNoteInText = new System.Text.RegularExpressions.Regex(@"(?<=\))(\d{1,2})(?=[;,.\s]|$)");
        private static readonly System.Text.RegularExpressions.Regex RxNoteAtStart = new System.Text.RegularExpressions.Regex(@"^(\+ )?(\d{1,2})(?=\s)");

        /// <summary>
        /// Pezzi della riga, con i numeri delle note a parte (come nell'Excel): dopo «)» nei commenti, all'inizio della
        /// riga nelle note. Il testo arriva senza formattazione, quindi si riconoscono dalla posizione.
        /// </summary>
        private static List<Tuple<string, bool, string>> Segments(SheetLine l)
        {
            var list = new List<Tuple<string, bool, string>>();
            string t = l.Text;
            if (t.IndexOfAny(new[] { '\u0001', '\u0002', '\u0003', '\u0004' }) >= 0)
            {
                // apici (\u0001…\u0002) e colori (\u0003RRGGBB…\u0004) segnati dal plugin: posizione esatta
                bool sup = false;
                string color = "";
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < t.Length; i++)
                {
                    char ch = t[i];
                    if (ch >= '\u0001' && ch <= '\u0004')
                    {
                        if (sb.Length > 0) list.Add(Tuple.Create(sb.ToString(), sup, sup ? "" : color));
                        sb.Clear();
                        if (ch == '\u0001') sup = true;
                        else if (ch == '\u0002') sup = false;
                        else if (ch == '\u0003') { color = i + 6 < t.Length ? t.Substring(i + 1, 6) : ""; i += 6; }
                        else color = "";
                    }
                    else sb.Append(ch);
                }
                if (sb.Length > 0) list.Add(Tuple.Create(sb.ToString(), sup, sup ? "" : color));
                return list;
            }
            if (l.Notes)
            {
                System.Text.RegularExpressions.Match m = RxNoteAtStart.Match(t);
                if (m.Success)
                {
                    if (m.Groups[1].Success) list.Add(Tuple.Create(m.Groups[1].Value, false, ""));
                    list.Add(Tuple.Create(m.Groups[2].Value, true, ""));
                    t = t.Substring(m.Length);
                }
                list.Add(Tuple.Create(t, false, ""));
                return list;
            }
            int at = 0;
            foreach (System.Text.RegularExpressions.Match m in RxNoteInText.Matches(t))
            {
                if (m.Index > at) list.Add(Tuple.Create(t.Substring(at, m.Index - at), false, ""));
                list.Add(Tuple.Create(m.Value, true, ""));
                at = m.Index + m.Length;
            }
            if (at < t.Length) list.Add(Tuple.Create(t.Substring(at), false, ""));
            return list;
        }

        private static Color HexColor(string rgb, Color fallback)
        {
            int v;
            return int.TryParse(rgb, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out v)
                ? Color.FromArgb((v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF) : fallback;
        }

        private static int W(string s, Font f) { return s.Length == 0 ? 0 : TextRenderer.MeasureText(s, f, new Size(int.MaxValue, int.MaxValue), One).Width; }

        /// <summary>
        /// Testo a capo parola per parola (le parole troppo lunghe, es. elenchi di ID, si spezzano), numeri delle note in
        /// apice e rossi. Disegna se «draw», altrimenti misura soltanto. Restituisce l'altezza.
        /// </summary>
        private int Flow(Graphics g, SheetLine l, Font font, Color color, int x0, int y0, int width, bool draw)
        {
            // le misure costano (una per parola): si fanno una volta e poi si ridisegna dalle posizioni salvate; prima si
            // rimisurava tutto a ogni ridisegno e con celle lunghe lo scorrimento diventava lento
            if (l.FlowItems == null || l.FlowWidth != width || l.FlowFont != font || l.FlowColor != color)
            {
                var items = new List<FlowItem>();
                l.FlowH = LayoutLine(l, font, color, width, items);
                l.FlowItems = items; l.FlowWidth = width; l.FlowFont = font; l.FlowColor = color;
            }
            if (draw)
                foreach (FlowItem it in l.FlowItems)
                    TextRenderer.DrawText(g, it.Text, it.Font, new Point(x0 + it.X, y0 + it.Y), it.Color, One);
            return l.FlowH;
        }

        /// <summary>Impaginazione di una riga: parole con posizione, carattere e colore; restituisce l'altezza.</summary>
        private int LayoutLine(SheetLine l, Font font, Color color, int width, List<FlowItem> items)
        {
            int x0 = 0, y0 = 0;
            // TextRenderer aggiunge un piccolo margine a ogni misura: si toglie, altrimenti le parole risultano distanziate
            int extraN = Math.Max(0, 2 * W("n", font) - W("nn", font)), extraS = Math.Max(0, 2 * W("1", _sup) - W("11", _sup));
            int lineH = font.Height, x = 0, y = 0, space = Math.Max(2, W("n n", font) - W("nn", font));
            width = Math.Max(40, width);
            foreach (Tuple<string, bool, string> seg in Segments(l))
            {
                Font f = seg.Item2 ? _sup : font;
                Color c = seg.Item2 ? NoteRed : seg.Item3.Length == 6 && l.Kind != SheetLineKind.Lost ? HexColor(seg.Item3, color) : color;
                foreach (System.Text.RegularExpressions.Match m in RxWord.Matches(seg.Item1))
                {
                    string w = m.Value;
                    if (w.Trim().Length == 0)
                    {
                        x += space * w.Length;
                        continue;
                    }
                    int extra = seg.Item2 ? extraS : extraN;
                    int ww = Math.Max(1, W(w, f) - extra);
                    if (x > 0 && x + ww > width) { x = 0; y += lineH; }
                    // parola più larga della riga: si spezza dove serve
                    while (ww > width - x && w.Length > 1)
                    {
                        // quanti caratteri stanno nella riga (bisezione: gli elenchi di ID sono lunghi)
                        int lo = 1, hi = w.Length - 1;
                        while (lo < hi)
                        {
                            int mid = (lo + hi + 1) / 2;
                            if (W(w.Substring(0, mid), f) <= width - x) lo = mid; else hi = mid - 1;
                        }
                        int n = lo;
                        items.Add(new FlowItem { Text = w.Substring(0, n), Font = f, Color = c, X = x0 + x, Y = y0 + y });
                        w = w.Substring(n);
                        ww = Math.Max(1, W(w, f) - extra);
                        x = 0;
                        y += lineH;
                    }
                    items.Add(new FlowItem { Text = w, Font = f, Color = c, X = x0 + x, Y = y0 + y - (seg.Item2 ? 1 : 0) });
                    x += ww;
                }
            }
            return y + lineH;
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

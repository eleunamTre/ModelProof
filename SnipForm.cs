using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Strumento di cattura: l'immagine dello schermo appena presa occupa tutto lo schermo, scurita; si trascina un
    /// riquadro per scegliere la parte da tenere. Proposta iniziale: la vista attiva di Revit. Invio, barra spaziatrice o doppio clic =
    /// conferma, Esc = annulla, clic destro = tutta la vista proposta.
    /// </summary>
    internal sealed class SnipForm : Form
    {
        private readonly Bitmap _shot;
        private readonly Bitmap _dark;
        private Rectangle _sel;
        private Point _start;
        private bool _dragging;

        public Rectangle Selection { get { return _sel; } }

        /// <summary>Parte scelta dell'immagine (nuova bitmap) o null se annullato.</summary>
        public static Bitmap Pick(Bitmap shot, Rectangle proposal)
        {
            // finestra creata e mostrata in modalità «DPI per schermo»: coordinate in pixel reali come la cattura,
            // e Windows non la ingrandisce sugli schermi con ridimensionamento diverso
            using (new DpiScope())
            using (var f = new SnipForm(shot, proposal))
            {
                if (f.ShowDialog() != DialogResult.OK) return null;
                Rectangle r = Rectangle.Intersect(f.Selection, new Rectangle(Point.Empty, shot.Size));
                if (r.Width < 4 || r.Height < 4) return null;
                return shot.Clone(r, shot.PixelFormat);
            }
        }

        private SnipForm(Bitmap shot, Rectangle proposal)
        {
            _shot = shot;
            _sel = proposal.Width > 4 && proposal.Height > 4 ? proposal : Rectangle.Empty;
            _dark = new Bitmap(shot.Width, shot.Height);
            using (Graphics g = Graphics.FromImage(_dark))
            {
                g.DrawImage(shot, new Rectangle(0, 0, shot.Width, shot.Height), new Rectangle(0, 0, shot.Width, shot.Height), GraphicsUnit.Pixel);
                using (var b = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRectangle(b, 0, 0, shot.Width, shot.Height);
            }
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Rectangle vs = ViewCapture.LastScreen.Width > 0 ? ViewCapture.LastScreen : SystemInformation.VirtualScreen;   // lo schermo fotografato (pixel reali)
            AutoScaleMode = AutoScaleMode.None;   // niente ridimensionamento di Windows: l'immagine resta 1:1
            Bounds = new Rectangle(vs.Left, vs.Top, shot.Width, shot.Height);
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            Cursor = Cursors.Cross;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
                else if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && _sel.Width > 4) { DialogResult = DialogResult.OK; Close(); }
            };
            MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    if (proposal.Width > 4) { _sel = proposal; DialogResult = DialogResult.OK; Close(); }
                    return;
                }
                _start = e.Location; _dragging = true; _sel = new Rectangle(e.Location, Size.Empty); Invalidate();
            };
            MouseMove += (s, e) =>
            {
                if (!_dragging) return;
                _sel = Rectangle.FromLTRB(Math.Min(_start.X, e.X), Math.Min(_start.Y, e.Y), Math.Max(_start.X, e.X), Math.Max(_start.Y, e.Y));
                Invalidate();
            };
            MouseUp += (s, e) => { _dragging = false; Invalidate(); };
            DoubleClick += (s, e) => { if (_sel.Width > 4) { DialogResult = DialogResult.OK; Close(); } };
        }

        /// <summary>Spostandosi tra schermi con ridimensionamento diverso Windows ridimensionerebbe la finestra: si ignora.</summary>
        protected override void WndProc(ref Message m)
        {
            const int WM_DPICHANGED = 0x02E0;
            if (m.Msg == WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // pixel per pixel: DrawImageUnscaled usa i DPI dell'immagine e sugli schermi ridimensionati (125%, 150%)
            // la ingrandiva («schermo zoomato»)
            g.DrawImage(_dark, new Rectangle(0, 0, _dark.Width, _dark.Height), new Rectangle(0, 0, _dark.Width, _dark.Height), GraphicsUnit.Pixel);
            if (_sel.Width > 0 && _sel.Height > 0)
            {
                g.DrawImage(_shot, _sel, _sel, GraphicsUnit.Pixel);
                using (var pen = new Pen(Color.FromArgb(230, 40, 40), 2) { DashStyle = DashStyle.Dash })
                    g.DrawRectangle(pen, _sel);
            }
            string hint = L.T("Trascina per scegliere la parte da tenere · Invio, barra spaziatrice o doppio clic: conferma · clic destro: tutta la vista · Esc: annulla");
            using (var font = new Font("Segoe UI", 11f))
            {
                SizeF sz = g.MeasureString(hint, font);
                var box = new RectangleF(20, 20, sz.Width + 20, sz.Height + 12);
                using (var b = new SolidBrush(Color.FromArgb(220, 255, 255, 255))) g.FillRectangle(b, box);
                g.DrawString(hint, font, Brushes.Black, 30, 26);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _dark.Dispose();
            base.Dispose(disposing);
        }
    }
}

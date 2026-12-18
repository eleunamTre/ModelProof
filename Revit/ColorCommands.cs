using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Imaging;
using W = System.Windows;
using WM = System.Windows.Media;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ModelProof
{
    /// <summary>
    /// Pulsanti «Colore 1…6» del pannello Colori: un clic accende la regola (gli elementi si colorano nelle viste 3D),
    /// un altro clic la spegne. Senza regola, il clic apre la configurazione.
    /// </summary>
    public abstract class ColorSlotCommand : IExternalCommand
    {
        protected abstract int Slot { get; }

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIDocument uidoc = commandData.Application.ActiveUIDocument;
                Document doc = uidoc.Document;
                List<ColorRule> rules = ColorRules.Load();
                ColorRule r = rules[Slot];

                if (ColorOverlay.IsOn(Slot, doc))
                {
                    ColorOverlay.Off(Slot);
                    ColorButtons.Update(Slot, r, false);
                    uidoc.RefreshActiveView();
                    return Result.Succeeded;
                }
                if (r.IsEmpty)
                {
                    if (!ColorRulesCommand.Configure(commandData, Slot)) return Result.Cancelled;
                    rules = ColorRules.Load();
                    r = rules[Slot];
                    if (r.IsEmpty) return Result.Cancelled;
                }
                // un'altra regola accesa per un altro modello resta nel suo modello; qui si accende per questo
                List<KeyValuePair<Element, Transform>> items = ColorRules.Elements(doc, r);
                bool cut = false;
                int tris = items.Count == 0 ? 0 : ColorOverlay.On(Slot, doc, doc.ActiveView as View3D, items, (byte)r.R, (byte)r.G, (byte)r.B, out cut);
                if (tris == 0)
                {
                    TaskDialog.Show("ModelProof", L.F("«{0}»: nessun elemento da colorare in questo modello.", r.Label) + "\n\n" + r.Describe());
                    ColorButtons.Update(Slot, r, false);
                    return Result.Succeeded;
                }
                ColorButtons.Update(Slot, r, true);
                Log.Write("Colori", r.Label + ": " + items.Count + " elementi, " + tris + " triangoli" + (cut ? " (tagliato)" : ""));
                if (!(doc.ActiveView is View3D))
                    TaskDialog.Show("ModelProof", L.F("«{0}» acceso ({1} elementi): i colori si vedono nelle viste 3D.", r.Label, items.Count));
                else if (cut)
                    TaskDialog.Show("ModelProof", L.F("«{0}»: troppi elementi, ne è colorata solo una parte. Restringi la regola con un parametro.", r.Label));
                uidoc.RefreshActiveView();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Colori", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.ReadOnly)] public class ColorSlot1Command : ColorSlotCommand { protected override int Slot { get { return 0; } } }
    [Transaction(TransactionMode.ReadOnly)] public class ColorSlot2Command : ColorSlotCommand { protected override int Slot { get { return 1; } } }
    [Transaction(TransactionMode.ReadOnly)] public class ColorSlot3Command : ColorSlotCommand { protected override int Slot { get { return 2; } } }
    [Transaction(TransactionMode.ReadOnly)] public class ColorSlot4Command : ColorSlotCommand { protected override int Slot { get { return 3; } } }
    [Transaction(TransactionMode.ReadOnly)] public class ColorSlot5Command : ColorSlotCommand { protected override int Slot { get { return 4; } } }
    [Transaction(TransactionMode.ReadOnly)] public class ColorSlot6Command : ColorSlotCommand { protected override int Slot { get { return 5; } } }

    /// <summary>«Spegni colori»: spegne tutte le regole accese.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class ColorsOffCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            ColorOverlay.AllOff();
            List<ColorRule> rules = ColorRules.Load();
            for (int i = 0; i < ColorRules.Slots; i++) ColorButtons.Update(i, rules[i], false);
            try { commandData.Application.ActiveUIDocument.RefreshActiveView(); } catch { }
            return Result.Succeeded;
        }
    }

    /// <summary>«Configura colori»: regole dei sei pulsanti.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class ColorRulesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            // annullare la finestra non è un comando annullato (prova: dopo Esc i pulsanti del plugin restavano grigi qualche secondo)
            try { Configure(commandData, -1); return Result.Succeeded; }
            catch (Exception ex)
            {
                Log.Error("Colori", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        private static void AddNames(HashSet<string> names, Element e)
        {
            if (e == null) return;
            foreach (Parameter p in e.Parameters)
            {
                try { string n = p.Definition != null ? p.Definition.Name : null; if (!string.IsNullOrWhiteSpace(n)) names.Add(n); }
                catch { }
            }
        }

        /// <summary>Apre la configurazione (con la riga «focus» selezionata); true se salvata.</summary>
        public static bool Configure(ExternalCommandData data, int focus)
        {
            IntPtr owner = IntPtr.Zero;
            try { owner = data.Application.MainWindowHandle; } catch { }
            Document doc = data.Application.ActiveUIDocument.Document;
            // solo le categorie con elementi nel modello o nei collegamenti, con i parametri dei loro elementi
            var docs = new List<Document> { doc };
            foreach (RevitLinkInstance li in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                try { Document ld = li.GetLinkDocument(); if (ld != null && !docs.Contains(ld)) docs.Add(ld); } catch { }
            }
            var cats = new List<KeyValuePair<string, string>>();   // OST_… → nome
            var pars = new Dictionary<string, List<string>>();
            foreach (Category c in doc.Settings.Categories)
            {
                try
                {
                    if (c.CategoryType != CategoryType.Model) continue;
                    BuiltInCategory bic = (BuiltInCategory)(int)c.Id.Value;
                    if (bic == BuiltInCategory.INVALID || !Enum.IsDefined(typeof(BuiltInCategory), bic)) continue;
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    bool any = false;
                    foreach (Document d in docs)
                    {
                        int n = 0;
                        foreach (Element e in new FilteredElementCollector(d).OfCategory(bic).WhereElementIsNotElementType())
                        {
                            if (e.ViewSpecific) continue;
                            any = true;
                            AddNames(names, e);
                            ElementId t = e.GetTypeId();
                            if (t != null && t != ElementId.InvalidElementId) AddNames(names, d.GetElement(t));
                            if (++n >= 3) break;   // i parametri di pochi elementi bastano
                        }
                    }
                    if (!any) continue;
                    cats.Add(new KeyValuePair<string, string>(bic.ToString(), c.Name));
                    pars[bic.ToString()] = names.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
                }
                catch { }
            }
            cats.Sort((a, b) => string.Compare(a.Value, b.Value, StringComparison.CurrentCultureIgnoreCase));
            List<ColorRule> rules = ColorRules.Load();
            using (var f = new ColorRulesForm(rules, cats, pars, focus))
            {
                if (f.ShowDialog(new OwnerWindow(owner)) != System.Windows.Forms.DialogResult.OK) return false;
                ColorRules.Save(f.Rules);
                // regola cambiata: se era accesa si spegne (il disegno sarebbe quello della regola vecchia)
                for (int i = 0; i < ColorRules.Slots; i++)
                {
                    if (f.Changed.Contains(i)) ColorOverlay.Off(i);
                    ColorButtons.Update(i, f.Rules[i], ColorOverlay.IsOn(i, null));
                }
                try { data.Application.ActiveUIDocument.RefreshActiveView(); } catch { }
                return true;
            }
        }
    }

    /// <summary>Pulsanti della barra: testo, suggerimento e icona (quadrato pieno = acceso, bordo = spento).</summary>
    internal static class ColorButtons
    {
        public static readonly PushButton[] Buttons = new PushButton[ColorRules.Slots];

        public static void Update(int slot, ColorRule r, bool on)
        {
            PushButton b = slot >= 0 && slot < Buttons.Length ? Buttons[slot] : null;
            if (b == null) return;
            try
            {
                string label = r.IsEmpty ? L.F("Colore {0}", slot + 1) : r.Label;
                if (label.Length > 22) label = label.Substring(0, 21) + "…";
                b.ItemText = label;
                b.Visible = !r.IsEmpty;   // solo i pulsanti con una regola: gli altri si aggiungono da «Configura colori»
                b.ToolTip = (on ? L.T("Acceso – clic per spegnere. ") : L.T("Spento – clic per accendere. ")) + r.Describe();
                b.Image = Icon(r, on, 16);
                b.LargeImage = Icon(r, on, 32);
            }
            catch (Exception ex) { Log.Debug("Colori", ex.Message); }
        }

        // stesso stile delle icone della barra (Tools/Icons/make_icons.py): linee grigio scuro sottili, cubo isometrico
        private static readonly WM.Color Line = WM.Color.FromRgb(0x4D, 0x4D, 0x4D);

        private static WM.Color Mix(WM.Color c, WM.Color to, double k)
        {
            return WM.Color.FromRgb((byte)(c.R + (to.R - c.R) * k), (byte)(c.G + (to.G - c.G) * k), (byte)(c.B + (to.B - c.B) * k));
        }

        private static void Poly(WM.DrawingContext dc, WM.Color fill, WM.Pen pen, double k, params double[] xy)
        {
            var g = new WM.StreamGeometry();
            using (WM.StreamGeometryContext c = g.Open())
            {
                c.BeginFigure(new W.Point(xy[0] * k, xy[1] * k), true, true);
                for (int i = 2; i < xy.Length; i += 2) c.LineTo(new W.Point(xy[i] * k, xy[i + 1] * k), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(new WM.SolidColorBrush(fill), pen, g);
        }

        /// <summary>
        /// Icona del pulsante: cubo come quelli delle altre icone. Acceso = facce nel colore della regola; spento = cubo
        /// grigio con un pallino del colore.
        /// </summary>
        public static BitmapSource Icon(ColorRule r, bool on, int size)
        {
            WM.Color c = r.IsEmpty ? WM.Color.FromRgb(180, 180, 180) : WM.Color.FromRgb((byte)r.R, (byte)r.G, (byte)r.B);
            WM.Color white = WM.Colors.White, black = WM.Colors.Black;
            WM.Color top = on ? Mix(c, white, 0.55) : white;
            WM.Color left = on ? c : WM.Color.FromRgb(0xE3, 0xE3, 0xE3);
            WM.Color right = on ? Mix(c, black, 0.25) : WM.Color.FromRgb(0xC8, 0xC8, 0xC8);
            double k = size / 32.0;
            var pen = new WM.Pen(new WM.SolidColorBrush(Line), Math.Max(1.0, k)) { LineJoin = WM.PenLineJoin.Round };
            var dv = new WM.DrawingVisual();
            using (WM.DrawingContext dc = dv.RenderOpen())
            {
                // box(16, 28, 11, 12) di make_icons.py
                Poly(dc, left, pen, k, 5, 10.5, 16, 16, 16, 28, 5, 22.5);
                Poly(dc, right, pen, k, 27, 10.5, 16, 16, 16, 28, 27, 22.5);
                Poly(dc, top, pen, k, 16, 5, 27, 10.5, 16, 16, 5, 10.5);
                if (!on)
                    dc.DrawEllipse(new WM.SolidColorBrush(c), new WM.Pen(WM.Brushes.White, Math.Max(1.0, k * 1.5)), new W.Point(25 * k, 24 * k), 5.5 * k, 5.5 * k);
            }
            var bmp = new RenderTargetBitmap(size, size, 96, 96, WM.PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            return bmp;
        }
    }
}

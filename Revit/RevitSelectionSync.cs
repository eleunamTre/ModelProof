using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace ModelProof
{
    /// <summary>
    /// Quando cambia la selezione in Revit, le finestre aperte del plugin (risultati della verifica, elementi fuori
    /// fascia di «Colora per livello») selezionano le righe degli stessi elementi. Le finestre ignorano la selezione
    /// che hanno fatto loro stesse, così non si rincorrono.
    /// </summary>
    internal static class RevitSelectionSync
    {
        public static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                Document doc = e.GetDocument();
                if (doc == null) return;
                // finestra «Annotazioni checklist»: anche elementi dei collegamenti, e anche selezione vuota
                if (ChecklistNotesForm.IsOpen)
                    try { ChecklistNotesForm.OnRevitSelection(ChecklistSelection.Picked(doc, ChecklistSelection.References(e), e.GetSelectedElements())); }
                    catch (Exception ex) { Log.Error("Selezione checklist", ex); }
                ICollection<ElementId> sel = e.GetSelectedElements();
                if (sel == null || sel.Count == 0) return;
                var ids = sel.Select(x => x.Value).ToList();
                string key = Checker.DocumentKey(doc);
                ResultsForm.SyncFromRevit(key, ids);
                LevelLegendForm.SyncFromRevit(key, ids);
                GeometryResultsForm.SyncFromRevit(key, ids);
            }
            catch (Exception ex) { Log.Error("Selezione", ex); }
        }
    }

    /// <summary>Elementi selezionati in Revit tradotti per la checklist: file («File ARC»…), categoria, ID.</summary>
    internal static class ChecklistSelection
    {
        /// <summary>Riferimenti selezionati (anche elementi nei collegamenti). Il metodo c'è da Revit 2023: si chiama per
        /// riflessione, così il codice resta uguale per tutte le versioni.</summary>
        public static IList<Reference> References(object source)
        {
            try
            {
                var m = source.GetType().GetMethod("GetReferences", Type.EmptyTypes);
                if (m != null) return m.Invoke(source, null) as IList<Reference>;
            }
            catch { }
            return null;
        }

        public static List<PickedElement> Picked(Document doc, IList<Reference> refs, ICollection<ElementId> ids)
        {
            var list = new List<PickedElement>();
            ProjectConfig cfg = ChecklistNotesForm.Config;
            string hostLabel = ChecklistNaming.FileLabel(RevitUtil.FileName(doc), cfg);
            var labels = new Dictionary<string, string>();
            var seen = new HashSet<string>();
            if (refs != null)
                foreach (Reference r in refs)
                {
                    try
                    {
                        Element host = doc.GetElement(r.ElementId);
                        if (host == null) continue;
                        var li = host as RevitLinkInstance;
                        if (li != null && r.LinkedElementId != ElementId.InvalidElementId)
                        {
                            Document ld = li.GetLinkDocument();
                            Element el = ld != null ? ld.GetElement(r.LinkedElementId) : null;
                            if (el == null) continue;
                            string fn = RevitUtil.FileName(ld), label;
                            if (!labels.TryGetValue(fn, out label)) labels[fn] = label = ChecklistNaming.FileLabel(fn, cfg);
                            if (seen.Add(fn + "|" + el.Id.Value))
                                list.Add(new PickedElement { File = label, Category = CategoryOf(el), Id = el.Id.Value });
                        }
                        else Add(list, seen, hostLabel, host);
                    }
                    catch { }
                }
            if (ids != null)
                foreach (ElementId id in ids)
                {
                    Element el = doc.GetElement(id);
                    if (el != null && !(el is RevitLinkInstance)) Add(list, seen, hostLabel, el);
                }
            return list;
        }

        private static void Add(List<PickedElement> list, HashSet<string> seen, string label, Element el)
        {
            if (el is RevitLinkInstance) return;
            if (seen.Add("|" + el.Id.Value))
                list.Add(new PickedElement { File = label, Category = CategoryOf(el), Id = el.Id.Value });
        }

        /// <summary>Categoria per il testo dell'annotazione: le facciate continue (muri di tipo «facciata continua») a parte.</summary>
        private static string CategoryOf(Element el)
        {
            try
            {
                var w = el as Wall;
                if (w != null && w.WallType != null && w.WallType.Kind == WallKind.Curtain) return ChecklistNaming.CurtainWalls;
            }
            catch { }
            return el.Category != null ? el.Category.Name : "";
        }
    }

    /// <summary>
    /// Annotazioni checklist, «Elementi dei collegamenti»: riquadro (e clic) sugli elementi dei modelli collegati come
    /// in «Interroga modelli collegati» (nuvole di punti escluse), poi «Fine». Gli elementi scelti diventano la
    /// selezione di Revit (evidenziati) e quella della finestra, pronti per «Aggiungi selezione».
    /// </summary>
    internal sealed class ChecklistLinkPick : IExternalEventHandler
    {
        private static ExternalEvent _event;
        private static ChecklistLinkPick _instance;

        /// <summary>Da chiamare dentro un comando (contesto dell'API).</summary>
        public static void Init()
        {
            if (_event != null) return;
            _instance = new ChecklistLinkPick();
            _event = ExternalEvent.Create(_instance);
        }

        public static bool Request()
        {
            if (_event == null) return false;
            _event.Raise();
            return true;
        }

        public void Execute(UIApplication app)
        {
            try
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null) return;
                LinkPickHandler.FocusRevit(app);
                IList<Reference> refs;
                try
                {
                    refs = uidoc.Selection.PickObjects(Autodesk.Revit.UI.Selection.ObjectType.LinkedElement,
                        new LinkPickHandler.NoPointClouds(uidoc.Document),
                        L.T("Racchiudi in un riquadro (o clicca) gli elementi dei modelli collegati, poi «Fine» – Esc per annullare"));
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return; }
                if (refs == null || refs.Count == 0) return;
                try { uidoc.Selection.SetReferences(refs); } catch { }   // evidenziati in Revit
                ChecklistNotesForm.OnRevitSelection(ChecklistSelection.Picked(uidoc.Document, refs, null));
                ChecklistNotesForm.BackAfterPick();
            }
            catch (Exception ex) { Log.Error("Elementi dei collegamenti", ex); }
        }

        public string GetName() { return "ModelProof – elementi dei collegamenti per la checklist"; }
    }

    /// <summary>
    /// Annotazione selezionata nella finestra: i suoi elementi (ID scritti nel testo) si selezionano in Revit, nel modello
    /// del suo file («File ARC»…: il modello aperto o i collegamenti con quell'etichetta); se il file non si riconosce,
    /// si cercano nel modello aperto e poi nei collegamenti.
    /// </summary>
    internal sealed class ChecklistShow : IExternalEventHandler
    {
        private static ExternalEvent _event;
        private static ChecklistShow _instance;
        private string _label = "";
        private List<long> _ids = new List<long>();

        /// <summary>Elementi selezionati l'ultima volta da qui (per riconoscere la selezione che torna dalla finestra).</summary>
        public static int LastCount;

        public static void Init()
        {
            if (_event != null) return;
            _instance = new ChecklistShow();
            _event = ExternalEvent.Create(_instance);
        }

        public static bool Request(string fileLabel, List<long> ids)
        {
            if (_event == null || ids == null || ids.Count == 0) return false;
            _instance._label = fileLabel ?? "";
            _instance._ids = ids.Distinct().ToList();
            _event.Raise();
            return true;
        }

        public void Execute(UIApplication app)
        {
            try
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null) return;
                Document doc = uidoc.Document;
                ProjectConfig cfg = ChecklistNotesForm.Config;
                string hostLabel = ChecklistNaming.FileLabel(RevitUtil.FileName(doc), cfg);
                var links = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                    .Select(li => new { Li = li, Doc = li.GetLinkDocument() }).Where(x => x.Doc != null)
                    .Select(x => new { x.Li, x.Doc, Label = ChecklistNaming.FileLabel(RevitUtil.FileName(x.Doc), cfg) }).ToList();
                bool hostFirst = _label.Length == 0 || string.Equals(_label, hostLabel, StringComparison.OrdinalIgnoreCase);
                var inLinks = links.Where(x => _label.Length == 0 || string.Equals(x.Label, _label, StringComparison.OrdinalIgnoreCase)).ToList();
                if (!hostFirst && inLinks.Count == 0) { hostFirst = true; inLinks = links; }   // etichetta sconosciuta: dappertutto
                var refs = new List<Reference>();
                var found = new HashSet<long>();
                if (hostFirst)
                    foreach (long id in _ids)
                    {
                        Element el = doc.GetElement(new ElementId(id));
                        if (el == null || el is RevitLinkInstance || el.Category == null) continue;
                        try { refs.Add(new Reference(el)); found.Add(id); } catch { }
                    }
                foreach (var l in inLinks)
                    foreach (long id in _ids)
                    {
                        if (found.Contains(id) && hostFirst) continue;
                        Element el = l.Doc.GetElement(new ElementId(id));
                        if (el == null || el.Category == null) continue;
                        try { refs.Add(new Reference(el).CreateLinkReference(l.Li)); found.Add(id); } catch { }
                    }
                LastCount = refs.Count;
                if (refs.Count == 0) { ChecklistNotesForm.ShowStatus(L.T("Elementi dell'annotazione non trovati nel modello aperto né nei collegamenti.")); return; }
                uidoc.Selection.SetReferences(refs);
                int missing = _ids.Count(i => !found.Contains(i));
                ChecklistNotesForm.ShowStatus(missing == 0 ? L.F("{0} elementi selezionati in Revit.", found.Count)
                    : L.F("{0} elementi selezionati in Revit, {1} non trovati.", found.Count, missing));
            }
            catch (Exception ex) { Log.Error("Elementi dell'annotazione", ex); }
        }

        public string GetName() { return "ModelProof – elementi dell'annotazione in Revit"; }
    }

    /// <summary>
    /// Immagine per il report Word: si cattura tutto lo schermo come lo vede l'utente (con la selezione evidenziata),
    /// rendendo invisibile per un attimo la finestra delle annotazioni, e si passa insieme al rettangolo della vista
    /// attiva di Revit (proposto come ritaglio nello strumento di cattura).
    /// </summary>
    internal sealed class ViewCapture : IExternalEventHandler
    {
        private static ViewCapture _instance;
        private static ExternalEvent _event;
        private System.Windows.Forms.Form _hide;
        private Action<System.Drawing.Bitmap, System.Drawing.Rectangle> _done;

        public static void Init()
        {
            if (_event != null) return;
            _instance = new ViewCapture();
            _event = ExternalEvent.Create(_instance);
        }

        /// <summary>done(immagine dello schermo, rettangolo della vista nell'immagine); immagine null se non riuscita.</summary>
        public static bool Request(System.Windows.Forms.Form hide, Action<System.Drawing.Bitmap, System.Drawing.Rectangle> done)
        {
            if (_event == null) return false;
            _instance._hide = hide;
            _instance._done = done;
            _served = false;
            ExternalEventRequest r = _event.Raise();
            _requested = DateTime.Now;
            Log.Write("Cattura", "richiesta a Revit: " + r);
            // Revit a volte non esegue la richiesta (es. con certi elementi selezionati) mentre il resto funziona: dopo
            // 1,5 s si cattura direttamente; la vista attiva si trova da Windows (finestra attiva dentro Revit)
            if (_fallback == null)
            {
                _fallback = new System.Windows.Forms.Timer { Interval = 1500 };
                _fallback.Tick += (s, e) =>
                {
                    _fallback.Stop();
                    if (_served) return;
                    _served = true;
                    Log.Write("Cattura", "Revit non l'ha eseguita entro 1,5 s: cattura diretta");
                    IntPtr main = _mainHandle != IntPtr.Zero ? _mainHandle : System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                    _instance.Capture(ActiveViewRect(main), main);
                };
            }
            _fallback.Stop();
            _fallback.Start();
            return true;
        }

        private static DateTime _requested = DateTime.MinValue;
        private static System.Windows.Forms.Timer _fallback;
        private static bool _served;
        private static IntPtr _mainHandle = IntPtr.Zero;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out WinRect r);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr l);
        private delegate bool EnumProc(IntPtr hwnd, IntPtr l);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct WinRect { public int Left, Top, Right, Bottom; }

        /// <summary>
        /// Rettangolo della vista attiva senza l'API di Revit: le viste sono finestre figlie dell'area «MDIClient» della
        /// finestra principale; si prende quella attiva. Vuoto se non si trova (allora si cattura lo schermo di Revit).
        /// </summary>
        private static System.Drawing.Rectangle ActiveViewRect(IntPtr main)
        {
            try
            {
                IntPtr mdi = IntPtr.Zero;
                EnumChildWindows(main, (h, l) =>
                {
                    var sb = new System.Text.StringBuilder(64);
                    GetClassName(h, sb, sb.Capacity);
                    if (sb.ToString() == "MDIClient") { mdi = h; return false; }
                    return true;
                }, IntPtr.Zero);
                if (mdi == IntPtr.Zero) return System.Drawing.Rectangle.Empty;
                IntPtr active = SendMessage(mdi, 0x0229, IntPtr.Zero, IntPtr.Zero);   // WM_MDIGETACTIVE
                WinRect r;
                if (active == IntPtr.Zero || !GetWindowRect(active, out r)) return System.Drawing.Rectangle.Empty;
                return new System.Drawing.Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            }
            catch (Exception ex) { Log.Debug("Immagine della vista", ex.Message); return System.Drawing.Rectangle.Empty; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);

        public void Execute(UIApplication app)
        {
            if (_fallback != null) _fallback.Stop();
            if (_served) { Log.Write("Cattura", "eseguita da Revit dopo la cattura diretta: niente da fare"); return; }
            _served = true;
            Log.Write("Cattura", "eseguita da Revit dopo " + Math.Round((DateTime.Now - _requested).TotalMilliseconds) + " ms");
            // solo lo schermo della vista di Revit: una cattura a cavallo di schermi con ridimensionamento diverso
            // (es. 100% e 125%) veniva ingrandita da Windows («tutto zoomato»)
            System.Drawing.Rectangle abs = System.Drawing.Rectangle.Empty;
            try
            {
                _mainHandle = app.MainWindowHandle;
                UIDocument ud = app.ActiveUIDocument;
                View v = ud != null ? ud.ActiveView : null;
                UIView uv = v != null ? ud.GetOpenUIViews().FirstOrDefault(x => x.ViewId == v.Id) : null;
                if (uv != null)
                {
                    Autodesk.Revit.DB.Rectangle r = uv.GetWindowRectangle();
                    abs = new System.Drawing.Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                }
            }
            catch (Exception ex) { Log.Debug("Immagine della vista", ex.Message); }
            Capture(abs, _mainHandle);
        }

        /// <summary>Cattura dello schermo della vista (abs = rettangolo della vista nelle coordinate di Revit, o vuoto).</summary>
        private void Capture(System.Drawing.Rectangle abs, IntPtr mainHandle)
        {
            System.Drawing.Bitmap shot = null;
            System.Drawing.Rectangle view = System.Drawing.Rectangle.Empty;
            double opacity = 1;
            try
            {
                // schermo della vista nelle coordinate di Revit, poi lo stesso schermo in pixel reali (DPI per schermo):
                // con schermi a ridimensionamento diverso Revit vede coordinate «virtuali» e Windows ingrandiva la cattura
                System.Windows.Forms.Screen screen = abs.Width > 0 ? System.Windows.Forms.Screen.FromRectangle(abs)
                    : System.Windows.Forms.Screen.FromHandle(mainHandle);
                System.Drawing.Rectangle logical = screen.Bounds;
                IntPtr monitor = DpiScope.MonitorOf(abs.Width > 0 ? abs : logical);
                System.Drawing.Rectangle lb = DpiScope.BoundsOf(monitor);
                if (lb.Width > 0) logical = lb;
                if (_hide != null && !_hide.IsDisposed) { opacity = _hide.Opacity; _hide.Opacity = 0; _hide.Update(); }
                System.Threading.Thread.Sleep(150);
                using (new DpiScope())
                {
                    System.Drawing.Rectangle vs = DpiScope.BoundsOf(monitor);
                    if (vs.Width <= 0) vs = logical;
                    LastScreen = vs;
                    LastMonitor = monitor;
                    if (abs.Width > 0)
                    {
                        double sx = (double)vs.Width / logical.Width, sy = (double)vs.Height / logical.Height;
                        var scaled = new System.Drawing.Rectangle((int)Math.Round((abs.Left - logical.Left) * sx), (int)Math.Round((abs.Top - logical.Top) * sy),
                            (int)Math.Round(abs.Width * sx), (int)Math.Round(abs.Height * sy));
                        view = System.Drawing.Rectangle.Intersect(scaled, new System.Drawing.Rectangle(0, 0, vs.Width, vs.Height));
                    }
                    shot = new System.Drawing.Bitmap(vs.Width, vs.Height);
                    shot.SetResolution(96, 96);
                    using (var g = System.Drawing.Graphics.FromImage(shot))
                        g.CopyFromScreen(vs.Left, vs.Top, 0, 0, vs.Size);
                }
            }
            catch (Exception ex) { Log.Error("Immagine della vista", ex); if (shot != null) shot.Dispose(); shot = null; }
            finally
            {
                if (_hide != null && !_hide.IsDisposed) _hide.Opacity = opacity;
                try { if (_done != null) _done(shot, view); } catch (Exception ex) { Log.Error("Immagine della vista", ex); }
            }
        }

        /// <summary>Schermo dell'ultima cattura (coordinate dello schermo): lì si apre lo strumento di ritaglio.</summary>
        public static System.Drawing.Rectangle LastScreen = System.Drawing.Rectangle.Empty;

        /// <summary>Schermo dell'ultima cattura (handle), per riaprire lì lo strumento di ritaglio.</summary>
        public static IntPtr LastMonitor = IntPtr.Zero;

        public string GetName() { return "ModelProof – immagine della vista"; }
    }

    /// <summary>Apre la finestra flottante «Annotazioni checklist».</summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class ChecklistNotesCommand : Autodesk.Revit.UI.IExternalCommand
    {
        public Autodesk.Revit.UI.Result Execute(Autodesk.Revit.UI.ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                IntPtr owner = IntPtr.Zero;
                try { owner = commandData.Application.MainWindowHandle; } catch { }
                ProjectConfig cfg = null;
                string path = Settings.Current.ConfigPath;
                if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                    try { cfg = ProjectConfig.Load(path); } catch (Exception ex) { Log.Error("Configurazione", ex); }
                var uidoc = commandData.Application.ActiveUIDocument;
                Document doc = uidoc.Document;
                ViewCapture.Init();
                ChecklistLinkPick.Init();
                ChecklistShow.Init();
                CheckModel.Init();
                ChecklistNotesForm.ShowWindow(owner, cfg, ChecklistNaming.FileLabel(RevitUtil.FileName(doc), cfg), null, doc.PathName);
                List<PickedElement> picked = ChecklistSelection.Picked(doc, ChecklistSelection.References(uidoc.Selection), uidoc.Selection.GetElementIds());
                ChecklistNotesForm.OnRevitSelection(picked);
                return Autodesk.Revit.UI.Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Annotazioni checklist", ex);
                message = ex.Message;
                return Autodesk.Revit.UI.Result.Failed;
            }
        }
    }
}

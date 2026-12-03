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
                                list.Add(new PickedElement { File = label, Category = el.Category != null ? el.Category.Name : "", Id = el.Id.Value });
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
                list.Add(new PickedElement { File = label, Category = el.Category != null ? el.Category.Name : "", Id = el.Id.Value });
        }
    }

    /// <summary>
    /// Immagine della vista attiva di Revit per il report Word: si cattura la parte di schermo della vista (con la
    /// selezione evidenziata, come la vede l'utente), rendendo invisibile per un attimo la finestra delle annotazioni.
    /// </summary>
    internal sealed class ViewCapture : IExternalEventHandler
    {
        private static ViewCapture _instance;
        private static ExternalEvent _event;
        private System.Windows.Forms.Form _hide;
        private Action<string> _done;

        public static void Init()
        {
            if (_event != null) return;
            _instance = new ViewCapture();
            _event = ExternalEvent.Create(_instance);
        }

        public static bool Request(System.Windows.Forms.Form hide, Action<string> done)
        {
            if (_event == null) return false;
            _instance._hide = hide;
            _instance._done = done;
            _event.Raise();
            return true;
        }

        public void Execute(UIApplication app)
        {
            string file = null;
            double opacity = 1;
            try
            {
                UIDocument ud = app.ActiveUIDocument;
                View v = ud != null ? ud.ActiveView : null;
                UIView uv = v != null ? ud.GetOpenUIViews().FirstOrDefault(x => x.ViewId == v.Id) : null;
                if (uv != null)
                {
                    Autodesk.Revit.DB.Rectangle r = uv.GetWindowRectangle();
                    int w = r.Right - r.Left, h = r.Bottom - r.Top;
                    if (w > 10 && h > 10)
                    {
                        if (_hide != null && !_hide.IsDisposed) { opacity = _hide.Opacity; _hide.Opacity = 0; _hide.Update(); }
                        System.Threading.Thread.Sleep(150);
                        System.IO.Directory.CreateDirectory(ChecklistNotes.ImageFolder);
                        file = System.IO.Path.Combine(ChecklistNotes.ImageFolder, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", System.Globalization.CultureInfo.InvariantCulture) + ".png");
                        using (var bmp = new System.Drawing.Bitmap(w, h))
                        {
                            using (var g = System.Drawing.Graphics.FromImage(bmp))
                                g.CopyFromScreen(r.Left, r.Top, 0, 0, new System.Drawing.Size(w, h));
                            bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Error("Immagine della vista", ex); file = null; }
            finally
            {
                if (_hide != null && !_hide.IsDisposed) _hide.Opacity = opacity;
                try { if (_done != null) _done(file); } catch (Exception ex) { Log.Error("Immagine della vista", ex); }
            }
        }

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
                ChecklistNotesForm.ShowWindow(owner, cfg, ChecklistNaming.FileLabel(RevitUtil.FileName(doc), cfg), null);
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

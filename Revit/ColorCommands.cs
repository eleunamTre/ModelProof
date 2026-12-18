using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ModelProof
{
    /// <summary>
    /// «Colori»: apre la finestra delle regole colore (non modale). Ogni regola ha l'occhio per accendere e spegnere i
    /// suoi colori nelle viste 3D; il modello non cambia.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class ColorsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                Open(commandData);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Colori", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        /// <summary>Apre (o porta davanti) la finestra Colori. Nel contesto dell'API.</summary>
        public static void Open(ExternalCommandData commandData)
        {
            ColorHandler.Init();
            IntPtr owner = IntPtr.Zero;
            try { owner = commandData.Application.MainWindowHandle; } catch { }
            Document doc = commandData.Application.ActiveUIDocument.Document;
            List<KeyValuePair<string, string>> cats;
            Dictionary<string, List<string>> pars;
            Scan(doc, out cats, out pars);
            ColorRulesForm.ShowWindow(owner, cats, pars);
        }

        /// <summary>Categorie con elementi nel modello o nei collegamenti, con i parametri di pochi loro elementi.</summary>
        public static void Scan(Document doc, out List<KeyValuePair<string, string>> cats, out Dictionary<string, List<string>> pars)
        {
            var docs = new List<Document> { doc };
            foreach (RevitLinkInstance li in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                try { Document ld = li.GetLinkDocument(); if (ld != null && !docs.Contains(ld)) docs.Add(ld); } catch { }
            }
            cats = new List<KeyValuePair<string, string>>();   // OST_… → nome
            pars = new Dictionary<string, List<string>>();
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
    }

    /// <summary>
    /// «Spegni colori» / «Accendi colori»: interruttore generale. Spento, niente è colorato ma gli occhi della finestra
    /// restano come sono; acceso, si colorano tutte le regole con l'occhio acceso (ricalcolate sulla vista attiva).
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class ColorsOffCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                ColorHandler.Init();
                UIDocument uidoc = commandData.Application.ActiveUIDocument;
                if (ColorToggle.MasterOn)
                {
                    ColorOverlay.AllOff();
                    ColorToggle.MasterOn = false;
                    ColorRulesForm.Refresh(null);
                }
                else
                {
                    List<ColorRule> visible = ColorRules.Load().Where(r => r.Visible).ToList();
                    if (visible.Count == 0)
                    {
                        // niente da accendere: si apre la finestra (niente messaggio da chiudere, che con Esc lasciava
                        // la barra di Revit grigia per qualche secondo)
                        ColorsCommand.Open(commandData);
                        ColorRulesForm.Say(L.T("Nessuna regola con l'occhio acceso: accendi l'occhio delle regole da colorare."));
                        return Result.Succeeded;
                    }
                    ColorToggle.MasterOn = true;
                    ColorRulesForm.Refresh(visible.Select(r => ColorHandler.TurnOn(uidoc.Document, r)).ToList());
                }
                ColorToggle.Update();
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

    /// <summary>Interruttore generale dei colori e il suo pulsante nella barra.</summary>
    internal static class ColorToggle
    {
        public static PushButton Button;
        /// <summary>Colori accesi: si disegnano le regole con l'occhio acceso.</summary>
        public static bool MasterOn;   // all'avvio spenti: «Accendi colori» o un occhio li accendono

        public static void Update()
        {
            if (Button == null) return;
            try
            {
                Button.ItemText = MasterOn ? L.T("Spegni\ncolori") : L.T("Accendi\ncolori");
                Button.ToolTip = MasterOn ? L.T("Spegne tutti i colori; gli occhi nella finestra Colori restano come sono.")
                                          : L.T("Riaccende i colori delle regole con l'occhio acceso nella finestra Colori.");
                string icon = MasterOn ? "colorson" : "colorsoff";   // lo stato attuale: acceso = cubo colorato
                Button.LargeImage = App.Icon(icon, 32);
                Button.Image = App.Icon(icon, 16);
            }
            catch (Exception ex) { Log.Debug("Colori", ex.Message); }
        }
    }

    /// <summary>Esito dell'accensione di una regola, per la riga della finestra.</summary>
    internal sealed class ColorResult
    {
        public string Id = "";
        public bool On;
        public int Elements;
        public bool Cut;
        public bool Not3D;
        public string Error;
    }

    /// <summary>
    /// Accende e spegne le regole chieste dalla finestra (non modale): la geometria si legge nel contesto dell'API,
    /// quindi la richiesta passa da un ExternalEvent.
    /// </summary>
    internal sealed class ColorHandler : IExternalEventHandler
    {
        private static ColorHandler _instance;
        private static ExternalEvent _event;
        private readonly object _lock = new object();
        private readonly List<Tuple<ColorRule, bool>> _queue = new List<Tuple<ColorRule, bool>>();
        private Action<List<ColorResult>> _done;

        public static void Init()
        {
            if (_event != null) return;
            _instance = new ColorHandler();
            _event = ExternalEvent.Create(_instance);
        }

        /// <summary>on = true accende (o ricalcola), false spegne; rule null = interruttore generale (on: tutte le regole
        /// con l'occhio acceso, off: niente).</summary>
        public static void Request(ColorRule rule, bool on, Action<List<ColorResult>> done)
        {
            if (_event == null) return;
            lock (_instance._lock)
            {
                _instance._queue.Add(Tuple.Create(rule, on));
                _instance._done = done;
            }
            _event.Raise();
        }

        public void Execute(UIApplication app)
        {
            List<Tuple<ColorRule, bool>> work;
            Action<List<ColorResult>> done;
            lock (_lock) { work = _queue.ToList(); _queue.Clear(); done = _done; }
            var results = new List<ColorResult>();
            try
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null) return;
                Document doc = uidoc.Document;
                foreach (var w in work)
                {
                    ColorRule r = w.Item1;
                    if (r == null)
                    {
                        ColorOverlay.AllOff();
                        ColorToggle.MasterOn = w.Item2;
                        if (w.Item2) foreach (ColorRule v in ColorRules.Load().Where(x => x.Visible)) results.Add(TurnOn(doc, v));
                        continue;
                    }
                    var res = new ColorResult { Id = r.Id };
                    try
                    {
                        if (!w.Item2) ColorOverlay.Off(r.Id);
                        else res = TurnOn(doc, r);
                    }
                    catch (Exception ex) { Log.Error("Colori", ex); res.Error = ex.Message; ColorOverlay.Off(r.Id); }
                    results.Add(res);
                }
                uidoc.RefreshActiveView();
                ColorToggle.Update();
            }
            catch (Exception ex) { Log.Error("Colori", ex); }
            finally
            {
                if (done != null) try { done(results); } catch (Exception ex) { Log.Error("Colori", ex); }
            }
        }

        /// <summary>Accende (o ricalcola) una regola nel documento, sulla vista attiva. Nel contesto dell'API.</summary>
        public static ColorResult TurnOn(Document doc, ColorRule r)
        {
            var res = new ColorResult { Id = r.Id };
            try
            {
                if (r.IsEmpty) { ColorOverlay.Off(r.Id); res.Error = L.T("manca la categoria"); return res; }
                List<KeyValuePair<Element, Transform>> items = ColorRules.Elements(doc, r);
                bool cut = false;
                int tris = items.Count == 0 ? 0 : ColorOverlay.On(r.Id, doc, doc.ActiveView as View3D, items, (byte)r.R, (byte)r.G, (byte)r.B, out cut);
                if (tris == 0) { ColorOverlay.Off(r.Id); res.Error = L.T("nessun elemento in questo modello"); return res; }
                res.On = true;
                res.Elements = items.Count;
                res.Cut = cut;
                res.Not3D = !(doc.ActiveView is View3D);
                Log.Write("Colori", r.Label + ": " + items.Count + " elementi, " + tris + " triangoli" + (cut ? " (tagliato)" : ""));
            }
            catch (Exception ex) { Log.Error("Colori", ex); res.Error = ex.Message; ColorOverlay.Off(r.Id); }
            return res;
        }

        public string GetName() { return "ModelProof – colori"; }
    }
}

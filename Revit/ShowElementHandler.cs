using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ModelProof
{
    /// <summary>Cosa fare con gli elementi chiesti dalla finestra dei risultati.</summary>
    internal enum ShowMode
    {
        Select,     // seleziona (evidenziati in blu da Revit)
        Zoom,       // seleziona e inquadra
        Isolate,    // seleziona e isola temporaneamente nella vista attiva
        Reset,      // toglie l'isolamento temporaneo della vista attiva
        SectionBox, // vista 3D attiva: riquadro di sezione attorno al problema e zoom
        ClearBox    // vista 3D attiva: toglie il riquadro di sezione
    }

    /// <summary>
    /// Seleziona, inquadra o isola elementi dalla finestra dei risultati. La finestra non è modale, quindi la
    /// richiesta passa da un ExternalEvent e Revit la esegue quando può. Il modello non viene modificato:
    /// l'isolamento è quello temporaneo della vista (occhiali in basso), che non si salva.
    /// </summary>
    internal sealed class ShowElementHandler : IExternalEventHandler
    {
        private static ShowElementHandler _instance;
        private static ExternalEvent _event;

        private List<long> _ids = new List<long>();
        private string _documentKey;
        private ShowMode _mode;
        private List<long> _others = new List<long>();
        private double[] _spot;
        /// <summary>Punti (x, y, z…) di un tratto da disegnare in giallo sopra la vista insieme al riquadro (perimetro).</summary>
        public static double[] PreviewPath;

        /// <summary>Da chiamare dentro un comando (contesto dell'API).</summary>
        public static void Init()
        {
            if (_event != null) return;
            _instance = new ShowElementHandler();
            _event = ExternalEvent.Create(_instance);
        }

        /// <summary>others: elementi citati nel problema (es. il muro vicino); con SectionBox il riquadro si stringe
        /// sulla zona in cui gli elementi della riga e quelli citati si incontrano.</summary>
        public static void Request(string documentKey, IEnumerable<long> ids, ShowMode mode, IEnumerable<long> others = null, double[] spot = null)
        {
            if (_instance != null) _instance._spot = spot;
            if (_event == null) return;
            _instance._ids = ids.Where(i => i >= 0).Distinct().ToList();
            _instance._others = others == null ? new List<long>() : others.Where(i => i >= 0 && !_instance._ids.Contains(i)).Distinct().ToList();
            _instance._documentKey = documentKey;
            _instance._mode = mode;
            if (_instance._ids.Count == 0 && mode != ShowMode.Reset && mode != ShowMode.ClearBox) return;
            _event.Raise();
        }

        public void Execute(UIApplication app)
        {
            try
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null) return;
                Document doc = uidoc.Document;
                if (!string.Equals(Checker.DocumentKey(doc), _documentKey, StringComparison.OrdinalIgnoreCase))
                {
                    TaskDialog.Show("ModelProof", L.T("Il progetto attivo non è quello verificato: attiva la sua finestra e riprova."));
                    return;
                }
                View view = uidoc.ActiveView;

                if (_mode == ShowMode.Reset)
                {
                    if (view != null && view.IsTemporaryHideIsolateActive())
                        using (var t = new Transaction(doc, "ModelProof: " + L.T("ripristina vista")))
                        {
                            t.Start();
                            view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                            t.Commit();
                        }
                    return;
                }
                if (_mode == ShowMode.ClearBox)
                {
                    var v3 = view as View3D;
                    bool box = v3 != null && v3.IsSectionBoxActive, iso = view != null && view.IsTemporaryHideIsolateActive();
                    List<ElementId> shapes = OverlapShapes(doc);
                    if (OverlapPreview.HasShapes) { OverlapPreview.Clear(); try { uidoc.RefreshActiveView(); } catch { } }
                    if (box || iso || shapes.Count > 0)
                        using (var t = new Transaction(doc, "ModelProof: " + L.T("togli riquadro di sezione")))
                        {
                            t.Start();
                            if (box) v3.IsSectionBoxActive = false;
                            if (iso) view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                            if (shapes.Count > 0) doc.Delete(shapes);
                            t.Commit();
                        }
                    return;
                }

                var ids = new List<ElementId>();
                foreach (long v in _ids)
                {
                    var id = new ElementId(v);
                    if (doc.GetElement(id) != null) ids.Add(id);
                }
                if (ids.Count == 0) return;
                if (_mode == ShowMode.SectionBox)
                {
                    var all = new List<ElementId>(ids);
                    foreach (long v in _others) { var id = new ElementId(v); if (doc.GetElement(id) != null) all.Add(id); }
                    uidoc.Selection.SetElementIds(all);
                    Box(uidoc, doc, view, ids, all.Skip(ids.Count).ToList(), _spot);
                    return;
                }
                uidoc.Selection.SetElementIds(ids);

                if (_mode == ShowMode.Zoom)
                {
                    try { uidoc.ShowElements(ids); }
                    catch (Exception ex) { Log.Debug("Mostra elementi", ex.Message); }
                }
                else if (_mode == ShowMode.Isolate && view != null)
                {
                    try
                    {
                        using (var t = new Transaction(doc, "ModelProof: " + L.T("isola elementi")))
                        {
                            t.Start();
                            if (view.IsTemporaryHideIsolateActive()) view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                            view.IsolateElementsTemporary(ids);
                            t.Commit();
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Isola elementi", ex.Message);
                        TaskDialog.Show("ModelProof", L.T("Nella vista attiva non si possono isolare questi elementi (es. vista abaco o tavola)."));
                    }
                }
                Log.Debug("Mostra elementi", _mode + ": " + ids.Count + " elementi");
            }
            catch (Exception ex) { Log.Error("Mostra elementi", ex); }
        }

        /// <summary>
        /// Riquadro di sezione nella vista 3D attiva attorno agli elementi, con 1 m di margine. Con elementi citati
        /// (es. il muro vicino a un raccordo) il riquadro è solo la zona in cui i due si incontrano, non i muri interi.
        /// </summary>
        /// <summary>Un listello (8 x 20 cm) lungo ogni segmento del tratto, per disegnarlo sopra la vista.</summary>
        private static List<Solid> PathSolids(double[] path)
        {
            var res = new List<Solid>();
            if (path == null || path.Length < 3) return res;
            try
            {
                double w = 0.04 / 0.3048, hgt = 0.2 / 0.3048;
                var pts = new List<XYZ>();
                for (int i = 0; i + 2 < path.Length; i += 3) pts.Add(new XYZ(path[i], path[i + 1], path[i + 2]));
                if (pts.Count == 1) pts.Add(pts[0] + new XYZ(0.25 / 0.3048, 0, 0));
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    XYZ a = pts[i], b = pts[i + 1];
                    XYZ d = new XYZ(b.X - a.X, b.Y - a.Y, 0);
                    if (d.GetLength() < 0.01) continue;
                    // segmenti non contigui (salto tra due lati lontani): non si uniscono
                    if (d.GetLength() > 1.0 / 0.3048) continue;
                    XYZ n = new XYZ(-d.Y, d.X, 0).Normalize() * w;
                    XYZ a0 = new XYZ(a.X, a.Y, a.Z - hgt / 2), b0 = new XYZ(b.X, b.Y, a.Z - hgt / 2);
                    var loop = new CurveLoop();
                    loop.Append(Line.CreateBound(a0 + n, b0 + n));
                    loop.Append(Line.CreateBound(b0 + n, b0 - n));
                    loop.Append(Line.CreateBound(b0 - n, a0 - n));
                    loop.Append(Line.CreateBound(a0 - n, a0 + n));
                    res.Add(GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { loop }, XYZ.BasisZ, hgt));
                }
            }
            catch (Exception ex) { Log.Error("Disegno del tratto", ex); }
            return res;
        }

        private static void Box(UIDocument uidoc, Document doc, View view, List<ElementId> main, List<ElementId> others, double[] spot)
        {
            var v3 = view as View3D;
            if (v3 == null || v3.IsTemplate)
            {
                TaskDialog.Show("ModelProof", L.T("Il riquadro di sezione si crea in una vista 3D: attiva la vista 3D del controllo (o un'altra vista 3D) e riprova."));
                return;
            }
            double m = 1.0 / 0.3048;
            BoundingBoxXYZ a = Union(doc, main, m), b = Union(doc, others, m);
            if (a == null) return;
            BoundingBoxXYZ box = a;
            // parte in comune tra gli elementi della riga e quelli citati (es. testa di un muro dentro l'altro)
            var common = new List<Solid>();
            foreach (ElementId x in main)
                foreach (ElementId y in others)
                {
                    List<Solid> part = GeometryChecks.Intersection(doc.GetElement(x), doc.GetElement(y));
                    common.AddRange(part);
                    // diagnostica: quanto è grande la parte in comune e a che quote (per capire cosa si colora)
                    BoundingBoxXYZ pb = SolidsBox(part);
                    Log.Write("Riquadro di sezione", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "#{0} con #{1}: {2} solidi in comune, {3:0.00} dm³{4}", x.Value, y.Value, part.Count, part.Sum(q => q.Volume) * 28.3168,
                        pb == null ? "" : string.Format(System.Globalization.CultureInfo.InvariantCulture, ", ingombro {0:0} x {1:0} x {2:0} cm, quota {3:0.00}–{4:0.00} m",
                            (pb.Max.X - pb.Min.X) * 30.48, (pb.Max.Y - pb.Min.Y) * 30.48, (pb.Max.Z - pb.Min.Z) * 30.48, pb.Min.Z * 0.3048, pb.Max.Z * 0.3048)));
                }
            BoundingBoxXYZ cb = SolidsBox(common);
            // parte in comune disegnata in giallo sopra la vista (DirectContext3D): nessun elemento nel modello
            if (common.Count > 0) OverlapPreview.Show(doc, common); else OverlapPreview.Clear();
            if (spot != null && spot.Length == 6)
            {
                // tratto del perimetro: riquadro attorno al tratto (80 cm in pianta, 1 m in altezza) e tratto in giallo
                double h = 0.8 / 0.3048, zz = 1.0 / 0.3048;
                box = new BoundingBoxXYZ { Min = new XYZ(spot[0] - h, spot[1] - h, spot[2] - zz), Max = new XYZ(spot[3] + h, spot[4] + h, spot[5] + zz) };
                List<Solid> marks = PathSolids(PreviewPath);
                if (marks.Count > 0) OverlapPreview.Show(doc, marks);
            }
            else if (cb != null)
            {
                double h = 0.6 / 0.3048, z = 0.3 / 0.3048;
                box = new BoundingBoxXYZ { Min = new XYZ(cb.Min.X - h, cb.Min.Y - h, cb.Min.Z - z), Max = new XYZ(cb.Max.X + h, cb.Max.Y + h, cb.Max.Z + z) };
            }
            else if (spot != null && spot.Length == 3)
            {
                // punto preciso del problema: 1 m attorno in pianta, in altezza quanto l'elemento
                double h = 0.8 / 0.3048;
                box = new BoundingBoxXYZ { Min = new XYZ(spot[0] - h, spot[1] - h, a.Min.Z + m / 4), Max = new XYZ(spot[0] + h, spot[1] + h, a.Max.Z - m / 4) };
            }
            else if (b != null)
            {
                var min = new XYZ(Math.Max(a.Min.X, b.Min.X), Math.Max(a.Min.Y, b.Min.Y), Math.Max(a.Min.Z, b.Min.Z));
                var max = new XYZ(Math.Min(a.Max.X, b.Max.X), Math.Min(a.Max.Y, b.Max.Y), Math.Min(a.Max.Z, b.Max.Z));
                if (min.X < max.X && min.Y < max.Y && min.Z < max.Z) box = new BoundingBoxXYZ { Min = min, Max = max };
                else box = new BoundingBoxXYZ { Min = new XYZ(Math.Min(a.Min.X, b.Min.X), Math.Min(a.Min.Y, b.Min.Y), Math.Min(a.Min.Z, b.Min.Z)),
                                                Max = new XYZ(Math.Max(a.Max.X, b.Max.X), Math.Max(a.Max.Y, b.Max.Y), Math.Max(a.Max.Z, b.Max.Z)) };
            }
            try
            {
                using (var t = new Transaction(doc, "ModelProof: " + L.T("riquadro di sezione")))
                {
                    t.Start();
                    v3.SetSectionBox(new BoundingBoxXYZ { Min = box.Min, Max = box.Max });
                    v3.IsSectionBoxActive = true;
                    // eventuali forme gialle lasciate da una versione precedente del plugin: si tolgono
                    List<ElementId> old = OverlapShapes(doc);
                    if (old.Count > 0) doc.Delete(old);
                    // parte in comune: in giallo da OverlapPreview (solo disegno), muri trasparenti per vederla dentro
                    if (common.Count > 0)
                        foreach (ElementId id in main.Concat(others))
                            try { OverrideGraphicSettings o = v3.GetElementOverrides(id); o.SetSurfaceTransparency(60); v3.SetElementOverrides(id, o); } catch { }
                    // con elementi citati (es. due muri da raccordare): solo loro, isolati temporaneamente
                    if (others.Count > 0)
                        try
                        {
                            if (v3.IsTemporaryHideIsolateActive()) v3.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                            v3.IsolateElementsTemporary(main.Concat(others).ToList());
                        }
                        catch (Exception ex) { Log.Debug("Riquadro di sezione", ex.Message); }
                    t.Commit();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Riquadro di sezione", ex.Message);
                TaskDialog.Show("ModelProof", L.T("In questa vista 3D il riquadro di sezione non si può cambiare (es. bloccato dal modello di vista)."));
                return;
            }
            try
            {
                UIView ui = uidoc.GetOpenUIViews().FirstOrDefault(u => u.ViewId == v3.Id);
                if (ui != null) ui.ZoomAndCenterRectangle(box.Min, box.Max);
                uidoc.RefreshActiveView();
            }
            catch (Exception ex) { Log.Debug("Riquadro di sezione", ex.Message); }
        }

        private const string ShapeApp = "ModelProof";

        /// <summary>Forme gialle create dalla versione 75 del plugin (non più usate): si cercano solo per toglierle.</summary>
        private static List<ElementId> OverlapShapes(Document doc)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(DirectShape)).Cast<DirectShape>()
                .Where(d => d.ApplicationId == ShapeApp && d.ApplicationDataId == "overlap").Select(d => d.Id).ToList();
        }

        private static BoundingBoxXYZ SolidsBox(List<Solid> solids)
        {
            BoundingBoxXYZ r = null;
            foreach (Solid s in solids)
            {
                BoundingBoxXYZ bb = s.GetBoundingBox();
                if (bb == null) continue;
                foreach (XYZ c in new[] { bb.Min, bb.Max, new XYZ(bb.Min.X, bb.Max.Y, bb.Min.Z), new XYZ(bb.Max.X, bb.Min.Y, bb.Max.Z) })
                {
                    XYZ q = bb.Transform.OfPoint(c);
                    if (r == null) r = new BoundingBoxXYZ { Min = q, Max = q };
                    else r = new BoundingBoxXYZ { Min = new XYZ(Math.Min(r.Min.X, q.X), Math.Min(r.Min.Y, q.Y), Math.Min(r.Min.Z, q.Z)),
                                                  Max = new XYZ(Math.Max(r.Max.X, q.X), Math.Max(r.Max.Y, q.Y), Math.Max(r.Max.Z, q.Z)) };
                }
            }
            return r;
        }

        private static BoundingBoxXYZ Union(Document doc, List<ElementId> ids, double margin)
        {
            BoundingBoxXYZ r = null;
            foreach (ElementId id in ids)
            {
                BoundingBoxXYZ bb = null;
                try { Element e = doc.GetElement(id); if (e != null) bb = e.get_BoundingBox(null); } catch { }
                if (bb == null) continue;
                XYZ lo = bb.Transform.OfPoint(bb.Min), hi = bb.Transform.OfPoint(bb.Max);
                var min = new XYZ(Math.Min(lo.X, hi.X) - margin, Math.Min(lo.Y, hi.Y) - margin, Math.Min(lo.Z, hi.Z) - margin / 2);
                var max = new XYZ(Math.Max(lo.X, hi.X) + margin, Math.Max(lo.Y, hi.Y) + margin, Math.Max(lo.Z, hi.Z) + margin / 2);
                if (r == null) r = new BoundingBoxXYZ { Min = min, Max = max };
                else r = new BoundingBoxXYZ { Min = new XYZ(Math.Min(r.Min.X, min.X), Math.Min(r.Min.Y, min.Y), Math.Min(r.Min.Z, min.Z)),
                                              Max = new XYZ(Math.Max(r.Max.X, max.X), Math.Max(r.Max.Y, max.Y), Math.Max(r.Max.Z, max.Z)) };
            }
            return r;
        }

        public string GetName()
        {
            return "ModelProof - mostra elementi";
        }
    }
}

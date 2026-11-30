using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace ModelProof
{
    /// <summary>
    /// Controlli geometrici: muri a contatto con il solaio sotto e con quello (o il controsoffitto, il tetto) sopra;
    /// perimetro di solai e controsoffitti lungo i muri. Solo lettura; servono una vista 3D per i raggi.
    /// </summary>
    internal sealed partial class Checker
    {
        // ------------------------------------------------------------------ muri a contatto

        /// <summary>
        /// Per ogni muro di base (non facciate continue) si lanciano raggi verticali da 3 punti dell'asse (20, 50, 80% della
        /// lunghezza): verso il basso da 50 cm sopra la base, verso l'alto da 50 cm sotto la sommità, contro solai, tetti,
        /// controsoffitti e fondazioni. Si segnala il distacco più grande oltre la tolleranza («tolleranza_mm», di base
        /// 10): base staccata dal solaio sotto, sommità che non arriva a ciò che sta sopra. Le compenetrazioni (es. base
        /// al grezzo dentro il pacchetto del pavimento) non sono un problema. Chiavi «sotto» e «sopra» (si/no) per
        /// controllare un solo lato. Muri senza niente sotto o sopra: non controllati da quel lato.
        /// </summary>
        private void CheckWallContact(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            double tol = Math.Max(rule.ToleranceMm, 1) / 304.8;
            bool below = !IsNo(rule.Get("sotto", "si")), above = !IsNo(rule.Get("sopra", "si"));
            View3D view = RayView();
            if (view == null)
            {
                rr.Note = L.T("serve una vista 3D non prospettica (es. {3D}) per lanciare i raggi");
                return;
            }
            var cats = new List<BuiltInCategory> { BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_StructuralFoundation };
            var ri = new ReferenceIntersector(new ElementMulticategoryFilter(cats), FindReferenceTarget.Face, view) { FindReferencesInRevitLinks = false };

            foreach (Wall w in _instances.OfType<Wall>())
            {
                try
                {
                    if (w.WallType == null || w.WallType.Kind != WallKind.Basic) continue;
                    var lc = w.Location as LocationCurve;
                    BoundingBoxXYZ bb = w.get_BoundingBox(null);
                    if (lc == null || lc.Curve == null || bb == null) continue;
                    double baseZ = bb.Min.Z, topZ = bb.Max.Z;
                    if (topZ - baseZ < 0.6 / 0.3048) continue;   // muretti sotto 60 cm: non controllati
                    double shift = CenterShift(w);
                    rr.Checked++;
                    double gapBelow = 0, gapAbove = 0;
                    bool anyBelow = false, anyAbove = false;
                    foreach (double u in new[] { 0.2, 0.5, 0.8 })
                    {
                        XYZ p = lc.Curve.Evaluate(u, true);
                        XYZ c = new XYZ(p.X + w.Orientation.X * shift, p.Y + w.Orientation.Y * shift, 0);
                        if (below)
                        {
                            ReferenceWithContext hit = ri.FindNearest(new XYZ(c.X, c.Y, baseZ + 0.5 / 0.3048), new XYZ(0, 0, -1));
                            if (hit != null && hit.Proximity < 3.0 / 0.3048)
                            {
                                anyBelow = true;
                                double z = hit.GetReference().GlobalPoint.Z;
                                if (baseZ - z > gapBelow) gapBelow = baseZ - z;   // solaio più in basso della base: distacco
                            }
                        }
                        if (above)
                        {
                            ReferenceWithContext hit = ri.FindNearest(new XYZ(c.X, c.Y, topZ - 0.5 / 0.3048), XYZ.BasisZ);
                            if (hit != null && hit.Proximity < 3.0 / 0.3048)
                            {
                                anyAbove = true;
                                double z = hit.GetReference().GlobalPoint.Z;
                                if (z - topZ > gapAbove) gapAbove = z - topZ;      // ciò che sta sopra è più in alto: distacco
                            }
                        }
                    }
                    var problems = new List<string>();
                    if (anyBelow && gapBelow > tol) problems.Add(L.F("base staccata dal solaio sotto di {0} cm", Cm(gapBelow)));
                    if (anyAbove && gapAbove > tol) problems.Add(L.F("sommità staccata da ciò che sta sopra di {0} cm", Cm(gapAbove)));
                    if (problems.Count > 0)
                        rr.Issues.Add(ControlIssue(rule, error, L.T("Contatto"), w.Name, string.Join("; ", problems), w));
                    else
                    {
                        Issue ok = ControlIssue(rule, false, L.T("Contatto"), w.Name,
                            !anyBelow && !anyAbove ? L.T("niente sotto né sopra (non controllato)") : L.T("a contatto"), w);
                        ok.Ok = true;
                        rr.Issues.Add(ok);
                    }
                }
                catch (Exception ex) { Log.Error("Contatto muri", ex); }
            }
        }

        // ------------------------------------------------------------------ perimetro di solai e controsoffitti

        /// <summary>
        /// Il bordo (schizzo) di ogni solaio e controsoffitto («oggetti» = solai ; controsoffitti) dovrebbe correre lungo
        /// i muri: un punto del bordo è «su un muro» se sta dentro lo spessore di un muro (più la tolleranza,
        /// «tolleranza_mm», di base 20) che alla quota dell'elemento c'è. Si misura il bordo ogni 25 cm; se la parte che
        /// non sta su nessun muro supera «scarto_m» (di base 0,20 m) si segnala quanta è. Balconi e sbalzi hanno bordi
        /// liberi per natura: si escludono a mano.
        /// </summary>
        private void CheckPerimeterOnWalls(Rule rule, RuleResult rr)
        {
            bool error = rule.Severity == "errore";
            double tol = Math.Max(rule.ToleranceMm, 1) / 304.8;
            double allowed;
            if (!double.TryParse(rule.Get("scarto_m", "0.20").Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out allowed)) allowed = 0.20;
            allowed /= 0.3048;
            string what = rule.Get("oggetti", "solai ; controsoffitti").ToLowerInvariant();
            bool floors = what.Contains("solai"), ceilings = what.Contains("controsoffitti");

            var walls = new List<Tuple<Wall, Curve, double, double, double, BoundingBoxXYZ>>();   // muro, asse, mezzo spessore, quota base, quota sommità, ingombro
            foreach (Wall w in _instances.OfType<Wall>())
            {
                try
                {
                    var lc = w.Location as LocationCurve;
                    BoundingBoxXYZ bb = w.get_BoundingBox(null);
                    if (lc == null || lc.Curve == null || bb == null) continue;
                    double shift = CenterShift(w);
                    Curve axis = lc.Curve.CreateTransformed(Transform.CreateTranslation(new XYZ(w.Orientation.X * shift, w.Orientation.Y * shift, 0)));
                    double half = w.WallType != null && w.WallType.Kind == WallKind.Basic ? w.Width / 2.0 : 0.1 / 0.3048;
                    walls.Add(Tuple.Create(w, axis, half, bb.Min.Z, bb.Max.Z, bb));
                }
                catch { }
            }

            foreach (Element e in _instances)
            {
                try
                {
                    bool isFloor = e is Floor, isCeiling = e is Ceiling;
                    if (!(isFloor && floors) && !(isCeiling && ceilings)) continue;
                    ElementId sketchId = isFloor ? ((Floor)e).SketchId : ((Ceiling)e).SketchId;
                    var sketch = sketchId != null && sketchId != ElementId.InvalidElementId ? _doc.GetElement(sketchId) as Sketch : null;
                    BoundingBoxXYZ eb = e.get_BoundingBox(null);
                    if (sketch == null || eb == null) continue;
                    double z = isFloor ? eb.Max.Z : eb.Min.Z;   // faccia su cui poggiano / da cui scendono i muri
                    // muri presenti a quella quota e vicini in pianta
                    var near = walls.Where(t => t.Item4 <= z + 0.3 / 0.3048 && t.Item5 >= z - 0.3 / 0.3048
                                                && t.Item6.Max.X >= eb.Min.X - 1 && t.Item6.Min.X <= eb.Max.X + 1
                                                && t.Item6.Max.Y >= eb.Min.Y - 1 && t.Item6.Min.Y <= eb.Max.Y + 1).ToList();
                    rr.Checked++;
                    double total = 0, free = 0;
                    foreach (CurveArray loop in sketch.Profile)
                        foreach (Curve edge in loop)
                        {
                            double len = edge.Length;
                            int n = Math.Max(1, (int)Math.Ceiling(len / (0.25 / 0.3048)));
                            for (int k = 0; k < n; k++)
                            {
                                XYZ p = edge.Evaluate((k + 0.5) / n, true);
                                total += len / n;
                                if (!near.Any(t => OnWall(t.Item2, t.Item3 + tol, p))) free += len / n;
                            }
                        }
                    string label = isFloor ? L.T("Perimetro solaio") : L.T("Perimetro controsoffitto");
                    if (free > allowed)
                        rr.Issues.Add(ControlIssue(rule, error, label, e.Name,
                            L.F("{0} m del perimetro su {1} m non stanno su un muro ({2}%)", M(free), M(total), Math.Round(100 * free / Math.Max(total, 1e-9))), e));
                    else
                    {
                        Issue ok = ControlIssue(rule, false, label, e.Name, L.F("perimetro sui muri ({0} m)", M(total)), e);
                        ok.Ok = true;
                        rr.Issues.Add(ok);
                    }
                }
                catch (Exception ex) { Log.Error("Perimetro su muri", ex); }
            }
        }

        // ------------------------------------------------------------------ utilità

        /// <summary>Punto (in pianta) dentro la fascia larga «half» per parte attorno all'asse del muro.</summary>
        private static bool OnWall(Curve axis, double half, XYZ p)
        {
            try
            {
                XYZ q = new XYZ(p.X, p.Y, axis.GetEndPoint(0).Z);
                IntersectionResult r = axis.Project(q);
                if (r == null) return false;
                // la proiezione è sul tratto del muro (oltre le estremità la distanza cresce da sola)
                XYZ onAxis = r.XYZPoint;
                return new XYZ(q.X - onAxis.X, q.Y - onAxis.Y, 0).GetLength() <= half;
            }
            catch { return false; }
        }

        /// <summary>
        /// Spostamento dalla linea di ubicazione all'asse del muro, lungo Orientation (verso l'esterno): la linea di
        /// ubicazione può essere l'asse, l'asse del nucleo o una delle facce.
        /// </summary>
        private static double CenterShift(Wall w)
        {
            try
            {
                if (w.WallType == null || w.WallType.Kind != WallKind.Basic) return 0;
                double half = w.Width / 2.0;
                Parameter p = w.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM);
                int key = p != null ? p.AsInteger() : 0;
                // 0 asse, 1 asse del nucleo, 2 faccia esterna di finitura, 3 faccia interna di finitura,
                // 4 faccia esterna del nucleo, 5 faccia interna del nucleo (nucleo approssimato con il muro intero)
                switch (key)
                {
                    case 2: case 4: return -half;
                    case 3: case 5: return half;
                    default: return 0;
                }
            }
            catch { return 0; }
        }

        /// <summary>Vista 3D per i raggi: «{3D}» o un'altra vista 3D non prospettica e senza sezione, se c'è.</summary>
        private View3D RayView()
        {
            var views = new FilteredElementCollector(_doc).OfClass(typeof(View3D)).Cast<View3D>()
                .Where(v => !v.IsTemplate && !v.IsPerspective).ToList();
            return views.FirstOrDefault(v => v.Name == "{3D}" && !v.IsSectionBoxActive)
                ?? views.FirstOrDefault(v => !v.IsSectionBoxActive)
                ?? views.FirstOrDefault();
        }

        private static bool IsNo(string v)
        {
            string s = (v ?? "").Trim().ToLowerInvariant();
            return s == "no" || s == "false" || s == "0";
        }

        private static string Cm(double feet) { return Math.Round(feet * 30.48, 1).ToString(System.Globalization.CultureInfo.CurrentCulture); }
        private static string M(double feet) { return Math.Round(feet * 0.3048, 2).ToString(System.Globalization.CultureInfo.CurrentCulture); }
    }
}

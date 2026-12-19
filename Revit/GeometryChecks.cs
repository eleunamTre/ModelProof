using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ModelProof
{
    /// <summary>Elemento trovato da un controllo geometrico: ID, categoria, famiglia/tipo, livello, problema e misura.</summary>
    internal sealed class GeoItem
    {
        public long Id;
        public string Category = "", FamilyType = "", Level = "", Problem = "";
        public double Measure;   // per ordinare (cm o m a seconda del controllo)
        public long TypeId = -1;  // tipo dell'elemento (esclusioni per tipo)
        public double Below, Above;   // contatto muri: distacco sotto / sopra in cm (0 = a contatto)
        /// <summary>Punto del problema in coordinate del modello (piedi), es. l'estremità non raccordata; null = tutto l'elemento.</summary>
        public double[] Spot;
        /// <summary>Perimetro: ingombro del tratto libero (minX, minY, minZ, maxX, maxY, maxZ) e i suoi punti (x, y, z…) per
        /// il riquadro di sezione e il disegno del tratto; null = tutto l'elemento.</summary>
        public double[] Box, Path;
        /// <summary>Vuoti: elementi tagliati (si selezionano e si colorano insieme al vuoto).</summary>
        public long[] Cut;
    }

    /// <summary>
    /// Controlli geometrici del pannello «Geometria» (fuori dal report della verifica): muri a contatto con solai e
    /// soffitti, perimetro di solai e controsoffitti lungo i muri. Solo lettura.
    /// </summary>
    internal static class GeometryChecks
    {
        // ------------------------------------------------------------------ vuoti

        /// <summary>
        /// Tutti i vuoti del modello e cosa tagliano: istanze di famiglia che tagliano con un vuoto (taglio dei vuoti di
        /// Revit), modelli generici senza geometria visibile (famiglie di soli vuoti, anche se non tagliano niente, con il
        /// loro ospite se ne hanno uno), aperture (nel muro, nel solaio, verticali: per queste gli elementi attraversati).
        /// </summary>
        public static List<GeoItem> Voids(Document doc)
        {
            var res = new List<GeoItem>();
            var opt = new Options { DetailLevel = ViewDetailLevel.Coarse, IncludeNonVisibleObjects = false };
            foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).WhereElementIsNotElementType().Cast<FamilyInstance>())
            {
                try
                {
                    List<ElementId> cut = null;
                    bool cutting = false;
                    try
                    {
                        cutting = InstanceVoidCutUtils.IsVoidInstanceCuttingElement(fi);
                        if (cutting) cut = InstanceVoidCutUtils.GetElementsBeingCut(fi).ToList();
                    }
                    catch { }
                    bool generic = fi.Category != null && fi.Category.Id.Value == (long)BuiltInCategory.OST_GenericModel;
                    if (!cutting && !(generic && !HasSolid(fi.get_Geometry(opt)))) continue;
                    string how = null;
                    if ((cut == null || cut.Count == 0) && fi.Host != null && !(fi.Host is Level) && !(fi.Host is ReferencePlane))
                    {
                        cut = new List<ElementId> { fi.Host.Id };
                        how = L.T("ospite");
                    }
                    res.Add(VoidItem(doc, fi, cut ?? new List<ElementId>(), how));
                }
                catch { }
            }
            foreach (Opening op in new FilteredElementCollector(doc).OfClass(typeof(Opening)).Cast<Opening>())
            {
                try
                {
                    var cut = new List<ElementId>();
                    string how = null;
                    if (op.Host != null) cut.Add(op.Host.Id);
                    else
                    {
                        // apertura verticale (cavedio): elementi orizzontali che attraversa, dall'ingombro
                        BoundingBoxXYZ bb = op.get_BoundingBox(null);
                        if (bb != null)
                        {
                            var cats = new List<BuiltInCategory> { BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_StructuralFraming };
                            cut.AddRange(new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(cats)).WhereElementIsNotElementType()
                                .WherePasses(new BoundingBoxIntersectsFilter(new Outline(bb.Min, bb.Max))).ToElementIds());
                            how = L.T("attraversati (dall'ingombro)");
                        }
                    }
                    res.Add(VoidItem(doc, op, cut, how));
                }
                catch { }
            }
            return res;
        }

        private static bool HasSolid(GeometryElement ge)
        {
            if (ge == null) return false;
            foreach (GeometryObject o in ge)
            {
                var s = o as Solid;
                if (s != null && s.Volume > 1e-9) return true;
                var gi = o as GeometryInstance;
                if (gi != null && HasSolid(gi.GetInstanceGeometry())) return true;
                if (o is Mesh && ((Mesh)o).NumTriangles > 0) return true;
            }
            return false;
        }

        private static GeoItem VoidItem(Document doc, Element v, List<ElementId> cut, string how)
        {
            GeoItem g = Item(doc, v, "", cut.Count);
            g.Cut = cut.Select(x => x.Value).ToArray();
            if (cut.Count == 0) g.Problem = L.T("non taglia niente");
            else
            {
                var parts = cut.Take(30).Select(id =>
                {
                    Element e = doc.GetElement(id);
                    string c = e != null && e.Category != null ? e.Category.Name.ToLowerInvariant() : "";
                    return (c.Length > 0 ? c + " " : "") + "#" + id.Value;
                });
                g.Problem = L.F("taglia {0}: ", cut.Count) + string.Join(", ", parts) + (cut.Count > 30 ? ", …" : "") + (how != null ? " (" + how + ")" : "");
            }
            BoundingBoxXYZ bb = v.get_BoundingBox(null);
            if (bb != null)
            {
                const double m = 1.0;   // un po' di margine attorno al vuoto
                g.Box = new[] { bb.Min.X - m, bb.Min.Y - m, bb.Min.Z - m, bb.Max.X + m, bb.Max.Y + m, bb.Max.Z + m };
            }
            return g;
        }

        // ------------------------------------------------------------------ muri a contatto

        /// <summary>
        /// Per ogni muro di base (non facciate continue, almeno 60 cm di altezza) si lanciano raggi verticali da 3 punti
        /// dell'asse (20, 50, 80% della lunghezza): verso il basso da 50 cm sopra la base, verso l'alto da 50 cm sotto la
        /// sommità, contro solai, tetti, controsoffitti, fondazioni, altri muri e travi (in una vista 3D non prospettica, {3D} se c'è). Si
        /// segnala il distacco più grande oltre la tolleranza; le compenetrazioni (base al grezzo dentro il pavimento,
        /// muro oltre il controsoffitto) non contano. Muri senza niente sotto o sopra: non controllati da quel lato.
        /// </summary>
        public static List<GeoItem> WallContact(Document doc, double tolMm, out string note, Dictionary<long, string> typeExclusions = null)
        {
            note = null;
            var items = new List<GeoItem>();
            double tol = Math.Max(tolMm, 1) / 304.8;
            View3D view = RayView(doc);
            if (view == null) { note = L.T("serve una vista 3D non prospettica (es. {3D}) per lanciare i raggi"); return items; }
            // appoggi: solai, tetti, controsoffitti, fondazioni, ma anche altri muri (muro sopra muro, parapetti) e travi
            var cats = new List<BuiltInCategory> { BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_Ceilings,
                BuiltInCategory.OST_StructuralFoundation, BuiltInCategory.OST_Walls, BuiltInCategory.OST_StructuralFraming };
            var ri = new ReferenceIntersector(new ElementMulticategoryFilter(cats), FindReferenceTarget.Face, view) { FindReferencesInRevitLinks = false };
            // solo tetti: per i muri che poggiano su una falda inclinata (la falda passa dentro l'altezza del muro)
            var roofs = new ReferenceIntersector(new ElementCategoryFilter(BuiltInCategory.OST_Roofs), FindReferenceTarget.Face, view) { FindReferencesInRevitLinks = false };

            foreach (Wall w in Primary<Wall>(doc))
            {
                try
                {
                    if (w.WallType == null || w.WallType.Kind != WallKind.Basic) continue;
                    var lc = w.Location as LocationCurve;
                    BoundingBoxXYZ bb = w.get_BoundingBox(null);
                    if (lc == null || lc.Curve == null || bb == null) continue;
                    double baseZ = bb.Min.Z, topZ = bb.Max.Z;
                    if (topZ - baseZ < 0.6 / 0.3048) continue;
                    double shift = CenterShift(w);
                    double gapBelow = 0, gapAbove = 0;
                    bool anyBelow = false, anyAbove = false;
                    // base o sommità agganciate (a tetto, solaio…): a contatto per definizione
                    bool baseAttached = false, topAttached = false;
                    // tipi esclusi dall'utente per la base, la sommità o entrambe (es. rivestimenti che non arrivano sopra)
                    string tx = null;
                    if (typeExclusions != null) typeExclusions.TryGetValue(w.GetTypeId().Value, out tx);
                    if (tx != null)
                    {
                        if (tx == "base" || tx == "entrambe") baseAttached = true;
                        if (tx == "sommita" || tx == "entrambe") topAttached = true;
                    }
                    try { Parameter pa = w.get_Parameter(BuiltInParameter.WALL_BOTTOM_IS_ATTACHED); baseAttached = pa != null && pa.AsInteger() == 1; } catch { }
                    try { Parameter pa = w.get_Parameter(BuiltInParameter.WALL_TOP_IS_ATTACHED); topAttached = pa != null && pa.AsInteger() == 1; } catch { }
                    foreach (double u in new[] { 0.2, 0.5, 0.8 })
                    {
                        XYZ p = lc.Curve.Evaluate(u, true);
                        var c = new XYZ(p.X + w.Orientation.X * shift, p.Y + w.Orientation.Y * shift, 0);
                        ReferenceWithContext down = baseAttached ? null : NearestOther(ri, new XYZ(c.X, c.Y, baseZ + 0.5 / 0.3048), new XYZ(0, 0, -1), w.Id);
                        if (down != null && down.Proximity < 3.0 / 0.3048)
                        {
                            anyBelow = true;
                            double z = down.GetReference().GlobalPoint.Z;
                            if (baseZ - z > tol)
                            {
                                // una falda inclinata che passa dentro l'altezza del muro in questo punto: appoggiato
                                ReferenceWithContext roof = NearestOther(roofs, new XYZ(c.X, c.Y, topZ - 0.05 / 0.3048), new XYZ(0, 0, -1), w.Id);
                                if (roof != null && roof.GetReference().GlobalPoint.Z >= baseZ - tol) z = baseZ;
                            }
                            if (baseZ - z > gapBelow) gapBelow = baseZ - z;
                        }
                        ReferenceWithContext up = topAttached ? null : NearestOther(ri, new XYZ(c.X, c.Y, topZ - 0.5 / 0.3048), XYZ.BasisZ, w.Id);
                        if (up != null && up.Proximity < 3.0 / 0.3048)
                        {
                            anyAbove = true;
                            double z = up.GetReference().GlobalPoint.Z;
                            if (z - topZ > gapAbove) gapAbove = z - topZ;
                        }
                    }
                    var problems = new List<string>();
                    if (anyBelow && gapBelow > tol) problems.Add(L.F("base staccata dal solaio sotto di {0} cm", Cm(gapBelow)));
                    if (anyAbove && gapAbove > tol) problems.Add(L.F("sommità staccata da ciò che sta sopra di {0} cm", Cm(gapAbove)));
                    if (problems.Count == 0) continue;
                    GeoItem gi = Item(doc, w, string.Join("; ", problems), Math.Max(gapBelow, gapAbove) * 30.48);
                    gi.Below = anyBelow && gapBelow > tol ? gapBelow * 30.48 : 0;
                    gi.Above = anyAbove && gapAbove > tol ? gapAbove * 30.48 : 0;
                    items.Add(gi);
                }
                catch (Exception ex) { Log.Error("Contatto muri", ex); }
            }
            return items;
        }

        // ------------------------------------------------------------------ perimetro di solai e controsoffitti

        /// <summary>
        /// Il bordo (schizzo) di solai e controsoffitti si misura ogni 25 cm: un punto è appoggiato se sta dentro lo
        /// spessore di un muro più la tolleranza, tra i muri che toccano lo spessore dell'elemento (da 30 cm sotto la
        /// faccia inferiore a 30 cm sopra quella superiore: anche i muri sotto un solaio che ci poggia sopra, e quelli
        /// del piano interrato sotto una pavimentazione esterna), oppure se corre lungo una ringhiera o confina con un
        /// altro solaio alla stessa quota (soglie, cambi di pavimento). Si segnala quando la parte libera supera lo
        /// scarto ammesso.
        /// </summary>
        public static List<GeoItem> PerimeterOnWalls(Document doc, double tolMm, double allowedM, bool floors, bool ceilings)
        {
            var items = new List<GeoItem>();
            double tol = Math.Max(tolMm, 1) / 304.8, allowed = Math.Max(allowedM, 0) / 0.3048;
            var walls = new List<Tuple<Curve, double, BoundingBoxXYZ, Wall>>();   // asse del muro, mezzo spessore, ingombro
            foreach (Wall w in Primary<Wall>(doc))
            {
                try
                {
                    var lc = w.Location as LocationCurve;
                    BoundingBoxXYZ bb = w.get_BoundingBox(null);
                    if (lc == null || lc.Curve == null || bb == null) continue;
                    double shift = CenterShift(w);
                    Curve axis = lc.Curve.CreateTransformed(Transform.CreateTranslation(new XYZ(w.Orientation.X * shift, w.Orientation.Y * shift, 0)));
                    double half = w.WallType != null && w.WallType.Kind == WallKind.Basic ? w.Width / 2.0 : 0.1 / 0.3048;
                    walls.Add(Tuple.Create(axis, half, bb, w));
                }
                catch { }
            }
            // ringhiere (aperture delle scale, affacci): il loro percorso
            var rails = new List<Tuple<Curve, BoundingBoxXYZ>>();
            foreach (Autodesk.Revit.DB.Architecture.Railing rl in Primary<Autodesk.Revit.DB.Architecture.Railing>(doc))
            {
                try
                {
                    BoundingBoxXYZ rb = rl.get_BoundingBox(null);
                    if (rb == null) continue;
                    foreach (Curve c in rl.GetPath()) rails.Add(Tuple.Create(c, rb));
                }
                catch { }
            }
            // solai (per i bordi che confinano con un altro solaio): ingombro e solidi, letti solo se servono
            var allFloors = new List<Tuple<Floor, BoundingBoxXYZ>>();
            foreach (Floor f in Primary<Floor>(doc))
            {
                BoundingBoxXYZ fb = null;
                try { fb = f.get_BoundingBox(null); } catch { }
                if (fb != null) allFloors.Add(Tuple.Create(f, fb));
            }
            var floorSolids = new Dictionary<long, List<Solid>>();
            double railTol = Math.Max(tol, 0.15 / 0.3048);
            var targets = new List<Element>();
            if (floors) targets.AddRange(Primary<Floor>(doc));
            if (ceilings) targets.AddRange(Primary<Ceiling>(doc));
            foreach (Element e in targets)
            {
                try
                {
                    bool isFloor = e is Floor;
                    ElementId sketchId = isFloor ? ((Floor)e).SketchId : ((Ceiling)e).SketchId;
                    var sketch = sketchId != null && sketchId != ElementId.InvalidElementId ? doc.GetElement(sketchId) as Sketch : null;
                    BoundingBoxXYZ eb = e.get_BoundingBox(null);
                    if (sketch == null || eb == null) continue;
                    double z = isFloor ? eb.Max.Z : eb.Min.Z;
                    double m = 1.0, dz = 0.3 / 0.3048;
                    // muri che toccano lo spessore dell'elemento (prima solo ±30 cm dalla faccia superiore: un solaio che
                    // poggia sui muri sotto risultava libero)
                    var near = walls.Where(t => t.Item3.Min.Z <= eb.Max.Z + dz && t.Item3.Max.Z >= eb.Min.Z - dz
                                                && t.Item3.Max.X >= eb.Min.X - m && t.Item3.Min.X <= eb.Max.X + m
                                                && t.Item3.Max.Y >= eb.Min.Y - m && t.Item3.Min.Y <= eb.Max.Y + m).ToList();
                    var nearRails = rails.Where(t => t.Item2.Min.Z <= eb.Max.Z + 1.5 / 0.3048 && t.Item2.Max.Z >= eb.Min.Z - dz
                                                && t.Item2.Max.X >= eb.Min.X - m && t.Item2.Min.X <= eb.Max.X + m
                                                && t.Item2.Max.Y >= eb.Min.Y - m && t.Item2.Min.Y <= eb.Max.Y + m).Select(t => t.Item1).ToList();
                    var nearFloors = isFloor ? allFloors.Where(t => t.Item1.Id != e.Id && Math.Abs(t.Item2.Max.Z - eb.Max.Z) <= dz
                                                && t.Item2.Max.X >= eb.Min.X - m && t.Item2.Min.X <= eb.Max.X + m
                                                && t.Item2.Max.Y >= eb.Min.Y - m && t.Item2.Min.Y <= eb.Max.Y + m).ToList()
                                             : new List<Tuple<Floor, BoundingBoxXYZ>>();
                    double total = 0, free = 0;
                    // tratti liberi: punti liberi consecutivi lungo ogni contorno (anche a cavallo tra due lati)
                    var stretches = new List<List<Tuple<XYZ, double>>>();
                    foreach (CurveArray loop in sketch.Profile)
                    {
                        var runs = new List<List<Tuple<XYZ, double>>>();
                        List<Tuple<XYZ, double>> cur = null;
                        bool firstFree = false, started = false;
                        foreach (Curve edge in loop)
                        {
                            double len = edge.Length;
                            int n = Math.Max(1, (int)Math.Ceiling(len / (0.25 / 0.3048)));
                            for (int k = 0; k < n; k++)
                            {
                                XYZ p = edge.Evaluate((k + 0.5) / n, true);
                                total += len / n;
                                bool isFree = !near.Any(t => OnWall(t.Item1, t.Item2 + tol, p))
                                    && !nearRails.Any(c => OnWall(c, railTol, p))   // lungo una ringhiera
                                    && !(nearFloors.Count > 0 && NextToFloor(edge, (k + 0.5) / n, p, eb.Max.Z, tol, nearFloors, floorSolids));
                                if (!started) { firstFree = isFree; started = true; }
                                if (!isFree) { cur = null; continue; }
                                free += len / n;
                                if (cur == null) { cur = new List<Tuple<XYZ, double>>(); runs.Add(cur); }
                                cur.Add(Tuple.Create(p, len / n));
                            }
                        }
                        // il contorno è chiuso: un tratto che arriva alla fine e uno che parte dall'inizio sono lo stesso
                        if (runs.Count > 1 && firstFree && cur != null && cur == runs[runs.Count - 1])
                        {
                            runs[runs.Count - 1].AddRange(runs[0]);
                            runs.RemoveAt(0);
                        }
                        stretches.AddRange(runs);
                    }
                    if (free <= allowed) continue;
                    // una riga per tratto libero (i più lunghi prima; al più 40 per elemento), con la causa e il punto
                    int shown = 0;
                    foreach (var st in stretches.OrderByDescending(r => r.Sum(x => x.Item2)))
                    {
                        double sl = st.Sum(x => x.Item2);
                        if (shown >= 40) break;
                        XYZ mid = st[st.Count / 2].Item1;
                        string cause = PerimeterCause(walls, mid, eb, tol, m);
                        GeoItem gi = Item(doc, e, L.F("tratto libero di {0} m ({1} m liberi su {2} m): {3}", M(sl), M(free), M(total), cause), sl * 0.3048);
                        double minX = st.Min(x => x.Item1.X), minY = st.Min(x => x.Item1.Y), maxX = st.Max(x => x.Item1.X), maxY = st.Max(x => x.Item1.Y);
                        gi.Box = new[] { minX, minY, eb.Min.Z, maxX, maxY, eb.Max.Z };
                        gi.Spot = new[] { mid.X, mid.Y, mid.Z };
                        gi.Path = st.SelectMany(x => new[] { x.Item1.X, x.Item1.Y, z }).ToArray();
                        items.Add(gi);
                        shown++;
                    }
                }
                catch (Exception ex) { Log.Error("Perimetro su muri", ex); }
            }
            return items;
        }

        // ------------------------------------------------------------------ raccordi tra muri

        /// <summary>
        /// Estremità dei muri di base non raccordate (nessun altro muro tra gli elementi uniti a quell'estremità) ma vicine
        /// a un altro muro alla stessa quota: l'estremità tocca o entra nel muro vicino (distanza ≤ 0) o ne è staccata fino a
        /// «gap» cm; raccordo disattivato (Disallow Join) con un muro vicino. Estremità libere lontane da altri muri: no.
        /// </summary>
        public static List<GeoItem> WallJoins(Document doc, double gapCm)
        {
            var items = new List<GeoItem>();
            double gapMax = Math.Max(gapCm, 0) / 30.48, eps = 0.5 / 304.8, butt = 5 / 304.8;
            double minOverlap = 0.5 / 28.3168;   // 0,5 dm³ in piedi cubi: sotto è solo arrotondamento
            double minThick = 1.0 / 30.48;       // 1 cm: spessore medio sotto cui la sovrapposizione è tolleranza di modellazione
            var solids = new Dictionary<long, List<Solid>>();
            var walls = new List<Tuple<Wall, Curve, double, BoundingBoxXYZ>>();
            foreach (Wall w in Primary<Wall>(doc))
            {
                try
                {
                    var lc = w.Location as LocationCurve;
                    BoundingBoxXYZ bb = w.get_BoundingBox(null);
                    if (lc == null || lc.Curve == null || bb == null || !lc.Curve.IsBound) continue;
                    double shift = CenterShift(w);
                    Curve axis = lc.Curve.CreateTransformed(Transform.CreateTranslation(new XYZ(w.Orientation.X * shift, w.Orientation.Y * shift, 0)));
                    double half = w.WallType != null && w.WallType.Kind == WallKind.Basic ? w.Width / 2.0 : 0.05 / 0.3048;
                    walls.Add(Tuple.Create(w, axis, half, bb));
                }
                catch { }
            }
            foreach (var t in walls)
            {
                Wall w = t.Item1;
                try
                {
                    if (w.WallType == null || w.WallType.Kind != WallKind.Basic) continue;
                    var lc = (LocationCurve)w.Location;
                    var problems = new List<string>();
                    double worst = double.MaxValue;
                    var spots = new List<XYZ>();
                    for (int end = 0; end < 2; end++)
                    {
                        // muri già raccordati a questa estremità
                        var joined = new HashSet<long>();
                        try { foreach (Element j in lc.get_ElementsAtJoin(end)) if (j != null && j.Id != w.Id && j is Wall) joined.Add(j.Id.Value); } catch { }
                        bool allowed = true;
                        try { allowed = WallUtils.IsWallJoinAllowedAtEnd(w, end); } catch { }
                        if (joined.Count > 0 && allowed) continue;

                        XYZ p = t.Item2.GetEndPoint(end);
                        // muri vicini alla stessa quota, non già raccordati, dal più vicino: il più vicino si valuta sempre,
                        // gli altri solo se toccano o si sovrappongono (es. angolo tra due rivestimenti accanto a un muro)
                        var near = new List<Tuple<Wall, double>>();
                        foreach (var o in walls)
                        {
                            if (o.Item1.Id == w.Id || joined.Contains(o.Item1.Id.Value)) continue;
                            if (o.Item4.Max.Z < t.Item4.Min.Z + 0.1 || o.Item4.Min.Z > t.Item4.Max.Z - 0.1) continue;
                            if (p.X < o.Item4.Min.X - gapMax - t.Item3 - 1 || p.X > o.Item4.Max.X + gapMax + t.Item3 + 1
                                || p.Y < o.Item4.Min.Y - gapMax - t.Item3 - 1 || p.Y > o.Item4.Max.Y + gapMax + t.Item3 + 1) continue;
                            double d = FootprintDistance(o.Item2, o.Item3, p);   // dall'estremità (sull'asse) all'ingombro del muro vicino
                            if (d <= gapMax) near.Add(Tuple.Create(o.Item1, d));
                        }
                        bool any = false;
                        string where = end == 0 ? L.T("inizio") : L.T("fine");
                        near = near.OrderBy(x => x.Item2).ToList();
                        for (int i = 0; i < near.Count; i++)
                        {
                            Wall nearest = near[i].Item1;
                            double best = near[i].Item2;
                            if (i > 0 && best > butt) continue;   // muri più lontani: solo contatti e sovrapposizioni
                            // raccordo disattivato apposta e muro appoggiato di testa sulla faccia dell'altro: è giusto
                            if (!allowed && Math.Abs(best) <= butt) continue;
                            // tocca senza raccordo un muro che lì ha il raccordo disattivato: la scelta è sull'altro muro
                            if (allowed && best <= butt && DisallowedNear(nearest, p, t.Item3 + butt)) continue;
                            double overlap = -1, thick = 0;
                            if (!allowed && best < 0)
                            {
                                // la stima in pianta (asse dell'estremità) dice che entra: si verifica sui solidi veri.
                                // Si ignora una sovrapposizione piccola o sottile (spessore medio sotto 1 cm: es. un
                                // rivestimento quasi parallelo alla faccia, che la sfiora per tutta l'altezza)
                                overlap = OverlapVolume(w, nearest, solids, out thick);
                                if (overlap >= 0 && (overlap < minOverlap || thick < minThick)) continue;
                            }
                            string other = nearest.Name + " #" + nearest.Id.Value;
                            if (!allowed && best < 0 && overlap > 0)
                                problems.Add(L.F("{0}: raccordo disattivato, si sovrappone a {1} per {2} dm³ (spessore medio {3} cm)", where, other, (overlap * 28.3168).ToString("0.0"), Cm(thick)));
                            else if (!allowed && best < 0) problems.Add(L.F("{0}: raccordo disattivato, entra di {1} cm in {2}", where, Cm(-best), other));
                            else if (!allowed) problems.Add(L.F("{0}: raccordo disattivato, staccata di {1} cm da {2}", where, Cm(best), other));
                            else if (best <= eps) problems.Add(L.F("{0}: tocca {1} senza raccordo", where, other));
                            else problems.Add(L.F("{0}: staccata di {1} cm da {2}", where, Cm(best), other));
                            worst = Math.Min(worst, Math.Max(best, 0));
                            any = true;
                        }
                        if (any) spots.Add(new XYZ(p.X, p.Y, (t.Item4.Min.Z + t.Item4.Max.Z) / 2));
                    }
                    if (problems.Count > 0)
                    {
                        GeoItem gi = Item(doc, w, string.Join("; ", problems), worst * 30.48);
                        if (spots.Count == 1) gi.Spot = new[] { spots[0].X, spots[0].Y, spots[0].Z };   // con due estremità: tutto il muro
                        items.Add(gi);
                    }
                }
                catch (Exception ex) { Log.Error("Raccordi muri", ex); }
            }
            return items;
        }

        /// <summary>Faccia più vicina colpita dal raggio, escluso l'elemento da cui parte (il muro stesso).</summary>
        private static ReferenceWithContext NearestOther(ReferenceIntersector ri, XYZ origin, XYZ dir, ElementId self)
        {
            ReferenceWithContext best = null;
            foreach (ReferenceWithContext r in ri.Find(origin, dir))
            {
                if (r == null || r.GetReference().ElementId == self) continue;
                if (best == null || r.Proximity < best.Proximity) best = r;
            }
            return best;
        }

        /// <summary>Il muro ha il raccordo disattivato a un'estremità vicina al punto (entro reach dall'ingombro della testa).</summary>
        private static bool DisallowedNear(Wall o, XYZ p, double reach)
        {
            try
            {
                var lc = o.Location as LocationCurve;
                if (lc == null) return false;
                double half = o.Width / 2.0;
                for (int k = 0; k < 2; k++)
                {
                    XYZ e = lc.Curve.GetEndPoint(k);
                    if (new XYZ(p.X - e.X, p.Y - e.Y, 0).GetLength() <= half + reach + 1.0 / 30.48 && !WallUtils.IsWallJoinAllowedAtEnd(o, k)) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Volume (piedi cubi) in comune tra i solidi di due elementi; -1 se non si riesce a calcolare. I solidi si
        /// intersecano a coppie (senza unirli prima: l'unione dei pezzi di un muro a strati a volte fallisce).
        /// </summary>
        private static double OverlapVolume(Element a, Element b, Dictionary<long, List<Solid>> cache, out double thickness)
        {
            bool ok;
            List<Solid> common = Common(a, b, cache, out ok);
            thickness = 0;
            if (!ok) return -1;
            double vol = common.Sum(x => x.Volume);
            // spessore medio = volume / faccia più grande di ogni pezzo (per una lama sottile: pochi mm)
            double area = 0;
            foreach (Solid x in common)
            {
                double maxFace = 0;
                foreach (Face f in x.Faces) try { maxFace = Math.Max(maxFace, f.Area); } catch { }
                area += maxFace;
            }
            thickness = area > 1e-9 ? vol / area : 0;
            return vol;
        }

        /// <summary>Solidi in comune tra due elementi (vuoto se non si toccano o non si riesce a calcolare).</summary>
        internal static List<Solid> Intersection(Element a, Element b)
        {
            bool ok;
            return Common(a, b, new Dictionary<long, List<Solid>>(), out ok);
        }

        private static List<Solid> Common(Element a, Element b, Dictionary<long, List<Solid>> cache, out bool ok)
        {
            var res = new List<Solid>();
            ok = false;
            if (a == null || b == null) return res;
            List<Solid> sa = SolidsOf(a, cache), sb = SolidsOf(b, cache);
            foreach (Solid x in sa)
                foreach (Solid y in sb)
                {
                    try
                    {
                        Solid i = BooleanOperationsUtils.ExecuteBooleanOperation(x, y, BooleanOperationsType.Intersect);
                        ok = true;
                        if (i != null && i.Volume > 1e-6) res.Add(i);
                    }
                    catch { }
                }
            return res;
        }

        private static List<Solid> SolidsOf(Element e, Dictionary<long, List<Solid>> cache)
        {
            List<Solid> list;
            if (cache.TryGetValue(e.Id.Value, out list)) return list;
            list = new List<Solid>();
            try
            {
                GeometryElement ge = e.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine });
                if (ge != null) AddSolids(ge, list);
            }
            catch { }
            cache[e.Id.Value] = list;
            return list;
        }

        private static void AddSolids(GeometryElement ge, List<Solid> list)
        {
            foreach (GeometryObject go in ge)
            {
                var so = go as Solid;
                if (so != null) { if (so.Volume > 1e-9) list.Add(so); continue; }
                var gi = go as GeometryInstance;
                if (gi != null) try { AddSolids(gi.GetInstanceGeometry(), list); } catch { }
            }
        }

        /// <summary>
        /// Distanza con segno in pianta da un punto all'ingombro di un muro (rettangolo asse ± metà spessore, comprese le
        /// teste): positiva fuori, negativa dentro (quanto il punto è entrato), 0 sulla faccia o sulla testa. Prima si
        /// usava la distanza dall'asse meno metà spessore, che per due muri in fila testa contro testa dava «entra di
        /// mezzo spessore». Muri curvi: come prima.
        /// </summary>
        private static double FootprintDistance(Curve axis, double half, XYZ p)
        {
            var line = axis as Line;
            if (line == null) return PlanDistance(axis, p) - half;
            XYZ a = line.GetEndPoint(0), e = line.GetEndPoint(1);
            var dir = new XYZ(e.X - a.X, e.Y - a.Y, 0);
            double len = dir.GetLength();
            if (len < 1e-9) return new XYZ(p.X - a.X, p.Y - a.Y, 0).GetLength() - half;
            dir = dir / len;
            var v = new XYZ(p.X - a.X, p.Y - a.Y, 0);
            double t = v.X * dir.X + v.Y * dir.Y;                 // lungo l'asse
            double perp = Math.Abs(v.X * dir.Y - v.Y * dir.X);    // di traverso
            double along = t < 0 ? -t : t > len ? t - len : 0;    // oltre la testa
            double side = perp - half;                            // oltre la faccia
            if (along <= 0 && side <= 0) return -Math.Min(-side, Math.Min(t, len - t));   // dentro: distanza dal bordo più vicino
            if (along <= 0) return side;
            if (side <= 0) return along;
            return Math.Sqrt(along * along + side * side);
        }

        /// <summary>Distanza in pianta di un punto da una curva (asse di un muro).</summary>
        private static double PlanDistance(Curve axis, XYZ p)
        {
            try
            {
                var q = new XYZ(p.X, p.Y, axis.GetEndPoint(0).Z);
                IntersectionResult r = axis.Project(q);
                if (r == null) return double.MaxValue;
                XYZ a = r.XYZPoint;
                return new XYZ(q.X - a.X, q.Y - a.Y, 0).GetLength();
            }
            catch { return double.MaxValue; }
        }

        // ------------------------------------------------------------------ utilità

        /// <summary>Elementi del tipo indicato, senza quelli delle opzioni di progetto secondarie.</summary>
        private static IEnumerable<T> Primary<T>(Document doc) where T : Element
        {
            foreach (T e in new FilteredElementCollector(doc).OfClass(typeof(T)).WhereElementIsNotElementType().Cast<T>())
            {
                bool secondary = false;
                try { secondary = e.DesignOption != null && !e.DesignOption.IsPrimary; } catch { }
                if (!secondary) yield return e;
            }
        }

        /// <summary>
        /// Perché un tratto di bordo è libero: il muro più vicino in pianta (entro 1 m), a che distanza e se alla quota
        /// dell'elemento o solo più in alto / più in basso; altrimenti «nessun muro entro 1 m». Il muro è citato con «#id».
        /// </summary>
        private static string PerimeterCause(List<Tuple<Curve, double, BoundingBoxXYZ, Wall>> walls, XYZ p, BoundingBoxXYZ eb, double tol, double m)
        {
            Tuple<Curve, double, BoundingBoxXYZ, Wall> best = null;
            double bd = double.MaxValue;
            foreach (var t in walls)
            {
                if (t.Item3.Max.X < p.X - m || t.Item3.Min.X > p.X + m || t.Item3.Max.Y < p.Y - m || t.Item3.Min.Y > p.Y + m) continue;
                double dd = PlanDistance(t.Item1, t.Item2, p);
                if (dd < bd) { bd = dd; best = t; }
            }
            if (best == null || bd > m) return L.T("nessun muro entro 1 m (bordo verso l'esterno o un'apertura?)");
            string name = "";
            try { name = best.Item4.WallType != null ? best.Item4.WallType.Name : ""; } catch { }
            string who = "#" + best.Item4.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + (name.Length > 0 ? " " + name : "");
            double dz = 0.3 / 0.3048;
            bool level = best.Item3.Min.Z <= eb.Max.Z + dz && best.Item3.Max.Z >= eb.Min.Z - dz;
            string cm = Math.Round(Math.Max(bd, 0) * 30.48).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!level)
                return L.F("alla quota dell'elemento nessun muro; muro {0} a {1} cm in pianta ma solo da {2} a {3} m", who, cm,
                    Math.Round(best.Item3.Min.Z * 0.3048, 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Math.Round(best.Item3.Max.Z * 0.3048, 2).ToString(System.Globalization.CultureInfo.InvariantCulture));
            return L.F("staccato {0} cm dal muro {1}", cm, who);
        }

        /// <summary>Distanza in pianta dalla faccia di un muro (asse e mezzo spessore); negativa = dentro.</summary>
        private static double PlanDistance(Curve axis, double half, XYZ p)
        {
            try
            {
                var q = new XYZ(p.X, p.Y, axis.GetEndPoint(0).Z);
                IntersectionResult r = axis.Project(q);
                if (r == null) return double.MaxValue;
                return new XYZ(q.X - r.XYZPoint.X, q.Y - r.XYZPoint.Y, 0).GetLength() - half;
            }
            catch { return double.MaxValue; }
        }

        private static GeoItem Item(Document doc, Element e, string problem, double measure)
        {
            var g = new GeoItem { Id = e.Id.Value, Problem = problem, Measure = measure };
            try { g.TypeId = e.GetTypeId().Value; } catch { }
            try { g.Category = e.Category != null ? e.Category.Name : ""; } catch { }
            try
            {
                var et = doc.GetElement(e.GetTypeId()) as ElementType;
                g.FamilyType = et == null ? e.Name ?? "" : (string.IsNullOrEmpty(et.FamilyName) ? et.Name : et.FamilyName + " : " + et.Name);
            }
            catch { }
            try { Level lv = RevitUtil.LevelOf(e); g.Level = lv != null ? lv.Name : ""; } catch { }
            return g;
        }

        /// <summary>
        /// Il bordo in quel punto confina con un altro solaio: appena fuori dal bordo (perpendicolare, a tolleranza + 2 cm),
        /// da un lato o dall'altro, sotto la faccia superiore, c'è il solido di uno dei solai vicini.
        /// </summary>
        private static bool NextToFloor(Curve edge, double t, XYZ p, double top, double tol, List<Tuple<Floor, BoundingBoxXYZ>> floors,
            Dictionary<long, List<Solid>> cache)
        {
            try
            {
                XYZ d = edge.ComputeDerivatives(t, true).BasisX;
                var n = new XYZ(-d.Y, d.X, 0);
                if (n.GetLength() < 1e-9) return false;
                n = n.Normalize();
                double off = tol + 0.02 / 0.3048;
                foreach (int sign in new[] { 1, -1 })
                {
                    XYZ q = new XYZ(p.X + sign * n.X * off, p.Y + sign * n.Y * off, top);
                    foreach (var f in floors)
                    {
                        BoundingBoxXYZ b = f.Item2;
                        if (q.X < b.Min.X || q.X > b.Max.X || q.Y < b.Min.Y || q.Y > b.Max.Y) continue;
                        List<Solid> ss;
                        if (!cache.TryGetValue(f.Item1.Id.Value, out ss))
                        {
                            ss = new List<Solid>();
                            try
                            {
                                foreach (GeometryObject o in f.Item1.get_Geometry(new Options()))
                                {
                                    var so = o as Solid;
                                    if (so != null && so.Volume > 0) ss.Add(so);
                                }
                            }
                            catch { }
                            cache[f.Item1.Id.Value] = ss;
                        }
                        // segmento verticale nel suo spessore, sotto la sua faccia superiore
                        Line ln = Line.CreateBound(new XYZ(q.X, q.Y, b.Max.Z + 0.01), new XYZ(q.X, q.Y, b.Min.Z - 0.01));
                        foreach (Solid so in ss)
                            if (so.IntersectWithCurve(ln, new SolidCurveIntersectionOptions()).SegmentCount > 0) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool OnWall(Curve axis, double half, XYZ p)
        {
            try
            {
                var q = new XYZ(p.X, p.Y, axis.GetEndPoint(0).Z);
                IntersectionResult r = axis.Project(q);
                if (r == null) return false;
                XYZ a = r.XYZPoint;
                return new XYZ(q.X - a.X, q.Y - a.Y, 0).GetLength() <= half;
            }
            catch { return false; }
        }

        /// <summary>Spostamento dalla linea di ubicazione all'asse del muro, lungo Orientation (verso l'esterno).</summary>
        private static double CenterShift(Wall w)
        {
            try
            {
                if (w.WallType == null || w.WallType.Kind != WallKind.Basic) return 0;
                double half = w.Width / 2.0;
                Parameter p = w.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM);
                int key = p != null ? p.AsInteger() : 0;
                // 0 asse, 1 asse del nucleo, 2 faccia esterna di finitura, 3 faccia interna, 4/5 facce del nucleo
                switch (key)
                {
                    case 2: case 4: return -half;
                    case 3: case 5: return half;
                    default: return 0;
                }
            }
            catch { return 0; }
        }

        private static View3D RayView(Document doc)
        {
            var views = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .Where(v => !v.IsTemplate && !v.IsPerspective).ToList();
            return views.FirstOrDefault(v => v.Name == "{3D}" && !v.IsSectionBoxActive)
                ?? views.FirstOrDefault(v => !v.IsSectionBoxActive)
                ?? views.FirstOrDefault();
        }

        private static string Cm(double feet) { return Math.Round(feet * 30.48, 1).ToString(System.Globalization.CultureInfo.CurrentCulture); }
        private static string M(double feet) { return Math.Round(feet * 0.3048, 2).ToString(System.Globalization.CultureInfo.CurrentCulture); }
    }

    // ====================================================================== comandi del pannello «Geometria»

    /// <summary>Muri a contatto con solai e soffitti: elenco dei muri staccati sopra o sotto.</summary>
    [Transaction(TransactionMode.Manual)]
    public class WallContactCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            return GeometryCommand.Run(commandData, ref message, GeometryResultsForm.KindWallContact, L.T("Muri a contatto con solai e soffitti"),
                doc =>
                {
                    string note;
                    GeometryConfig cfg = GeometryConfig.Load();
                    List<GeoItem> items = GeometryChecks.WallContact(doc, cfg.ContactTolMm, out note,
                        TypeExclusions.Load(Checker.DocumentKey(doc), GeometryResultsForm.KindWallContact));
                    return Tuple.Create(items, note);
                });
        }
    }

    /// <summary>Perimetro di solai e controsoffitti lungo i muri: elenco di quelli con bordi liberi.</summary>
    [Transaction(TransactionMode.Manual)]
    public class PerimeterCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            return GeometryCommand.Run(commandData, ref message, GeometryResultsForm.KindPerimeter, L.T("Perimetro di solai e controsoffitti"),
                doc =>
                {
                    GeometryConfig g = GeometryConfig.Load();
                    return Tuple.Create(GeometryChecks.PerimeterOnWalls(doc, g.PerimeterTolMm, g.PerimeterAllowedM, true, true), (string)null);
                });
        }
    }

    /// <summary>Soglie dei controlli geometrici, dalle impostazioni (finestra «Opzioni geometria»).</summary>
    internal sealed class GeometryConfig
    {
        public double ContactTolMm = 10, JoinGapCm = 30, PerimeterTolMm = 20, PerimeterAllowedM = 0.20;

        public static GeometryConfig Load()
        {
            Settings st = Settings.Current;
            return new GeometryConfig { ContactTolMm = st.ContactTolMm, JoinGapCm = st.JoinGapCm, PerimeterTolMm = st.PerimeterTolMm, PerimeterAllowedM = st.PerimeterAllowedM };
        }
    }

    /// <summary>
    /// Opzioni dei controlli geometrici: tipi di muro del progetto con l'esclusione per «Contatto muri» (menu a tendina)
    /// e soglie dei controlli.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class GeometryOptionsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                IntPtr owner = IntPtr.Zero;
                try { owner = commandData.Application.MainWindowHandle; } catch { }
                Document doc = commandData.Application.ActiveUIDocument.Document;
                // tipi di muro di base del progetto, con quanti muri li usano
                var count = new Dictionary<long, int>();
                foreach (Wall w in new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>())
                {
                    long t = w.GetTypeId().Value;
                    int n; count.TryGetValue(t, out n); count[t] = n + 1;
                }
                var types = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>()
                    .Where(t => t.Kind == WallKind.Basic)
                    .Select(t => { int n; count.TryGetValue(t.Id.Value, out n); return new GeometryOptionsForm.TypeRow { Id = t.Id.Value, Name = t.Name, Walls = n }; })
                    .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                string key = Checker.DocumentKey(doc);
                using (var f = new GeometryOptionsForm(types, TypeExclusions.Load(key, GeometryResultsForm.KindWallContact)))
                {
                    if (f.ShowDialog(new OwnerWindow(owner)) != System.Windows.Forms.DialogResult.OK) return Result.Cancelled;
                    TypeExclusions.Save(key, GeometryResultsForm.KindWallContact, f.Exclusions);
                    GeometryResultsForm.Reload(GeometryResultsForm.KindWallContact, key);
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Opzioni geometria", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>«Vuoti»: ogni vuoto del modello e cosa taglia.</summary>
    [Transaction(TransactionMode.Manual)]
    public class VoidsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            return GeometryCommand.Run(commandData, ref message, GeometryResultsForm.KindVoids, L.T("Vuoti"),
                doc => Tuple.Create(GeometryChecks.Voids(doc), (string)null));
        }
    }

    /// <summary>Raccordi tra muri: estremità non raccordate ma vicine a un altro muro.</summary>
    [Transaction(TransactionMode.Manual)]
    public class WallJoinsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            return GeometryCommand.Run(commandData, ref message, GeometryResultsForm.KindWallJoins, L.T("Raccordi tra muri"),
                doc => Tuple.Create(GeometryChecks.WallJoins(doc, GeometryConfig.Load().JoinGapCm), (string)null));
        }
    }

    internal static class GeometryCommand
    {

        /// <summary>
        /// Se l'analisi è già stata fatta nel progetto si può riaprire (con le esclusioni) o rifare; poi si mostra la
        /// finestra dei risultati, che resta aperta accanto a Revit.
        /// </summary>
        public static Result Run(ExternalCommandData data, ref string message, string kind, string title, Func<Document, Tuple<List<GeoItem>, string>> analyse)
        {
            try
            {
                ShowElementHandler.Init();
                GeometryPaint.Init();
                IntPtr owner = IntPtr.Zero;
                try { owner = data.Application.MainWindowHandle; } catch { }
                Document doc = data.Application.ActiveUIDocument.Document;
                string key = Checker.DocumentKey(doc);
                if (GeometryResultsForm.HasLast(kind, key))
                {
                    var td = new TaskDialog("ModelProof") { MainInstruction = title, CommonButtons = TaskDialogCommonButtons.Cancel };
                    td.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, L.T("Rifai l'analisi"), L.T("Ricontrolla il modello com'è adesso; le esclusioni salvate restano."));
                    td.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, L.T("Riapri l'ultima analisi"), L.T("Mostra i risultati dell'ultima volta, senza ricalcolare."));
                    TaskDialogResult r = td.Show();
                    if (r == TaskDialogResult.CommandLink2) { GeometryResultsForm.ShowLast(kind, key, owner); return Result.Succeeded; }
                    if (r != TaskDialogResult.CommandLink1) return Result.Cancelled;
                }
                System.Windows.Forms.Cursor.Current = System.Windows.Forms.Cursors.WaitCursor;
                Tuple<List<GeoItem>, string> res;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try { res = analyse(doc); }
                finally { System.Windows.Forms.Cursor.Current = System.Windows.Forms.Cursors.Default; }
                Log.Write(title, string.Format("{0} elementi segnalati in {1} ms{2}", res.Item1.Count, sw.ElapsedMilliseconds, res.Item2 != null ? " (" + res.Item2 + ")" : ""));
                if (res.Item2 != null) TaskDialog.Show("ModelProof", res.Item2);
                // la vista del controllo si colora dalla finestra (GeometryPaint), con le esclusioni salvate
                GeometryResultsForm.ShowResults(kind, title, res.Item1, key, owner);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error(title, ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Colora la vista 3D di un controllo geometrico («ModelProof – Contatto muri», «… – Raccordi muri», «… – Perimetro
    /// solai»: una per controllo, così non si sovrascrivono): in rosso gli elementi ancora segnalati nella finestra, in
    /// grigio trasparente tutto il resto (anche gli esclusi a mano o per tipo). La finestra non è modale, quindi la
    /// richiesta passa da un ExternalEvent; si richiama a ogni cambio delle esclusioni. Si annulla con Ctrl+Z.
    /// </summary>
    internal sealed class GeometryPaint : IExternalEventHandler
    {
        private static GeometryPaint _instance;
        private static ExternalEvent _event;
        private string _kind, _docKey;
        private HashSet<long> _red = new HashSet<long>();
        private bool _activate;

        /// <summary>Da chiamare dentro un comando (contesto dell'API).</summary>
        public static void Init()
        {
            if (_event != null) return;
            _instance = new GeometryPaint();
            _event = ExternalEvent.Create(_instance);
        }

        public static string ViewName(string kind)
        {
            string name = kind == GeometryResultsForm.KindWallContact ? L.T("Contatto muri")
                : kind == GeometryResultsForm.KindWallJoins ? L.T("Raccordi muri")
                : kind == GeometryResultsForm.KindVoids ? L.T("Vuoti") : L.T("Perimetro solai");
            return "ModelProof – " + name;
        }

        /// <summary>activate = rende attiva la vista (dopo l'analisi o riaprendola); senza, la ricolora soltanto.</summary>
        public static void Request(string kind, string documentKey, IEnumerable<long> red, bool activate)
        {
            if (_event == null) return;
            _instance._kind = kind;
            _instance._docKey = documentKey;
            _instance._red = new HashSet<long>(red);
            _instance._activate = _instance._activate || activate;
            _event.Raise();
        }

        public void Execute(UIApplication app)
        {
            bool activate = _activate;
            _activate = false;
            try
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || !string.Equals(Checker.DocumentKey(uidoc.Document), _docKey, StringComparison.OrdinalIgnoreCase)) return;
                Document doc = uidoc.Document;
                string name = ViewName(_kind);
                View3D view;
                using (var t = new Transaction(doc, name))
                {
                    t.Start();
                    view = ColorByLevelCommand.PrepareView(doc, name);
                    ElementId solid = ColorByLevelCommand.SolidFill(doc);
                    var red = new OverrideGraphicSettings();
                    ColorByLevelCommand.Paint(red, solid, new Color(230, 40, 40));
                    var grey = new OverrideGraphicSettings();
                    ColorByLevelCommand.Paint(grey, solid, new Color(215, 215, 215));
                    grey.SetSurfaceTransparency(70);
                    foreach (Element e in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
                    {
                        try
                        {
                            if (e.Category == null || e.Category.CategoryType != CategoryType.Model || e.ViewSpecific) continue;
                            view.SetElementOverrides(e.Id, _red.Contains(e.Id.Value) ? red : grey);
                        }
                        catch { }
                    }
                    t.Commit();
                }
                if (activate && uidoc.ActiveView.Id != view.Id)
                    try { uidoc.ActiveView = view; } catch { try { uidoc.RequestViewChange(view); } catch { } }
            }
            catch (Exception ex) { Log.Error("Vista geometria", ex); }
        }

        public string GetName() { return "ModelProof – vista geometria"; }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;

namespace ModelProof
{
    /// <summary>
    /// Pulsanti «Colore»: gli elementi di una regola disegnati nel loro colore sopra le viste 3D, con DirectContext3D
    /// (come le sovrapposizioni in giallo). Nessun filtro, nessuna transazione, niente da salvare: si spegne con lo
    /// stesso pulsante e sparisce chiudendo Revit. Il disegno è quello del momento in cui si è acceso: dopo modifiche al
    /// modello si spegne e si riaccende.
    /// </summary>
    internal sealed class ColorOverlay : IDirectContext3DServer
    {
        private static ColorOverlay _server;
        private static readonly Guid ServerId = new Guid("b8d1e5a2-3c47-4f9e-8a61-7e2d9c0f4b13");

        // triangoli per buffer: gli indici sono a 16 bit (fino a 65535 vertici)
        private const int ChunkTris = 20000;
        // oltre questo si taglia (memoria della scheda video)
        public const int MaxTris = 1500000;
        // spostamento verso l'esterno della faccia, perché il colore non «sfarfalli» con la faccia dell'elemento
        private const double Lift = 0.0007;  // piedi, circa 0,2 mm (con 1,5 mm il colore copriva i gradini più bassi sotto le porte)

        private sealed class Layer
        {
            public string Doc = "";
            public long View = -1;                       // ritagliato sul riquadro di sezione di questa vista: solo lì
            public byte R, G, B;
            public Transform BoxInv;                     // dal modello alle coordinate del riquadro di sezione
            public XYZ BoxMin, BoxMax;
            public List<XYZ> Tris = new List<XYZ>();   // 3 punti per triangolo, già sollevati
            public List<XYZ> Normals = new List<XYZ>(); // una per triangolo
            public Outline Box;
            public List<VertexBuffer> Vb = new List<VertexBuffer>();
            public List<IndexBuffer> Ib = new List<IndexBuffer>();
            public List<int> Counts = new List<int>();
            public bool Dirty = true;
        }

        private readonly object _lock = new object();
        private readonly Dictionary<string, Layer> _layers = new Dictionary<string, Layer>();

        public static string DocKey(Document d) { return d.PathName + "|" + d.Title; }

        public static bool IsOn(string id, Document doc)
        {
            if (_server == null) return false;
            lock (_server._lock)
            {
                Layer l;
                return _server._layers.TryGetValue(id, out l) && (doc == null || l.Doc == DocKey(doc));
            }
        }

        public static void Off(string id)
        {
            if (_server == null) return;
            lock (_server._lock) _server._layers.Remove(id);
        }

        /// <summary>Regole accese (per qualsiasi modello).</summary>
        public static List<string> OnIds()
        {
            if (_server == null) return new List<string>();
            lock (_server._lock) return _server._layers.Keys.ToList();
        }

        public static void AllOff()
        {
            if (_server == null) return;
            lock (_server._lock) _server._layers.Clear();
        }

        /// <summary>Accende la regola: triangola gli elementi. Restituisce i triangoli (0 = niente da disegnare).</summary>
        /// <summary>
        /// Accende la regola. Se la vista 3D ha il riquadro di sezione, i triangoli si tagliano sul riquadro (il disegno
        /// non lo rispetta da solo) e il colore si vede solo in quella vista.
        /// </summary>
        public static int On(string id, Document doc, View3D view, List<KeyValuePair<Element, Transform>> items, byte r, byte g, byte b, out bool cut)
        {
            cut = false;
            ColorOverlay s = Ensure();
            if (s == null) return 0;
            var layer = new Layer { Doc = DocKey(doc), R = r, G = g, B = b };
            try
            {
                if (view != null && view.IsSectionBoxActive)
                {
                    BoundingBoxXYZ sb = view.GetSectionBox();
                    layer.View = view.Id.Value;
                    layer.BoxInv = sb.Transform.Inverse;
                    layer.BoxMin = sb.Min;
                    layer.BoxMax = sb.Max;
                }
            }
            catch { }
            var opt = new Options { DetailLevel = ViewDetailLevel.Medium, IncludeNonVisibleObjects = false };
            foreach (var kv in items)
            {
                if (layer.Tris.Count / 3 >= MaxTris) { cut = true; break; }
                try
                {
                    GeometryElement ge = kv.Key.get_Geometry(opt);
                    if (ge != null) Collect(ge, kv.Value, layer);
                }
                catch { }
            }
            int count = layer.Normals.Count;
            if (count == 0) return 0;
            lock (s._lock) s._layers[id] = layer;
            return count;
        }

        private static void Collect(GeometryElement ge, Transform t, Layer l)
        {
            foreach (GeometryObject o in ge)
            {
                if (l.Tris.Count / 3 >= MaxTris) return;
                Solid so = o as Solid;
                if (so != null && so.Faces.Size > 0)
                {
                    foreach (Face f in so.Faces)
                    {
                        try { AddMesh(f.Triangulate(), t, l); } catch { }
                    }
                    continue;
                }
                Mesh m = o as Mesh;
                if (m != null) { AddMesh(m, t, l); continue; }
                GeometryInstance gi = o as GeometryInstance;
                if (gi != null)
                {
                    try { Collect(gi.GetInstanceGeometry(), t, l); } catch { }
                }
            }
        }

        private static void AddMesh(Mesh m, Transform t, Layer l)
        {
            for (int i = 0; i < m.NumTriangles; i++)
            {
                MeshTriangle tr = m.get_Triangle(i);
                XYZ a = t.OfPoint(tr.get_Vertex(0)), b = t.OfPoint(tr.get_Vertex(1)), c = t.OfPoint(tr.get_Vertex(2));
                XYZ n = (b - a).CrossProduct(c - a);
                if (n.GetLength() < 1e-12) continue;
                n = n.Normalize();
                XYZ d = n * Lift;
                if (l.BoxInv == null) { AddTri(l, a + d, b + d, c + d, n); continue; }
                // ritaglio sul riquadro di sezione (nelle sue coordinate), poi a ventaglio
                List<XYZ> poly = new List<XYZ> { l.BoxInv.OfPoint(a), l.BoxInv.OfPoint(b), l.BoxInv.OfPoint(c) };
                for (int ax = 0; ax < 3 && poly.Count >= 3; ax++)
                {
                    poly = Clip(poly, ax, l.BoxMin[ax], true);
                    if (poly.Count >= 3) poly = Clip(poly, ax, l.BoxMax[ax], false);
                }
                if (poly.Count < 3) continue;
                Transform back = l.BoxInv.Inverse;
                for (int k = 0; k < poly.Count; k++) poly[k] = back.OfPoint(poly[k]) + d;
                for (int k = 1; k + 1 < poly.Count; k++) AddTri(l, poly[0], poly[k], poly[k + 1], n);
            }
        }

        private static void AddTri(Layer l, XYZ a, XYZ b, XYZ c, XYZ n)
        {
            l.Tris.Add(a); l.Tris.Add(b); l.Tris.Add(c);
            l.Normals.Add(n);
            if (l.Box == null) l.Box = new Outline(a, a);
            l.Box.AddPoint(a); l.Box.AddPoint(b); l.Box.AddPoint(c);
        }

        /// <summary>Sutherland–Hodgman su un piano dell'asse ax: tiene la parte con coordinata ≥ v (min) o ≤ v (max).</summary>
        private static List<XYZ> Clip(List<XYZ> poly, int ax, double v, bool keepAbove)
        {
            var res = new List<XYZ>();
            for (int i = 0; i < poly.Count; i++)
            {
                XYZ p = poly[i], q = poly[(i + 1) % poly.Count];
                double dp = keepAbove ? p[ax] - v : v - p[ax], dq = keepAbove ? q[ax] - v : v - q[ax];
                if (dp >= 0) res.Add(p);
                if ((dp >= 0) != (dq >= 0)) res.Add(p + (q - p) * (dp / (dp - dq)));
            }
            return res;
        }

        private static ColorOverlay Ensure()
        {
            if (_server != null) return _server;
            try
            {
                ExternalService service = ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService);
                var s = new ColorOverlay();
                service.AddServer(s);
                var ms = service as MultiServerService;
                if (ms != null)
                {
                    IList<Guid> active = ms.GetActiveServerIds();
                    if (!active.Contains(ServerId)) active.Add(ServerId);
                    ms.SetActiveServers(active);
                }
                _server = s;
            }
            catch (Exception ex) { Log.Error("Colori", ex); }
            return _server;
        }

        // ------------------------------------------------------------------ IDirectContext3DServer

        public Guid GetServerId() { return ServerId; }
        public ExternalServiceId GetServiceId() { return ExternalServices.BuiltInExternalServices.DirectContext3DService; }
        public string GetName() { return "ModelProof – colori"; }
        public string GetVendorId() { return "ModelProof"; }
        public string GetDescription() { return "Elementi delle regole colore, disegnati sopra la vista."; }
        public string GetApplicationId() { return ""; }
        public string GetSourceId() { return ""; }
        public bool UsesHandles() { return false; }
        public bool UseInTransparentPass(View view) { return false; }

        public bool CanExecute(View view)
        {
            try
            {
                if (!(view is View3D)) return false;
                string k = DocKey(view.Document);
                long v = view.Id.Value;
                lock (_lock) return _layers.Values.Any(l => l.Doc == k && (l.View < 0 || l.View == v));
            }
            catch { return false; }
        }

        public Outline GetBoundingBox(View view)
        {
            try
            {
                string k = DocKey(view.Document);
                Outline box = null;
                lock (_lock)
                    foreach (Layer l in _layers.Values)
                    {
                        if (l.Doc != k || l.Box == null || (l.View >= 0 && l.View != view.Id.Value)) continue;
                        if (box == null) box = new Outline(l.Box.MinimumPoint, l.Box.MaximumPoint);
                        else { box.AddPoint(l.Box.MinimumPoint); box.AddPoint(l.Box.MaximumPoint); }
                    }
                return box;
            }
            catch { return null; }
        }

        public void RenderScene(View view, DisplayStyle displayStyle)
        {
            try
            {
                if (DrawContext.IsTransparentPass()) return;
                string k = DocKey(view.Document);
                // colori senza luci di Revit (con le normali, in «Linee nascoste» le facce venivano nere): l'ombreggiatura
                // è già nei colori dei vertici
                var vf = new VertexFormat(VertexFormatBits.PositionColored);
                var fx = new EffectInstance(VertexFormatBits.PositionColored);
                long vid = view.Id.Value;
                lock (_lock)
                    foreach (Layer l in _layers.Values)
                    {
                        if (l.Doc != k || (l.View >= 0 && l.View != vid)) continue;
                        if (l.Dirty) Rebuild(l);
                        for (int i = 0; i < l.Vb.Count; i++)
                            DrawContext.FlushBuffer(l.Vb[i], l.Counts[i] * 3, l.Ib[i], l.Counts[i] * 3, vf, fx, PrimitiveType.TriangleList, 0, l.Counts[i]);
                    }
            }
            catch (Exception ex) { Log.Debug("Colori", ex.Message); }
        }

        /// <summary>Buffer della scheda video, a blocchi (sul thread di disegno di Revit).</summary>
        private static void Rebuild(Layer l)
        {
            l.Dirty = false;
            l.Vb.Clear(); l.Ib.Clear(); l.Counts.Clear();
            int total = l.Tris.Count / 3;
            XYZ light = new XYZ(-0.35, -0.5, 0.8).Normalize();
            for (int start = 0; start < total; start += ChunkTris)
            {
                int n = Math.Min(ChunkTris, total - start);
                var vb = new VertexBuffer(n * 3 * VertexPositionColored.GetSizeInFloats());
                vb.Map(n * 3 * VertexPositionColored.GetSizeInFloats());
                VertexStreamPositionColored vs = vb.GetVertexStreamPositionColored();
                for (int i = start; i < start + n; i++)
                {
                    // facce rivolte verso l'alto più chiare, verticali più scure: il volume si legge anche senza luci
                    double f = 0.72 + 0.28 * Math.Abs(l.Normals[i].DotProduct(light));
                    var col = new ColorWithTransparency((uint)(l.R * f), (uint)(l.G * f), (uint)(l.B * f), 0);
                    vs.AddVertex(new VertexPositionColored(l.Tris[3 * i], col));
                    vs.AddVertex(new VertexPositionColored(l.Tris[3 * i + 1], col));
                    vs.AddVertex(new VertexPositionColored(l.Tris[3 * i + 2], col));
                }
                vb.Unmap();
                var ib = new IndexBuffer(n * IndexTriangle.GetSizeInShortInts());
                ib.Map(n * IndexTriangle.GetSizeInShortInts());
                IndexStreamTriangle it = ib.GetIndexStreamTriangle();
                for (int i = 0; i < n; i++) it.AddTriangle(new IndexTriangle(3 * i, 3 * i + 1, 3 * i + 2));
                ib.Unmap();
                l.Vb.Add(vb); l.Ib.Add(ib); l.Counts.Add(n);
            }
            // i punti servono solo per i buffer: si libera la memoria
            l.Tris = new List<XYZ>();
            l.Normals = new List<XYZ>();
        }
    }
}

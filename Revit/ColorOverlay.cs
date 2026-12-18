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
        private const double Lift = 0.005;   // piedi, circa 1,5 mm

        private sealed class Layer
        {
            public string Doc = "";
            public ColorWithTransparency Color;
            public List<XYZ> Tris = new List<XYZ>();   // 3 punti per triangolo, già sollevati
            public List<XYZ> Normals = new List<XYZ>(); // una per triangolo
            public Outline Box;
            public List<VertexBuffer> Vb = new List<VertexBuffer>();
            public List<IndexBuffer> Ib = new List<IndexBuffer>();
            public List<int> Counts = new List<int>();
            public bool Dirty = true;
        }

        private readonly object _lock = new object();
        private readonly Dictionary<int, Layer> _layers = new Dictionary<int, Layer>();

        public static string DocKey(Document d) { return d.PathName + "|" + d.Title; }

        public static bool IsOn(int slot, Document doc)
        {
            if (_server == null) return false;
            lock (_server._lock)
            {
                Layer l;
                return _server._layers.TryGetValue(slot, out l) && (doc == null || l.Doc == DocKey(doc));
            }
        }

        public static void Off(int slot)
        {
            if (_server == null) return;
            lock (_server._lock) _server._layers.Remove(slot);
        }

        public static void AllOff()
        {
            if (_server == null) return;
            lock (_server._lock) _server._layers.Clear();
        }

        /// <summary>Accende la regola: triangola gli elementi. Restituisce i triangoli (0 = niente da disegnare).</summary>
        public static int On(int slot, Document doc, List<KeyValuePair<Element, Transform>> items, byte r, byte g, byte b, out bool cut)
        {
            cut = false;
            ColorOverlay s = Ensure();
            if (s == null) return 0;
            var layer = new Layer { Doc = DocKey(doc), Color = new ColorWithTransparency(r, g, b, 0) };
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
            lock (s._lock) s._layers[slot] = layer;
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
                a += d; b += d; c += d;
                l.Tris.Add(a); l.Tris.Add(b); l.Tris.Add(c);
                l.Normals.Add(n);
                if (l.Box == null) l.Box = new Outline(a, a);
                l.Box.AddPoint(a); l.Box.AddPoint(b); l.Box.AddPoint(c);
            }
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
                lock (_lock) return _layers.Values.Any(l => l.Doc == k);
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
                        if (l.Doc != k || l.Box == null) continue;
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
                var vf = new VertexFormat(VertexFormatBits.PositionNormalColored);
                var fx = new EffectInstance(VertexFormatBits.PositionNormalColored);
                lock (_lock)
                    foreach (Layer l in _layers.Values)
                    {
                        if (l.Doc != k) continue;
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
            for (int start = 0; start < total; start += ChunkTris)
            {
                int n = Math.Min(ChunkTris, total - start);
                var vb = new VertexBuffer(n * 3 * VertexPositionNormalColored.GetSizeInFloats());
                vb.Map(n * 3 * VertexPositionNormalColored.GetSizeInFloats());
                VertexStreamPositionNormalColored vs = vb.GetVertexStreamPositionNormalColored();
                for (int i = start; i < start + n; i++)
                {
                    XYZ nn = l.Normals[i];
                    vs.AddVertex(new VertexPositionNormalColored(l.Tris[3 * i], nn, l.Color));
                    vs.AddVertex(new VertexPositionNormalColored(l.Tris[3 * i + 1], nn, l.Color));
                    vs.AddVertex(new VertexPositionNormalColored(l.Tris[3 * i + 2], nn, l.Color));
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

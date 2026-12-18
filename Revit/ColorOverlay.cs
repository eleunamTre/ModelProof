using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;

namespace ModelProof
{
    /// <summary>
    /// Colori delle regole disegnati sopra le viste 3D con DirectContext3D (come le sovrapposizioni in giallo). Nessun
    /// filtro, nessuna transazione, niente da salvare. I triangoli di ogni regola si tengono in memoria interi; al
    /// disegno si tagliano sul riquadro di sezione della vista (il disegno non lo rispetta da solo), e si ritagliano da
    /// soli quando il riquadro cambia o si passa a un'altra vista. Dopo modifiche al modello si spegne e si riaccende.
    /// </summary>
    internal sealed class ColorOverlay : IDirectContext3DServer
    {
        private static ColorOverlay _server;
        private static readonly Guid ServerId = new Guid("b8d1e5a2-3c47-4f9e-8a61-7e2d9c0f4b13");

        // triangoli per buffer: gli indici sono a 16 bit (fino a 65535 vertici)
        private const int ChunkTris = 20000;
        // oltre questo si taglia (memoria)
        public const int MaxTris = 1500000;
        // spostamento verso l'esterno della faccia, perché il colore non «sfarfalli» con la faccia dell'elemento
        private const double Lift = 0.0007;  // piedi, circa 0,2 mm (con 1,5 mm il colore copriva i gradini più bassi sotto le porte)

        private sealed class Layer
        {
            public string Doc = "";
            public byte R, G, B;
            public List<float> Pos = new List<float>();   // 9 valori per triangolo (già sollevati)
            public List<float> Nrm = new List<float>();   // 3 valori per triangolo
            public List<long> Owner = new List<long>();   // per triangolo: chiave dell'elemento (per la selezione)
            public Outline Box;
            // buffer della scheda video per ogni vista (con il riquadro con cui sono stati fatti): con più viste 3D
            // aperte, ognuna ha i suoi e non si rifanno a ogni ridisegno
            public Dictionary<long, Cache> Views = new Dictionary<long, Cache>();
            public int Tris { get { return Nrm.Count / 3; } }
        }

        private sealed class Cache
        {
            public string Key;
            public List<VertexBuffer> Vb = new List<VertexBuffer>();
            public List<IndexBuffer> Ib = new List<IndexBuffer>();
            public List<int> Counts = new List<int>();

            public void Free()
            {
                foreach (VertexBuffer v in Vb) try { v.Dispose(); } catch { }
                foreach (IndexBuffer i in Ib) try { i.Dispose(); } catch { }
                Vb.Clear(); Ib.Clear(); Counts.Clear();
            }
        }

        private readonly object _lock = new object();
        // elementi selezionati in Revit: non si colorano, così si vede l'evidenziazione della selezione di Revit
        private HashSet<long> _selected = new HashSet<long>();
        private readonly Dictionary<string, Layer> _layers = new Dictionary<string, Layer>();

        public static string DocKey(Document d) { return d.PathName + "|" + d.Title; }

        /// <summary>Chiave di un elemento per la selezione: l'ID, oppure collegamento e ID nel collegamento.</summary>
        public static long SelKey(long link, long id) { return link < 0 ? id : (link + 1) * 4294967296L + id; }

        /// <summary>
        /// Selezione cambiata in Revit: gli elementi selezionati non si colorano (si ritagliano i buffer). true se cambia
        /// qualcosa da ridisegnare.
        /// </summary>
        public static bool SetSelection(HashSet<long> keys)
        {
            if (_server == null) return false;
            lock (_server._lock)
            {
                if (_server._layers.Count == 0) { _server._selected = keys; return false; }
                if (_server._selected.SetEquals(keys)) return false;
                bool touches = _server._layers.Values.Any(l => l.Owner.Any(o => keys.Contains(o) || _server._selected.Contains(o)));
                _server._selected = keys;
                if (!touches) return false;
                foreach (Layer l in _server._layers.Values) foreach (Cache c in l.Views.Values) c.Key = null;
                return true;
            }
        }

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
            lock (_server._lock)
            {
                Layer l;
                if (_server._layers.TryGetValue(id, out l)) { Free(l); _server._layers.Remove(id); }
                if (_server._layers.Count == 0) Activate(false);
            }
        }

        public static void AllOff()
        {
            if (_server == null) return;
            lock (_server._lock)
            {
                foreach (Layer l in _server._layers.Values) Free(l);
                _server._layers.Clear();
                Activate(false);
            }
        }

        private static void Free(Layer l)
        {
            foreach (Cache c in l.Views.Values) c.Free();
            l.Views.Clear();
            l.Pos = new List<float>(); l.Nrm = new List<float>(); l.Owner = new List<long>();
        }

        /// <summary>
        /// Con tutti i colori spenti il disegno si toglie dai servizi attivi di Revit: così Revit non lo interpella a ogni
        /// ridisegno di ogni vista. Si rimette alla prima regola accesa.
        /// </summary>
        private static void Activate(bool on)
        {
            try
            {
                var ms = ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService) as MultiServerService;
                if (ms == null) return;
                IList<Guid> active = ms.GetActiveServerIds();
                if (on == active.Contains(ServerId)) return;
                if (on) active.Add(ServerId); else active.Remove(ServerId);
                ms.SetActiveServers(active);
            }
            catch (Exception ex) { Log.Debug("Colori", ex.Message); }
        }

        /// <summary>Accende la regola: triangola gli elementi. Restituisce i triangoli (0 = niente da disegnare).</summary>
        public static int On(string id, Document doc, List<ColorItem> items, byte r, byte g, byte b, out bool cut)
        {
            cut = false;
            ColorOverlay s = Ensure();
            if (s == null) return 0;
            var layer = new Layer { Doc = DocKey(doc), R = r, G = g, B = b };
            var opt = new Options { DetailLevel = ViewDetailLevel.Medium, IncludeNonVisibleObjects = false };
            foreach (var kv in items)
            {
                if (layer.Tris >= MaxTris) { cut = true; break; }
                try
                {
                    GeometryElement ge = kv.Element.get_Geometry(opt);
                    if (ge != null) Collect(ge, kv.Transform, layer, kv.Key);
                }
                catch { }
            }
            int count = layer.Tris;
            if (count == 0) return 0;
            lock (s._lock)
            {
                Layer old;
                if (s._layers.TryGetValue(id, out old)) Free(old);
                s._layers[id] = layer;
            }
            Activate(true);
            return count;
        }

        private static void Collect(GeometryElement ge, Transform t, Layer l, long owner)
        {
            foreach (GeometryObject o in ge)
            {
                if (l.Tris >= MaxTris) return;
                Solid so = o as Solid;
                if (so != null && so.Faces.Size > 0)
                {
                    foreach (Face f in so.Faces)
                    {
                        try { AddMesh(f.Triangulate(), t, l, owner); } catch { }
                    }
                    continue;
                }
                Mesh m = o as Mesh;
                if (m != null) { AddMesh(m, t, l, owner); continue; }
                GeometryInstance gi = o as GeometryInstance;
                if (gi != null)
                {
                    try { Collect(gi.GetInstanceGeometry(), t, l, owner); } catch { }
                }
            }
        }

        private static void AddMesh(Mesh m, Transform t, Layer l, long owner)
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
                foreach (XYZ p in new[] { a, b, c })
                {
                    l.Pos.Add((float)p.X); l.Pos.Add((float)p.Y); l.Pos.Add((float)p.Z);
                    if (l.Box == null) l.Box = new Outline(p, p); else l.Box.AddPoint(p);
                }
                l.Nrm.Add((float)n.X); l.Nrm.Add((float)n.Y); l.Nrm.Add((float)n.Z);
                l.Owner.Add(owner);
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

        /// <summary>Riquadro di sezione della vista (nelle sue coordinate) e la chiave che lo riconosce; null se non c'è.</summary>
        private static BoundingBoxXYZ SectionBox(View view, out string key)
        {
            key = view.Id.Value.ToString(CultureInfo.InvariantCulture);
            var v3 = view as View3D;
            if (v3 == null || !v3.IsSectionBoxActive) return null;
            BoundingBoxXYZ sb = v3.GetSectionBox();
            Transform t = sb.Transform;
            foreach (XYZ p in new[] { sb.Min, sb.Max, t.Origin, t.BasisX, t.BasisY })
                key += "|" + p.X.ToString("0.###", CultureInfo.InvariantCulture) + "," + p.Y.ToString("0.###", CultureInfo.InvariantCulture)
                    + "," + p.Z.ToString("0.###", CultureInfo.InvariantCulture);
            return sb;
        }

        public void RenderScene(View view, DisplayStyle displayStyle)
        {
            try
            {
                if (DrawContext.IsTransparentPass()) return;
                string k = DocKey(view.Document);
                string boxKey;
                BoundingBoxXYZ sb = null;
                try { sb = SectionBox(view, out boxKey); }
                catch { boxKey = view.Id.Value.ToString(CultureInfo.InvariantCulture); }
                // colori senza luci di Revit (con le normali, in «Linee nascoste» le facce venivano nere): l'ombreggiatura
                // è già nei colori dei vertici
                var vf = new VertexFormat(VertexFormatBits.PositionColored);
                var fx = new EffectInstance(VertexFormatBits.PositionColored);
                lock (_lock)
                    foreach (Layer l in _layers.Values)
                    {
                        if (l.Doc != k) continue;
                        // riquadro spostato: si ritaglia (solo per questa vista)
                        Cache c;
                        if (!l.Views.TryGetValue(view.Id.Value, out c)) l.Views[view.Id.Value] = c = new Cache();
                        if (c.Key != boxKey) { Rebuild(l, c, sb, _selected); c.Key = boxKey; }
                        for (int i = 0; i < c.Vb.Count; i++)
                            DrawContext.FlushBuffer(c.Vb[i], c.Counts[i] * 3, c.Ib[i], c.Counts[i] * 3, vf, fx, PrimitiveType.TriangleList, 0, c.Counts[i]);
                    }
            }
            catch (Exception ex) { Log.Debug("Colori", ex.Message); }
        }

        /// <summary>Buffer della scheda video, tagliati sul riquadro (se c'è), a blocchi. Sul thread di disegno di Revit.</summary>
        private static void Rebuild(Layer l, Cache cache, BoundingBoxXYZ sb, HashSet<long> selected)
        {
            cache.Free();
            if (l.Tris == 0) return;

            // triangoli da disegnare: interi, oppure tagliati sul riquadro di sezione (nelle sue coordinate, a ventaglio)
            var pts = new List<XYZ>();
            var cols = new List<ColorWithTransparency>();
            XYZ light = new XYZ(-0.35, -0.5, 0.8).Normalize();
            Transform inv = sb != null ? sb.Transform.Inverse : null;
            Transform back = sb != null ? sb.Transform : null;
            int total = l.Tris;
            for (int i = 0; i < total; i++)
            {
                if (selected.Count > 0 && selected.Contains(l.Owner[i])) continue;   // selezionato: lo evidenzia Revit
                var n = new XYZ(l.Nrm[3 * i], l.Nrm[3 * i + 1], l.Nrm[3 * i + 2]);
                // facce rivolte verso l'alto più chiare, verticali più scure: il volume si legge anche senza luci
                double f = 0.72 + 0.28 * Math.Abs(n.DotProduct(light));
                var col = new ColorWithTransparency((uint)(l.R * f), (uint)(l.G * f), (uint)(l.B * f), 0);
                int o = 9 * i;
                var a = new XYZ(l.Pos[o], l.Pos[o + 1], l.Pos[o + 2]);
                var b = new XYZ(l.Pos[o + 3], l.Pos[o + 4], l.Pos[o + 5]);
                var c = new XYZ(l.Pos[o + 6], l.Pos[o + 7], l.Pos[o + 8]);
                if (inv == null) { pts.Add(a); pts.Add(b); pts.Add(c); cols.Add(col); continue; }
                var poly = new List<XYZ> { inv.OfPoint(a), inv.OfPoint(b), inv.OfPoint(c) };
                for (int ax = 0; ax < 3 && poly.Count >= 3; ax++)
                {
                    poly = Clip(poly, ax, sb.Min[ax], true);
                    if (poly.Count >= 3) poly = Clip(poly, ax, sb.Max[ax], false);
                }
                if (poly.Count < 3) continue;
                for (int q = 0; q < poly.Count; q++) poly[q] = back.OfPoint(poly[q]);
                for (int q = 1; q + 1 < poly.Count; q++) { pts.Add(poly[0]); pts.Add(poly[q]); pts.Add(poly[q + 1]); cols.Add(col); }
            }

            int count = cols.Count;
            for (int start = 0; start < count; start += ChunkTris)
            {
                int n = Math.Min(ChunkTris, count - start);
                var vb = new VertexBuffer(n * 3 * VertexPositionColored.GetSizeInFloats());
                vb.Map(n * 3 * VertexPositionColored.GetSizeInFloats());
                VertexStreamPositionColored vs = vb.GetVertexStreamPositionColored();
                for (int i = start; i < start + n; i++)
                {
                    vs.AddVertex(new VertexPositionColored(pts[3 * i], cols[i]));
                    vs.AddVertex(new VertexPositionColored(pts[3 * i + 1], cols[i]));
                    vs.AddVertex(new VertexPositionColored(pts[3 * i + 2], cols[i]));
                }
                vb.Unmap();
                var ib = new IndexBuffer(n * IndexTriangle.GetSizeInShortInts());
                ib.Map(n * IndexTriangle.GetSizeInShortInts());
                IndexStreamTriangle it = ib.GetIndexStreamTriangle();
                for (int i = 0; i < n; i++) it.AddTriangle(new IndexTriangle(3 * i, 3 * i + 1, 3 * i + 2));
                ib.Unmap();
                cache.Vb.Add(vb); cache.Ib.Add(ib); cache.Counts.Add(n);
            }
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
    }
}

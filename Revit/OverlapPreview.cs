using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;

namespace ModelProof
{
    /// <summary>
    /// Parte in comune tra due elementi disegnata in giallo nelle viste 3D con DirectContext3D (come le nuvole di
    /// PointDeviation): è solo un disegno sopra la vista, nessun elemento nel modello, niente da salvare né da cancellare.
    /// Sparisce con «Togli riquadro di sezione», con un nuovo riquadro o chiudendo Revit.
    /// </summary>
    internal sealed class OverlapPreview : IDirectContext3DServer
    {
        private static OverlapPreview _server;
        private static readonly Guid ServerId = new Guid("6f3c2a71-5d0e-4b8a-9a3e-2c7f1d4e8b55");

        private readonly object _lock = new object();
        private string _docTitle;
        private List<XYZ> _tris = new List<XYZ>();     // 3 punti per triangolo
        private List<XYZ> _lines = new List<XYZ>();    // 2 punti per segmento (spigoli)
        private Outline _box;
        private VertexBuffer _vbT, _vbL;
        private IndexBuffer _ibT, _ibL;
        private int _nT, _nL;
        private bool _dirty;

        /// <summary>Mostra i solidi in giallo nelle viste 3D del documento (sostituisce quelli di prima).</summary>
        public static void Show(Document doc, List<Solid> solids)
        {
            OverlapPreview s = Ensure();
            if (s == null) return;
            var tris = new List<XYZ>();
            var lines = new List<XYZ>();
            foreach (Solid so in solids)
            {
                foreach (Face f in so.Faces)
                {
                    try
                    {
                        Mesh m = f.Triangulate();
                        for (int i = 0; i < m.NumTriangles; i++)
                        {
                            MeshTriangle t = m.get_Triangle(i);
                            tris.Add(t.get_Vertex(0)); tris.Add(t.get_Vertex(1)); tris.Add(t.get_Vertex(2));
                        }
                    }
                    catch { }
                }
                foreach (Edge e in so.Edges)
                {
                    try
                    {
                        IList<XYZ> pts = e.Tessellate();
                        for (int i = 1; i < pts.Count; i++) { lines.Add(pts[i - 1]); lines.Add(pts[i]); }
                    }
                    catch { }
                }
            }
            if (tris.Count > 3 * 20000) tris = tris.Take(3 * 20000).ToList();   // indici a 16 bit
            if (lines.Count > 2 * 30000) lines = lines.Take(2 * 30000).ToList();
            Outline box = null;
            foreach (XYZ p in tris.Concat(lines))
            {
                if (box == null) box = new Outline(p, p);
                else box.AddPoint(p);
            }
            lock (s._lock)
            {
                s._docTitle = doc.PathName + "|" + doc.Title;
                s._tris = tris;
                s._lines = lines;
                s._box = box;
                s._dirty = true;
            }
        }

        public static void Clear()
        {
            if (_server == null) return;
            lock (_server._lock)
            {
                _server._tris = new List<XYZ>();
                _server._lines = new List<XYZ>();
                _server._box = null;
                _server._dirty = true;
            }
        }

        public static bool HasShapes { get { return _server != null && _server._box != null; } }

        private static OverlapPreview Ensure()
        {
            if (_server != null) return _server;
            try
            {
                ExternalService service = ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService);
                var s = new OverlapPreview();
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
            catch (Exception ex) { Log.Error("Sovrapposizioni in giallo", ex); }
            return _server;
        }

        // ------------------------------------------------------------------ IDirectContext3DServer

        public Guid GetServerId() { return ServerId; }
        public ExternalServiceId GetServiceId() { return ExternalServices.BuiltInExternalServices.DirectContext3DService; }
        public string GetName() { return "ModelProof – sovrapposizioni"; }
        public string GetVendorId() { return "ModelProof"; }
        public string GetDescription() { return "Parte in comune tra due elementi, in giallo."; }
        public string GetApplicationId() { return ""; }
        public string GetSourceId() { return ""; }
        public bool UsesHandles() { return false; }
        public bool UseInTransparentPass(View view) { return false; }

        public bool CanExecute(View view)
        {
            try
            {
                if (_box == null || !(view is View3D)) return false;
                Document d = view.Document;
                return d.PathName + "|" + d.Title == _docTitle;
            }
            catch { return false; }
        }

        public Outline GetBoundingBox(View view) { return _box; }

        public void RenderScene(View view, DisplayStyle displayStyle)
        {
            try
            {
                if (DrawContext.IsTransparentPass()) return;
                lock (_lock)
                {
                    if (_dirty) Rebuild();
                    if (_nT > 0)
                    {
                        var vf = new VertexFormat(VertexFormatBits.PositionNormalColored);
                        var fx = new EffectInstance(VertexFormatBits.PositionNormalColored);
                        DrawContext.FlushBuffer(_vbT, _nT * 3, _ibT, _nT * 3, vf, fx, PrimitiveType.TriangleList, 0, _nT);
                    }
                    if (_nL > 0)
                    {
                        var vf = new VertexFormat(VertexFormatBits.PositionColored);
                        var fx = new EffectInstance(VertexFormatBits.PositionColored);
                        DrawContext.FlushBuffer(_vbL, _nL * 2, _ibL, _nL * 2, vf, fx, PrimitiveType.LineList, 0, _nL);
                    }
                }
            }
            catch (Exception ex) { Log.Debug("Sovrapposizioni in giallo", ex.Message); }
        }

        /// <summary>Buffer della scheda video dai triangoli e dagli spigoli (sul thread di disegno di Revit).</summary>
        private void Rebuild()
        {
            _dirty = false;
            _nT = _tris.Count / 3;
            _nL = _lines.Count / 2;
            var yellow = new ColorWithTransparency(255, 200, 0, 0);
            var edge = new ColorWithTransparency(120, 80, 0, 0);
            if (_nT > 0)
            {
                // con le normali Revit ombreggia le facce: il solido si legge in 3D (prima era un giallo piatto)
                _vbT = new VertexBuffer(_nT * 3 * VertexPositionNormalColored.GetSizeInFloats());
                _vbT.Map(_nT * 3 * VertexPositionNormalColored.GetSizeInFloats());
                VertexStreamPositionNormalColored vs = _vbT.GetVertexStreamPositionNormalColored();
                for (int i = 0; i < _nT; i++)
                {
                    XYZ a = _tris[3 * i], b = _tris[3 * i + 1], c = _tris[3 * i + 2];
                    XYZ n = (b - a).CrossProduct(c - a);
                    n = n.GetLength() > 1e-12 ? n.Normalize() : XYZ.BasisZ;
                    vs.AddVertex(new VertexPositionNormalColored(a, n, yellow));
                    vs.AddVertex(new VertexPositionNormalColored(b, n, yellow));
                    vs.AddVertex(new VertexPositionNormalColored(c, n, yellow));
                }
                _vbT.Unmap();
                _ibT = new IndexBuffer(_nT * IndexTriangle.GetSizeInShortInts());
                _ibT.Map(_nT * IndexTriangle.GetSizeInShortInts());
                IndexStreamTriangle it = _ibT.GetIndexStreamTriangle();
                for (int i = 0; i < _nT; i++) it.AddTriangle(new IndexTriangle(3 * i, 3 * i + 1, 3 * i + 2));
                _ibT.Unmap();
            }
            if (_nL > 0)
            {
                _vbL = new VertexBuffer(_nL * 2 * VertexPositionColored.GetSizeInFloats());
                _vbL.Map(_nL * 2 * VertexPositionColored.GetSizeInFloats());
                VertexStreamPositionColored vs = _vbL.GetVertexStreamPositionColored();
                foreach (XYZ p in _lines) vs.AddVertex(new VertexPositionColored(p, edge));
                _vbL.Unmap();
                _ibL = new IndexBuffer(_nL * IndexLine.GetSizeInShortInts());
                _ibL.Map(_nL * IndexLine.GetSizeInShortInts());
                IndexStreamLine il = _ibL.GetIndexStreamLine();
                for (int i = 0; i < _nL; i++) il.AddLine(new IndexLine(2 * i, 2 * i + 1));
                _ibL.Unmap();
            }
        }
    }
}

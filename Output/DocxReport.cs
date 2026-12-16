using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml.Linq;

namespace ModelProof
{
    /// <summary>
    /// Report Word con testo e immagini delle annotazioni «Invia al Word», scritto senza librerie (docx minimo): per ogni
    /// voce un titolo, per ogni file un sottotitolo («File ARC»), poi un punto elenco per annotazione con la sua immagine
    /// sotto, come nei report esemplificativi dell'utente.
    /// </summary>
    internal static class DocxReport
    {
        private const long MaxWidthEmu = 5940000;    // circa 16,5 cm
        // altezza massima delle immagini: due annotazioni (testo + immagine) per pagina. Si calcola dalla pagina del
        // documento (altezza meno margini, metà, meno lo spazio per la riga di testo); questo è il valore per A4 con
        // margini di 2 cm (circa 11 cm).
        private const long TextRoomEmu = 635000;   // circa 1,8 cm per la riga dell'annotazione e gli spazi
        private static long MaxHeightEmu = 3990000;

        /// <summary>Altezza massima delle immagini dalla pagina del documento (twip: 1 twip = 635 EMU).</summary>
        private static long HalfPage(XElement body)
        {
            try
            {
                XElement sect = body.Elements(W + "sectPr").LastOrDefault() ?? body.Descendants(W + "sectPr").LastOrDefault();
                XElement sz = sect != null ? sect.Element(W + "pgSz") : null, mar = sect != null ? sect.Element(W + "pgMar") : null;
                long h = sz != null ? (long)(double)sz.Attribute(W + "h") : 16838;
                long top = mar != null ? Math.Abs((long)(double)mar.Attribute(W + "top")) : 1134;
                long bottom = mar != null ? Math.Abs((long)(double)mar.Attribute(W + "bottom")) : 1134;
                long usable = (h - top - bottom) * 635;
                if (usable > 2000000) return Math.Max(1500000, usable / 2 - TextRoomEmu);
            }
            catch { }
            return 3990000;
        }

        private static string X(string s) { return SecurityElement.Escape(s ?? "") ?? ""; }

        public static void Write(string path, List<IGrouping<string, NoteEntry>> byFile)
        {
            var body = new StringBuilder();
            var images = new List<string>();
            int docPr = 1, bm = 1;
            MaxHeightEmu = (16838 - 2 * 1134) * 635L / 2 - TextRoomEmu;   // A4, margini 2 cm: due annotazioni per pagina
            // per file come nei report dell'utente: «File ARC», sotto le sue annotazioni in ordine di checklist
            foreach (var file in byFile)
            {
                if (file.Key.Length > 0) body.Append(MarkedPara(file.Key, null, "_MPf" + Hash(file.Key), bm++));
                foreach (NoteEntry e in file)
                {
                    List<string> imgs = ChecklistNotes.Images(e);
                    body.Append(Bullet(EntryText(e), "ListParagraph", 1, imgs.Count > 0));
                    if (imgs.Count == 1)
                    {
                        images.Add(imgs[0]);
                        body.Append(Picture(imgs[0], "rIdImg" + images.Count, docPr++));
                    }
                    else if (imgs.Count == 2 && e.ImagesStacked)   // una sotto l'altra, come due immagini singole
                    {
                        images.Add(imgs[0]);
                        body.Append(Picture(imgs[0], "rIdImg" + images.Count, docPr++));
                        images.Add(imgs[1]);
                        body.Append(Picture(imgs[1], "rIdImg" + images.Count, docPr++));
                    }
                    else if (imgs.Count == 2)
                    {
                        images.Add(imgs[0]); string r1 = "rIdImg" + images.Count;
                        images.Add(imgs[1]); string r2 = "rIdImg" + images.Count;
                        body.Append(PicturePair(imgs[0], r1, imgs[1], r2, docPr));
                        docPr += 2;
                    }
                }
            }

            string tmp = path + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            using (var fs = new FileStream(tmp, FileMode.CreateNew))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                Text(zip, "[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
                    "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                    "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>" +
                    "<Override PartName=\"/word/numbering.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml\"/></Types>");
                Text(zip, "_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
                var rels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                    "<Relationship Id=\"rIdNum\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering\" Target=\"numbering.xml\"/>");
                for (int i = 0; i < images.Count; i++)
                {
                    string name = "media/image" + (i + 1) + ".png";
                    rels.Append("<Relationship Id=\"rIdImg" + (i + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"" + name + "\"/>");
                    ZipArchiveEntry ze = zip.CreateEntry("word/" + name, CompressionLevel.NoCompression);
                    using (Stream s = ze.Open())
                    using (FileStream src = File.OpenRead(images[i])) src.CopyTo(s);
                }
                rels.Append("</Relationships>");
                Text(zip, "word/_rels/document.xml.rels", rels.ToString());
                Text(zip, "word/styles.xml", Styles);
                Text(zip, "word/numbering.xml", Numbering);
                Text(zip, "word/document.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
                    "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
                    "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
                    "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
                    "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><w:body>" + body +
                    "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\" w:header=\"708\" w:footer=\"708\" w:gutter=\"0\"/></w:sectPr>" +
                    "</w:body></w:document>");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        private static void Text(ZipArchive zip, string name, string content)
        {
            ZipArchiveEntry e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(content);
        }

        private static string Run(string text)
        {
            return "<w:r><w:t xml:space=\"preserve\">" + X(text) + "</w:t></w:r>";
        }

        private static string Para(string text, string style)
        {
            return "<w:p><w:pPr><w:pStyle w:val=\"" + style + "\"/></w:pPr>" + Run(text) + "</w:p>";
        }

        /// <summary>Annotazione puntata; «keepNext» = resta sulla stessa pagina del paragrafo dopo (la sua immagine).</summary>
        private static string Bullet(string text, string style = "ListParagraph", int numId = 1, bool keepNext = false)
        {
            return "<w:p><w:pPr><w:pStyle w:val=\"" + style + "\"/>" + (keepNext ? "<w:keepNext/>" : "") + "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"" + numId.ToString(CultureInfo.InvariantCulture) +
                "\"/></w:numPr><w:spacing w:before=\"240\" w:after=\"120\"/></w:pPr>" + Run(text) + "</w:p>";
        }

        /// <summary>Titolo con un segnalibro nascosto («_MP…»), per ritrovare la sezione alle scritture successive.</summary>
        private static string MarkedPara(string text, string style, string bookmark, int bmId)
        {
            string id = bmId.ToString(CultureInfo.InvariantCulture);
            return "<w:p>" + (style != null ? "<w:pPr><w:pStyle w:val=\"" + style + "\"/></w:pPr>" : "") + "<w:bookmarkStart w:id=\"" + id + "\" w:name=\"" + bookmark + "\"/>" +
                Run(text) + "<w:bookmarkEnd w:id=\"" + id + "\"/></w:p>";
        }

        /// <summary>
        /// Due immagini affiancate e centrate (in linea, stesso paragrafo): stessa altezza, ridotte insieme per stare nella
        /// larghezza della pagina (con un piccolo spazio in mezzo) e nell'altezza di mezza pagina.
        /// </summary>
        private static string PicturePair(string file1, string rid1, string file2, string rid2, int id)
        {
            const long gap = 180000;   // circa 5 mm
            double a1 = 4.0 / 3, a2 = 4.0 / 3, natH = MaxHeightEmu;
            try
            {
                using (var i1 = System.Drawing.Image.FromFile(file1))
                using (var i2 = System.Drawing.Image.FromFile(file2))
                {
                    a1 = (double)i1.Width / Math.Max(1, i1.Height);
                    a2 = (double)i2.Width / Math.Max(1, i2.Height);
                    natH = Math.Max(i1.Height, i2.Height) * 9525.0;   // a 96 dpi, mai ingrandite
                }
            }
            catch { }
            double h = Math.Min(natH, Math.Min(MaxHeightEmu, (MaxWidthEmu - gap) / (a1 + a2)));
            long cy = (long)h, cx1 = (long)(h * a1), cx2 = (long)(h * a2);
            return "<w:p><w:pPr><w:keepLines/><w:jc w:val=\"center\"/><w:spacing w:after=\"120\"/></w:pPr>" +
                InlinePicture(rid1, id, cx1, cy) +
                "<w:r><w:t xml:space=\"preserve\">  </w:t></w:r>" +
                InlinePicture(rid2, id + 1, cx2, cy) + "</w:p>";
        }

        private static string InlinePicture(string rid, int id, long cx, long cy)
        {
            string name = "Immagine " + id.ToString(CultureInfo.InvariantCulture);
            return "<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">" +
                "<wp:extent cx=\"" + cx + "\" cy=\"" + cy + "\"/><wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/>" +
                "<wp:docPr id=\"" + id + "\" name=\"" + name + "\"/>" +
                "<wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr>" +
                "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic>" +
                "<pic:nvPicPr><pic:cNvPr id=\"" + id + "\" name=\"" + name + "\"/><pic:cNvPicPr/></pic:nvPicPr>" +
                "<pic:blipFill><a:blip r:embed=\"" + rid + "\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
                "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"" + cx + "\" cy=\"" + cy + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
                "</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";
        }

        private static string Picture(string file, string rid, int id)
        {
            long cx = MaxWidthEmu, cy = MaxWidthEmu * 3 / 4;
            try
            {
                using (var img = System.Drawing.Image.FromFile(file))
                {
                    // dimensione a 96 dpi, ridotta per stare nella pagina
                    cx = img.Width * 9525L; cy = img.Height * 9525L;
                    double k = Math.Min(1.0, Math.Min((double)MaxWidthEmu / cx, (double)MaxHeightEmu / cy));
                    cx = (long)(cx * k); cy = (long)(cy * k);
                }
            }
            catch { }
            string name = "Immagine " + id.ToString(CultureInfo.InvariantCulture);
            // disposizione «sopra e sotto» (come nei report dell'utente): immagine ancorata al suo paragrafo, a sinistra
            return "<w:p><w:pPr><w:keepLines/><w:spacing w:after=\"120\"/></w:pPr><w:r><w:drawing>" +
                "<wp:anchor distT=\"0\" distB=\"114300\" distL=\"114300\" distR=\"114300\" simplePos=\"0\" relativeHeight=\"" + (251659264 + id) +
                "\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"0\"><wp:simplePos x=\"0\" y=\"0\"/>" +
                "<wp:positionH relativeFrom=\"column\"><wp:align>center</wp:align></wp:positionH>" +   // centrata nella colonna
                "<wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>0</wp:posOffset></wp:positionV>" +
                "<wp:extent cx=\"" + cx + "\" cy=\"" + cy + "\"/><wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/><wp:wrapTopAndBottom/>" +
                "<wp:docPr id=\"" + id + "\" name=\"" + name + "\"/>" +
                "<wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr>" +
                "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic>" +
                "<pic:nvPicPr><pic:cNvPr id=\"" + id + "\" name=\"" + name + "\"/><pic:cNvPicPr/></pic:nvPicPr>" +
                "<pic:blipFill><a:blip r:embed=\"" + rid + "\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
                "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"" + cx + "\" cy=\"" + cy + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
                "</pic:pic></a:graphicData></a:graphic></wp:anchor></w:drawing></w:r></w:p>";
        }

        // ================================================================== scrittura in un Word dell'utente

        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace PR = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace CT = "http://schemas.openxmlformats.org/package/2006/content-types";
        private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        private const string NsDecl = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"";

        /// <summary>
        /// Aggiunge le annotazioni a un Word scelto dall'utente, senza toccare il resto del documento, organizzate per file
        /// come nei report dell'utente: «File ARC» una volta, sotto le sue annotazioni (in ordine di checklist), poi «File
        /// MEP»… La prima volta si parte dalla prima pagina libera (dopo l'ultimo contenuto; se dopo c'è già
        /// un'interruzione di pagina si usa quella pagina, altrimenti se ne aggiunge una). Le annotazioni nuove vanno in
        /// fondo alla parte del loro file; un file nuovo al suo posto (ARC, MEP, URS, altri). Il titolo del file si
        /// riconosce dal segnalibro nascosto del plugin o dal testo («File ARC» scritto a mano). Si scrive su una copia,
        /// poi la copia sostituisce il file.
        /// </summary>
        public static void Insert(string path, List<IGrouping<string, NoteEntry>> byFile, List<string> remove = null)
        {
            string tmp = path + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            File.Copy(path, tmp);
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Update))
                {
                    XDocument doc = Load(zip, "word/document.xml");
                    XElement body = doc.Root.Element(W + "body");
                    XDocument rels = Load(zip, "word/_rels/document.xml.rels");
                    XDocument types = Load(zip, "[Content_Types].xml");

                    // stili: Word in italiano li chiama «Titolo1», «Paragrafoelenco»… si cercano per nome
                    XDocument styles = zip.GetEntry("word/styles.xml") != null ? Load(zip, "word/styles.xml") : null;
                    string h1 = StyleId(styles, "heading 1", "Heading1"), h2 = StyleId(styles, "heading 2", "Heading2"),
                           lp = StyleId(styles, "List Paragraph", "ListParagraph");
                    int numId = AddBulletNumbering(zip, rels, types);
                    var ids = new Counters(doc);
                    MaxHeightEmu = HalfPage(body);   // due annotazioni per pagina
                    if (remove != null) RemoveOld(body, remove);

                    foreach (var file in byFile)
                    {
                        List<XElement> items = body.Elements().Where(e => e.Name != W + "sectPr").ToList();
                        var paras = new List<XElement>();
                        foreach (NoteEntry e in file)
                        {
                            List<string> imgs = ChecklistNotes.Images(e);
                            var xml = new StringBuilder(Bullet(EntryText(e), lp, numId, imgs.Count > 0));
                            if (imgs.Count == 1)
                                xml.Append(Picture(imgs[0], AddImage(zip, rels, types, imgs[0]), ids.DocPr++));
                            else if (imgs.Count == 2 && e.ImagesStacked)
                            {
                                xml.Append(Picture(imgs[0], AddImage(zip, rels, types, imgs[0]), ids.DocPr++));
                                xml.Append(Picture(imgs[1], AddImage(zip, rels, types, imgs[1]), ids.DocPr++));
                            }
                            else if (imgs.Count == 2)
                            {
                                string r1 = AddImage(zip, rels, types, imgs[0]), r2 = AddImage(zip, rels, types, imgs[1]);
                                xml.Append(PicturePair(imgs[0], r1, imgs[1], r2, ids.DocPr));
                                ids.DocPr += 2;
                            }
                            paras.AddRange(Parse(xml.ToString()));
                        }
                        if (paras.Count == 0) continue;

                        int fAt = file.Key.Length == 0 ? -1 : items.FindIndex(e => FileHeading(e) == file.Key);
                        XElement anchor;
                        if (fAt >= 0) anchor = SectionEnd(items, fAt, h1);
                        else
                        {
                            XElement first;
                            if (file.Key.Length > 0)
                            {
                                first = Parse(MarkedPara(file.Key, null, "_MPf" + Hash(file.Key), ids.Bookmark++)).Single();
                                paras.Insert(0, first);
                            }
                            else first = paras[0];
                            // posizione: prima del primo file che viene dopo (ARC, MEP, URS, altri), altrimenti dopo l'ultimo
                            int rank = ChecklistNotes.FileRank(file.Key);
                            XElement before = file.Key.Length == 0 ? null : items.FirstOrDefault(e =>
                            {
                                string other = FileHeading(e);
                                return other != null && ChecklistNotes.FileRank(other) > rank;
                            });
                            int last = items.FindLastIndex(e => FileHeading(e) != null);
                            if (before != null) before.AddBeforeSelf(first);
                            else if (last >= 0) SectionEnd(items, last, h1).AddAfterSelf(first);
                            else StartPoint(body, items, first);
                            paras.RemoveAt(0);
                            anchor = first;
                        }
                        foreach (XElement p in paras) { anchor.AddAfterSelf(p); anchor = p; }
                    }

                    if (styles != null) { AddMissingStyles(styles, h1, h2, lp); Save(zip, "word/styles.xml", styles); }
                    Save(zip, "word/document.xml", doc);
                    Save(zip, "word/_rels/document.xml.rels", rels);
                    Save(zip, "[Content_Types].xml", types);
                }
                File.Copy(tmp, path, true);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        /// <summary>
        /// Versione vecchia di annotazioni da riscrivere: il paragrafo con esattamente quel testo e, subito dopo, il
        /// paragrafo della sua immagine (solo un disegno, senza testo).
        /// </summary>
        private static void RemoveOld(XElement body, List<string> texts)
        {
            foreach (string text in texts)
            {
                string want = text.Trim();
                XElement p = body.Elements(W + "p").FirstOrDefault(e => string.Concat(e.Descendants(W + "t").Select(t => (string)t)).Trim() == want);
                if (p == null) continue;
                XElement next = p.ElementsAfterSelf().FirstOrDefault();
                if (next != null && next.Name == W + "p" && next.Descendants(W + "drawing").Any() &&
                    string.Concat(next.Descendants(W + "t").Select(t => (string)t)).Trim().Length == 0) next.Remove();
                p.Remove();
            }
        }

        internal static string EntryText(NoteEntry e)
        {
            string t = e.TextWithoutMarks();   // le note nel testo («^2») sono per la checklist, non per il Word
            return e.Theme.Length > 0 ? e.Theme + " (" + t.TrimEnd(';', ' ') + ")" : t;
        }

        private static readonly System.Text.RegularExpressions.Regex RxFileTitle =
            new System.Text.RegularExpressions.Regex(@"^File [A-Za-z0-9_.\-]{1,20}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Titolo di file del paragrafo («File ARC»): dal segnalibro del plugin o dal testo; altrimenti null.</summary>
        private static string FileHeading(XElement e)
        {
            if (e.Name != W + "p") return null;
            string text = string.Concat(e.Descendants(W + "t").Select(t => (string)t)).Trim();
            if (text.Length == 0 || text.Length > 30) return null;
            if (BookmarkName(e, "_MPf") != null || RxFileTitle.IsMatch(text)) return text;
            return null;
        }

        /// <summary>Contatori per ID univoci nel documento (segnalibri, immagini).</summary>
        private sealed class Counters
        {
            public int Bookmark, DocPr;
            public Counters(XDocument doc)
            {
                Bookmark = MaxInt(doc.Descendants(W + "bookmarkStart").Select(e => (string)e.Attribute(W + "id"))) + 1;
                DocPr = MaxInt(doc.Descendants(WP + "docPr").Select(e => (string)e.Attribute("id"))) + 1;
            }
        }

        private static int MaxInt(IEnumerable<string> values)
        {
            int max = 0, v;
            foreach (string s in values) if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v > max) max = v;
            return max;
        }

        internal static string Hash(string s)
        {
            uint h = 2166136261;
            foreach (char c in s ?? "") { h ^= c; h *= 16777619; }
            return h.ToString("x8", CultureInfo.InvariantCulture);
        }

        private static string BookmarkName(XElement e, string prefix)
        {
            foreach (XElement b in e.Descendants(W + "bookmarkStart"))
            {
                string n = (string)b.Attribute(W + "name") ?? "";
                // «MPv_…»: segnalibro creato nel Word aperto quando Word non accetta i nomi nascosti («_MPv…»)
                if (n.Length > 4 && n.StartsWith("MP", StringComparison.Ordinal) && n[3] == '_') n = "_MP" + n[2] + n.Substring(4);
                if (n.StartsWith(prefix, StringComparison.Ordinal)) return n;
            }
            return null;
        }

        private static string StyleOf(XElement e)
        {
            XElement ps = e.Element(W + "pPr") != null ? e.Element(W + "pPr").Element(W + "pStyle") : null;
            return ps != null ? (string)ps.Attribute(W + "val") : null;
        }

        /// <summary>
        /// Ultimo elemento con contenuto della parte di un file che inizia all'indice «at»: si ferma al titolo di file
        /// successivo o a un titolo 1 dell'utente.
        /// </summary>
        private static XElement SectionEnd(List<XElement> items, int at, string h1)
        {
            int last = at;
            for (int i = at + 1; i < items.Count; i++)
            {
                XElement e = items[i];
                if (FileHeading(e) != null || StyleOf(e) == h1) break;
                if (HasContent(e)) last = i;
            }
            return items[last];
        }

        private static bool HasContent(XElement e)
        {
            if (e.Name == W + "tbl" || e.Name == W + "sdt") return true;
            if (e.Name != W + "p") return false;
            if (e.Descendants(W + "t").Any(t => ((string)t).Trim().Length > 0)) return true;
            if (e.Descendants(W + "drawing").Any() || e.Descendants(W + "pict").Any() || e.Descendants(W + "object").Any()) return true;
            XElement ppr = e.Element(W + "pPr");
            return ppr != null && ppr.Element(W + "sectPr") != null;     // interruzione di sezione: fa parte della struttura
        }

        private static bool HasPageBreak(XElement e)
        {
            if (e.Descendants(W + "br").Any(b => (string)b.Attribute(W + "type") == "page")) return true;
            XElement ppr = e.Element(W + "pPr");
            return ppr != null && ppr.Element(W + "pageBreakBefore") != null;
        }

        /// <summary>Prima scrittura: dalla prima pagina libera dopo l'ultimo contenuto del documento.</summary>
        private static void StartPoint(XElement body, List<XElement> items, XElement first)
        {
            int last = -1;
            for (int i = 0; i < items.Count; i++) if (HasContent(items[i])) last = i;
            if (last < 0)
            {
                if (items.Count > 0) items[0].AddBeforeSelf(first); else body.AddFirst(first);
                return;
            }
            // pagina libera già pronta (interruzione di pagina dopo l'ultimo contenuto)
            for (int i = last + 1; i < items.Count; i++)
                if (HasPageBreak(items[i]))
                {
                    if (items[i].Element(W + "pPr") != null && items[i].Element(W + "pPr").Element(W + "pageBreakBefore") != null) items[i].AddBeforeSelf(first);
                    else items[i].AddAfterSelf(first);
                    return;
                }
            XElement lastEl = items[last];
            XElement ppr = lastEl.Element(W + "pPr");
            XElement sect = ppr != null ? ppr.Element(W + "sectPr") : null;
            string type = sect != null && sect.Element(W + "type") != null ? (string)sect.Element(W + "type").Attribute(W + "val") : "nextPage";
            if (sect != null && (type == "nextPage" || type == "oddPage" || type == "evenPage")) { lastEl.AddAfterSelf(first); return; }
            XElement br = Parse("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>").Single();
            lastEl.AddAfterSelf(br);
            br.AddAfterSelf(first);
        }

        private static IEnumerable<XElement> Parse(string xml)
        {
            return XElement.Parse("<root " + NsDecl + ">" + xml + "</root>").Elements().ToList();
        }

        private static XDocument Load(ZipArchive zip, string name)
        {
            ZipArchiveEntry e = zip.GetEntry(name);
            if (e == null) throw new InvalidDataException(L.F("parte «{0}» mancante nel Word", name));
            using (Stream s = e.Open()) return XDocument.Load(s, LoadOptions.PreserveWhitespace);
        }

        private static void Save(ZipArchive zip, string name, XDocument x)
        {
            ZipArchiveEntry old = zip.GetEntry(name);
            if (old != null) old.Delete();
            ZipArchiveEntry e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (Stream s = e.Open())
            using (var w = System.Xml.XmlWriter.Create(s, new System.Xml.XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
                x.Save(w);
        }

        private static string StyleId(XDocument styles, string name, string fallback)
        {
            if (styles == null) return fallback;
            XElement st = styles.Root.Elements(W + "style").FirstOrDefault(e =>
                string.Equals((string)e.Element(W + "name")?.Attribute(W + "val"), name, StringComparison.OrdinalIgnoreCase));
            return st != null ? (string)st.Attribute(W + "styleId") : fallback;
        }

        /// <summary>Stili che il Word non ha: si aggiungono con l'aspetto del report creato dal plugin.</summary>
        private static void AddMissingStyles(XDocument styles, string h1, string h2, string lp)
        {
            XElement mine = XElement.Parse(Styles.Substring(Styles.IndexOf("<w:styles", StringComparison.Ordinal)));
            var want = new Dictionary<string, string> { { "Heading1", h1 }, { "Heading2", h2 }, { "ListParagraph", lp } };
            foreach (var kv in want)
            {
                if (styles.Root.Elements(W + "style").Any(e => (string)e.Attribute(W + "styleId") == kv.Value)) continue;
                XElement st = mine.Elements(W + "style").FirstOrDefault(e => (string)e.Attribute(W + "styleId") == kv.Key);
                if (st == null) continue;
                st = new XElement(st);
                st.SetAttributeValue(W + "styleId", kv.Value);
                XElement bo = st.Element(W + "basedOn");
                if (bo != null) bo.Remove();
                styles.Root.Add(st);
            }
        }

        /// <summary>Elenco puntato nuovo (ID mai usati nel documento): restituisce il numId.</summary>
        private static int AddBulletNumbering(ZipArchive zip, XDocument rels, XDocument types)
        {
            XDocument num;
            if (zip.GetEntry("word/numbering.xml") != null) num = Load(zip, "word/numbering.xml");
            else
            {
                num = XDocument.Parse("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:numbering xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"/>");
                string rid = NewRelId(rels);
                rels.Root.Add(new XElement(PR + "Relationship", new XAttribute("Id", rid),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering"), new XAttribute("Target", "numbering.xml")));
                types.Root.Add(new XElement(CT + "Override", new XAttribute("PartName", "/word/numbering.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml")));
            }
            int absId = MaxInt(num.Root.Elements(W + "abstractNum").Select(e => (string)e.Attribute(W + "abstractNumId"))) + 1;
            int numId = MaxInt(num.Root.Elements(W + "num").Select(e => (string)e.Attribute(W + "numId"))) + 1;
            XElement mine = XElement.Parse(Numbering.Substring(Numbering.IndexOf("<w:numbering", StringComparison.Ordinal)));
            XElement abs = new XElement(mine.Element(W + "abstractNum"));
            abs.SetAttributeValue(W + "abstractNumId", absId);
            XElement n = new XElement(W + "num", new XAttribute(W + "numId", numId), new XElement(W + "abstractNumId", new XAttribute(W + "val", absId)));
            XElement lastAbs = num.Root.Elements(W + "abstractNum").LastOrDefault();
            if (lastAbs != null) lastAbs.AddAfterSelf(abs); else num.Root.AddFirst(abs);
            XElement lastNum = num.Root.Elements(W + "num").LastOrDefault();
            if (lastNum != null) lastNum.AddAfterSelf(n); else abs.AddAfterSelf(n);
            Save(zip, "word/numbering.xml", num);
            return numId;
        }

        private static string NewRelId(XDocument rels)
        {
            var used = new HashSet<string>(rels.Root.Elements(PR + "Relationship").Select(e => (string)e.Attribute("Id")));
            int i = 1;
            while (used.Contains("rIdMP" + i)) i++;
            return "rIdMP" + i;
        }

        private static string AddImage(ZipArchive zip, XDocument rels, XDocument types, string file)
        {
            int i = 1;
            while (zip.GetEntry("word/media/modelproof" + i + ".png") != null) i++;
            string name = "media/modelproof" + i + ".png";
            ZipArchiveEntry ze = zip.CreateEntry("word/" + name, CompressionLevel.NoCompression);
            using (Stream s = ze.Open())
            using (FileStream src = File.OpenRead(file)) src.CopyTo(s);
            string rid = NewRelId(rels);
            rels.Root.Add(new XElement(PR + "Relationship", new XAttribute("Id", rid),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"), new XAttribute("Target", name)));
            if (!types.Root.Elements(CT + "Default").Any(e => string.Equals((string)e.Attribute("Extension"), "png", StringComparison.OrdinalIgnoreCase)))
                types.Root.AddFirst(new XElement(CT + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")));
            return rid;
        }

        private const string Styles =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:cs=\"Calibri\"/><w:sz w:val=\"20\"/><w:lang w:val=\"it-IT\"/></w:rPr></w:rPrDefault>" +
            "<w:pPrDefault><w:pPr><w:spacing w:after=\"80\" w:line=\"259\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
            "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/>" +
            "<w:pPr><w:keepNext/><w:spacing w:before=\"360\" w:after=\"120\"/><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"26\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"Heading2\"><w:name w:val=\"heading 2\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/>" +
            "<w:pPr><w:keepNext/><w:spacing w:before=\"240\" w:after=\"80\"/><w:outlineLvl w:val=\"1\"/></w:pPr><w:rPr><w:sz w:val=\"22\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"ListParagraph\"><w:name w:val=\"List Paragraph\"/><w:basedOn w:val=\"Normal\"/>" +
            "<w:pPr><w:keepNext/><w:ind w:left=\"720\"/></w:pPr></w:style></w:styles>";

        private const string Numbering =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:numbering xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:abstractNum w:abstractNumId=\"0\"><w:multiLevelType w:val=\"hybridMultilevel\"/><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/>" +
            "<w:lvlText w:val=\"•\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:ind w:left=\"720\" w:hanging=\"360\"/></w:pPr></w:lvl></w:abstractNum>" +
            "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num></w:numbering>";
    }
}

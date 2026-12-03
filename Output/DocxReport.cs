using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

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
        private const long MaxHeightEmu = 7560000;   // circa 21 cm

        private static string X(string s) { return SecurityElement.Escape(s ?? "") ?? ""; }

        public static void Write(string path, IEnumerable<IGrouping<string, NoteEntry>> byVoce, Func<string, string> voceTitle)
        {
            var body = new StringBuilder();
            var images = new List<string>();
            int docPr = 1;
            foreach (var voce in byVoce)
            {
                body.Append(Para(voceTitle(voce.Key), "Heading1"));
                foreach (var file in voce.GroupBy(e => e.File).OrderBy(g => g.Min(e => e.Order)))
                {
                    if (file.Key.Length > 0) body.Append(Para(file.Key, "Heading2"));
                    foreach (NoteEntry e in file.OrderBy(x => x.Order))
                    {
                        string text = e.Theme.Length > 0 ? e.Theme + " (" + e.Text.TrimEnd(';', ' ') + ")" : e.Text;
                        body.Append(Bullet(text));
                        if (e.Image.Length > 0 && File.Exists(e.Image))
                        {
                            images.Add(e.Image);
                            body.Append(Picture(e.Image, "rIdImg" + images.Count, docPr++));
                        }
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

        private static string Bullet(string text)
        {
            return "<w:p><w:pPr><w:pStyle w:val=\"ListParagraph\"/><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr><w:spacing w:before=\"240\" w:after=\"120\"/></w:pPr>" + Run(text) + "</w:p>";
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
            return "<w:p><w:pPr><w:keepLines/><w:spacing w:after=\"120\"/></w:pPr><w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">" +
                "<wp:extent cx=\"" + cx + "\" cy=\"" + cy + "\"/><wp:docPr id=\"" + id + "\" name=\"" + name + "\"/>" +
                "<wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr>" +
                "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic>" +
                "<pic:nvPicPr><pic:cNvPr id=\"" + id + "\" name=\"" + name + "\"/><pic:cNvPicPr/></pic:nvPicPr>" +
                "<pic:blipFill><a:blip r:embed=\"" + rid + "\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
                "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"" + cx + "\" cy=\"" + cy + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
                "</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>";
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

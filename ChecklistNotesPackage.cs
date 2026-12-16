using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ModelProof
{
    /// <summary>
    /// Annotazioni di una checklist in un file solo («.mpnotes», uno zip): annotazioni, note, colori e immagini, per
    /// portarle su un altro PC. Una copia si tiene da sola accanto all'Excel («nome.mpnotes»): copiando la cartella del
    /// progetto le annotazioni vanno dietro.
    /// Dentro: «notes.json» (con le immagini come «immagini/nome» e senza i percorsi di questo PC), «info.txt» (data e
    /// impronta del contenuto) e la cartella «immagini».
    /// </summary>
    internal sealed partial class ChecklistNotes
    {
        public const string PackageExtension = ".mpnotes";

        /// <summary>Copia automatica accanto all'Excel: «cartella\nome.mpnotes».</summary>
        public static string SidecarPath(string checklist)
        {
            if (string.IsNullOrEmpty(checklist)) return "";
            return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(checklist) ?? "",
                System.IO.Path.GetFileNameWithoutExtension(checklist) + PackageExtension);
        }

        /// <summary>Copia automatica: nella cartella scelta (se c'è su questo PC), altrimenti accanto all'Excel.</summary>
        public string SidecarFile()
        {
            if (!string.IsNullOrEmpty(SidecarDir) && Directory.Exists(SidecarDir) && !string.IsNullOrEmpty(ChecklistPath))
                return System.IO.Path.Combine(SidecarDir, System.IO.Path.GetFileNameWithoutExtension(ChecklistPath) + PackageExtension);
            return SidecarPath(ChecklistPath);
        }

        /// <summary>Contenuto da mettere nel pacchetto: copia senza i percorsi di questo PC, immagini come «immagini/nome».</summary>
        private string PortableJson(Dictionary<string, string> images)
        {
            ChecklistNotes c = FromSnapshot(Snapshot(), "");
            c.ChecklistPath = "";
            c.WordTarget = System.IO.Path.GetFileName(c.WordTarget ?? "");   // solo il nome: si cerca accanto all'Excel
            c.WordPath = System.IO.Path.GetFileName(c.WordPath ?? "");
            c.BackupDir = "";
            c.SidecarDir = "";
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (images == null) images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<string, string> portable = src =>
            {
                if (string.IsNullOrEmpty(src)) return "";
                string name;
                if (images.TryGetValue(src, out name)) return name;
                if (!File.Exists(src)) return "";
                string file = System.IO.Path.GetFileName(src);
                string stem = System.IO.Path.GetFileNameWithoutExtension(file), ext = System.IO.Path.GetExtension(file);
                for (int k = 2; used.Contains(file); k++) file = stem + "_" + k + ext;
                used.Add(file);
                name = "immagini/" + file;
                images[src] = name;
                return name;
            };
            foreach (NoteEntry e in c.Entries)
            {
                e.Image = portable(e.Image);
                e.Image2 = portable(e.Image2);
            }
            using (var ms = new MemoryStream())
            {
                new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(ChecklistNotes)).WriteObject(ms, c);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static string Hash(string text)
        {
            using (var sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
        }

        /// <summary>Data e impronta scritte nel pacchetto (impronta vuota se il file non si legge).</summary>
        public static void PackageInfo(string package, out DateTime savedUtc, out string hash)
        {
            savedUtc = DateTime.MinValue;
            hash = "";
            using (FileStream fs = File.OpenRead(package))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                ZipArchiveEntry info = zip.GetEntry("info.txt");
                if (info == null) return;
                using (var r = new StreamReader(info.Open(), Encoding.UTF8))
                    foreach (string line in r.ReadToEnd().Split('\n'))
                    {
                        string l = line.Trim();
                        long t;
                        if (l.StartsWith("saved=", StringComparison.Ordinal) && long.TryParse(l.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out t))
                            savedUtc = new DateTime(t, DateTimeKind.Utc);
                        else if (l.StartsWith("hash=", StringComparison.Ordinal)) hash = l.Substring(5);
                    }
            }
        }

        /// <summary>Impronta del contenuto di queste annotazioni (uguale su ogni PC se le annotazioni sono le stesse).</summary>
        public string ContentHash()
        {
            return Hash(PortableJson(null));
        }

        /// <summary>Scrive il pacchetto (prima in un file temporaneo, poi al posto di quello vecchio).</summary>
        public void ExportPackage(string package)
        {
            var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string json = PortableJson(images);
            string tmp = package + ".tmp";
            using (FileStream fs = File.Create(tmp))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                ZipArchiveEntry j = zip.CreateEntry("notes.json", CompressionLevel.Optimal);
                using (var w = new StreamWriter(j.Open(), new UTF8Encoding(false))) w.Write(json);
                ZipArchiveEntry i = zip.CreateEntry("info.txt", CompressionLevel.Optimal);
                using (var w = new StreamWriter(i.Open(), new UTF8Encoding(false)))
                    w.Write("saved=" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + "\nhash=" + Hash(json) +
                        "\nchecklist=" + System.IO.Path.GetFileName(ChecklistPath ?? "") + "\n");
                foreach (var kv in images)
                {
                    ZipArchiveEntry im = zip.CreateEntry(kv.Value, CompressionLevel.NoCompression);   // png/jpg: già compresse
                    using (Stream o = im.Open())
                    using (FileStream src = File.OpenRead(kv.Key)) src.CopyTo(o);
                }
            }
            if (File.Exists(package)) File.Replace(tmp, package, null, true);
            else File.Move(tmp, package);
        }

        /// <summary>
        /// Copia accanto all'Excel aggiornata (solo se il contenuto è cambiato). Errori nel log: non deve mai fermare il lavoro.
        /// </summary>
        public void UpdateSidecar()
        {
            try
            {
                string p = SidecarFile();
                if (p.Length == 0 || !Directory.Exists(System.IO.Path.GetDirectoryName(p))) return;
                if (Entries.Count == 0 && !File.Exists(p)) return;
                if (File.Exists(p))
                {
                    DateTime t; string h;
                    try { PackageInfo(p, out t, out h); } catch (Exception) { h = ""; }
                    if (h.Length > 0 && h == ContentHash()) return;
                }
                ExportPackage(p);
            }
            catch (Exception ex) { Log.Error("Copia delle annotazioni accanto all'Excel", ex); }
        }

        /// <summary>
        /// Legge un pacchetto per questa checklist: immagini copiate nella cartella delle immagini del plugin, Word
        /// cercato accanto all'Excel. Non salva niente.
        /// </summary>
        public static ChecklistNotes ReadPackage(string package, string checklist)
        {
            string json;
            ChecklistNotes n;
            Directory.CreateDirectory(ImageFolder);
            using (FileStream fs = File.OpenRead(package))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                ZipArchiveEntry j = zip.GetEntry("notes.json");
                if (j == null) throw new InvalidDataException(L.T("Il file non contiene annotazioni di ModelProof."));
                using (var r = new StreamReader(j.Open(), Encoding.UTF8)) json = r.ReadToEnd();
                n = FromSnapshot(json, checklist);
                var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Func<string, string> local = inZip =>
                {
                    if (string.IsNullOrEmpty(inZip)) return "";
                    string dest;
                    if (copied.TryGetValue(inZip, out dest)) return dest;
                    ZipArchiveEntry img = zip.GetEntry(inZip);
                    if (img == null) return "";
                    string file = System.IO.Path.GetFileName(inZip);
                    dest = System.IO.Path.Combine(ImageFolder, file);
                    // stesso nome: se è la stessa immagine si riusa, altrimenti un nome nuovo
                    if (File.Exists(dest) && new FileInfo(dest).Length != img.Length)
                    {
                        string stem = System.IO.Path.GetFileNameWithoutExtension(file), ext = System.IO.Path.GetExtension(file);
                        for (int k = 2; File.Exists(dest); k++) dest = System.IO.Path.Combine(ImageFolder, stem + "_" + k + ext);
                    }
                    if (!File.Exists(dest))
                        using (Stream src = img.Open())
                        using (FileStream o = File.Create(dest)) src.CopyTo(o);
                    copied[inZip] = dest;
                    return dest;
                };
                foreach (NoteEntry e in n.Entries)
                {
                    e.Image = local(e.Image);
                    e.Image2 = local(e.Image2);
                }
            }
            string dir = System.IO.Path.GetDirectoryName(checklist) ?? "";
            Func<string, string> near = name => string.IsNullOrEmpty(name) ? "" : System.IO.Path.Combine(dir, System.IO.Path.GetFileName(name));
            n.WordTarget = n.WordTarget.Length > 0 && File.Exists(near(n.WordTarget)) ? near(n.WordTarget) : "";
            n.WordPath = n.WordPath.Length > 0 && File.Exists(near(n.WordPath)) ? near(n.WordPath) : "";
            n.BackupDir = "";
            n.SidecarDir = "";
            n.ChecklistPath = checklist ?? "";
            return n;
        }

        /// <summary>Chiave di un'annotazione per riconoscerla tra due copie (voce, file, tema, testo).</summary>
        private static string EntryKey(NoteEntry e)
        {
            return (e.Voce ?? "") + "\t" + (e.File ?? "") + "\t" + (e.Theme ?? "") + "\t" + NoteEntry.RxMark.Replace(e.Text ?? "", "$1").Trim();
        }

        /// <summary>Aggiunge le annotazioni (e le note numerate) di «other» che qui mancano. Quante aggiunte.</summary>
        public int MergeFrom(ChecklistNotes other)
        {
            var have = new HashSet<string>(Entries.Select(EntryKey));
            int added = 0;
            foreach (NoteEntry e in other.Entries.OrderBy(x => x.Order))
            {
                if (!have.Add(EntryKey(e))) continue;
                e.Order = NextOrder++;
                e.Written = false;   // da scrivere nell'Excel di qui
                e.OldText = "";
                Entries.Add(e);
                added++;
            }
            foreach (FootNote f in other.Notes)
                if (!Notes.Any(x => x.Number == f.Number)) Notes.Add(f);
            return added;
        }
    }
}

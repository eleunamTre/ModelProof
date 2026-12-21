using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace ModelProof
{
    /// <summary>Annotazione per una voce della checklist: elementi (con ID) o frase libera, sotto un tema o da sola.</summary>
    [DataContract]
    internal sealed class NoteEntry
    {
        [DataMember] public string Voce = "";       // es. 8.6
        [DataMember] public string File = "";       // etichetta del file, es. «File ARC»; vuota = vale per la voce
        [DataMember] public string Theme = "";      // es. «Elementi non correttamente raccordati»; vuoto = frase singola
        [DataMember] public string Text = "";       // es. «muri ID: 440944,1636122» (modificabile)
        [DataMember] public int Note;               // numero della nota (colonna N) del tema; 0 = nessuna
        [DataMember] public bool Uncolor;
        [DataMember] public bool Hand;              // acquisita dal testo scritto a mano: il testo sta nella parte dell'utente           // colore tolto nel plugin: alla prossima scrittura torna normale nell'Excel
        [DataMember] public bool Written;           // già scritta nella checklist
        [DataMember] public long Order;
        [DataMember] public bool ToWord;            // va anche nel report Word
        [DataMember] public string Image = "";      // immagine della vista di Revit al momento dell'annotazione
        [DataMember] public string Image2 = "";     // seconda immagine, affiancata alla prima nel Word
        [DataMember] public bool ImagesStacked;     // le due immagini una sotto l'altra invece che affiancate
        [DataMember] public bool InWord;            // già scritta nel Word scelto dall'utente
        [DataMember] public string OldText = "";    // testo com'era nell'Excel prima di una modifica (si corregge lì, al suo posto)
        [DataMember] public string Color = "";      // colore del testo nell'Excel («RRGGBB», es. rosso = provvisoria); vuoto = normale
        [DataMember] public string WordText = "";   // testo com'è stato inserito nel Word (per ritrovarlo e sostituirlo)
        [DataMember] public bool ReplaceInWord;     // alla prossima scrittura: togli dal Word la versione vecchia e rimettila

        /// <summary>Note messe dall'utente dentro il testo («^2» = nota 2 in apice in quel punto).</summary>
        public static readonly System.Text.RegularExpressions.Regex RxMark = new System.Text.RegularExpressions.Regex(@"\^(\d{1,2})");

        /// <summary>Tutte le note dell'annotazione: quella in fondo («Nota») e quelle messe nel testo.</summary>
        public IEnumerable<int> AllNotes()
        {
            if (Note > 0) yield return Note;
            foreach (System.Text.RegularExpressions.Match m in RxMark.Matches(Text ?? ""))
            {
                int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (n > 0) yield return n;
            }
        }

        /// <summary>Testo senza i segni delle note («^2»), per il Word.</summary>
        public string TextWithoutMarks() { return RxMark.Replace(Text ?? "", ""); }
    }

    /// <summary>Tema salvato dall'utente per una voce (con il numero della nota), valido per tutte le checklist.</summary>
    [DataContract]
    internal sealed class SavedTheme
    {
        [DataMember] public string Voce = "";
        [DataMember] public string Theme = "";
        [DataMember] public int Note;
    }

    [DataContract]
    internal sealed class FootNote
    {
        [DataMember] public int Number;
        [DataMember] public string Text = "";
        [DataMember] public string Voce = "";   // vuoto = per tutte le voci; altrimenti testo solo per quella voce (es. un rimando)
    }

    [DataContract]
    internal sealed class GeneratedCell
    {
        [DataMember] public string Key = "";        // «8.6|M»
        [DataMember] public string Text = "";       // testo aggiunto dal plugin l'ultima volta
    }

    [DataContract]
    internal sealed class VoceOutcome
    {
        [DataMember] public string Voce = "";
        [DataMember] public string Esito = "";      // SI, NO, PARZIALE, NA
    }

    /// <summary>
    /// Annotazioni di una checklist (un file Excel), salvate in %LOCALAPPDATA%\ModelProof\checklist: restano finché non
    /// si cancellano, così ci si lavora in più giorni e si riscrive la checklist quando si vuole.
    /// </summary>
    [DataContract]
    internal sealed partial class ChecklistNotes
    {
        [DataMember] public string ChecklistPath = "";
        [DataMember] public List<NoteEntry> Entries = new List<NoteEntry>();
        [DataMember] public List<FootNote> Notes = new List<FootNote>();
        [DataMember] public List<GeneratedCell> Generated = new List<GeneratedCell>();
        [DataMember] public List<VoceOutcome> Outcomes = new List<VoceOutcome>();
        [DataMember] public long NextOrder = 1;
        [DataMember] public string WordPath = "";       // ultimo report Word scritto
        // quando è stato scritto il Word (per non sovrascrivere un Word modificato a mano). Si salva come numero: la data
        // vuota (mai scritto) con il fuso orario italiano faceva fallire il salvataggio di tutte le annotazioni.
        [DataMember] public long WordWrittenTicks;
        // quando il plugin ha scritto l'ultima volta nell'Excel (per riconoscere le modifiche fatte a mano dopo)
        [DataMember] public long ExcelWrittenTicks;
        // annotazioni scritte che mancano nell'Excel perché tolte dall'utente («voce\ttesto»): non si richiede più
        [DataMember] public List<string> LeftOut = new List<string>();

        /// <summary>Annotazione tolta dall'Excel e tenuta nel plugin con «Lasciale»: non si riscrive.</summary>
        public bool IsLeftOut(NoteEntry e)
        {
            return e != null && LeftOut != null && LeftOut.Contains(e.Voce + "\t" + NoteEntry.RxMark.Replace((e.Text ?? "").TrimEnd(';', ' '), "$1"));
        }
        // pezzi scritti a mano che l'utente ha deciso di lasciare a mano («voce\ttesto»): non si propongono più da soli
        [DataMember] public List<string> HandIgnored = new List<string>();
        public DateTime ExcelWritten
        {
            get { return ExcelWrittenTicks > 0 ? new DateTime(ExcelWrittenTicks) : DateTime.MinValue; }
            set { ExcelWrittenTicks = value.Ticks; }
        }
        public DateTime WordWritten
        {
            get { return WordWrittenTicks > 0 ? new DateTime(WordWrittenTicks) : DateTime.MinValue; }
            set { WordWrittenTicks = value.Ticks; }
        }
        [DataMember] public string WordTarget = "";     // Word scelto dall'utente in cui aggiungere le annotazioni
        [DataMember] public string BackupDir = "";      // cartella delle copie di sicurezza (vuota = quella del plugin)
        [DataMember] public string SidecarDir = "";     // cartella della copia automatica delle annotazioni (vuota = quella della checklist)
        [DataMember] public List<string> Replace = new List<string>();   // voci il cui contenuto si sostituisce alla prossima scrittura

        /// <summary>Testi già scritti che vanno tolti dalla cella della loro voce («voce\ttesto»): annotazioni spostate o eliminate.</summary>
        [DataMember] public List<string> Removed = new List<string>();

        /// <summary>Annotazione già scritta che lascia la sua voce: alla prossima scrittura il suo testo si toglie da lì.</summary>
        public void ForgetWritten(NoteEntry e)
        {
            if (Removed == null) Removed = new List<string>();
            string t = e.Written ? (string.IsNullOrEmpty(e.OldText) ? e.Text : e.OldText) : e.OldText;
            if (!string.IsNullOrEmpty(t)) Removed.Add(e.Voce + "\t" + t);
        }

        /// <summary>Sposta un'annotazione in un'altra voce (in fondo); l'immagine va con lei; nella voce di prima si toglie.</summary>
        public void MoveToVoce(NoteEntry e, string voce)
        {
            if (e == null || string.IsNullOrEmpty(voce) || e.Voce == voce) return;
            ForgetWritten(e);
            e.Voce = voce;
            e.Order = NextOrder++;
            e.OldText = "";
            e.Written = false;
            e.Hand = false;   // nella voce nuova la scrive il plugin
        }

        public bool IsReplace(string voce) { return Replace != null && Replace.Contains(voce); }

        public void SetReplace(string voce, bool on)
        {
            if (Replace == null) Replace = new List<string>();
            Replace.Remove(voce);
            if (on) Replace.Add(voce);
        }

        /// <summary>Cambia il Word in cui scrivere: le annotazioni «Invia al Word» andranno tutte nel nuovo file.</summary>
        public void SetWordTarget(string path)
        {
            path = path ?? "";
            if (string.Equals(path, WordTarget, StringComparison.OrdinalIgnoreCase)) return;
            WordTarget = path;
            foreach (NoteEntry e in Entries) e.InWord = false;
        }

        public static string ImageFolder { get { return System.IO.Path.Combine(Log.Folder, "checklist", "immagini"); } }

        /// <summary>
        /// Report Word con le annotazioni «Invia al Word»: accanto alla checklist («…_Report.docx»). Se quello scritto la
        /// volta prima è stato modificato a mano dopo, non si tocca e se ne crea uno nuovo con data e ora.
        /// </summary>
        /// <summary>L'ultima WriteWord ha scritto nel Word aperto (da salvare in Word).</summary>
        public bool WordWasOpen;
        public bool WordOpened;   // ultima scrittura: Word era chiuso e il plugin l'ha aperto
        /// <summary>Copia del Word fatta prima dell'ultima scrittura.</summary>
        public string WordBackup;

        /// <summary>
        /// Annotazioni per il Word raggruppate per file (ARC, MEP, URS, altri), ognuno con le sue annotazioni in ordine
        /// di checklist (voce, poi ordine di inserimento): come nei report dell'utente.
        /// </summary>
        internal static List<IGrouping<string, NoteEntry>> ByFile(IEnumerable<NoteEntry> entries, List<ChecklistItem> items)
        {
            var voci = items.Select(i => i.Id).ToList();
            Func<string, int> pos = v => { int i = voci.IndexOf(v); return i < 0 ? int.MaxValue : i; };
            return entries.OrderBy(e => pos(e.Voce)).ThenBy(e => e.Order)
                .GroupBy(e => e.File ?? "")
                .OrderBy(g => FileRank(g.Key)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Questa volta nel Word solo le annotazioni con l'immagine (le altre aspettano la loro).</summary>
        public bool SkipWithoutImage;

        public static bool HasImage(NoteEntry e) { return !string.IsNullOrEmpty(e.Image) && File.Exists(e.Image); }

        /// <summary>Immagini dell'annotazione che esistono (la prima, poi la seconda affiancata).</summary>
        public static List<string> Images(NoteEntry e)
        {
            var list = new List<string>();
            if (!string.IsNullOrEmpty(e.Image) && File.Exists(e.Image)) list.Add(e.Image);
            if (!string.IsNullOrEmpty(e.Image2) && File.Exists(e.Image2)) list.Add(e.Image2);
            return list;
        }

        /// <summary>Annotazioni che alla prossima scrittura andrebbero nel Word senza immagine.</summary>
        public List<NoteEntry> ForWordWithoutImage()
        {
            return Entries.Where(e => e.ToWord && !e.InWord && !HasImage(e)).ToList();
        }

        public string WriteWord(List<ChecklistItem> items)
        {
            WordWasOpen = false;
            WordOpened = false;
            if (WordTarget.Length > 0)
            {
                if (!File.Exists(WordTarget)) throw new FileNotFoundException(L.F("Word non trovato: {0}", WordTarget));
                var news = Entries.Where(e => e.ToWord && !e.InWord && (!SkipWithoutImage || HasImage(e))).ToList();
                if (news.Count == 0) return null;
                var byFile = ByFile(news, items);
                // copia del Word com'è salvato, poi: aperto in Word → nel documento aperto (e si salva); altrimenti nel file
                WordBackup = ChecklistXlsx.BackupFile(WordTarget, BackupDir);
                // annotazioni da riscrivere nel Word: la versione vecchia (testo e immagine sotto) si toglie prima
                var remove = news.Where(e => e.ReplaceInWord && !string.IsNullOrEmpty(e.WordText)).Select(e => e.WordText).Distinct().ToList();
                object doc = WordLive.Document(WordTarget);
                WordWasOpen = doc != null;
                // Word chiuso: si apre il documento in Word e si scrive lì (resta aperto); senza Word, nel file
                if (doc == null) { doc = WordLive.Open(WordTarget); WordOpened = doc != null; }
                else WordOpened = false;
                if (doc != null) WordLive.InsertOrdered(doc, byFile, remove);
                else DocxReport.Insert(WordTarget, byFile, remove);
                foreach (NoteEntry e in news) { e.InWord = true; e.ReplaceInWord = false; e.WordText = DocxReport.EntryText(e); }
                return WordTarget;
            }
            var entries = Entries.Where(e => e.ToWord && (!SkipWithoutImage || HasImage(e))).ToList();
            if (entries.Count == 0) return null;
            string dir = System.IO.Path.GetDirectoryName(ChecklistPath) ?? "";
            string path = System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(ChecklistPath) + "_Report.docx");
            if (File.Exists(path) && (WordPath != path || File.GetLastWriteTime(path) > WordWritten.AddSeconds(5)))
                path = System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(ChecklistPath) + "_Report_" +
                    DateTime.Now.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture) + ".docx");
            DocxReport.Write(path, ByFile(entries, items));
            WordPath = path;
            WordWritten = File.GetLastWriteTime(path);
            return path;
        }

        private static string PathFor(string checklist)
        {
            string key = checklist ?? "";
            string name = System.IO.Path.GetFileNameWithoutExtension(key);
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            uint h = 2166136261;
            foreach (char c in key.ToLowerInvariant()) { h ^= c; h *= 16777619; }
            return System.IO.Path.Combine(Log.Folder, "checklist", name + "_" + h.ToString("x8") + ".json");
        }

        // ------------------------------------------------------------------ riscrittura e gestione dei dati salvati

        /// <summary>
        /// Riscrivere una voce (colonne «M» commenti, «N» note): alla prossima scrittura il testo di tutte le sue
        /// annotazioni si aggiunge di nuovo alla cella, dopo quello che c'è (es. Excel nuovo o cella svuotata).
        /// Il plugin dimentica il testo che aveva scritto lì e tratta la cella come testo dell'utente.
        /// </summary>
        public void Rewrite(string voce, params string[] cols)
        {
            foreach (string c in cols) SetGenerated(voce + "|" + c, "");
            foreach (NoteEntry e in Entries.Where(x => x.Voce == voce)) e.Written = false;
        }

        public void RewriteAll()
        {
            foreach (string v in Entries.Select(e => e.Voce).Distinct().ToList()) Rewrite(v, "M", "N");
        }

        /// <summary>
        /// Toglie dal plugin le annotazioni già scritte nell'Excel (restano nel file). Le celle delle voci toccate
        /// diventano «testo dell'utente», così la prossima scrittura non toglie dall'Excel quello che non c'è più qui.
        /// Salva e cancella le immagini non più usate. Restituisce quante annotazioni ha tolto.
        /// </summary>
        public int RemoveWritten()
        {
            var gone = Entries.Where(e => e.Written && (!e.ToWord || e.InWord || WordTarget.Length == 0)).ToList();
            foreach (string v in gone.Select(e => e.Voce).Distinct()) { SetGenerated(v + "|M", ""); SetGenerated(v + "|N", ""); }
            foreach (NoteEntry e in gone) Entries.Remove(e);
            Save();
            DeleteImages(gone.Select(e => e.Image).Concat(gone.Select(e => e.Image2)));   // dopo il salvataggio: le immagini tolte non risultano più usate
            return gone.Count;
        }

        /// <summary>
        /// Toglie le immagini (le annotazioni restano). Quelle già nel Word ci restano; le annotazioni non ancora
        /// mandate al Word ci andranno senza immagine. Salva e cancella i file non più usati. Restituisce quante.
        /// </summary>
        public int RemoveImages()
        {
            var imgs = Entries.Select(e => e.Image).Concat(Entries.Select(e => e.Image2)).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            foreach (NoteEntry e in Entries) { e.Image = ""; e.Image2 = ""; }
            Save();
            DeleteImages(imgs);
            return imgs.Count;
        }

        /// <summary>Annotazioni che devono ancora andare nel Word con la loro immagine (per avvisare prima di toglierle).</summary>
        public int ImagesNotInWord()
        {
            return Entries.Count(e => e.ToWord && !e.InWord && !string.IsNullOrEmpty(e.Image) && (WordTarget.Length > 0 || !e.Written));
        }

        /// <summary>Checklist di cui il plugin tiene dati (per la finestra di gestione).</summary>
        internal sealed class SavedInfo
        {
            public string NotesFile = "", ChecklistPath = "";
            public bool FileExists;
            public int Entries, Written, Images;
            public long ImageBytes;
            public DateTime Modified;
        }

        private static string NotesFolder { get { return System.IO.Path.Combine(Log.Folder, "checklist"); } }

        public static List<SavedInfo> AllSaved()
        {
            var list = new List<SavedInfo>();
            if (!Directory.Exists(NotesFolder)) return list;
            foreach (string f in Directory.GetFiles(NotesFolder, "*.json"))
            {
                if (string.Equals(f, LibraryPath, StringComparison.OrdinalIgnoreCase) || string.Equals(f, ThemesPath, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    ChecklistNotes c;
                    using (FileStream fs = File.OpenRead(f))
                        c = (ChecklistNotes)new DataContractJsonSerializer(typeof(ChecklistNotes)).ReadObject(fs);
                    if (c == null) continue;
                    var info = new SavedInfo { NotesFile = f, ChecklistPath = c.ChecklistPath ?? "", Modified = File.GetLastWriteTime(f) };
                    info.FileExists = info.ChecklistPath.Length > 0 && File.Exists(info.ChecklistPath);
                    var entries = c.Entries ?? new List<NoteEntry>();
                    info.Entries = entries.Count;
                    info.Written = entries.Count(e => e.Written);
                    foreach (string img in entries.Select(e => e.Image).Concat(entries.Select(e => e.Image2)).Where(x => !string.IsNullOrEmpty(x)).Distinct())
                        if (File.Exists(img)) { info.Images++; info.ImageBytes += new FileInfo(img).Length; }
                    list.Add(info);
                }
                catch (Exception ex) { Log.Error("Gestione annotazioni", ex); }
            }
            return list.OrderByDescending(i => i.Modified).ToList();
        }

        /// <summary>Elimina tutti i dati del plugin di quella checklist (annotazioni, copia .bak, immagini). L'Excel non si tocca.</summary>
        public static void DeleteSaved(SavedInfo info)
        {
            var imgs = new List<string>();
            try
            {
                using (FileStream fs = File.OpenRead(info.NotesFile))
                {
                    var c = (ChecklistNotes)new DataContractJsonSerializer(typeof(ChecklistNotes)).ReadObject(fs);
                    if (c != null && c.Entries != null) { imgs.AddRange(c.Entries.Select(e => e.Image)); imgs.AddRange(c.Entries.Select(e => e.Image2)); }
                }
            }
            catch { }
            foreach (string f in new[] { info.NotesFile, info.NotesFile + ".bak", info.NotesFile + ".tmp" })
                try { if (File.Exists(f)) File.Delete(f); } catch (Exception ex) { Log.Error("Gestione annotazioni", ex); }
            DeleteImages(imgs);
            Log.Write("Gestione annotazioni", "eliminati i dati di " + info.ChecklistPath);
        }

        /// <summary>Cancella le immagini non più usate da nessuna checklist.</summary>
        private static void DeleteImages(IEnumerable<string> images)
        {
            var candidates = images.Where(x => !string.IsNullOrEmpty(x) && File.Exists(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (candidates.Count == 0) return;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in Directory.Exists(NotesFolder) ? Directory.GetFiles(NotesFolder, "*.json") : new string[0])
                try
                {
                    using (FileStream fs = File.OpenRead(f))
                    {
                        var c = (ChecklistNotes)new DataContractJsonSerializer(typeof(ChecklistNotes)).ReadObject(fs);
                        if (c != null && c.Entries != null)
                            foreach (NoteEntry e in c.Entries)
                            {
                                if (!string.IsNullOrEmpty(e.Image)) used.Add(e.Image);
                                if (!string.IsNullOrEmpty(e.Image2)) used.Add(e.Image2);
                            }
                    }
                }
                catch { }
            foreach (string img in candidates)
                if (!used.Contains(img)) try { File.Delete(img); } catch { }
        }

        /// <summary>La checklist ha già annotazioni salvate dal plugin (per quel percorso).</summary>
        /// <summary>Ultimo salvataggio delle annotazioni di questa checklist su questo PC (MinValue se non ce ne sono).</summary>
        public static DateTime SavedUtc(string checklist)
        {
            string p = PathFor(checklist);
            return File.Exists(p) ? File.GetLastWriteTimeUtc(p) : DateTime.MinValue;
        }

        public static bool HasSaved(string checklist)
        {
            string p = PathFor(checklist);
            return File.Exists(p) || File.Exists(p + ".bak");
        }

        /// <summary>Annotazioni salvate di un'altra checklist con lo stesso nome (file spostato o copiato).</summary>
        internal sealed class Candidate
        {
            public string NotesFile = "", OldPath = "";
            public int Entries;
            public DateTime Modified;
        }

        /// <summary>
        /// Annotazioni di checklist con lo stesso nome di file ma in un altro percorso, la più recente prima. Non si
        /// riprendono da sole: due progetti possono avere checklist con lo stesso nome, quindi decide l'utente.
        /// </summary>
        public static List<Candidate> SameName(string checklist)
        {
            var list = new List<Candidate>();
            try
            {
                string mine = PathFor(checklist);
                string dir = System.IO.Path.GetDirectoryName(mine);
                if (!Directory.Exists(dir)) return list;
                string stem = System.IO.Path.GetFileNameWithoutExtension(mine);
                string prefix = stem.Substring(0, stem.Length - 8);   // «nome_» (senza il codice del percorso)
                foreach (string f in Directory.GetFiles(dir, "*.json"))
                {
                    string n = System.IO.Path.GetFileNameWithoutExtension(f);
                    if (string.Equals(f, mine, StringComparison.OrdinalIgnoreCase) || n.Length != stem.Length ||
                        !n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        ChecklistNotes c;
                        using (FileStream fs = File.OpenRead(f))
                            c = (ChecklistNotes)new DataContractJsonSerializer(typeof(ChecklistNotes)).ReadObject(fs);
                        if (c == null || c.Entries == null || c.Entries.Count == 0) continue;
                        if (string.Equals(System.IO.Path.GetFileName(c.ChecklistPath ?? ""), System.IO.Path.GetFileName(checklist), StringComparison.OrdinalIgnoreCase))
                            list.Add(new Candidate { NotesFile = f, OldPath = c.ChecklistPath ?? "", Entries = c.Entries.Count, Modified = File.GetLastWriteTime(f) });
                    }
                    catch { }
                }
            }
            catch (Exception ex) { Log.Error("Annotazioni checklist", ex); }
            return list.OrderByDescending(c => c.Modified).ToList();
        }

        /// <summary>Riprende le annotazioni di un'altra posizione per questa checklist (le copia: l'originale resta).</summary>
        public static ChecklistNotes Adopt(Candidate c, string checklist)
        {
            ChecklistNotes n;
            using (FileStream fs = File.OpenRead(c.NotesFile))
                n = (ChecklistNotes)new DataContractJsonSerializer(typeof(ChecklistNotes)).ReadObject(fs);
            n.ChecklistPath = checklist;
            n.Save();
            Log.Write("Annotazioni checklist", "riprese le annotazioni di " + c.OldPath + " per " + checklist);
            return Load(checklist);
        }

        public static ChecklistNotes Load(string checklist)
        {
            ChecklistNotes n = null;
            string p = PathFor(checklist);
            // file rovinato (o vuoto): si riparte dalla copia del salvataggio precedente
            foreach (string f in new[] { p, p + ".bak" })
            {
                try
                {
                    if (!File.Exists(f) || new FileInfo(f).Length == 0) continue;
                    using (FileStream fs = File.OpenRead(f))
                        n = (ChecklistNotes)new DataContractJsonSerializer(typeof(ChecklistNotes)).ReadObject(fs);
                    if (n != null)
                    {
                        if (f != p) Log.Write("Annotazioni checklist", "file delle annotazioni ripreso dalla copia precedente: " + f);
                        break;
                    }
                }
                catch (Exception ex) { Log.Error("Annotazioni checklist", ex); n = null; }
            }
            n = n ?? new ChecklistNotes();
            n.ChecklistPath = checklist ?? "";
            if (n.Entries == null) n.Entries = new List<NoteEntry>();
            if (n.Notes == null) n.Notes = new List<FootNote>();
            if (n.Generated == null) n.Generated = new List<GeneratedCell>();
            if (n.Outcomes == null) n.Outcomes = new List<VoceOutcome>();
            if (n.Replace == null) n.Replace = new List<string>();
            if (n.BackupDir == null) n.BackupDir = "";
            if (n.Removed == null) n.Removed = new List<string>();
            foreach (NoteEntry x in n.Entries) if (x.Image2 == null) x.Image2 = "";   // campo nuovo: null nei file vecchi
            // checklist nuova: si parte dalle note salvate
            if (n.Notes.Count == 0 && n.Entries.Count == 0)
                n.Notes = LoadLibrary().Select(x => new FootNote { Number = x.Number, Text = x.Text }).ToList();
            return n;
        }

        /// <summary>Stato completo delle annotazioni come testo (per Ctrl+Z).</summary>
        public string Snapshot()
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ChecklistNotes)).WriteObject(ms, this);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static string EntryJson(NoteEntry e)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(NoteEntry)).WriteObject(ms, e);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        /// <summary>
        /// Unione a tre vie, per due finestre (due sessioni di Revit) sulla stessa checklist: <paramref name="baseState"/> è
        /// com'erano le annotazioni quando questa finestra le ha lette o salvate l'ultima volta, <paramref name="mine"/> come
        /// sono qui, <paramref name="disk"/> come le ha salvate l'altra. Si parte da quelle dell'altra e si rifanno sopra
        /// le modifiche fatte qui (aggiunte, modifiche, cancellazioni), riconoscendo le annotazioni dal numero d'ordine.
        /// Il resto (note, Word, impostazioni) è quello di qui se qui è cambiato, altrimenti quello dell'altra.
        /// </summary>
        public static ChecklistNotes Merge(string baseState, ChecklistNotes mine, ChecklistNotes disk)
        {
            ChecklistNotes b = FromSnapshot(baseState, mine.ChecklistPath);
            var baseBy = new Dictionary<long, string>();
            foreach (NoteEntry e in b.Entries) if (!baseBy.ContainsKey(e.Order)) baseBy[e.Order] = EntryJson(e);
            var mineOrders = new HashSet<long>(mine.Entries.Select(e => e.Order));
            List<NoteEntry> result = FromSnapshot(disk.Snapshot(), mine.ChecklistPath).Entries;
            // cancellate qui (se l'altra non le ha cambiate)
            foreach (var kv in baseBy)
                if (!mineOrders.Contains(kv.Key)) result.RemoveAll(e => e.Order == kv.Key && EntryJson(e) == kv.Value);
            long next = Math.Max(mine.NextOrder, disk.NextOrder);
            if (result.Count > 0) next = Math.Max(next, result.Max(e => e.Order) + 1);
            foreach (NoteEntry m in FromSnapshot(mine.Snapshot(), mine.ChecklistPath).Entries)
            {
                string bj;
                bool inBase = baseBy.TryGetValue(m.Order, out bj);
                if (inBase && bj == EntryJson(m)) continue;   // non cambiata qui
                if (inBase)
                {
                    int k = result.FindIndex(e => e.Order == m.Order);
                    if (k >= 0) result[k] = m; else result.Add(m);   // cambiata qui: vale questa
                }
                else
                {
                    if (result.Any(e => e.Order == m.Order)) m.Order = next++;   // nuova qui, numero già usato dall'altra
                    result.Add(m);
                }
            }
            // impostazioni: quelle di qui se qui sono cambiate
            ChecklistNotes mineBare = FromSnapshot(mine.Snapshot(), mine.ChecklistPath), baseBare = FromSnapshot(baseState, mine.ChecklistPath);
            mineBare.Entries = new List<NoteEntry>(); baseBare.Entries = new List<NoteEntry>();
            mineBare.NextOrder = baseBare.NextOrder = 0;
            ChecklistNotes res = mineBare.Snapshot() != baseBare.Snapshot()
                ? FromSnapshot(mine.Snapshot(), mine.ChecklistPath)
                : FromSnapshot(disk.Snapshot(), mine.ChecklistPath);
            res.Entries = result.OrderBy(e => e.Order).ToList();
            res.NextOrder = Math.Max(next, res.Entries.Count > 0 ? res.Entries.Max(e => e.Order) + 1 : 1);
            return res;
        }

        public static ChecklistNotes FromSnapshot(string state, string checklist)
        {
            ChecklistNotes n;
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(state)))
                n = (ChecklistNotes)new DataContractJsonSerializer(typeof(ChecklistNotes)).ReadObject(ms);
            n.ChecklistPath = checklist ?? n.ChecklistPath;
            if (n.Entries == null) n.Entries = new List<NoteEntry>();
            if (n.Notes == null) n.Notes = new List<FootNote>();
            if (n.Generated == null) n.Generated = new List<GeneratedCell>();
            if (n.Outcomes == null) n.Outcomes = new List<VoceOutcome>();
            if (n.Replace == null) n.Replace = new List<string>();
            if (n.BackupDir == null) n.BackupDir = "";
            if (n.Removed == null) n.Removed = new List<string>();
            foreach (NoteEntry x in n.Entries) if (x.Image2 == null) x.Image2 = "";   // campo nuovo: null nei file vecchi
            return n;
        }

        public void Save()
        {
            try
            {
                string p = PathFor(ChecklistPath);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
                WriteSafely(p, s => new DataContractJsonSerializer(typeof(ChecklistNotes)).WriteObject(s, this));
            }
            catch (Exception ex) { Log.Error("Annotazioni checklist", ex); }
        }

        /// <summary>
        /// Scrittura sicura: prima tutto in memoria (se fallisce, il file resta com'era), poi un file temporaneo che
        /// sostituisce quello vecchio, tenuto come «.bak» (copia del salvataggio precedente).
        /// </summary>
        private static void WriteSafely(string path, Action<Stream> write)
        {
            byte[] data;
            using (var ms = new MemoryStream()) { write(ms); data = ms.ToArray(); }
            if (data.Length == 0) throw new IOException("dati vuoti: file non sostituito");
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", true);
            else File.Move(tmp, path);
        }

        // ------------------------------------------------------------------ note salvate (valgono per tutte le checklist)

        private static string LibraryPath { get { return System.IO.Path.Combine(Log.Folder, "checklist", "note_salvate.json"); } }

        /// <summary>Note salvate dall'utente per riusarle in ogni checklist (es. la nota 1 sugli ID esemplificativi).</summary>
        public static List<FootNote> LoadLibrary()
        {
            try
            {
                if (File.Exists(LibraryPath))
                    using (FileStream fs = File.OpenRead(LibraryPath))
                        return ((List<FootNote>)new DataContractJsonSerializer(typeof(List<FootNote>)).ReadObject(fs)) ?? new List<FootNote>();
            }
            catch (Exception ex) { Log.Error("Note salvate", ex); }
            return new List<FootNote>();
        }

        private static string ThemesPath { get { return System.IO.Path.Combine(Log.Folder, "checklist", "temi_salvati.json"); } }

        /// <summary>Temi salvati con ★ (per voce, validi in ogni checklist).</summary>
        public static List<SavedTheme> LoadThemes()
        {
            foreach (string f in new[] { ThemesPath, ThemesPath + ".bak" })
                try
                {
                    if (!File.Exists(f) || new FileInfo(f).Length == 0) continue;
                    using (FileStream fs = File.OpenRead(f))
                        return ((List<SavedTheme>)new DataContractJsonSerializer(typeof(List<SavedTheme>)).ReadObject(fs)) ?? new List<SavedTheme>();
                }
                catch (Exception ex) { Log.Error("Temi salvati", ex); }
            return new List<SavedTheme>();
        }

        public static void SaveThemes(List<SavedTheme> themes)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ThemesPath));
                WriteSafely(ThemesPath, s => new DataContractJsonSerializer(typeof(List<SavedTheme>)).WriteObject(s,
                    themes.OrderBy(t => t.Voce, StringComparer.Ordinal).ThenBy(t => t.Theme, StringComparer.CurrentCultureIgnoreCase).ToList()));
            }
            catch (Exception ex) { Log.Error("Temi salvati", ex); }
        }

        public static void SaveLibrary(List<FootNote> notes)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LibraryPath));
                WriteSafely(LibraryPath, s => new DataContractJsonSerializer(typeof(List<FootNote>)).WriteObject(s, notes.OrderBy(n => n.Number).ToList()));
            }
            catch (Exception ex) { Log.Error("Note salvate", ex); }
        }

        /// <summary>Colore delle annotazioni nuove (scelto nella finestra; non si salva).</summary>
        public string NewColor = "";

        public NoteEntry Add(string voce, string file, string theme, string text, int note)
        {
            var e = new NoteEntry { Voce = voce, File = file ?? "", Theme = (theme ?? "").Trim(), Text = (text ?? "").Trim(), Note = note, Order = NextOrder++, Color = NewColor ?? "" };
            Entries.Add(e);
            return e;
        }

        public string Outcome(string voce)
        {
            VoceOutcome o = Outcomes.FirstOrDefault(x => x.Voce == voce);
            return o == null ? "" : o.Esito;
        }

        public void SetOutcome(string voce, string esito)
        {
            Outcomes.RemoveAll(x => x.Voce == voce);
            if (!string.IsNullOrEmpty(esito)) Outcomes.Add(new VoceOutcome { Voce = voce, Esito = esito });
        }

        /// <summary>Testo della nota: quello solo per la voce, se c'è, altrimenti quello per tutte le voci.</summary>
        public string NoteText(int n, string voce = null)
        {
            FootNote f = null;
            if (!string.IsNullOrEmpty(voce)) f = Notes.FirstOrDefault(x => x.Number == n && (x.Voce ?? "") == voce && (x.Text ?? "").Length > 0);
            if (f == null) f = Notes.FirstOrDefault(x => x.Number == n && string.IsNullOrEmpty(x.Voce));
            return f == null ? "" : f.Text ?? "";
        }

        // ------------------------------------------------------------------ testo corretto a mano nell'Excel

        /// <summary>Annotazione scritta il cui testo nella cella è stato corretto a mano (es. una lettera, una parola).</summary>
        // ------------------------------------------------------------------ testo scritto a mano → annotazioni

        /// <summary>Pezzo di testo scritto a mano in una cella dei commenti, nella forma delle annotazioni.</summary>
        /// <summary>Annotazione del plugin corretta a mano nell'Excel: il testo nuovo (con «^2» per le note).</summary>
        internal sealed class HandFix
        {
            public NoteEntry Entry;
            public string NewText = "";
        }

        /// <summary>
        /// Prende le correzioni fatte a mano: il testo dell'annotazione diventa quello dell'Excel e anche il testo
        /// ricordato come scritto dal plugin si aggiorna (così la cella torna a essere riconosciuta).
        /// </summary>
        public void AdoptFixes(IEnumerable<HandFix> fixes)
        {
            foreach (HandFix f in fixes)
            {
                string oldPlain = PlainText(f.Entry);
                string newPlain = NoteEntry.RxMark.Replace(f.NewText, "$1");
                string key = f.Entry.Voce + "|M";
                string gen = GetGenerated(key);
                if (gen.Length > 0 && gen.IndexOf(oldPlain, StringComparison.Ordinal) >= 0)
                    SetGenerated(key, gen.Replace(oldPlain, newPlain));
                Log.Write("Checklist", L.F("voce {0}: corretta a mano nell'Excel «{1}» → «{2}»", f.Entry.Voce, oldPlain, newPlain));
                f.Entry.Text = f.NewText;
                f.Entry.OldText = "";
            }
        }

        internal sealed class HandPart
        {
            public string Voce = "", File = "", Theme = "", Text = "", Color = "";
            public int Note;
        }

        private static readonly System.Text.RegularExpressions.Regex RxThemed =
            new System.Text.RegularExpressions.Regex(@"^(?<t>[^()]+?)\s*\((?<in>.*)\)\s*(\^(?<n>\d{1,2}))?\s*$", System.Text.RegularExpressions.RegexOptions.Singleline);

        /// <summary>
        /// «Testo (altro)» scritto a mano è un gruppo di un tema solo se lo sembra davvero: più pezzi separati da «;»
        /// dentro le parentesi, il numero di una nota dopo, oppure un tema conosciuto (della voce, salvato con ★ o del
        /// file regole). Altrimenti è testo con una parentesi (es. «viste di lavoro (sia 2D che 3D)»).
        /// </summary>
        private bool IsThemeGroup(System.Text.RegularExpressions.Match tm, string voce)
        {
            if (tm.Groups["n"].Success) return true;
            if (SplitTop(tm.Groups["in"].Value, ';').Count(x => x.Trim().Length > 0) > 1) return true;
            string t = tm.Groups["t"].Value.Trim();
            if (Entries.Any(e => e.Voce == voce && string.Equals(e.Theme, t, StringComparison.CurrentCultureIgnoreCase))) return true;
            if (ConfigThemes.Contains(t)) return true;
            try { if (LoadThemes().Any(x => string.Equals(x.Theme, t, StringComparison.CurrentCultureIgnoreCase))) return true; } catch { }
            return false;
        }

        /// <summary>Temi del file regole ([TEMI_CHECKLIST] e [FRASI_CHECKLIST]): messi dalla finestra con ReadNoFile.</summary>
        public static HashSet<string> ConfigThemes = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);

        /// <summary>Divide al carattere <paramref name="sep"/> fuori dalle parentesi.</summary>
        private static List<string> SplitTop(string s, char sep)
        {
            var res = new List<string>();
            int depth = 0, start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '(') depth++;
                else if (s[i] == ')') depth = Math.Max(0, depth - 1);
                else if (s[i] == sep && depth == 0) { res.Add(s.Substring(start, i - start)); start = i + 1; }
            }
            res.Add(s.Substring(start));
            return res;
        }

        /// <summary>
        /// Testo dei commenti delle voci che non viene dal plugin, diviso come le annotazioni: riga → «File X - » →
        /// pezzi separati da «;» → «Tema (a; b)²» oppure frase. Numeri in apice → nota («^2» nel testo se sono in mezzo).
        /// Colore: quello del pezzo, se è tutto di un colore. Esclusi i pezzi che sono già annotazioni del plugin.
        /// </summary>
        public List<HandPart> HandWritten(ChecklistXlsx x, IEnumerable<ChecklistItem> items, List<HandFix> fixes = null)
        {
            var res = new List<HandPart>();
            foreach (ChecklistItem item in items)
            {
                List<TextRun> runs = x.GetRunsRich(item.Row, "M");
                var sb = new StringBuilder();
                var colors = new List<string>();
                foreach (TextRun r in runs)
                {
                    string t = (r.Text ?? "").Replace("\r\n", "\n");
                    if (r.Superscript && System.Text.RegularExpressions.Regex.IsMatch(t.Trim(), @"^\d{1,2}$"))
                    {
                        t = "^" + t.Trim();
                        for (int k = 0; k < t.Length; k++) colors.Add(null);
                    }
                    else for (int k = 0; k < t.Length; k++) colors.Add(r.Color ?? "");
                    sb.Append(t);
                }
                string cell = sb.ToString();
                if (cell.Trim().Length == 0) continue;
                var mine = Entries.Where(e => e.Voce == item.Id).Select(e => PlainText(e)).Where(t => t.Length > 0).ToList();
                string cellPlain = NoteEntry.RxMark.Replace(cell, "$1");
                // pezzi interi della cella (come sotto): per capire se il testo di un'annotazione c'è ancora tale e quale
                var whole = new HashSet<string>(StringComparer.Ordinal);
                foreach (string rl in cell.Split('\n'))
                {
                    string ln = rl;
                    System.Text.RegularExpressions.Match fm0 = RxFilePrefix.Match(ln.Trim());
                    if (fm0.Success) ln = ln.Trim().Substring(fm0.Length);
                    foreach (string sg in SplitTop(ln, ';'))
                    {
                        System.Text.RegularExpressions.Match tm0 = RxThemed.Match(sg.Trim());
                        foreach (string inner in tm0.Success && IsThemeGroup(tm0, item.Id) ? SplitTop(tm0.Groups["in"].Value, ';') : new List<string> { sg })
                            whole.Add(NoteEntry.RxMark.Replace(inner, "$1").Trim());
                    }
                }
                int cursor = 0;
                foreach (string rawLine in cell.Split('\n'))
                {
                    string line = rawLine;
                    string file = "";
                    System.Text.RegularExpressions.Match fm = RxFilePrefix.Match(line.Trim());
                    if (fm.Success)
                    {
                        file = System.Text.RegularExpressions.Regex.Replace(fm.Value, @"\s+[-–]\s+$", "").Trim();
                        line = line.Trim().Substring(fm.Length);
                    }
                    foreach (string seg in SplitTop(line, ';'))
                    {
                        string s = seg.Trim();
                        if (s.Length == 0) continue;
                        var pieces = new List<Tuple<string, string, int>>();   // tema, testo, nota
                        System.Text.RegularExpressions.Match tm = RxThemed.Match(s);
                        if (tm.Success && IsThemeGroup(tm, item.Id))
                        {
                            int n = 0;
                            if (tm.Groups["n"].Success) int.TryParse(tm.Groups["n"].Value, out n);
                            foreach (string inner in SplitTop(tm.Groups["in"].Value, ';'))
                                if (inner.Trim().Length > 0) pieces.Add(Tuple.Create(tm.Groups["t"].Value.Trim(), inner.Trim(), n));
                        }
                        else pieces.Add(Tuple.Create("", s, 0));
                        foreach (var p in pieces)
                        {
                            string plain = NoteEntry.RxMark.Replace(p.Item2, "$1").Trim();
                            if (plain.Length < 4) continue;
                            // già un'annotazione del plugin (uguale, contenuta o molto simile)
                            if (mine.Any(m => m == plain)) continue;
                            var inside = mine.Where(m => m.Contains(plain) || plain.Contains(m)).ToList();
                            if (inside.Count > 0)
                            {
                                // testo dell'annotazione allungato o accorciato a mano (es. «Vedasi punto 4.4» → «… 4.4 e
                                // 4.5»): se il testo dell'annotazione non c'è più come pezzo intero, è una correzione
                                if (fixes != null)
                                {
                                    NoteEntry fe = Entries.FirstOrDefault(n => n.Voce == item.Id && n.Written && inside.Contains(PlainText(n))
                                        && !PresentWhole(cell, n.Text) && !fixes.Any(hf => hf.Entry == n));
                                    if (fe != null) fixes.Add(new HandFix { Entry = fe, NewText = p.Item2.Trim().TrimEnd(';', ' ') });
                                }
                                continue;
                            }
                            if (mine.Any(m => Similarity(m, plain) >= 0.75))
                            {
                                // annotazione del plugin corretta a mano nell'Excel (es. un errore di battitura): il suo
                                // testo non c'è più nella cella, al suo posto questo
                                if (fixes != null)
                                {
                                    NoteEntry fe = Entries.Where(n => n.Voce == item.Id && n.Written && PlainText(n).Length > 0
                                            && cellPlain.IndexOf(PlainText(n), StringComparison.Ordinal) < 0)
                                        .OrderByDescending(n => Similarity(PlainText(n), plain)).FirstOrDefault();
                                    if (fe != null && Similarity(PlainText(fe), plain) >= 0.75 && !fixes.Any(hf => hf.Entry == fe))
                                        fixes.Add(new HandFix { Entry = fe, NewText = p.Item2.Trim().TrimEnd(';', ' ') });
                                }
                                continue;
                            }
                            // colore del pezzo (dove si trova nella cella)
                            string color = "";
                            int at = cell.IndexOf(p.Item2, cursor, StringComparison.Ordinal);
                            if (at < 0) at = cell.IndexOf(p.Item2, StringComparison.Ordinal);
                            if (at >= 0)
                            {
                                cursor = at + p.Item2.Length;
                                var cs = colors.Skip(at).Take(p.Item2.Length).Where(c => c != null && p.Item2.Trim().Length > 0).Distinct().ToList();
                                if (cs.Count == 1) color = cs[0];
                            }
                            res.Add(new HandPart { Voce = item.Id, File = file, Theme = p.Item1, Text = p.Item2, Note = p.Item3, Color = color });
                        }
                    }
                }
            }
            return res;
        }

        /// <summary>Pezzi scritti a mano → annotazioni già scritte (il testo è già nella cella: non si riscrive).</summary>
        public List<NoteEntry> AdoptHandWritten(IEnumerable<HandPart> parts)
        {
            var res = new List<NoteEntry>();
            foreach (HandPart p in parts)
            {
                var e = new NoteEntry { Voce = p.Voce, File = p.File, Theme = p.Theme, Text = p.Text, Note = p.Note, Order = NextOrder++, Color = p.Color ?? "", Written = true, Hand = true };
                Entries.Add(e);
                res.Add(e);
            }
            return res;
        }

        internal sealed class EditedInExcel
        {
            public NoteEntry Entry;
            public string Voce = "", Old = "", New = "";
            public int Row;
        }

        private static readonly System.Text.RegularExpressions.Regex RxFilePrefix =
            new System.Text.RegularExpressions.Regex(@"^File [^\-–]{1,24}?\s+[-–]\s+", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// Voci la cui cella dei commenti non contiene più, uguale, il testo di qualche annotazione già scritta: per
        /// ognuna il pezzo della cella più simile (almeno 75%), da proporre all'utente come «è la stessa?».
        /// </summary>
        private Dictionary<string, string> _editCheck;   // non salvato (e i campi non salvati arrivano null dal file)

        /// <summary>
        /// Annotazioni già scritte che nell'Excel non ci sono più, né uguali né simili (es. checklist rimessa da una copia
        /// di sicurezza, o testo cancellato a mano): da chiedere se rimetterle.
        /// </summary>
        public List<NoteEntry> MissingFromExcel(ChecklistXlsx x)
        {
            var res = new List<NoteEntry>();
            foreach (var g in Entries.Where(e => e.Written).GroupBy(e => e.Voce))
            {
                ChecklistItem item = x.Items.FirstOrDefault(i => i.Id == g.Key);
                if (item == null) continue;
                string cell = (x.GetText(item.Row, "M") ?? "").Replace("\r\n", "\n");
                var parts = CellParts(cell);
                foreach (NoteEntry e in g)
                {
                    string t = PlainText(e);
                    if (t.Length < 8 || cell.IndexOf(t, StringComparison.Ordinal) >= 0) continue;
                    if (parts.Any(p => Similarity(p, t) >= 0.75)) continue;   // corretta a mano: se ne occupa il riconoscimento
                    if (LeftOut != null && LeftOut.Contains(e.Voce + "\t" + t)) continue;   // tolta apposta
                    res.Add(e);
                }
            }
            return res;
        }

        public List<EditedInExcel> FindEditedInExcel(ChecklistXlsx x)
        {
            var res = new List<EditedInExcel>();
            if (_editCheck == null) _editCheck = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var g in Entries.Where(e => e.Written).GroupBy(e => e.Voce))
            {
                ChecklistItem item = x.Items.FirstOrDefault(i => i.Id == g.Key);
                if (item == null) continue;
                string cell = (x.GetText(item.Row, "M") ?? "").Replace("\r\n", "\n");
                if (cell.Trim().Length == 0) continue;
                string previous = GetGenerated(g.Key + "|M");
                if (previous.Length > 0 && cell.EndsWith(previous, StringComparison.Ordinal)) continue;   // testo del plugin intatto
                // stessa cella e stesse annotazioni dell'ultimo controllo: niente di nuovo (l'anteprima si ridisegna spesso)
                string sig = cell + "\u0000" + string.Join("\u0001", g.Select(e => e.Text));
                string last;
                if (_editCheck.TryGetValue(g.Key, out last) && last == sig) continue;
                _editCheck[g.Key] = sig;
                var parts = CellParts(cell);
                var mine = new HashSet<string>(g.Select(e => PlainText(e)));
                foreach (NoteEntry e in g)
                {
                    string t = PlainText(e);
                    if (t.Length < 8 || cell.IndexOf(t, StringComparison.Ordinal) >= 0) continue;
                    string best = null;
                    double score = 0;
                    foreach (string part in parts)
                    {
                        if (mine.Contains(part)) continue;   // è il testo di un'altra annotazione
                        foreach (string v in Variants(part))
                        {
                            double sc = Similarity(t, v);
                            if (sc > score) { score = sc; best = v; }
                        }
                    }
                    if (best != null && score >= 0.75 && best != t)
                        res.Add(new EditedInExcel { Entry = e, Voce = g.Key, Old = t, New = best, Row = item.Row });
                }
            }
            return res;
        }

        /// <summary>
        /// L'utente conferma che il testo corretto nell'Excel è la stessa annotazione: diventa il suo testo e, se il
        /// blocco del plugin nella cella torna a coincidere, il plugin lo riconosce di nuovo come suo.
        /// </summary>
        public void AdoptEdited(EditedInExcel ed, ChecklistXlsx x)
        {
            NoteEntry e = ed.Entry;
            // le note messe nel testo («^2») restano dove erano se il numero c'è ancora nello stesso punto: qui il
            // testo nuovo prende i numeri come testo semplice, quindi si rimettono i segni dove c'erano
            string text = ed.New;
            foreach (System.Text.RegularExpressions.Match m in NoteEntry.RxMark.Matches(e.Text ?? ""))
            {
                string before = NoteEntry.RxMark.Replace((e.Text ?? "").Substring(0, m.Index), "$1");
                int at = before.Length <= text.Length ? before.Length : -1;
                if (at >= 0 && text.Substring(at).StartsWith(m.Groups[1].Value, StringComparison.Ordinal))
                    text = text.Substring(0, at) + "^" + text.Substring(at);
            }
            e.Text = text;
            e.OldText = "";
            e.Written = true;   // il testo è già nella cella: non si riscrive in coda
            Relink(ed.Voce, ed.Row, x);
        }

        /// <summary>Pezzi del testo dei commenti di una voce (per collegare a mano un'annotazione a uno di essi).</summary>
        public static List<string> PiecesOfCell(ChecklistXlsx x, int row)
        {
            return CellParts((x.GetText(row, "M") ?? "").Replace("\r\n", "\n"));
        }

        /// <summary>Se la cella finisce di nuovo con il testo delle annotazioni scritte, il plugin lo riconosce come suo.</summary>
        public void Relink(string voce, int row, ChecklistXlsx x)
        {
            string cell = (x.GetText(row, "M") ?? "").Replace("\r\n", "\n");
            string composed = Plain(Compose(voce, n => n.Written));
            if (composed.Length == 0) return;
            if (cell.EndsWith("\n\n" + composed, StringComparison.Ordinal)) SetGenerated(voce + "|M", "\n\n" + composed);
            else if (cell == composed) SetGenerated(voce + "|M", composed);
        }

        private static readonly System.Text.RegularExpressions.Regex RxNoteMark = new System.Text.RegularExpressions.Regex(@"\^\d{1,2}");

        /// <summary>
        /// Il testo dell'annotazione c'è ancora nella cella come pezzo finito (seguito da fine, «;», «)» o a capo; numeri
        /// delle note tolti da tutti e due): allora non è stato corretto a mano, anche se nella cella sta dentro parentesi o
        /// ha la nota dopo. «Vedasi punto 4.4» dentro «Vedasi punto 4.4 e 4.5» invece non è finito: è stato allungato.
        /// </summary>
        private static bool PresentWhole(string cell, string text)
        {
            string c = RxNoteMark.Replace(cell ?? "", ""), t = RxNoteMark.Replace((text ?? "").TrimEnd(';', ' '), "").Trim();
            if (t.Length == 0) return true;
            for (int at = c.IndexOf(t, StringComparison.Ordinal); at >= 0; at = c.IndexOf(t, at + 1, StringComparison.Ordinal))
            {
                string rest = c.Substring(at + t.Length).TrimStart(' ');
                // numero della nota senza il segno dell'apice (cella letta da Excel aperto: l'apice non sempre arriva)
                System.Text.RegularExpressions.Match nm = System.Text.RegularExpressions.Regex.Match(rest, @"^\d{1,2}(?=$|[;)\r\n ])");
                if (nm.Success) rest = rest.Substring(nm.Length).TrimStart(' ');
                if (rest.Length == 0 || rest[0] == ';' || rest[0] == ')' || rest[0] == '\n' || rest[0] == '\r') return true;
            }
            return false;
        }

        private static string PlainText(NoteEntry e)
        {
            return NoteEntry.RxMark.Replace((e.Text ?? "").TrimEnd(';', ' '), "$1");
        }

        /// <summary>Pezzi della cella: tra «;», parentesi e righe, senza «File ARC - » e senza spazi ai lati.</summary>
        private static List<string> CellParts(string cell)
        {
            var res = new List<string>();
            foreach (string line in cell.Split('\n'))
                foreach (string raw in line.Split(';', '(', ')'))
                {
                    string p = RxFilePrefix.Replace(raw.Trim(), "").Trim();
                    if (p.Length >= 6) res.Add(p);
                }
            return res.Distinct().ToList();
        }

        /// <summary>Il pezzo com'è e senza il numero della nota attaccato in fondo (1 o 2 cifre, nella cella in apice).</summary>
        private static IEnumerable<string> Variants(string part)
        {
            yield return part;
            for (int k = 1; k <= 2 && part.Length > k; k++)
                if (char.IsDigit(part[part.Length - k])) yield return part.Substring(0, part.Length - k).TrimEnd();
                else yield break;
        }

        /// <summary>Somiglianza 0–1 (distanza di Levenshtein sulla lunghezza maggiore).</summary>
        internal static double Similarity(string a, string b)
        {
            if (a == b) return 1;
            int n = a.Length, m = b.Length;
            if (n == 0 || m == 0) return 0;
            if (Math.Abs(n - m) > Math.Max(n, m) / 3) return 0;   // lunghezze troppo diverse
            if ((long)n * m > 4000000) return 0;                    // testi lunghissimi: non si confrontano
            var prev = new int[m + 1];
            var cur = new int[m + 1];
            for (int j = 0; j <= m; j++) prev[j] = j;
            for (int i = 1; i <= n; i++)
            {
                cur[0] = i;
                for (int j = 1; j <= m; j++)
                    cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                var t = prev; prev = cur; cur = t;
            }
            return 1.0 - (double)prev[m] / Math.Max(n, m);
        }

        public string GetGenerated(string key)
        {
            GeneratedCell g = Generated.FirstOrDefault(x => x.Key == key);
            return g == null ? "" : g.Text;
        }

        public void SetGenerated(string key, string text)
        {
            Generated.RemoveAll(x => x.Key == key);
            if (!string.IsNullOrEmpty(text)) Generated.Add(new GeneratedCell { Key = key, Text = text });
        }

        public IEnumerable<string> Voci()
        {
            return Entries.Select(e => e.Voce).Concat(Outcomes.Select(o => o.Voce)).Distinct();
        }

        // ------------------------------------------------------------------ composizione del testo

        /// <summary>Ordine dei file: architettonico, impianti, URS, poi gli altri.</summary>
        internal static int FileRank(string label)
        {
            string l = (label ?? "").ToUpperInvariant();
            if (l.Length == 0) return 0;
            if (l.Contains("ARC")) return 1;
            if (l.Contains("MEP") || l.Contains("IMP")) return 2;
            if (l.Contains("URS")) return 3;
            return 4;
        }

        /// <summary>
        /// Testo della colonna «commenti» di una voce, come lo scrive l'utente: un blocco per file («File ARC - …»),
        /// blocchi separati da una riga vuota; nel blocco i temi con gli elementi tra parentesi («Tema (muri ID: …;
        /// muri ID: …)¹») e le frasi singole, separati da «; », in ordine di inserimento (un tema ricorrente si raccoglie
        /// dove compare la prima volta).
        /// </summary>
        /// <summary>
        /// Voci in cui non si scrive «File X - » davanti (es. voci già dedicate a un solo file): «senza_file = …» in
        /// [CHECKLIST] del file regole. Messo dalla finestra quando legge il file regole.
        /// </summary>
        public static HashSet<string> NoFileVoci = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Voci senza «File X - » dal file regole («senza_file = 6.2 ; 6.4» in [CHECKLIST]).</summary>
        public static void ReadNoFile(ProjectConfig cfg)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                ConfigSection s = cfg != null ? cfg.File.Find("CHECKLIST") : null;
                if (s != null)
                    foreach (string v in s.Get("senza_file", "").Split(';'))
                        if (v.Trim().Length > 0 && v.Trim() != "-") set.Add(ChecklistXlsx.NormId(v.Trim()));
            }
            catch { }
            NoFileVoci = set;
            var themes = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            try
            {
                CodeList l;
                if (cfg != null && cfg.Lists.TryGetValue("TEMI_CHECKLIST", out l))
                    foreach (ConfigRow r in l.Rows) if (r.Cell(1).Trim().Length > 0) themes.Add(r.Cell(1).Trim());
                if (cfg != null && cfg.Lists.TryGetValue("FRASI_CHECKLIST", out l))
                    foreach (ConfigRow r in l.Rows) { string t = r.Cell(2).Trim(); if (t.Length > 0 && t != "-" && t.IndexOf('{') < 0) themes.Add(t); }
            }
            catch { }
            ConfigThemes = themes;
        }

        public List<TextRun> Compose(string voce, Func<NoteEntry, bool> filter = null, bool includeHand = false)
        {
            var runs = new List<TextRun>();
            // le acquisite dal testo scritto a mano stanno nella parte dell'utente: non si ricompongono (se cambiate, si
            // correggono al loro posto), salvo «includeHand» (cella tutta fatta di annotazioni: si ricompone tutta)
            var list = Entries.Where(e => e.Voce == voce && (includeHand || !(e.Hand && (e.Written || !string.IsNullOrEmpty(e.OldText)))) && (filter == null || filter(e)))
                .OrderBy(e => e.Order).ToList();
            bool firstBlock = true;
            Dictionary<NoteEntry, string> labels = MergedLabels(list, voce);
            foreach (var block in list.GroupBy(e => labels[e]).OrderBy(g => FileRank(g.Key)).ThenBy(g => g.Min(e => e.Order)))
            {
                // stessa annotazione per più file (stesso tema e testo): una volta sola nel blocco «File A e B - »
                var byFile = block.GroupBy(e => (e.Theme ?? "") + "\u0001" + SameTextKey(e)).Select(g => g.OrderBy(e => e.Order).First())
                    .GroupBy(e => block.Key).First();
                if (!firstBlock) runs.Add(new TextRun("\n\n"));
                firstBlock = false;
                if (byFile.Key.Length > 0 && !NoFileVoci.Contains(voce)) runs.Add(new TextRun(byFile.Key + " - "));
                bool firstPart = true;
                // in ordine di inserimento: un tema ricorrente sta tutto insieme dove compare la prima volta,
                // ogni frase senza tema resta al suo posto (es. dalla base dell'edificio in su)
                var groups = byFile.GroupBy(e => e.Theme.Length > 0 ? "T|" + e.Theme : "S|" + e.Order.ToString(CultureInfo.InvariantCulture))
                    .Select(g => g.ToList()).OrderBy(g => g.Min(e => e.Order)).ToList();
                foreach (var byTheme in groups.Where(g => !IsTrailingGroup(g[0].Theme)))
                {
                    string theme = byTheme[0].Theme;
                    if (theme.Length == 0)
                    {
                        foreach (NoteEntry e in byTheme)
                        {
                            if (!firstPart) runs.Add(new TextRun(" "));
                            AddMarked(runs, e.Text.TrimEnd(';', ' '), e.Color, e.Uncolor || !e.Written);
                            if (e.Note > 0) runs.Add(new TextRun(e.Note.ToString(CultureInfo.InvariantCulture), true));   // la nota prima del «;»
                            runs.Add(new TextRun(";"));
                            firstPart = false;
                        }
                        continue;
                    }
                    if (!firstPart) runs.Add(new TextRun(" "));
                    runs.Add(new TextRun(theme + " ("));
                    for (int i = 0; i < byTheme.Count; i++)
                    {
                        if (i > 0) runs.Add(new TextRun("; "));
                        AddMarked(runs, byTheme[i].Text.TrimEnd(';', ' '), byTheme[i].Color, byTheme[i].Uncolor || !byTheme[i].Written);
                    }
                    runs.Add(new TextRun(")"));
                    int note = byTheme.Max(e => e.Note);
                    if (note > 0) runs.Add(new TextRun(note.ToString(CultureInfo.InvariantCulture), true));
                    runs.Add(new TextRun(";"));
                    firstPart = false;
                }
                // temi che finiscono con «:» (es. «Codifica X:»): gruppi a parte in fondo al blocco del file, ognuno su una
                // riga sua, senza parentesi: «Codifica X: a; b»
                foreach (var byTheme in groups.Where(g => IsTrailingGroup(g[0].Theme)))
                {
                    runs.Add(new TextRun(firstPart ? "" : "\n"));   // solo il gruppo: subito dopo «File X - »
                    runs.Add(new TextRun(byTheme[0].Theme.TrimEnd() + " "));
                    for (int i = 0; i < byTheme.Count; i++)
                    {
                        if (i > 0) runs.Add(new TextRun("; "));
                        AddMarked(runs, byTheme[i].Text.TrimEnd(';', ' '), byTheme[i].Color, byTheme[i].Uncolor || !byTheme[i].Written);
                    }
                    int gnote = byTheme.Max(e => e.Note);
                    if (gnote > 0) runs.Add(new TextRun(gnote.ToString(CultureInfo.InvariantCulture), true));
                    firstPart = false;
                }
            }
            runs.RemoveAll(r => r.Text.Length == 0 && !r.Superscript);
            foreach (TextRun r in runs) r.Generated = true;
            return runs;
        }

        internal static string SameTextKey(NoteEntry e)
        {
            return System.Text.RegularExpressions.Regex.Replace(NoteEntry.RxMark.Replace((e.Text ?? "").TrimEnd(';', ' '), "$1"), @"\s+", " ").Trim();
        }

        /// <summary>
        /// Etichetta del blocco di ogni annotazione: il suo file, oppure «File A e B» quando la stessa annotazione (stesso
        /// tema e testo) c'è per più file nella voce: si scrive una volta sola per tutti.
        /// </summary>
        private static Dictionary<NoteEntry, string> MergedLabels(List<NoteEntry> list, string voce)
        {
            var res = list.ToDictionary(e => e, e => e.File ?? "");
            if (NoFileVoci.Contains(voce)) return res;
            foreach (var g in list.Where(e => (e.File ?? "").Length > 0).GroupBy(e => (e.Theme ?? "") + "\u0001" + SameTextKey(e)))
            {
                var files = g.Select(e => e.File).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (files.Count < 2) continue;
                string label = JoinLabels(files);
                foreach (NoteEntry e in g) res[e] = label;
            }
            return res;
        }

        /// <summary>«File URS», «File MEP» → «File URS e MEP» (in ordine dei file).</summary>
        public static string JoinLabels(IEnumerable<string> files)
        {
            var l = files.Where(f => !string.IsNullOrEmpty(f)).OrderBy(f => FileRank(f)).ToList();
            if (l.Count <= 1) return l.FirstOrDefault() ?? "";
            return l.All(f => f.StartsWith("File ", StringComparison.Ordinal))
                ? "File " + string.Join(", ", l.Take(l.Count - 1).Select(f => f.Substring(5))) + " e " + l.Last().Substring(5)
                : string.Join(", ", l.Take(l.Count - 1)) + " e " + l.Last();
        }

        /// <summary>L'etichetta di un blocco («File URS e MEP», «File ARC») comprende il file <paramref name="file"/>.</summary>
        public static bool LabelHas(string label, string file)
        {
            label = (label ?? "").Trim(); file = (file ?? "").Trim();
            if (string.Equals(label, file, StringComparison.OrdinalIgnoreCase)) return true;
            if (!label.StartsWith("File ", StringComparison.Ordinal) || !file.StartsWith("File ", StringComparison.Ordinal)) return false;
            string want = file.Substring(5).Trim();
            return System.Text.RegularExpressions.Regex.Split(label.Substring(5), @"\s*,\s*|\s+e\s+")
                .Any(x => string.Equals(x.Trim(), want, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Tema «gruppo in fondo»: finisce con i due punti (es. «Codifica X:»).</summary>
        public static bool IsTrailingGroup(string theme)
        {
            return !string.IsNullOrEmpty(theme) && theme.TrimEnd().EndsWith(":", StringComparison.Ordinal);
        }

        /// <summary>Testo con le note messe dall'utente («^2») trasformate in numeri in apice, in quel punto.</summary>
        private static void AddMarked(List<TextRun> runs, string text, string color = "", bool uncolor = false)
        {
            int at = 0;
            color = color ?? "";
            uncolor = uncolor && color.Length == 0;
            foreach (System.Text.RegularExpressions.Match m in NoteEntry.RxMark.Matches(text))
            {
                if (m.Index > at) runs.Add(new TextRun(text.Substring(at, m.Index - at)) { Color = color, Uncolor = uncolor });
                runs.Add(new TextRun(m.Groups[1].Value, true));
                at = m.Index + m.Length;
            }
            if (at < text.Length) runs.Add(new TextRun(text.Substring(at)) { Color = color, Uncolor = uncolor });
        }

        /// <summary>
        /// Testo dei pezzi per l'anteprima: numeri in apice tra \u0001 e \u0002, testo colorato tra \u0003RRGGBB e \u0004.
        /// </summary>
        public static string Marked(IEnumerable<TextRun> runs)
        {
            var sb = new StringBuilder();
            foreach (TextRun r in runs)
            {
                if (r.Text.Length == 0) continue;
                bool sup = r.Superscript || ChecklistXlsx.IsSuperscriptProps(r.RawProps);
                string color = (r.Color ?? "").Length > 0 ? r.Color : ChecklistXlsx.ColorOf(r.RawProps);
                if (sup) sb.Append('\u0001').Append(r.Text).Append('\u0002');
                else if (color.Length == 6) sb.Append('\u0003').Append(color).Append(r.Text).Append('\u0004');   // testo colorato
                else sb.Append(r.Text);
            }
            return sb.ToString();
        }

        /// <summary>Note (colonna N) richiamate dalle annotazioni della voce: «1 testo», separate da una riga vuota.</summary>
        /// <summary>Numeri delle note già scritti all'inizio di una riga del testo («1 Gli ID…»): non si ripetono.</summary>
        public static HashSet<int> NotesIn(string text)
        {
            var set = new HashSet<int>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text ?? "", @"(?m)^\s*(\d{1,2})\s+\S"))
                set.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            return set;
        }

        /// <summary>Testo della nota «n» scritto nella cella delle note («n testo»), o vuoto.</summary>
        public static string NoteTextIn(string cell, int n)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(cell ?? "",
                @"(?m)^\s*" + n.ToString(CultureInfo.InvariantCulture) + @"\s+(.+?)\s*$");
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        /// <summary>Numero e testo di una nota (aggiunta o sostituita).</summary>
        public void SetNoteText(int n, string text)
        {
            Notes.RemoveAll(x => x.Number == n && string.IsNullOrEmpty(x.Voce));
            Notes.Add(new FootNote { Number = n, Text = text ?? "" });
        }

        public List<TextRun> ComposeNotes(string voce, Func<NoteEntry, bool> filter = null, HashSet<int> already = null)
        {
            var runs = new List<TextRun>();
            var numbers = Entries.Where(e => e.Voce == voce && (filter == null || filter(e))).SelectMany(e => e.AllNotes()).Distinct()
                .Where(n => already == null || !already.Contains(n)).OrderBy(n => n);
            foreach (int n in numbers)
            {
                string t = NoteText(n, voce);   // testo per questa voce (es. rimando) o quello generale
                if (t.Length == 0) continue;
                if (runs.Count > 0) runs.Add(new TextRun("\n\n"));
                runs.Add(new TextRun(n.ToString(CultureInfo.InvariantCulture), true));
                runs.Add(new TextRun(" "));
                runs.AddRange(NoteRuns(t));
            }
            return runs;
        }

        private static readonly System.Text.RegularExpressions.Regex RxNoteRef = new System.Text.RegularExpressions.Regex(
            @"(?i)\bnot[ae]\s+(\d{1,2})(?:\s*(?:,|e|ed)\s*(\d{1,2}))*(?!\d)");

        /// <summary>Testo di una nota: i numeri delle note a cui rimanda («Vedasi nota 2 …», «note 2 e 3») in grassetto.</summary>
        public static List<TextRun> NoteRuns(string text)
        {
            var runs = new List<TextRun>();
            text = text ?? "";
            var bold = new List<System.Text.RegularExpressions.Capture>();
            foreach (System.Text.RegularExpressions.Match m in RxNoteRef.Matches(text))
            {
                bold.Add(m.Groups[1]);
                foreach (System.Text.RegularExpressions.Capture c in m.Groups[2].Captures) bold.Add(c);
            }
            int pos = 0;
            foreach (var c in bold.OrderBy(c => c.Index))
            {
                if (c.Index > pos) runs.Add(new TextRun(text.Substring(pos, c.Index - pos)));
                runs.Add(new TextRun(c.Value) { Bold = true });
                pos = c.Index + c.Length;
            }
            if (pos < text.Length) runs.Add(new TextRun(text.Substring(pos)));
            return runs;
        }

        /// <summary>Problema trovato dalla verifica delle note: voce e descrizione.</summary>
        public sealed class NoteIssue { public string Voce = ""; public int Number; public string Text = ""; }

        private static readonly System.Text.RegularExpressions.Regex RxNoteRefPoint = new System.Text.RegularExpressions.Regex(
            @"(?i)\bnot[ae]\s+(\d{1,2})(?:\s*(?:,|e|ed)\s*(\d{1,2}))*(?!\d)(?:[^\n]{0,40}?\b(?:punt[oi]|voce|voci)\s+(\d+(?:\.\d+)*))?");

        /// <summary>
        /// Verifica di coerenza delle note di tutta la checklist (Excel + annotazioni del plugin non ancora scritte):
        /// note scritte ma non richiamate da nessun numero in apice nei commenti, numeri in apice senza la nota,
        /// rimandi («Vedasi nota 2 al punto 10.1») a una voce che non c'è o che non ha quella nota.
        /// «unreadable» = voci in cui con l'Excel aperto non si sono potuti leggere gli apici (non verificate).
        /// </summary>
        public List<NoteIssue> CheckNotes(ChecklistXlsx x, out int unreadable)
        {
            unreadable = 0;
            var res = new List<NoteIssue>();
            var available = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);   // note con un testo, per voce
            var texts = new Dictionary<string, List<Tuple<int, string>>>(StringComparer.Ordinal);   // testi delle note, per voce
            var used = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            var usedByPlugin = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);   // dalle annotazioni salvate
            var readable = new HashSet<string>(StringComparer.Ordinal);
            var items = x.Items.Where(i => !string.IsNullOrWhiteSpace(i.Id)).GroupBy(i => i.Id, StringComparer.Ordinal).Select(g => g.First()).ToList();
            foreach (ChecklistItem item in items)
            {
                string voce = item.Id;
                bool replace = IsReplace(voce);
                string key = item.Row.ToString(CultureInfo.InvariantCulture) + "|M";
                bool ok = x.Live == null || (x.LiveReliable != null && x.LiveReliable.Contains(key));
                if (ok) readable.Add(voce);
                var u = new HashSet<int>();
                if (!replace)
                    foreach (TextRun r in x.GetRunsRich(item.Row, "M"))
                    {
                        string t = (r.Text ?? "").Trim();
                        if ((r.Superscript || ChecklistXlsx.IsSuperscriptProps(r.RawProps)) && System.Text.RegularExpressions.Regex.IsMatch(t, @"^\d{1,2}$"))
                            u.Add(int.Parse(t, CultureInfo.InvariantCulture));
                    }
                var mine = Entries.Where(e => e.Voce == voce).SelectMany(e => e.AllNotes()).Distinct().ToList();
                foreach (int n in mine) u.Add(n);
                used[voce] = u;
                usedByPlugin[voce] = new HashSet<int>(mine);
                // testi: quelli nella cella (tranne la parte del plugin, che si riscrive) e quelli del plugin
                var list = new List<Tuple<int, string>>();
                string cell = replace ? "" : Plain(x.GetRuns(item.Row, "N"));
                string previous = GetGenerated(voce + "|N");
                if (previous.Length > 0 && cell.EndsWith(previous, StringComparison.Ordinal)) cell = cell.Substring(0, cell.Length - previous.Length);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(cell, @"(?m)^[ \t]*(\d{1,2})[ \t]+(\S[^\r\n]*)"))
                    list.Add(Tuple.Create(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Groups[2].Value.Trim()));
                foreach (int n in mine)
                {
                    string t = NoteText(n, voce);
                    if (t.Length > 0 && !list.Any(p => p.Item1 == n)) list.Add(Tuple.Create(n, t));
                }
                texts[voce] = list;
                available[voce] = new HashSet<int>(list.Select(p => p.Item1));
            }
            foreach (ChecklistItem item in items)
            {
                string voce = item.Id;
                if (readable.Contains(voce))
                {
                    foreach (int n in available[voce].Where(n => !used[voce].Contains(n)).OrderBy(n => n))
                        res.Add(new NoteIssue { Voce = voce, Number = n, Text = L.F("Nota {0} scritta ma non richiamata nei commenti (nessun {0} in apice).", n) });
                    foreach (int n in used[voce].Where(n => !available[voce].Contains(n)).OrderBy(n => n))
                        res.Add(new NoteIssue { Voce = voce, Number = n, Text = L.F("Nota {0} richiamata nei commenti ma senza testo nelle note.", n) });
                }
                else
                {
                    // apici dell'Excel non letti: si verificano comunque le annotazioni salvate nel plugin (note senza testo,
                    // note scritte che nessuna annotazione del plugin richiama); solo il testo a mano resta non verificato
                    foreach (int n in usedByPlugin[voce].Where(n => !available[voce].Contains(n)).OrderBy(n => n))
                        res.Add(new NoteIssue { Voce = voce, Number = n, Text = L.F("Nota {0} richiamata nei commenti ma senza testo nelle note.", n) });
                    if (available[voce].Any(n => !usedByPlugin[voce].Contains(n))) unreadable++;
                }
                foreach (var p in texts[voce])
                    foreach (System.Text.RegularExpressions.Match m in RxNoteRefPoint.Matches(p.Item2))
                    {
                        string target = m.Groups[3].Success ? m.Groups[3].Value.TrimEnd('.') : voce;
                        var nums = new List<int> { int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) };
                        foreach (System.Text.RegularExpressions.Capture c in m.Groups[2].Captures) nums.Add(int.Parse(c.Value, CultureInfo.InvariantCulture));
                        if (!available.ContainsKey(target))
                        {
                            res.Add(new NoteIssue { Voce = voce, Number = p.Item1, Text = L.F("Nota {0}: rimanda alla voce {1}, che nella checklist non c'è.", p.Item1, target) });
                            continue;
                        }
                        foreach (int n in nums)
                        {
                            if (target == voce && n == p.Item1) continue;
                            if (!available[target].Contains(n))
                                res.Add(new NoteIssue { Voce = voce, Number = p.Item1, Text = target == voce
                                    ? L.F("Nota {0}: rimanda alla nota {1}, che in questa voce non c'è.", p.Item1, n)
                                    : L.F("Nota {0}: rimanda alla nota {1} della voce {2}, che lì non c'è.", p.Item1, n, target) });
                        }
                    }
            }
            return res;
        }

        /// <summary>Nota già scritta nella cella con lo stesso numero ma un testo diverso da quello del plugin.</summary>
        public sealed class NoteConflict { public string Voce = ""; public int Number; public string InCell = ""; public string Ours = ""; }

        /// <summary>Note da sostituire nella cella (confermate dall'utente): «voce|numero». Vale per la prossima scrittura.</summary>
        [IgnoreDataMember] public HashSet<string> ApprovedNoteReplace = new HashSet<string>();

        private static string NormNote(string s)
        {
            return System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim().TrimEnd('.', ';').Trim();
        }

        /// <summary>
        /// Prima di scrivere: note che nella cella delle note ci sono già (scritte a mano o ritoccate) con lo stesso numero
        /// ma un testo diverso. Senza conferma restano come sono (il plugin non le ripete).
        /// </summary>
        public List<NoteConflict> NoteConflicts(ChecklistXlsx x)
        {
            var res = new List<NoteConflict>();
            foreach (string voce in Voci())
            {
                ChecklistItem item = x.Items.FirstOrDefault(i => i.Id == voce);
                if (item == null || IsReplace(voce)) continue;
                string cell = Plain(x.GetRuns(item.Row, "N"));
                string previous = GetGenerated(voce + "|N");
                // il testo del plugin ancora uguale si riscrive comunque con il testo nuovo: conta solo il resto
                string kept = previous.Length > 0 && cell.EndsWith(previous, StringComparison.Ordinal) ? cell.Substring(0, cell.Length - previous.Length) : cell;
                foreach (int n in Entries.Where(e => e.Voce == voce).SelectMany(e => e.AllNotes()).Distinct().OrderBy(n => n))
                {
                    string ours = NoteText(n, voce), there = NoteTextIn(kept, n);
                    if (ours.Length == 0 || there.Length == 0 || NormNote(ours) == NormNote(there)) continue;
                    res.Add(new NoteConflict { Voce = voce, Number = n, InCell = there, Ours = ours });
                }
            }
            return res;
        }

        /// <summary>Sostituisce al loro posto le note confermate (stesso numero, testo nuovo). True se ha cambiato qualcosa.</summary>
        private bool ReplaceNotes(ref List<TextRun> runs, string voce)
        {
            if (ApprovedNoteReplace == null || ApprovedNoteReplace.Count == 0) return false;
            bool any = false;
            foreach (string k in ApprovedNoteReplace.Where(k => k.StartsWith(voce + "|", StringComparison.Ordinal)).ToList())
            {
                int n;
                if (!int.TryParse(k.Substring(voce.Length + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) continue;
                string ours = NoteText(n, voce);
                if (ours.Length == 0) continue;
                string plain = Plain(runs);
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(plain,
                    @"(?m)^[ \t]*" + n.ToString(CultureInfo.InvariantCulture) + @"[ \t]+(\S[^\r\n]*?)[ \t]*\r?$");
                if (!m.Success) continue;
                runs = Splice(runs, m.Groups[1].Index, m.Groups[1].Length, NoteRuns(ours));
                any = true;
            }
            return any;
        }

        public static string Plain(IEnumerable<TextRun> runs) { return string.Concat(runs.Select(r => r.Text)); }

        // ------------------------------------------------------------------ scrittura nella checklist

        /// <summary>
        /// Scrive le annotazioni nella checklist: per ogni voce il testo composto va IN CODA a quello che c'è nella cella
        /// (il testo scritto a mano resta sempre). Il testo che il plugin aveva aggiunto la volta prima, se è ancora
        /// in fondo alla cella così com'era, si sostituisce con quello nuovo (così un elemento aggiunto dopo entra nel
        /// suo gruppo); se l'utente l'ha modificato a mano, diventa testo suo e si aggiungono solo le annotazioni nuove.
        /// </summary>
        /// <summary>Annotazioni a cui l'utente ha confermato di aver tolto il colore nell'Excel (vale per la prossima scrittura).</summary>
        [IgnoreDataMember] public HashSet<NoteEntry> ApprovedUncolor = new HashSet<NoteEntry>();

        /// <summary>
        /// Prima di scrivere: annotazioni colorate (es. rosse = provvisorie) che nell'Excel risultano tornate normali.
        /// Non si cambia niente: la decisione è dell'utente (può essere una scrittura precedente non finita).
        /// </summary>
        public List<NoteEntry> UncolorCandidates(ChecklistXlsx x)
        {
            var res = new List<NoteEntry>();
            foreach (string voce in Voci())
            {
                ChecklistItem item = x.Items.FirstOrDefault(i => i.Id == voce);
                if (item == null || IsReplace(voce)) continue;
                string existingText = Plain(x.GetRuns(item.Row, "M"));
                string previous = GetGenerated(voce + "|M");
                if (previous.Length == 0 || !existingText.EndsWith(previous, StringComparison.Ordinal)) continue;
                AdoptColors(x, item.Row, existingText, existingText.Length - previous.Length, voce, res);
            }
            return res;
        }

        /// <summary>«Ricarica»: i colori messi a mano nell'Excel sul testo del plugin diventano quelli delle annotazioni.</summary>
        public List<NoteEntry> AdoptExcelColors(ChecklistXlsx x)
        {
            var res = new List<NoteEntry>();
            foreach (string voce in Voci())
            {
                ChecklistItem item = x.Items.FirstOrDefault(i => i.Id == voce);
                if (item == null || IsReplace(voce)) continue;
                string existingText = Plain(x.GetRuns(item.Row, "M"));
                string previous = GetGenerated(voce + "|M");
                if (previous.Length == 0 || !existingText.EndsWith(previous, StringComparison.Ordinal)) continue;
                AdoptColors(x, item.Row, existingText, existingText.Length - previous.Length, voce, null, res);
            }
            return res;
        }

        public string WriteTo(ChecklistXlsx x, out int voci)
        {
            voci = 0;
            var log = new StringBuilder();
            if (Removed == null) Removed = new List<string>();
            var removedVoci = Removed.Select(r => r.Split('\t')[0]);
            foreach (string voce in Voci().Union(removedVoci).ToList())
            {
                ChecklistItem item = x.Items.FirstOrDefault(i => i.Id == voce);
                if (item == null) { log.AppendLine(L.F("voce {0} non trovata nel foglio", voce)); continue; }
                bool any = false;
                bool replace = IsReplace(voce);
                any |= WriteCell(x, item.Row, voce, "M", replace, (f, kept) => Compose(voce, e => (f == null || f(e)) && !AlreadyIn(kept, e)));
                any |= WriteCell(x, item.Row, voce, "N", replace, (f, kept) => ComposeNotes(voce, f, NotesIn(kept)));
                string esito = Outcome(voce);
                if (esito.Length > 0) { x.SetText(item.Row, "K", esito); any = true; }
                if (any)
                {
                    x.SetDate(item.Row, "L", DateTime.Today);
                    voci++;
                }
            }
            foreach (NoteEntry e in Entries) { e.Written = true; e.OldText = ""; e.Uncolor = false; }
            if (ApprovedUncolor != null) ApprovedUncolor.Clear();
            if (ApprovedNoteReplace != null) ApprovedNoteReplace.Clear();
            Removed.Clear();
            Replace.Clear();   // la sostituzione vale una volta: dopo, il testo corretto a mano resta
            return log.ToString();
        }

        private bool WriteCell(ChecklistXlsx x, int row, string voce, string col, bool replace,
            Func<Func<NoteEntry, bool>, string, List<TextRun>> compose)
        {
            string key = voce + "|" + col;
            if (replace)
            {
                // «sostituisci»: la cella diventa solo il testo delle annotazioni (quello che c'era si perde)
                List<TextRun> all = compose(null, "");
                string allText = Plain(all);
                if (allText.Length == 0) return false;
                SetCell(x, row, col, all);
                SetGenerated(key, allText);
                return true;
            }
            List<TextRun> existing = x.GetRuns(row, col);
            string existingText = Plain(existing);
            string previous = GetGenerated(key);
            List<TextRun> added;
            if (col == "M" && HasChanges(voce) && FullyCovered(existingText, voce))
            {
                // nella cella c'è solo testo di annotazioni del plugin (anche acquisite dal testo a mano): si ricompone
                // tutta come se l'avesse scritta il plugin (blocchi per file, temi raccolti), e da qui in poi è sua.
                // Prima i colori messi a mano nell'Excel diventano quelli delle annotazioni (così restano).
                try { AdoptColors(x, row, existingText, 0, voce); } catch (Exception ex) { Log.Error("Colori nell'Excel", ex); }
                List<TextRun> all = Compose(voce, null, true);
                string allText = Plain(all);
                if (allText.Length > 0)
                {
                    bool differs = allText != existingText;
                    if (differs)
                    {
                        SetCell(x, row, col, all);
                        Log.Write("Checklist", L.F("voce {0}: commenti tutti di annotazioni, ricomposti per intero", voce));
                    }
                    SetGenerated(key, allText);
                    foreach (NoteEntry n in Entries.Where(q => q.Voce == voce)) n.Hand = false;
                    return differs;
                }
            }
            if (previous.Length > 0 && existingText.EndsWith(previous, StringComparison.Ordinal))
            {
                // colori cambiati a mano nell'Excel sul testo del plugin: diventano il colore delle annotazioni
                if (col == "M") AdoptColors(x, row, existingText, existingText.Length - previous.Length, voce);
                // il testo del plugin è ancora lì, uguale: si toglie e si riscrive tutto (gruppi aggiornati)
                existing = Cut(existing, existingText.Length - previous.Length);
                if (col == "M") ReplaceEdited(ref existing, voce, true);
                // eliminate nel plugin ma scritte nella parte dell'utente (es. acquisite dal testo a mano): si tolgono da lì
                if (col == "M") RemoveGone(ref existing, voce);
                if (col == "N") ReplaceNotes(ref existing, voce);   // note con lo stesso numero e testo diverso: confermate   // acquisite dal testo a mano e corrette: al loro posto
                added = compose(null, Plain(existing));
                if (Plain(added).Length == 0)
                {
                    // nessuna annotazione rimasta nella voce (spostate o eliminate): resta solo il testo dell'utente
                    SetCell(x, row, col, Cut(existing, Plain(existing).TrimEnd().Length));
                    SetGenerated(key, "");
                    return true;
                }
            }
            else if (previous.Length > 0)
            {
                // modificato a mano: resta, si aggiunge solo il nuovo; le annotazioni modificate si correggono al loro posto
                HashSet<NoteEntry> fixedHere = col == "M" ? ReplaceEdited(ref existing, voce) : new HashSet<NoteEntry>();
                bool removedHere = col == "M" && RemoveGone(ref existing, voce);
                removedHere |= col == "N" && ReplaceNotes(ref existing, voce);
                existingText = Plain(existing);
                // il blocco del file c'è già nel testo (es. «File ARC - …» e poi «File MEP - …» scritto a mano): le
                // annotazioni nuove di quel file vanno in fondo al suo blocco, non in un secondo «File ARC - » sotto
                HashSet<NoteEntry> merged = col == "M" ? MergeIntoFileBlocks(ref existing, voce, e => !e.Written && !fixedHere.Contains(e)) : new HashSet<NoteEntry>();
                existingText = Plain(existing);
                added = compose(e => !e.Written && !fixedHere.Contains(e) && !merged.Contains(e), existingText);
                if ((fixedHere.Count > 0 || removedHere || merged.Count > 0) && Plain(added).Length == 0) { SetCell(x, row, col, existing); return true; }
            }
            else
            {
                bool notesFixed = col == "N" && ReplaceNotes(ref existing, voce);
                // nessun testo del plugin nella cella: le annotazioni eliminate nel plugin ma presenti nel testo a mano
                // (acquisite dall'Excel) si tolgono da lì
                notesFixed |= col == "M" && RemoveGone(ref existing, voce);
                HashSet<NoteEntry> merged = col == "M" ? MergeIntoFileBlocks(ref existing, voce, null) : new HashSet<NoteEntry>();
                notesFixed |= merged.Count > 0;
                added = compose(e => !merged.Contains(e), Plain(existing));
                if (notesFixed && Plain(added).Length == 0) { SetCell(x, row, col, Cut(existing, Plain(existing).TrimEnd().Length)); return true; }
            }
            string addedText = Plain(added);
            if (addedText.Length == 0) return false;
            string before = Plain(existing);
            var result = new List<TextRun>(existing);
            if (before.Trim().Length > 0)
            {
                // separatore: una riga vuota dopo il testo scritto a mano
                string trimmed = before.TrimEnd();
                result = Cut(existing, trimmed.Length);
                var sep = new TextRun("\n\n");
                result.Add(sep);
                string generated = "\n\n" + addedText;
                result.AddRange(added);
                SetCell(x, row, col, result);
                SetGenerated(key, generated);
                return true;
            }
            SetCell(x, row, col, added);
            SetGenerated(key, addedText);
            return true;
        }

        /// <summary>Scrive la cella; nella colonna delle note con i numeri delle note a inizio riga in apice rosso.</summary>
        private static void SetCell(ChecklistXlsx x, int row, string col, List<TextRun> runs)
        {
            x.SetRuns(row, col, col == "N" ? NoteNumbersAtLineStart(runs) : runs);
        }

        private static readonly System.Text.RegularExpressions.Regex RxNoteStart =
            new System.Text.RegularExpressions.Regex(@"(?m)^(\d{1,2})(?= )");

        /// <summary>
        /// Colonna delle note: ogni riga che comincia con il numero della nota («1 Gli ID …», «2 Vedasi nota …») ha quel
        /// numero in apice rosso e lo spazio dopo del colore normale, anche nel testo scritto a mano. Le riscritture
        /// della cella perdevano l'apice e il rosso del primo numero o li spostavano sullo spazio dopo.
        /// </summary>
        internal static List<TextRun> NoteNumbersAtLineStart(List<TextRun> runs)
        {
            if (runs == null || runs.Count == 0) return runs;
            string text = string.Concat(runs.Select(r => r.Text ?? "")).Replace("\r\n", "\n");
            if (text.Length != string.Concat(runs.Select(r => r.Text ?? "")).Length) return runs;   // a capo «\r\n»: si lascia com'è
            var nums = new List<int[]>();   // inizio, lunghezza
            foreach (System.Text.RegularExpressions.Match m in RxNoteStart.Matches(text)) nums.Add(new[] { m.Index, m.Length });
            if (nums.Count == 0) return runs;
            var cuts = new SortedSet<int>();
            foreach (int[] n in nums) { cuts.Add(n[0]); cuts.Add(n[0] + n[1]); cuts.Add(n[0] + n[1] + 1); }
            var res = new List<TextRun>();
            int pos = 0;
            foreach (TextRun r in runs)
            {
                string t = r.Text ?? "";
                int start = pos, end = pos + t.Length;
                int a = start;
                foreach (int c in cuts.Where(c => c > start && c < end).Concat(new[] { end }))
                {
                    if (c <= a) continue;
                    string piece = t.Substring(a - start, c - a);
                    int[] num = nums.FirstOrDefault(n => n[0] == a && n[1] == piece.Length);
                    bool isSpace = nums.Any(n => n[0] + n[1] == a) && piece == " ";
                    if (num != null)
                        res.Add(new TextRun(piece, true) { Color = "FF0000", Bold = r.Bold });
                    else if (isSpace)
                        res.Add(new TextRun(piece) { Uncolor = true });
                    else
                        res.Add(new TextRun(piece, r.Superscript) { RawProps = r.RawProps, Color = r.Color, Generated = r.Generated, Uncolor = r.Uncolor, Bold = r.Bold });
                    a = c;
                }
                pos = end;
            }
            return res;
        }

        /// <summary>
        /// L'annotazione c'è già nel testo che resta nella cella (scritto o ritoccato a mano): stesso testo, nel blocco
        /// dello stesso file («File ARC - …»). Così riscrivendo non si ripete.
        /// </summary>
        private bool AlreadyIn(string kept, NoteEntry e)
        {
            if (string.IsNullOrEmpty(kept)) return false;
            string t = NoteEntry.RxMark.Replace((e.Text ?? "").TrimEnd(';', ' '), "$1").Trim();
            if (t.Length < 8) return false;
            if (NoFileVoci.Contains(e.Voce)) return kept.IndexOf(t, StringComparison.Ordinal) >= 0;   // voci senza etichetta del file
            for (int at = kept.IndexOf(t, StringComparison.Ordinal); at >= 0; at = kept.IndexOf(t, at + 1, StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(e.File)) return true;
                // il file del blocco: l'ultima etichetta «File … - » prima del testo
                string before = kept.Substring(0, at);
                int label = before.LastIndexOf("File ", StringComparison.Ordinal);
                if (label < 0) continue;
                int dash = before.IndexOf(" - ", label, StringComparison.Ordinal);
                if (dash < 0) dash = before.IndexOf(" – ", label, StringComparison.Ordinal);
                string file = dash > label ? before.Substring(label, dash - label).Trim() : before.Substring(label).Trim();
                if (LabelHas(file, e.File)) return true;
            }
            return false;
        }

        /// <summary>
        /// Anteprima di una cella (M o N) senza scrivere niente: «kept» = testo che resta, «added» = testo che il plugin
        /// scriverà, «changed» = la prossima scrittura cambia la cella, «lost» = testo che con «sostituisci» si perde.
        /// Stessa logica di WriteCell.
        /// </summary>
        public void PreviewCell(ChecklistXlsx x, int row, string voce, string col, out string kept, out string added, out bool changed, out string lost)
        {
            // testi restituiti con i numeri in apice segnati (Marked), i confronti sul testo semplice come in WriteCell
            Func<Func<NoteEntry, bool>, string, List<TextRun>> compose = col == "N"
                ? (Func<Func<NoteEntry, bool>, string, List<TextRun>>)((f, k) => ComposeNotes(voce, f, NotesIn(k))) : ((f, k) => Compose(voce, e => (f == null || f(e)) && !AlreadyIn(k, e)));
            List<TextRun> existingRuns = x.GetRunsRich(row, col);
            string existing = Plain(existingRuns);
            string previous = GetGenerated(voce + "|" + col);
            lost = "";
            if (IsReplace(voce))
            {
                List<TextRun> all = compose(null, "");
                string allText = Plain(all);
                added = Marked(all);
                kept = allText.Length > 0 ? "" : Marked(existingRuns);
                lost = allText.Length > 0 ? Marked(existingRuns) : "";
                changed = allText.Length > 0 && allText != existing;
                return;
            }
            string addedPlain;
            if (col == "M" && HasChanges(voce) && FullyCovered(existing, voce))
            {
                List<TextRun> all = Compose(voce, null, true);
                if (Plain(all).Length > 0)
                {
                    changed = Plain(all) != existing;
                    // uguale a com'è: tutto «già nel file»; ricomposta: tutta come testo che verrà scritto
                    kept = changed ? "" : Marked(existingRuns);
                    added = changed ? Marked(all) : "";
                    return;
                }
            }
            if (previous.Length > 0 && existing.EndsWith(previous, StringComparison.Ordinal))
            {
                List<TextRun> keptRuns = Cut(existingRuns, existing.Length - previous.Length);
                bool gone = col == "M" && RemoveGone(ref keptRuns, voce);
                string keptPlain = Plain(keptRuns);
                List<TextRun> a = compose(null, keptPlain);
                addedPlain = Plain(a);
                kept = Marked(keptRuns);
                added = Marked(a);
                changed = gone || addedPlain.Length > 0 && (keptPlain.Trim().Length > 0 ? "\n\n" + addedPlain : addedPlain) != previous;
                if (gone && addedPlain.Length == 0) return;
            }
            else if (previous.Length > 0)
            {
                List<TextRun> runs = existingRuns;
                HashSet<NoteEntry> fixedHere = col == "M" ? ReplaceEdited(ref runs, voce) : new HashSet<NoteEntry>();
                bool removedHere = col == "M" && RemoveGone(ref runs, voce);
                HashSet<NoteEntry> merged = col == "M" ? MergeIntoFileBlocks(ref runs, voce, e => !e.Written && !fixedHere.Contains(e), false) : new HashSet<NoteEntry>();
                List<TextRun> a = compose(e => !e.Written && !fixedHere.Contains(e) && !merged.Contains(e), Plain(runs));
                addedPlain = Plain(a);
                kept = Marked(runs);
                added = Marked(a);
                changed = addedPlain.Length > 0 || fixedHere.Count > 0 || removedHere || merged.Count > 0;
                if (addedPlain.Length == 0) return;
            }
            else
            {
                List<TextRun> runs = existingRuns;
                bool gone = col == "M" && RemoveGone(ref runs, voce);
                HashSet<NoteEntry> merged = col == "M" ? MergeIntoFileBlocks(ref runs, voce, null, false) : new HashSet<NoteEntry>();
                gone |= merged.Count > 0;
                List<TextRun> a = compose(e => !merged.Contains(e), Plain(runs));
                addedPlain = Plain(a);
                kept = Marked(runs);
                added = Marked(a);
                changed = addedPlain.Length > 0 || gone;
                if (gone && addedPlain.Length == 0) return;
            }
            if (addedPlain.Length == 0) { kept = Marked(existingRuns); added = ""; changed = false; }
        }

        /// <summary>
        /// Colori messi a mano nell'Excel sul testo scritto dal plugin: se tutto il testo di un'annotazione (numeri delle
        /// note esclusi) ha lo stesso colore, quello diventa il suo colore; se è tornato normale si toglie (solo con lettura
        /// sicura della cella). Così alla
        /// riscrittura il colore resta e nel plugin si vede. Con l'Excel aperto solo se gli apici e i colori si sono letti.
        /// </summary>
        private void AdoptColors(ChecklistXlsx x, int row, string existingText, int start, string voce, List<NoteEntry> uncolorOnly = null, List<NoteEntry> adopted = null)
        {
            if (x.Live != null && x.LiveRuns == null) return;   // Excel aperto ma colori non letti: non si tocca niente
            List<TextRun> rich = x.GetRunsRich(row, "M");
            if (Plain(rich) != existingText) return;
            var color = new string[existingText.Length];
            var sup = new bool[existingText.Length];
            int p = 0;
            foreach (TextRun r in rich)
            {
                string c = (r.Color ?? "").Length > 0 ? r.Color : ChecklistXlsx.ColorOf(r.RawProps);
                bool s = r.Superscript || ChecklistXlsx.IsSuperscriptProps(r.RawProps);
                for (int i = 0; i < r.Text.Length; i++, p++) { color[p] = c; sup[p] = s; }
            }
            // il colore si può anche togliere solo se la formattazione della cella si è letta davvero (file salvato, o
            // Excel aperto con la cella letta senza errori); altrimenti si aggiunge soltanto
            bool sure = x.Live == null || x.LiveReliable != null && x.LiveReliable.Contains(row.ToString(CultureInfo.InvariantCulture) + "|M");
            string generated = existingText.Substring(start);
            foreach (NoteEntry e in Entries.Where(n => n.Voce == voce && n.Written))
            {
                string t = NoteEntry.RxMark.Replace((e.Text ?? "").TrimEnd(';', ' '), "$1");
                if (t.Trim().Length == 0) continue;
                int at = generated.IndexOf(t, StringComparison.Ordinal);
                if (at < 0 || generated.IndexOf(t, at + 1, StringComparison.Ordinal) >= 0) continue;   // assente o ripetuto
                var seen = new HashSet<string>();
                for (int i = start + at; i < start + at + t.Length; i++)
                    if (!sup[i] && !char.IsWhiteSpace(existingText[i])) seen.Add(color[i] ?? "");
                // colore uniforme messo a mano: si adotta; tornato normale a mano: si toglie, ma solo con lettura sicura
                if (seen.Count != 1) continue;
                string found = seen.First();
                string shortText = t.Length > 40 ? t.Substring(0, 40) + "…" : t;
                if (uncolorOnly != null)
                {
                    // solo l'elenco di quelle tornate normali (per chiedere all'utente), senza cambiare niente
                    if (found.Length == 0 && (e.Color ?? "").Length > 0 && sure) uncolorOnly.Add(e);
                    continue;
                }
                if (adopted != null)
                {
                    // solo i colori messi a mano (alla «Ricarica»): togliere il colore si decide scrivendo
                    if (found.Length == 6 && found != (e.Color ?? ""))
                    {
                        Log.Write("Checklist", L.F("voce {0}: colore {1} preso dall'Excel per «{2}»", voce, found, shortText) + " (Ricarica)");
                        e.Color = found; e.Uncolor = false; adopted.Add(e);
                    }
                    continue;
                }
                if (found.Length == 6 && found != (e.Color ?? ""))
                {
                    Log.Write("Checklist", L.F("voce {0}: colore {1} preso dall'Excel per «{2}»", voce, found, shortText));
                    e.Color = found;
                }
                else if (found.Length == 0 && (e.Color ?? "").Length > 0 && sure && (ApprovedUncolor == null || !ApprovedUncolor.Contains(e)))
                {
                    // non confermato dall'utente (es. scrittura precedente interrotta): il colore resta e si rimette
                    Log.Write("Checklist", L.F("voce {0}: nell'Excel senza colore, ma il colore resta (non confermato) per «{1}»", voce, shortText));
                }
                else if (found.Length == 0 && (e.Color ?? "").Length > 0 && sure)
                {
                    Log.Write("Checklist", L.F("voce {0}: colore tolto a mano nell'Excel per «{1}»", voce, shortText));
                    e.Color = "";
                }
            }
        }

        /// <summary>
        /// Annotazioni della voce modificate dopo essere state scritte: il vecchio testo, se compare una volta sola nella
        /// cella, si sostituisce lì con quello nuovo (l'annotazione resta al suo posto). Restituisce quelle corrette.
        /// </summary>
        private HashSet<NoteEntry> ReplaceEdited(ref List<TextRun> runs, string voce, bool onlyHand = false)
        {
            var done = new HashSet<NoteEntry>();
            foreach (NoteEntry e in Entries.Where(x => x.Voce == voce && !x.Written && !string.IsNullOrEmpty(x.OldText) && (!onlyHand || x.Hand)))
            {
                // nella cella le note del testo («^2») sono solo il numero (in apice)
                string oldT = NoteEntry.RxMark.Replace(e.OldText.TrimEnd(';', ' '), "$1");
                if (oldT.Length == 0) continue;
                string plain = Plain(runs);
                int at = plain.IndexOf(oldT, StringComparison.Ordinal);
                if (at < 0 || plain.IndexOf(oldT, at + 1, StringComparison.Ordinal) >= 0) continue;   // assente o ripetuto: in coda come prima
                var newRuns = new List<TextRun>();
                AddMarked(newRuns, (e.Text ?? "").TrimEnd(';', ' '), e.Color, e.Uncolor || !e.Written);
                foreach (TextRun t in newRuns) t.Generated = true;
                runs = Splice(runs, at, oldT.Length, newRuns);
                done.Add(e);
            }
            return done;
        }

        /// <summary>
        /// Il testo della cella dei commenti è fatto solo di annotazioni della voce (del plugin o acquisite dal testo a
        /// mano), dei loro temi e titoli di file, delle eliminate da togliere e di punteggiatura/numeri delle note?
        /// Allora si può ricomporre tutta senza perdere niente. Basta una parola d'altro per lasciarla com'è.
        /// </summary>
        /// <summary>
        /// Nella voce c'è qualcosa da scrivere (annotazioni nuove, modificate, da ricolorare o eliminate)? Senza, la
        /// cella non si ricompone: niente riscrittura e niente data per voci che il plugin non ha toccato.
        /// </summary>
        private bool HasChanges(string voce)
        {
            if (Entries.Any(e => e.Voce == voce && (!e.Written || !string.IsNullOrEmpty(e.OldText) || e.Uncolor))) return true;
            return Removed != null && Removed.Any(r => r.StartsWith(voce + "\t", StringComparison.Ordinal));
        }

        private bool FullyCovered(string cell, string voce)
        {
            if (string.IsNullOrWhiteSpace(cell) || IsReplace(voce)) return false;
            var mine = Entries.Where(e => e.Voce == voce).ToList();
            if (!mine.Any(e => e.Written)) return false;
            string rest = cell;
            Func<string, bool> cut = t =>
            {
                t = (t ?? "").Trim().TrimEnd(';', ' ');
                if (t.Length == 0) return true;
                int at = rest.IndexOf(t, StringComparison.Ordinal);
                if (at < 0) return false;
                rest = rest.Substring(0, at) + " " + rest.Substring(at + t.Length);
                return true;
            };
            // le scritte devono esserci tutte (com'erano scritte, prima di una modifica nel plugin); le nuove no
            foreach (string t in mine.Where(x => x.Written).Select(x => string.IsNullOrEmpty(x.OldText) ? x.Text : x.OldText).OrderByDescending(y => (y ?? "").Length))
                if (!cut(NoteEntry.RxMark.Replace((t ?? "").TrimEnd(';', ' '), "$1"))) return false;   // testo cambiato a mano: no
            if (Removed != null)
                foreach (string r in Removed)
                {
                    int tab = r.IndexOf('\t');
                    if (tab > 0 && r.Substring(0, tab) == voce) cut(NoteEntry.RxMark.Replace(r.Substring(tab + 1).TrimEnd(';', ' '), "$1"));
                }
            foreach (string th in mine.Select(e => e.Theme ?? "").Where(t => t.Length > 0).Distinct().OrderByDescending(t => t.Length))
                while (rest.IndexOf(th.Trim(), StringComparison.Ordinal) >= 0 && cut(th)) { }
            rest = RxFileBlock.Replace(rest, " ");
            return !System.Text.RegularExpressions.Regex.IsMatch(rest, @"[^\s;:,.()\[\]\-–\d]");
        }

        private static readonly System.Text.RegularExpressions.Regex RxFileBlock = new System.Text.RegularExpressions.Regex(
            @"(?m)^[ \t]*(File [A-Za-z0-9_.\-]{1,20}?)(?:[ \t]+[-–]|[ \t]*:|[ \t]*(?=\r?\n)|[ \t]*$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// Annotazioni nuove di un file il cui blocco («File ARC - …») è già nel testo della cella fuori dalla parte del
        /// plugin (scritto o ritoccato a mano): vanno in fondo a quel blocco (prima della riga vuota o del blocco di un
        /// altro file), non in un secondo blocco dello stesso file sotto. Da lì in poi stanno nella parte dell'utente
        /// (come le acquisite dal testo a mano: modifiche ed eliminazioni si fanno al loro posto). «mark» = false per
        /// l'anteprima (non cambia le annotazioni).
        /// </summary>
        private HashSet<NoteEntry> MergeIntoFileBlocks(ref List<TextRun> runs, string voce, Func<NoteEntry, bool> filter, bool mark = true)
        {
            var done = new HashSet<NoteEntry>();
            if (NoFileVoci.Contains(voce)) return done;
            string start = Plain(runs);
            var list = Entries.Where(e => e.Voce == voce && (e.File ?? "").Length > 0 && !(e.Hand && (e.Written || !string.IsNullOrEmpty(e.OldText)))
                && (filter == null || filter(e)) && !AlreadyIn(start, e)).OrderBy(e => e.Order).ToList();
            foreach (var g in list.GroupBy(e => e.File).OrderBy(k => FileRank(k.Key)))
            {
                string plain = Plain(runs);
                var heads = RxFileBlock.Matches(plain).Cast<System.Text.RegularExpressions.Match>().ToList();
                var mine = heads.LastOrDefault(m => string.Equals(m.Groups[1].Value.Trim(), g.Key, StringComparison.OrdinalIgnoreCase));
                if (mine == null) continue;
                int from = mine.Index + mine.Length;
                var next = heads.FirstOrDefault(m => m.Index > mine.Index);
                int end = next != null ? next.Index : plain.Length;
                int blank = plain.IndexOf("\n\n", from, StringComparison.Ordinal);
                if (blank >= 0 && blank < end) end = blank;
                int at = end;
                while (at > from && char.IsWhiteSpace(plain[at - 1])) at--;
                var members = new HashSet<NoteEntry>(g);
                List<TextRun> parts = Compose(voce, e => members.Contains(e));
                // senza «File X - » davanti: è già quello del blocco
                string head = g.Key + " - ";
                if (parts.Count > 0 && parts[0].Text == head) parts.RemoveAt(0);
                if (Plain(parts).Trim().Length == 0) continue;
                char last = at > 0 ? plain[at - 1] : ' ';
                string sep = at == from ? " " : last == ';' || last == ':' ? " " : "; ";
                var ins = new List<TextRun> { new TextRun(sep) { Generated = true } };
                ins.AddRange(parts);
                runs = Splice(runs, at, 0, ins);
                foreach (NoteEntry e in g) { done.Add(e); if (mark) e.Hand = true; }
                if (mark) Log.Write("Checklist", L.F("voce {0}: {1} annotazioni aggiunte in fondo al blocco «{2}» già nella cella", voce, g.Count(), g.Key));
            }
            return done;
        }

        /// <summary>
        /// Cella ritoccata a mano: i testi delle annotazioni spostate o eliminate si tolgono (se compaiono una volta sola),
        /// con il «;» e lo spazio che li seguono.
        /// </summary>
        private bool RemoveGone(ref List<TextRun> runs, string voce)
        {
            if (Removed == null || Removed.Count == 0) return false;
            bool any = false;
            foreach (string r in Removed)
            {
                int tab = r.IndexOf('\t');
                if (tab < 0 || r.Substring(0, tab) != voce) continue;
                string t = NoteEntry.RxMark.Replace(r.Substring(tab + 1).TrimEnd(';', ' '), "$1");
                if (t.Length == 0) continue;
                string plain = Plain(runs);
                int at = plain.IndexOf(t, StringComparison.Ordinal);
                if (at < 0 || plain.IndexOf(t, at + 1, StringComparison.Ordinal) >= 0) continue;
                int end = at + t.Length, digits = 0;
                while (end < plain.Length && digits < 2 && char.IsDigit(plain[end])) { end++; digits++; }   // numero della nota
                if (end < plain.Length && plain[end] == ';') end++;
                if (end < plain.Length && plain[end] == ' ') end++;
                runs = Splice(runs, at, end - at, new List<TextRun>());
                any = true;
            }
            return any;
        }

        /// <summary>Sostituisce «length» caratteri dalla posizione «at» con dei pezzi di testo (formattazione del primo pezzo toccato).</summary>
        private static List<TextRun> Splice(List<TextRun> runs, int at, int length, List<TextRun> text)
        {
            var res = new List<TextRun>();
            int pos = 0, end = at + length;
            bool inserted = false;
            foreach (TextRun r in runs)
            {
                int rs = pos, re = pos + r.Text.Length;
                pos = re;
                if (re <= at || rs >= end && inserted) { res.Add(r); continue; }
                if (rs < at) res.Add(new TextRun { Text = r.Text.Substring(0, at - rs), Superscript = r.Superscript, RawProps = r.RawProps });
                if (!inserted)
                {
                    foreach (TextRun t in text)
                        res.Add(new TextRun { Text = t.Text, Superscript = t.Superscript, Color = t.Color, Generated = t.Generated, Bold = t.Bold,
                            RawProps = t.Superscript || t.Bold || (t.Color ?? "").Length > 0 ? null : r.RawProps });
                    inserted = true;
                }
                if (re > end) res.Add(new TextRun { Text = r.Text.Substring(end - rs), Superscript = r.Superscript, RawProps = r.RawProps });
            }
            if (!inserted) res.AddRange(text);
            return res;
        }

        /// <summary>I primi «length» caratteri dei pezzi di testo (con la loro formattazione).</summary>
        private static List<TextRun> Cut(List<TextRun> runs, int length)
        {
            var res = new List<TextRun>();
            int left = Math.Max(0, length);
            foreach (TextRun r in runs)
            {
                if (left <= 0) break;
                if (r.Text.Length <= left) { res.Add(r); left -= r.Text.Length; }
                else { res.Add(new TextRun { Text = r.Text.Substring(0, left), Superscript = r.Superscript, RawProps = r.RawProps }); left = 0; }
            }
            return res;
        }
    }
}

namespace ModelProof
{
    /// <summary>Elemento scelto per la checklist: file, categoria (nome inglese di Revit) e ID.</summary>
    internal sealed class PickedElement
    {
        public string File = "";       // etichetta, es. «File ARC»
        public string Category = "";   // nome della categoria in Revit
        public long Id;
        public bool Linked;            // elemento di un file collegato (non del modello aperto)
    }

    /// <summary>Etichette dei file e nomi italiani delle categorie per il testo della checklist.</summary>
    internal static class ChecklistNaming
    {
        /// <summary>«File ARC», «File MEP», «File URS» dal nome del file (ruolo dalla descrizione se c'è, poi dal codice).
        /// Si cambiano con «etichette_file = URS: File URS ; ARC: File ARC ; IMP: File MEP» in [CHECKLIST].</summary>
        public static string FileLabel(string fileName, ProjectConfig cfg)
        {
            string role = null;
            if (cfg != null)
            {
                try
                {
                    ModelInfo info = Checker.Identify(fileName ?? "", cfg);
                    role = info.DescriptionRole ?? info.Role;
                }
                catch { }
            }
            if (role == null) return "File " + fileName;
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "URS", "File URS" }, { "ARC", "File ARC" }, { "IMP", "File MEP" } };
            ConfigSection s = cfg != null ? cfg.File.Find("CHECKLIST") : null;
            if (s != null)
                foreach (string part in s.Get("etichette_file", "").Split(';'))
                {
                    int i = part.IndexOf(':');
                    if (i > 0) labels[part.Substring(0, i).Trim()] = part.Substring(i + 1).Trim();
                }
            string label;
            return labels.TryGetValue(role, out label) ? label : "File " + role;
        }

        // singolari dei nomi italiani più comuni (quando c'è un solo elemento)
        /// <summary>Categorie che spesso mancano nell'elenco CATEGORIE delle regole: il nome del Revit italiano.</summary>
        private static readonly Dictionary<string, string> English = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Wall Sweeps", "estrusioni muro" },
            { "Electrical Circuits", "circuiti elettrici" }, { "Piping Systems", "sistemi di tubazioni" },
            { "Duct Systems", "sistemi di condotte" }, { "HVAC Zones", "zone HVAC" }, { "Wires", "fili" },
            { "Cable Tray Runs", "percorsi passerella portacavi" }, { "Conduit Runs", "percorsi canalina" },
            { "Levels", "livelli" }, { "Grids", "griglie" }, { "Materials", "materiali" }, { "Schedules", "abachi" },
            { "Rooms", "locali" }, { "Spaces", "spazi" }, { "Areas", "aree" }, { "Project Information", "informazioni sul progetto" },
            { "Structural Framing", "travi" }, { "Gutters", "grondaie" }, { "Fascias", "fasce" }, { "Roof Soffits", "intradossi del tetto" }, { "Slab Edges", "bordi solaio" }, { "Structural Beam Systems", "sistemi di travi strutturali" }, { "Railings", "ringhiere" }, { "Top Rails", "corrimano superiori" },
            { "Handrails", "corrimano" }, { "Balusters", "balaustre" }, { "Supports", "supporti" }, { "Landings", "pianerottoli" },
            { "Runs", "rampe" }, { "Stairs", "scale" }, { "Ramps", "rampe" }, { "Toposolid", "toposolid" },
        };

        private static readonly Dictionary<string, string> Singular = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "muri", "muro" }, { "pavimenti", "pavimento" }, { "porte", "porta" }, { "finestre", "finestra" }, { "tetti", "tetto" },
            { "controsoffitti", "controsoffitto" }, { "scale", "scala" }, { "travi", "trave" }, { "grondaie", "grondaia" }, { "fasce", "fascia" }, { "intradossi del tetto", "intradosso del tetto" }, { "pilastri", "pilastro" },
            { "pilastri strutturali", "pilastro strutturale" }, { "telaio strutturale", "trave" }, { "colonne", "colonna" },
            { "ringhiere", "ringhiera" }, { "arredi", "arredo" }, { "arredi fissi", "arredo fisso" }, { "locali", "locale" },
            { "modelli generici", "modello generico" }, { "fondazioni strutturali", "fondazione" }, { "facciate continue", "facciata continua" },
            { "pannelli di facciata continua", "pannello di facciata" }, { "montanti di facciata continua", "montante" },
            { "apparecchi idraulici", "apparecchio idraulico" }, { "apparecchi elettrici", "apparecchio elettrico" },
            { "apparecchi di illuminazione", "apparecchio di illuminazione" }, { "attrezzature meccaniche", "attrezzatura meccanica" },
            { "tubazioni", "tubazione" }, { "raccordi tubazioni", "raccordo" }, { "accessori tubazioni", "accessorio tubazione" },
            { "condotti", "condotto" }, { "raccordi condotto", "raccordo condotto" }, { "accessori condotto", "accessorio condotto" },
            { "raccordi tubazione", "raccordo tubazione" }, { "accessori tubazione", "accessorio tubazione" },
            { "condotti flessibili", "condotto flessibile" }, { "tubazioni flessibili", "tubazione flessibile" },
            { "terminali aria", "terminale aria" }, { "raccordi canalina", "raccordo canalina" },
            { "raccordi passerella portacavi", "raccordo passerella portacavi" }, { "dispositivi elettrici", "dispositivo elettrico" },
            { "dispositivi dati", "dispositivo dati" }, { "dispositivi di sicurezza", "dispositivo di sicurezza" },
            { "dispositivi antincendio", "dispositivo antincendio" }, { "sprinkler", "sprinkler" }, { "canaline", "canalina" }, { "passerelle portacavi", "passerella" },
            { "estrusioni muro", "estrusione muro" }, { "circuiti elettrici", "circuito elettrico" }, { "bordi solaio", "bordo solaio" }, { "superfici topografiche", "superficie topografica" },
            { "vuoti", "vuoto" }, { "aperture", "apertura" }, { "lucernari", "lucernario" },
            { "livelli", "livello" }, { "spazi", "spazio" }, { "fili", "filo" }, { "zone HVAC", "zona HVAC" },
            { "sistemi di tubazioni", "sistema di tubazioni" }, { "sistemi di condotte", "sistema di condotte" },
            { "corrimano superiori", "corrimano superiore" }, { "griglie", "griglia" }, { "rampe", "rampa" }, { "pianerottoli", "pianerottolo" },
            { "supporti", "supporto" }, { "corrimano", "corrimano" }, { "balaustre", "balaustra" }, { "materiali", "materiale" },
            { "abachi", "abaco" }, { "viste", "vista" }, { "stanze", "stanza" }, { "aree", "area" }, { "sistemi di travi strutturali", "sistema di travi strutturali" },
            { "rinforzi strutturali", "rinforzo strutturale" }, { "solette", "soletta" }, { "solai", "solaio" }, { "coperture", "copertura" }
        };

        /// <summary>Nome italiano (minuscolo) della categoria dall'elenco CATEGORIE (colonna 2 inglese, colonna 6 italiana).</summary>
        /// <summary>Categoria «finta» per i muri di tipo facciata continua: nel testo «facciata continua ID: …».</summary>
        public const string CurtainWalls = "Curtain Walls";

        /// <summary>
        /// Nome dato dal nome della famiglia o del tipo, da «nomi_per_famiglia» in [CHECKLIST]:
        /// «inizio del nome: singolare / plurale ; …» (es. modelli generici usati come vuoti). Restituisce una categoria
        /// «finta» che ItalianName traduce, oppure null.
        /// </summary>
        public static string ByFamily(string familyName, string typeName, ProjectConfig cfg)
        {
            ConfigSection s = cfg != null ? cfg.File.Find("CHECKLIST") : null;
            if (s == null) return null;
            foreach (string part in s.Get("nomi_per_famiglia", "").Split(';'))
            {
                int i = part.IndexOf(':');
                if (i <= 0) continue;
                string start = part.Substring(0, i).Trim();
                if (start.Length == 0) continue;
                if (!(familyName ?? "").StartsWith(start, StringComparison.OrdinalIgnoreCase)
                    && !(typeName ?? "").StartsWith(start, StringComparison.OrdinalIgnoreCase)) continue;
                string[] w = part.Substring(i + 1).Split('/');
                string one = w[0].Trim(), many = w.Length > 1 ? w[1].Trim() : one;
                if (one.Length > 0) return ByName + one + "|" + many;
            }
            return null;
        }

        /// <summary>Inizio delle categorie «finte» date da ByFamily («§singolare|plurale»).</summary>
        public const string ByName = "\u00a7";

        public static string ItalianName(string category, ProjectConfig cfg, bool single)
        {
            if (category != null && category.StartsWith(ByName, StringComparison.Ordinal))
            {
                string[] w = category.Substring(ByName.Length).Split('|');
                return single || w.Length < 2 ? w[0] : w[1];
            }
            if (category == CurtainWalls) return single ? "facciata continua" : "facciate continue";
            string name = category ?? "";
            CodeList list;
            if (cfg != null && cfg.Lists.TryGetValue("CATEGORIE", out list))
            {
                ConfigRow row = list.Rows.FirstOrDefault(r => string.Equals(r.Cell(1).Trim(), category, StringComparison.OrdinalIgnoreCase) && r.Cell(5).Trim().Length > 0);
                if (row != null) name = row.Cell(5).Split(';')[0].Trim();
            }
            string it;
            if (name == (category ?? "") && English.TryGetValue(name, out it)) name = it;   // non nell'elenco delle regole: nome di Revit italiano
            name = name.ToLowerInvariant();
            string s;
            if (single && Singular.TryGetValue(name, out s)) return s;
            if (single)
            {
                // nome di più parole non nell'elenco: si mette al singolare la prima («raccordi xxx» → «raccordo xxx»)
                int sp = name.IndexOf(' ');
                string first = sp > 0 ? name.Substring(0, sp) : name;
                if (FirstWord.TryGetValue(first, out s)) return s + (sp > 0 ? name.Substring(sp) : "");
            }
            return name;
        }

        private static readonly Dictionary<string, string> FirstWord = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "raccordi", "raccordo" }, { "accessori", "accessorio" }, { "dispositivi", "dispositivo" }, { "terminali", "terminale" },
            { "apparecchi", "apparecchio" }, { "condotti", "condotto" }, { "tubazioni", "tubazione" }, { "elementi", "elemento" },
            { "sistemi", "sistema" }, { "pannelli", "pannello" }, { "montanti", "montante" }, { "attrezzature", "attrezzatura" },
        };

        /// <summary>«muri ID: 1,2 e pavimento ID: 3» per gli elementi di uno stesso file.</summary>
        public static string ItemText(IEnumerable<PickedElement> items, ProjectConfig cfg)
        {
            var parts = new List<string>();
            foreach (var g in items.GroupBy(i => i.Category))
            {
                var ids = g.Select(i => i.Id).Distinct().ToList();
                parts.Add(ItalianName(g.Key, cfg, ids.Count == 1) + " ID: " + string.Join(",", ids));
            }
            return JoinItalian(parts);
        }

        /// <summary>
        /// Altri modi di chiamare gli elementi di una categoria: se il testo prima del cursore finisce così,
        /// il nome della categoria non va aggiunto (es. «… il punto luce» e si inserisce una lampada).
        /// </summary>
        private static readonly string[] Lamps = { "punto luce", "punti luce", "lampada", "lampade", "corpo illuminante", "corpi illuminanti",
                "plafoniera", "plafoniere", "faretto", "faretti", "lampadario", "lampadari", "apparecchio illuminante", "apparecchi illuminanti",
            "light point", "light points", "lamp", "lamps", "luminaire", "luminaires", "light fixture", "light fixtures" };
        private static readonly Dictionary<string, string[]> Synonyms = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "apparecchi di illuminazione", Lamps }, { "apparecchio di illuminazione", Lamps },
            { "apparecchi per illuminazione", Lamps }, { "apparecchio per illuminazione", Lamps },
            { "Lighting Fixtures", Lamps }, { "Lighting Fixture", Lamps },
        };

        /// <summary>
        /// Il testo prima del cursore finisce già con il nome della categoria (singolare o plurale, maiuscole a parte)?
        /// Es. «… il muro» e si inserisce «muri ID: …»: il nome non va ripetuto.
        /// </summary>
        public static bool EndsWithCategory(string before, string name)
        {
            if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(name)) return false;
            string b = before.TrimEnd().ToLowerInvariant();
            var variants = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name.Trim() };
            string one;
            if (Singular.TryGetValue(name.Trim(), out one)) variants.Add(one);
            foreach (var kv in Singular)
                if (string.Equals(kv.Value, name.Trim(), StringComparison.OrdinalIgnoreCase)) variants.Add(kv.Key);
            foreach (string v in variants.ToList())
            {
                string[] other;
                if (Synonyms.TryGetValue(v, out other)) foreach (string x in other) variants.Add(x);
            }
            foreach (string v in variants)
            {
                string w = v.ToLowerInvariant();
                if (!b.EndsWith(w, StringComparison.Ordinal)) continue;
                int at = b.Length - w.Length;
                if (at == 0 || !char.IsLetterOrDigit(b[at - 1])) return true;   // parola intera
            }
            return false;
        }

        /// <summary>Elenco all'italiana: «a», «a e b», «a, b e c».</summary>
        public static string JoinItalian(IList<string> parts)
        {
            if (parts.Count <= 1) return parts.Count == 1 ? parts[0] : "";
            return string.Join(", ", parts.Take(parts.Count - 1)) + " e " + parts[parts.Count - 1];
        }
    }
}

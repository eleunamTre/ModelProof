using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace ModelProof
{
    /// <summary>Livello del registro: si scrivono i messaggi fino a questo livello compreso.</summary>
    internal enum LogLevel { Spento = 0, Errori = 1, Avvisi = 2, Info = 3, Debug = 4 }

    /// <summary>
    /// Registro di diagnostica: %LOCALAPPDATA%\ModelProof\ModelProof.log
    /// Ogni messaggio uguale si scrive al massimo una volta al minuto; il file riparte da zero oltre 2 MB.
    /// </summary>
    internal static class Log
    {
        private static readonly object _lock = new object();
        private static readonly Dictionary<string, DateTime> _last = new Dictionary<string, DateTime>();

        public static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModelProof"); }
        }

        public static string FilePath { get { return Path.Combine(Folder, "ModelProof.log"); } }

        public static LogLevel Level { get { return Settings.Current.LogLevel; } }

        /// <summary>Informazioni (livello Info).</summary>
        public static void Write(string where, string message) { Put(LogLevel.Info, where, message); }

        /// <summary>Situazioni anomale gestite (livello Avvisi).</summary>
        public static void Warn(string where, string message) { Put(LogLevel.Avvisi, where, message); }

        /// <summary>Dettagli per le indagini (livello Debug).</summary>
        public static void Debug(string where, string message) { Put(LogLevel.Debug, where, message); }

        public static void Error(string where, Exception ex)
        {
            if (ex == null) return;
            Put(LogLevel.Errori, where, ex.GetType().Name + ": " + ex.Message + "\r\n    " + (ex.StackTrace ?? "").Replace("\n", "\n    "));
        }

        private static void Put(LogLevel level, string where, string message)
        {
            try
            {
                if (level > Level) return;
                lock (_lock)
                {
                    string key = where + "|" + message;
                    DateTime now = DateTime.Now, t;
                    if (_last.TryGetValue(key, out t) && (now - t).TotalSeconds < 60) return;
                    _last[key] = now;
                    string path = FilePath;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 2 * 1024 * 1024) fi.Delete();
                    string tag = level == LogLevel.Errori ? "ERRORE " : level == LogLevel.Avvisi ? "AVVISO " : level == LogLevel.Debug ? "debug " : "";
                    File.AppendAllText(path, string.Format("{0:yyyy-MM-dd HH:mm:ss}  {1}[{2}]  {3}\r\n", now, tag, where, message), Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// Impostazioni del plugin su questo computer (non del progetto): %LOCALAPPDATA%\ModelProof\settings.json
    /// </summary>
    [DataContract]
    internal sealed class Settings
    {
        [DataMember] public LogLevel LogLevel = LogLevel.Info;
        /// <summary>Ultimo file di configurazione usato.</summary>
        [DataMember] public string ConfigPath;
        /// <summary>Lingua di finestre, messaggi e report: auto (come Revit), it, en.</summary>
        [DataMember] public string Language = "auto";
        /// <summary>Lingua del report Excel dei risultati: vuoto = come il plugin, «it», «en».</summary>
        [DataMember] public string ReportLanguage = "";
        /// <summary>Soglie dei controlli geometrici (pannello «Geometria»).</summary>
        [DataMember] public double ContactTolMm = 10;
        [DataMember] public double JoinGapCm = 30;
        [DataMember] public double PerimeterTolMm = 20;
        [DataMember] public double PerimeterAllowedM = 0.20;
        /// <summary>Ultima checklist Excel usata nella finestra «Annotazioni checklist».</summary>
        [DataMember] public string ChecklistPath;
        /// <summary>Diagnosi: registro dei blocchi dell'interfaccia (UiWatch). Spento di base.</summary>
        [DataMember] public bool UiWatch;
        /// <summary>Checklist usata con ogni modello («percorso modello\tpercorso checklist»).</summary>
        [DataMember] public List<string> ChecklistByModel = new List<string>();
        /// <summary>«Invia al Word» acceso nella finestra delle annotazioni.</summary>
        [DataMember] public bool ChecklistToWord;
        [DataMember] public bool ChecklistOneAcrossFiles;   // elementi di più file (es. intersezioni): un'annotazione sola
        /// <summary>Tema e nota si svuotano dopo ogni «Nuova annotazione».</summary>
        [DataMember] public bool ChecklistClearAfterAdd;
        /// <summary>Annotazioni con «ID: …» scritti nel testo: mettere lo stesso davanti gli elementi selezionati in Revit.</summary>
        [DataMember] public bool ChecklistSelectionWithOwnIds;
        /// <summary>Selezionando un'annotazione NON si selezionano in Revit i suoi elementi.</summary>
        [DataMember] public bool ChecklistNoSelectInRevit;
        /// <summary>Checklist a destra nascosta nella finestra delle annotazioni.</summary>
        [DataMember] public bool ChecklistPaneHidden;
        /// <summary>Risultati della verifica aperti come barra a sinistra nella finestra delle annotazioni.</summary>
        [DataMember] public bool ResultsInNotes;
        /// <summary>Larghezza della barra dei risultati nella finestra delle annotazioni (0 = predefinita).</summary>
        [DataMember] public int ResultsInNotesWidth;
        /// <summary>Copie di sicurezza tenute per ogni file (checklist Excel, Word): le più vecchie si cancellano. 0 = 20, negativo = tutte.</summary>
        [DataMember] public int BackupMax = 20;
        /// <summary>Frasi del file regole: le parti facoltative tra [[ ]] (es. il valore trovato) si scrivono.</summary>
        [DataMember] public bool ChecklistPhraseDetails;

        private static Settings _current;

        private static string FilePath { get { return Path.Combine(Log.Folder, "settings.json"); } }

        public static Settings Current
        {
            get
            {
                if (_current != null) return _current;
                Settings s = null;
                try
                {
                    if (File.Exists(FilePath))
                        using (FileStream fs = File.OpenRead(FilePath))
                            s = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(fs);
                }
                catch { }
                _current = (s ?? new Settings()).Normalized();
                return _current;
            }
        }

        private Settings Normalized()
        {
            if (LogLevel < LogLevel.Spento || LogLevel > LogLevel.Debug) LogLevel = LogLevel.Info;
            if (Language != "it" && Language != "en") Language = "auto";
            if (ContactTolMm <= 0) ContactTolMm = 10;
            if (JoinGapCm <= 0) JoinGapCm = 30;
            if (PerimeterTolMm <= 0) PerimeterTolMm = 20;
            if (PerimeterAllowedM < 0) PerimeterAllowedM = 0.20;
            return this;
        }

        public void Save()
        {
            Normalized();
            try
            {
                Directory.CreateDirectory(Log.Folder);
                using (FileStream fs = File.Create(FilePath))
                    new DataContractJsonSerializer(typeof(Settings)).WriteObject(fs, this);
            }
            catch (Exception ex) { Log.Error("Impostazioni", ex); }
        }
    }
}

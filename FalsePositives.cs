using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace ModelProof
{
    /// <summary>Anomalia segnata dall'utente come falso positivo (per un modello).</summary>
    [DataContract]
    internal sealed class FalsePositiveEntry
    {
        [DataMember] public string Key = "";
        [DataMember] public string Rule = "";
        [DataMember] public string File = "";
        [DataMember] public long ElementId = -1;
        [DataMember] public string Field = "";
        [DataMember] public string Value = "";
        [DataMember] public string Message = "";
        [DataMember] public string Reason = "";
        [DataMember] public long WhenTicks;
    }

    [DataContract]
    internal sealed class FalsePositiveFile
    {
        [DataMember] public string Model = "";
        [DataMember] public List<FalsePositiveEntry> Entries = new List<FalsePositiveEntry>();
    }

    /// <summary>
    /// Falsi positivi segnati dall'utente nei risultati, per modello verificato (nella cartella del plugin, mai nel file
    /// di Revit). Un'anomalia resta falso positivo finché il controllo dà esattamente lo stesso risultato: stessa
    /// regola, file, elemento, campo, valore e messaggio. Se cambia qualcosa che il controllo vede (il valore, o il
    /// confronto nel messaggio: zona/livello/locale trovati dopo uno spostamento, …) torna un'anomalia normale.
    /// </summary>
    internal static class FalsePositives
    {
        private static readonly Dictionary<string, FalsePositiveFile> _cache = new Dictionary<string, FalsePositiveFile>(StringComparer.OrdinalIgnoreCase);

        private static string Folder { get { return Path.Combine(Log.Folder, "falsi_positivi"); } }

        private static string PathOf(string model)
        {
            string name = new string((model ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
            if (name.Length == 0) name = "_";
            return Path.Combine(Folder, name + ".json");
        }

        private static string Norm(string s)
        {
            return System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim();
        }

        public static string Key(Issue i)
        {
            return string.Join("\u001f", Norm(i.Rule), Norm(i.File), i.ElementId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Norm(i.Field), Norm(i.Value), Norm(i.Message));
        }

        // elemento escluso da tutti i controlli: vale per ogni anomalia di quell'elemento (in quel file), qualunque
        // regola, campo, valore o messaggio
        public const string AllRules = "*";
        private static string ElementKey(string file, long id)
        {
            return string.Join("\u001f", AllRules, Norm(file), id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        public static bool CanExclude(Issue i) { return i != null && !i.Ok && i.ElementId > 0; }

        private static FalsePositiveFile Load(string model)
        {
            FalsePositiveFile f;
            if (_cache.TryGetValue(model ?? "", out f)) return f;
            f = new FalsePositiveFile { Model = model ?? "" };
            string p = PathOf(model);
            try
            {
                if (File.Exists(p))
                    using (var st = File.OpenRead(p))
                    {
                        var read = (FalsePositiveFile)new DataContractJsonSerializer(typeof(FalsePositiveFile)).ReadObject(st);
                        if (read != null)
                        {
                            f = read;
                            if (f.Entries == null) f.Entries = new List<FalsePositiveEntry>();
                            foreach (var e in f.Entries) { if (e.Reason == null) e.Reason = ""; if (e.Key == null) e.Key = ""; }
                        }
                    }
            }
            catch (Exception ex) { Log.Error("Falsi positivi", ex); }
            _cache[model ?? ""] = f;
            return f;
        }

        private static void Save(FalsePositiveFile f)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string p = PathOf(f.Model), tmp = p + ".tmp";
                using (var st = File.Create(tmp))
                    new DataContractJsonSerializer(typeof(FalsePositiveFile)).WriteObject(st, f);
                if (File.Exists(p)) File.Replace(tmp, p, null); else File.Move(tmp, p);
            }
            catch (Exception ex) { Log.Error("Falsi positivi", ex); }
        }

        /// <summary>Dopo una verifica: segna le anomalie che l'utente aveva già indicato come falsi positivi.</summary>
        public static void Apply(CheckRun run)
        {
            if (run == null || run.Model == null) return;
            FalsePositiveFile f = Load(run.Model.FileName);
            var byKey = new Dictionary<string, FalsePositiveEntry>(StringComparer.Ordinal);
            foreach (var e in f.Entries) byKey[e.Key] = e;
            int n = 0;
            foreach (RuleResult r in run.Results)
                foreach (Issue i in r.Issues)
                {
                    i.FalsePositive = false; i.FalseReason = "";
                    if (i.Ok) continue;
                    FalsePositiveEntry e;
                    if (byKey.TryGetValue(Key(i), out e) || (i.ElementId > 0 && byKey.TryGetValue(ElementKey(i.File, i.ElementId), out e)))
                    { i.FalsePositive = true; i.FalseReason = e.Reason ?? ""; n++; }
                }
            if (n > 0) Log.Write("Verifica", L.F("{0} anomalie segnate come falsi positivi (uguali a prima)", n));
        }

        /// <summary>Segna (o toglie) come falsi positivi le anomalie scelte.</summary>
        public static void Set(CheckRun run, IEnumerable<Issue> issues, bool falsePositive, string reason)
        {
            if (run == null || run.Model == null) return;
            FalsePositiveFile f = Load(run.Model.FileName);
            foreach (Issue i in issues.Where(x => !x.Ok))
            {
                string k = Key(i);
                f.Entries.RemoveAll(e => e.Key == k);
                if (falsePositive)
                {
                    f.Entries.Add(new FalsePositiveEntry
                    {
                        Key = k, Rule = i.Rule ?? "", File = i.File ?? "", ElementId = i.ElementId, Field = i.Field ?? "", Value = i.Value ?? "",
                        Message = i.Message ?? "", Reason = reason ?? "", WhenTicks = DateTime.Now.Ticks
                    });
                    i.FalsePositive = true; i.FalseReason = reason ?? "";
                }
                else
                {
                    // se l'elemento era escluso da tutti i controlli, si toglie l'esclusione (tornano anche le altre anomalie)
                    if (i.ElementId > 0)
                    {
                        string ek = ElementKey(i.File, i.ElementId);
                        if (f.Entries.RemoveAll(e => e.Key == ek) > 0)
                            foreach (RuleResult r in run.Results)
                                foreach (Issue o in r.Issues)
                                    if (o.ElementId == i.ElementId && Norm(o.File) == Norm(i.File) && !f.Entries.Any(e => e.Key == Key(o)))
                                    { o.FalsePositive = false; o.FalseReason = ""; }
                    }
                    i.FalsePositive = false; i.FalseReason = "";
                }
            }
            Save(f);
        }

        /// <summary>
        /// Esclude da tutti i controlli gli elementi delle anomalie scelte: ogni loro anomalia, di qualsiasi regola e anche
        /// se poi il valore cambia, resta falso positivo. Si toglie con «Non è un falso positivo» su una sua anomalia.
        /// </summary>
        public static int ExcludeElements(CheckRun run, IEnumerable<Issue> issues, string reason)
        {
            if (run == null || run.Model == null) return 0;
            FalsePositiveFile f = Load(run.Model.FileName);
            var done = new HashSet<string>(StringComparer.Ordinal);
            foreach (Issue i in issues.Where(CanExclude))
            {
                string ek = ElementKey(i.File, i.ElementId);
                if (!done.Add(ek)) continue;
                f.Entries.RemoveAll(e => e.Key == ek);
                f.Entries.Add(new FalsePositiveEntry
                {
                    Key = ek, Rule = AllRules, File = i.File ?? "", ElementId = i.ElementId, Reason = reason ?? "", WhenTicks = DateTime.Now.Ticks
                });
            }
            if (done.Count == 0) return 0;
            foreach (RuleResult r in run.Results)
                foreach (Issue o in r.Issues)
                    if (!o.Ok && o.ElementId > 0 && done.Contains(ElementKey(o.File, o.ElementId)))
                    { o.FalsePositive = true; o.FalseReason = reason ?? ""; }
            Save(f);
            return done.Count;
        }

        /// <summary>Quanti falsi positivi sono salvati per il modello (anche quelli che nell'ultima verifica non ci sono più).</summary>
        public static int Count(string model) { return Load(model).Entries.Count; }
    }
}

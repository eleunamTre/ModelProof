using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ModelProof
{
    /// <summary>
    /// Versione del plugin che gira: numero, commit di git da cui è stata compilata (con data e titolo, che contiene il
    /// numero di MODIFICHE) e data della DLL caricata. Si vede nelle Impostazioni e all'avvio nel registro.
    /// </summary>
    internal static class BuildInfo
    {
        private static string Meta(string key)
        {
            try
            {
                return Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyMetadataAttribute), false)
                    .OfType<AssemblyMetadataAttribute>().Where(a => a.Key == key).Select(a => a.Value ?? "").FirstOrDefault() ?? "";
            }
            catch { return ""; }
        }

        public static string Commit { get { return Meta("GitCommit").Trim(); } }

        /// <summary>Percorso della DLL caricata.</summary>
        public static string Location
        {
            get { try { return Assembly.GetExecutingAssembly().Location ?? ""; } catch { return ""; } }
        }

        /// <summary>Es. «0.1.0 · commit 9936461 del 2026-12-17 21:33 («Locali: … (302)») · DLL del 17/12/2026 21:40».</summary>
        public static string Text
        {
            get
            {
                string v = "";
                try { v = Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } catch { }
                string commit = Commit, date = Meta("GitDate").Replace('_', ' ').Trim(), subject = Meta("GitSubject").Trim();
                string dll = "";
                try { if (File.Exists(Location)) dll = File.GetLastWriteTime(Location).ToString("dd/MM/yyyy HH:mm"); } catch { }
                string s = v;
                if (commit.Length > 0) s += " · commit " + commit + (date.Length > 0 ? " " + L.T("del") + " " + date : "") + (subject.Length > 0 ? " («" + subject + "»)" : "");
                if (dll.Length > 0) s += " · DLL " + L.T("del") + " " + dll;
                return s;
            }
        }
    }
}

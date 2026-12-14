using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ModelProof
{
    /// <summary>
    /// Sorveglianza dell'interfaccia: un thread a parte chiede ogni 50 ms al thread dell'interfaccia di rispondere; se
    /// resta fermo più di 150 ms, alla ripresa scrive nel registro per quanto e quali funzioni del plugin sono partite in
    /// quel tempo (segnate con Mark). Nessuna funzione = il tempo è passato fuori dal plugin (Revit, Windows, Office).
    /// Serve a capire i rallentamenti della scrittura nella casella di testo.
    /// </summary>
    internal static class UiWatch
    {
        private static Control _ui;
        private static Thread _thread;
        private static long _pong;                         // ultima risposta del thread dell'interfaccia (ticks)
        private static readonly object Gate = new object();
        private static readonly List<Tuple<long, string>> Marks = new List<Tuple<long, string>>();
        private static int _logged;

        public static void Start(Control ui)
        {
            if (_thread != null || ui == null) return;
            _ui = ui;
            _pong = DateTime.UtcNow.Ticks;
            _thread = new Thread(Loop) { IsBackground = true, Name = "ModelProof UiWatch", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        /// <summary>Funzione del plugin che parte sul thread dell'interfaccia (nome breve).</summary>
        public static void Mark(string what)
        {
            if (_thread == null) return;
            lock (Gate)
            {
                Marks.Add(Tuple.Create(DateTime.UtcNow.Ticks, what));
                if (Marks.Count > 200) Marks.RemoveRange(0, 100);
            }
        }

        private static void Loop()
        {
            long stallFrom = 0;
            while (true)
            {
                try
                {
                    Thread.Sleep(250);   // non troppo spesso: ogni messaggio fa lavorare anche Revit
                    Control ui = _ui;
                    if (ui == null || ui.IsDisposed) { _thread = null; return; }
                    if (!ui.IsHandleCreated) continue;
                    try { ui.BeginInvoke((Action)(() => Interlocked.Exchange(ref _pong, DateTime.UtcNow.Ticks))); }
                    catch (InvalidOperationException) { continue; }
                    long now = DateTime.UtcNow.Ticks, last = Interlocked.Read(ref _pong);
                    double ms = (now - last) / 10000.0;
                    if (ms > 150 && stallFrom == 0) stallFrom = last;
                    else if (ms < 100 && stallFrom != 0)
                    {
                        double total = (last - stallFrom) / 10000.0;
                        string what;
                        lock (Gate)
                        {
                            var during = Marks.Where(m => m.Item1 >= stallFrom - 2000000 && m.Item1 <= last).Select(m => m.Item2).ToList();
                            what = during.Count == 0 ? "nessuna funzione del plugin (Revit, Windows o Office)"
                                : string.Join(", ", during.GroupBy(x => x).Select(g => g.Count() > 1 ? g.Key + " ×" + g.Count() : g.Key));
                        }
                        stallFrom = 0;
                        if (total > 150 && Interlocked.Increment(ref _logged) <= 500)
                            Log.Write("Interfaccia", "ferma " + Math.Round(total) + " ms; in quel tempo: " + what);
                    }
                }
                catch (Exception) { }
            }
        }
    }
}

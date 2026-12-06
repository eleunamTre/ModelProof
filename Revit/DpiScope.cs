using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ModelProof
{
    /// <summary>
    /// Il thread lavora per un po' in modalità «DPI per schermo» (PerMonitorV2): coordinate e pixel reali di ogni
    /// schermo, senza che Windows ingrandisca le immagini sugli schermi con ridimensionamento diverso. Su Windows
    /// vecchi non fa nulla. Va chiuso (using) sullo stesso thread.
    /// </summary>
    internal sealed class DpiScope : IDisposable
    {
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

        private static readonly IntPtr PerMonitorV2 = new IntPtr(-4);
        private readonly IntPtr _old;
        private readonly bool _active;

        public DpiScope()
        {
            try { _old = SetThreadDpiAwarenessContext(PerMonitorV2); _active = _old != IntPtr.Zero; }
            catch (Exception) { _active = false; }   // Windows prima del 10 (1607)
        }

        public void Dispose()
        {
            if (!_active) return;
            try { SetThreadDpiAwarenessContext(_old); } catch (Exception) { }
        }

        /// <summary>Schermo che contiene di più il rettangolo (nelle coordinate della modalità attuale del thread).</summary>
        public static IntPtr MonitorOf(Rectangle r)
        {
            try
            {
                var rc = new RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
                return MonitorFromRect(ref rc, 2);   // MONITOR_DEFAULTTONEAREST
            }
            catch (Exception) { return IntPtr.Zero; }
        }

        /// <summary>Rettangolo dello schermo nelle coordinate della modalità attuale del thread; vuoto se non riuscito.</summary>
        public static Rectangle BoundsOf(IntPtr monitor)
        {
            if (monitor == IntPtr.Zero) return Rectangle.Empty;
            try
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (!GetMonitorInfo(monitor, ref mi)) return Rectangle.Empty;
                return Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
            }
            catch (Exception) { return Rectangle.Empty; }
        }
    }
}

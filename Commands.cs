using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ModelProof
{
    /// <summary>Apre la finestra della configurazione del progetto (file di regole).</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class ConfigCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                IntPtr owner = IntPtr.Zero;
                try { owner = commandData.Application.MainWindowHandle; } catch { }
                ConfigForm.ShowWindow(owner);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Configurazione", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>Apre la cartella del registro di diagnostica.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class OpenLogCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                Directory.CreateDirectory(Log.Folder);
                Log.Write("Registro", "aperta la cartella del registro");
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Log.Folder + "\"") { UseShellExecute = false });
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>Apre le impostazioni del plugin su questo computer (lingua, registro).</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class SettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                IntPtr owner = IntPtr.Zero;
                try { owner = commandData.Application.MainWindowHandle; } catch { }
                using (var f = new SettingsForm()) f.ShowDialog(new OwnerWindow(owner));
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Impostazioni", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>Verifica il modello aperto con le regole del file di configurazione e mostra i risultati.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class CheckModelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (ProjectAvailability.NotProject(commandData, ref message)) return Result.Failed;
            IntPtr owner = IntPtr.Zero;
            try { owner = commandData.Application.MainWindowHandle; } catch { }
            try
            {
                return CheckModel.Run(commandData.Application, owner);
            }
            catch (Exception ex)
            {
                Log.Error("Verifica", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// La verifica del modello aperto, dal comando o dalla finestra delle annotazioni (barra «Risultati della verifica»
    /// senza una verifica: parte da sola, con un evento esterno perché la finestra non è un comando di Revit).
    /// </summary>
    internal sealed class CheckModel : IExternalEventHandler
    {
        private static ExternalEvent _event;
        private static CheckModel _instance;

        public static void Init()
        {
            if (_event != null) return;
            _instance = new CheckModel();
            _event = ExternalEvent.Create(_instance);
        }

        /// <summary>Chiede a Revit di fare la verifica appena può. False se l'evento non c'è (finestra aperta senza comando).</summary>
        public static bool Request()
        {
            if (_event == null) return false;
            _event.Raise();
            return true;
        }

        public void Execute(UIApplication app)
        {
            IntPtr owner = IntPtr.Zero;
            try { owner = app.MainWindowHandle; } catch { }
            try { Run(app, owner); }
            catch (Exception ex) { Log.Error("Verifica", ex); ChecklistNotesForm.CheckFailed(ex.Message); }
        }

        public string GetName() { return "ModelProof – verifica del modello"; }

        public static Result Run(UIApplication uiapp, IntPtr owner)
        {
            ShowElementHandler.Init();
            if (uiapp.ActiveUIDocument == null) { ChecklistNotesForm.CheckFailed(L.T("Nessun modello aperto in Revit.")); return Result.Cancelled; }
            Document doc = uiapp.ActiveUIDocument.Document;

            // il file si rilegge ogni volta: le modifiche fatte nel Blocco note valgono subito
            string path = Settings.Current.ConfigPath;
            ProjectConfig cfg = null;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try { cfg = ProjectConfig.Load(path); }
                catch (Exception ex) { Log.Error("Configurazione", ex); }
            }
            if (cfg == null || cfg.ErrorCount > 0)
            {
                TaskDialog.Show("ModelProof", cfg == null
                    ? L.T("Prima scegli il file di configurazione con «Regole del progetto».")
                    : L.F("Il file di configurazione ha {0} errori: correggili prima della verifica.", cfg.ErrorCount));
                ConfigForm.ShowWindow(owner);
                ChecklistNotesForm.CheckFailed(null);
                return Result.Succeeded;
            }

            // nomi di file non coerenti (codice e descrizione dicono modelli diversi): si chiede che modello sono
            Dictionary<string, string> choices = null;
            List<ModelInfo> ambiguous = Checker.Ambiguous(doc, cfg);
            if (ambiguous.Count > 0)
                using (var f = new RoleChoiceForm(ambiguous))
                {
                    if (f.ShowDialog(new OwnerWindow(owner)) != System.Windows.Forms.DialogResult.OK) { ChecklistNotesForm.CheckFailed(null); return Result.Cancelled; }
                    choices = f.Choices;
                }

            CheckRun run;
            System.Windows.Forms.Cursor.Current = System.Windows.Forms.Cursors.WaitCursor;
            try { run = new Checker(doc, cfg) { RoleChoices = choices, Progress = ChecklistNotesForm.CheckProgress }.Run(); }
            finally { System.Windows.Forms.Cursor.Current = System.Windows.Forms.Cursors.Default; }
            try { FalsePositives.Apply(run); } catch (Exception ex) { Log.Error("Falsi positivi", ex); }
            ResultsForm.ShowRun(run, owner);
            return Result.Succeeded;
        }
    }

    /// <summary>Riapre i risultati dell'ultima verifica del progetto attivo, senza rifarla.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class LastResultsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (ProjectAvailability.NotProject(commandData, ref message)) return Result.Failed;
            try
            {
                ShowElementHandler.Init();
                IntPtr owner = IntPtr.Zero;
                try { owner = commandData.Application.MainWindowHandle; } catch { }
                CheckRun run = ResultsForm.LastRun(Checker.DocumentKey(commandData.Application.ActiveUIDocument.Document));
                if (run == null)
                {
                    TaskDialog.Show("ModelProof", L.T("Questo progetto non è ancora stato verificato: usa «Verifica modello»."));
                    return Result.Succeeded;
                }
                ResultsForm.ShowRun(run, owner);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Risultati", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}

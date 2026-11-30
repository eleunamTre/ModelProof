using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Events;

namespace ModelProof
{
    /// <summary>
    /// Quando cambia la selezione in Revit, le finestre aperte del plugin (risultati della verifica, elementi fuori
    /// fascia di «Colora per livello») selezionano le righe degli stessi elementi. Le finestre ignorano la selezione
    /// che hanno fatto loro stesse, così non si rincorrono.
    /// </summary>
    internal static class RevitSelectionSync
    {
        public static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                Document doc = e.GetDocument();
                if (doc == null) return;
                ICollection<ElementId> sel = e.GetSelectedElements();
                if (sel == null || sel.Count == 0) return;
                var ids = sel.Select(x => x.Value).ToList();
                string key = Checker.DocumentKey(doc);
                ResultsForm.SyncFromRevit(key, ids);
                LevelLegendForm.SyncFromRevit(key, ids);
                GeometryResultsForm.SyncFromRevit(key, ids);
            }
            catch (Exception ex) { Log.Error("Selezione", ex); }
        }
    }
}

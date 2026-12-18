using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace ModelProof
{
    public class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            try { L.Init(application.ControlledApplication.Language); } catch { }
            try
            {
                BuildRibbon(application);
                // selezione in Revit → righe corrispondenti nelle finestre del plugin aperte
                try { application.SelectionChanged += RevitSelectionSync.OnSelectionChanged; }
                catch (Exception ex) { Log.Error("Avvio", ex); }
                // passando a un altro modello con la finestra annotazioni aperta, la finestra lo segue (checklist e file)
                try { application.ViewActivated += OnViewActivated; }
                catch (Exception ex) { Log.Error("Avvio", ex); }
                Log.Write("Avvio", string.Format("ModelProof {0} caricato in Revit {1}",
                    BuildInfo.Text, application.ControlledApplication.VersionNumber));
            }
            catch (Exception ex) { Log.Error("Avvio", ex); }
            return Result.Succeeded;
        }

        private static void OnViewActivated(object sender, Autodesk.Revit.UI.Events.ViewActivatedEventArgs e)
        {
            try
            {
                if (!ChecklistNotesForm.IsOpen) return;
                Autodesk.Revit.DB.Document doc = e.Document;
                if (doc == null || doc.IsFamilyDocument || string.IsNullOrEmpty(doc.PathName)) return;
                ChecklistNotesForm.ActiveModelChanged(doc.PathName, RevitUtil.FileName(doc));
            }
            catch (Exception ex) { Log.Error("Cambio di modello", ex); }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            ChecklistNotesForm.Shutdown();   // finestra annotazioni chiusa e Word/Excel lasciati: Revit non resta appeso
            return Result.Succeeded;
        }

        // ------------------------------------------------------------------ barra multifunzione

        private static void BuildRibbon(UIControlledApplication app)
        {
            const string tabName = "ModelProof";
            try { app.CreateRibbonTab(tabName); } catch { /* scheda già esistente */ }
            string asm = Assembly.GetExecutingAssembly().Location;

            RibbonPanel pCheck = app.CreateRibbonPanel(tabName, L.T("Verifica"));
            pCheck.AddItem(Push("Check", "Verifica\nmodello", asm, typeof(CheckModelCommand), "check",
                "Controlla il modello aperto con le regole del file di configurazione: riconosce il modello dal nome del file, confronta livelli e coordinate con l'URS collegato, controlla codifiche e parametri. Il modello non viene modificato.",
                typeof(ProjectAvailability)));
            pCheck.AddSeparator();
            pCheck.AddStackedItems(
                Push("Results", "Ultimi risultati", asm, typeof(LastResultsCommand), "results",
                "Riapre i risultati dell'ultima verifica del progetto attivo, senza rifarla.",
                typeof(ProjectAvailability)),
                Push("Config", "Regole del progetto", asm, typeof(ConfigCommand), "config",
                "Sceglie il file di configurazione del progetto (regole, codifiche, elenchi, collegamento alla checklist), lo controlla e permette di provare un valore con una regola.",
                typeof(AlwaysAvailable)));

            RibbonPanel pTools = app.CreateRibbonPanel(tabName, L.T("Strumenti"));
            pTools.AddItem(Push("ChecklistNotes", "Annotazioni\nchecklist", asm, typeof(ChecklistNotesCommand), "checklistnotes",
                "Finestra flottante per compilare la checklist Excel mentre si lavora nel modello: si sceglie la voce (es. 8.6), il tema e il file; gli elementi selezionati in Revit, anche nei collegamenti, o le righe trascinate dai risultati della verifica diventano annotazioni («muri ID: …») raggruppate per file e tema, oppure si scrive un testo libero. «Scrivi nella checklist» le aggiunge in coda alle celle: il testo scritto a mano resta.",
                typeof(ProjectAvailability)));
            pTools.AddSeparator();
            pTools.AddItem(Push("LinkQuery", "Interroga\ncollegamento", asm, typeof(LinkQueryCommand), "pick",
                "Apre una finestra da cui scegliere in Revit elementi dei modelli collegati, a clic uno alla volta o con un riquadro: mostra ID, file, categoria, famiglia e tipo, livello e tutti i parametri, senza aprire il modello originale. Le righe selezionate si evidenziano nel modello e si possono inquadrare; gli ID si copiano (doppio clic, Ctrl+C o clic destro) per «Select by ID» nel file originale.",
                typeof(ProjectAvailability)));
            pTools.AddItem(Push("Schedules", "Crea\nabachi", asm, typeof(CreateSchedulesCommand), "schedule",
                "Crea nel modello gli abachi di controllo descritti nel file delle regole (sezioni [ABACO nome]), per verificare a mano parametri, IFC, materiali e locali. Disponibile solo se il file delle regole contiene abachi. Si sceglie se aggiornare quelli esistenti o creare solo i mancanti; si annulla con Ctrl+Z.",
                typeof(ScheduleAvailability)));

            RibbonPanel pGeo = app.CreateRibbonPanel(tabName, L.T("Geometria"));
            pGeo.AddItem(Push("LevelColors", "Colora per\nlivello", asm, typeof(ColorByLevelCommand), "levels",
                "Crea la vista 3D «ModelProof – Livelli» in cui ogni elemento ha il colore del livello a cui è associato (un colore per piano), oppure in rosso solo gli elementi la cui base sta al piano di un altro livello. Le altre viste non cambiano; si annulla con Ctrl+Z.",
                typeof(ProjectAvailability)));
            pGeo.AddSeparator();
            // pulsante diviso: un clic rilancia l'ultimo controllo usato, la freccia apre gli altri
            var checks = (SplitButton)pGeo.AddItem(new SplitButtonData("GeometryChecks", L.T("Controlli\ngeometrici")));
            checks.AddPushButton(Push("WallContact", "Contatto\nmuri", asm, typeof(WallContactCommand), "wallcontact",
                "Elenca i muri la cui base non appoggia sul solaio sotto o la cui sommità non arriva al solaio, al controsoffitto o al tetto sopra (distacco oltre 1 cm, raggi verticali nella vista {3D}). Le compenetrazioni non contano. Esclusioni salvate per il progetto.",
                typeof(ProjectAvailability)));
            checks.AddPushButton(Push("WallJoins", "Raccordi\nmuri", asm, typeof(WallJoinsCommand), "walljoins",
                "Elenca i muri con un'estremità non raccordata ma vicina a un altro muro: tocca o entra nel muro senza raccordo, ne è staccata fino a 30 cm, oppure il raccordo è disattivato. Le estremità libere lontane da altri muri non contano. Esclusioni salvate per il progetto.",
                typeof(ProjectAvailability)));
            checks.AddPushButton(Push("Perimeter", "Perimetro\nsolai", asm, typeof(PerimeterCommand), "perimeter",
                "Elenca i solai e i controsoffitti il cui bordo non corre lungo i muri per più di 20 cm (ogni punto del bordo deve stare dentro lo spessore di un muro, con 2 cm di tolleranza). Esclusioni salvate per il progetto.",
                typeof(ProjectAvailability)));
            pGeo.AddSeparator();
            pGeo.AddStackedItems(
                Push("LevelResults", "Ultima analisi livelli", asm, typeof(LastLevelAnalysisCommand), "levelresults",
                "Riapre l'elenco dell'ultima analisi di «Colora per livello» del progetto attivo, con le esclusioni fatte, senza rifarla.",
                typeof(ProjectAvailability)),
                Push("GeometryOptions", "Opzioni geometria", asm, typeof(GeometryOptionsCommand), "geooptions",
                "Tipi di muro del progetto con l'esclusione per «Contatto muri» (sommità, base o entrambe: es. rivestimenti che non arrivano al solaio sopra) e soglie dei controlli geometrici.",
                typeof(ProjectAvailability)));

            // colori: sei pulsanti che accendono e spengono una regola (categoria + parametro → colore) nelle viste 3D
            RibbonPanel pColors = app.CreateRibbonPanel(tabName, L.T("Colori"));
            var cfgColors = (PushButton)pColors.AddItem(Push("ColorRules", "Configura\ncolori", asm, typeof(ColorRulesCommand), "colors",
                "Regole dei sei pulsanti colore: categoria, condizione facoltativa su un parametro (es. Muri con Function uguale a Exterior), colore, anche nei collegamenti. I colori sono disegnati sopra le viste 3D: il modello non cambia.",
                typeof(ProjectAvailability)));
            try { cfgColors.LargeImage = ColorButtons.Palette(32); cfgColors.Image = ColorButtons.Palette(16); } catch { }
            Type[] slotTypes = { typeof(ColorSlot1Command), typeof(ColorSlot2Command), typeof(ColorSlot3Command),
                typeof(ColorSlot4Command), typeof(ColorSlot5Command), typeof(ColorSlot6Command) };
            var slotData = new List<PushButtonData>();
            for (int i = 0; i < slotTypes.Length; i++)
                slotData.Add(Push("ColorSlot" + (i + 1), "Colore " + (i + 1), asm, slotTypes[i], "color",
                    "Accende o spegne i colori di questa regola nelle viste 3D.", typeof(ProjectAvailability)));
            IList<RibbonItem> stack1 = pColors.AddStackedItems(slotData[0], slotData[1], slotData[2]);
            IList<RibbonItem> stack2 = pColors.AddStackedItems(slotData[3], slotData[4], slotData[5]);
            for (int i = 0; i < 3; i++) { ColorButtons.Buttons[i] = stack1[i] as PushButton; ColorButtons.Buttons[i + 3] = stack2[i] as PushButton; }
            var offColors = (PushButton)pColors.AddItem(Push("ColorsOff", "Spegni\ncolori", asm, typeof(ColorsOffCommand), "colorsoff",
                "Spegne tutti i colori accesi.", typeof(ProjectAvailability)));
            try { offColors.LargeImage = ColorButtons.Icon(new ColorRule(), false, 32); offColors.Image = ColorButtons.Icon(new ColorRule(), false, 16); } catch { }
            try
            {
                List<ColorRule> colorRules = ColorRules.Load();
                for (int i = 0; i < ColorRules.Slots; i++) ColorButtons.Update(i, colorRules[i], false);
            }
            catch (Exception ex) { Log.Error("Colori", ex); }

            RibbonPanel pSettings = app.CreateRibbonPanel(tabName, L.T("Impostazioni"));
            pSettings.AddStackedItems(
                Push("Settings", "Impostazioni", asm, typeof(SettingsCommand), "settings",
                "Impostazioni del plugin su questo computer: lingua di finestre, messaggi e report (automatica come Revit, italiano o inglese) e dettaglio del registro.",
                typeof(AlwaysAvailable)),
                Push("Log", "Registro", asm, typeof(OpenLogCommand), "log",
                "Apre la cartella del registro di diagnostica (ModelProof.log), da allegare quando si segnala un problema.",
                typeof(AlwaysAvailable)));
        }

        private static PushButtonData Push(string name, string text, string assembly, Type command, string icon, string tooltip, Type availability)
        {
            var d = new PushButtonData(name, L.T(text), assembly, command.FullName);
            d.AvailabilityClassName = availability.FullName;
            // suggerimento: la prima frase subito, il resto se il mouse resta fermo
            string tip = L.T(tooltip);
            Match end = Regex.Match(tip, @"\. (?=\p{Lu}|«)");
            d.ToolTip = end.Success ? tip.Substring(0, end.Index + 1) : tip;
            if (end.Success) d.LongDescription = tip.Substring(end.Index + 2);
            d.LargeImage = Icon(icon, 32);
            d.Image = Icon(icon, 16);
            return d;
        }

        // ------------------------------------------------------------------ icone incorporate nella DLL

        private static BitmapSource Icon(string name, int size)
        {
            try
            {
                string resource = "ModelProof.Resources." + name + size + ".png";
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
                {
                    if (s == null) return null;
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = s;
                    bi.EndInit();
                    bi.Freeze();
                    return bi;
                }
            }
            catch
            {
                return null;
            }
        }
    }
}

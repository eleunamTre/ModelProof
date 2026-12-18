using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RColor = Autodesk.Revit.DB.Color;

namespace ModelProof
{
    /// <summary>
    /// «Colora per livello»: in una vista 3D dedicata («ModelProof – Livelli») ogni elemento del modello prende il colore
    /// del livello a cui è associato (un colore per livello, cioè per fascia tra un livello e il successivo). Così si vede
    /// a colpo d'occhio un parapetto rosso dell'interrato al piano terra. In alternativa si colorano in rosso solo gli
    /// elementi la cui base sta nella fascia di un altro livello (il resto grigio chiaro). Modifica solo la vista dedicata
    /// (si annulla con Ctrl+Z o cancellando la vista).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ColorByLevelCommand : IExternalCommand
    {
        public const string ViewName = "ModelProof – Livelli";

        // colori ben distinguibili, ripetuti se i livelli sono di più
        private static readonly byte[][] Palette =
        {
            new byte[] { 230, 60, 60 }, new byte[] { 240, 200, 40 }, new byte[] { 60, 200, 220 }, new byte[] { 120, 200, 80 },
            new byte[] { 200, 80, 200 }, new byte[] { 250, 140, 40 }, new byte[] { 70, 110, 220 }, new byte[] { 40, 160, 120 },
            new byte[] { 160, 110, 60 }, new byte[] { 250, 150, 190 }, new byte[] { 150, 150, 40 }, new byte[] { 110, 70, 170 }
        };

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (ProjectAvailability.NotProject(commandData, ref message)) return Result.Failed;
            IntPtr owner = IntPtr.Zero;
            try { owner = commandData.Application.MainWindowHandle; } catch { }
            try
            {
                ShowElementHandler.Init();
                UIDocument uidoc = commandData.Application.ActiveUIDocument;
                Document doc = uidoc.Document;

                var td = new TaskDialog("ModelProof")
                {
                    MainInstruction = L.T("Colora per livello"),
                    MainContent = L.T("Si crea (o si aggiorna) la vista 3D «ModelProof – Livelli»: le altre viste non cambiano."),
                    CommonButtons = TaskDialogCommonButtons.Cancel
                };
                td.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, L.T("Un colore per livello"),
                    L.T("Ogni elemento prende il colore del livello a cui è associato: un elemento di un colore diverso da quelli intorno è associato al livello sbagliato."));
                td.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, L.T("Solo gli elementi fuori dalla loro fascia"),
                    L.T("In rosso gli elementi la cui base sta tra altri due livelli rispetto a quello a cui sono associati; tutto il resto grigio chiaro."));
                string docKey = Checker.DocumentKey(doc);
                if (LevelLegendForm.HasLast(docKey))
                    td.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, L.T("Riapri l'ultima analisi"),
                        L.T("Riapre l'elenco dell'ultima volta, con le esclusioni fatte, senza ricalcolare né ricolorare la vista."));
                TaskDialogResult choice = td.Show();
                if (choice == TaskDialogResult.CommandLink3)
                {
                    LevelLegendForm.ShowLast(docKey, owner);
                    return Result.Succeeded;
                }
                if (choice != TaskDialogResult.CommandLink1 && choice != TaskDialogResult.CommandLink2) return Result.Cancelled;
                bool onlyWrong = choice == TaskDialogResult.CommandLink2;

                List<Level> levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                    .OrderBy(l => l.ProjectElevation).ToList();
                if (levels.Count == 0)
                {
                    TaskDialog.Show("ModelProof", L.T("Il modello non ha livelli."));
                    return Result.Succeeded;
                }
                // fasce = piani: i livelli vicini (meno di 1 m, es. solaio grezzo e finito dello stesso piano) fanno una
                // fascia sola; ogni livello appartiene alla fascia del piano in cui sta
                var bandStart = new List<double>();
                var bandNames = new List<List<string>>();
                foreach (Level l in levels)
                {
                    if (bandStart.Count == 0 || l.ProjectElevation - bandStart[bandStart.Count - 1] >= 1.0 / 0.3048)
                    {
                        bandStart.Add(l.ProjectElevation);
                        bandNames.Add(new List<string>());
                    }
                    bandNames[bandNames.Count - 1].Add(l.Name);
                }
                var index = new Dictionary<long, int>();
                foreach (Level l in levels) index[l.Id.Value] = Band(bandStart, l.ProjectElevation);

                var rows = new List<LevelLegendRow>();
                for (int i = 0; i < bandStart.Count; i++)
                {
                    byte[] c = Palette[i % Palette.Length];
                    rows.Add(new LevelLegendRow { Name = string.Join(" / ", bandNames[i]), R = c[0], G = c[1], B = c[2] });
                }

                HashSet<long> excluded = LevelExclusions.Load(docKey);   // fuori fascia ma corretti: non in rosso

                View3D view;
                using (var t = new Transaction(doc, L.T("ModelProof – colora per livello")))
                {
                    t.Start();
                    view = PrepareView(doc, uidoc);
                    ElementId solid = SolidFill(doc);

                    var wrong = new OverrideGraphicSettings();
                    var grey = new OverrideGraphicSettings();
                    Paint(wrong, solid, new RColor(230, 40, 40));
                    var warn = new OverrideGraphicSettings();
                    Paint(warn, solid, new RColor(245, 160, 40));
                    Paint(grey, solid, new RColor(215, 215, 215));
                    grey.SetSurfaceTransparency(60);

                    foreach (Element e in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
                    {
                        try
                        {
                            if (e.Category == null || e.Category.CategoryType != CategoryType.Model || e.ViewSpecific) continue;
                            if (e is RevitLinkInstance || e is ImportInstance) continue;
                            Level lv = RevitUtil.LevelOf(e);
                            int li;
                            if (lv == null || !index.TryGetValue(lv.Id.Value, out li)) continue;
                            BoundingBoxXYZ bb = e.get_BoundingBox(null);
                            if (bb == null) continue;
                            // fascia della base dell'elemento: 50 cm sopra il punto più basso (al massimo a metà altezza),
                            // così un muro con offset di base negativo (es. -25 cm fino al grezzo) o un elemento che
                            // appoggia sul solaio sotto resta del suo piano
                            // solai, travi, fondazioni e bordi di solaio hanno il livello in cima e il corpo sotto: per loro
                            // conta la quota della faccia superiore
                            double h = bb.Max.Z - bb.Min.Z;
                            double probe = Math.Min(0.5 / 0.3048, h / 2.0);
                            bool hangs = HangingBelow.Contains(e.Category.Id.Value);
                            // per questi la faccia superiore che arriva al livello (fino a 5 cm sotto) conta come quel piano
                            int band = hangs ? Band(bandStart, bb.Max.Z + 0.05 / 0.3048) : Band(bandStart, bb.Min.Z + probe);
                            // tetti: la geometria scende sotto la quota di imposta (spessore, sporto inclinato) e sale fino al
                            // colmo; conta la quota di imposta = livello + offset di base
                            double roofBase;
                            if (e.Category.Id.Value == (long)BuiltInCategory.OST_Roofs && RoofBase(e, lv, out roofBase))
                                band = Band(bandStart, roofBase + 0.05 / 0.3048);
                            // muri: conta la base dei parametri (livello di base + offset); se la geometria scende o sale a
                            // un altro piano per un profilo modificato, è solo un avviso
                            bool profile = false;
                            var wall = e as Wall;
                            if (wall != null)
                            {
                                int geomBand = band;
                                double wallBase;
                                // 50 cm sopra la base (al massimo a metà altezza): un offset di base negativo (es. -25 cm
                                // fino al grezzo) non porta il muro al piano sotto
                                if (WallBase(wall, lv, out wallBase)) band = Band(bandStart, wallBase + probe);
                                bool edited = false;
                                try { edited = wall.SketchId != null && wall.SketchId != ElementId.InvalidElementId; } catch { }
                                profile = edited && geomBand >= 0 && geomBand != band && band == li;
                            }
                            bool outside = band != li && band >= 0;
                            // associato al livello subito sopra la fascia in cui sta (offset negativo, es. tetto sull'ultimo
                            // livello, controsoffitto appeso al solaio sopra): avviso, non errore
                            bool fromAbove = outside && band == li - 1;
                            if (fromAbove) { outside = false; profile = false; }
                            rows[li].Count++;
                            if (fromAbove)
                            {
                                rows[li].Warnings++;
                                rows[li].WrongItems.Add(new LevelWrongItem
                                {
                                    Id = e.Id.Value, Category = e.Category.Name ?? "", FamilyType = FamilyTypeOf(doc, e), Level = lv.Name,
                                    Storey = rows[band].Name, Reason = L.T("modellato sul livello superiore con offset negativo")
                                });
                            }
                            if (profile)
                            {
                                rows[li].Warnings++;
                                rows[li].WrongItems.Add(new LevelWrongItem
                                {
                                    Id = e.Id.Value, Category = e.Category.Name ?? "", FamilyType = FamilyTypeOf(doc, e), Level = lv.Name,
                                    Storey = rows.Count > Band(bandStart, bb.Min.Z + probe) && Band(bandStart, bb.Min.Z + probe) >= 0 ? rows[Band(bandStart, bb.Min.Z + probe)].Name : "",
                                    Reason = L.T("profilo modificato: la geometria arriva a un altro piano")
                                });
                            }
                            if (outside)
                            {
                                rows[li].Wrong++;
                                rows[li].WrongIds.Add(e.Id.Value);
                                string ft = "";
                                try
                                {
                                    var et = doc.GetElement(e.GetTypeId()) as ElementType;
                                    ft = et == null ? e.Name ?? "" : (string.IsNullOrEmpty(et.FamilyName) ? et.Name : et.FamilyName + " : " + et.Name);
                                }
                                catch { }
                                rows[li].WrongItems.Add(new LevelWrongItem
                                {
                                    Id = e.Id.Value, Category = e.Category.Name ?? "", FamilyType = ft,
                                    Level = lv.Name, Storey = rows.Count > band ? rows[band].Name : "",
                                    Reason = L.T("fuori dal piano del livello")
                                });
                            }

                            OverrideGraphicSettings ogs;
                            if (onlyWrong) ogs = excluded.Contains(e.Id.Value) ? grey : outside ? wrong : (profile || fromAbove) ? warn : grey;
                            else
                            {
                                ogs = new OverrideGraphicSettings();
                                Paint(ogs, solid, new RColor(rows[li].R, rows[li].G, rows[li].B));
                            }
                            view.SetElementOverrides(e.Id, ogs);
                        }
                        catch { }
                    }
                    t.Commit();
                }
                try { uidoc.ActiveView = view; } catch { uidoc.RequestViewChange(view); }
                Log.Write("Colora per livello", string.Format("{0} fasce, {1} elementi, {2} fuori fascia{3}",
                    bandStart.Count, rows.Sum(r => r.Count), rows.Sum(r => r.Wrong), onlyWrong ? " (solo incongruenze)" : ""));
                LevelLegendForm.ShowLegend(rows, onlyWrong, Checker.DocumentKey(doc), owner);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Colora per livello", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        private static string FamilyTypeOf(Document doc, Element e)
        {
            try
            {
                var et = doc.GetElement(e.GetTypeId()) as ElementType;
                return et == null ? e.Name ?? "" : (string.IsNullOrEmpty(et.FamilyName) ? et.Name : et.FamilyName + " : " + et.Name);
            }
            catch { return ""; }
        }

        /// <summary>Quota della base di un muro dai parametri: quota del vincolo di base più l'offset di base.</summary>
        private static bool WallBase(Wall w, Level lv, out double z)
        {
            z = lv.ProjectElevation;
            try
            {
                Parameter off = w.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET);
                if (off != null && off.StorageType == StorageType.Double) z += off.AsDouble();
                return true;
            }
            catch { return false; }
        }

        /// <summary>Quota di imposta di un tetto: quota del livello più l'offset di base (tetti da perimetro o estrusi).</summary>
        private static bool RoofBase(Element e, Level lv, out double z)
        {
            z = lv.ProjectElevation;
            foreach (BuiltInParameter bip in new[] { BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM, BuiltInParameter.ROOF_CONSTRAINT_OFFSET_PARAM })
            {
                try
                {
                    Parameter p = e.get_Parameter(bip);
                    if (p != null && p.StorageType == StorageType.Double) { z += p.AsDouble(); return true; }
                }
                catch { }
            }
            return true;   // senza offset: la quota del livello
        }

        /// <summary>Categorie con il livello sulla faccia superiore e la geometria sotto.</summary>
        private static readonly HashSet<long> HangingBelow = new HashSet<long>
        {
            (long)BuiltInCategory.OST_Floors, (long)BuiltInCategory.OST_StructuralFraming,
            (long)BuiltInCategory.OST_StructuralFoundation, (long)BuiltInCategory.OST_EdgeSlab,
            (long)BuiltInCategory.OST_StructuralFramingSystem
        };

        /// <summary>Indice della fascia che contiene la quota z (dall'inizio di una fascia all'inizio della successiva); -1 sotto la prima.</summary>
        private static int Band(List<double> starts, double z)
        {
            int band = -1;
            for (int i = 0; i < starts.Count; i++)
                if (starts[i] <= z + 1e-6) band = i;
            return band;
        }

        internal static void Paint(OverrideGraphicSettings ogs, ElementId solid, RColor c)
        {
            if (solid != null && solid != ElementId.InvalidElementId)
            {
                ogs.SetSurfaceForegroundPatternId(solid);
                ogs.SetCutForegroundPatternId(solid);
            }
            ogs.SetSurfaceForegroundPatternColor(c);
            ogs.SetCutForegroundPatternColor(c);
            ogs.SetProjectionLineColor(new RColor((byte)(c.Red * 0.6), (byte)(c.Green * 0.6), (byte)(c.Blue * 0.6)));
        }

        internal static ElementId SolidFill(Document doc)
        {
            FillPatternElement fp = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                .FirstOrDefault(f => { try { return f.GetFillPattern().IsSolidFill; } catch { return false; } });
            return fp != null ? fp.Id : ElementId.InvalidElementId;
        }

        /// <summary>
        /// Vista 3D dedicata: se esiste se ne tolgono le sostituzioni grafiche (si ricolora da zero), se no la si crea.
        /// Stile ombreggiato, nessun template.
        /// </summary>
        private static View3D PrepareView(Document doc, UIDocument uidoc)
        {
            return PrepareView(doc, ViewName);
        }

        /// <summary>Vista 3D dedicata con quel nome: ripulita dalle sostituzioni grafiche se c'è, se no creata.</summary>
        internal static View3D PrepareView(Document doc, string viewName)
        {
            View3D view = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .FirstOrDefault(v => !v.IsTemplate && v.Name == viewName);
            if (view != null)
            {
                var none = new OverrideGraphicSettings();
                foreach (Element e in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
                    try { view.SetElementOverrides(e.Id, none); } catch { }
            }
            else
            {
                ViewFamilyType vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                    .First(x => x.ViewFamily == ViewFamily.ThreeDimensional);
                view = View3D.CreateIsometric(doc, vft.Id);
                try { view.Name = viewName; } catch { }
            }
            try { view.ViewTemplateId = ElementId.InvalidElementId; } catch { }
            try { view.DisplayStyle = DisplayStyle.ShadingWithEdges; } catch { }
            try { view.DetailLevel = ViewDetailLevel.Medium; } catch { }
            return view;
        }
    }

    /// <summary>Riapre l'ultima analisi di «Colora per livello» del progetto attivo, con le esclusioni, senza rifarla.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class LastLevelAnalysisCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (ProjectAvailability.NotProject(commandData, ref message)) return Result.Failed;
            try
            {
                ShowElementHandler.Init();
                IntPtr owner = IntPtr.Zero;
                try { owner = commandData.Application.MainWindowHandle; } catch { }
                string key = Checker.DocumentKey(commandData.Application.ActiveUIDocument.Document);
                if (!LevelLegendForm.HasLast(key))
                {
                    TaskDialog.Show("ModelProof", L.T("In questo progetto l'analisi dei livelli non è ancora stata fatta: usa «Colora per livello»."));
                    return Result.Succeeded;
                }
                LevelLegendForm.ShowLast(key, owner);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("Ultima analisi livelli", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>Riga della legenda: livello, colore, elementi associati e quanti stanno nella fascia di un altro livello.</summary>
    internal sealed class LevelLegendRow
    {
        public string Name = "";
        public byte R, G, B;
        public int Count;
        public int Wrong;
        public int Warnings;      // muri con profilo modificato che arrivano a un altro piano
        public readonly List<long> WrongIds = new List<long>();
        public readonly List<LevelWrongItem> WrongItems = new List<LevelWrongItem>();
    }

    /// <summary>Elemento con la base al piano di un altro livello: ID, categoria, famiglia/tipo, livello associato e piano reale.</summary>
    internal sealed class LevelWrongItem
    {
        public long Id;
        public string Category = "", FamilyType = "", Level = "", Storey = "", Reason = "";
    }
}

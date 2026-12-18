# ModelProof – roadmap

Plugin Revit di model checking: controlli generali del modello, regole informative configurabili, report Excel con
sintesi e foto delle anomalie, verifica di più modelli insieme (ARC, MEP, URS).

## Fatto
- Struttura del progetto per Revit 2024, 2025, 2026 e 2027 (stesso codice, una configurazione per versione).
- Lettura e controllo del file di configurazione del progetto, prova delle regole (MODIFICHE 2–4).
- Verifica del modello aperto: riconoscimento dal nome del file, regole di campi (formato, coerenza, numerazione),
  coordinate e livelli rispetto al riferimento collegato, finestra dei risultati con CSV (MODIFICHE 5–7).
- Correzioni dopo la prima prova su un modello vero: campi facoltativi, componenti annidati e parti di ringhiere e
  scale esclusi, pannelli e montanti non trattati come famiglie caricabili, «se_assente», note sui collegamenti
  (MODIFICHE 8).
- Report diviso per sezione: finestra con regole raggruppate, Excel con foglio di sintesi e un foglio per sezione;
  anomalie selezionate, inquadrate o isolate nel modello (MODIFICHE 9).
- Priorità delle anomalie: errori di struttura, codici non presenti negli elenchi del file («non in elenco»), avvisi,
  con colori diversi; avviso condizionato nella coerenza «(avviso se PARTE = "testo")» (MODIFICHE 10).
- Controllo «nome file»: codice del modello coerente con la descrizione, un solo modello per ruolo; riferimento
  riconosciuto anche dalla descrizione quando il codice è sbagliato (MODIFICHE 11).
- Modello e file di ogni anomalia nella finestra, nel CSV e nell'Excel (MODIFICHE 12).
- Controlli pronti sugli elenchi (parametri condivisi, codice categoria, funzione ammessa, categoria ammessa),
  funzione dei muri e numero del locale nella ZBS (MODIFICHE 16).
- Comando «Interroga collegamento»: ID e parametri degli elementi dei modelli collegati (MODIFICHE 18).
- Comando «Crea abachi»: abachi di controllo configurati nel file delle regole (MODIFICHE 21).
- Righe OK in verde nella finestra, nascoste da «Solo errori» (MODIFICHE 14–15).
- Dettaglio delle coordinate di tutti i file (valori, nord reale, coordinate condivise, posizionamento dei
  collegamenti) nella finestra e nell'Excel (MODIFICHE 13).

## Prossimi passi
Priorità attuale: prima sistemare i controlli geometrici che ci sono già (oggi più falsi positivi che errori veri;
il perimetro è già stato corretto) e portarli nei risultati come gli altri (14); poi 16 e 15.

1. Prove sui modelli veri dei controlli di MODIFICHE 16 (parametri condivisi, codice categoria, funzione ammessa,
   categoria ammessa, funzione dei muri, numero del locale nella ZBS) e correzione dei falsi positivi.
2. Uscite: checklist compilata (copia del modello, solo le colonne dell'esito, con anteprima modificabile; la parte
   «formato» comprende anche i codici non in elenco) e foto automatiche delle anomalie nel report di dettaglio.
3. Controlli generali dagli script Dynamo: dimensione file, locali non posizionati e zone chiuse senza locale,
   modelli generici e famiglie locali, oggetti sovrapposti, collocazione rispetto ai livelli, inventario,
   creazione degli abachi IFC.
4. Verifica di più modelli: oltre ai collegamenti, un set di file aperti in background (mai salvati); prima il
   riferimento, poi gli altri a cascata. Report unico diviso anche per modello (sintesi per file e filtro per
   modello nella finestra).
5. Finestra di configurazione guidata che scrive lo stesso file di testo: elenco delle regole, scheda per regola con
   oggetto, campo, formato costruito a pezzi dai segnaposto, coerenza e numerazione scelte da menu, prova immediata
   sui valori del modello aperto (es. i primi nomi dei tipi); stessa cosa per elenchi, abachi e checklist.
   Dopo: editor a blocchi in stile Dynamo (nodi collegati da fili: sorgente → lettura del campo → formato →
   confronto → esito), con blocchi di base (oggetti, campi, segnaposto, elenchi, coerenza, numerazione, condizioni)
   e blocchi personalizzati salvati e riusabili; il grafo si salva nello stesso file di configurazione.
   Poi, facoltativo: regola proposta a partire da una frase («il Type Mark è CAT.fu.N coerente con il nome») o da
   esempi di valori giusti, mostrata nella finestra guidata per conferma. Con un modello linguistico servirebbe una
   connessione e una scelta sulla riservatezza (il testo delle regole uscirebbe dal computer); in alternativa
   proposta locale dagli esempi (si riconoscono campi, separatori e codici degli elenchi).
6. Mappatura IFC per codice di categoria + funzione (oggi la regola «classe ifc» usa solo il codice di categoria
   ed è un avviso): elenco dedicato nel file di configurazione con classe e tipo predefinito attesi.
7. Falsi positivi confermati: rileggere un Excel di risultati con la colonna «Verifica manuale» compilata e
   ricordare le anomalie segnate «Falso positivo» (per file, regola, elemento e valore) per mostrarle a parte, in
   grigio, nelle verifiche successive; elenco consultabile e annullabile.
8. Da decidere: tolleranze di coordinate e angoli, soglia dell'esito PARZIALE, parametri in lista ma assenti;
   righe OK delle regole di campi nella finestra (tenerle, metterle dietro un'opzione o toglierle dopo le prove).
9. Icone: rifinire tutte le icone della barra (16 e 32 px) nello stile di quelle di PointDeviation (stessa palette,
   tratto e impostazione), così si riconosce che i due plugin sono della stessa casa. Prima di disegnarle prendere
   come modello le icone di PointDeviation (cartella Resources della sua repository).
10. Verifica dopo le annotazioni: quando il modello torna corretto, rifare in automatico i controlli sugli elementi
    segnalati (dagli ID delle annotazioni) e generare un report per annotazione con l'immagine di allora e quella di
    adesso (stessa vista o stessi elementi) e l'esito: risolto, ancora presente, elemento non più nel modello. Da lì
    segnare le annotazioni risolte nella checklist.
11. Possibilità: finestra delle annotazioni su un thread suo (non figlia né di proprietà di una finestra di Revit,
    altrimenti Windows collega l'input dei due thread e torna ad aspettare Revit). Con certi elementi selezionati
    Revit fa a ogni messaggio un giro di aggiornamenti lento (~0,2 s) e la casella di testo va a scatti: «📌 Tieni la
    selezione» è il rimedio attuale. Le richieste a Revit passano già da ExternalEvent; da rifare: le chiamate da
    Revit alla finestra (selezione, avanzamento della verifica, valori dai risultati) con BeginInvoke, la barra dei
    risultati agganciata (oggi ResultsForm sul thread di Revit, da spostare con lei), primo piano e riduzione a icona
    gestiti a parte. In alternativa più piccola: finestrina di scrittura separata su un thread suo.
12. Interfaccia armonizzata (con la barra di PointDeviation e con lo stile della finestra delle annotazioni):
    - Barra di Revit come quella di PointDeviation: gruppi separati da AddSeparator, comandi secondari impilati
      piccoli (AddStackedItems: es. «Ultimi risultati», «Registro», «Impostazioni»), pulsanti a tendina o split
      per le famiglie di comandi (es. i controlli di Geometria), suggerimenti con descrizione lunga; icone come
      da punto 9.
    - Finestre nello stile delle annotazioni (UiTheme: fondo Panel, riquadri bianchi CardPanel con titolo,
      RoundButton/RoundToggle, pulsante principale in Accent, testi d'aiuto in grigio Muted, barra di stato in fondo):
      ResultsForm (in parte già), SettingsForm (ora Button e TabControl standard), ConfigForm, CoordinatesForm,
      GeometryOptionsForm (GroupBox → riquadri), GeometryResultsForm, LevelLegendForm, LinkQueryForm,
      NotesManagerForm, SearchNotesForm, RoleChoiceForm, finestre di domanda (Choice) e di testo (Prompt).
    - Menu (tasto destro e a tendina) con un renderer unico (ToolStripProfessionalRenderer con la palette: fondo
      bianco, evidenziazione Hover, bordo Border, spunte in Accent), applicato da UiTheme a ogni ContextMenuStrip.
    - Elenchi (ListView, DataGridView) con le stesse intestazioni, altezza delle righe e colori di selezione.
    - Anche le finestre e i menu interni di PointDeviation vanno ridisegnati nello stesso stile (di PointDeviation è
      più avanzata solo la barra di Revit): un lavoro unico per i due plugin.
    - Prima di iniziare: confrontare con UiTheme.cs di PointDeviation (palette uguale: Accent 31,114,207 ecc.) e
      tenere un solo UiTheme di riferimento per i due plugin.
13. Registro delle funzioni (fn) per categoria: per ogni coppia categoria + fn, quali famiglie e tipi la usano, in
    quali modelli e progetti (file locale accanto al file regole o nella cartella del plugin, aggiornato a ogni
    verifica; mai nel modello). Usi:
    - elenco «fn usati» per categoria nel report (utile per la documentazione da consegnare);
    - avviso «stessa fn per cose diverse»: stessa categoria e fn, ma descrizioni del nome lontane;
    - avviso «stessa cosa con fn diverse»: stessa categoria, descrizioni quasi uguali, fn diverse;
    - confronto con l'elenco delle funzioni del file regole (fn usate ma non documentate e viceversa).
    Il punto difficile è capire dal solo nome se due elementi sono «la stessa cosa»: confronto della parte libera del
    nome (famiglia e tipo) dopo averla normalizzata (minuscole, senza numeri e misure, parole ordinate) con una soglia
    di somiglianza, e conferma dell'utente sui casi dubbi («stessa cosa» / «cose diverse») ricordata nel registro, così
    la domanda non torna. Partire solo con l'elenco e gli avvisi a soglia alta; le conferme dopo.
14. Controlli geometrici automatici come quelli informativi: ogni controllo geometrico diventa un «controllo = …» del
    file regole (con tolleranze e scarti come chiavi, gravità, sezione) e parte con «Check Model». Righe nei risultati
    con «Inquadra» sul punto del problema (tratto libero, raccordo mancante…), sezione ed esito nel report Excel, falsi
    positivi al posto delle esclusioni separate, frasi della checklist come per gli altri. La vista colorata e il
    disegno in giallo restano come azione sulla riga («Mostra nel 3D»). Opzione per un giro veloce senza i geometrici
    (più lenti), o attivazione per regola.
    Si parte dai controlli geometrici già presenti: uno alla volta, verificato segnalazione per segnalazione su un
    modello di prova (sempre lo stesso, per non aprire altri casi), corretto, e solo allora passato in automatico.
    Dalla riga: clic = selezione e evidenziazione degli elementi, sezione 3D (bounding box) attorno al punto.
    Ordine: (1) perimetro di solai e controsoffitti; (2) raccordi tra muri e sovrapposizioni; (3) elementi a un'altra
    quota; (4) poi la finestra e le esclusioni separate si tolgono o restano solo come vista di dettaglio.
    Prima di passare ciascuno in automatico: verificarlo su un modello vero (script di sola lettura sulla copia aperta
    in Revit, segnalazione per segnalazione) e correggere i falsi positivi del controllo.
15. Confronto con la nuvola di punti in automatico, leggendo i risultati di PointDeviation: una regola «controllo =
    scostamento dalla nuvola» con soglie (es. scostamento medio/massimo, percentuale di superficie fuori tolleranza,
    elementi senza punti) per categoria, che segnala gli elementi fuori soglia nei risultati, nel report e nella
    checklist come gli altri controlli. Da decidere con PointDeviation: da dove leggere i risultati (file di analisi
    salvato accanto al modello, parametri scritti sugli elementi, o richiesta diretta all'altro plugin se caricato),
    con data dell'analisi e nuvola usata (avviso se l'analisi è più vecchia delle modifiche agli elementi). Nessun dato
    del progetto nel codice.
16. PRIORITÀ: dal controllo manuale alla sola verifica. Obiettivo: quello che oggi si trova guardando il modello lo
    trova il plugin, e a mano resta da confermare o scartare. Insieme a 14 (geometrici automatici) e 15 (nuvola).
    a. Inventario dalle annotazioni già scritte (.mpnotes ed Excel delle checklist fatte): per ogni annotazione, se
       un controllo l'avrebbe trovata, se si può automatizzare (e con che controllo) o se è di giudizio; elenco
       ordinato per frequenza, da cui parte l'ordine dei lavori. Misura dei progressi: quota delle annotazioni di una
       checklist già trovate dal plugin. Primo conteggio su due checklist complete: circa 40% geometria (allineamenti,
       raccordi, basi e sommità, intersezioni, elementi non uniti, vuoti), 18% confronto con la nuvola, 29%
       informative (in gran parte già coperte), il resto note generali scritte a mano.
       Vuoti: «non taglia niente» è un controllo semplice; «taglia male» (soglia delle porte tagliata a metà, scalino
       sotto la porta, davanzali, aperture nei solai) va con i geometrici: sondare la quota sotto la soglia e
       confrontarla con i pavimenti ai lati. Da tarare su casi veri.
    b. Incoerenze tra elementi analoghi («scelte differenti per la stessa tipologia di elementi»): gruppi di elementi
       con lo stesso ruolo (sotto le finestre, rivestimenti, velette, pianerottoli…, da posizione rispetto a porte e
       finestre, quota, categoria) e, dentro il gruppo, modi diversi di modellarli (categoria, famiglia, funzione,
       spessore): avviso con le varianti e quanti elementi per variante; ruoli raffinati con le conferme dell'utente.
    c. Raccordi che non tornano a vista: quasi allineamenti (scarti di 1–5 cm tra facce di muri quasi complanari, bordi
       di solai quasi sul muro, basi e quote quasi uguali, aperture quasi allineate in facciata): uno scarto quasi
       nullo ma non nullo è quasi sempre un errore.
       Primo da fare, insieme alla correzione del controllo dei raccordi già presente: capi di muro non uniti
       (nessun join) con la faccia o il capo di un altro muro a pochi mm (sotto 1 mm = unito, oltre 3–5 cm = voluto,
       soglie nel file regole), e facce parallele sfalsate di 1–30 mm; riga con lo scarto in mm, ordinabile.
    d. «Trova simili»: da un'annotazione fatta a mano su elementi che il plugin non ha trovato, cercare nel modello
       gli elementi nella stessa situazione (stesso tipo, posizione relativa, parametro); se ricapita, diventa una
       regola.
    e. Collegamento con PointDeviation (per 15): contratto minimo tra i due plugin (funzione pubblica dell'altro
       plugin chiamata solo se caricato in Revit, nessuna dipendenza alla compilazione); da valutare.

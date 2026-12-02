using System.Globalization;
using System.IO;

namespace NVMeScan;

/// <summary>EFIGS interface language: English, Français, Italiano, Deutsch, Español.</summary>
public enum AppLanguage
{
    English = 0,
    French = 1,
    Italian = 2,
    German = 3,
    Spanish = 4
}

/// <summary>
/// Minimal localization store. Technical NVMe terms (SMART metric names, ECC/Vth retry
/// descriptions, opcodes, SCT codes) intentionally stay in English in every language.
/// Persisted in %LOCALAPPDATA%\NVMeScan\language.txt, defaults to the OS language.
/// </summary>
public static class L10n
{
    public static readonly string[] Names = ["English", "Français", "Italiano", "Deutsch", "Español"];
    public static readonly string[] Codes = ["en", "fr", "it", "de", "es"];

    public static AppLanguage Current { get; private set; } = AppLanguage.English;

    private static readonly string LangFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NVMeScan", "language.txt");

    // Key -> [en, fr, it, de, es]
    private static readonly Dictionary<string, string[]> S = new()
    {
        // Menu headers
        ["Menu.File"] = ["File", "Fichier", "File", "Datei", "Archivo"],
        ["Menu.View"] = ["View", "Affichage", "Vista", "Ansicht", "Vista"],
        ["Menu.Run"] = ["Run", "Exécution", "Esecuzione", "Ausführung", "Ejecución"],
        ["Menu.Options"] = ["Options", "Options", "Opzioni", "Optionen", "Opciones"],
        ["Menu.Help"] = ["Help", "Aide", "Aiuto", "Hilfe", "Ayuda"],
        // File
        ["Menu.ExportJson"] = ["Export run as JSON…", "Exporter le run en JSON…", "Esporta run in JSON…", "Run als JSON exportieren…", "Exportar run como JSON…"],
        ["Menu.ExportCsv"] = ["Export forensics as CSV…", "Exporter l'analyse en CSV…", "Esporta forensics in CSV…", "Forensik als CSV exportieren…", "Exportar forense como CSV…"],
        ["Menu.ExportTxt"] = ["Export report as TXT…", "Exporter le rapport en TXT…", "Esporta report in TXT…", "Bericht als TXT exportieren…", "Exportar informe como TXT…"],
        ["Menu.OpenRuns"] = ["Open runs folder", "Ouvrir le dossier des runs", "Apri cartella run", "Runs-Ordner öffnen", "Abrir carpeta de runs"],
        ["Menu.Exit"] = ["Exit", "Quitter", "Esci", "Beenden", "Salir"],
        // View
        ["Menu.GoDashboard"] = ["Dashboard", "Tableau de bord", "Dashboard", "Dashboard", "Panel"],
        ["Menu.GoDetail"] = ["Drive detail", "Détail du disque", "Dettaglio disco", "Laufwerksdetails", "Detalle del disco"],
        ["Menu.GoSettings"] = ["Settings", "Paramètres", "Impostazioni", "Einstellungen", "Ajustes"],
        ["Menu.GoAudit"] = ["Audit", "Audit", "Audit", "Audit", "Auditoría"],
        ["Menu.Rescan"] = ["Rescan drives", "Réanalyser les disques", "Ricerca dischi", "Laufwerke neu einlesen", "Reexaminar discos"],
        ["Menu.ToggleMap"] = ["Toggle surface map", "Basculer la carte", "Mostra/nascondi mappa", "Karte umschalten", "Alternar mapa"],
        ["Menu.ToggleSmart"] = ["Toggle SMART details", "Basculer les détails SMART", "Mostra/nascondi dettagli SMART", "SMART-Details umschalten", "Alternar detalles SMART"],
        // Run
        ["Menu.RunCheck"] = ["Run 5-stage check", "Lancer le contrôle en 5 étapes", "Avvia check in 5 stadi", "5-Stufen-Prüfung starten", "Iniciar comprobación en 5 etapas"],
        ["Menu.Stop"] = ["Stop run", "Arrêter", "Ferma run", "Stopp", "Detener"],
        ["Menu.Surface"] = ["Surface coverage", "Couverture du scan", "Copertura superficie", "Scan-Abdeckung", "Cobertura"],
        // Options
        ["Menu.Chunk"] = ["Read chunk size", "Taille de bloc de lecture", "Dimensione chunk lettura", "Leseblockgröße", "Tamaño de bloque"],
        ["Menu.Thermal"] = ["Thermal limits", "Seuils thermiques", "Soglie termiche", "Temperaturgrenzen", "Límites térmicos"],
        ["Menu.Language"] = ["Language", "Langue", "Lingua", "Sprache", "Idioma"],
        // Help
        ["Menu.About"] = ["About NVMeScan", "À propos de NVMeScan", "Informazioni su NVMeScan", "Über NVMeScan", "Acerca de NVMeScan"],
        ["Menu.Guarantees"] = ["Read-only guarantees", "Garanties lecture seule", "Garanzie sola lettura", "Nur-Lesen-Garantien", "Garantías de solo lectura"],
        ["Menu.Requirements"] = ["Requirements", "Prérequis", "Requisiti", "Voraussetzungen", "Requisitos"],

        // Sidebar / topbar
        ["Side.Enforced"] = ["● Read-only enforced", "● Lecture seule active", "● Sola lettura attiva", "● Nur-Lesen aktiv", "● Solo lectura activo"],
        ["Top.ReadOnly"] = ["🔒 Read-only surface scan", "🔒 Analyse en lecture seule", "🔒 Scansione in sola lettura", "🔒 Nur-Lese-Scan", "🔒 Escaneo de solo lectura"],

        // Detail
        ["Detail.Back"] = ["← Back to dashboard", "← Retour au tableau de bord", "← Torna alla dashboard", "← Zurück zum Dashboard", "← Volver al panel"],
        ["Detail.Latest"] = ["Latest run — SMART diff", "Dernier run — diff SMART", "Ultima run — diff SMART", "Letzter Lauf — SMART-Diff", "Último run — diff SMART"],
        ["Detail.Show"] = ["Show details", "Afficher les détails", "Mostra dettagli", "Details anzeigen", "Mostrar detalles"],
        ["Detail.Hide"] = ["Hide details", "Masquer les détails", "Nascondi dettagli", "Details ausblenden", "Ocultar detalles"],
        ["Detail.LogPage"] = ["NVMe Log Page 0x02 (Before vs After Surface Scan)", "NVMe Log Page 0x02 (avant vs après le scan)", "NVMe Log Page 0x02 (prima vs dopo la scansione)", "NVMe Log Page 0x02 (vor vs nach dem Scan)", "NVMe Log Page 0x02 (antes vs después del escaneo)"],
        ["Detail.Metric"] = ["Metric", "Métrique", "Metrica", "Metrik", "Métrica"],
        ["Detail.Before"] = ["Before", "Avant", "Prima", "Vor", "Antes"],
        ["Detail.After"] = ["After", "Après", "Dopo", "Nach", "Después"],
        ["Detail.Timeline"] = ["Stage timeline", "Étapes du contrôle", "Timeline stadi", "Stufenverlauf", "Etapas"],
        ["Detail.History"] = ["Run history", "Historique des runs", "Cronologia run", "Lauf-Verlauf", "Historial"],

        // Stages
        ["Stage.S1"] = ["SMART (before)", "SMART (avant)", "SMART (prima)", "SMART (vorher)", "SMART (antes)"],
        ["Stage.S2"] = ["Self-test", "Auto-test", "Self-test", "Selbsttest", "Autoprueba"],
        ["Stage.S2sub"] = ["NVMe Admin 0x14 · Log 0x06", "NVMe Admin 0x14 · Log 0x06", "NVMe Admin 0x14 · Log 0x06", "NVMe Admin 0x14 · Log 0x06", "NVMe Admin 0x14 · Log 0x06"],
        ["Stage.S2subAta"] = ["ATA SMART status + thresholds", "Statut SMART + seuils ATA", "Stato SMART + soglie ATA", "ATA-SMART-Status + Schwellen", "Estado SMART + umbrales ATA"],
        ["Stage.S3"] = ["Surface scan & leakage verification", "Scan de surface et vérification", "Scansione superficie e verifica leakage", "Oberflächenscan & Leakage-Prüfung", "Escaneo de superficie y verificación"],
        ["Stage.S3sub"] = ["Read-only · 1 MB chunks + 4 KB drill-down · 5-pass cache-flushed reread", "Lecture seule · blocs 1 Mo + drill-down 4 Ko · 5 passes avec purge", "Sola lettura · chunk 1 MB + drill-down 4 KB · 5 pass con flush cache", "Nur Lesen · 1-MB-Blöcke + 4-KB-Drilldown · 5 Durchgänge mit Flush", "Solo lectura · bloques 1 MB + drill-down 4 KB · 5 pasadas con purga"],
        ["Stage.S4"] = ["SMART (after)", "SMART (après)", "SMART (dopo)", "SMART (nachher)", "SMART (después)"],
        ["Stage.S5"] = ["Verdict", "Verdict", "Verdetto", "Ergebnis", "Veredicto"],

        // Heroes
        ["Hero.SpeedNote"] = ["EMA 120 ms · amber = slow · red = URE", "EMA 120 ms · ambre = lent · rouge = URE", "EMA 120 ms · ambra = lento · rosso = URE", "EMA 120 ms · gelb = langsam · rot = URE", "EMA 120 ms · ámbar = lento · rojo = URE"],
        ["Hero.TempNote"] = ["pause ≥ {0} °C · resume ≤ {1} °C", "pause ≥ {0} °C · reprise ≤ {1} °C", "pausa ≥ {0} °C · ripresa ≤ {1} °C", "Pause ≥ {0} °C · weiter ≤ {1} °C", "pausa ≥ {0} °C · seguir ≤ {1} °C"],
        ["Hero.Avg"] = ["avg {0} GB/s · {1} samples", "moy. {0} Go/s · {1} échantillons", "media {0} GB/s · {1} campioni", "Ø {0} GB/s · {1} Samples", "prom. {0} GB/s · {1} muestras"],
        ["Hero.AvgEmpty"] = ["avg —", "moy. —", "media —", "Ø —", "prom. —"],
        ["Hero.AvgUnit"] = ["GB/s AVG", "Go/s MOY.", "GB/s MEDIA", "GB/s Ø", "GB/s PROM."],
        ["Hero.Live"] = ["live {0} GB/s · {1} samples", "inst. {0} Go/s · {1} éch.", "ist. {0} GB/s · {1} campioni", "akt. {0} GB/s · {1} Samples", "inst. {0} GB/s · {1} muestras"],
        ["Hero.LiveEmpty"] = ["live —", "inst. —", "ist. —", "akt. —", "inst. —"],
        ["Hero.MinMax"] = ["min {0} · max {1} · peak {2} GB/s", "min {0} · max {1} · pic {2} Go/s", "min {0} · max {1} · picco {2} GB/s", "min {0} · max {1} · max. {2} GB/s", "mín. {0} · máx. {1} · pico {2} GB/s"],
        ["Hero.MinMaxEmpty"] = ["min — · max —", "min — · max —", "min — · max —", "min — · max —", "mín. — · máx. —"],
        ["P.Peak"] = ["Measuring peak speed…", "Mesure du pic…", "Misura del picco…", "Peak-Messung…", "Midiendo pico…"],
        ["Hero.TempPeak"] = ["peak {0} °C · {1} samples", "pic {0} °C · {1} échantillons", "picco {0} °C · {1} campioni", "max. {0} °C · {1} Samples", "pico {0} °C · {1} muestras"],
        ["Hero.TempPeakEmpty"] = ["peak —", "pic —", "picco —", "max. —", "pico —"],
        ["Hero.TempMinMax"] = ["min {0} · max {1} °C", "min {0} · max {1} °C", "min {0} · max {1} °C", "min {0} · max {1} °C", "mín. {0} · máx. {1} °C"],
        ["Hero.Waiting"] = ["Awaiting data — press Run", "En attente — lancez un run", "In attesa di dati — premi Run", "Warte auf Daten — Run starten", "Esperando datos — pulse Run"],

        // Surface map
        ["Map.Title"] = ["SURFACE MAP — READ-ONLY VERIFY", "CARTE DE SURFACE — LECTURE SEULE", "MAPPA SUPERFICIE — SOLA LETTURA", "OBERFLÄCHENKARTE — NUR LESEN", "MAPA DE SUPERFICIE — SOLO LECTURA"],
        ["Map.Meta"] = ["Surface {0}% · Scanned {1} of {2} GB · LBA 0–{3} · {4} GB/s avg", "Surface {0} % · scanné {1} sur {2} Go · LBA 0–{3} · {4} Go/s moy.", "Superficie {0}% · scansionati {1} di {2} GB · LBA 0–{3} · {4} GB/s media", "Fläche {0} % · {1} von {2} GB gescannt · LBA 0–{3} · {4} GB/s Ø", "Superficie {0}% · escaneados {1} de {2} GB · LBA 0–{3} · {4} GB/s prom."],
        ["Map.Hover"] = ["Hover block to inspect LBA & read-retry signature", "Survolez un bloc pour voir LBA et signature", "Passa su un blocco per LBA e firma read-retry", "Block hovern für LBA & Read-Retry-Signatur", "Pase sobre un bloque para ver LBA y firma"],
        ["Legend.Fast"] = ["<1ms healthy ({0})", "<1 ms sain ({0})", "<1 ms sani ({0})", "<1 ms gesund ({0})", "<1 ms sanos ({0})"],
        ["Legend.Norm"] = ["1–10ms normal ({0})", "1–10 ms normal ({0})", "1–10 ms normali ({0})", "1–10 ms normal ({0})", "1–10 ms normales ({0})"],
        ["Legend.Slow"] = ["10–250ms LDPC reread / leakage ({0})", "10–250 ms relectures LDPC / fuite ({0})", "10–250 ms reread LDPC / leakage ({0})", "10–250 ms LDPC-Rereads / Leakage ({0})", "10–250 ms relecturas LDPC / fuga ({0})"],
        ["Legend.Bad"] = ["Unrecoverable URE ({0})", "URE irrécupérable ({0})", "URE irrecuperabile ({0})", "Unwiederherstellbar URE ({0})", "URE irrecuperable ({0})"],
        ["Temp.LivePeak"] = ["Live {0} °C · Peak {1} °C (No thermal throttling)", "Actuel {0} °C · pic {1} °C (pas de throttling)", "Live {0} °C · picco {1} °C (nessun throttling)", "Aktuell {0} °C · max. {1} °C (kein Throttling)", "Actual {0} °C · pico {1} °C (sin throttling)"],
        ["Temp.PeakOnly"] = ["Peak temp: {0} °C (No thermal throttling)", "Pic : {0} °C (pas de throttling)", "Picco: {0} °C (nessun throttling)", "Max.: {0} °C (kein Throttling)", "Pico: {0} °C (sin throttling)"],

        // Forensics
        ["For.Title"] = ["Slow & bad block forensics — 5-pass reread with 64 MB controller cache eviction", "Analyse blocs lents/défectueux — 5 passes avec purge 64 Mo", "Forensics blocchi lenti/difettosi — 5 pass con eviction 64 MB", "Forensik langsamer/defekter Blöcke — 5 Durchgänge, 64-MB-Eviction", "Forense de bloques lentos/defectuosos — 5 pasadas, purga 64 MB"],
        ["For.Sub"] = ["Distinguishes NAND charge leakage (Vth drift) from transient OS/GC jitter", "Distingue la fuite de charge NAND (dérive Vth) du jitter OS/GC", "Distingue charge leakage NAND (drift Vth) da jitter OS/GC", "Unterscheidet NAND-Ladungsverlust (Vth-Drift) von OS/GC-Jitter", "Distingue la fuga de carga NAND (deriva Vth) del jitter OS/GC"],
        ["For.Lba"] = ["LBA / File", "LBA / Fichier", "LBA / File", "LBA / Datei", "LBA / Archivo"],
        ["For.Scan"] = ["Scan", "Scan", "Scan", "Scan", "Escaneo"],
        ["For.Passes"] = ["5-Pass Cache-Flushed Reread (ms)", "5 passes avec purge (ms)", "5 pass con flush (ms)", "5 Durchgänge mit Flush (ms)", "5 pasadas con purga (ms)"],
        ["For.Ecc"] = ["Est. ECC / Rereads", "ECC estimée / relectures", "ECC stimata / reread", "ECC-Schätzung / Rereads", "ECC est. / relecturas"],
        ["For.Age"] = ["Write Age", "Âge", "Età scrittura", "Schreibalter", "Antigüedad"],
        ["For.Diag"] = ["Diagnosis", "Diagnostic", "Diagnosi", "Diagnose", "Diagnóstico"],

        // Dashboard
        ["Dash.Title"] = ["NVMe Drives", "Disques NVMe", "Dischi NVMe", "NVMe-Laufwerke", "Discos NVMe"],
        ["Dash.Sub"] = ["Select an NVMe drive to inspect or execute a 5-stage read-only verification run", "Sélectionnez un disque pour l'inspecter ou lancer la vérification", "Seleziona un disco per ispezionarlo o avviare la verifica in 5 stadi", "Laufwerk wählen zum Prüfen oder für die 5-Stufen-Prüfung", "Seleccione un disco para inspeccionarlo o verificarlo"],
        ["Dash.Inspect"] = ["Inspect →", "Inspecter →", "Ispeziona →", "Prüfen →", "Inspeccionar →"],
        ["Dash.Empty"] = ["No NVMe drives found — connect a drive and restart as Administrator.", "Aucun disque NVMe — connectez un disque et redémarrez en administrateur.", "Nessun disco NVMe — collega un disco e riavvia come amministratore.", "Keine NVMe-Laufwerke — Laufwerk anschließen und als Administrator neu starten.", "No hay discos NVMe — conecte uno y reinicie como administrador."],
        ["Dash.Summary"] = ["Temp {0} °C · Spare {1}% · Media errors: {2} · POH: {3} h", "Temp {0} °C · réserve {1} % · erreurs : {2} · H {3} h", "Temp {0} °C · spare {1}% · errori media: {2} · POH: {3} h", "Temp {0} °C · Reserve {1} % · Medienfehler: {2} · Std {3} h", "Temp {0} °C · reserva {1}% · errores: {2} · horas {3} h"],
        ["Dash.SummaryAta"] = ["Temp {0} °C · Reallocated: {1} · Pending: {2} · POH: {3} h", "Temp {0} °C · réalloués : {1} · en attente : {2} · H {3} h", "Temp {0} °C · riallocati: {1} · pendenti: {2} · POH: {3} h", "Temp {0} °C · realloziert: {1} · schwebend: {2} · Std {3} h", "Temp {0} °C · reasignados: {1} · pendientes: {2} · horas {3} h"],
        ["Dash.Ready"] = ["Ready for read-only verification", "Prêt pour la vérification", "Pronto per la verifica in sola lettura", "Bereit für Nur-Lese-Prüfung", "Listo para verificación"],
        ["Dash.NoDrive"] = ["No NVMe drives found", "Aucun disque NVMe détecté", "Nessun disco NVMe trovato", "Keine NVMe-Laufwerke gefunden", "No hay discos NVMe"],
        ["Dash.NoDriveSub"] = ["No readable PhysicalDrive found — run as Administrator", "Aucun PhysicalDrive lisible — exécuter en administrateur", "Nessun PhysicalDrive leggibile — avvia come amministratore", "Kein lesbares PhysicalDrive — als Administrator starten", "Ningún PhysicalDrive legible — ejecutar como administrador"],

        // Settings
        ["Set.Title"] = ["Settings", "Paramètres", "Impostazioni", "Einstellungen", "Ajustes"],
        ["Set.Sub"] = ["Configure the 5-stage read-only verification pipeline and NAND charge leakage forensics", "Configurez le pipeline de vérification et l'analyse du leakage NAND", "Configura la pipeline di verifica e le forensics charge leakage", "Prüfpipeline und NAND-Leakage-Forensik konfigurieren", "Configure la verificación y la forense"],
        ["Set.LockT"] = ["Write-protection hardware/software lock", "Verrouillage écriture matériel/logiciel", "Blocco scrittura hardware/software", "Schreibschutz (Hardware/Software)", "Bloqueo de escritura hardware/software"],
        ["Set.LockD"] = ["Enforce GENERIC_READ handles and block all write/format/trim NVMe opcodes in ReadOnlyGuard", "Handles GENERIC_READ imposés, opcodes écriture/format/trim bloqués", "Handle GENERIC_READ imposti, opcode write/format/trim bloccati", "GENERIC_READ erzwungen, Write/Format/Trim blockiert", "GENERIC_READ impuesto, escritura/formato/trim bloqueados"],
        ["Set.LockBadge"] = ["Always active (Hardcoded)", "Toujours actif", "Sempre attivo", "Immer aktiv", "Siempre activo"],
        ["Set.DstT"] = ["Stage 2 — Hardware Self-test mode", "Étape 2 — Auto-test matériel", "Stadio 2 — Self-test hardware", "Stufe 2 — Hardware-Selbsttest", "Etapa 2 — Autoprueba de hardware"],
        ["Set.DstD"] = ["NVMe Admin Command 0x14 + Log Page 0x06 check executed before surface scan", "Commande NVMe Admin 0x14 + Log 0x06 avant le scan", "Comando NVMe Admin 0x14 + Log 0x06 prima della scansione", "NVMe-Admin 0x14 + Log 0x06 vor dem Scan", "Comando NVMe Admin 0x14 + Log 0x06 antes del escaneo"],
        ["Set.DstV"] = ["Short DST (0x1 — ~2 min)", "DST court (0x1 — ~2 min)", "Short DST (0x1 — ~2 min)", "Kurzer DST (0x1 — ~2 Min.)", "DST corto (0x1 — ~2 min)"],
        ["Set.CovT"] = ["Stage 3 — Surface scan disk coverage (25% – 100%)", "Étape 3 — Couverture du scan (25 % – 100 %)", "Stadio 3 — Copertura scansione (25% – 100%)", "Stufe 3 — Scan-Abdeckung (25 % – 100 %)", "Etapa 3 — Cobertura (25 % – 100 %)"],
        ["Set.CovD"] = ["Percentage of LBA capacity to scan in 25% steps (25%, 50%, 75%, 100% full disk)", "Pourcentage de capacité LBA par pas de 25 %", "Percentuale di capacità LBA a passi del 25%", "LBA-Anteil in 25-%-Schritten", "Porcentaje de LBA en pasos del 25 %"],
        ["Set.CovFull"] = ["100% (Full disk · Step 25%)", "100 % (disque entier · pas 25 %)", "100% (disco intero · passo 25%)", "100 % (gesamt · 25-%-Schritte)", "100 % (entero · paso 25 %)"],
        ["Set.CovPartial"] = ["{0}% (Partial disk · Step 25%)", "{0} % (partiel · pas 25 %)", "{0}% (parziale · passo 25%)", "{0} % (teilweise · 25-%-Schritte)", "{0} % (parcial · paso 25 %)"],
        ["Set.SurfaceBtn"] = ["Surface: {0}%", "Surface : {0} %", "Superficie: {0}%", "Fläche: {0} %", "Superficie: {0}%"],
        ["Set.ForT"] = ["Stage 3 — Slow-block charge leakage forensics", "Étape 3 — Analyse du leakage", "Stadio 3 — Forensics leakage blocchi lenti", "Stufe 3 — Leakage-Forensik", "Etapa 3 — Forense de fuga"],
        ["Set.ForD"] = ["Perform 5-pass reread with 64 MB controller SRAM/DRAM cache eviction on blocks > 10 ms", "5 passes avec purge 64 Mo sur blocs > 10 ms", "5 pass con eviction cache 64 MB su blocchi > 10 ms", "5 Durchgänge mit 64-MB-Eviction bei Blöcken > 10 ms", "5 pasadas con purga de 64 MB en bloques > 10 ms"],
        ["Set.ForV"] = ["5-Pass Reread + 64 MB Cache Evict + NTFS Write-Age", "5 passes + purge 64 Mo + âge NTFS", "5 pass + eviction 64 MB + write-age NTFS", "5 Durchgänge + 64-MB-Eviction + NTFS-Alter", "5 pasadas + purga 64 MB + edad NTFS"],
        ["Set.ThermalT"] = ["Thermal cool-down auto-pause", "Pause auto en cas de surchauffe", "Auto-pausa per cool-down termico", "Thermo-Auto-Pause", "Pausa automática por temperatura"],
        ["Set.ThermalD"] = ["Pause the surface scan at {0} °C to prevent thermal throttling false positives", "Pause du scan à {0} °C contre les faux positifs de throttling", "Pausa la scansione a {0} °C contro falsi positivi da throttling", "Scan bei {0} °C pausieren gegen Throttling-Fehler", "Pausar a {0} °C contra falsos positivos"],
        ["Set.ThermalV"] = ["Pause ≥ {0} °C / Resume ≤ {1} °C", "Pause ≥ {0} °C / reprise ≤ {1} °C", "Pausa ≥ {0} °C / ripresa ≤ {1} °C", "Pause ≥ {0} °C / weiter ≤ {1} °C", "Pausa ≥ {0} °C / seguir ≤ {1} °C"],
        ["Set.PrioT"] = ["High process priority during scan", "Priorité haute pendant le scan", "Priorità alta durante la scansione", "Hohe Priorität beim Scan", "Prioridad alta durante el escaneo"],
        ["Set.PrioD"] = ["Fewer OS interruptions, smoother speed curve (restored after the run)", "Moins d'interruptions OS, courbe plus stable (restauré après)", "Meno interruzioni OS, curva più stabile (ripristinata dopo)", "Weniger OS-Unterbrechungen, stabilere Kurve (wird zurückgesetzt)", "Menos interrupciones, curva más estable (se restaura después)"],
        ["Set.PrioOn"] = ["Enabled", "Activé", "Attiva", "Aktiv", "Activada"],
        ["Set.LangT"] = ["Interface language", "Langue de l'interface", "Lingua interfaccia", "Oberflächensprache", "Idioma de la interfaz"],
        ["Set.LangD"] = ["Applies immediately to menus, views and new reports", "Appliquée aussitôt aux menus, vues et rapports", "Applicata subito a menu, viste e nuovi report", "Gilt sofort für Menüs, Ansichten und Berichte", "Se aplica al instante a menús, vistas e informes"],

        // Audit
        ["Audit.Title"] = ["Audit log", "Journal d'audit", "Registro audit", "Audit-Protokoll", "Registro de auditoría"],
        ["Audit.Sub"] = ["Immutable record of executed NVMe IOCTLs and 5-stage read-only verification runs", "Trace immuable des IOCTL NVMe et des runs", "Record immutabile di IOCTL NVMe e run", "Unveränderliches Protokoll der NVMe-IOCTLs und Läufe", "Registro inmutable de IOCTL NVMe y runs"],
        ["Audit.Time"] = ["Timestamp", "Horodatage", "Timestamp", "Zeitstempel", "Marca temporal"],
        ["Audit.Serial"] = ["Serial", "Série", "Seriale", "Serie", "Serie"],
        ["Audit.Op"] = ["Operation / Pipeline", "Opération / Pipeline", "Operazione / Pipeline", "Vorgang / Pipeline", "Operación / Canalización"],
        ["Audit.Verdict"] = ["Verdict", "Verdict", "Verdetto", "Ergebnis", "Veredicto"],

        // Run buttons
        ["Run.Go"] = ["START", "START", "START", "START", "START"],
        ["Run.Stop"] = ["STOP", "STOP", "STOP", "STOP", "STOP"],
        ["Run.ShowMap"] = ["Show surface map", "Afficher la carte", "Mostra mappa", "Karte anzeigen", "Mostrar mapa"],
        ["Run.HideMap"] = ["Hide surface map", "Masquer la carte", "Nascondi mappa", "Karte ausblenden", "Ocultar mapa"],

        // Status / verdict
        ["Status.Waiting"] = ["Waiting", "En attente", "In attesa", "Wartend", "En espera"],
        ["Status.Running"] = ["Running", "En cours", "In corso", "Läuft", "En curso"],
        ["Status.Done"] = ["Done", "Terminé", "Completato", "Fertig", "Listo"],
        ["Verdict.Pass"] = ["Pass", "Réussi", "Pass", "Bestanden", "Apto"],
        ["Verdict.Warn"] = ["Warn", "Alerte", "Warn", "Warnung", "Aviso"],
        ["Verdict.Fail"] = ["Fail", "Échec", "Fail", "Fehler", "Fallo"],
        ["Verdict.Running"] = ["Running", "En cours", "In corso", "Läuft", "En curso"],

        // SMART summary
        ["Smart.NoChanges"] = ["No changes — SMART stable after scan", "Aucun changement — SMART stable", "Nessuna variazione — SMART stabile", "Keine Änderungen — SMART stabil", "Sin cambios — SMART estable"],
        ["Smart.Changes1"] = ["1 change · {0}", "1 changement · {0}", "1 variazione · {0}", "1 Änderung · {0}", "1 cambio · {0}"],
        ["Smart.ChangesN"] = ["{0} changes · {1}", "{0} changements · {1}", "{0} variazioni · {1}", "{0} Änderungen · {1}", "{0} cambios · {1}"],

        // Forensic diagnosis / write age
        ["Diag.Leakage"] = ["Charge leakage (Retention)", "Fuite de charge (rétention)", "Charge leakage (ritenzione)", "Ladungsverlust (Retention)", "Fuga de carga (retención)"],
        ["Diag.Wear"] = ["Oxide cell wear", "Usure de l'oxyde", "Usura ossido", "Oxid-Verschleiß", "Desgaste del óxido"],
        ["Diag.Refreshed"] = ["Auto-refreshed by FTL", "Rafraîchi par le FTL", "Auto-rifrescato dal FTL", "Vom FTL aufgefrischt", "Regenerado por el FTL"],
        ["Diag.Jitter"] = ["Transient jitter (Ignored)", "Jitter transitoire (ignoré)", "Jitter transitorio (ignorato)", "Transientes Jitter (ignoriert)", "Jitter transitorio (ignorado)"],
        ["Diag.Ure"] = ["Unrecoverable URE", "URE irrécupérable", "URE irrecuperabile", "Unwiederherstellbarer URE", "URE irrecuperable"],
        ["Diag.SlowSector"] = ["Slow sector (mechanical)", "Secteur lent (mécanique)", "Settore lento (meccanico)", "Langsamer Sektor (mechanisch)", "Sector lento (mecánico)"],
        ["Age.Unallocated"] = ["Unallocated", "Non alloué", "Non allocato", "Nicht zugeordnet", "Sin asignar"],
        ["Age.Today"] = ["Today", "Aujourd'hui", "Oggi", "Heute", "Hoy"],
        ["Age.Days"] = ["{0} days ago", "il y a {0} j", "{0} giorni fa", "vor {0} Tagen", "hace {0} días"],
        ["Age.Months"] = ["{0} mo ago", "il y a {0} mois", "{0} mesi fa", "vor {0} Mon.", "hace {0} meses"],

        // Cell hover
        ["Hover.Block"] = ["Block", "Bloc", "Blocco", "Block", "Bloque"],
        ["Hover.Waiting"] = ["Waiting", "En attente", "In attesa", "Wartend", "En espera"],

        // Messages
        ["Msg.RawTitle"] = ["Raw LBA Read unavailable", "Lecture LBA indisponible", "Lettura LBA raw non disponibile", "Raw-LBA nicht verfügbar", "LBA no disponible"],
        ["Msg.RawText"] = ["Raw read of {0} failed (disk busy or locked).\n\n• Press YES to run a demo simulation.\n• Press NO to cancel.", "Lecture brute de {0} impossible (disque occupé ou verrouillé).\n\n• OUI pour une simulation.\n• NON pour annuler.", "Lettura raw di {0} non riuscita (disco in uso o bloccato).\n\n• Premi SÌ per una simulazione dimostrativa.\n• Premi NO per annullare.", "Raw-Lesen von {0} fehlgeschlagen (belegt oder gesperrt).\n\n• JA für Demo-Simulation.\n• NEIN zum Abbrechen.", "Lectura de {0} fallida (ocupado o bloqueado).\n\n• SÍ para una simulación.\n• NO para cancelar."],
        ["Msg.ScanError"] = ["Scan Error", "Erreur de scan", "Errore scansione", "Scan-Fehler", "Error de escaneo"],
        ["Msg.About"] = ["NVMeScan {0}\nRead-only NVMe verify, badblocks & self-test.\nGENERIC_READ handles only — no write/format/trim opcode exists in the binary.\nRequires: Windows 10/11 x64/ARM64, .NET 8 Desktop Runtime, Administrator rights.", "NVMeScan {0}\nVérification NVMe en lecture seule.\nHandles GENERIC_READ uniquement — aucun opcode d'écriture dans le binaire.\nRequis : Windows 10/11 x64/ARM64, .NET 8, droits administrateur.", "NVMeScan {0}\nVerifica NVMe in sola lettura, badblocks & self-test.\nSolo handle GENERIC_READ — nessun opcode di scrittura nel binario.\nRichiede: Windows 10/11 x64/ARM64, .NET 8 Desktop Runtime, diritti amministratore.", "NVMeScan {0}\nNur-Lese-NVMe-Prüfung, Badblocks & Selbsttest.\nNur GENERIC_READ — keine Write-Opcodes in der Binärdatei.\nVoraussetzungen: Windows 10/11 x64/ARM64, .NET 8, Administratorrechte.", "NVMeScan {0}\nVerificación NVMe de solo lectura.\nSolo handles GENERIC_READ — sin opcodes de escritura en el binario.\nRequiere: Windows 10/11 x64/ARM64, .NET 8, permisos de administrador."],
        ["Msg.Guarantees"] = ["Every drive handle opens with GENERIC_READ + FILE_SHARE_READ/WRITE.\nReadOnlyGuard allows only non-destructive NVMe opcodes:\n0x02 Get Log Page · 0x06 Identify · 0x0C Verify · 0x14 Device Self-Test.\nNo write, format, sanitize or trim command exists in the binary.", "Chaque disque est ouvert en GENERIC_READ.\nSeuls les opcodes non destructifs sont autorisés :\n0x02 Log Page · 0x06 Identify · 0x0C Verify · 0x14 Self-Test.\nAucune commande d'écriture, format ou trim dans le binaire.", "Ogni handle apre in GENERIC_READ + FILE_SHARE_READ/WRITE.\nSolo opcode NVMe non distruttivi:\n0x02 Log Page · 0x06 Identify · 0x0C Verify · 0x14 Self-Test.\nNessun comando write/format/sanitize/trim nel binario.", "Jedes Laufwerk öffnet mit GENERIC_READ.\nNur zerstörungsfreie Opcodes:\n0x02 Log Page · 0x06 Identify · 0x0C Verify · 0x14 Self-Test.\nKeine Write/Format/Trim-Befehle in der Binärdatei.", "Cada disco se abre con GENERIC_READ.\nSolo opcodes no destructivos:\n0x02 Log Page · 0x06 Identify · 0x0C Verify · 0x14 Self-Test.\nNingún comando de escritura/formato/trim en el binario."],
        ["Msg.Requirements"] = ["Windows 10/11 x64 or ARM64\n.NET 8 Desktop Runtime (x64)\nAdministrator rights (raw LBA read on \\\\.\\PhysicalDriveN)\nReports per-user in %LOCALAPPDATA%\\NVMeScan\\runs.", "Windows 10/11 x64 ou ARM64\n.NET 8 Desktop Runtime\nDroits administrateur (lecture LBA brute)\nRapports dans %LOCALAPPDATA%\\NVMeScan\\runs.", "Windows 10/11 x64 o ARM64\n.NET 8 Desktop Runtime (x64)\nDiritti amministratore (lettura LBA raw)\nReport in %LOCALAPPDATA%\\NVMeScan\\runs.", "Windows 10/11 x64 oder ARM64\n.NET 8 Desktop Runtime\nAdministratorrechte (Raw-LBA-Lesen)\nBerichte unter %LOCALAPPDATA%\\NVMeScan\\runs.", "Windows 10/11 x64 o ARM64\n.NET 8 Desktop Runtime\nPermisos de administrador (lectura LBA)\nInformes en %LOCALAPPDATA%\\NVMeScan\\runs."],

        // Verdict reasons
        ["R.Oxide"] = ["oxide wear", "usure oxyde", "usura ossido", "Oxid-Verschleiß", "desgaste óxido"],
        ["R.Media"] = ["+{0} media errors", "+{0} erreurs media", "+{0} errori media", "+{0} Medienfehler", "+{0} errores de medios"],
        ["R.Dst"] = ["self-test failed", "auto-test échoué", "self-test fallito", "Selbsttest fehlgeschlagen", "autoprueba fallida"],
        ["R.Leak"] = ["{0} charge leakage", "{0} fuite(s) de charge", "{0} charge leakage", "{0} Ladungsverluste", "{0} fugas de carga"],
        ["R.Realloc"] = ["+{0} reallocated sectors", "+{0} secteurs réalloués", "+{0} settori riallocati", "+{0} reallozierte Sektoren", "+{0} sectores reasignados"],
        ["R.SlowSector"] = ["{0} slow sectors", "{0} secteurs lents", "{0} settori lenti", "{0} langsame Sektoren", "{0} sectores lentos"],
        ["R.Smart"] = ["SMART failure (status/threshold)", "Échec SMART (statut/seuil)", "SMART fallito (stato/soglia)", "SMART-Fehler (Status/Schwelle)", "Fallo SMART (estado/umbral)"],
        ["R.PassDetail"] = ["surface + controller verified, no new errors", "surface + contrôleur vérifiés, aucune erreur", "superficie + controller verificati, nessun errore", "Oberfläche + Controller verifiziert, keine Fehler", "superficie + controlador verificados, sin errores"],
        ["R.Pending"] = ["Awaiting run — press Run 5-stage check (Read-Only)", "En attente — lancez le contrôle en 5 étapes", "In attesa di run — premi Run 5-stage check (Read-Only)", "Bereit — 5-Stufen-Prüfung starten", "En espera — pulse Run"],

        // Live progress
        ["P.Cooling"] = ["Cool-down ({0} °C → {1} °C)", "Refroidissement ({0} °C → {1} °C)", "Cool-down ({0} °C → {1} °C)", "Abkühlung ({0} °C → {1} °C)", "Enfriamiento ({0} °C → {1} °C)"],
        ["P.Scanned"] = ["{0}% · Scanned {1} of {2} GB", "{0} % · scanné {1} sur {2} Go", "{0}% · scansionati {1} di {2} GB", "{0} % · {1} von {2} GB", "{0}% · {1} de {2} GB"],
        ["P.DoneDisk"] = ["Done ({0}% disk)", "Terminé ({0} % disque)", "Completato ({0}% disco)", "Fertig ({0} % Platte)", "Listo ({0}% disco)"],
        ["P.RunningPct"] = ["Running ({0}% · {1} of {2} GB)", "En cours ({0} % · {1} sur {2} Go)", "In corso ({0}% · {1} di {2} GB)", "Läuft ({0} % · {1} von {2} GB)", "En curso ({0}% · {1} de {2} GB)"],
    };

    public static void Init()
    {
        AppLanguage detected = DetectSystem();
        try
        {
            if (File.Exists(LangFile))
            {
                string code = File.ReadAllText(LangFile).Trim().ToLowerInvariant();
                int idx = Array.IndexOf(Codes, code);
                if (idx >= 0)
                {
                    Current = (AppLanguage)idx;
                    return;
                }
            }
        }
        catch { /* best-effort: fall back to system language */ }
        Current = detected;
    }

    public static void SetLanguage(AppLanguage lang)
    {
        Current = lang;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LangFile)!);
            File.WriteAllText(LangFile, Codes[(int)lang]);
        }
        catch { /* best-effort */ }
    }

    public static string T(string key)
    {
        if (S.TryGetValue(key, out var arr))
        {
            int i = (int)Current;
            if (i >= 0 && i < arr.Length)
                return arr[i];
            return arr[0];
        }
        return key;
    }

    public static string T(string key, params object[] args)
    {
        string fmt = T(key);
        try { return string.Format(CultureInfo.InvariantCulture, fmt, args); }
        catch { return fmt; }
    }

    /// <summary>Maps a status label in any EFIGS language back to its key.</summary>
    public static string? StatusKeyFromText(string text)
    {
        foreach (var key in new[] { "Status.Waiting", "Status.Running", "Status.Done" })
        {
            if (S.TryGetValue(key, out var arr) && arr.Contains(text))
                return key;
        }
        return null;
    }

    public static string VerdictLabel(RunVerdict verdict) => verdict switch
    {
        RunVerdict.Fail => T("Verdict.Fail"),
        RunVerdict.Warn => T("Verdict.Warn"),
        RunVerdict.Running => T("Verdict.Running"),
        _ => T("Verdict.Pass"),
    };

    private static AppLanguage DetectSystem()
    {
        try
        {
            string two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
            int idx = Array.IndexOf(Codes, two);
            if (idx >= 0)
                return (AppLanguage)idx;
        }
        catch { }
        return AppLanguage.English;
    }
}

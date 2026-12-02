# TODO — richieste utente

Legenda: `[x]` fatta · `[ ]` da fare · `[~]` in corso

## Fatte

- [x] Chiarire se la temperatura entra nel verdetto di salute (risposta: solo guard-rail, non criterio Pass/Warn/Fail)
- [x] Aggiungere il grafico della temperatura (storicizzato + hero live + soglia 72 °C)
- [x] Rimuovere il disco demo "Samsung SSD 970 EVO Plus / Reference Forensic Profile" dalla Dashboard
- [x] Layout interfaccia a due colonne (Stage 1|2, hero velocità|temperatura, Stage 4|5)

## In corso / da fare

- [x] Lingue EFIGS (EN/FR/IT/DE/ES) — `src/L10n.cs` cablato in UI, selettore in Settings + menu Opzioni, persistenza in `%LOCALAPPDATA%\NVMeScan\language.txt`, auto-detect lingua OS
- [x] Menu File / impostazioni + tutto il necessario — barra menu (File, Vista, Esecuzione, Opzioni, Aiuto), export run JSON / forensics CSV / report TXT, Apri cartella run, Rescan dischi, scorciatoie (F5, Ctrl+R, Ctrl+S, Esc), About / garanzie / requisiti
- [x] Completare "il resto" (build Release 0 errori, 0 warning)
- [x] Hero velocità: media in grande, istantanea in piccolo (etichette AVG/live localizzate EFIGS)
- [x] Layout per schermi ≥1920: finestra 1600×900 (min 1400×800), contenuto max 1480, mappa 1024 celle a 300px, grafici hero a 160px, numeri hero ingranditi
- [x] Tasto principale grande solo START (verde) / STOP (rosso)
- [x] Brand imposto a NVMeScan ovunque (titolo finestra/topbar, menu About, dialoghi, export TXT, SPECIFICHE.md, mockup; README già conforme)
- [x] Pubblicato: commit + repo GitHub ciskje/NVMeScan + tag/release v1.2.71 con NVMeScan-Setup-1.2.71.exe
- [x] Licenza MIT: LICENSE, pagina licenza nel setup, copyright exe, sezione README (pushato)
- [x] Velocità MASSIMA garantita: peak burst multi-queue QD=8 (256 MB) a inizio Stage 3, media depurata dalle pause cool-down, hero min·max·peak, export TXT + SPECIFICHE aggiornati
- [x] Picco live (max osservato aggiornato per-chunk) + grafico velocità con sfumatura rosso→ambra→verde normalizzata sul picco
- [x] Grafici che si semplificano per media a blocchi (niente più decimazione che butta metà campioni), su velocità e temperatura
- [x] Fix etichetta mancante Hero.TempMinMax (appariva la chiave letterale nel riquadro temperatura)
- [x] Priorità Alta durante la scansione (mai Tempo reale), con toggle in Settings, ripristino a fine run
- [x] Supporto dischi SATA e meccanici (ATA SMART via passthrough, diff/verdetto/forensics adattati, USB best-effort)
- [x] Istantanea più leggibile: EMA rallentata (α 0.35 → 0.15)

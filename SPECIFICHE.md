# NVMeScan — Specifiche Tecniche e Design UI

**Utility diagnostica Read-Only per NVMe Verify, Badblocks Surface Scan e Device Self-Test**  
*Stile UI/UX: Minimalist Dark Pipeline (ispirato a SpinDoctor) — Target: Windows 10/11 (x64 / ARM64)*

---

## 1. Concetto Chiave: Pipeline Deterministica in 5 Stadi (Sola Lettura)

Invece di costringere l'utente a interpretare decine di grafici sparsi, **NVMeScan** struttura la verifica di un SSD NVMe come una **Run diagnostica sequenziale in 5 stadi** (*Stage Timeline*), garantita al **100% in Sola Lettura (`GENERIC_READ`)**:

1. **Stage 1 — `SMART (before)`**: acquisisce lo snapshot iniziale della Log Page `0x02` (SMART / Health) e `0x01` (Error Information Log) prima di sollecitare la NAND.
2. **Stage 2 — `Self-test`**: esegue il test diagnostico hardware interno al controller NVMe (Admin Opcode `0x14` — *Short* o *Extended Device Self-Test*) e valida la Log Page `0x06`.
3. **Stage 3 — `Surface scan`**: legge sequenzialmente l'intero spazio LBA in sola lettura (`FILE_FLAG_NO_BUFFERING` o NVMe Native `Verify 0x0C`) profilando i tempi di risposta dei blocchi, la mappa dei badblocks e isolando a 4 KB eventuali settori illeggibili (URE) o con *read-retry* LDPC critici.
4. **Stage 4 — `SMART (after)`**: acquisisce un secondo snapshot SMART dopo che ogni singolo LBA della NAND è stato letto dal Surface Scan.
5. **Stage 5 — `Verdict`**: calcola il **diff automatico (`Before` → `After` → `Δ`)** e incrocia i risultati del Self-test e del Surface Scan per emettere un verdetto inequivocabile: **`Pass`**, **`Warn`** o **`Fail`**.

> **Perché il diff SMART (`Before` vs `After`) dopo il Surface Scan è fondamentale su NVMe:**  
> Un SSD NVMe può avere blocchi NAND degradati che il controller non ha letto da mesi. Forzando la lettura dell'intera superficie nello *Stage 3*, il controller è costretto a verificare l'ECC/LDPC di ogni pagina NAND: se emergono errori o riassegnazioni silenziose, lo *Stage 4 (`SMART after`)* cattura immediatamente il delta (`Δ > 0`) su `Media errors`, `Available spare`, `Error log entries` o `Percentage used`.

---

## 2. Architettura dei 3 Motori di Verifica (Read-Only)

### 2.1 Guardrail Hardware/Software di Sola Lettura
- Apertura di `\\.\PhysicalDriveN` esclusivamente con `GENERIC_READ` e `FILE_SHARE_READ | FILE_SHARE_WRITE`.
- Whitelist statica nel dispatcher IOCTL (`SafeNvmeIoctl`): sono ammessi solo i comandi NVMe non distruttivi:
  - `0x02` (Admin Get Log Page: `0x01` Error Info, `0x02` SMART/Health, `0x06` Self-Test)
  - `0x06` (Admin Identify Controller / Namespace)
  - `0x14` (Admin Device Self-Test: `0x1` Short, `0x2` Extended, `0xF` Abort)
  - `0x0C` (NVM Command Set: `Verify` — verifica ECC interna al controller senza scrittura)
  - `0x02` (NVM Command Set: `Read` — lettura LBA)
- Qualsiasi comando di scrittura, formattazione, Sanitize o Trim è assente dal binario.

### 2.2 Stage 2: NVMe Device Self-Test (`0x14` + Log `0x06`)
- Invia l'Admin Command `0x14` tramite `IOCTL_STORAGE_PROTOCOL_COMMAND`.
- Interroga ogni secondo la **Log Page `0x06`** leggendo il byte `Current Device Self-Test Operation` e `Current Device Self-Test Completion (%)`.
- In caso di errore riporta lo Status Code (`SCT/SC`) e il `Failing LBA` registrato dal firmware nei 20 descrittori NVRAM.

### 2.3 Stage 3: Surface Scan & Badblocks (Direct Read / NVMe Verify)
- **Modalità Host Direct Read**: legge chunk allineati da **1 MB** (o **4 MB**) con `FILE_FLAG_NO_BUFFERING` per saturare la banda PCIe Gen3/Gen4/Gen5 (3.500–14.000 MB/s).
- **Modalità NVMe Native Verify (`0x0C`)**: se supportata dal controller (`ONCS` bit 7), ordina al controller SSD di verificare internamente tutti i blocchi NAND senza trasferire il payload sul bus PCIe.
- **Auto Drill-Down a 4 KB**: se un chunk da 1 MB restituisce errore I/O o supera la soglia di latenza (`> 10 ms`), lo scanner isola i singoli blocchi da **4 KB** responsabili del rallentamento e li invia all'**Analisi Forense Charge Leakage & Read-Retry** (vedi Sezione 3).
- **Protezione Termica (Auto Cool-Down)**: se la temperatura durante il Surface Scan raggiunge la soglia di sicurezza (default `72 °C`), la scansione va in pausa finché la NAND non scende a `58 °C`, evitando sia il *Thermal Throttling* (falsi blocchi lenti) sia stress termico.
- **Misura del Picco Massimo (Peak Burst, `RunRecord.PeakSpeedMbps`)**: prima dello scan forense (single-queue `QD=1`, che sottostima i drive Gen4/Gen5), 4–8 handle indipendenti leggono regioni disgiunte da 256 MB in parallelo (`QD=8`, `NO_BUFFERING`); il throughput aggregato su wall-time è la **massima velocità sequenziale reale**, mostrata nell'hero (`min · max · peak`) e nel report TXT. La media (`AvgSpeedMbps`) resta calcolata solo sul tempo di lettura attiva (pause di cool-down escluse).
- **Supporto ATA (`DriveKind.Ata`: SATA SSD/HDD, PATA, USB con passthrough)**: `IDENTIFY DEVICE` + `SMART READ DATA/THRESHOLDS/STATUS` via `IOCTL_ATA_PASS_THROUGH_DIRECT` (sola lettura). Lo Stage 2 verifica stato SMART + soglie (nessun self-test eseguito); il diff SMART usa gli attributi (`5/187/196/197/198/199/184/188/temperatura`); i blocchi lenti persistenti ai reread diventano `Settore lento (meccanico)` (`Warn`), mai leakage NAND; crescite di riallocati/pending e SMART fallito danno `Fail`. La scansione resta identica (lettura raw + drill-down 4 KB).
- **Grafico Velocità Live (hero)**: throughput EMA per-chunk campionato ogni ~120 ms (`RunRecord.SpeedHistory`, cap 2000 con decimazione), con valore live/avg/min/max e marker verticali dove emergono blocchi lenti (ambra) o URE (rossi). Un crollo a V con marker ambra = zona con reread; crollo a ~0 con marker rosso = settore illeggibile. La velocità live appare in un solo posto (hero card).

---

## 3. Analisi Forense dei Settori Lenti: Charge Leakage e Reread Continui (LDPC Read-Retry)

### 3.1 Fisica del Problema su NAND TLC / QLC
Quando gli elettroni intrappolati nel *Charge Trap / Floating Gate* di una cella NAND sfuggono nel tempo (**Charge Leakage / Data Retention Loss**) o per disturbo delle wordline adiacenti (**Read Disturb**), la tensione di soglia ($V_{th}$) della cella trasla.
Alla prima lettura con tensioni di riferimento standard ($V_{ref,0}$), il numero di bit errati (RBER) supera la capacità dell'ECC Hard-Decision (~50 µs). Il controller NVMe avvia quindi una catena di **reread fisici interni**:
1. **Hard-Decision Read-Retry (`2 – 25 ms`)**: il controller sposta i DAC di tensione della wordline ($V_{ref} \pm \Delta V_1, \Delta V_2, \dots, \Delta V_k$) e **rilegge fisicamente la pagina NAND $k$ volte** finché la sindrome LDPC si azzera.
2. **Soft-Decision LDPC Sensing (`25 – 250+ ms`)**: se tutti gli step hard falliscono, il controller esegue letture multiple ravvicinate attorno a ciascuna soglia per estrarre le probabilità analogiche dei bit (*Log-Likelihood Ratios*, LLR) ed esegue decine di iterazioni del decoder LDPC Soft-Decision.

### 3.2 Protocollo "5-Pass Cache-Flushed Reread" (Sola Lettura)
Un singolo picco di latenza durante il Surface Scan non basta per diagnosticare il *charge leakage*: potrebbe essere causato da un picco di I/O di Windows o dalla Garbage Collection del controller.  
Per distinguere scientificamente una **cella con leakage (che costringe il controller a continui reread)** da un rallentamento casuale, NVMeScan esegue su ogni blocco lento (`> 10 ms`) una **verifica multi-pass a 5 riletture con svuotamento della cache del controller**:

> **Perché serve il Controller Cache-Flush tra una rilettura e l'altra:**  
> Se si rilegge lo stesso LBA da 4 KB cinque volte consecutivamente, le letture 2..5 non toccano la NAND ma vengono servite in `0.04 ms` dalla SRAM/DRAM di pre-fetch interna al controller SSD, nascondendo il difetto.  
> Tra un pass e l'altro, NVMeScan legge **64 MB di dati da zone distanti del disco** (*Cache-Thrash Read*) forzando l'espulsione della pagina dalla cache SRAM del controller, così che **ogni singolo pass (`Pass 1..5`) sia costretto a rileggere fisicamente i transistor NAND**. Viene inoltre eseguito un pass incrociato con comando **`NVMe Verify (0x0C)`**.

### 3.3 Le 4 Firme Diagnostiche (Latency Signatures)

Analizzando il vettore delle 5 latenze $[t_1, t_2, t_3, t_4, t_5]$ dopo cache-flush e incrociandolo con l'età dell'ultima scrittura del file su NTFS (`LastWriteTime`), NVMeScan classifica ogni blocco lento in una di **4 categorie diagnostiche**:

| Firma Diagnostica | Pattern Latenza (5 Pass con Cache-Flush) | Età Dato (`LastWriteTime`) | Cosa sta succedendo fisicamente nella NAND |
| :--- | :--- | :--- | :--- |
| **1. `Charge leakage (Retention)`** | **Costantemente alta e stabile**<br>*(es. `82ms → 79ms, 84ms, 81ms, 80ms, 83ms`)* | **Vecchio** *(> 6–12 mesi fa)* | **Perdita di carica da ritenzione**: la cella ha perso elettroni nel tempo. A ogni lettura fisica il controller fallisce i primi $k$ tentativi e converge sempre allo stesso step della tabella di Read-Retry. *(Spesso risolvibile riscrivendo il file).* |
| **2. `Oxide cell wear (Degrado Fisico)`** | **Costantemente alta o crescente**<br>*(es. `110ms → 115ms, 140ms, 128ms, 165ms, 190ms`)* | **Recente** *(< 30 giorni fa o spazio attivo)* | **Usura fisica dell'ossido tunnel / RTN**: la cella è stata scritta da poco ma ha già perso carica o soffre di *Random Telegraph Noise*. Indica degrado permanente del silicio (pre-Bad Block). |
| **3. `Auto-refreshed (Read Scrub)`** | **Alta ai primi pass, poi crolla a `< 0.3 ms`**<br>*(es. `175ms → 168ms, 0.22ms, 0.21ms, 0.20ms`)* | Qualsiasi | **Dynamic Read-Scrubbing del firmware**: la cella aveva un leakage severo; dopo aver recuperato il dato tramite Soft-LDPC, il firmware dell'SSD ha **riscritto e rilocato autonomamente** la pagina su un blocco NAND fresco. |
| **4. `Transient jitter (Falso Positivo)`** | **Alta solo allo scan, poi sempre `< 0.5 ms`**<br>*(es. `48ms → 0.21ms, 0.19ms, 0.22ms, 0.20ms, 0.21ms`)* | Qualsiasi | **Nessun leakage NAND**: la cella è perfettamente carica; il ritardo iniziale era dovuto a contesa I/O del sistema operativo o background task del controller. **Scartato dalle anomalie**. |

### 3.4 Stima del Livello di Reread / Read-Retry (`Estimated Retry Depth`)
Confrontando la latenza mediana dei 5 pass ($T_{med}$) con la latenza basale di lettura di una pagina sana sullo stesso SSD ($T_{base}$, tipicamente `0.15 – 0.30 ms`), NVMeScan stima la profondità di intervento ECC:
- **`1.5 – 5 ms`**: *Hard-Decision Read-Retry leggero* (~2–5 riletture con shift $\Delta V_{ref}$).
- **`5 – 25 ms`**: *Hard-Decision Read-Retry profondo* (~6–20 riletture su tabella di tensione).
- **`25 – 150 ms`**: *Soft-Decision LDPC Multi-Strobe* (letture multiple per estrazione LLR + decodifica iterativa).
- **`> 150 ms`**: *Heroic Recovery / Heroic LDPC* (ultimo stadio di recupero firmware prima di dichiarare `SCT 0x02 / SC 0x81 Unrecovered Read Error`).

---

## 4. Regole del Verdetto Automatico (Stage 5 — `Verdict`)

Il motore di valutazione emette `Pass`, `Warn` o `Fail` secondo una matrice deterministica:

| Condizione Rilevata | Esito | Motivazione |
| :--- | :--- | :--- |
| `Bad blocks (URE) > 0` nel Surface Scan | **`Fail`** | Settori LBA illeggibili / dati corrotti |
| `Δ Media errors > 0` tra SMART Before e After | **`Fail`** | Errori ECC non recuperabili emersi durante la lettura |
| `Δ Error Log Entries > 0` (nuova voce in Log `0x01`) | **`Fail`** | Il firmware ha registrato un nuovo errore (con SQID/Status Code) |
| `Self-test != 0x0` (Fallito) | **`Fail`** | Diagnostica interna del firmware fallita |
| `Δ Available spare < 0` o `Spare <= Threshold` | **`Fail`** | Consumo di blocchi di riserva / esaurimento imminente |
| `Critical Warning != 0x00` (byte 0 Log `0x02`) | **`Fail`** | Flag critico hardware attivato dal controller |
| `Oxide cell wear > 0` (5-pass reread alto su dati recenti) | **`Fail`** | Cella NAND con ossido usurato che non trattiene carica |
| `Windows disk events durante la scansione > 0` (ID 129/153/154/7/51/55 sul PhysicalDrive) | **`Warn`** | L'OS ha visto retry/timeout I/O mentre leggevamo: corrobora i rallentamenti NAND |
| `Charge leakage (Retention) > 0` (5-pass reread su dati vecchi) | **`Warn`** | Cella con perdita di carica nel tempo (recuperabile con refresh) |
| `Δ Error Log Entries > 0` o `Δ CRC Errors > 0` | **`Warn`** | Errori transitori di protocollo/bus PCIe registrati |
| `0 Bad blocks`, `0 Leakage`, `Δ Errori = 0`, `Self-test Pass` | **`Pass`** | Superficie NAND e controller verificati al 100% |

---

## 5. Design dell'Interfaccia Utente (Stile SpinDoctor Minimal Dark)

### 5.1 Palette Colori & Tipografia
- **Sfondo primario**: `#0A0B0D` (nero opaco profondo, zero gradienti invasivi).
- **Sidebar & Header**: `#0C0E11` con linee divisorie sottilissime da `1px solid #1C1F26`.
- **Tipografia**:
  - Titoli e navigazione: `Inter` / `Segoe UI` (`#F3F4F6` primario, `#8B929E` secondario).
  - Tabelle metriche, seriali, LBA, delta e percentuali: `JetBrains Mono` / `Cascadia Mono`.
- **Accenti Semantici**:
  - **Brand & Stage completati**: Verde Smeraldo `#10B981` (icone circolari numerate `1..5` con testo nero `#052E16`).
  - **Badge `Fail` & Delta Negativi (`+28`, `+3`)**: Testo rosso `#F87171` su pill scura `rgba(239, 68, 68, 0.14)`.
  - **Badge `Pass`**: Testo verde `#34D399` su pill `rgba(16, 185, 129, 0.14)`.
  - **Badge `Warn` / `Charge leakage`**: Testo ambra `#FBBF24` su pill `rgba(245, 158, 11, 0.14)`.
  - **Link di navigazione (`← Back to dashboard`)**: Azzurro `#60A5FA`.

### 5.2 Struttura di Navigazione
L'applicazione ha una **Sidebar fissa a sinistra** (`210px`) con 3 sole voci essenziali e una **Topbar** minimale con il logo `NVMeScan`, l'icona circolare dell'impulso e l'indicatore `Read-only`. Icona programma: `src/icon.ico` (SSD cartoon con lente + battito, multi-size 16–256).
Il contenuto centrale è **fluido**: griglia senza larghezza fissa (`MaxWidth 1120` + `Stretch`), titolo con ellipsis, sottotitolo con wrap e pulsanti header in `WrapPanel` — niente più ritagli alla prima apertura.

1. **`Dashboard`**: elenco pulito di tutti i drive NVMe rilevati nel sistema con stato dell'ultima run, temperatura attuale e pulsante rapido `Inspect`.
2. **`Vista Dettaglio Drive`**:
   - Link `← Back to dashboard`
   - Intestazione Drive: **Modello SSD** + Badge Verdetto (`Fail` / `Warn` / `Pass`) + Sottotitolo monospace (`Seriale · Capacità GB · PCIe Gen · Firmware`).
   - Sezione **`Latest run — SMART diff` (compressa / espandibile)**: card compatta con conteggio modifiche (`N changes · top delta`) + pulsante `Show details` / `Hide details` che espande la tabella completa (`Before | After | Δ`): 16 righe — contatori SMART estesi (Unsafe Shutdowns, Power Cycles, Data Units R/W, Host R/W Commands, Controller Busy Time) + riga `Windows disk events during scan`.
   - Velocità **live + media** nella meta-riga della mappa (`live` = EMA per-chunk, `avg` = cumulativa) e nel testo di avanzamento dello Stage 3.
   - Sezione **`Stage timeline`**: lista verticale numerata dei 5 stadi (`1 SMART (before)`, `2 Self-test`, `3 Surface scan & leakage verification`, `4 SMART (after)`, `5 Verdict`), con **hero grafico velocità live (valore + curva EMA + marker slow/URE) in primo piano**, **mappa surface hero fine (1024 celle 64x16, H=240)** e tabella **5-Pass Cache-Flushed Reread (Charge Leakage vs Oxide Wear)** in evidenza.
   - Avvio sempre con privilegi Amministratore (`app.manifest: requireAdministrator` + self-elevation in `debug.bat`): necessario per raw LBA read su `\\.\PhysicalDriveN`.
   - Sezione **`Run history`**: storico cronologico delle esecuzioni precedenti sul drive.
3. **`Settings`**: configurazione dei parametri di scansione (Chunk size `1 MB` / `4 MB`, Modalità `Direct Read` vs `NVMe Verify 0x0C`, Numero di reread con cache-flush `5 pass`, Soglia Auto Cool-Down `72 °C`).
4. **`Audit`**: registro immutabile di tutte le run effettuate e dei comandi NVMe inviati.

### 5.3 Wireframe Fedele della Vista Drive Detail (con Analisi Charge Leakage)

```text
+------------------+------------------------------------------------------------------------------------------+
|                  |  (∿) NVMeScan                                                   [🔒 Read-only]     ●   |
|  Dashboard       +------------------------------------------------------------------------------------------+
|                  |                                                                                          |
|  Settings        |  ← Back to dashboard                                                                     |
|                  |                                                                                          |
|  Audit           |  Samsung SSD 970 EVO Plus 500GB  [ Fail ]                                                |
|                  |  S5GXNX0T900111 · 500.1 GB · NVMe 1.3 · FW 2B2QEXM7                                      |
|                  |                                                                                          |
|                  |  Latest run — SMART diff                                                                 |
|                  |                                                                                          |
|                  |  Metric                                    Before          After           Δ             |
|                  |  --------------------------------------------------------------------------------------  |
|                  |  Reallocated / retired blocks              20              48             +28            |
|                  |  Current pending / unstable LBA            0               8              +8             |
|                  |  Available spare (%)                       100             97             -3             |
|                  |  Error information log entries             14              17             +3             |
|                  |  CRC / PCIe link errors                    0               0              0              |
|                  |  Power-on hours                            18432           18432          0              |
|                  |  Percentage used                           12              13             +1             |
|                  |  Media errors                              0               3              +3             |
|                  |  Temperature (°C)                          34              34             0              |
|                  |                                                                                          |
|                  |  Stage timeline                                                                          |
|                  |                                                                                          |
|                  |  (1) SMART (before)                                                                Done  |
|                  |      100%                                                                                |
|                  |  --------------------------------------------------------------------------------------  |
|                  |  (2) Self-test                                                                     Done  |
|                  |      100% · Short DST (Opcode 0x14 / Log 0x06)                                           |
|                  |  --------------------------------------------------------------------------------------  |
|                  |  (3) Surface scan & leakage verification                                           Done  |
|                  |      100% · 3.41 GB/s · 3 bad blocks · 3 leakage/wear cells · 2 transient jitter ignored |
|                  |      [■■■■■■■■■■■■■■■■■■■■■✕■■■■■■■■■■■■▲■■■■■■■■■■■■■✕✕■■■■■■■■■■■▲■■■■■■■■■■■■■]       |
|                  |                                                                                          |
|                  |      Slow & Bad Block Forensics (5-Pass Cache-Flushed Reread · 64MB Controller Evict)    |
|                  |      LBA          Initial  5-Pass Reread (ms)            Data Age   Diagnosis            |
|                  |      412,890,112  ERR      ERR · ERR · ERR · ERR · ERR   14 mo      [Unrecoverable URE]  |
|                  |      540,112,000  84 ms    81 · 85 · 79 · 83 · 82 ms     19 mo      [Charge leakage]     |
|                  |      612,440,128  132 ms   128 · 149 · 162 · 171 · 188   4 days     [Oxide cell wear]    |
|                  |      804,119,040  176 ms   169 · 0.2 · 0.2 · 0.2 · 0.2   22 mo      [Auto-refreshed FTL] |
|                  |      219,004,928  44 ms    0.2 · 0.2 · 0.2 · 0.2 · 0.2   2 mo       [Transient jitter]   |
|                  |  --------------------------------------------------------------------------------------  |
|                  |  (4) SMART (after)                                                                 Done  |
|                  |      100%                                                                                |
|                  |  --------------------------------------------------------------------------------------  |
|                  |  (5) Verdict                                                                       Done  |
|                  |      100%                                                                                |
|                  |                                                                                          |
|                  |  Run history                                                                             |
|                  |    7/25/2026, 8:40:38 AM   [ Fail ]                                                      |
+------------------+------------------------------------------------------------------------------------------+
```

---

## 6. Struttura Dati di una Run (`RunRecord` JSON)

```json
{
  "run_id": "run_20261126_144038",
  "started_at": "2026-11-26T14:38:10Z",
  "finished_at": "2026-11-26T14:40:38Z",
  "read_only_enforced": true,
  "device": {
    "path": "\\\\.\\PhysicalDrive0",
    "model": "Samsung SSD 970 EVO Plus 500GB",
    "serial": "S5GXNX0T900111",
    "firmware": "2B2QEXM7",
    "capacity_bytes": 500107862016,
    "total_lba": 976773168,
    "sector_size": 512
  },
  "verdict": "FAIL",
  "smart_diff": [
    { "metric": "Reallocated / retired blocks", "before": 20, "after": 48, "delta": 28, "severity": "fail" },
    { "metric": "Current pending / unstable LBA", "before": 0, "after": 8, "delta": 8, "severity": "fail" },
    { "metric": "Available spare (%)", "before": 100, "after": 97, "delta": -3, "severity": "fail" },
    { "metric": "Error information log entries", "before": 14, "after": 17, "delta": 3, "severity": "fail" },
    { "metric": "CRC errors", "before": 0, "after": 0, "delta": 0, "severity": "ok" },
    { "metric": "Power-on hours", "before": 18432, "after": 18432, "delta": 0, "severity": "ok" },
    { "metric": "Percentage used", "before": 12, "after": 13, "delta": 1, "severity": "warn" },
    { "metric": "Media errors", "before": 0, "after": 3, "delta": 3, "severity": "fail" },
    { "metric": "Temperature (°C)", "before": 34, "after": 34, "delta": 0, "severity": "ok" }
  ],
  "slow_block_forensics": [
    {
      "lba": 540112000,
      "initial_ms": 84.1,
      "cache_flushed_passes_ms": [81.2, 85.0, 79.4, 83.1, 82.0],
      "verify_0x0c_ms": 80.5,
      "estimated_retry_mode": "SOFT_LDPC_MULTI_STROBE (~14 Vth shifts)",
      "file_path": "C:\\Archive\\photos_2024.zip",
      "file_last_write_days": 580,
      "diagnosis": "CHARGE_LEAKAGE_RETENTION"
    },
    {
      "lba": 612440128,
      "initial_ms": 132.0,
      "cache_flushed_passes_ms": [128.4, 149.2, 162.0, 171.8, 188.5],
      "verify_0x0c_ms": 174.0,
      "estimated_retry_mode": "HEROIC_SOFT_LDPC_DEGRADING",
      "file_path": "C:\\Work\\db\\main.sqlite-wal",
      "file_last_write_days": 4,
      "diagnosis": "OXIDE_CELL_WEAR"
    },
    {
      "lba": 804119040,
      "initial_ms": 176.4,
      "cache_flushed_passes_ms": [169.1, 0.22, 0.21, 0.20, 0.21],
      "verify_0x0c_ms": 0.19,
      "estimated_retry_mode": "DYNAMIC_READ_SCRUB_RELOCATED",
      "file_path": "C:\\Windows\\System32\\mrt.exe",
      "file_last_write_days": 670,
      "diagnosis": "FIRMWARE_AUTO_REFRESHED"
    }
  ]
}
```

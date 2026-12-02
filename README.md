# NVMeScan — diagnostica NVMe/SATA read-only in 5 stadi

![NVMeScan — scansione superficie live con hero velocità e temperatura](docs/screenshot-dashboard.png)

Utility Windows (WPF, .NET 8) che certifica lo stato di un disco con una **pipeline read-only in 5 stadi**: SMART before → self-test → surface scan con forensics → SMART after → verdetto **Pass / Warn / Fail**. Solo lettura (`GENERIC_READ`), mai scritture/formattazioni. Interfaccia in 5 lingue (EN/FR/IT/DE/ES), export JSON/CSV/TXT.

## Installer

`setup.bat` compila `installer\NVMeScan-Setup.exe` (+ copia versionata `NVMeScan-Setup-X.Y.Z.exe`):

1. `dotnet publish` framework-dependent in `publish\app` (niente runtime incluso).
2. `ISCC.exe` compila `installer\NVMeScan.iss` con la versione letta da `src\version.txt`.

## Requisiti target

- Windows 10/11 x64.
- **.NET 8 Desktop Runtime (x64)** — il setup lo controlla e si ferma con il link se manca.
- Diritti di amministratore (installazione machine in `C:\Program Files\NVMeScan`; l'app stessa richiede admin per leggere i settori raw).

## Installazione / disinstallazione

- Doppio click su `NVMeScan-Setup.exe` (1 UAC) → Start Menu `NVMeScan`, shortcut desktop opzionale.
- Disinstallazione: Impostazioni → App → NVMeScan, oppure `unins000.exe` nella cartella di installazione.
- I report delle run restano per-utente in `%LOCALAPPDATA%\NVMeScan\runs` (non vengono cancellati dal setup).

## Note

- Exe non firmato: al primo avvio SmartScreen mostra l'avviso blu → "Ulteriori informazioni" → "Esegui comunque".
- Per gli sviluppatori restano `debug.bat` (Debug + avvio) e `pubblica.bat` (Release in `publish\`).

## Licenza

MIT — vedi [LICENSE](LICENSE). Copyright (C) 2026 Francesco Ferrara.

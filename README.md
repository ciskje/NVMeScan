# NVMeScan — installer

`setup.bat` compila `installer\NVMeScan-Setup.exe`:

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

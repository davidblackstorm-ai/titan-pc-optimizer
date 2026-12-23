# Architettura — PC OPTIMIZER PRO · TITAN EDITION

## Scelta: .NET 8 LTS + WPF, MVVM, dependency injection

| Criterio | WPF (.NET 8) | WinUI 3 |
|---|---|---|
| Supporto | .NET 8 LTS fino a novembre 2026+, WPF maturo | Windows App SDK, cicli più brevi |
| Distribuzione | cartella self-contained, nessun runtime da installare | richiede Windows App Runtime o packaging MSIX |
| Test in CI | si compila e si rende off-screen sul runner `windows-latest` | packaging e rendering in CI più fragili |
| Accessibilità, DPI, alto contrasto | UI Automation, Per-Monitor V2, SystemColors | ottimi, ma richiede più dipendenze |
| Memoria (obiettivo 4 GB di RAM) | contenuta | più pesante |

**Decisione: WPF.** Installer semplice senza MSIX, test UI riproducibili sul runner, nessun runtime esterno.

## Progetti

| Progetto | Target | Contenuto | Dove si testa |
|---|---|---|---|
| `src/Titan.Core` | `net8.0` | Safeguard X (policy dei percorsi, piani, conferme, esecutore), quarantena, audit, Sentinel, governor delle risorse, regole di pulizia, duplicati, backup, utility, parser WinGet | Linux (`ci-linux`) |
| `src/Titan.Presentation` | `net8.0` | ViewModel MVVM, localizzazione IT/EN, ricerca funzioni | Linux |
| `src/Titan.Platform.Windows` | `net8.0-windows` | Provider reali: metriche, WMI, Event Log, registro, servizi, Defender, Authenticode, Restart Manager, operazioni su file tramite handle | Windows (`ci-windows`) |
| `src/Titan.App` | `net8.0-windows` (WPF) | Viste XAML, temi, controlli, composizione DI | Windows |
| `tests/*` | | unit, contratto, integrazione, UI, prestazioni | |

I moduli richiesti (UI, orchestratore, diagnostica, policy, provider Windows, scheduler, operations, storage, audit, backup, Sentinel, Guard, aggiornamenti) sono cartelle/namespace di questi progetti; ogni accesso a Windows passa da un'interfaccia in `Titan.Core` con un mock per i test.

## Safeguard X nel backend

Ogni modifica segue: **discover → dry-run → anteprima → rischio → conferma specifica → esecuzione limitata → verifica → log → ripristino**.

1. `ProtectionPolicy` + `WindowsPath`: percorsi canonicalizzati in modo rigoroso; rifiutati UNC, percorsi device (`\\?\`, `\\.\`), `..`, stream alternativi, nomi riservati, nomi brevi 8.3, caratteri invisibili/bidirezionali. Elenco di cartelle protette (Windows, System32, WinSxS, Program Files, ProgramData, avvio, ripristino, profili di altri utenti, cartelle cloud, profili dei browser, cartelle DAW/VST). Il rifiuto vince sempre sul permesso.
2. `OperationScope`: allowlist stretta per singola operazione; la radice stessa non è mai toccata.
3. `OperationPlan`: elenco immutabile di azioni con hash SHA-256.
4. `Confirmation`: lega l'hash del piano, le azioni approvate una per una e il rischio accettato; scade dopo 15 minuti; usabile una sola volta.
5. `OperationExecutor`: unico componente che modifica qualcosa; rifiuta in modalità Semplice o Sicura; limiti su numero di azioni, byte ed errori; giornale per il recupero dopo un crash (le operazioni interrotte non vengono mai riprese automaticamente).
6. Gestori: ricontrollano policy, reparse point lungo tutto il percorso, hardlink, segnaposto cloud e **identità del file sull'handle aperto** (volume + file id + dimensione + data) subito prima di agire (difesa TOCTOU). Su Windows lo spostamento e la cancellazione avvengono sullo stesso handle verificato.
7. Quarantena di default (ripristinabile); cancellazione definitiva solo svuotando la quarantena con nuova conferma.
8. `AuditLog`: JSON lines con catena di hash per rilevare manomissioni.

## Sentinel Engine

Supervisiona solo i moduli dell'app: watchdog, timeout, circuit breaker, modalità sicura dopo crash ripetuti, stato salvato in modo atomico, ripresa solo di analisi idempotenti. Non ripara Windows e non riscrive codice.

## Risorse

`ResourceGovernor`: profili Basso consumo / Bilanciato / Prestazioni (parallelismo, buffer, pause tra elementi), pausa con applicazioni a schermo intero, DAW in esecuzione o batteria; cancellazione cooperativa; code limitate (backpressure).

## CI

- `ci-linux` (ubuntu-latest, costo 1x): test della logica, audit dipendenze, ricerca segreti.
- `ci-windows` (windows-latest, costo 2x): solo quando cambiano file Windows/UI/installer o a mano prima della consegna.
- Cache NuGet, `concurrency` con cancellazione, filtri `paths`, lockfile in modalità bloccata.

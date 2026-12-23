# Controllo indipendente della versione 1.0.0

Data: 20 dicembre 2026 · Versione controllata: release privata **v1.0.0**, commit `29e8d0f` su `main`
Chi ha fatto il controllo: una sessione di Claude diversa da quella che ha scritto il programma. Non ho dato
per vero niente di quello che c'era scritto: ho letto il codice e ho fatto girare dei test miei.
Il codice del programma **non è stato modificato**. Ho aggiunto solo test, un workflow e questo documento,
sul branch `audit/v1.0.0`.

---

## Il verdetto

### Sicuro da installare: **sì, con avvertenze**

- **Installare, aprire e disinstallare il programma non danneggia il PC.** Ho installato il file pubblicato
  (con lo stesso SHA-256), l'ho avviato e poi disinstallato. Non ha aggiunto avvii automatici, servizi,
  attività pianificate o regole del firewall. Non ha aperto connessioni di rete. La disinstallazione ha
  conservato i tuoi dati.
- **Alla prima apertura il programma è in «Modalità Semplice», che non modifica niente.** Lo blocca il programma
  stesso, non solo l'interfaccia (verificato).
- **Ho trovato però un difetto GRAVE in una funzione:** **«File e dischi → Duplicati → Sposta nel Cestino»**.
  Se il Cestino non è disponibile (chiavetta USB, scheda SD, file troppo grande per il Cestino, Cestino
  disattivato), il file viene **cancellato per sempre**, e il programma dice invece che **non l'ha toccato**.
  Dettagli al punto G1.

**Cosa ti consiglio**
1. Puoi installarlo e usarlo in Modalità Semplice per guardare lo stato del PC: è sicuro.
2. **Non usare la rimozione dei duplicati** finché il difetto G1 non è corretto.
3. Se passi alla Modalità Avanzata, la Pulizia (che usa la quarantena) va bene. Però **non pulire quando il
   disco è pieno del tutto** (0 byte liberi): vedi il difetto M1.
4. Il programma non è firmato: Windows (SmartScreen) mostrerà un avviso. È normale per un programma non
   firmato. Il codice SHA-256 del file scaricato corrisponde a quello pubblicato (verificato).

Come richiesto, **non ho corretto il difetto grave su `main`**: è solo descritto qui.

> **Aggiornamento del 22 dicembre 2026 (secondo controllo).** Nessun nuovo difetto grave. Ho trovato 5 difetti
> medi (M3–M7) e 8 minori (m9–m16), con i numeri misurati su un «PC debole» simulato. Il verdetto resta
> **«sì, con avvertenze»**, con 4 avvertenze in più. Vedi la sezione
> [«Secondo controllo»](#secondo-controllo-22-dicembre-2026-difetti-nuovi).

---

## Dove sono le prove

| Run | Esito | Cosa contiene |
|---|---|---|
| Run di audit definitivo 50565253045 (repository privato precedente, non pubblico) | **rosso** (per i difetti trovati, non per errori dei test) | Suite esistenti, test avversari Linux e Windows, Cestino disattivato, installer pubblicato |
| Primo run 50564714382 (repository privato precedente, non pubblico) | rosso, parziale | Stessi test. Un mio test sul file bloccato era sbagliato (corretto nel run definitivo) e gli ultimi passi non sono partiti |
| Run 50564656908 | errore di sintassi nel mio workflow | Nessun job avviato, 0 minuti |

«Rosso» qui è il risultato giusto: i test controllano il comportamento **sicuro**. Se un test fallisce,
vuol dire che il difetto c'è davvero.

Minuti usati: Windows circa 6 minuti reali (circa 12 minuti conteggiati, perché Windows vale doppio),
Linux circa 2 minuti. Molto sotto il limite di 60.

Dove sono i test:
- `tests/Titan.Audit.Core.Tests`: 52 test della logica. Girano su Linux.
- `tests/Titan.Audit.Windows.Tests`: 14 test su disco NTFS vero, sul runner Windows (mai sul tuo PC).
- `tests/audit/released-installer.ps1`: collaudo dell'installer pubblicato.
- `.github/workflows/audit.yml`: il workflow.

### I numeri di test dichiarati sono veri?

Sì. Li ho fatti girare io:

| Suite | Dichiarati | Risultato reale | Dove |
|---|---|---|---|
| Test Core (logica, Safeguard X) | 183 | **183 superati** | Linux, run 50565253045. Anche su questa macchina |
| Test Presentation (pagine, testi) | 15 | **15 superati** | Linux, run 50565253045 |
| Test provider Windows (disco reale) | 31 | **31 superati** | Windows Server 2025, run 50565253045 |
| Test grafici WPF | 15 | **15 superati** | Windows Server 2025, run 50565253045 |

Attenzione: tutti questi test girano su **Windows Server 2025** (build 26100), non su Windows 10/11.

---

## Funzione per funzione

Legenda: **Completa** = funziona ed è provata · **Parziale** = funziona solo in parte o con limiti ·
**Disattivata** = spenta di proposito · **Difettosa** = c'è un difetto che può fare danni.

| Funzione | Stato | Prova | Note |
|---|---|---|---|
| Installazione e disinstallazione | **Completa** (su Server) | Installer pubblicato: 23 controlli superati (run 50565253045, passo «Released installer») | SHA-256 uguale a quello pubblicato. Installazione solo per il tuo utente. Nessun avvio automatico, servizio, attività pianificata o regola firewall. Dati utente conservati dopo la disinstallazione |
| Nessuna telemetria, pubblicità o account | **Completa** | App avviata per 25 secondi: 0 connessioni TCP, 0 UDP. Nel codice non c'è nessun client HTTP | Vedi m5: la pagina Utility fa un «ping» al router di casa (rete locale, non Internet) |
| Modalità Semplice (non modifica niente) | **Completa** | `First_start_is_Simple_mode_and_backend_refuses_changes`; smoke test: `simpleMode=True, modificationsAllowed=False` | Il blocco è nel motore, non solo nei pulsanti |
| Conferma prima di ogni modifica | **Completa** | Codice: `PageViewModel.ConfirmAndExecute`, finestra con casella obbligatoria. «Annulla» è il pulsante predefinito | La conferma vale per un solo piano, scade dopo 15 minuti e non si può riusare |
| Protezione dei percorsi (Windows, Programmi, altri utenti, cloud, browser, `..\`, UNC, nomi 8.3, flussi nascosti, caratteri ingannevoli) | **Completa** | `Dangerous_paths_are_refused_by_policy` (31 casi), `System_and_program_paths_are_refused_even_inside_a_scope` | Nessun percorso pericoloso è passato |
| Junction, symlink, cicli di link, hardlink | **Completa** | `Junctions_to_Windows_and_outside_symlinks_and_loops_are_never_followed_end_to_end`, `Replaced_file_TOCTOU_and_hardlink_are_skipped_and_untouched` | Con una junction verso `C:\Windows` dentro Temp, Windows è rimasto identico |
| Cambio del file all'ultimo momento (TOCTOU) | **Completa** | `Replaced_file_TOCTOU...`, `Planned_target_whose_folder_is_swapped_for_a_junction_is_refused` | |
| File bloccato da un altro programma | **Completa** | `File_locked_by_another_process_is_skipped_and_intact` | Viene saltato e resta intatto |
| File di sola lettura | **Completa** | `Read_only_file_is_never_lost_and_restores_with_content_and_attribute` | |
| Percorsi oltre 260 caratteri, nomi con accenti, emoji, giapponese | **Completa** | `Long_path_over_260_and_unicode_names_roundtrip_byte_for_byte` | Ripristino identico byte per byte. I nomi con caratteri ingannevoli (es. `fattura‮fdp.exe`) non vengono toccati |
| Unità di rete | **Completa** | `Mapped_network_drive_is_refused` (unità N: collegata a una condivisione) | Spostamento e Cestino rifiutati, file intatto |
| Regole di pulizia (`%TEMP%`, `..\` nelle regole, variabili sconosciute) | **Completa** | `Rule_roots_with_traversal_or_unknown_tokens_never_resolve` (9 casi), `Non_standard_TEMP_variable_disables_the_temp_rule` | Se `TEMP` punta a un posto strano (es. `C:\Windows\Temp` o `D:\`), la regola si spegne |
| Cestino e dati del browser mai preselezionati | **Completa** | `Recycle_bin_and_browser_data_are_never_preselected_or_actionable` | I dati del browser non vengono mai toccati |
| Pulizia intelligente → quarantena → ripristino | **Parziale** | Test end-to-end su NTFS superati. Fallisce `Full_disk_quarantine_never_loses_track_of_a_file` | Funziona, ma col disco pieno perde traccia di alcuni file (M1). Non c'è modo di interrompere a metà dall'interfaccia (m1) |
| Ripristino quando esiste già un file con lo stesso nome | **Completa** (sicuro) | `Restore_with_name_collision_keeps_both_files` | Non sovrascrive mai: rifiuta e tiene tutti e due i file. Per ripristinare devi prima spostare o rinominare il file nuovo (m8) |
| Interruzione a metà di un'operazione | **Parziale** | `Cancel_midway_...` (Linux e Windows) | Il motore si ferma bene e quello che ha già fatto si può ripristinare. Ma l'interfaccia non ha un pulsante per interrompere (m1) e dopo un crash non avvisa (M2) |
| Svuota Cestino | **Completa** (non provata su client) | Codice: API ufficiale `SHEmptyRecycleBin` con conferma di Windows, più la conferma dell'app | Non eseguito in CI |
| Pulizia disco di Windows (`cleanmgr`) | **Completa** | Codice: apre solo lo strumento ufficiale | |
| Analisi disco | **Completa** | Test Core e provider esistenti | Sola lettura |
| **Duplicati → Sposta nel Cestino** | **Difettosa** | Fallisce `Without_a_Recycle_Bin_duplicates_must_not_be_deleted_permanently` (Windows reale). Fallisce `Duplicate_is_not_removed_if_the_kept_copy_changed_content_since_the_scan` | **G1** e m2. Funziona solo quando il Cestino c'è (`Duplicates_go_to_the_real_Recycle_Bin_when_it_is_available`) |
| Avvio automatico: disattiva o riattiva | **Completa** | `Startup_toggle_is_reversible_and_never_deletes_the_entry` (registro vero del runner) | Usa lo stesso metodo di Gestione attività: la voce non viene mai cancellata. Le voci di sistema e degli antivirus non si possono toccare |
| Processi e servizi | **Completa** (sola lettura) | Codice: nessuna modifica possibile | |
| Diagnostica, Event Log, System Doctor | **Completa** (su Server) | Test provider esistenti | Sola lettura |
| SFC / DISM | **Completa** (non eseguita) | Codice: parte solo dopo conferma, finestra visibile, UAC solo per quel comando. DISM fa solo `/ScanHealth` (controllo, non modifica) | SFC ripara file di Windows: è lo strumento ufficiale Microsoft |
| Disinstallazione di programmi | **Completa** (non provata su client) | Codice: avvia solo il disinstallatore registrato dal programma, senza opzioni silenziose | |
| Backup e ripristino | **Completa** | Test Core esistenti. Codice: scrive solo in una cartella nuova o vuota, non cancella mai l'originale | |
| WinGet | **Non verificabile** | WinGet non c'è sul runner | Usa Internet solo quando lo avvii tu |
| Sicurezza (Defender, firewall) | **Non verificabile** | Il Centro sicurezza non esiste su Windows Server | |
| Verifica firma Authenticode | **Parziale** | Come dichiarato: solo firme dentro il file | |
| Studio Mode | **Completa** (logica) | Test Core esistenti | Non provato con programmi musicali veri |
| VOLT Guard (ClamAV) | **Disattivata** | Il motivo è scritto nell'app | Come dichiarato |

---

## Difetti trovati

### GRAVI (possibile perdita di dati)

**G1 — Duplicati: senza Cestino il file viene cancellato per sempre, ma il programma dice che non l'ha toccato.**
- **Cosa succede.** «Sposta nel Cestino» usa la funzione di Windows `SHFileOperation` con l'opzione
  «non chiedere conferma» (`FOF_NOCONFIRMATION`), ma senza l'opzione che avvisa quando il Cestino non
  c'è (`FOF_WANTNUKEWARNING`). Quando il Cestino non è disponibile, Windows **cancella il file per
  sempre**, senza chiedere niente. Dopo, il programma vede che il file non è nel Cestino e mostra
  «saltato / non riuscito». Il file però non c'è più.
- **Prova.** Sul runner Windows ho disattivato il Cestino con la regola di Windows «Non spostare i file
  eliminati nel Cestino». Risultato del test: `result=False:fs.final-path-outside-scope:not in recycle bin
  fileStillExists=False`, cioè il programma dice «non riuscito» ma il file è sparito
  (run 50565253045 (repository privato precedente, non pubblico), passo
  «Audit test with the Recycle Bin disabled by policy»).
- **Scenario concreto.** Inserisci la scheda SD della macchina fotografica o una chiavetta USB. Cerchi i
  duplicati e scegli «Sposta nel Cestino». Le chiavette e le schede SD **non hanno Cestino**: le copie
  scelte vengono cancellate per sempre. Il messaggio di conferma diceva «Reversibile», e il rapporto
  finale dice che quelle copie sono state «saltate». Lo stesso succede con un file più grande dello
  spazio del Cestino, o se hai impostato Windows per non usare il Cestino.
- **Perché è grave e non medio.** Resta sempre una copia del file, quella che hai scelto di tenere. Però:
  il file cancellato non si può recuperare; il programma ti ha detto che si poteva recuperare; il
  rapporto finale è falso. In più, con il difetto m2, la copia «tenuta» potrebbe essere stata
  modificata nel frattempo. In quel caso si perde davvero il contenuto originale.
- **Dove nel codice.** `src/Titan.Platform.Windows/FileSystem/WindowsSecureFileSystem.cs`, metodo
  `RecycleVerified`.
- **Non corretto**, come richiesto.

### MEDI

**M1 — Disco pieno durante la pulizia: alcuni file finiscono in quarantena ma spariscono dall'elenco.**
- **Cosa succede.** Il programma prima sposta il file nella cartella della quarantena, poi scrive
  l'elenco della quarantena. Se il disco è pieno, il primo passo riesce e il secondo no. Allora il file
  sta dentro `%LOCALAPPDATA%\VoltMachyne\TitanEdition\Quarantine\<codice>\data.bin`, senza il suo nome.
  Non compare nella lista della quarantena e il rapporto dice «non riuscito», come se il file fosse
  rimasto al suo posto.
- **Prova.** Su un disco virtuale NTFS da 16 MB riempito fino a 0 byte liberi, 4 file su 30 sono finiti
  così («lost track of: …f0.tmp, f1.tmp, f2.tmp, f3.tmp»). Test `Full_disk_quarantine_never_loses_track_of_a_file`
  sul runner Windows. Lo conferma anche il test Linux `Full_disk_while_recording_quarantine_must_not_lose_track_of_the_file`.
- **Scenario concreto.** «Il disco è pieno» è proprio il motivo per cui una persona usa la Pulizia.
  Con 0 byte liberi, alcuni file temporanei spariscono dal loro posto e dalla lista della quarantena.
- **Perché medio e non grave.** I file **non vengono cancellati**: sono ancora sul disco, e un tecnico li
  può recuperare a mano. Inoltre la Pulizia tocca solo file temporanei vecchi di almeno 24 ore, crash
  dump, rapporti errori e vecchi log dell'app. Non tocca mai documenti, foto o file di programmi.
  Però lo spazio resta occupato e il ripristino promesso non funziona per quei file.

**M2 — Dopo un crash o un blackout durante un'operazione, il programma non avvisa.**
- **Cosa succede.** Durante ogni operazione il programma scrive un «giornale» (`Journal\op-*.json`). La
  funzione che dovrebbe leggerlo all'avvio (`OperationExecutor.FindInterrupted`) esiste ma **non viene mai
  chiamata** (ho cercato in tutto `src`: c'è solo la sua definizione). Se il PC si spegne a metà, al riavvio
  il programma non dice niente. Un eventuale file spostato ma non ancora registrato (stesso problema di
  M1, ma in un intervallo di tempo brevissimo) resta invisibile.
- **Prova.** Lettura del codice. Il test `Interrupted_operation_journal_is_detectable` prova che il giornale
  si può leggere: semplicemente l'app non lo legge.

### MINORI

- **m1 — Non si può interrompere una pulizia già partita.** Il motore sa fermarsi in modo sicuro (provato
  dai test `Cancel_midway…`), ma l'interfaccia avvia l'operazione senza modo di annullarla. Su migliaia di
  file la finestra può restare bloccata per un po'. Non c'è pericolo per i dati.
- **m2 — Duplicati: la copia da tenere viene ricontrollata solo per dimensione.** Se fra la ricerca e la
  conferma (fino a 15 minuti) modifichi la copia da tenere senza cambiarne la dimensione, l'altra copia
  viene comunque spostata. Test `Duplicate_is_not_removed_if_the_kept_copy_changed_content_since_the_scan`
  (fallisce). Da solo è poco probabile e il file va nel Cestino. Insieme a G1 può far perdere dati.
- **m3 — Messaggio sbagliato per i duplicati.** La conferma dice «Reversibile: puoi ripristinare dalla
  quarantena», ma i duplicati vanno nel Cestino di Windows, non nella quarantena.
- **m4 — La quarantena non libera spazio da sola.** I file spostati in quarantena restano sullo stesso
  disco finché non premi «Elimina definitivamente dalla quarantena». Dopo la disinstallazione la
  quarantena resta in `%LOCALAPPDATA%\VoltMachyne\TitanEdition` (è voluto: sono tuoi dati), e occupa
  ancora spazio.
- **m5 — La documentazione dice «nessuna rete tranne WinGet», ma non è del tutto esatto.** Quando apri la
  pagina Utility, il programma fa un «ping» al router di casa (gateway) per mostrare lo stato della rete.
  Resta nella rete di casa, non va su Internet e non invia dati tuoi. Non è telemetria, ma andrebbe scritto.
- **m6 — Se l'elenco della quarantena si rovina, la lista appare vuota.** Il programma tiene una copia
  `.corrupt` del vecchio elenco e i file restano sul disco (test `Corrupt_quarantine_index_keeps_a_copy_of_the_old_index`).
  Per ripristinarli però serve un intervento a mano.
- **m7 — Programma e installer non firmati.** SmartScreen mostrerà un avviso. È dichiarato e lo SHA-256
  corrisponde. Nessun danno, ma devi fidarti del file.
- **m8 — Ripristino con nome già occupato.** È sicuro (non sovrascrive mai), ma il programma non propone
  di ripristinare con un altro nome: devi prima spostare tu il file nuovo.

---

## Secondo controllo (22 dicembre 2026): difetti nuovi

In questo secondo giro ho controllato: backup e ripristino, avvio automatico, disinstallazione di altri
programmi, SFC/DISM, protezione Studio, ispettore dei file bloccati, rinomina in blocco, modalità
sicura (Sentinel), consumo su un PC debole, testi dell'interfaccia e casi particolari dell'installer.
Ho cercato anche blocchi e rallentamenti. Il programma **non è stato modificato**: un'altra sessione sta
correggendo G1, M1 e M2 su `main`, io ho lavorato solo su `audit/v1.0.0`.

**Nessun nuovo difetto GRAVE.** In nessun test un file tuo è stato cancellato o sovrascritto. Ho trovato
5 difetti medi e 8 minori.

### Prove del secondo giro

| Run | Esito | Cosa contiene |
|---|---|---|
| Run 51040333818 (repository privato precedente, non pubblico) | **rosso** (per i difetti, non per errori dei test) | Run definitivo del 2° giro: test Linux, test Windows normali, gli stessi test dentro un «PC debole» simulato, casi limite dell'installer, numeri misurati |
| Run 51039227337 (repository privato precedente, non pubblico) | rosso | Stessi test. Stessi risultati, ma senza i numeri dei test superati (li ho aggiunti nel run 51040333818) |

Minuti del secondo giro: Windows circa 11 minuti reali (circa 22 conteggiati), Linux circa 4. Totale del
controllo (1° + 2° giro): Windows circa 17 minuti reali, circa 34 conteggiati. Sotto il limite.

Test nuovi:
- `tests/Titan.Audit.Core.Tests/AuditCoreTests2.cs`: 34 test su Linux. 13 falliscono, cioè trovano un difetto.
- `tests/Titan.Audit.Windows.Tests/AuditWindowsTests2.cs`: 9 test su NTFS vero. 4 falliscono, cioè trovano un difetto.
- `tests/audit/weakpc-tests.ps1`: fa girare i test Windows dentro un «PC debole» (vedi sotto).
- `tests/audit/installer-edge.ps1` e `tests/audit/AuditJob.cs`: casi limite dell'installer e l'app ferma sul PC debole.

### Numeri misurati (runner Windows Server 2025, 2 processori)

**«PC debole» simulato.** È un «Job Object» di Windows: il programma può usare **solo 2 core** e al
massimo **1 GB di memoria**.

| Misura | Risultato | Giudizio |
|---|---|---|
| App installata, ferma per 60 s, sul PC debole | CPU in media **1,4 %** (massimo 3,9 %) di 2 core. Memoria privata **63 MB**, picco **90 MB**. Handle 772 → 772 e thread 21 → 19 fra il 5° e il 60° secondo | buono: nessun consumo nascosto, nessuna perdita di risorse |
| Prova automatica con tutte le pagine aperte, sul PC debole | riuscita in 5,5 s (avvio 1,6 s, 172 MB) | buono |
| Test di scansione e quarantena dentro il PC debole | memoria massima **80 MB** per processo, nessun errore di memoria | buono |
| Analisi spazio di 20.000 file | 0,3–0,5 s. Memoria in più: 35 MB | buono |
| Ricerca duplicati su 20.000 file | 2,1–2,3 s | buono |
| Annullamento di una scansione | si ferma subito (meno di 1 ms misurato) | buono |
| Elenco processi + servizi | circa 0,85 s per volta, senza perdita di handle | accettabile |
| Registro eventi (ultimi 7 giorni) | 61–73 ms | buono |
| Ispettore file bloccati | 42–51 ms. Trova il programma che blocca il file e **non lo chiude** | buono |
| Lettura dei sensori (ogni secondo, sulla finestra) | in media 11–15 ms, al massimo 28 ms, nessuna perdita | buono |
| **Prima** lettura dei sensori, all'avvio | **1,0–3,3 s** con la finestra bloccata | difetto m13 |
| **Quarantena di 2.000 file temporanei** | **28–42 s con la finestra bloccata.** Ogni file è più lento del precedente: i primi 500 in 3–5 s, gli ultimi 500 in 11–14 s. Su Linux, 3.000 file: 110 s | difetto M5 |

### MEDI (secondo giro)

**M3 — «Disinstalla programma» può avviare come amministratore un comando qualsiasi.**
- **Cosa succede.** Per disinstallare un programma, Titan legge il comando di disinstallazione dal
  registro di Windows (`UninstallString`). Poi lo avvia **con i diritti di amministratore**. Controlla solo
  che sia un file `.exe` in un percorso valido. Così accetta anche `cmd.exe`, `powershell.exe`, `reg.exe`,
  `rundll32.exe` e `mshta.exe`, con qualunque argomento.
- **Prova.** Test `Crafted_UninstallString_never_runs_a_system_shell_with_admin_rights`: fallisce in tutti e 6
  i casi. Per esempio, `C:\Windows\System32\cmd.exe /c rd /s /q C:\Users\...` verrebbe avviato come
  amministratore. Il test registra il comando senza eseguirlo.
- **Scenario concreto.** Un programma indesiderato (per esempio una toolbar installata insieme a un altro
  programma) scrive nella tua parte del registro una voce «Disinstalla» falsa. Questo **non richiede**
  diritti di amministratore. Tu in Titan premi «Disinstalla» su quella voce. Windows ti chiede il permesso
  per «Prompt dei comandi» di Microsoft, e tu, che volevi disinstallare, dici sì. Il comando gira come
  amministratore.
- **Perché medio e non grave.** Serve che sul PC ci sia già un programma ostile. Inoltre devi confermare
  due volte: in Titan e nella finestra di Windows (UAC).

**M4 — Un backup manomesso può scrivere file fuori dalla cartella di ripristino.**
- **Cosa succede.** Il controllo contro i percorsi con `..` guarda solo la barra `/`. Windows però usa
  anche la barra rovesciata `\`. Una voce dell'elenco del backup scritta come `..\..\file.cmd` supera il
  controllo, e il file viene scritto **due cartelle sopra** quella che hai scelto. Il ripristino dice
  «riuscito».
- **Prova.** Test Windows `Tampered_manifest_with_backslash_traversal_never_writes_outside_the_restore_folder`:
  `restore=True:ok; written outside the chosen folder … R\payload.cmd: True`. Il risultato è lo stesso sul
  PC normale e su quello debole.
- **Scenario concreto.** Ricevi o ritrovi una cartella di backup su una chiavetta che qualcun altro ha
  modificato. Durante il ripristino, un file finisce per esempio nella cartella «Esecuzione automatica»
  e parte al prossimo accesso.
- **Limiti.** Il ripristino **non sovrascrive mai** file esistenti: crea solo file nuovi. Con i backup
  creati da Titan stesso non succede niente: non contengono mai `..`. Il test con `/` invece è superato:
  quel caso viene rifiutato.

**M5 — Le operazioni grandi bloccano la finestra, e sempre più a lungo.**
- **Cosa succede.** L'esecuzione delle operazioni (quarantena, Cestino, ripristino) gira sul thread della
  finestra. Inoltre, per ogni file, l'elenco della quarantena viene letto e riscritto **per intero**. Il
  costo cresce con il quadrato del numero di file.
- **Prova.** Test Windows `Quarantining_2000_temp_files_does_not_freeze_the_window_for_long`: 2.000 file in
  28–42 s, con gli ultimi 500 3 volte più lenti dei primi 500. Test Linux
  `Quarantining_a_large_Temp_folder_does_not_slow_down_quadratically`: 3.000 file in 110 s (ultimi 500:
  31,7 s, primi 500: 4,7 s).
- **Scenario concreto.** Prima pulizia di un PC con 5.000 file temporanei vecchi. La finestra resta
  «Non risponde» per minuti. Senza pulsante «Annulla» (m1), la reazione naturale è chiudere il programma a
  forza. Il programma si chiude a metà operazione, cioè proprio il caso dei difetti M1/M2. I file
  restano in quarantena (niente viene cancellato), ma senza avviso.
- Il resto del PC non rallenta: la CPU è occupata su un solo core e la memoria resta bassa.

**M6 — Il «tempo massimo» del Sentinel non funziona: una pagina può restare in caricamento per sempre.**
- **Cosa succede.** Il Sentinel deve fermare l'attesa se una lettura di Windows (WMI, registro eventi,
  Restart Manager) non risponde. In realtà aspetta comunque la fine della lettura: il tempo massimo annulla
  solo un segnale, e la lettura non lo controlla.
- **Prova.** Test `Sentinel_timeout_really_stops_waiting_for_a_hung_provider`: con un tempo massimo di
  200 ms, il Sentinel ha aspettato 4.012 ms (tutta la durata della lettura bloccata) e ha detto «ok».
- **Scenario concreto.** Su un PC dove il servizio WMI è rovinato (succede), le pagine Diagnostica o
  Prestazioni restano «in caricamento» senza fine. Ogni apertura blocca un altro thread in background.
  La finestra però resta usabile.

**M7 — I campioni dentro la cartella di un progetto musicale non sono protetti.**
- **Cosa succede.** I file di progetto (`.als`, `.flp`, `.rpp`…) e i plugin VST sono sempre protetti
  (test `Studio_project_and_plugin_files_are_always_protected`, superato in tutti gli 8 casi). Invece i
  file audio **dentro** la cartella di un progetto, per esempio `Canzone Project\Samples\kick.wav`, non lo
  sono.
- **Prova.** Test `Samples_inside_a_DAW_project_folder_are_protected` (fallisce): il campione può essere
  mandato nel Cestino come duplicato.
- **Scenario concreto.** Ableton copia lo stesso `kick.wav` in due progetti. «Duplicati» propone di
  togliere una copia, e un progetto perde il suo suono. Di solito il file va nel Cestino e si recupera. Ma
  su una chiavetta o un disco esterno, finché G1 non è corretto, viene **cancellato per sempre**.

### MINORI (secondo giro)

- **m9 — SFC e DISM si possono avviare anche in Modalità Semplice.** La Modalità Semplice promette «non
  modifica niente». Però il pulsante «Controlla file di sistema» (SFC `/scannow`, che **ripara** file di
  Windows) funziona lo stesso. Test `Simple_mode_does_not_start_SFC_which_repairs_Windows_files`
  (fallisce). Chiede comunque conferma in Titan e in Windows (UAC), e SFC è uno strumento ufficiale
  Microsoft (test `SFC_and_DISM_need_consent…`, superato).
- **m10 — Disinstallazione: un percorso con «.exe» nel nome di una cartella avvia il programma sbagliato.**
  `C:\Tools\viewer.exe.d\uninstall.exe` avvia `C:\Tools\viewer.exe`, come amministratore. Test
  `UninstallString_with_dot_exe_inside_a_folder_name_launches_the_right_program` (fallisce). È raro.
- **m11 — Rinomina in blocco: un solo file di progetto nella cartella fa fallire tutto.** Se fra le foto da
  rinominare c'è un `.als`, l'anteprima non segnala niente. Poi l'operazione si ferma e **annulla anche
  le rinomine già fatte**. È sicuro (niente si perde) ma confonde. Test
  `Batch_rename_skips_protected_project_files_instead_of_failing_the_whole_folder` (fallisce). Non c'è un
  pulsante «Annulla rinomina» dopo un'operazione riuscita. Nomi in conflitto e `..\` vengono invece
  rifiutati già nell'anteprima (test `Batch_rename_conflicts…`, superato), e un errore a metà riporta
  tutto com'era (test `Batch_rename_failure_midway_rolls_back…`, superato).
- **m12 — Avvio automatico: le voci a 32 bit «per tutti gli utenti» disattivate in Gestione attività
  appaiono «attive».** È solo un errore di visualizzazione: quelle voci (HKLM) Titan non le può cambiare.
  Test `Machine_32bit_entry_disabled_in_Task_Manager_is_shown_as_disabled` (fallisce).
- **m13 — All'avvio la finestra si blocca per 1–3 secondi.** La prima lettura dei sensori (dischi tramite
  WMI e contatori) avviene sulla finestra, senza tempo massimo. Misurati 1.008–3.260 ms. Su un PC con
  WMI lento può durare di più. Dalla lettura del codice: anche altre letture brevi girano sulla finestra,
  cioè dimensione del Cestino, ispettore file bloccati (misurato: 42–51 ms), impostazioni privacy e
  verifica della firma. La verifica della firma non va in rete: il controllo online dei certificati è
  disattivato.
- **m14 — Due testi solo in italiano.** «Startup (utente)» e «Startup (tutti)» sono scritti nel codice,
  quindi appaiono in italiano anche con l'interfaccia in inglese. Gli altri testi trovati («PC OPTIMIZER
  PRO», «Ctrl+F», «IPv4:», «DNS:») sono nomi o sigle e vanno bene così. Il file della traduzione italiana
  è completo (test `Italian_strings_are_complete…`, superato). Test
  `No_hard_coded_user_visible_text_outside_the_translation_files` (fallisce per questi elenchi).
- **m15 — Disinstallare mentre Titan è aperto lascia i file del programma.** Con la disinstallazione
  silenziosa (`/VERYSILENT`), l'uninstaller dice «riuscito» e toglie la voce da «App installate». Però
  Titan resta aperto e **tutti i suoi file restano** nella cartella (circa 70 file). Poi non c'è più
  modo di disinstallarlo dal pannello. Con la disinstallazione normale (con le finestre) Windows dovrebbe
  chiedere di chiudere l'app, ma questo **non l'ho potuto verificare**. Prova: `installer-edge.ps1`,
  controllo `uninstall-while-open-no-program-leftovers`. Il tuo file messo prima nella stessa cartella è
  stato conservato.
- **m16 — La quarantena rallenta man mano che si riempie** (vedi M5). Anche con poche centinaia di voci
  ogni nuova operazione rilegge e riscrive tutto l'elenco.

### Cose del secondo giro che funzionano (provate)

- **Backup:** disco pieno a metà e interruzione a metà gestiti senza danni (test `Backup_destination_full_midway…`,
  `Backup_interrupted_midway…`). Il ripristino **non scrive mai** in una cartella non vuota
  (`Restore_never_writes_into_a_non_empty_folder`). Un backup modificato viene riconosciuto
  (`Tampered_backup_is_detected…`). Un file bloccato viene saltato e indicato (`Backup_with_a_locked_source_file…`).
- **Avvio automatico:** disattivare una voce (dal registro o dalla cartella Esecuzione automatica)
  **non la cancella mai**. Lo stato resta uguale anche «dopo un riavvio», cioè letto da zero (test
  `Startup_toggle_is_reversible…`, `Startup_folder_entry_toggle_never_deletes_the_shortcut_and_survives_a_restart`).
- **Disinstallazione:** i caratteri speciali (`&`, `|`, `>`) non vengono eseguiti come comandi aggiuntivi
  (`UninstallString_with_shell_metacharacters…`).
- **Modalità sicura:** dopo 2 chiusure anomale di fila, Titan entra in modalità sicura e blocca le
  modifiche (`Two_crashes_in_a_row_enter_safe_mode…`).
- **Limitatore di risorse:** su un PC a 2 core usa 1 solo thread di lavoro (`Governor_on_a_weak_PC…`).
- **Studio:** un'app installata in una cartella dentro Temp non viene pulita
  (`App_installed_in_a_custom_folder_inside_Temp_is_never_cleaned`).
- **Installer:** l'installazione in una cartella scelta da te (`C:\Audit Custom\Mio Programma`) funziona,
  e la disinstallazione conserva il tuo file già presente. Reinstallare la 1.0.0 sopra la 1.0.0 lascia una
  sola voce e conserva i dati. L'installazione «per tutti gli utenti» in Program Files e la sua rimozione
  funzionano.
- **Installazione da utente senza diritti di amministratore: verificata (22/12/2026).** Il primo tentativo
  usciva con il codice 1 perché il test avviava l'installer senza una sessione utente vera. Ora il test lo
  avvia come attività pianificata dell'utente standard (livello «Medium», gruppo Users): installazione
  riuscita, programma nel profilo dell'utente, voce di registro solo per quell'utente.
- **Disinstallazione con l'app aperta (m15): corretta e verificata (22/12/2026).** Prima restavano i file del
  programma, perché il processo non era ancora del tutto chiuso. Ora la disinstallazione aspetta la fine vera
  del processo; nella cartella resta solo il tuo file.

### Aggiornamento del verdetto

Il verdetto resta **«sì, con avvertenze»**. Alle avvertenze di prima aggiungo:
5. **Non premere «Disinstalla» in Titan su programmi che non riconosci.** Per quelli, usa
   Impostazioni → App di Windows (M3).
6. **Ripristina solo backup fatti da te**, che nessun altro ha toccato (M4).
7. **Al primo utilizzo pulisci poco alla volta**, qualche centinaio di file. **Non chiudere il programma
   se la finestra sembra bloccata**: aspetta che finisca (M5).
8. Chi fa musica: **non usare «Duplicati» dentro le cartelle dei progetti** (M7).

Sul tuo PC il programma è **leggero quando è fermo**: circa 1 % di CPU e 63 MB di memoria, anche su un PC
debole simulato. Le uniche volte in cui la finestra si blocca sono le operazioni grandi (M5) e il primo
secondo dopo l'avvio (m13). Il resto del PC non rallenta.

---

## Cosa ho controllato nel codice (riassunto)

- **Tutte le modifiche passano da Safeguard X.** Quarantena, ripristino, eliminazione dalla quarantena,
  Cestino, rinomina e avvio automatico passano tutti da `OperationExecutor`. Questo ricontrolla la
  modalità, la conferma, i limiti e, per ogni file, percorso, link, hardlink, segnaposto cloud e identità
  (sullo stesso «handle» con cui poi agisce). Svuota Cestino, backup e strumenti ufficiali non passano
  dall'esecutore, ma hanno la loro conferma e il controllo della modalità.
- **Niente cancellazioni ricorsive.** L'unica cancellazione definitiva di file utente è «Elimina dalla
  quarantena», indicata come «Non reversibile». Le cartelle vengono rimosse solo se vuote.
- **Le eccezioni non vengono nascoste in modo pericoloso.** L'esecutore cattura solo errori di disco e di
  permessi e li segna come «non riuscito». L'unico `catch` generico (Sentinel) riguarda le analisi in
  sola lettura.
- **Il registro viene scritto solo** nei valori `StartupApproved` dell'utente corrente: reversibile, come
  fa Gestione attività.
- **Programmi esterni:** solo da un elenco fisso (cleanmgr, sfc, DISM in sola verifica, Gestione attività,
  servizi, Visualizzatore eventi, Impostazioni, WinGet un pacchetto alla volta, disinstallatori ufficiali).
  Nessuna opzione silenziosa.

---

## Cosa NON si può verificare senza un vero PC con Windows 10/11

Il runner di GitHub è **Windows Server 2025**. Queste cose restano **non verificate**:

1. Che il programma si avvii e funzioni su **Windows 10 22H2** e su **Windows 11** (mai provato).
2. Centro sicurezza (stato di Defender e dell'antivirus): su Server non esiste.
3. WinGet: non c'è sul runner.
4. Il comportamento del Cestino del tuo Windows (dimensione, impostazioni) e lo Svuota Cestino.
5. I file «solo online» di OneDrive (segnaposto cloud) su un account vero.
6. SmartScreen e l'avviso per i programmi non firmati.
7. Monitor veri ad alta risoluzione (in CI il DPI è simulato).
8. Studio Mode con programmi musicali veri, pausa con giochi a schermo intero, pausa a batteria.
9. Prestazioni su un vero PC con 4 GB di RAM (sul runner: circa 200 MB di memoria e circa 2,8 secondi per
   avviarsi; sul «PC debole» simulato: 63 MB privati e 1,4 % di CPU da fermo).
10. La disinstallazione da «Impostazioni → App» (in CI è stata fatta con il disinstallatore in modo
    silenzioso).
11. L'installazione da un **utente senza diritti di amministratore** (sul runner l'installer non è partito,
    vedi «Secondo controllo»).
12. Cosa succede se disinstalli **con le finestre normali** mentre Titan è aperto (m15 è provato solo in modo
    silenzioso).
13. Il «PC debole» è simulato (2 core e 1 GB per processo) su un runner veloce con disco SSD. Un vero PC
    vecchio con disco meccanico sarà più lento nelle operazioni grandi (M5).
14. WMI rovinato o bloccato (M6): l'ho provato solo con un finto componente che non risponde, non con un
    vero Windows guasto.

Per queste cose serve qualcuno che le provi su un PC di test, **non sul tuo PC personale**: per esempio
una macchina virtuale gratuita di Windows 11.

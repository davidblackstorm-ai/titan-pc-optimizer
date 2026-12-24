# Stato dei moduli

Aggiornato: 22 dicembre 2026. Versione 1.0.1 (corregge i difetti del controllo indipendente, vedi [AUDIT.md](AUDIT.md) e la sezione «Correzioni dell'audit» qui sotto).

**Legenda**
- **Implementato e testato**: il codice c'è e i test automatici in CI lo provano.
- **Non verificato**: il codice c'è, ma non si può provare in CI. Di solito serve Windows 10/11 client, che la CI non ha.
- **Disattivato**: la funzione si vede nell'app ma è spenta, e il motivo è scritto accanto.
- **Parziale**: funziona solo una parte.
- **Non iniziato**.

Dove girano i test:
- **CI Linux** (ubuntu-latest): logica, Safeguard X, testi e pagine con dati dimostrativi.
- **CI Windows** (windows-latest = Windows Server 2025, build 26100): provider reali su disco NTFS, interfaccia WPF, avvio dell'app vera, installer.

Windows Server **non è** Windows 10/11. I risultati su Server valgono per Server. Su Windows 10/11 client le funzioni restano «non verificate» finché nessuno le prova lì.

## Moduli

| # | Modulo | Stato | Prova |
|---|---|---|---|
| 1 | Fondamenta e Safeguard X (policy percorsi, piani con hash, conferma specifica, esecutore con limiti, quarantena, audit con catena di hash, scritture atomiche) | Implementato e testato | 183 test Core su Linux, 31 test su disco reale Windows (junction, symlink, hardlink, TOCTOU, file bloccati, percorsi lunghi, UNC) |
| 2 | Interfaccia: shell, temi scuro/chiaro/sistema/contrasto elevato, IT/EN, Semplice/Avanzata, ricerca, guida F1 | Implementato e testato | 15 test grafici su Windows: 12 combinazioni di risoluzione e DPI, testi non tagliati, parole non spezzate, nomi per screen reader, tastiera |
| 2 | Panoramica con dati reali (CPU, RAM, dischi, rete, OS, uptime, batteria) | Implementato e testato (Server) | Smoke test dell'app vera sul runner: lettura metriche in circa 15 ms |
| 3 | Pulizia intelligente (regole versionate v2026.12.1, temp utente, crash dump, report WER, log non attivi) | Implementato e testato | Test di scansione, quarantena e ripristino; Modalità Semplice: nessuna modifica. Disco pieno: la voce della quarantena viene scritta prima di spostare (test audit su disco virtuale NTFS pieno, 0 file persi) |
| 3 | Pulizia disco di Windows | Implementato | Apre solo lo strumento ufficiale `cleanmgr` |
| 3 | Svuota Cestino | **Sperimentale** (spento di default), non verificato su client | Mai preselezionato; spento con il motivo visibile finché non attivi «Funzioni sperimentali»; poi conferma specifica. Test Presentation `Experimental_changes_stay_off…` |
| 4 | Analisi disco e ricerca duplicati (dimensione → SHA-256 → confronto byte opzionale; esclude hardlink e segnaposto cloud) | Implementato e testato | Test Core e test su disco reale |
| 4 | Duplicati → Sposta nel Cestino | Implementato e testato (Server) | Mai cancellazione definitiva: Cestino controllato prima, collegamento di sicurezza durante, ripristino se Windows cancella. Test audit con Cestino vero e con Cestino disattivato da criterio: file intatto. Entrambe le copie ricontrollate con SHA-256. Chiavette USB e schede SD: rifiutato con motivo (non provato con una chiavetta vera) |
| 5 | Diagnostica: Event Log in sola lettura, System Doctor | Implementato e testato (Server) | Test provider Windows |
| 5 | SFC / DISM | Implementato | Solo su consenso; la richiesta UAC è solo per quel comando. Non eseguito in CI perché modificherebbe il runner |
| 6 | Avvio: elenco e attivazione/disattivazione reversibile delle voci dell'utente | Implementato e testato | Test del toggle con ripristino; le voci di sistema sono in sola lettura |
| 6 | Processi e servizi | Implementato e testato (sola lettura) | Nessuna modifica possibile, per scelta |
| 7 | Disinstallazione tramite il disinstallatore ufficiale del programma | **Sperimentale** (spento di default), non verificato su client | Avvia solo il comando registrato dal programma (msiexec solo con /x o /i e un GUID) |
| 8 | Backup con manifest SHA-256, verifica e ripristino in una cartella vuota | Implementato e testato | Test Core |
| 9 | Aggiornamenti via WinGet: inventario e aggiornamento manuale di un pacchetto alla volta | Inventario: non verificato. Aggiornamento: **Sperimentale** (spento di default) | WinGet non è installato sul runner Server: la pagina dice «WinGet non disponibile» |
| 10 | Sicurezza: stato di Defender e antivirus (WMI SecurityCenter2), firewall | Implementato, non verificato su client | SecurityCenter2 non esiste su Windows Server: lì l'app mostra «non disponibile» invece di inventare |
| 10 | Verifica firma Authenticode | Parziale | Controlla solo le firme incorporate nel file, non quelle a catalogo |
| 11 | Studio Mode: rilevamento DAW, pausa delle analisi, cartelle e file di progetto protetti (.als, .flp, .rpp, plugin VST) | Implementato e testato | Test Core sulla policy e sul governor |
| 11 | Gestione VST (prima «Plugin audio»): VST3/VST2/CLAP, dettagli e percorso completo, copia percorso, apri cartella, ordinamento, filtri, raggruppamento, copie doppie, esportazione CSV/TXT/HTML, rimozione in quarantena e ripristino, ARC protetto, rifiuto con DAW aperta; sezione «Per produttori» e scheda in Panoramica | Implementato e testato (Server, plugin sintetici) | Test Core, presentazione e grafici (IT/EN); su disco reale solo plugin finti creati dal test, mai quelli del runner |
| 12 | Rete (informazioni), Privacy (impostazioni da aprire in Windows), checksum, rinomina multipla con anteprima, File Lock Inspector (Restart Manager) | Implementato e testato (Server) | Test provider Windows e Core |
| 12 | Rinomina multipla: cambio solo di maiuscole/minuscole | Parziale | Viene rifiutato con il motivo, per sicurezza |
| 13 | VOLT Guard (ClamAV) | **Disattivato** | Non si può collaudare in modo affidabile: il motivo è visibile nell'app. Usa Microsoft Defender |
| 14 | Installer `PC_OPTIMIZER_PRO_TITAN_SETUP.exe` (Inno Setup, IT/EN) | Implementato e testato (Server) | 20 controlli: installa, aggiorna da 0.9.0, nessuna voce di avvio, servizio o attività pianificata, disinstalla e conserva i dati utente |
| — | Sentinel Engine (watchdog, timeout, circuit breaker, safe mode, stato atomico) | Implementato e testato | Test Core; un errore non gestito o la finestra bloccata oltre 2 s portano l'app in safe mode |
| — | Operazione interrotta (blocco o corrente) | Implementato e testato (logica) | All'avvio mostra l'operazione interrotta: ripristina i file già spostati o tieni il risultato. Test Presentation; un vero spegnimento non è simulato in CI |
| — | Reattività: lavoro fuori dal thread della finestra, «Interrompi», limiti di tempo, CPU, disco e memoria | Implementato e testato (Server, 2 core, 1 GB) | Sonda e prova di durata in CI: vedi [PERFORMANCE.md](PERFORMANCE.md) |
| — | Profili risorse (molto basso, basso consumo, bilanciato, prestazioni) e scelta automatica al primo avvio; pausa con fullscreen, DAW e batteria | Implementato e testato (logica) | Test del governor e di ProfileAdvisor; pausa reale con fullscreen non verificata in CI |
| — | Area di notifica: X nasconde, pannello rapido 320×400 (testo più grande), menu (Apri, Studio Mode, Pausa, Impostazioni, Esci), un solo TITAN per utente, «Avvia con Windows» facoltativo | Implementato e testato (Server) | 10 controlli sull'app vera (`ci/windows/tray.ps1`): CPU nascosta 0,34% di un core in 110 s, nessuna crescita di handle, Esci chiude, avvio `--tray` nascosto; test grafici del pannello in IT/EN a 100/150/200% |
| — | Layout adattivo 960×600–4K, ultrawide, barra laterale a icone sotto 1200 px, cambio DPI tra monitor | Implementato e testato (Server) | 40 test grafici su Windows (matrice di risoluzioni, DPI 100–200%, sovrapposizioni) |
| — | Cronologia con «Annulla»: rimette i file dalla quarantena, l’avvio com’era, i vecchi nomi; se il nome è di nuovo occupato ripristina come «… (ripristinato)», mai sovrascrive | Implementato e testato (logica + Server) | 3 test Core, 4 test Presentation (annulla, rifiuto, nessuna sovrascrittura, avvio); CI Windows run 51191929450 (repository privato precedente, non pubblico) |
| — | Mappa del disco (treemap): riquadri proporzionali, clic o Invio per entrare, «Su di un livello», cartelle di sistema «Non toccare»; lo stesso elenco resta in tabella per i lettori di schermo | Implementato e testato (logica + Server) | 3 test del calcolo (aree esatte, nessuna sovrapposizione, forme quasi quadrate), 2 test Presentation, 1 test grafico Windows (run sopra) |
| — | Leggibilità: testo 14 px, mai sotto 12 px, contrasto minimo 5,06:1 (chiaro) e 5,49:1 (scuro), 0 parole sconosciute al controllo ortografico | Implementato e testato (Server) | `docs/screens/readability_*.json` (3124 testi controllati per tema, 0 difetti), `ci/spellcheck.py` in CI Linux |
| — | Lista protetta unica: Windows, programmi, ProgramData, avvio, profili altrui, cloud, browser; plugin della catena audio (IK Multimedia ARC, SoundID, UAD, RME, ASIO4ALL…) mai rimovibili; la cartella di un programma (es. Ableton\Live) non vale come cartella di plugin | Implementato e testato (logica + Server) | 10 000 percorsi di sistema generati: 0 permessi, sia per i file sia per i plugin (`ProtectedListTests`); CI Windows run 51193787438 (repository privato precedente, non pubblico) |
| — | Copie identiche: «quale copia tenere» in un clic (più recente, più vecchia, percorso più corto, quelle in una cartella); almeno una copia resta sempre | Implementato e testato (logica + Server) | `KeepRulesTests` (5), test Presentation; CI Windows run 51192909914 (repository privato precedente, non pubblico) |
| — | Quarantena: colonne nome, da dove viene, dimensione, data, chi l’ha spostato; ripristino di più file senza sovrascrivere («… (ripristinato)»); eliminazione definitiva solo con due conferme; mai svuotata da sola | Implementato e testato (logica + Server) | `QuarantineManagerTests`; CI Windows run 51194702540 (repository privato precedente, non pubblico) |
| — | Programmi all’avvio: colonna «Firma» (Authenticode del file, sola lettura) | Implementato e testato (logica + Server) | `StartupSignatureTests`; CI Windows run 51198443958 (repository privato precedente, non pubblico) |
| — | Salute dei dischi in Panoramica (Storage WMI di Windows): Buono / Attenzione / Critico; temperatura, ore e usura solo se il disco le fornisce | Implementato e testato (Server: disco virtuale del runner) | `DiskHealthTests`, test reale su Windows `Disk_health_is_read_from_windows_without_invented_values`; run run 51199441090 (repository privato precedente, non pubblico). Non verificato su dischi fisici SATA/NVMe di un PC client |
| — | Problemi degli ultimi 30 giorni (registro eventi, sola lettura): programmi chiusi da soli, schermate blu, spegnimenti improvvisi, errori del disco, raggruppati con «cosa fare» | Implementato e testato (logica + Server) | `ProblemTimelineTests`, test Presentation; CI Windows run 51200464378 (repository privato precedente, non pubblico) |
| — | Aggiornamenti WinGet: i pacchetti della catena audio (DAW, scheda audio, IK Multimedia ARC, SoundID…) sono segnalati, rifiutati mentre un DAW è aperto e confermati solo con un avviso | Implementato e testato (logica + Server) | `WingetSafetyTests` (9), `WingetAudioSafetyTests`, run run 51201503543 (repository privato precedente, non pubblico); aggiornamento sempre manuale, un pacchetto alla volta, nella finestra ufficiale di WinGet |
| — | Disinstallazione: programmi da cui dipendono altri (Visual C++, .NET, WebView2, DAW, scheda audio, ARC) chiedono una domanda in più con il motivo; rifiutare non avvia nulla. Punto di ripristino prima della disinstallazione: **disattivato** (modifica di sistema non verificabile sul runner Server) | Implementato e testato (logica + Server) | `WingetSafetyTests.Programs_others_depend_on_are_protected`, `ProtectedUninstallTests`, run run 51203302561 (repository privato precedente, non pubblico) |
| — | Sicurezza: ogni riga (antivirus, Defender, firme, firewall, SmartScreen) ha «Apri impostazione» verso la pagina di Sicurezza di Windows; solo pagine dell'elenco consentito, TITAN non cambia impostazioni. BitLocker e Smart App Control: **non mostrati** (lettura non verificabile senza privilegi sul runner) | Implementato e testato (logica + Server) | `SecuritySettingsLinkTests`, CI Windows verde su ae43339 |
| — | Riparazione guidata di Windows: 1 DISM /ScanHealth (solo controllo), 2 DISM /RestoreHealth (solo se «riparabile»), 3 SFC; ogni passo chiede conferma, avvisa di tenere il PC acceso e apre la finestra ufficiale visibile con UAC solo per quel comando; spiegazione dei risultati di SFC. Lettura automatica dell'avanzamento: **non fatta** (l'uscita di una finestra amministratore non è leggibile senza un servizio, che è vietato) | Implementato e testato (logica + Server) | `RepairGuideTests`, CI Windows verde su ae43339 |
| — | Sentinel: almeno 8 thread pronti, così i timeout restano puntuali anche con chiamate di Windows bloccate su PC con 1–2 core | Corretto | trovato da `Sentinel_timeout_holds_even_if_the_call_ignores_cancellation` (3492 ms) nella run run 51205195303 (repository privato precedente, non pubblico) |
| — | Studio Mode, prestazioni per la musica: piano energetico «Prestazioni elevate» (solo se esiste, mai creato) e porte USB sempre accese con la corrente; istantanea scritta su disco prima di ogni modifica, verifica dopo, ritorno automatico se Windows non accetta, «Annulla» anche dopo un riavvio. API documentata powrprof, senza amministratore. Notifiche: **non modificate** (nessuna API supportata), motivo visibile | Implementato e testato (logica + API reale sul Server: 48/48 test di piattaforma, run run 51207325155 (repository privato precedente, non pubblico); non verificato su Windows 10/11 client) | `StudioTuningTests` (4), `StudioTuningViewModelTests`, `ProviderTests.Studio_tuning_on_the_real_power_api_is_undone_exactly` |
| — | Stati vuoti: frase chiara sotto i 12 elenchi quando non hanno elementi (la quarantena ha già il suo testo) | Implementato e testato (logica + Server) | `EmptyStateUiTests`, run run 51208585853 (repository privato precedente, non pubblico) |
| — | Pulizia della cache del browser, cronologia, cookie e password | **Disattivato per scelta** | Un browser aperto usa la cache in quel momento: cancellarla può rompere sessioni o profili, e non è collaudabile in sicurezza sul runner. Resta mai preselezionato e mai toccato, come richiesto. Il browser stesso ha la sua funzione «Cancella dati di navigazione» |
| — | «Filtra» su avvio, processi, servizi, eventi e aggiornamenti (si aggiungono a file grandi, programmi e VST): cambia solo la vista, l'elenco e le azioni restano intatti | Implementato e testato (logica + Server) | `GridFilterTests`, run run 51211840614 (repository privato precedente, non pubblico) |
| — | Selezione multipla con azioni insieme: avvio («Disattiva/Riattiva selezionati», una sola conferma, voci di sistema escluse) e VST («Rimuovi selezionati», un solo piano tutto o niente, protetti esclusi e nominati); già presente su file grandi, duplicati e quarantena. Programmi e aggiornamenti restano uno alla volta per sicurezza | Implementato e testato (logica + Server) | `StartupBulkTests`, `PluginsViewModelTests.Removing_several_*`, run run 51213136325 (repository privato precedente, non pubblico) |
| — | Gestione VST, suggerimenti da leggere: stesso plugin in più formati, copie nello stesso formato, cartelle di ricerca una dentro l'altra. TITAN non agisce da solo | Implementato e testato (logica + Server) | `PluginInsightsTests`, CI Windows verde su b3ae71e |
| — | Giro completo dell’audit (installa, avvia, area di notifica, 2 core, disinstalla, casi limite dell’installer) sull’installer costruito da questo branch | Superato sul Server: 66 controlli OK, 0 falliti, 1 **saltato** (aggiornamento dalla 1.0.0 pubblicata: release rimosse con la pulizia del progetto) | run run 51219253190 (repository privato precedente, non pubblico); controllo privacy run 51215205196 (repository privato precedente, non pubblico) |
| — | Cronologia: «Annulla» anche per Studio Mode (piano energetico e porte USB dall’istantanea), oltre a quarantena (pulizia, file, VST), avvio e rinomina; il cestino di Windows si ripristina dal Cestino stesso | Implementato e testato (logica) | `HistoryUndoEveryActionTests` (Studio + plugin rimosso e ripristinato) |
| — | Esclusioni centralizzate («Non toccare mai più»): un solo elenco di percorsi, schemi ed estensioni, modificabile in Impostazioni e dal menu di riga, applicato da Safeguard a pulizia, duplicati, plugin e a ogni azione | Implementato e testato (logica + Server) | `ExclusionTests` (7), `ItemActionsTests` |
| — | Animazioni su tre livelli: Complete (dissolvenza + spostamento 200 ms), Ridotte (solo dissolvenza 120 ms), Spente. Automatiche secondo il profilo del PC; sempre spente su PC molto deboli, in pausa (schermo intero, programma musicale, batteria), con alto contrasto o con le animazioni di Windows disattivate. Max 30 immagini al secondo, solo opacità e trasformazioni. Scelta in Impostazioni › Aspetto (può solo abbassare) | Implementato e testato (Server) | `MotionTests`, `The_settings_choice_can_lower_the_level_but_never_raise_it` |
| — | Pulsanti grigi: ogni pulsante, voce di menu e casella disattivata dice perché (suggerimento visibile anche da disattivata + testo per il lettore di schermo): modalità sicura, voce di sistema, Studio Mode già attivo, voce di pulizia non ancora analizzata o solo informativa | Implementato e testato (Server, run run 51296684993 (repository privato precedente, non pubblico)) | `DisabledReasonUiTests` (tutte le pagine, modalità Semplice e Avanzata) |
| — | Schermate reali di tutte le pagine (modalità Avanzata) e dei menu di riga, tema chiaro e scuro, con controllo di leggibilità | Superato sul Server: 3536 testi per tema, 0 difetti | run run 51302238710 (repository privato precedente, non pubblico); audit run 51298564002 (repository privato precedente, non pubblico) (66 OK, 0 falliti, 1 saltato) |

## Correzioni dell'audit (versione 1.0.1)

| Difetto | Stato | Prova |
|---|---|---|
| G1 grave: duplicati cancellati per sempre senza Cestino | Corretto | Test audit `Without_a_Recycle_Bin…` verde con Cestino disattivato da criterio; `Duplicates_go_to_the_real_Recycle_Bin…` verde |
| M1: disco pieno, file in quarantena non elencati | Corretto | `Full_disk_quarantine_never_loses_track_of_a_file` (disco NTFS virtuale pieno) e `Full_disk_while_recording…` (Linux) verdi |
| M2: nessun avviso dopo un blocco | Corretto | 3 test `RecoveryTests` (ripristina, tieni, Modalità Semplice) |
| m1: nessun «Interrompi» | Corretto | Pulsante «Interrompi»; la sonda CI misura l'interruzione |
| m2: copia tenuta controllata solo per dimensione | Corretto | `Duplicate_is_not_removed_if_the_kept_copy_changed…` verde |
| m3: messaggio «quarantena» per i duplicati | Corretto | Testo nuovo per il Cestino; il rapporto elenca i motivi |
| m5: ping al router non documentato | Corretto (documentazione) | COMPATIBILITA.md, questo file |
| m4: la quarantena occupa spazio finché non la svuoti | Migliorato | Serve per il ripristino. Dopo 7 giorni compare l'avviso «Libera lo spazio» (mai cancellazione automatica). Solo in Modalità Avanzata: eliminazione definitiva per una sola pulizia, con conferma «non recuperabile», mai per duplicati o plugin. Registro limitato a 12 mesi. Test: `Delete_permanently…`, `Simple_mode_never_deletes_for_good…`, `Only_files_older_than_seven_days…`, `Audit_keeps_twelve_months…` |
| m6: indice della quarantena rovinato → lista vuota | Lasciato, documentato | Resta la copia `.corrupt` e i file restano sul disco; serve un intervento a mano |
| m7: programma non firmato | Lasciato, documentato | SHA-256 pubblicato |
| m8: ripristino con nome già occupato | Lasciato, documentato | Sicuro (non sovrascrive), ma devi spostare tu il file nuovo |

Tutti i test di audit (52 Linux, 14 + 2 su Windows) ora girano in ogni CI e sono verdi.

## Consegna

- Release privata v1.0.0: v1.0.0 nel repository privato precedente, non pubblico (release ritirata)
- File: `PC_OPTIMIZER_PRO_TITAN_SETUP.exe` (circa 49,9 MB), **non firmato**
- SHA-256: `B4E31087475EAA2FD9B2CA96EA52CF950703B88E55161FF831F35BD510807594`
- Run della build finale: run 50560956358 (repository privato precedente, non pubblico). Esito: 183 + 15 + 31 + 15 test superati, smoke test dell'app, 20 controlli dell'installer superati

## Ultimi run CI verdi

- CI Windows (test grafici, provider, smoke test): run 50559333470 (repository privato precedente, non pubblico)
- CI Windows con installer (20 controlli superati): run 50559701896 (repository privato precedente, non pubblico)
- CI Linux: verde su ogni push del branch `claude/compassionate-thompson-psimjh`.

## Report rischi

| Rischio | Come è gestito | Rischio che resta |
|---|---|---|
| Cancellare file importanti | Allowlist stretta di cartelle. Mai Windows, System32, WinSxS, boot, recovery, profili altrui o cloud sincronizzato. Mai per estensione, età o dimensione. Quarantena invece di cancellazione | Basso: la quarantena si può ripristinare |
| Symlink, junction, hardlink, path traversal, UNC | La policy li rifiuta. L'identità del file (volume + ID) viene ricontrollata subito prima di agire (TOCTOU) | Basso |
| Modifiche senza consenso | In Modalità Semplice il backend rifiuta ogni modifica, non solo l'interfaccia. In Avanzata servono anteprima e una conferma specifica con casella | Basso |
| Funzioni non provate su Windows 10/11 | Indicate come «non verificate» in questo file e in COMPATIBILITA.md | Medio: servono prove su un PC client |
| Installer non firmato | SmartScreen può mostrare un avviso. Lo SHA-256 è pubblicato insieme al file | Medio: chiunque può confrontare l'hash |
| Consumi | Worker limitati, pausa con DAW, fullscreen e batteria. Misurati circa 170 MB all'avvio | Basso |
| Dati personali | Nessuna telemetria. Internet solo con WinGet, se lo avvii tu; la pagina Utility fa un ping al router di casa (rete locale). Cestino, browser, cookie e password mai toccati di default | Basso |

## Matrice problema → funzione → prova

| Problema dell'utente | Funzione | Prova |
|---|---|---|
| «Il disco è pieno» | Analisi disco, Pulizia intelligente, Duplicati | Test di scansione e di quarantena; screenshot della pagina Pulizia |
| «Ho cancellato per sbaglio» | Quarantena e Ripristino | Test di ripristino byte per byte |
| «Il PC parte lento» | Avvio: disattivazione reversibile delle voci dell'utente | Test del toggle con ripristino |
| «Cosa consuma la CPU?» | Prestazioni: processi in sola lettura, grafico CPU di 60 s | Pagina verificata sul runner |
| «Windows dà errori» | Diagnostica (Event Log), System Doctor, SFC/DISM su consenso | Test provider Windows |
| «Voglio una copia dei miei file» | Backup con manifest e verifica | Test di backup, verifica e ripristino |
| «Il mio antivirus è attivo?» | Sicurezza (Centro sicurezza di Windows) | Non verificato su client; su Server dice «non disponibile» |
| «Sto registrando, non disturbarmi» | Studio Mode: pausa delle analisi e protezione dei progetti | Test governor e policy |
| «Questo file è bloccato» | File Lock Inspector (Restart Manager) | Test su file bloccato reale |
| «Il programma è originale?» | Verifica Authenticode, checksum | Test provider (solo firme incorporate) |

## Prestazioni su PC debole (run run 51104423273 (repository privato precedente, non pubblico))

| Prova | Stato | Prova reale |
|---|---|---|
| 1 core e 1,5 GB: avvio, memoria, pulizia di 2.000 file, veri clic e tasti su finestra e pannello | Verde | Avvio 718 ms, 136 MB a riposo, 2.000/2.000 file; clic e tasti p95 26,8 ms, max 39 ms; messaggi max 29,2 ms |
| 2 core e 1 GB: analisi, duplicati, 5.000 plugin | Verde | Blocco massimo 53,2 ms (limite 100) |
| Installer: installa, aggiorna, disinstalla, casi limite, foto di ogni pagina IT/EN | Verde | Run run 51097912495 (repository privato precedente, non pubblico) |

Tutte queste prove sono su Windows Server 2025 (runner GitHub), non su un PC Windows 10/11. Dettagli in `docs/PERFORMANCE.md`.

**Caso registrato (22/12/2026, run run 51107174176 (repository privato precedente, non pubblico), primo tentativo):**
la prova su 2 core ha segnato un'attesa di 171,4 ms (limite 100) per un lavoro a priorità *Input*, all'inizio dell'analisi
dei dischi. Nello stesso momento la finestra aveva usato 0 ms di processore, il processore era quasi fermo (Idle 141 ms),
il thread della finestra era in attesa di messaggi e un messaggio normale ha avuto risposta in 0,1 ms. Nel run precedente
(51104423273) la stessa prova aveva segnato 53,2 ms. Il limite della prova su 2 core **non è stato cambiato**. Il rilascio
è stato rilanciato una volta (tentativo limitato), e il risultato è scritto qui sotto.
Secondo tentativo dello stesso run: **verde**. Prova su 2 core: analisi e duplicati 63,1 ms, Gestione VST 34,8 ms; prova di
durata di 10 minuti, installer e casi limite tutti verdi.

## Consegna v1.0.1 (22/12/2026)

- Release privata v1.0.1 nel repository privato precedente (non pubblico)
  — titolo «v1.0.1 (anteprima pubblica)».
- File: `PC_OPTIMIZER_PRO_TITAN_SETUP.exe` (137.778.608 byte, un solo installer per x64, ARM64 e x86), **non firmato**.
- SHA-256: `DCDB4CF953A8AC6C010C7E336A93DEC16D47C32D25629716DE2C4269490A64D0` (c'è anche il file `.sha256` nella release).
- Costruito e provato dal run run 51107174176 (repository privato precedente, non pubblico) (tentativo 2).
- Provato solo sui runner Windows Server 2025 di GitHub, **non** su un PC Windows 10/11 client.
- Non fatto da questa sessione: l'avviso «sostituita dalla v1.0.1» dentro la release v1.0.0 (GitHub rifiuta la modifica
  delle release a questa sessione, HTTP 403) e la descrizione e gli argomenti del repository (HTTP 403, testo in
  `docs/REPO-SETTINGS.md`). L'avviso di aggiornare da 1.0.0 è già nelle note della v1.0.1 e nel CHANGELOG.

## Candidato v1.0.2 (non pubblicato, branch `claude/compassionate-thompson-psimjh`)

Correzioni dei difetti minori del controllo finale (`docs/AUDIT-v1.0.1.md`). **Nessun tag e nessuna release**: si aspetta la
decisione sulla riscrittura della storia per la privacy.

| Difetto | Stato | Prova |
|---|---|---|
| n1 ARC senza produttore | Corretto | Test dell'audit `IK_ARC_room_correction_is_always_protected` 6/6 (121/121 test di audit) e `Arc_is_protected_by_name_or_path…` (Core 270/270) |
| n2 spazio richiesto 4,2 MB | Corretto | Pagina cartella: «Servono almeno 158 MB … (versione x64)» in IT ed EN, controllato prima di installare |
| n3 testo Informazioni spezzato | Corretto | Un paragrafo per riga; foto IT/EN senza testo tagliato |
| n4 guida solo in italiano | Corretto | `GUIDE.md`/`GUIDE.html`; l'installer inglese apre quella; tutte e due installate (controllato) |
| n5 disco bloccato nell'area di notifica | Corretto | `A_drive_that_does_not_answer_keeps_one_waiting_read…` su Windows (46/46) |
| n6 Windows 10 ARM in Program Files (x86) | Corretto, **non verificato** | Modalità 64 bit anche per arm64; nessun runner ARM64 per un repository privato |
| Falso allarme privacy dell'audit | Corretto | `unins000.dat` ammesso solo con la cartella dell'utente che installa (anche il nome corto `RUNNER~1`); ogni altra cartella o email resta un errore |

Run: CI Windows run 51124644621 (repository privato precedente, non pubblico) · audit sull'installer
candidato run 51128669844 (repository privato precedente, non pubblico) (verde: aggiornamento da 1.0.0 → 1.0.2,
hash della build `C2E3907975BE55D8EFF6BE6F683829619E5C8C7101FBA9CAE4D318652A195B28`, clic reali su 2 core p95 25–26 ms e max 42 ms,
privacy, casi limite dell'installer, foto di ogni pagina).


## Revisione indipendente della versione 1.1.0 (23/12/2026)

Ogni giro è fatto da un revisore nuovo, che non conosce le correzioni precedenti e cerca solo difetti **gravi** e **medi**: perdita di dati, cancellazioni che non si possono annullare, finestra bloccata, programmi musicali e ARC toccati, privacy. Ogni difetto è stato corretto con un test che lo prova. Il lavoro continua finché un giro trova zero gravi e zero medi.

| Giro | Gravi | Medi | Esempi di cosa è stato corretto |
|---|---|---|---|
| 1 | 1 | 9 | primi difetti del controllo completo |
| 2 | 0 | 5 | operazioni annullate a metà, elenco della quarantena |
| 3 | 0 | 3 | plugin ripristinati mentre un programma musicale si apre |
| 4 | 0 | 5 | backup e impostazioni illeggibili, aggiornamenti della catena audio mai lanciati da TITAN |
| 5 | 1 | 1 | disco pieno durante il registro delle operazioni |
| 6 | 0 | 3 | avvio con file danneggiati |
| 7 | 1 | 4 | recupero di un elenco della quarantena danneggiato |
| 8 | 0 | 1 | recupero lento e finestra bloccata |
| 9 | 1 | 2 | lettura dell'elenco della quarantena a due a due (introdotto nel giro 8, corretto) |
| 10 | 0 | 3 | dati di ARC/SoundID e plugin (anche .clap) mai toccabili dalle azioni normali; ripristino del plugin tutto-o-niente |
| 11 | 1 | 2 | ripristino dei plugin dalla Cronologia e dall'elenco della quarantena: solo intero |
| 12 | 0 | 2 | due ripristini contemporanei; ripristino all'avvio con un programma musicale aperto |
| 13 | 0 | 4 | ripristino all'avvio: giornali danneggiati, doppie domande, mai «a metà» |
| 14 | 0 | 4 | ripristino all’avvio rimandato senza domande doppie; anello di avanzamento fermo sui PC deboli |
| 15 | 1 | 3 | plugin reinstallato dall’utente: il ripristino non lo sovrascrive e finisce gli altri per intero |
| 16 | 0 | 3 | giornali di ripristino ristretti, nessuna seconda domanda nello stesso avvio |
| 17 | 0 | 2 | bagliore delle schede davvero spento sui PC deboli; nessun messaggio ripetuto |
| 18 | 0 | 1 | pannello dell’area di notifica in alto contrasto |
| 19 | 1 | 1 | alto contrasto: ogni colore dei temi ha un colore di sistema (mappa del disco compresa) |
| 20 | 1 | 2 | voce selezionata visibile senza colore; tema applicato senza ridisegni inutili |
| 21 | 0 | 2 | selezione con bordo in alto contrasto; tema uguale non ricaricato |
| 22 | 0 | 5 | plugin rimossi insieme restano separati; DAW nuove riconosciute; impostazioni rovinate: protezioni recuperate; «Apri» solo per documenti e media |
| 23 | 1 | 2 | il blocco per impostazioni rovinate si toglie solo col pulsante «Ho controllato le protezioni» |
| 24 | 0 | 3 | programmi musicali solo a parola intera (Obsidian, Sonarr non bloccano); protezioni aggiunte durante il controllo conservate; «Riprova a leggere le impostazioni» |
| 25 | 0 | 3 | protezioni mai perse con disco pieno; file di riserva rovinato; Element (chat) distinto dall’host di plugin |
| 26 | 1 | 1 | file di riserva mai sovrascritti o cancellati se non letti per intero |
| 27 | 0 | 3 | copia di ogni danno prima di togliere un file; nessun accumulo di file a ogni avvio |
| 28 | 0 | 3 | copia esatta del danno anche per la quarantena; interruttore di prova inattivo fuori dalla CI; chiusura di TITAN durante un’operazione: prima la annulla |
| 29 | 0 | 3 | copia del danno identica byte per byte; strumenti di Windows aperti senza bloccare la finestra |
| 30 | 0 | 3 | gli altri pulsanti che aprono programmi di Windows; Modalità Studio con file rovinato o cambio di piano rifiutato |
| 31 | 0 | 4 | spegnimento di Windows mai trattenuto; nessun nuovo plugin spostato mentre TITAN chiude; Studio su PC senza piano Bilanciato; «Mostra nella cartella» |
| 32 | 0 | 5 | duplicati nel Cestino dopo lo zoom della mappa; esportazione fallita detta come tale; l’aggiornamento non riattiva l’avvio automatico; installazione per tutti gli utenti; testi di aiuto |
| 33 | 0 | 4 | rinomina che cambia solo maiuscole; testo vero della modalità provvisoria; controllo dei file bloccati che non riesce detto come tale; disinstallazione per tutti gli utenti |
| 34 | 0 | 3 | rinomina di sole maiuscole in un passo; cartelle di Windows non riconosciute spiegate; pausa scelta da te distinta da quella automatica |
| 35 | 0 | 3 | recupero rimandato con cartelle non raggiungibili; annulla vero solo se il ritorno è riuscito; colonne di WinGet con caratteri larghi |
| 36 | 0 | 3 | avviso di attesa mai ripetuto; larghezze Unicode ufficiali; mappa del disco con file a più nomi e file solo nel cloud; backup senza scaricare OneDrive |
| 37 | 0 | 1 | finestra sempre dentro lo schermo (1366×768 al 150%) |
| 38 | 0 | 2 | riga danneggiata a metà del registro della quarantena; finestra sul monitor giusto con due schermi |
| 39 | 0 | 5 | interruzione di corrente mai scambiata per danno; avviso vero sulla copia; regole di esclusione con molti asterischi; guide senza modalità che non esistono; finestra agganciata a un bordo |
| 40 | 0 | 3 | disinstallatore mai in modalità provvisoria; disinstallatori che chiedono i permessi di Windows; voce «modalità» tolta dalle guide |
| 41 | 0 | 3 | controllo finale subito prima di ogni azione; i servizi stessi rifiutano; pulsanti aggiornati subito dopo un errore |
| 42 | 0 | 2 | spia in alto vera con impostazioni incerte; Pulizia disco sempre con messaggio vero |
| 43 | 0 | 6 | pause disattivate da te valide subito dopo il riavvio; firma non verificabile mai detta «non firmata»; firewall non leggibile «Sconosciuto»; privacy con l’interruttore del dispositivo; impostazioni danneggiate senza copia mai riscritte; recupero all’avvio senza domande da rifiutare |
| 44 | 0 | 4 | voci della quarantena modificate a mano segnalate e copiate; impostazioni con maiuscole diverse o elenchi ripetuti; copia di sicurezza del Cestino sistemata dopo un’interruzione; recupero con l’elenco della quarantena non leggibile |
| 45 | 1 | 5 | numeri del recupero mai presentati come completi con l’elenco della quarantena danneggiato; elenco ripetuto nel file di revisione delle impostazioni; collegamento di sicurezza del Cestino: solo note esatte, mai con un’altra copia di TITAN al lavoro, annotato nel registro e detto all’utente, mai dimenticato con un disco USB scollegato |
| 46 | 0 | 5 | ripristino del backup: mai un file diverso o tagliato col nome vero, e TITAN aspetta backup e ripristino prima di chiudersi; voce vuota in un elenco di protezioni mai causa di errore; avviso sull’elenco della quarantena solo dove serve; avviso sulla copia mai più vecchio del vero; copia del Cestino rimasta senza nome libero messa accanto con «(TITAN)» e detta |
| 47 | 0 | 5 | uscita da Windows annullata: TITAN torna a funzionare; backup interrotto ripulito e detto in modo vero; il ripristino non cancella mai un file messo da un altro programma; Cronologia mai «Già annullato» dopo un annullamento parziale; elenco dei duplicati aggiornato anche per i gruppi fatti a metà |
| 48 | 0 | 8 | backup fermato durante il controllo finale, o con disco pieno: le copie vengono tolte e lo spazio torna libero; una cartella vuota scelta da te non viene tolta; protezioni aggiunte a mano al file delle impostazioni mentre TITAN è aperto: mai perse al salvataggio successivo; messaggi veri dopo Pulizia «elimina per sempre» rifiutata, ripristino di un plugin non riuscito, avvio programmi e Annulla della Cronologia |
| 49 | 2 | 2 | (gravi, nati dalla correzione del giro 48) una cartella protetta a mano nel file delle impostazioni ora vale subito e non sparisce alle modifiche seguenti; un file delle impostazioni modificato a mano con un errore viene copiato byte per byte e mai sovrascritto, come all’avvio; una protezione tolta in TITAN non ritorna; (medi) ripristino di un plugin interrotto da un programma musicale aperto: detto con i nomi dei file già tornati; backup fermato: tolte anche le sottocartelle create |
| 50 | 2 | 3 | (gravi) una protezione aggiunta mentre il file delle impostazioni non si può scrivere (sola lettura, disco pieno) viene messa anche nel file a parte e c’è al riavvio; un file delle impostazioni salvato a mano in «ANSI» non perde più le lettere accentate (copia identica, liste da controllare, mai sovrascritto); (medi) una protezione scritta a mano vale prima di ogni modifica, anche senza salvataggi; una cartella scritta senza «path:» è capita e tenuta; il file a parte modificato a mano non viene mai cancellato né sovrascritto senza leggerlo |
| 51 | 2 | 4 | (gravi) il file a parte delle protezioni modificato a mano, anche con un errore, viene letto come all’avvio (copia identica se danneggiato) e mai sovrascritto o perso ai salvataggi seguenti; (medi) file in «ANSI»: tutte le impostazioni tenute, non solo le protezioni; dopo un salvataggio non riuscito una cartella tolta dopo non ritorna; il file a parte modificato prima di «Conferma» entra subito nelle liste; cartelle scritte a mano con spazi capite, voci non capite mai cancellate |
| 52 | 0 | 4 | un plugin in quarantena si libera dopo 7 giorni solo intero; avviso della Panoramica e «Libera lo spazio» contano solo i file davvero in quarantena; una protezione tolta mentre il file non si può salvare non ritorna al riavvio; voci scritte a mano in forme comuni («*.wav», «D:\Musica\*», tra virgolette, con %USERPROFILE%) capite, le altre mostrate in Impostazioni come «non proteggono nulla» |
| 53 | 0 | 4 | un’analisi in pausa per un programma musicale aperto, la batteria o la pausa dalla barra non conta più come «componente di Windows che non risponde» e non blocca il modulo; «Annulla» della Cronologia non accende mai un programma d’avvio che TITAN non aveva spento; l’audio dentro la cartella di un progetto Reaper, Cubase o FL Studio non viene mai spostato da nessuna pagina; voci con caratteri jolly che non potrebbero mai valere mostrate come «non capite» |
| — | blocco CI | | 23/12/2026: GitHub Actions non avvia più i job (annotazione: «recent account payments have failed or your spending limit needs to be increased»), quasi certamente minuti gratuiti del mese esauriti; correzioni del giro 53 verificate solo su Linux finché i minuti non tornano |
| 54 | 1 | 2 | (grave, introdotto dal giro 53) con un programma musicale aperto o a batteria nessun modulo aveva più un tempo massimo: ora solo le quattro analisi che si mettono davvero in pausa non contano il tempo in pausa, con un tetto fisso, e tutti gli altri moduli (WMI, servizi, metriche) mantengono il loro limite; anteprima della rinomina e ricerca duplicati riconoscono la cartella di un progetto musicale come fa l’esecuzione; su un disco lento il controllo delle cartelle di progetto legge ogni cartella una sola volta |
| — | trasloco | | 23/12/2026: con il consenso del committente il lavoro prosegue nel repository pubblico davidblackstorm-ai/titan-pc-optimizer, da un’unica commit anonima senza la storia privata, dopo il controllo privacy (vedi PRIVACY-CHECK.md) |
| 55 | 0 | 4 | una protezione jolly che finisce con «**\\» protegge di nuovo tutta la cartella; lo stato di pausa si legge sempre al momento (prima poteva restare «in pausa» se le metriche si bloccavano); l’anteprima della rinomina applica le stesse regole della rinomina (le tue protezioni comprese), così «pronto» non è mai seguito da un rifiuto; la cache delle cartelle di progetto funziona anche su percorsi profondi di dischi lenti. Prima verifica Windows completa nel repository pubblico (run 51402711810): Windows x64 con installer verde; ARM64 rosso per 3 test scritti male per Windows (fine riga diversa, tempo di scrittura su disco del runner), corretti |
| 56 | 0 | 3 | l’anteprima della rinomina lascia fuori i file che la rinomina rifiuterebbe (collegamenti multipli, file del cloud non scaricati), così uno di loro non annulla tutto il gruppo; cambiare cartella o regola dopo l’anteprima chiede una nuova anteprima; una lettura vecchia di una cartella non cancella mai una lettura nuova che ha trovato un progetto musicale. Verifica Windows completa delle correzioni del giro 55 (run 51405076090): Windows x64 con installer e ARM64 verdi |
| 57 | 0 | 1 | un’anteprima della rinomina ancora in lettura quando cambi cartella o regola viene scartata (prima poteva ricomparire per la cartella o la regola vecchia); i controlli fini si fanno solo sui 5000 file tenuti. Verifica Windows delle correzioni del giro 56 (run 51407748983): x64 con installer verde; ARM64 rosso per un test che aspettava solo 2 s l’avvio di un’attività sul runner lento (attesa allungata, la verifica resta) |
| 58 | 0 | 6 | una pagina fa una cosa alla volta: una modifica chiesta mentre la stessa pagina sta ancora analizzando viene rifiutata con un messaggio (prima Pulizia e Plugin potevano poi mostrare file già spostati, e «Interrompi» fermava la cosa sbagliata); dopo una modifica ai programmi d’avvio l’elenco si rilegge sempre; una copia in quarantena che non si può aprire resta nell’elenco invece di sparire; un «Annulla» di avvio con una voce già rimessa a posto altrove risulta fatto; rinomina su cartelle oltre 5000 file in ordine di nome, con avviso, e nomi nuovi mai uguali a file rimasti fuori. Verifica Windows delle correzioni del giro 57 (run 51410382878): x64 con installer e ARM64 verdi |
| 59 | 0 | 6 | «una cosa alla volta» vale ora in entrambi i sensi: nessuna analisi parte mentre la stessa pagina sta facendo una modifica (File, Plugin, Prestazioni, Sicurezza, Backup, Diagnostica, Utilità, Svuota Cestino), così «Interrompi» ferma sempre quello che si vede; l’anteprima della rinomina conta come lavoro in corso; un plugin in quarantena con una copia che non si apre non viene mai eliminato a metà; «Elimina» e «Ripristina tutto» della quarantena usano solo le copie ancora presenti (dopo un Annulla da Cronologia non chiedono nulla); una cartella con più di 5000 file si finisce di rinominare con una nuova anteprima (prima i file da rinominare) |
| 60 | 0 | 3 | rinomina a lotti oltre 5000 file: i nomi già dati da un lotto non vengono più ritoccati, così un prefisso o un suffisso non si aggiunge mai due volte; «Aggiorna programmi» e «Verifica aggiornamenti» dicono di attendere invece di non fare nulla; creazione, verifica e ripristino del backup si possono fermare con «Interrompi» (anche la verifica di un disco che non risponde). Corretti anche due difetti minori: un ripristino rifiutato non lascia cartelle vuote e un manifest con dimensioni negative viene rifiutato |
| 61 | 1 | 7 | grave: un test di audit non aggiornato dopo la correzione del ripristino del giro 60 avrebbe fatto fallire la verifica di release (corretto: ora controlla che la cartella non venga proprio creata). Medi: rinomina a lotti ricordata per ogni cartella (un’altra cartella in mezzo non fa più aggiungere un prefisso due volte) e numerazione che continua fra i lotti; messaggi di backup e ripristino interrotti che non parlano più di chiusura di TITAN e dicono dove sono i file già ripristinati; un file in quarantena torna al suo posto anche se nel frattempo hai protetto la sua cartella (le protezioni di sistema restano); la Panoramica non dice più «da liberare» per quello appena pulito; le conferme dicono come si annulla davvero (avvio, rinomina, eliminazione definitiva) e mostrano il nome del programma invece di un codice; la mappa del disco avvisa quando conta ancora file spostati |
| 62 | 0 | 4 | numerazione della rinomina che riparte da 1 dopo un Annulla da Cronologia (contano solo i nomi ancora presenti); un plugin rimosso torna al suo posto anche se nel frattempo hai protetto la sua cartella (le protezioni di sistema restano); il nome «(ripristinato)» resta sotto i 255 caratteri di Windows; una cartella sostituita da un file viene detta così, non «collegamento». In più il ripristino usa sempre il percorso controllato, mai il testo grezzo dell’indice |
| 63 | 0 | 2 | revisione completa pulita; quella avversaria ha trovato: un settings.json modificato a mano con un valore sconosciuto (per esempio un profilo «7») svuotava le scelte di Tema e Profilo, ora quel valore torna a quello predefinito e il profilo si ricalcola dall’hardware; il pannello nell’area di notifica diceva «Ultima pulizia: mai» quando non lo sapeva (inizio mese, registro non leggibile, pulizia rifiutata), ora la data è salvata nelle impostazioni e, se non si sa, dice «non disponibile» |
| 64 | 0 | 5 | Cronologia non si svuota più il primo del mese (legge anche i mesi precedenti) e il registro tiene i 12 mesi più recenti contando i file, non l’orologio: un orologio sbagliato non cancella più la storia né scrive in un mese vecchio; un modulo fermato da errori non resta spento se l’orologio torna indietro; una copia di un giornale di operazione interrotta (per esempio «op-… - Copia.json») viene messa da parte una volta sola e non fa più la stessa domanda a ogni avvio; un solo valore sbagliato in settings.json non azzera più lingua, primo avvio e le altre impostazioni (solo quel valore torna al predefinito) |
| 65 | 0 | 2 | revisione completa pulita; quella avversaria ha trovato: Cronologia leggeva solo le ultime 5000 righe del registro, quindi dopo una rinomina di 5000 file «Annulla» ne lasciava uno rinominato e una grande pulizia faceva sparire le righe più vecchie con il loro «Annulla» (ora legge 50 000 righe e una modifica di cui non si vede l’elenco completo non offre «Annulla» parziale, lo dice); nella pagina File lo spostamento in quarantena dal menu della riga nascondeva perché alcuni file non erano stati spostati e prometteva la quarantena anche per un file su un’altra unità (ora il motivo è mostrato e l’altra unità è detta prima della conferma). Minore: un avvio con l’orologio avanti non fa più cadere un mese reale del registro |
| 66 | 0 | 5 | Cronologia mostra le 200 modifiche più recenti con «Mostra precedenti» (prima, con mesi di modifiche, la pagina poteva bloccarsi); un ripristino del backup su un disco troppo piccolo è rifiutato prima di scrivere e, se il disco si riempie, non dice più che lo spazio è stato liberato; una copia identica cancellata fuori da TITAN non fa più spostare l’ultima copia vera; il controllo dell’impronta (checksum) non mostra più l’impronta e il «Corrisponde» del file precedente; lo strumento «chi tiene aperto il file» non mostra più i programmi del file precedente |
| 67 | 0 | 2 | «Sposta in quarantena» di una copia identica poteva bloccare la finestra con un disco lento (il controllo «resta almeno una copia» ora guarda il disco fuori dalla finestra); la scheda del Cestino mostra quanto c’è davvero nel Cestino, anche subito dopo averlo svuotato |
| 68 | 0 | 1 | ultimo giro. Revisione completa pulita; la giornata tipo di un nuovo utente (avversaria) ha trovato solo un testo: in Cronologia un ripristino dalla quarantena era descritto come «eliminazione definitiva» (ora: «Ripristino dalla quarantena — i file sono tornati al loro posto»). Fine della revisione per il limite deciso dall’utente; si passa alla fase finale |
| 69 | 0 | 1 | ultimo giro concesso dall’utente. Revisione completa: dopo una rinomina multipla la finestra controllava ogni file sul proprio filo, fino a bloccarsi per secondi su un disco di rete o USB (ora il controllo è in background, con test). Revisione avversaria (200.000 file, 1 core, chiusura durante i lavori, riapertura): nulla di rotto. Fine della revisione: due giri puliti di fila non ci sono stati |

Allo spegnimento di Windows con un’operazione in corso, TITAN le dà fino a 20 secondi per tornare indietro e poi si chiude con Windows; se non basta, l’operazione viene completata o annullata dal suo registro al successivo avvio. Questo comportamento non si può simulare in CI: **non verificato** su un PC reale.

Verifiche CI: ultime run verdi 51373302947 (Windows) e 51373302879 (Linux), giro 41; giro 32: 51354018043 / 51354017822; installer con aggiornamento e disinstallazione (run a richiesta 51356166926): verde; giri 34–40: 51359628629, 51361203131, 51363583352, 51364971730, 51366747095, 51369046647, 51371141870 (Windows), tutte verdi; giro 31: 51351933721 / 51351933751; giri 28–30: 51345836543, 51348100197, 51350183042 (Windows), tutte verdi. Una prova di velocità (lettura delle metriche, 271 ms contro 250) è fallita una volta sola sul runner condiviso e poi è passata; la lettura avviene fuori dalla finestra.

### Regola di chiusura della revisione (dalla chat principale)

La revisione finisce quando **due giri consecutivi e indipendenti** non trovano difetti gravi o medi che riguardino dati, blocchi o stabilità. I difetti solo di testo o di aspetto vengono corretti, ma non fanno ripartire il conteggio.

## Funzioni della 1.1.0 completate nella notte del 24/12/2026

Ogni voce ha i suoi test. «Prova Windows» indica che la prova passa anche sul runner Windows Server, che **non è** Windows 10/11 client.

| Funzione | Stato | Prova |
|---|---|---|
| Spazio disco: «Per tipo», i 100 file più grandi, avanzamento dal vivo | implementato e testato | Night1FilesTests |
| Doppioni: avanzamento, «Sposta le copie scelte in quarantena», cartelle di riferimento mai toccate | implementato e testato | Night1FilesTests, Night2ReferenceTests |
| Quarantena: colonna «Perché» | implementato e testato | Night1QuarantineTests |
| Filtro con ritardo di 150 ms, ordinamento numerico delle dimensioni | implementato e testato | NavigationUiTests (prova Windows) |
| Esclusioni modificabili in Impostazioni | implementato e testato | Night1ExclusionTests |
| Menu della riga: copia percorso e nome, Proprietà; anche su programmi, processi e cartelle | implementato e testato | Night1MenuTests, Night2MenuTests |
| Programmi: data di installazione, «Apri cartella» | implementato e testato | Night1ProgramsTests |
| Avvio: attività pianificate all'accesso (solo il loro interruttore «Attivata», mai cancellate), colonna «Dove» | implementato e testato | ProviderTests (prova Windows con un'attività vera), Night2StartupTests |
| Avvio: riattivare rimette esattamente i byte di prima (o nessun valore) | implementato e testato | ProviderTests, AuditWindowsTests (prova Windows) |
| Aggiornamenti WinGet: scelta multipla, tutti/nessuno/inverti con contatore, uno alla volta con «Ferma», esiti in italiano, «Non mostrare più» | implementato e testato con un WinGet finto; **sperimentale**, perché un aggiornamento vero non si può provare sul runner | Night2WingetTests |

### Fuori dalla 1.1.0 (spiegato anche nel programma, in Impostazioni › Informazioni)

| Funzione | Perché |
|---|---|
| Punto di ripristino prima di disinstallare | servono i permessi di amministratore; non verificabile in modo affidabile sul runner |
| «Modifica» e «Ripara» dei programmi | non ancora verificati su abbastanza programmi |
| Impatto all'avvio | Windows non lo espone ad altri programmi; niente valori inventati |
| Chiudere a forza chi blocca un file | rischio di perdere lavoro non salvato: lo chiude l'utente |
| Smart App Control, BitLocker, aggiornamenti in sospeso | lettura solo da amministratore o non verificabile |
| Cache dei browser | regola di sicurezza: dati dei browser mai toccati |
| Filtri rapidi (chip) e colonne salvate | rimandati |
| Notifiche in Studio Mode | rimandato |

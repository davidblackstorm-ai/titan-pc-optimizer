# Changelog

Formato: [Keep a Changelog](https://keepachangelog.com/it/1.1.0/). Versioni: [SemVer](https://semver.org/lang/it/).

## [1.1.0] - 2026-12-24

### Aggiunto
- Spazio disco: scheda «Per tipo», i 100 file più grandi, avanzamento dal vivo; menu della riga anche su cartelle, programmi e processi (mostra, copia percorso e nome, Proprietà).
- Doppioni: avanzamento, spostamento in quarantena delle copie scelte, cartelle di riferimento i cui file non vengono mai spostati.
- Quarantena: colonna «Perché»; esclusioni modificabili in Impostazioni; programmi installati con data e «Apri cartella».
- Programmi all'avvio: anche le attività pianificate all'accesso (solo il loro interruttore, mai cancellate) e la colonna «Dove»; riattivare rimette esattamente lo stato di prima.
- Aggiornamenti WinGet (sperimentale): scelta multipla, uno alla volta con «Ferma», esito spiegato in italiano, «Non mostrare più».
- Impostazioni › Informazioni: elenco delle funzioni rimaste fuori dalla 1.1.0, con il motivo.
- Cronologia con «Annulla» per ogni modifica reversibile: quarantena (pulizia, file, plugin VST), programmi all’avvio, rinomina, Studio Mode (piano energetico e porte USB).
- Selezione multipla con azioni di gruppo (avvio, plugin VST, file grandi, duplicati, quarantena) e filtro di ricerca negli elenchi.
- Gestione VST: dettagli completi, suggerimenti (stesso plugin in più formati, copie, cartelle sovrapposte), rimozione di gruppo in quarantena tutto-o-niente; ARC e plugin protetti sempre esclusi.
- Studio Mode: piano energetico «Prestazioni elevate» e porte USB sempre accese durante la sessione musicale, con istantanea e ripristino verificato.
- Guida alla riparazione di Windows in 3 passi (SFC, DISM RestoreHealth) con gli strumenti ufficiali.
- Aggiornamenti WinGet: i pacchetti della catena audio non si aggiornano con un programma musicale aperto.
- Animazioni Complete/Ridotte/Spente automatiche secondo il PC (max 30 fps); ogni pulsante grigio dice perché; stati vuoti negli elenchi.

## [1.0.2] - candidato, non pubblicato (sostituito dal grande aggiornamento in corso)

Correzioni dei difetti minori del controllo finale (docs/AUDIT-v1.0.1.md). Prima release dopo la pulizia della cronologia
(tolta un'email personale dall'autore del primo commit): le release v1.0.0 e v1.0.1 sono state ritirate, la 1.0.2 le sostituisce.

### Corretto
- **n1** ARC sempre protetto anche senza produttore nei dati del plugin: basta il nome («ARC 3», «ARC4», «arc_system») o una cartella del percorso («IK Multimedia», «ARC System 3»). Se nome o percorso non si possono leggere o controllare, il plugin viene trattato come protetto.
- **n2** Installer: lo spazio richiesto mostrato è quello vero della versione per quel PC (x64, ARM64 o x86) e viene controllato prima di installare.
- **n3** Installer: il testo «Informazioni» non va più a capo a metà frase.
- **n4** Guida in inglese (`GUIDE.md`/`GUIDE.html`): l'installer inglese apre quella.
- **n5** Area di notifica: un disco che non risponde tiene al massimo una lettura in attesa, liberata appena finisce; i thread non si accumulano più.
- **n6** Windows 10 su ARM: l'installazione «per tutti gli utenti» va in `Program Files`, non in `Program Files (x86)`.
- Controllo privacy dell'audit: `unins000.dat` (registro di disinstallazione creato sul PC dove si installa) può contenere solo la cartella dell'utente che installa; ogni altra cartella o email resta un errore.

## [1.0.1] - 2026-12-22

Correzioni dei difetti trovati dal controllo indipendente (docs/AUDIT.md) e nuovi limiti di reattività.
**Aggiorna da 1.0.0**: la 1.0.0 ha un difetto grave nella rimozione dei duplicati (G1).

### Corretto
- **G1 (grave)**: «Duplicati → Sposta nel Cestino» non cancella più mai un file in modo definitivo. Prima di agire
  il programma controlla che il Cestino sia davvero usabile per quel file (disco fisso, Cestino non disattivato,
  file non troppo grande). Durante l'operazione tiene un collegamento di sicurezza. Se Windows cancellasse comunque
  il file, il programma lo rimette al suo posto e lo dice. Se il Cestino non c'è, il file non viene toccato e il
  messaggio lo spiega.
- **M1**: con il disco pieno la Pulizia non perde più traccia dei file. La voce della quarantena viene scritta
  prima di spostare il file; sotto 1 MB libero non viene spostato niente. Ogni file in quarantena resta
  elencato e ripristinabile.
- **M2**: dopo un blocco o un'interruzione di corrente, al riavvio il programma mostra l'operazione interrotta.
  Puoi ripristinare i file già spostati oppure tenere il risultato. Niente riprende da solo.
- **m1**: le operazioni e le analisi lunghe si possono interrompere con «Interrompi».
- **m2**: prima di rimuovere un duplicato, entrambe le copie vengono ricontrollate con SHA-256, non solo per dimensione.
- **m3**: il messaggio di conferma dei duplicati parla del Cestino, non della quarantena. Il rapporto finale
  elenca i motivi reali dei file saltati.
- **m5**: la documentazione dice che la pagina Utility fa un ping al router di casa (rete locale).

### Aggiunto
- Pulizia senza spazzatura nascosta: avviso «Libera lo spazio» per i file in quarantena da più di 7 giorni (mai cancellati da soli); in Modalità Avanzata, casella per eliminare definitivamente i file di una sola pulizia, con conferma finale «non recuperabile»; registro operazioni limitato a 12 mesi.
- Prova sul PC con 1 core e 1,5 GB anche con veri clic e tasti inviati da Windows alla finestra e al pannello dell'area di notifica.
- Per i produttori musicali: sezione «Per produttori» nella barra laterale (Gestione VST, Studio Mode) e scheda in evidenza nella Panoramica «Gestione plugin VST3/VST2/CLAP: scansiona, visualizza, disinstalla».
- Gestione VST (prima «Plugin audio»): percorso completo copiabile (pulsante «Copia percorso»), «Apri cartella» che seleziona il file, tipo bundle o file singolo, colonne ordinabili su tutto l'elenco, filtri per produttore e cartella, raggruppamento per cartella, pannello dettagli, copie doppie dello stesso plugin, esportazione HTML, avanzamento della ricerca con annullamento, elenco dei plugin in quarantena con «Ripristina».
- Installer: cartella del menu Start «VOLT MACHYNE», descrizione «anche per produttori musicali»; l'aggiornamento dalla 1.0.0 toglie i vecchi collegamenti.
- Reattività: le operazioni e le chiamate a Windows non girano più sul thread della finestra. Ogni chiamata
  esterna ha un limite di tempo.
- Limiti CPU per profilo: 10%, 25% (Bilanciato) e 50% della CPU totale. In basso consumo lavora un solo
  worker. Il programma gira a priorità sotto il normale e legge i file per gli hash con priorità disco bassa.
- Memoria limitata: le liste di una ricerca hanno un tetto (250 000 file per i duplicati, 10 000 file per
  regola di pulizia) e il programma dice quando lo raggiunge.
- Watchdog: se la finestra non risponde per più di 2 secondi, il programma passa in modalità sicura (sola
  lettura) e lo registra.
- Test di audit e di prestazioni nella CI: PC debole simulato (2 core, 1 GB), prova di 10 minuti per le perdite
  di memoria, interruzione entro 1 secondo.
- **Gestione VST (VST3, VST2, CLAP)**: elenco, ricerca, protezione dei progetti; rimozione solo in quarantena e
  mai con una DAW aperta.
- **Area di notifica**: la X nasconde l'app vicino all'orologio (si può cambiare); pannello rapido con CPU, RAM,
  unità, rete, profilo, Studio Mode, quarantena e Sicurezza di Windows; menu con «Esci». Dall'area di notifica
  non si modifica mai nulla. «Avvia con Windows» facoltativo, spento di default, tolto alla disinstallazione.
- **Icona unica** di TITAN in tutte le dimensioni, con varianti chiara e scura per l'area di notifica.
- **Layout adattivo** da 960×600 al 4K e schermi ultrawide, scala 100–200%, cambio di DPI tra monitor; sotto
  1200 pixel la barra laterale mostra solo le icone.
- **Profilo automatico** al primo avvio in base al PC (nuovo profilo «Molto basso» per PC con 1 processore o
  poca memoria: 1 lavoro alla volta, metriche ogni 5 secondi).
- **Funzioni sperimentali**: Svuota Cestino, disinstallatore ufficiale e aggiornamento WinGet restano spenti
  (con il motivo) finché non li attivi, perché provati solo su Windows Server.
- **Avviso al primo avvio** in italiano e inglese; licenza MIT «così com'è» in Informazioni, con il link per
  segnalare un problema. I registri degli errori restano solo sul PC.
- **Installer professionale**: un solo `PC_OPTIMIZER_PRO_TITAN_SETUP.exe` per PC x64, ARM64 e x86; pagine di
  benvenuto, licenza (con riassunto in italiano), cartella, opzioni (tutte spente), riepilogo e fine con
  «Avvia» e «Apri la guida»; guida in HTML; alla disinstallazione la domanda «Rimuovere anche i dati e la
  quarantena?» con risposta proposta «No».

## [1.0.0] - 2026-12-20

> **Sostituita dalla 1.0.1** per il difetto grave G1 (duplicati senza Cestino).

Prima versione. Installer non firmato: confronta lo SHA-256 pubblicato con il file scaricato.

### Aggiunto
- App desktop WPF con 10 pagine: Panoramica, Pulizia, Prestazioni, File e dischi, Diagnostica, Sicurezza, Backup, Utility, Studio Mode, Impostazioni.
- Temi scuro, chiaro, sistema e contrasto elevato; lingue italiano e inglese; Modalità Semplice (solo analisi, predefinita) e Avanzata; ricerca delle funzioni (Ctrl+F) e guida (F1).
- Pannello Sentinel Engine, VOLT Guard (disattivato con il motivo), Studio Protect, utilizzo disco, grafico CPU di 60 secondi.
- Panoramica con valori misurati: CPU, RAM, dischi, rete, sistema, tempo di accensione, batteria.
- Pulizia intelligente con anteprima, esclusioni, quarantena e ripristino.
- Analisi disco e ricerca duplicati (dimensione, SHA-256, confronto byte).
- Avvio reversibile per le voci dell'utente; processi e servizi in sola lettura.
- Diagnostica (registro eventi in sola lettura), System Doctor, SFC/DISM solo su consenso.
- Backup con manifest e verifica; ripristino in una cartella vuota.
- Aggiornamenti tramite WinGet, un pacchetto alla volta.
- Sicurezza: stato antivirus e firewall, verifica della firma dei file.
- Utility: checksum, rinomina multipla con anteprima, file bloccati (Restart Manager), programmi installati con disinstallatore ufficiale, rete, privacy.
- Installer Inno Setup `PC_OPTIMIZER_PRO_TITAN_SETUP.exe` in italiano e inglese: niente avvio automatico, disinstallazione che conserva i dati utente.
- SBOM CycloneDX (`docs/sbom.cdx.json`), matrice di compatibilità, guida in italiano.
- Fondamenta: soluzione .NET 8, Safeguard X (policy dei percorsi, ambiti, piani con hash, conferma specifica, esecutore con limiti), quarantena con ripristino, registro di audit con catena di hash, scritture atomiche, governor delle risorse, regole di pulizia versionate.
- Test negativi della policy (percorsi pericolosi, symlink/junction, hardlink, TOCTOU, file bloccati, segnaposto cloud, rollback).

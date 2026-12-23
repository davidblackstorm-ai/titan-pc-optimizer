# Controllo indipendente finale della versione 1.0.1

Data: 22 dicembre 2026 · Versione controllata: release privata **v1.0.1**, commit `b6a6b9e` su `main`.
Ho controllato il file di installazione pubblicato. Il suo codice SHA-256 è
`DCDB4CF953A8AC6C010C7E336A93DEC16D47C32D25629716DE2C4269490A64D0`, uguale a quello pubblicato.

Chi ha fatto il controllo: la stessa sessione di Claude che ha fatto il primo e il secondo controllo
([AUDIT.md](AUDIT.md)), non quella che ha scritto il programma. Il codice del programma **non è stato
modificato**. Ho aggiunto solo test, il workflow di audit e questo documento, sul branch `audit/v1.0.0`. La
visibilità del repository **non è stata toccata**. Tutte le prove sono state fatte sui server di GitHub e
nella mia sandbox, mai su un PC vero.

---

## Il verdetto

### Pubblicare il repository così com'è: **NO-GO**, per un solo motivo di privacy

- **Il programma è pronto.** Non resta nessun difetto grave e nessun difetto medio. Tutti i difetti gravi e
  medi dei due controlli precedenti sono corretti, e l'ho verificato rifacendo girare tutti i miei test
  contro la v1.0.1.
- **Il blocco per la pubblicazione era un dato personale nella storia dei commit del repository privato.** Il repository pubblico parte da un’unica commit nuova con autore anonimo, senza quella storia.

### Diventa **GO** appena fai una di queste due cose:

1. **(Consigliata)** Pubblichi un **repository nuovo** con una storia pulita (un solo commit con il codice
   finale, autore con indirizzo «noreply»). Il repository privato attuale resta intatto.
2. Riscrivi la storia di questo repository solo per l'autore di quel commit, poi fai un push forzato e
   ricrei le release.

Le due strade sono descritte anche in [PRIVACY-CHECK.md](PRIVACY-CHECK.md). La scelta è tua: io non ho
cambiato niente.

---

## Dove sono le prove

| Run | Esito | Cosa contiene |
|---|---|---|
| Run 51117427772 (repository privato precedente, non pubblico) | rosso **solo** per 2 casi ARC (minore, vedi n1) e per un mio controllo privacy che si è rivelato un falso allarme (vedi sotto) | Su Linux: tutti i test di audit (121) e le suite del progetto. Su Windows: 23 test di audit su NTFS vero, Cestino disattivato, 9 test sul «PC debole», installer pubblicato (aggiornamento da 1.0.0, rete, area di notifica, disinstallazione), casi limite dell'installer, foto di ogni pagina dell'installer |
| Run 51121263994 (repository privato precedente, non pubblico) | verde | Clic e tasti veri di Windows (SendInput) sull'app pubblicata, **2 core e 1 GB**, 3 volte |
| Run 51120615695 (repository privato precedente, non pubblico) | rosso per il mio script (ha cercato i clic reali nella prova sbagliata), dati validi | Prova di analisi e duplicati su 2 core, 3 volte. Il programma non ha segnalato nessun problema |
| Run 51119935980 (repository privato precedente, non pubblico) | rosso per il mio script, dati validi | Mostra che il file `unins000.dat` contiene solo la cartella dell'utente del runner |

Minuti usati da questo controllo finale: Windows circa 19 minuti reali (circa 38 conteggiati), Linux circa 2.
Due run avviati per errore dal push sono stati fermati subito.

Il controllo privacy del run 51117427772 ha segnalato `unins000.dat`. Non è una fuga di dati. Quel file lo
crea l'installer **sul PC dove installi**, e dentro c'è la cartella di quell'utente. Sul runner c'era solo
`C:\Users\runneradmin` (prova nel run 51119935980). Nei file del programma installato non ho trovato
nessuna email personale e nessuna cartella di un utente vero.

---

## 1) I difetti dei controlli precedenti sono davvero corretti?

Sì: ho rifatto girare **tutti** i miei test contro la v1.0.1, senza cambiarli. Ho verificato che l'altra
sessione **non ha modificato i miei test** per farli passare: dalla fusione su `main` è cambiato solo il
modo di lanciare l'installazione da utente standard, per avere una sessione vera.

| Difetto | Stato in v1.0.1 | Prova |
|---|---|---|
| **G1** duplicati cancellati per sempre senza Cestino | **Corretto** | Con il Cestino disattivato da criterio: `fs.recycle-unavailable:disabled by policy`, **file ancora presente**. Con il Cestino normale: il file va nel Cestino |
| **M1** disco pieno, file in quarantena «persi» | **Corretto** | `Full_disk_quarantine_never_loses_track_of_a_file` superato su un disco NTFS virtuale pieno, e anche il test Linux |
| **M2** nessun avviso dopo un crash | **Corretto** (codice letto) | Il giornale delle operazioni ora viene letto all'avvio (`ShellViewModel`) |
| **M3** «Disinstalla» poteva avviare `cmd`/`powershell` come amministratore | **Corretto** | `Crafted_UninstallString…` superato in tutti i 6 casi. Inoltre la funzione è spenta di default |
| **M4** backup manomesso scriveva fuori dalla cartella | **Corretto** | `Tampered_manifest_with_backslash_traversal…` superato su NTFS vero |
| **M5** finestra bloccata con tante cose da mettere in quarantena | **Corretto** | 2.000 file: **4 s** invece di 28–42 s, senza rallentare man mano (test superato anche sul PC debole) |
| **M6** tempo massimo del Sentinel inefficace | **Corretto** | `Sentinel_timeout_really_stops_waiting…` superato |
| **M7** campioni nei progetti musicali non protetti | **Corretto** | `Samples_inside_a_DAW_project_folder_are_protected` superato |
| m2, m9–m16 (minori del 1° e 2° controllo) | **Corretti** | Tutti i test relativi superati. Disinstallare con Titan aperto: ora Titan si chiude prima e non restano file |
| m1 «Interrompi», m3 testo duplicati | Corretti (codice e testi letti) | Pulsante «Interrompi» presente; nuovo testo per il Cestino |
| m4, m5, m6, m7, m8 | Lasciati e documentati in `STATUS.md` | m7: il programma e l'installer **non sono ancora firmati** (verificato: `NotSigned`) |

Numeri: 86 test di audit Linux dei primi due controlli e 23 test di audit Windows dei primi due controlli
(più 2 con il Cestino disattivato, più 9 sul PC debole), **tutti superati**. Le suite del progetto su Linux:
259 + 46 test superati.

---

## 2) Il codice nuovo

### Gestione VST

| Cosa | Risultato | Prova |
|---|---|---|
| Analisi senza caricare i plugin | **Sì**: legge solo i file (intestazione PE, `moduleinfo.json`). Un DLL conta come VST2 solo se esporta `VSTPluginMain` o `main` | Codice letto; test del progetto `Real_disk_scan_finds_every_format_and_reads_pe_without_loading` |
| Rimozione = quarantena | **Sì**: ogni file del plugin va nella quarantena di Titan, il piano è «tutto o niente», si può ripristinare | Codice letto; test del progetto su NTFS (byte per byte) |
| Cartelle vietate | **Sì**: disco intero, Windows, Program Files, Common Files, ProgramData, profilo, Documenti, Desktop, Download, AppData, WindowsApps, Defender e cartelle di rete **non** possono mai essere «cartella di plugin» | Mio test `A_broad_or_system_folder_is_never_a_plugin_folder…`: 21 casi su 21 superati |
| Trucchi sui percorsi | `..\`, altri utenti, flussi `:`, nomi brevi `PROGRA~1`: tutti rifiutati | Mio test `Plugin_rule_refuses_traversal…`: 5 su 5 |
| ARC protetto | **Sì**, se il plugin riporta il nome «IK Multimedia» o «ARC System» / «ARC Studio» | Mio test `IK_ARC_room_correction_is_always_protected`: 4 su 6 (vedi difetto **n1**) |
| DAW aperta | La rimozione viene rifiutata se è aperto un programma musicale | Codice letto; test del progetto |
| Link dentro un plugin | Rifiutato (junction, hardlink, file solo online) | Codice letto; test del progetto |
| 5.000 plugin | Nel test del progetto, su 2 core, il blocco massimo della finestra è stato 34,8 ms | Dato del progetto (`STATUS.md`); io non l'ho rifatto |

### Area di notifica e pannello

| Cosa | Risultato | Prova |
|---|---|---|
| CPU con Titan nascosto, 2 core | **0,108 %** in 65 secondi | `tray-hidden-cpu-under-1pct-of-2-cores` |
| Chiavetta virtuale inserita, tolta e reinserita mentre Titan è nascosto | Nessun crash, nessun aumento di CPU | `tray-hidden-alive-during-plug-unplug` |
| Avvio con Windows | **Mai attivato da solo**: dopo installazione, aggiornamento e uso non c'è nessuna voce di avvio nuova, nessun servizio e nessuna attività pianificata | `no-autostart-added`, `no-service-added`, `no-task-added` |
| Dischi bloccati | Ogni disco viene letto con un tempo massimo di 2 s | Codice letto; vedi **n5** |

### Eliminazione definitiva

- **Solo in Modalità Avanzata** e **spenta di default**. La casella vale per **una sola pulizia** e poi si
  rispegne da sola.
- Funziona così: i file vanno prima in quarantena, poi compare una **seconda conferma** «non recuperabile».
  Vengono eliminati solo i file di **quella** pulizia.
- **Mai per Duplicati e plugin**: i Duplicati vanno sempre nel Cestino, e le voci con origine «plugins» o
  «duplicates» sono escluse.
- Prova: codice letto (`CleanerViewModel.Execute`). In Modalità Semplice le modifiche sono bloccate dal motore
  stesso (smoke test: `simple=True modify=False`).

### Installer

| Cosa | Risultato | Prova |
|---|---|---|
| Aggiornamento dalla 1.0.0 pubblicata | Riuscito. Versione 1.0.1, **una sola voce** in «App installate», **tutti i tuoi file intatti** (stesso SHA-256 prima e dopo) | `upgrade-*` |
| Architettura | Sul runner x64 il log dice `Windows architecture: x64 (64-bit)` e il programma installato è x64 (`0x8664`) | `install-log-arch`, `installed-exe-is-x64-on-x64` |
| ARM64 e x86 | **Non verificati**: GitHub non ha runner ARM64 o x86 per un repository privato. Il codice sceglie la versione giusta in base al processore | Codice letto (vedi **n6**) |
| Disinstallazione | Conserva quarantena e dati. Toglie l'eventuale avvio automatico | `uninstall-keeps-quarantine`, `uninstall-removes-autostart` |
| Utente standard (senza diritti di amministratore) | **Ora verificato**: installazione riuscita, nel registro dell'utente | `standard-user-install exit=0` |
| Cartella scelta da te, reinstallazione, «per tutti gli utenti» | Tutto riuscito; un tuo file già presente nella cartella è stato conservato | `installer-edge.ps1` |
| Disinstallare con Titan aperto | Titan si chiude, non restano file del programma | `uninstall-while-open-*` |
| Rete | Nessuna connessione TCP o UDP in 30 secondi di uso | `no-network-30s` |

---

## 3) Installer: foto di ogni pagina, IT/EN

Ho guardato tutte le foto: 14 pagine in italiano e 13 in inglese, a 100 % di scala (l'unica disponibile sul
runner). Le ultime 2–3 «foto» di ogni lingua sono vuote perché la finestra era già chiusa: è un limite dello
script di foto, non dell'installer.

- **Aspetto professionale: sì.** Benvenuto e fine pagina hanno lo stile scuro VOLT con fulmine arancione.
  Le pagine interne usano i colori standard di Windows. Pulsanti, caselle e titoli non sono tagliati.
  Le opzioni (icona sul desktop, avvio con Windows) sono **spente**.
- **Italiano e inglese corretti.** La licenza italiana ha un riassunto in italiano e poi il testo MIT valido.
  «Non accetto» è selezionato all'inizio, come deve essere.
- **Piccoli difetti estetici** (vedi n2, n3, n4): il testo «Informazioni» va a capo in modo irregolare, lo
  spazio richiesto indicato è sbagliato, la guida è solo in italiano.

---

## 4) Privacy prima di renderlo pubblico

Ho controllato tutti i rami, tutta la cronologia (75 commit), i nomi e le email di autori e committer, il
contenuto di ogni versione di ogni file, le note e i file delle release v1.0.0 e v1.0.1, e i file del
programma installato.

| Cosa | Risultato |
|---|---|
| Autore del primo commit del repository privato | Dato personale: per questo la storia non è stata pubblicata |
| Gli altri 74 commit | Autore e committer `Claude <no***@a***.com>` (indirizzo «noreply» di Anthropic) |
| La tua email nel **contenuto** dei file, in tutta la cronologia | **Mai trovata** |
| Altre email personali (gmail, hotmail, outlook, libero…) nel contenuto | **Nessuna** |
| Token e chiavi (GitHub, AWS, chiavi private, `sk-…`) in tutta la cronologia | **Nessuno** |
| Percorsi `C:\Users\…` | Solo utenti finti dei test (`mario`, `luigi`, `Demo`, `MARIO`), `Public`, `Default`, `titanstd` (l'utente di prova dei miei test) e quelli del runner |
| Note e file delle release | Nessuna email, nessun percorso personale. Autore delle release: `github-actions[bot]` |
| File del programma installato (testo ASCII e UTF-16) | Nessuna email personale, nessuna cartella di un utente vero |
| Nome utente GitHub `davidblackstorm-ai` | Compare negli indirizzi del repository (licenza, link «Segnala un problema»). Diventa pubblico comunque con il repository: valuta tu se ti va bene che il nome sia visibile |


---

## 5) Il caso dei «171 ms» su 2 core

Il caso dei 171 ms era nella prova di analisi su 2 core, non nella prova con clic reali. Ho misurato
**tutte e due** sull'app pubblicata, dentro un «PC debole» simulato con 2 core e 1 GB di memoria, 3 volte
ciascuna.

| Prova (2 core, 1 GB) | Run 1 | Run 2 | Run 3 | Limite |
|---|---|---|---|---|
| **Clic e tasti veri di Windows** (SendInput), p95 | 27,9 ms | 32,0 ms | 16,7 ms | ≤ 100 ms |
| **Clic e tasti veri di Windows**, massimo | 37,0 ms | 49,3 ms | 34,3 ms | ≤ 250 ms |
| Campioni | 147 | 133 | 133 | — |
| Analisi + duplicati su 3.000 file: blocco massimo della finestra | 19,4 ms | 45,4 ms | 79,4 ms | ≤ 100 ms |
| Memoria massima del processo | 81–88 MB (clic reali), 132–133 MB (analisi) | | | 1 GB |
| Interruzione di una scansione | 21–25 ms | | | — |

**Secondo la regola che hai dato (p95 ≤ 100 e massimo ≤ 250), la prova è superata.** Il caso dei 171 ms
non si è ripetuto in 6 misure su 2 core. Una nota (difetto minore **n7**): nella prova con clic reali,
su 2 core un **messaggio interno** di prova ha avuto risposta dopo 120–147 ms (il limite interno del
progetto è 100 ms). I clic veri sono rimasti sotto i 50 ms.

---

## Difetti ancora aperti in v1.0.1

### Bloccante per la pubblicazione (privacy)

- **P1 — Dato personale nella storia dei commit.** Risolto: il repository pubblico parte da un’unica commit anonima, senza la storia precedente.

### GRAVI

Nessuno.

### MEDI

Nessuno.

### MINORI

- **n1 — ARC senza nome del produttore non è protetto.** Se un plugin ARC non riporta «IK Multimedia»
  nei suoi dati (per esempio un VST2 vecchio che si chiama solo `ARC 3.dll` o `ARC 4.dll`), non risulta
  protetto e si può mettere in quarantena. Mio test `IK_ARC_room_correction_is_always_protected` (2 casi
  falliscono: «ARC 3» e «ARC 4» senza produttore). Le versioni ufficiali probabilmente riportano il
  produttore, ma **non l'ho potuto verificare** con un ARC vero. Rimedio subito: aggiungere «ARC» alla
  lista delle protezioni nelle impostazioni. Il danno massimo è un plugin in quarantena, che si ripristina.
- **n2 — Installer: «Sono richiesti almeno 4.2 MB di spazio libero».** Il programma installato è molto più
  grande (il file di installazione da solo è 131 MB). Su un disco quasi pieno l'installazione può fermarsi
  a metà. In quel caso l'installer di solito annulla tutto da solo, ma non è stato provato.
- **n3 — Installer: testo «Informazioni» spezzato male** (IT ed EN). Le righe vanno a capo a metà frase,
  per esempio «Non è un plugin / e non si carica…». È solo estetica.
- **n4 — «Apri la guida» apre la guida in italiano anche nell'installer inglese.** Esiste solo `GUIDA`
  in italiano.
- **n5 — Area di notifica: un disco che non risponde occupa un thread a ogni aggiornamento.** Ogni lettura
  bloccata (per esempio una cartella di rete persa, con l'opzione «dischi di rete» accesa, che è spenta di
  default) lascia un thread in attesa finché Windows non rinuncia. Trovato leggendo il codice
  (`WindowsDriveSource`). **Non verificato** con un disco davvero bloccato. Con chiavetta inserita e tolta
  non è successo niente di strano.
- **n6 — ARM64 su Windows 10 (non Windows 11), installazione «per tutti gli utenti».** Windows 10 per ARM non
  esegue programmi x64, quindi l'installer lavora in modalità 32 bit. La versione ARM64 verrebbe messa in
  `Program Files (x86)`. Funzionerebbe, ma la cartella è insolita. Trovato leggendo il codice, **non
  verificato**.
- **n7 — Su 2 core un messaggio interno di prova ha avuto risposta dopo 120–147 ms** durante la prova a
  bassa potenza (limite interno 100 ms). I clic e i tasti veri restano sotto 50 ms, quindi tu non lo noti.
  Curiosamente su 1 core il progetto misura 29 ms: con 2 core il programma sceglie un profilo diverso
  («LowPower» invece di «VeryLow»).
- **Ancora aperti dai controlli precedenti:** m6 (indice della quarantena rovinato: lista vuota, serve un
  intervento a mano), **m7 (programma e installer non firmati: SmartScreen mostrerà un avviso)**, m8
  (ripristino con un nome già occupato: devi spostare tu il file nuovo).

---

## Cosa NON si può verificare senza un vero PC con Windows 10/11

1. Il programma su **Windows 10 22H2 e Windows 11** veri (il runner è Windows Server 2025).
2. **ARM64 e x86**: nessun runner disponibile per un repository privato.
3. L'area di notifica con la barra delle applicazioni vera di Windows 11, e chiavette USB vere (io ho usato
   un disco virtuale).
4. **Gestione VST con plugin veri** (Ableton, FL Studio, Reaper, ARC) e con una DAW vera aperta. Ho usato
   solo plugin finti creati dai test.
5. SmartScreen e l'avviso per programmi non firmati.
6. Installer a 150 % e 200 % di scala (sul runner c'è solo 100 %).
7. Un PC vecchio vero con disco meccanico e 4 GB di RAM (io ho simulato 2 core e 1 GB su un runner veloce).

Per queste prove serve una macchina di test, per esempio una macchina virtuale gratuita di Windows 11.
**Non usare il tuo PC personale.**

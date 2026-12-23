# Guida — PC OPTIMIZER PRO · TITAN EDITION

*POWERED BY VOLT MACHYNE* — software gratuito per Windows 10 e 11 (PC x64, ARM64 e x86).
Nessuna pubblicità, nessun abbonamento, nessun account, nessuna telemetria.

## 1. Installazione

1. Scarica `PC_OPTIMIZER_PRO_TITAN_SETUP.exe` e il file `.sha256` che lo accompagna.
2. **Controlla l'impronta** (facoltativo ma consigliato): in PowerShell scrivi
   `Get-FileHash .\PC_OPTIMIZER_PRO_TITAN_SETUP.exe -Algorithm SHA256`
   e verifica che il risultato sia identico a quello del file `.sha256`.
3. Avvia l'installer. Il programma **non è firmato digitalmente**, quindi Windows SmartScreen
   può mostrare «Windows ha protetto il PC»: scegli «Ulteriori informazioni» → «Esegui comunque»
   solo se l'impronta corrisponde.
4. Segui le pagine: lingua → benvenuto → licenza MIT (con un riassunto in italiano) → note →
   cartella → opzioni → riepilogo → installazione → fine. Di norma l'installazione è **solo per il
   tuo utente** e non chiede i diritti di amministratore.
5. Nella pagina **Opzioni** tutto è **spento di default**: «Crea un'icona sul desktop» e «Avvia con
   Windows (nell'area di notifica)». Nessuna associazione di file viene creata.
6. Nell'ultima pagina puoi avviare l'app e aprire questa guida.

Un solo installer va bene per tutti i PC: riconosce da solo se il PC è x64, ARM64 o x86 e installa la
versione giusta. Non aggiunge altri programmi e non installa servizi.

## 2. Primo avvio: nulla cambia da solo

All'avvio TITAN **legge e basta**: analizza e spiega. Nulla cambia finché non premi un'azione,
controlli l'elenco e confermi. Ogni modifica passa da questi passi:

1. **Analisi** (sola lettura) → 2. **Anteprima** dell'elenco esatto → 3. **Rischio** indicato con
testo, icona e colore → 4. **Conferma specifica** (devi spuntare «Ho controllato l'elenco») →
5. esecuzione limitata → 6. verifica → 7. registro → 8. ripristino quando possibile.

TITAN **blocca tutte le modifiche**, e scrive il motivo in alto, quando non riesce a riconoscere le
cartelle di Windows (per esempio cartelle spostate su un'unità di rete non raggiungibile), quando è in
modalità provvisoria (dopo un errore grave, finché non lo chiudi e riapri) e quando non è sicuro delle
tue protezioni (impostazioni o esclusioni non leggibili, finché non si possono rileggere o non le confermi).

## 3. Le pagine

TITAN è un **programma Windows autonomo**: si apre dal menu Start (cartella «VOLT MACHYNE») come le altre
applicazioni. **Non è un plugin** e non si carica dentro la DAW.

| Pagina | Cosa fa | Modifica qualcosa? |
|---|---|---|
| Panoramica | CPU, RAM, disco, rete, sistema, tempo di accensione, batteria: valori misurati | No |
| Pulizia | File temporanei del tuo utente, crash dump, report errori, vecchi log dell'app | Sì, in **quarantena** (ripristinabile) |
| Prestazioni | Programmi all'avvio, processi, servizi | Solo l'avvio dei programmi del tuo utente, in modo reversibile |
| File e dischi | Cartelle e file più grandi, duplicati verificati con SHA-256 | Le copie scelte vanno nel **Cestino** |
| Diagnostica | System Doctor e registro eventi (sola lettura); SFC/DISM solo se li avvii tu | No (SFC/DISM sono strumenti di Windows) |
| Sicurezza | Stato di antivirus e firewall come lo riporta Windows; firma digitale di un file | No |
| Backup | Copia con elenco e impronte; verifica; ripristino in cartella vuota | Scrive solo nella cartella di destinazione scelta |
| Utility | Disinstallazione ufficiale, aggiornamenti WinGet uno per volta, checksum, rinomina con anteprima, file bloccati, rete, privacy | Solo su tua azione esplicita |
| Gestione VST *(sezione «Per produttori»)* | Trova i plugin VST3, VST2 e CLAP già installati: dove sono (percorso completo, «Copia percorso», «Apri cartella»), formato, produttore, versione, 32/64 bit, dimensione, data, copie doppie; esporta CSV/TXT/HTML | Solo con DAW chiusa: il plugin scelto va in **quarantena** (ripristinabile con «Ripristina dalla quarantena»); ARC è sempre protetto |
| Studio Mode *(sezione «Per produttori»)* | Pausa delle analisi con DAW aperta; protezione di progetti e plugin | No |
| Impostazioni | Tema, lingua, profilo di consumo, registro operazioni | Solo le impostazioni dell'app |

Premi **F1** per la guida della pagina e **Ctrl+F** per cercare una funzione.

Con la finestra stretta (sotto 1200 pixel) la barra laterale mostra solo le icone: passa il mouse
su un'icona per leggerne il nome. L'app si adatta da 960×600 fino al 4K e a ogni scala di Windows (100–200%).

### Funzioni sperimentali

Tre modifiche sono provate solo su Windows Server nei test automatici, non ancora su un PC con
Windows 10/11: **Svuota Cestino**, **disinstallatore ufficiale di un programma** e **aggiornamento con
WinGet**. Per prudenza sono **spente**, con il motivo scritto accanto. Puoi
attivarle in **Impostazioni → «Funzioni sperimentali»**; anche attive chiedono sempre conferma.

### Profilo di consumo

Al primo avvio l'app sceglie da sola il profilo in base al PC (lo spiega in Impostazioni):

| Profilo | Quando viene scelto | Cosa fa |
|---|---|---|
| Molto basso | 1 processore o meno di 2,5 GB di RAM | 1 lavoro alla volta, metriche ogni 5 secondi, al massimo il 10% della CPU |
| Basso consumo | 2 processori, oppure fino a circa 4,5 GB di RAM, oppure disco meccanico, oppure batteria | 1 lavoro alla volta, al massimo il 10% della CPU |
| Bilanciato | tutti gli altri PC | fino a 3 lavori, al massimo il 25% della CPU |
| Prestazioni | solo se lo scegli tu | fino a 8 lavori, al massimo il 50% della CPU |

Puoi cambiarlo quando vuoi in Impostazioni.

## Area di notifica (vicino all'orologio)

- La **X** della finestra nasconde TITAN nell'area di notifica (la prima volta un avviso lo spiega).
  In **Impostazioni** puoi scegliere che la X chiuda del tutto l'app.
- **Clic** sull'icona: un piccolo pannello con CPU (le ultime 60 letture), RAM, spazio dell'unità scelta
  (avviso sotto il 10%), attività del disco, rete, profilo, Studio Mode, ultima pulizia, quarantena e
  stato di Sicurezza di Windows. Il pulsante «Analisi pulizia» fa **solo l'anteprima** nella finestra
  principale: dall'area di notifica non si modifica mai nulla.
- **Doppio clic**: apre la finestra principale.
- **Tasto destro**: Apri TITAN, Studio Mode, Pausa analisi, Impostazioni, **Esci** (chiude davvero).
- Da nascosta l'app usa pochissimo: metriche ogni 10 secondi (ogni 2 con il pannello aperto).
- **Avvia con Windows** è spento di default; si attiva in Impostazioni (o nell'installer, se installi solo
  per te) e viene tolto dalla disinstallazione.

## 4. Cosa l'app non tocca mai

Windows, System32, WinSxS, avvio, ripristino, profili di altri utenti, cartelle cloud sincronizzate
(OneDrive, Dropbox, Google Drive, iCloud), database, cache attive e progetti audio. I plugin VST non vengono mai toccati da soli: solo quello che scegli tu
in Gestione VST, con la DAW chiusa e dopo la tua conferma, va in quarantena (e si può ripristinare).
Cestino, dati del browser (cache, cronologia, cookie, password) **non sono mai selezionati** in automatico.
Non esistono «RAM booster», pulitori del registro, overclock o disattivazione di protezioni.

**VOLT Guard** (scansione opzionale) è **disattivato**: non è stato possibile collaudarlo in modo
affidabile. Per la protezione usa Microsoft Defender.

## 5. Quarantena e ripristino

I file puliti vengono **spostati** in `%LOCALAPPDATA%\VoltMachyne\TitanEdition\Quarantine`.
Da **Pulizia → Ripristino** puoi rimetterli dov'erano. L'eliminazione definitiva dalla quarantena
è un'operazione separata, con un'ulteriore conferma.

**Per non riempire il disco:** i file in quarantena occupano ancora spazio. Quando ci sono file in quarantena
da più di 7 giorni, la Panoramica e la Pulizia lo dicono e propongono **«Libera lo spazio»**: con una conferma
quei file vengono eliminati definitivamente. TITAN non cancella mai nulla da solo.

Quando le modifiche non sono bloccate, nella Pulizia c'è la casella «Questa volta elimina definitivamente i file puliti».
È spenta ogni volta e vale per una sola pulizia: i file passano dalla quarantena e poi un'ultima conferma mostra
quanti sono, quanto spazio occupano e la scritta **«non recuperabile»**. Non vale mai per duplicati o plugin.
Il registro delle operazioni conserva gli ultimi 12 mesi.

## 6. Disinstallazione

Impostazioni di Windows → App → «PC OPTIMIZER PRO - TITAN EDITION» → Disinstalla. Se TITAN è aperto
(anche nascosto nell'area di notifica) viene chiuso prima.

La disinstallazione chiede **«Rimuovere anche i dati e la quarantena?»**: la risposta proposta è **No**
(consigliato), e i tuoi dati (impostazioni, registro, backup, quarantena) restano in
`%LOCALAPPDATA%\VoltMachyne\TitanEdition`. Scegli **Sì** solo se non ti servono più: i file in quarantena
non si potranno più ripristinare. La voce «Avvia con Windows» viene tolta.

Se TITAN era installato **per tutti gli utenti**, la disinstallazione non fa questa domanda e non tocca i
dati di nessuno: un messaggio spiega che ogni utente trova i suoi in `%LOCALAPPDATA%\VoltMachyne\TitanEdition`
e che un «Avvia con Windows» acceso da un utente si spegne da Gestione attività → App di avvio.

## 7. Modalità speciali (per assistenza)

- `PcOptimizerProTitan.exe --demo` mostra **dati dimostrativi** (sempre etichettati) senza leggere il PC.
- `PcOptimizerProTitan.exe --safe-mode` avvia in sola analisi.
- Se l'app si chiude in modo anomalo due volte di seguito, alla riapertura successiva parte in modalità provvisoria (sola analisi). La modalità provvisoria
  finisce quando chiudi TITAN normalmente (anche con «Esci» dall'area di notifica) e lo riapri.

## 8. Problemi e segnalazioni

Gli errori e le operazioni vengono scritti solo sul tuo PC, nel registro delle operazioni
(`%LOCALAPPDATA%\VoltMachyne\TitanEdition\Logs`, visibile anche in Impostazioni): l'app non invia nulla.
Dopo un errore imprevisto l'app continua in sola lettura. Puoi segnalare un problema con il pulsante
«Segnala un problema» in fondo alla pagina Impostazioni (apre la pagina «Issues» del progetto su GitHub),
allegando tu, se vuoi, il registro.

## 9. Licenza

PC OPTIMIZER PRO — TITAN EDITION è distribuito con licenza **MIT** (copyright VOLT MACHYNE): puoi usarlo,
copiarlo e modificarlo liberamente. È fornito «così com'è», senza garanzia. Il testo completo è nel file
`LICENSE`, che l'installer mostra anche nella pagina «Contratto di licenza».

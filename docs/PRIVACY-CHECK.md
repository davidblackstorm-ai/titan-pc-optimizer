# Controllo privacy del repository pubblico

Data del controllo: 23/12/2026, fatto prima della prima pubblicazione di questo repository.

Questo repository parte da **un’unica commit nuova**, con autore e committer anonimi
(«VOLT MACHYNE», indirizzo «noreply» di GitHub). La storia del repository privato precedente
**non è inclusa**: conteneva un dato personale nell’autore del primo commit, e non è stata pubblicata.

| Cosa ho controllato | Risultato |
|---|---|
| Segreti (chiavi, token, password) con **gitleaks** su tutti i file | Nessuno trovato («no leaks found») |
| Indirizzi email in tutti i file di testo | Solo indirizzi «noreply» |
| Nomi di persone e percorsi di un PC vero | Nessuno: nei test solo utenti finti (`mario`, `luigi`, `Demo`, `Niccolò`, `D`) e quelli del runner di GitHub |
| Immagini (icone, grafica dell’installer, schermate) | Nessun testo nascosto con nomi, email o percorsi |
| Nome utente GitHub `davidblackstorm-ai` | Compare solo negli indirizzi del repository (licenza, link «Segnala un problema»), come per ogni repository pubblico |
| Telemetria nell’app | Nessuna: l’app non invia nulla in rete. I log degli errori restano solo sul PC di chi la usa |

Collegamenti a run e release «del repository privato precedente» nei documenti di stato e di audit:
quei run e quelle release non sono pubblici. Le prove nuove sono i run di questo repository.

Il workflow `privacy-scan` (gitleaks e trufflehog) si può rilanciare da Actions in qualsiasi momento.

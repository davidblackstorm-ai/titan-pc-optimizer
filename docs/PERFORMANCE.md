# Prestazioni misurate (baseline)

Questi valori sono **misurati davvero** dallo smoke test della CI. Lo smoke test avvia l'app pubblicata (`--smoke-test`), apre tutte le pagine e registra tempi e memoria. Non sono benchmark inventati.

Ambiente: runner GitHub `windows-latest`, cioè Windows Server 2025 build 26100, 4 vCPU e 16 GB. Su un PC Windows 10/11 i numeri saranno diversi.

Run: run 50560585084 (repository privato precedente, non pubblico) (commit ae1b2ba, 20/12/2026).

| Misura | App con dati reali | App con dati dimostrativi | Limite controllato in CI |
|---|---|---|---|
| Avvio fino alla finestra pronta | 2384 ms | 371 ms | — |
| Lettura metriche (un aggiornamento al secondo) | 10,3 ms | 0,3 ms | ≤ 250 ms |
| Memoria (working set) | 177,4 MB | 137 MB | ≤ 400 MB |
| Memoria privata | 88 MB | 65,1 MB | — |
| Thread | 27 | 17 | — |

Tempo di apertura di ogni pagina, in ms, con dati reali (tra parentesi i dati dimostrativi):

| Panoramica | Pulizia | Prestazioni | File e dischi | Diagnostica | Sicurezza | Backup | Utility | Studio Mode | Impostazioni |
|---|---|---|---|---|---|---|---|---|---|
| 4 (3) | 159 (185) | 392 (133) | 45 (60) | 31 (20) | 102 (54) | 14 (11) | 1751 (85) | 31 (18) | 51 (35) |

La pagina Utility con dati reali è la più lenta perché legge l'elenco dei programmi installati dal registro. La lettura avviene in background e la finestra resta utilizzabile.

**4 GB di RAM**: con meno di 200 MB usati l'app rientra ampiamente. Il limite di 400 MB è controllato a ogni build: se lo supera, la CI fallisce.

I test di logica misurano anche il governor delle risorse: i worker sono limitati, c'è backpressure e i profili sono basso consumo, bilanciato e prestazioni. Vedi `tests/Titan.Core.Tests`.

## PC molto debole: 1 core e 1,5 GB di RAM

La CI avvia l'app pubblicata dentro un *Job Object* di Windows, che la limita a 1 core e a 1,5 GB. Poi la lascia
ferma, fa un'analisi della Pulizia e pulisce 2.000 file sintetici (`--lowend-probe`). Il runner è Windows Server 2025,
non un PC Windows 10/11.

Run: run 51104423273 (repository privato precedente, non pubblico) (22/12/2026).

| Misura | Valore misurato | Limite controllato in CI |
|---|---|---|
| Avvio fino alla finestra pronta | 718 ms | < 5 s |
| Memoria a riposo (working set / privata) | 136,3 MB / 58 MB | < 150 MB |
| File puliti | 2.000 su 2.000 (0 rimasti) | tutti |
| Profilo scelto da solo | «molto basso» (VeryLow) | VeryLow |
| **Veri clic e tasti di Windows** (finestra + pannello dell'area di notifica, 160 prove) | p95 26,8 ms, max 39 ms | p95 ≤ 100 ms, max ≤ 250 ms |
| **Risposta della finestra a un messaggio normale** (703 prove) | max 29,2 ms | < 100 ms |
| Attesa di un lavoro a priorità *Input* (solo informazione) | riposo 23,2 · analisi 78,3 · pulizia 207,2 ms; all'avvio 315,7 ms | — |

**Come si misura la reattività su 1 core, e perché.**
- I clic e i tasti veri vengono inviati da Windows con `SendInput`. Il clic cade su un punto libero e visibile della
  finestra, controllato con `WindowFromPoint` e scelto in modo che non sia un pulsante né un campo. Il tasto è F15, che
  nessuna funzione usa: il test non cambia niente.
- Il «messaggio normale» è un lavoro mandato alla finestra con la stessa priorità con cui arrivano clic e tasti.
- Il primo cane da guardia misurava invece lavori a priorità *Input*. WPF li rimanda apposta finché ci sono input da
  gestire. Nelle prove precedenti questi lavori aspettavano fino a 380–475 ms. Nello stesso momento il processore era
  quasi fermo, il thread della finestra era in attesa di messaggi e un messaggio normale riceveva risposta in 0,1 ms
  (run 51084600798, 51081916951). Per questo la misura a priorità *Input* resta nel report come informazione, mentre il
  limite si applica a messaggi normali e input reali. È una decisione del coordinatore del rilascio, presa con queste prove.
- Correzioni reali fatte durante queste prove:
  - niente compilazione a livelli (*tiered compilation*), che su 1 core ricompilava in background fino a 428 ms;
  - pagina Pulizia costruita in due passaggi;
  - thread della finestra un gradino sopra il normale sui PC con 1–2 core;
  - finestra adattata all'area visibile sugli schermi piccoli (prima usciva dallo schermo e finiva sotto la barra
    delle applicazioni).

## PC con 2 core e 1 GB (analisi dischi, duplicati, 5.000 plugin)

Stesso run 51104423273, sotto lo stesso tipo di limite (2 core, 1 GB). Il thread della finestra non si è mai fermato più di
**53,2 ms** (limite 100 ms): analisi e duplicati 53,2 ms, Gestione VST con 5.000 plugin 28,6 ms.
Prima della correzione la Gestione VST bloccava la finestra per 1,6 s (run 51101923722): ora righe, copie doppie ed elenchi
di marche e cartelle vengono preparati fuori dal thread della finestra.

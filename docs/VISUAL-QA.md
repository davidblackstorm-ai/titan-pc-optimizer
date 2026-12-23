# Controllo visivo (Visual QA)

Questo controllo cerca i **difetti gravi** dell'interfaccia: se ne trova anche uno solo, la CI diventa rossa e la release è bloccata.

## Cosa fa, a ogni push (runner Windows della CI, mai sul PC dell'utente)

Il test `tests/Titan.App.UiTests/VisualQaTests.cs`:

- apre **ogni pagina** in tema scuro e chiaro (italiano e inglese) e in alto contrasto (italiano);
- apre tutti i riquadri «Dettagli», **ogni menu a tendina** (ComboBox) e le finestre di **conferma** e di **messaggio**;
- fallisce se sullo schermo compare:
  - testo tecnico del framework, ad esempio `System.Windows.Controls.TextBlock`, `{Binding …}`, nomi di ViewModel o `[chiave.testo]`;
  - una chiave di traduzione non tradotta;
  - un pulsante senza etichetta;
  - testo con contrasto sotto WCAG AA: 4,5:1, oppure 3:1 per il testo grande. Il contrasto è misurato contro il colore che sta davvero dietro al testo;
  - un menu a tendina senza il suo riquadro a tema;
  - il pannello destro che resta caricato dopo la chiusura.
- salva in `artifacts/visual-qa/` una **foto PNG** di ogni pagina, dei primi menu aperti di ogni pagina e di ogni finestra, più il file `index.html`. È il **foglio dei provini**: tutte le foto in una pagina, divise per tema e lingua.
- salva in `artifacts/ui/visual-qa-<tema>-<lingua>.json` il numero di difetti trovati e l'elenco delle foto.

Gli artifact si scaricano dalla pagina della run CI su GitHub (`windows-results`, conservati 7 giorni).

## Controlli che non usano il runner Windows (CI Linux, `ci/check-theme.py`)

- Contrasto WCAG di **ogni coppia di colori** testo/sfondo dei due temi. È stato misurato su `Testo`, `Testo secondario`, `Testo disattivato`, `Arancione`, `Sicuro`, `Attenzione` e `Pericolo`, su finestra, scheda, pannello, riquadro sotto il mouse e menu. Vale anche per l'anello di messa a fuoco (≥ 3:1).
- **Nessun colore scritto a mano** fuori da `Themes/Dark.xaml` e `Themes/Light.xaml`: tutto usa i token del tema (`DynamicResource`), così il cambio di tema è immediato e non resta testo bianco su fondo chiaro.

## Leggibilità: requisito per la pubblicazione (release gate)

Ogni testo deve essere ben scritto e comodo da leggere. La CI blocca la pubblicazione se una di queste regole non è rispettata:

| Regola | Valore | Dove si controlla |
|---|---|---|
| Carattere | Segoe UI Variable (riserva Segoe UI) | `Themes/Controls.xaml` |
| Dimensioni minime al 100 % | testo 14 px, secondario 13 px, **mai sotto 12 px**; titoli dei riquadri 15 semibold, titoli di pagina 28, barra laterale 14 | test UI `TextAudit` (ogni pagina, IT/EN) |
| Contrasto | mai sotto 4,5:1 (3:1 solo per testo grande); grigio secondario #BCC2CB su scuro, #474C53 su chiaro | `VisualQaTests`, `ci/check-theme.py` |
| Arancione su scuro | solo etichette da 12 px semibold in su | `TextAudit` |
| Testo tagliato, con «…» o fuori dal riquadro | vietato, in IT e EN, a 100/125/150/175/200 % e da 960×600 a 4K | `RenderTests`, `TrayUiTests`, `TextAudit` |
| Nitidezza | Display + ClearType al 100 %, Ideal sopra il 100 % (segue il monitor), arrotondamento ai pixel | `Controls/CrispText.cs` |
| Interlinea e lunghezza delle righe | 1,4; paragrafi di spiegazione al massimo ~90 caratteri | stili `Text.Body`, `Text.Para` |
| Ortografia | Hunspell it_IT e en_US su tutti i testi e le regole di pulizia; apostrofo ’; accenti (perché, più); niente doppi spazi; un solo termine per concetto («Copie identiche», «quarantena») | `ci/spellcheck.py` (CI Linux) |

I numeri dell'ultima verifica sono in `docs/screens/readability_dark.json` e `readability_light.json`, insieme alle schermate a 1280×720, 125 % e 150 %.

## Difetti trovati e corretti (22/12/2026)

| # | Difetto | Causa | Correzione |
|---|---|---|---|
| 1 | Nelle caselle di spunta compariva la scritta «System.Windows.Controls.TextBlock» (Impostazioni, finestra di conferma e altre 9 caselle) | lo stile delle caselle trasformava in testo qualsiasi contenuto | modello nuovo che mostra testo **o** elementi |
| 2 | Menu «Tema» (e ogni menu a tendina) con il modello standard di Windows: sfondo bianco, testo grigio chiaro, evidenziazione blu, riquadro storto | ComboBox non ridisegnata | ComboBox, voci, riquadro e freccia ridisegnati con i token |
| 3 | Messaggi con la finestra standard di Windows | `MessageBox` di sistema | finestra a tema `InfoWindow` |
| 4 | Barre di scorrimento, suggerimenti, menu del tasto destro e «Dettagli» con l'aspetto di Windows | nessun modello | tutti ridisegnati in entrambi i temi |
| 5 | Testo del pannello destro che restava visibile dopo la chiusura | il contenuto restava caricato | alla chiusura il contenuto viene scaricato |
| 6 | Crash della finestra (stack overflow) in un test UI | un riquadro conteneva sé stesso | corretto; ora un errore della finestra fa fallire il test con la causa vera |

Il conteggio aggiornato dei difetti di ogni run sta nei file `visual-qa-*.json` degli artifact. Le foto vanno ancora riviste a occhio: è un compito del coordinatore e viene fatto sugli artifact.

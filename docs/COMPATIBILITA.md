# Matrice di compatibilità

Legenda: **Verificato** = provato automaticamente in CI · **Non verificato** = previsto ma non provato
su quella versione · **Non supportato**.

I test automatici girano su **Windows Server** (runner GitHub `windows-latest`, build 26100). Windows Server
**non è** Windows 10/11 client: i risultati sono tenuti separati e alcune funzioni lì non sono disponibili.

| Sistema | Avvio app | Lettura metriche | Pulizia (quarantena/ripristino su disco reale) | Sicurezza (Centro sicurezza) | Installer | Stato |
|---|---|---|---|---|---|---|
| Windows Server 2025 (runner CI, build 26100) | Verificato | Verificato | Verificato | Non disponibile su Server (mostrato come «non disponibile») | Verificato (installa, aggiorna, disinstalla) | **Verificato in CI** |
| Windows 11 23H2 / 24H2 (x64) | Non verificato | Non verificato | Non verificato | Non verificato | Non verificato | Previsto, stessa base 26100/22631 |
| Windows 10 22H2 (x64) | Non verificato | Non verificato | Non verificato | Non verificato | Non verificato | Previsto (minimo: build 17763) |
| Windows 11 ARM64 (Snapdragon ecc.) | Non verificato | Non verificato | Non verificato | Non verificato | Incluso nello stesso setup | Versione ARM64 nativa compilata e inclusa; non eseguita su un PC ARM (il runner ARM di GitHub è gratuito solo per i repository pubblici) |
| Windows 10/11 a 32 bit (x86) | Non verificato | Non verificato | Non verificato | Non verificato | Incluso nello stesso setup | Versione x86 compilata e avviata in CI su Windows Server x64 (WOW64); un Windows a 32 bit vero non è disponibile |
| Windows 7 / 8.1 | — | — | — | — | — | Non supportato |

## Interfaccia (verificata in CI con dati dimostrativi)

| Risoluzione fisica | Scala DPI | Area logica | Temi | Lingue | Esito |
|---|---|---|---|---|---|
| 1366×768 | 100% | 1366×720 | scuro, chiaro, contrasto elevato | IT, EN | Verificato |
| 1366×768 | 125% | 1092×576 | scuro | IT, EN | Verificato |
| 1366×768 | 150% | 910×480 | scuro, chiaro | IT, EN | Verificato |
| 1920×1080 | 100% | 1920×1032 | scuro, chiaro | IT | Verificato |
| 1920×1080 | 125% | 1536×825 | scuro | IT | Verificato |
| 1920×1080 | 150% | 1280×688 | scuro | IT | Verificato |
| 2560×1440 | 200% | 1280×696 | scuro | IT | Verificato |

Per ogni combinazione, ogni pagina viene controllata: nessun testo tagliato o fuori dalla finestra, ogni
pulsante e campo ha un nome leggibile dallo screen reader ed è raggiungibile con la tastiera, nessuna
traduzione mancante. Il DPI è simulato riducendo l'area logica (come fa Windows); un monitor fisico ad alto
DPI non è disponibile sul runner.

## Requisiti

- Windows 10 1809 (build 17763) o successivo. Un solo installer per x64, ARM64 e x86: sceglie da solo la versione giusta per il PC.
- Processore: nessuna istruzione speciale richiesta (niente AVX obbligatorio): il codice usa solo le istruzioni di base, e .NET sceglie a runtime quelle disponibili.
- 4 GB di RAM: memoria misurata sul runner circa 170 MB all'avvio con dati reali.
- Circa 200 MB di spazio su disco (il runtime .NET 8 è incluso: non serve installarlo).
- Nessuna connessione Internet necessaria. Solo «Aggiornamenti (WinGet)» usa Internet, e solo se lo avvii tu. La pagina Utility manda un «ping» al router di casa (rete locale, non Internet, nessun dato tuo) per mostrare lo stato della rete.

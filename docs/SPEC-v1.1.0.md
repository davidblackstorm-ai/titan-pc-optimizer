# TITAN v1.1.0 — specifica (ricerca concorrenti + nuovo design)

> Testo ricevuto dalla sessione coordinatrice il 22/12/2026, salvato com'è (in inglese) come riferimento di lavoro.
> Ordine: P1 Fondamenta (01–10) → P1 Moduli (11–25) → P2 se resta tempo. Un commit per voce, con test.
> I test girano solo sui runner CI. Nessuna release finché P1 non è completo, l'audit finale non passa e il coordinatore non dà il via.
> Avanzamento per voce in `docs/PROGRESS.json`.

## Licenze

Implement from these descriptions only. Never copy code, strings, icons or layouts from competitors (BleachBit, dupeGuru,
FreeFileSync and WinDirStat are GPL and incompatible). WPF-UI (MIT) is allowed as a NuGet dependency; ship its LICENSE in
THIRD-PARTY-NOTICES.txt.

## Design

VOLT MACHYNE graphite + orange, Fluent 2 via WPF-UI on .NET 8; Mica background on Win11, Acrylic only for flyouts/menus.

- **Dark theme:** window #141517, card #1C1E21, hover/panel #25282C, border #33373D, text #F2F3F5, secondary #A9AFB8,
  disabled #6E747C plus a written reason, accent #FF7A1A, text on orange #141517, success/warn/error #3DD68C/#FFC53D/#FF5C5C,
  always with an icon and a word.
- **Light theme:** background #F5F6F8, card #FFFFFF with border #E1E4E8, text #16181B/#565C64, orange fills #E5650A (white text
  only if it reaches 4.5:1), orange text/links #B34A00, states #13804F/#9A6700/#C62828.
- **Typography:** Segoe UI Variable (Segoe UI on Win10). Page title 28 semibold, section 20, body 14, caption 12, big numbers 40
  semibold with tabular digits. Corners 8 px for cards and 4 px for buttons; 4-px spacing grid; shadows only on floating elements.
- **Buttons:** Primary (orange, one per screen), Secondary (outline), Subtle. Minimum height 32 px (40 px in Simple Mode); hit area
  ≥40×40. States: hover +6%, pressed −6% and scale 0.98, focus ring 2 px orange, disabled with a reason.
- **Home «Ciao! Cosa vuoi fare?»:** a big «Analizza il PC» card («Un controllo completo e sicuro, circa 1 minuto. Non cambia niente
  finché non decidi tu.» with the [Analizza ora] button), 6 tiles (Libera spazio, Programmi all'avvio, Gestione VST, Disinstalla,
  Aggiorna app, Backup), a drives strip with bars, and the last-check status. Flow: Analyze (phases listed, each ✓ with its result as
  it arrives) → Results cards (title, amount, why it matters, Safe/Review badge, Details → list with actions; Safe cards pre-checked,
  Review cards unchecked) → Fix summary («Stai per spostare in quarantena N file (X GB). Puoi annullare.») → result with a visible
  Undo. Simple Mode = home + guided flow + 6 actions; Advanced = sidebar with all modules.
- **Motion:** page change = fade + 12 px slide, 167–250 ms with deceleration. Side panel slides in over 250 ms and closes in 120 ms,
  and its content is UNLOADED after closing (no leftover text). Scan = orange progress ring with the real %, the current phase,
  counters going up and a slow pulse on the active card, max 30 fps. Scan end = a check mark drawing itself plus a number pop, 300 ms.
  List rows cascade in for the first 10 only, 83 ms each. Hover 83 ms. Treemap zoom 250 ms.
- **Adaptive MotionLevel:** Full (Render Tier 2, ≥8 GB, ≥4 cores, on AC: all effects and Mica) / Reduced (Tier 1, 4–8 GB, or battery
  saver: short fades only, no Mica, charts at 10 fps) / Off (Tier 0, ClientAreaAnimation off, RDP session, or the user's choice:
  static progress). Pause when minimized. Settings: Automatico / Pieno / Ridotto / Spento.
- **Text:** short sentences and action verbs («Libera 2,3 GB»). No jargon in Simple Mode. Every risky button says what happens and
  whether it can be undone. Errors say what happened and what to do.

## Backlog — P1 (Fondamenta)

- **01** ItemActions + context menu on EVERY list (Cleanup, Duplicates, Big files, Analyzer, VST, Startup, Uninstaller, Processes,
  Quarantine): Open, Open containing folder (explorer /select), Copy path, Copy name, Properties (SHObjectProperties), Move to
  quarantine, Exclude always, plus module extras. Opens with right-click, Shift+F10 or the Menu key; inapplicable actions are
  disabled with a tooltip reason.
- **02** Multi-select: checkbox column, select all/none/invert, a live counter «N elementi · X GB» and a contextual command bar. 100k
  virtualized rows with >30 fps scrolling.
- **03** Sort on every column (numeric size), instant filter (150 ms debounce, name and path), filter chips (type, min size, age);
  column widths and order saved per list.
- **04** Central ExclusionService (paths, globs, extensions), used by all scanners, editable in Settings, with «Exclude always» in the
  menu. Unit tests for case-insensitive Windows paths.
- **05** Single Safeguard protected list: %WINDIR%, Program Files roots, ProgramData\Microsoft, boot/pagefile/hiberfil, WinSxS, DAW
  install folders, IK Multimedia ARC (paths, service, plugins), audio drivers. Every move/delete/disable calls Safeguard.Check, and
  blocked items show a lock icon and the reason. Fuzz test: 10k system paths, 0 allowed.
- **06** Append-only action log plus a «Cronologia» page with Undo (quarantine restore, re-enable startup, rename undo, Studio Mode
  revert). Restore is hash-verified; conflicts offer Keep both / Replace / Skip.
- **07** Every disabled primary button shows a DisabledReason inline. Every list has an empty state and an error state with Retry.
- **08** Theme tokens only (DynamicResource). A CI check forbids hard-coded brushes. A contrast test runs on every text/background
  pair in both themes (fail <4.5:1 for text, <3:1 for large text, icons and borders). Fix the leftover white text in the right panel
  and the theme-picker labels. Follow the Windows theme by default; High Contrast → SystemColors.
- **09** MotionManager as above; all durations come from tokens (83/167/250) and are zeroed when Off.
- **10** Home + guided Analyze → Results → Fix as above, with real % and cancel.

## Backlog — P1 (Moduli)

- **11** Cleanup category tree with a description, safety badge, size and count each; a details list with actions; browsers = cache
  only (never passwords, history or cookies by default), skipped if the browser is running; skip files newer than 1 day and files in
  use; final report of skipped items with the reason.
- **12** Disk analyzer: squarified treemap (DrawingVisual) coloured by type group, synced with a folder tree with % bars, a «Per tipo»
  tab and a «100 file più grandi» tab; special folders annotated «Non toccare»; background scan with cancel and UI updates every
  250 ms.
- **13** Duplicates: size → 64 KB partial hash → full hash, with per-phase progress; groups with a «tieni» marker; auto-select rules
  (oldest/newest/shortest path/in folder X); reference folders are never selected; at least one file per group can NEVER be
  selected; actions quarantine / move / open folder.
- **14** Startup: Run keys (HKCU/HKLM plus WOW6432), Startup folders and logon tasks (disable), services read-only. Columns: name,
  publisher, signature (WinVerifyTrust), impact, location, path. Disabling uses the native StartupApproved / task-disable mechanism
  and is restored exactly. Never delete.
- **15** VST: columns vendor/format/bitness/version/size/path/date; group by vendor or format; Park (move to a vault with a
  manifest) / Restore to the exact place; quarantine uninstall; detect the same plugin in several formats and suggest only, never act
  automatically; detect duplicates and overlapping scan folders; everything blocked while a DAW runs («Chiudi <DAW> prima»); ARC/IK
  locked with an explanation.
- **16** Uninstaller: optional restore point first (handle the 24 h limit), columns publisher/size/date/version, open install folder,
  modify/repair if ModifyPath exists, official uninstaller only; protected entries (ARC, audio drivers, VC++ runtimes, .NET, DAWs)
  locked, with a double confirmation.
- **17** Quarantine manager: columns name, original path, size, date, module, reason; single and multi restore with conflict handling;
  same-volume store per drive; purge only with a double confirmation; never auto-purge by default.
- **18** WinGet: multi-select update, Ignore / Skip version, sequential install with progress, exit codes explained in Italian,
  critical packages ignored by default (audio drivers, ARC, running DAWs).
- **19** Diagnostics timeline, last 30 days: app crashes, BSODs (1001), disk errors, unexpected shutdowns (41/6008), grouped, with
  «cosa fare» and a link to perfmon /rel.
- **20** SFC/DISM wizard: ScanHealth → RestoreHealth if needed → sfc; real progress parsed from the output, saved log, a «keep the PC
  powered» notice, plain-language result.
- **21** Bulk rename with live preview, conflict detection and undo; file-lock finder via the Restart Manager API (RmGetList), with
  end process only after confirmation and never for system processes.
- **22** SMART/NVMe health in the Overview (MSFT_PhysicalDisk, reliability counters): Good/Warning/Critical, temperature and hours.
  Read-only.
- **23** Read-only security dashboard: Defender and signature age, firewall, SAC, BitLocker, pending updates, each with an «Apri
  impostazione» deep link. TITAN never changes security settings.
- **24** Studio Mode: snapshot before any change, per-item toggles (power plan, notifications, USB selective suspend), one-click
  Revert; never touch audio devices, drivers or ARC.
- **25** Self-throttling: scan parallelism of cores/2 (minimum 1), background IO priority, reduced fps on weak PCs.

## Backlog — P2

26 export CSV/HTML for every list plus a report; 27 scheduled safe cleanup (quarantine only); 28 tray low-disk warning and a toast
when scans finish; 29 startup diff «new since last check»; 30 leftover folder scan after uninstall (quarantine only, no registry);
31 uninstall queue plus a Store apps tab; 32 empty folders / broken shortcuts; 33 NTFS MFT fast scan and a sunburst view;
34 incremental and scheduled backup; 35 DPC latency check before/after Studio Mode; 36 broken-plugin detection and inventory export;
37 WinGet app-list export/import; 38 process tree; 39 privacy page with links only; 40 first-run onboarding (3 screens) and
shortcuts; 41 battery report; 42 opt-in quarantine expiry.

## Rifiutati (mai da implementare)

Registry cleaner, RAM booster, driver updater, auto-sleep of apps/services, disabling services, registry privacy tweaks, forced
uninstall with a registry sweep, secure wipe, own defragmenter, fake health score, silent cleaning, file uploads, kernel drivers.

## Test

Unit tests for every service; CI integration tests with fake temp files, duplicates and fake VST folders (including ARC-like paths),
proving nothing outside the allowed set is touched and every action is undoable; UI tests for contrast per theme, Motion Off, 100k
rows, keyboard navigation and High Contrast; a CI screenshot matrix of every page × light/dark × Simple/Advanced, reviewed by the
coordinator.

## Note di sicurezza aggiunte in implementazione

- Le regole di Safeguard X (master prompt) restano sopra questa specifica: dove una voce chiede di più (es. «end process» al punto 21,
  «Park» al punto 15), vale sempre anteprima → conferma specifica → esecuzione limitata → verifica → registro → ripristino.
- «Mai cancellare per età»: la regola «salta i file più nuovi di 1 giorno» (11) è un'esclusione prudente, non un criterio di
  cancellazione.

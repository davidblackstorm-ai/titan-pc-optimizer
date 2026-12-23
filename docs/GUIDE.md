# Guide — PC OPTIMIZER PRO · TITAN EDITION

*POWERED BY VOLT MACHYNE* — free software for Windows 10 and 11 (x64, ARM64 and x86 PCs).
No ads, no subscription, no account, no telemetry.

## 1. Installation

1. Download `PC_OPTIMIZER_PRO_TITAN_SETUP.exe` and the `.sha256` file that comes with it.
2. **Check the fingerprint** (optional but recommended): in PowerShell type
   `Get-FileHash .\PC_OPTIMIZER_PRO_TITAN_SETUP.exe -Algorithm SHA256`
   and make sure the result is identical to the one in the `.sha256` file.
3. Start the installer. The program is **not digitally signed**, so Windows SmartScreen may show
   "Windows protected your PC": choose "More info" → "Run anyway" only if the fingerprint matches.
4. Follow the pages: language → welcome → MIT licence → notes → folder → options → summary →
   installation → finish. Normally the installation is **for your user only** and does not ask for
   administrator rights.
5. On the **Options** page everything is **off by default**: "Create a desktop icon" and "Start with
   Windows (in the notification area)". No file associations are created.
6. On the last page you can start the app and open this guide.

One installer fits every PC: it detects whether the PC is x64, ARM64 or x86 and installs the right build.
It adds no other programs and installs no services.

## 2. First start: nothing changes on its own

On start TITAN **only reads**: it analyses and explains. Nothing changes until you press an action,
check the list and confirm. Every change goes through these steps:

1. **Analysis** (read only) → 2. **Preview** of the exact list → 3. **Risk** shown with text, icon and
colour → 4. **Specific confirmation** (you tick "I have checked the list") → 5. limited execution →
6. verification → 7. log → 8. restore where possible.

TITAN **blocks all changes**, and writes the reason at the top, when it cannot recognise the Windows
folders (for example folders moved to a network drive that cannot be reached), when it is in safe mode
(after a serious error, until you close and reopen it) and when it is not sure of your protections
(settings or exclusions that could not be read, until they can be read again or you confirm them).

## 3. The pages

TITAN is a **standalone Windows program**: you open it from the Start menu ("VOLT MACHYNE" folder) like
any other application. **It is not a plugin** and it does not load inside your DAW.

| Page | What it does | Does it change anything? |
|---|---|---|
| Overview | CPU, RAM, disk, network, system, uptime, battery: measured values | No |
| Cleaning | Your user's temporary files, crash dumps, error reports, old app logs | Yes, into the **quarantine** (restorable) |
| Performance | Startup programs, processes, services | Only your user's startup programs, reversibly |
| Files and disks | Largest folders and files, duplicates verified with SHA-256 | The chosen copies go to the **Recycle Bin** |
| Diagnostics | System Doctor and event log (read only); SFC/DISM only if you start them | No (SFC/DISM are Windows tools) |
| Security | Antivirus and firewall status as Windows reports it; digital signature of a file | No |
| Backup | Copy with a list and fingerprints; verification; restore into an empty folder | Writes only into the destination folder you choose |
| Utilities | Official uninstaller, WinGet updates one at a time, checksum, rename with preview, locked files, network, privacy | Only on your explicit action |
| VST Manager *("For producers" section)* | Finds the VST3, VST2 and CLAP plugins already installed: where they are (full path, "Copy path", "Open folder"), format, vendor, version, 32/64-bit, size, date, duplicate copies; exports CSV/TXT/HTML | Only with the DAW closed: the chosen plugin goes into the **quarantine** (restorable with "Restore from quarantine"); ARC is always protected |
| Studio Mode *("For producers" section)* | Pauses analyses while a DAW is open; protects projects and plugins | No |
| Settings | Theme, language, power profile, operation log | Only the app's own settings |

Press **F1** for the help of the page and **Ctrl+F** to search for a feature.

With a narrow window (below 1200 pixels) the sidebar shows only icons: hover an icon to read its name.
The app adapts from 960×600 up to 4K and to every Windows scale (100–200%).

### Experimental features

Three changes are tested only on Windows Server in the automatic tests, not yet on a Windows 10/11 PC:
**Empty Recycle Bin**, **a program's official uninstaller** and **update with WinGet**. To be careful they
are **off**, with the reason written next to them. You can turn them on in
**Settings → "Experimental features"**; even when on, they always ask for confirmation.

### Power profile

On first start the app picks the profile by itself, based on the PC (Settings explains why):

| Profile | When it is chosen | What it does |
|---|---|---|
| Very low | 1 processor or less than 2.5 GB of RAM | 1 job at a time, metrics every 5 seconds, at most 10% of the CPU |
| Low power | 2 processors, or up to about 4.5 GB of RAM, or a hard disk, or battery | 1 job at a time, at most 10% of the CPU |
| Balanced | every other PC | up to 3 jobs, at most 25% of the CPU |
| Performance | only if you choose it | up to 8 jobs, at most 50% of the CPU |

You can change it at any time in Settings.

## Notification area (next to the clock)

- The window's **X** hides TITAN in the notification area (the first time a notice explains it).
  In **Settings** you can make the X close the app completely.
- **Click** the icon: a small panel with CPU (the last 60 readings), RAM, free space of the chosen drive
  (warning below 10%), disk activity, network, profile, Studio Mode, last cleanup, quarantine and
  Windows Security status. The "Cleaning analysis" button only makes the **preview** in the main window:
  nothing is ever changed from the notification area.
- **Double click**: opens the main window.
- **Right click**: Open TITAN, Studio Mode, Pause analysis, Settings, **Exit** (really closes it).
- While hidden the app uses very little: metrics every 10 seconds (every 2 with the panel open).
- **Start with Windows** is off by default; you turn it on in Settings (or in the installer, when you
  install for yourself only), and the uninstaller removes it.

## 4. What the app never touches

Windows, System32, WinSxS, boot, recovery, other users' profiles, synced cloud folders (OneDrive, Dropbox,
Google Drive, iCloud), databases, active caches and audio projects. VST plugins are never touched on their own: only the one you choose
in VST Manager, with the DAW closed and after your confirmation, goes to quarantine (and can be restored).
The Recycle Bin and browser data (cache, history, cookies, passwords) are **never selected** automatically.
There are no "RAM boosters", registry cleaners, overclocking or disabling of protections.

**VOLT Guard** (optional scan) is **disabled**: it could not be tested reliably. For protection use
Microsoft Defender.

## 5. Quarantine and restore

Cleaned files are **moved** to `%LOCALAPPDATA%\VoltMachyne\TitanEdition\Quarantine`.
From **Cleaning → Restore** you can put them back where they were. Deleting from the quarantine for good
is a separate operation, with one more confirmation.

**So the disk does not fill up:** files in the quarantine still take space. When files have been in the
quarantine for more than 7 days, Overview and Cleaning say so and offer **"Free the space"**: after a
confirmation those files are deleted for good. TITAN never deletes anything by itself.

When changes are not blocked, Cleaning has the box "This time, delete the cleaned files for good". It is off
every time and applies to one cleanup only: the files pass through the quarantine, then a last
confirmation shows how many there are, how much space they take and the words **"not recoverable"**.
It never applies to duplicates or plugins. The operation log keeps the last 12 months.

## 6. Uninstall

Windows Settings → Apps → "PC OPTIMIZER PRO - TITAN EDITION" → Uninstall. If TITAN is open (also hidden
in the notification area) it is closed first.

The uninstaller asks **"Also remove the data and the quarantine?"**: the suggested answer is **No**
(recommended), and your data (settings, log, backups, quarantine) stays in
`%LOCALAPPDATA%\VoltMachyne\TitanEdition`. Choose **Yes** only if you no longer need it: quarantined files
could no longer be restored. The "Start with Windows" entry is removed.

If TITAN was installed **for all users**, the uninstaller does not ask this and touches nobody's data: a
message explains that each user finds theirs in `%LOCALAPPDATA%\VoltMachyne\TitanEdition` and that a "Start
with Windows" a user turned on is switched off in Task Manager → Startup apps.

## 7. Special modes (for support)

- `PcOptimizerProTitan.exe --demo` shows **demo data** (always labelled) without reading the PC.
- `PcOptimizerProTitan.exe --safe-mode` starts in analysis-only mode.
- If the app closes abnormally twice in a row, the next start is in safe mode (analysis only). Safe mode ends when you close TITAN normally (also with
  "Exit" in the notification area) and open it again.

## 8. Problems and reports

Errors and operations are written only on your PC, in the operation log
(`%LOCALAPPDATA%\VoltMachyne\TitanEdition\Logs`, also visible in Settings): the app sends nothing.
After an unexpected error the app continues in read-only mode. You can report a problem with the
"Report a problem" button at the bottom of the Settings page (it opens the project's "Issues" page on GitHub),
attaching the log yourself if you want.

## 9. Licence

PC OPTIMIZER PRO — TITAN EDITION is released under the **MIT** licence (copyright VOLT MACHYNE): you may
use, copy and change it freely. It is provided "as is", without warranty. The full text is in the
`LICENSE` file, which the installer also shows on the "License Agreement" page.

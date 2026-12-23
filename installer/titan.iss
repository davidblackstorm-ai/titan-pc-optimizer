; PC OPTIMIZER PRO — TITAN EDITION · POWERED BY VOLT MACHYNE
; Free installer: no bundled software, no services, no telemetry, no file associations. "Start with Windows" is
; an option that is OFF by default. One setup for x64, ARM64 and x86: it installs the build for this PC.
; Unsigned build: Windows SmartScreen may warn; the SHA-256 is published with each release.
#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\out\publish"
#endif
#ifndef SourceArm64
  #define SourceArm64 "..\out\publish-arm64"
#endif
#ifndef SourceX86
  #define SourceX86 "..\out\publish-x86"
#endif
#ifndef OutputDir
  #define OutputDir "..\out\installer"
#endif
#ifndef GuideHtml
  #define GuideHtml "..\out\GUIDA.html"
#endif
#ifndef GuideHtmlEn
  #define GuideHtmlEn "..\out\GUIDE.html"
#endif
; Installed size of each build in bytes (ci/windows/installer.ps1 measures them). Inno cannot count files that are
; picked by architecture, so the wizard shows and checks these instead.
#ifndef SizeX64
  #define SizeX64 "0"
#endif
#ifndef SizeArm64
  #define SizeArm64 "0"
#endif
#ifndef SizeX86
  #define SizeX86 "0"
#endif
#define RepoUrl "https://github.com/davidblackstorm-ai/titan-pc-optimizer"

[Setup]
AppId={{6F0B7C52-4E61-4C1B-9D7A-7A3C2E9B1F40}
AppName=PC OPTIMIZER PRO - TITAN EDITION
AppVersion={#AppVersion}
AppVerName=PC OPTIMIZER PRO - TITAN EDITION {#AppVersion}
AppPublisher=VOLT MACHYNE
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
AppComments=Utility di manutenzione Windows — programma autonomo, non un plugin; anche per produttori musicali: Gestione VST (VST3/VST2/CLAP). Standalone Windows maintenance utility — also for music producers: VST3/VST2/CLAP plugin manager.
AppCopyright=Copyright (c) 2026 VOLT MACHYNE
VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
VersionInfoTextVersion={#AppVersion}
VersionInfoCompany=VOLT MACHYNE
VersionInfoProductName=PC OPTIMIZER PRO - TITAN EDITION
VersionInfoDescription=PC OPTIMIZER PRO - TITAN EDITION Setup (Windows utility, VST3/VST2/CLAP plugin manager)
VersionInfoCopyright=Copyright (c) 2026 VOLT MACHYNE
DefaultDirName={autopf}\VOLT MACHYNE\PC OPTIMIZER PRO TITAN
; Start menu: a "VOLT MACHYNE" folder. (Windows has no category field for desktop programs: the description says
; "utility" and the plugin manager instead.)
DefaultGroupName=VOLT MACHYNE
UsePreviousGroup=no
DisableWelcomePage=no
DisableProgramGroupPage=yes
DisableReadyPage=no
; Per-user install by default (no administrator rights); the user may choose "all users" in the dialog.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
UsedUserAreasWarning=no
; Every Windows architecture: the [Files] section picks the x64, ARM64 or x86 build for this PC.
; "arm64" too: Windows 10 on ARM cannot run x64 code, so without it the setup would run in 32-bit mode there and
; put the ARM64 build under "Program Files (x86)".
ArchitecturesInstallIn64BitMode=x64compatible arm64
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=PC_OPTIMIZER_PRO_TITAN_SETUP
SetupIconFile=..\assets\titan.ico
UninstallDisplayIcon={app}\PcOptimizerProTitan.exe
UninstallDisplayName=PC OPTIMIZER PRO - TITAN EDITION
WizardStyle=modern
WizardSizePercent=110
WizardImageFile=wizard-100.bmp,wizard-150.bmp,wizard-200.bmp
WizardSmallImageFile=wizard-small-100.bmp,wizard-small-150.bmp,wizard-small-200.bmp
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=yes
UsePreviousAppDir=yes
; Options are never carried over from an earlier install: an upgrade never turns "Start with Windows" back on after the
; user switched it off in TITAN's settings (all options are off by default again).
UsePreviousTasks=no

[Languages]
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"; LicenseFile: "license-it.txt"; InfoBeforeFile: "info-it.txt"
Name: "en"; MessagesFile: "compiler:Default.isl"; LicenseFile: "license-en.txt"; InfoBeforeFile: "info-en.txt"

[Messages]
it.WelcomeLabel2=Verrà installato [name/ver] sul computer.%n%nProgramma Windows autonomo e gratuito (non è un plugin): manutenzione con anteprima e quarantena, diagnostica, backup, Studio Mode e Gestione VST. Nessuna pubblicità, nessun account, nessuna telemetria.%n%nSi consiglia di chiudere le altre applicazioni prima di continuare.
en.WelcomeLabel2=This will install [name/ver] on your computer.%n%nFree standalone Windows program (not a plugin): maintenance with preview and quarantine, diagnostics, backup, Studio Mode and VST Manager. No ads, no account, no telemetry.%n%nIt is recommended that you close all other applications before continuing.
it.SelectTasksLabel2=Scegli le opzioni (sono tutte spente di default). Nessuna associazione di file viene creata, nessun servizio e nessun altro programma viene installato.
en.SelectTasksLabel2=Choose the options (all off by default). No file associations, no services and no other programs are installed.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
; Per user only: an "all users" install may run with another account's credentials (UAC), whose HKCU is not the user's.
; There, "Start with Windows" is set by each user from TITAN's own settings.
Name: "autostart"; Description: "{cm:StartWithWindows}"; GroupDescription: "{cm:StartupGroup}"; Flags: unchecked; Check: not IsAdminInstallMode

[Files]
; One build per architecture, chosen at install time (no AVX or other CPU extension is required).
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: IsArchX64
Source: "{#SourceArm64}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: IsArchArm64
Source: "{#SourceX86}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: IsArchX86
Source: "..\docs\GUIDA.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#GuideHtml}"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\docs\GUIDE.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#GuideHtmlEn}"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\CHANGELOG.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}\docs"; Flags: ignoreversion

; Upgrade from 1.0.0: its Start menu folder was "PC OPTIMIZER PRO TITAN"; only our own shortcuts go, then the folder if empty.
[InstallDelete]
Type: files; Name: "{autoprograms}\PC OPTIMIZER PRO TITAN\PC OPTIMIZER PRO TITAN.lnk"
Type: files; Name: "{autoprograms}\PC OPTIMIZER PRO TITAN\Disinstalla PC OPTIMIZER PRO TITAN.lnk"
Type: files; Name: "{autoprograms}\PC OPTIMIZER PRO TITAN\Uninstall PC OPTIMIZER PRO TITAN.lnk"
Type: dirifempty; Name: "{autoprograms}\PC OPTIMIZER PRO TITAN"

[Icons]
Name: "{group}\PC OPTIMIZER PRO TITAN"; Filename: "{app}\PcOptimizerProTitan.exe"; IconFilename: "{app}\PcOptimizerProTitan.exe"
Name: "{group}\{cm:GuideName}"; Filename: "{app}\docs\{cm:GuideFile}"
Name: "{group}\{cm:UninstallProgram,PC OPTIMIZER PRO TITAN}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\PC OPTIMIZER PRO TITAN"; Filename: "{app}\PcOptimizerProTitan.exe"; Tasks: desktopicon

; Only with the "Start with Windows" option (off by default): one value for this user, removed on uninstall.
[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PC OPTIMIZER PRO TITAN"; ValueData: """{app}\PcOptimizerProTitan.exe"" --tray"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\PcOptimizerProTitan.exe"; Description: "{cm:LaunchTitan}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\docs\{cm:GuideFile}"; Description: "{cm:OpenGuide}"; Flags: postinstall shellexec skipifsilent nowait unchecked

; [UninstallDelete] removes only the program folder: settings, logs, quarantine and backups in
; %LOCALAPPDATA%\VoltMachyne\TitanEdition stay with the user unless the user asks to remove them too.
[UninstallDelete]
Type: dirifempty; Name: "{app}\docs"
Type: dirifempty; Name: "{app}"

[CustomMessages]
it.CloseTitanFirst=PC OPTIMIZER PRO TITAN è ancora aperto e non si è chiuso. Chiudilo e avvia di nuovo la disinstallazione.
en.CloseTitanFirst=PC OPTIMIZER PRO TITAN is still open and did not close. Close it and start the uninstall again.
it.StartWithWindows=Avvia con Windows (nell'area di notifica)
en.StartWithWindows=Start with Windows (in the notification area)
it.StartupGroup=Avvio:
en.StartupGroup=Startup:
it.LaunchTitan=Avvia PC OPTIMIZER PRO TITAN
en.LaunchTitan=Start PC OPTIMIZER PRO TITAN
it.GuideFile=GUIDA.html
en.GuideFile=GUIDE.html
it.DiskSpaceNeeded=Servono almeno %1 MB di spazio libero (versione %2 di TITAN).
en.DiskSpaceNeeded=At least %1 MB of free disk space is required (%2 build of TITAN).
it.NotEnoughSpace=Sull'unità scelta ci sono %1 MB liberi, ma ne servono almeno %2. Libera spazio o scegli un'altra cartella.
en.NotEnoughSpace=The chosen drive has %1 MB free, but at least %2 MB are needed. Free some space or choose another folder.
it.OpenGuide=Apri la guida
en.OpenGuide=Open the guide
it.GuideName=Guida di PC OPTIMIZER PRO TITAN
en.GuideName=PC OPTIMIZER PRO TITAN guide
it.AllUsersDataKept=TITAN era installato per tutti gli utenti: la disinstallazione non tocca i dati di nessun utente.%n%nI dati e la quarantena di ogni utente restano nella sua cartella %LOCALAPPDATA%\VoltMachyne\TitanEdition: se non servono più, ognuno può cancellare quella cartella.%n%nSe un utente aveva acceso «Avvia con Windows», la voce resta finché non la spegne da Gestione attività → App di avvio (oppure in TITAN prima di disinstallare).
en.AllUsersDataKept=TITAN was installed for all users: uninstalling does not touch any user's data.%n%nEach user's data and quarantine stay in their own %LOCALAPPDATA%\VoltMachyne\TitanEdition folder: if no longer needed, each user can delete that folder.%n%nIf a user had turned on "Start with Windows", the entry stays until they turn it off in Task Manager → Startup apps (or in TITAN before uninstalling).
it.RemoveDataQuestion=Rimuovere anche i dati e la quarantena?%n%nATTENZIONE: verrebbero cancellati per sempre impostazioni, registro delle operazioni, backup e i file in quarantena (che non potrai più ripristinare).%n%nScegli «No» (consigliato) per conservarli.
en.RemoveDataQuestion=Also remove the data and the quarantine?%n%nWARNING: settings, the operation log, backups and the quarantined files (which could no longer be restored) would be deleted for good.%n%nChoose "No" (recommended) to keep them.

[Code]
const
  AppMutexName = 'VoltMachyneTitanEdition';
  { VOLT colours (Inno uses $BBGGRR): graphite #101318, panel #1A2028, orange #FF8A3D, light text #F2F4F7 }
  ClGraphite = $00181310;
  ClPanel = $0028201A;
  ClOrange = $003D8AFF;
  ClText = $00F7F4F2;

var
  RemoveUserData: Boolean;

{ Architecture detection: the native build for this PC (ARM64 PCs get the ARM64 build, not x64 emulation). }
function IsArchArm64(): Boolean;
begin
  Result := ProcessorArchitecture = paARM64;
end;

function IsArchX64(): Boolean;
begin
  Result := ProcessorArchitecture = paX64;
end;

function IsArchX86(): Boolean;
begin
  Result := not IsArchArm64() and not IsArchX64();
end;

{ Bytes the build for this PC needs once installed, plus the guides and a margin for the uninstaller and logs. }
function NeededBytes(): Int64;
begin
  if IsArchArm64() then
    Result := StrToInt64Def('{#SizeArm64}', 0)
  else if IsArchX64() then
    Result := StrToInt64Def('{#SizeX64}', 0)
  else
    Result := StrToInt64Def('{#SizeX86}', 0);
  Result := Result + 8 * 1024 * 1024;
end;

function ArchName(): String;
begin
  if IsArchArm64() then
    Result := 'ARM64'
  else if IsArchX64() then
    Result := 'x64'
  else
    Result := 'x86';
end;

function NeededMB(): Int64;
begin
  Result := (NeededBytes() + 1024 * 1024 - 1) div (1024 * 1024);
end;

{ Dark VOLT look where Windows draws our own colours reliably: header band, welcome and finish pages.
  The inner pages keep the standard Windows colours so every system control stays readable (also in high contrast). }
procedure InitializeWizard();
begin
  WizardForm.MainPanel.Color := ClGraphite;
  WizardForm.PageNameLabel.Font.Color := ClOrange;
  WizardForm.PageDescriptionLabel.Font.Color := ClText;
  WizardForm.WelcomePage.Color := ClGraphite;
  WizardForm.WelcomeLabel1.Font.Color := ClOrange;
  WizardForm.WelcomeLabel2.Font.Color := ClText;
  WizardForm.FinishedPage.Color := ClGraphite;
  WizardForm.FinishedHeadingLabel.Font.Color := ClOrange;
  WizardForm.FinishedLabel.Font.Color := ClText;
  WizardForm.RunList.Color := ClPanel;
  WizardForm.RunList.Font.Color := ClText;
end;

{ The folder page: the real space of the build for this PC (Inno itself would count only the guides). }
procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectDir then
    WizardForm.DiskSpaceLabel.Caption := FmtMessage(CustomMessage('DiskSpaceNeeded'), [IntToStr(NeededMB()), ArchName()]);
end;

{ ...and the same figure is checked before installing: never start with too little space. }
function NextButtonClick(CurPageID: Integer): Boolean;
var
  free, total: Int64;
  root: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    root := AddBackslash(ExtractFileDrive(WizardDirValue));
    if GetSpaceOnDisk64(root, free, total) and (free < NeededBytes()) then
    begin
      SuppressibleMsgBox(FmtMessage(CustomMessage('NotEnoughSpace'), [IntToStr(free div (1024 * 1024)), IntToStr(NeededMB())]), mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;

{ True while a PcOptimizerProTitan.exe of the current user still exists (its files can still be in use
  for a moment after its window and its marker are gone). }
function AppProcessRunning(): Boolean;
var
  rc: Integer;
begin
  Result := Exec(ExpandConstant('{cmd}'), '/c tasklist /NH /FI "IMAGENAME eq PcOptimizerProTitan.exe" /FI "USERNAME eq ' + GetUserNameString + '" | find /I "PcOptimizerProTitan.exe" >nul',
    '', SW_HIDE, ewWaitUntilTerminated, rc) and (rc = 0);
end;

function WaitForAppExit(Seconds: Integer): Boolean;
var
  i: Integer;
begin
  for i := 1 to Seconds * 2 do
  begin
    if (not CheckForMutexes(AppMutexName)) and (not AppProcessRunning()) then
    begin
      Sleep(500);
      Result := True;
      exit;
    end;
    Sleep(500);
  end;
  Result := (not CheckForMutexes(AppMutexName)) and (not AppProcessRunning());
end;

{ Uninstalling while the app is open would leave its files behind. Ask the open window to close normally
  (like clicking X, only for the current user), wait up to about a minute (a running operation first stops and rolls back), otherwise stop and say so: never report
  success with the program still on disk. }
function InitializeUninstall(): Boolean;
var
  rc: Integer;
begin
  Result := True;
  if CheckForMutexes(AppMutexName) then
  begin
    { First the app's own way out (also when it is hidden in the notification area), then a normal close request. }
    Exec(ExpandConstant('{app}\PcOptimizerProTitan.exe'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, rc);
    { A running TITAN operation first stops and rolls back (up to a minute): it is never killed mid-plan. }
    if not WaitForAppExit(45) then
      Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM PcOptimizerProTitan.exe /FI "USERNAME eq ' + GetUserNameString + '"', '', SW_HIDE, ewWaitUntilTerminated, rc);
    if not WaitForAppExit(20) then
    begin
      if not UninstallSilent then
        MsgBox(CustomMessage('CloseTitanFirst'), mbError, MB_OK);
      Result := False;
      exit;
    end;
  end;
  { Data and quarantine stay by default. Interactive: a question whose default answer is "No".
    Silent: only with /REMOVEDATA=1 on the command line. }
  if IsAdminInstallMode then
    { An "all users" uninstall may run as another account (UAC credentials): its profile is not the user's, so no
      user's data is removed from here; the message says where each user finds it. }
  begin
    RemoveUserData := False;
    if not UninstallSilent then
      MsgBox(CustomMessage('AllUsersDataKept'), mbInformation, MB_OK);
  end
  else if UninstallSilent then
    RemoveUserData := ExpandConstant('{param:REMOVEDATA|0}') = '1'
  else
    RemoveUserData := MsgBox(CustomMessage('RemoveDataQuestion'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;

{ "Start with Windows" (HKCU Run, one value) exists only if the user chose it: the option in this setup (off by
  default) or in TITAN's settings. The uninstaller removes it, and only if it points to this installation. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  v: String;
begin
  if (CurUninstallStep = usPostUninstall) and RemoveUserData then
    DelTree(ExpandConstant('{localappdata}\VoltMachyne\TitanEdition'), True, True, True);
  if CurUninstallStep = usUninstall then
  begin
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'PC OPTIMIZER PRO TITAN', v) then
      if Pos(Lowercase(ExpandConstant('{app}')), Lowercase(v)) > 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'PC OPTIMIZER PRO TITAN');
  end;
end;

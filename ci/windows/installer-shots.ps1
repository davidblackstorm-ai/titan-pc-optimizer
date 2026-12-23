# Walks the real setup wizard page by page (language → welcome → licence → information → folder → options → ready →
# progress → finish) in Italian and English, saves a screenshot of every page and checks that no button, check box
# or radio button text is cut. Then uninstalls. The runner has one fixed display scale (reported below); the
# 150%/200% wizard images are included in the setup but cannot be shown on this runner.
param([string]$Setup = 'out\installer\PC_OPTIMIZER_PRO_TITAN_SETUP.exe')
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..\..')
$art = if ($env:TITAN_ARTIFACTS) { $env:TITAN_ARTIFACTS } else { Join-Path (Get-Location) 'artifacts' }
$outDir = Join-Path $art 'installer-screenshots'
New-Item -ItemType Directory -Force $outDir | Out-Null
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
$refs = @([System.Drawing.Bitmap].Assembly.Location, [System.Drawing.Size].Assembly.Location, [System.Windows.Forms.TextRenderer].Assembly.Location,
  [System.ComponentModel.Component].Assembly.Location, [System.Drawing.IDeviceContext].Assembly.Location,
  (Join-Path (Split-Path ([System.Windows.Forms.TextRenderer].Assembly.Location)) 'System.Windows.Forms.Primitives.dll')) + @(Get-ChildItem (Split-Path ([System.Drawing.Bitmap].Assembly.Location)) -Filter 'System.Private.Windows*.dll' | ForEach-Object FullName) | Where-Object { Test-Path $_ } | Select-Object -Unique
# With an explicit list, Add-Type uses only these: add the core libraries the code needs (lists, interop, text).
$refs = @($refs) + @('System.Runtime', 'System.Collections', 'System.Runtime.InteropServices', 'System.Linq', 'System.Text.RegularExpressions', 'System.Console', 'System.Diagnostics.Process', 'System.ComponentModel.Primitives', 'System.Drawing.Primitives')
$src = @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
public static class Wiz {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc p, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  public static string Cls(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
  public static string Text(IntPtr h) { var s = new StringBuilder(1024); GetWindowText(h, s, 1024); return s.ToString(); }
  // The wizard runs in setup.tmp (a child process of setup.exe), so windows are found by class, in any process.
  public static IntPtr TopWindow(string cls) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => { if (IsWindowVisible(h) && Cls(h) == cls) { found = h; return false; } return true; }, IntPtr.Zero);
    return found;
  }
  [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] static extern IntPtr SendText(IntPtr h, uint m, IntPtr w, string l);
  public static int SelectCombo(IntPtr h, string prefix) {
    var i = SendText(h, 0x14C, new IntPtr(-1), prefix).ToInt32(); // CB_FINDSTRING
    if (i >= 0) SendMessage(h, 0x14E, new IntPtr(i), IntPtr.Zero);  // CB_SETCURSEL
    return i;
  }
  public static List<IntPtr> Children(IntPtr parent) {
    var list = new List<IntPtr>();
    EnumChildWindows(parent, (h, l) => { list.Add(h); return true; }, IntPtr.Zero);
    return list;
  }
  public static void Save(IntPtr h, string file) {
    RECT r; GetWindowRect(h, out r);
    using (var bmp = new Bitmap(Math.Max(1, r.R - r.L), Math.Max(1, r.B - r.T)))
    using (var g = Graphics.FromImage(bmp)) {
      var hdc = g.GetHdc(); PrintWindow(h, hdc, 2); g.ReleaseHdc(hdc);
      bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }
  }
  /// Text width needed by a single-line control with its own font, versus the room it has.
  public static string Cut(IntPtr h, int glyph) {
    var t = Text(h).Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&");
    if (t.Length == 0) return null;
    RECT c; GetClientRect(h, out c);
    var hfont = SendMessage(h, 0x31, IntPtr.Zero, IntPtr.Zero); // WM_GETFONT
    using (var f = hfont == IntPtr.Zero ? SystemFonts.MessageBoxFont : Font.FromHfont(hfont))
    using (var bmp = new Bitmap(1, 1)) using (var g = Graphics.FromImage(bmp)) {
      var need = System.Windows.Forms.TextRenderer.MeasureText(g, t, f).Width + glyph;
      return need > (c.R - c.L) ? t + " (" + need + " > " + (c.R - c.L) + " px)" : null;
    }
  }
}
'@
Add-Type -TypeDefinition $src -ReferencedAssemblies $refs

$problems = @()
$shots = @()
$spaceSeen = @{}
foreach ($lang in 'it', 'en') {
  $dir = "C:\TitanShots\$lang"
  # Without /LANG the language dialog comes first: photograph it, then pick the language with the keyboard.
  $p = Start-Process $Setup -ArgumentList '/CURRENTUSER', "/DIR=`"$dir`"", '/NOICONS' -PassThru
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $langDlg = [IntPtr]::Zero
  while ($sw.ElapsedMilliseconds -lt 30000 -and $langDlg -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 300; $langDlg = [Wiz]::TopWindow('TSelectLanguageForm') }
  if ($langDlg -eq [IntPtr]::Zero) { $problems += "${lang}: language dialog not found"; $p | Stop-Process -Force; continue }
  $f = Join-Path $outDir "${lang}_00_language.png"; [Wiz]::Save($langDlg, $f); $shots += $f
  $combo = [Wiz]::Children($langDlg) | Where-Object { [Wiz]::Cls($_) -like '*ComboBox*' } | Select-Object -First 1
  $idx = [Wiz]::SelectCombo($combo, $(if ($lang -eq 'it') { 'Italiano' } else { 'English' }))
  if ($idx -lt 0) { $problems += "${lang}: language not in the list" }
  $ok = [Wiz]::Children($langDlg) | Where-Object { [Wiz]::Cls($_) -eq 'TNewButton' -and [Wiz]::IsWindowEnabled($_) } | Select-Object -First 1
  [Wiz]::PostMessage($ok, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null  # BM_CLICK

  $wiz = [IntPtr]::Zero
  while ($sw.ElapsedMilliseconds -lt 60000 -and $wiz -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 300; $wiz = [Wiz]::TopWindow('TWizardForm') }
  if ($wiz -eq [IntPtr]::Zero) { $problems += "${lang}: wizard not found"; $p | Stop-Process -Force; continue }
  Write-Host "${lang}: wizard DPI = $([Wiz]::GetDpiForWindow($wiz)) (96 = 100%)"
  $page = 1; $last = ''
  while (-not $p.HasExited -and $page -lt 20) {
    Start-Sleep -Milliseconds 1200
    $kids = [Wiz]::Children($wiz) | Where-Object { [Wiz]::IsWindowVisible($_) }
    $buttons = $kids | Where-Object { [Wiz]::Cls($_) -eq 'TNewButton' }
    $names = ($buttons | ForEach-Object { [Wiz]::Text($_) }) -join '|'
    $f = Join-Path $outDir ('{0}_{1:D2}.png' -f $lang, $page); [Wiz]::Save($wiz, $f); $shots += $f
    foreach ($k in $kids) {
      $c = [Wiz]::Cls($k)
      $glyph = switch ($c) { 'TNewButton' { 12 } 'TNewCheckBox' { 22 } 'TNewRadioButton' { 22 } default { -1 } }
      if ($glyph -ge 0) { $cut = [Wiz]::Cut($k, $glyph); if ($cut) { $problems += "${lang} page ${page}: cut text in ${c}: $cut" } }
    }
    # The space figure on the folder page must be the real one of the build (about 150-200 MB), not Inno's own count.
    foreach ($k in $kids) {
      if ([Wiz]::Text($k) -match '(\d+(?:[.,]\d+)?)\s*MB') {
        $mb = [double]($Matches[1] -replace ',', '.')
        Write-Host "${lang} page ${page}: space text '$([Wiz]::Text($k))'"
        if ($mb -lt 100) { $problems += "${lang} page ${page}: disk space shown is $mb MB (too small)" } else { $spaceSeen[$lang] = $mb }
      }
    }
    # Licence: accept (first radio button), then go on with the default button (Next / Install / Finish).
    $accept = $kids | Where-Object { [Wiz]::Cls($_) -eq 'TNewRadioButton' } | Select-Object -First 1
    if ($accept) { [Wiz]::SendMessage($accept, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null; Start-Sleep -Milliseconds 300 }
    $next = $buttons | Where-Object { [Wiz]::IsWindowEnabled($_) -and ([Wiz]::Text($_) -replace '&', '') -match '^(Avanti|Installa|Fine|Next|Install|Finish)' } | Select-Object -First 1
    if (-not $next) {
      # Progress page: no enabled Next button yet.
      if ($names -eq $last) { Start-Sleep 2 }
      $last = $names; $page++; continue
    }
    $label = [Wiz]::Text($next) -replace '&', ''
    if ($label -match '^(Fine|Finish)') {
      # Finish page: do not start the app or the guide in this test.
      $runList = $kids | Where-Object { [Wiz]::Cls($_) -eq 'TNewCheckListBox' } | Select-Object -First 1
      if ($runList) { Write-Host "${lang}: finish page options present" }
      Get-Process PcOptimizerProTitan -ErrorAction SilentlyContinue | Stop-Process -Force
    }
    [Wiz]::PostMessage($next, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
    $last = $names; $page++
  }
  if (-not $p.WaitForExit(60000)) { $problems += "${lang}: setup did not finish"; $p | Stop-Process -Force }
  Start-Sleep 3
  Get-Process PcOptimizerProTitan -ErrorAction SilentlyContinue | Stop-Process -Force
  if (-not (Test-Path "$dir\PcOptimizerProTitan.exe")) { $problems += "${lang}: not installed by the wizard" }
  foreach ($g in 'GUIDA.html', 'GUIDE.html') { if (-not (Test-Path "$dir\docs\$g")) { $problems += "${lang}: guide $g not installed" } }
  if (-not $spaceSeen.ContainsKey($lang)) { $problems += "${lang}: no disk space text seen on the folder page" }
  if (Test-Path "$dir\unins000.exe") { Start-Process "$dir\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait }
  Write-Host "${lang}: $page wizard pages photographed"
}

Write-Host "screenshots: $($shots.Count) in $outDir"
foreach ($f in $shots) {
  Write-Host "SCREENSHOT-BEGIN $(Split-Path $f -Leaf)"
  Write-Host ([Convert]::ToBase64String([IO.File]::ReadAllBytes($f)))
  Write-Host "SCREENSHOT-END $(Split-Path $f -Leaf)"
}
$problems | Set-Content (Join-Path $outDir 'problems.txt')
if ($problems.Count -gt 0) { $problems | ForEach-Object { Write-Host "PROBLEM $_" }; throw "installer screenshots: $($problems.Count) problems" }

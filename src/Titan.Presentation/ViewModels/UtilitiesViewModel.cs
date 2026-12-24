using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Sentinel;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Updates;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

public sealed record PrivacyRow(PrivacySetting Setting)
{
    public string Title => Loc.T(Setting.Id);

    public string StateText => Setting.Enabled is null ? Loc.T("state.unknown") : Loc.T(Setting.Enabled.Value ? "state.enabled" : "state.disabled");
}

/// <summary>One update in the list: the package, whether the user chose it, and how its update ended.</summary>
public sealed partial class UpgradeRow : ObservableObject
{
    public UpgradeRow(WingetPackage package) => Package = package;

    public WingetPackage Package { get; }

    public string Name => Package.Name;

    public string Id => Package.Id;

    public string Version => Package.Version;

    public string Available => Package.Available;

    /// <summary>Audio chain: never updated by TITAN (the maker's own updater does it), so it can't be chosen.</summary>
    public bool CanChoose => !WingetSafety.IsAudioCritical(Package);

    [ObservableProperty]
    private bool _isChosen;

    [ObservableProperty]
    private string _result = string.Empty;

    partial void OnIsChosenChanged(bool value)
    {
        if (value && !CanChoose)
        {
            IsChosen = false;
        }
    }
}

public sealed partial class UtilitiesViewModel : PageViewModel
{
    public UtilitiesViewModel(TitanServices services)
        : base(services, "utilities")
    {
    }

    // ---- Uninstall -------------------------------------------------------
    public ObservableCollection<InstalledProgram> Programs { get; } = [];

    [ObservableProperty]
    private string _programFilter = string.Empty;

    private IReadOnlyList<InstalledProgram> _allPrograms = [];

    partial void OnProgramFilterChanged(string value) => ApplyFilter();

    [RelayCommand]
    public async Task LoadProgramsAsync()
    {
        if (!TryStartBusy())
        {
            return;
        }
        try
        {
            var r = await S.Sentinel.RunAsync("utilities.programs", _ => Task.Run(() => S.Programs.List()), TimeSpan.FromSeconds(60));
            _allPrograms = r.Value ?? [];
            ApplyFilter();
            Status = r.Ok ? Loc.F("utilities.programs-count", _allPrograms.Count) : Format.Reason(r.Code);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task OpenInstallFolder(InstalledProgram? p)
    {
        if (p?.InstallLocation is not { Length: > 0 } dir)
        {
            Status = Loc.T("utilities.no-install-folder");
            return;
        }

        // File Explorer only shows the folder: nothing is opened, run or changed.
        await RevealItem(dir);
    }

    [RelayCommand]
    public async Task Uninstall(InstalledProgram? p)
    {
        if (p is null)
        {
            return;
        }

        // The program's own uninstaller (its own wizard, its own questions) after TITAN's checks and confirmation:
        // allowed in Simple mode too. Never elevated by TITAN; never in safe mode.
        if (!CanModify)
        {
            Status = ReadOnlyReason;
            return;
        }

        await LaunchOfficialUninstallerAsync(p);
    }

    private void ApplyFilter() =>
        PerformanceViewModel.Fill(Programs, _allPrograms.Where(p => string.IsNullOrWhiteSpace(ProgramFilter) || p.Name.Contains(ProgramFilter, StringComparison.CurrentCultureIgnoreCase) || (p.Publisher?.Contains(ProgramFilter, StringComparison.CurrentCultureIgnoreCase) ?? false)));

    // ---- Updates (WinGet) -------------------------------------------------
    public ObservableCollection<UpgradeRow> Upgrades { get; } = [];

    private bool _stopUpgrades;

    /// <summary>«3 scelti» under the list (with the buttons to choose all, none, or the other ones).</summary>
    public string ChosenText => Loc.F("winget.chosen-count", Upgrades.Count(u => u.IsChosen));

    [RelayCommand]
    public void ChooseAllUpgrades() => SetChosen(_ => true);

    [RelayCommand]
    public void ChooseNoUpgrades() => SetChosen(_ => false);

    [RelayCommand]
    public void InvertChosenUpgrades() => SetChosen(u => !u.IsChosen);

    private void SetChosen(Func<UpgradeRow, bool> want)
    {
        foreach (var u in Upgrades)
        {
            u.IsChosen = u.CanChoose && want(u);
        }

        OnPropertyChanged(nameof(ChosenText));
    }

    /// <summary>«Non mostrare più»: the package leaves the list and stays out of it until «Mostra di nuovo i nascosti».</summary>
    [RelayCommand]
    public void IgnoreUpgrade(UpgradeRow? row)
    {
        if (row is null)
        {
            return;
        }

        var list = Settings.WingetIgnored.Append(row.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        S.Settings.Save(Settings with { WingetIgnored = list });
        S.Audit.Write("updates", "winget.ignore", "ok", target: row.Id);
        Upgrades.Remove(row);
        OnPropertyChanged(nameof(ChosenText));
        OnPropertyChanged(nameof(HasIgnored));
        UpdatesStatus = Loc.F("winget.ignored", row.Name);
    }

    public bool HasIgnored => Settings.WingetIgnored.Count > 0;

    [RelayCommand]
    public async Task ShowIgnoredAgainAsync()
    {
        S.Settings.Save(Settings with { WingetIgnored = [] });
        S.Audit.Write("updates", "winget.ignore-reset", "ok");
        OnPropertyChanged(nameof(HasIgnored));
        await LoadUpgradesAsync();
    }

    /// <summary>
    /// Updates the chosen packages one after the other with WinGet: one confirmation listing them all, then each installer
    /// opens its own window («--interactive»). «Ferma» stops before the next package, never in the middle of an installer.
    /// </summary>
    [RelayCommand]
    public async Task UpgradeChosenAsync()
    {
        var chosen = Upgrades.Where(u => u.IsChosen && u.CanChoose).ToList();
        if (chosen.Count == 0)
        {
            UpdatesStatus = Loc.T("winget.none-chosen");
            return;
        }

        if (!CanModify)
        {
            UpdatesStatus = ReadOnlyReason;
            return;
        }

        if (RefuseExperimental("winget.upgrade", s => UpdatesStatus = s))
        {
            return;
        }

        if (chosen.Any(u => OfficialTools.WingetUpgrade(u.Id) is null))
        {
            UpdatesStatus = Loc.T("utilities.winget-bad-id");
            return;
        }

        var lines = string.Join(Environment.NewLine, chosen.Select(u => "• " + Loc.F("winget.line", u.Name, u.Version, u.Available)));
        if (!S.Dialogs.ConfirmOperation(Loc.F("winget.many-title", chosen.Count), Loc.F("winget.many-text", lines), RiskLevel.Low, Loc.T("utilities.upgrade-start")))
        {
            UpdatesStatus = Loc.T("op.cancelled");
            return;
        }

        if (!TryStartBusy())
        {
            UpdatesStatus = Status;
            return;
        }

        _stopUpgrades = false;
        int done = 0, failed = 0;
        try
        {
            for (var i = 0; i < chosen.Count; i++)
            {
                var u = chosen[i];
                if (_stopUpgrades)
                {
                    UpdatesStatus = Loc.F("winget.stopped", done, chosen.Count);
                    S.Audit.Write("updates", "winget.stopped", "user", target: u.Id);
                    return;
                }

                if (BlockedNow("updates", u.Id, s => UpdatesStatus = s))
                {
                    return;
                }

                if ((await OffUiAsync("updates.daws", () => S.RunningDaws())).Value is { Count: > 0 } daws)
                {
                    // A DAW opened meanwhile: nothing more is updated while music is being made.
                    UpdatesStatus = Loc.F("winget.daw-opened", string.Join(", ", daws));
                    S.Audit.Write("updates", "winget.refused", "daw-running", target: u.Id);
                    return;
                }

                UpdatesStatus = Loc.F("winget.progress", i + 1, chosen.Count, u.Name);
                u.Result = Loc.T("winget.result-running");
                var code = await S.Winget.UpgradeAsync(u.Id, CancellationToken.None);
                if (code is null)
                {
                    u.Result = Loc.T("op.tool-not-started");
                    UpdatesStatus = Loc.T("op.tool-not-started");
                    S.Audit.Write("updates", "winget.upgrade", "not-started", target: u.Id);
                    return;
                }

                var key = WingetCodes.KeyOf(code.Value);
                u.Result = key == "other" ? Loc.F("winget.code.other", "0x" + code.Value.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)) : Loc.T("winget.code." + key);
                S.Audit.Write("updates", "winget.upgrade", key, target: u.Id);
                if (WingetCodes.Succeeded(code.Value))
                {
                    done++;
                    u.IsChosen = false;
                }
                else
                {
                    failed++;
                }
            }

            UpdatesStatus = Loc.F("winget.finished", done, failed);
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(ChosenText));
        }
    }

    /// <summary>Stops after the package being updated now (an installer is never interrupted).</summary>
    [RelayCommand]
    public void StopUpgrades()
    {
        _stopUpgrades = true;
        UpdatesStatus = Loc.T("winget.stopping");
    }

    [ObservableProperty]
    private string _updatesStatus = string.Empty;

    [RelayCommand]
    public async Task LoadUpgradesAsync()
    {
        if (!TryStartBusy())
        {
            UpdatesStatus = Status; // the updates tab shows its own line
            return;
        }

        UpdatesStatus = Loc.T("utilities.winget-checking");
        try
        {
            var r = await S.Sentinel.RunAsync("utilities.winget", ct => S.Winget.ListUpgradesAsync(ct), TimeSpan.FromMinutes(3));
            if (!r.Ok)
            {
                UpdatesStatus = Format.Reason(r.Code);
                return;
            }

            if (r.Value is null)
            {
                UpdatesStatus = Loc.T("utilities.winget-missing");
                return;
            }

            var ignored = new HashSet<string>(Settings.WingetIgnored, StringComparer.OrdinalIgnoreCase);
            var shown = r.Value.Where(p => !ignored.Contains(p.Id)).ToList();
            foreach (var old in Upgrades)
            {
                old.PropertyChanged -= OnRowChanged;
            }

            PerformanceViewModel.Fill(Upgrades, shown.Select(p => new UpgradeRow(p)));
            foreach (var row in Upgrades)
            {
                row.PropertyChanged += OnRowChanged;
            }

            OnPropertyChanged(nameof(ChosenText));
            OnPropertyChanged(nameof(HasIgnored));
            var held = shown.Count(WingetSafety.IsAudioCritical);
            var hidden = r.Value.Count - shown.Count;
            UpdatesStatus = Loc.F("utilities.winget-count", shown.Count) + (held > 0 ? " " + Loc.F("winget.held-count", held) : string.Empty)
                + (hidden > 0 ? " " + Loc.F("winget.hidden-count", hidden) : string.Empty);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UpgradeRow.IsChosen))
        {
            OnPropertyChanged(nameof(ChosenText));
        }
    }

    [RelayCommand]
    public async Task Upgrade(object? item)
    {
        var p = item as WingetPackage ?? (item as UpgradeRow)?.Package;
        if (p is null)
        {
            return;
        }

        if (!CanModify)
        {
            UpdatesStatus = ReadOnlyReason;
            return;
        }

        if (RefuseExperimental("winget.upgrade", s => UpdatesStatus = s))
        {
            return;
        }

        var cmd = OfficialTools.WingetUpgrade(p.Id);
        if (cmd is null)
        {
            UpdatesStatus = Loc.T("utilities.winget-bad-id");
            return;
        }

        // Audio chain (DAW, interface software and drivers, ARC/SoundID): TITAN never updates these itself, at any time.
        // Their makers ship their own updaters, which know the driver and plugin versions a studio depends on.
        if (WingetSafety.IsAudioCritical(p))
        {
            UpdatesStatus = Loc.F("winget.audio-by-vendor", p.Name);
            S.Audit.Write("updates", "winget.refused", "audio-chain", target: p.Id);
            return;
        }

        var summary = Loc.F("utilities.upgrade-summary", p.Name, p.Version, p.Available, cmd.Display);
        if (S.Dialogs.ConfirmOperation(Loc.F("utilities.upgrade-title", p.Name), summary, RiskLevel.Low, Loc.T("utilities.upgrade-start")))
        {
            if (BlockedNow("updates", p.Id, s => UpdatesStatus = s))
            {
                return;
            }

            var ok = await S.Tools.LaunchOffUiAsync(cmd);
            S.Audit.Write("updates", "winget.upgrade", ok ? "ok" : "failed", target: p.Id);
            UpdatesStatus = ok ? Loc.F("op.tool-started", cmd.Display) : Loc.T("op.tool-not-started");
        }
    }

    // ---- Checksum ----------------------------------------------------------
    [ObservableProperty]
    private string _checksumFile = string.Empty;

    [ObservableProperty]
    private HashAlgorithmKind _algorithm = HashAlgorithmKind.Sha256;

    [ObservableProperty]
    private string _expectedHash = string.Empty;

    [ObservableProperty]
    private string _computedHash = string.Empty;

    [ObservableProperty]
    private string _checksumResult = string.Empty;

    public IReadOnlyList<HashAlgorithmKind> Algorithms { get; } = Enum.GetValues<HashAlgorithmKind>();

    [RelayCommand]
    public async Task ComputeChecksumAsync()
    {
        var f = S.Dialogs.PickFile(Loc.T("utilities.pick-file"));
        if (f is null)
        {
            return;
        }

        if (!TryStartBusy())
        {
            return;
        }

        // A new file: the previous file's hash and result never stay next to it (while reading, after a failure, after Stop).
        ChecksumFile = f;
        ComputedHash = string.Empty;
        ChecksumResult = string.Empty;
        try
        {
            var ct = BeginWork();
            var algorithm = Algorithm;
            ComputedHash = await Task.Run(
                async () =>
                {
                    await using var s = S.BackupIo.OpenRead(f);
                    return await Checksum.ComputeAsync(s, algorithm, null, ct, throttle: S.Governor.ThrottleAsync).ConfigureAwait(false);
                },
                ct);
            ChecksumResult = string.IsNullOrWhiteSpace(ExpectedHash) ? string.Empty : Loc.T(Checksum.Matches(ComputedHash, ExpectedHash) ? "utilities.hash-match" : "utilities.hash-mismatch");
        }
        catch (FileNotFoundException)
        {
            ChecksumResult = Format.Reason(ReasonCodes.NotFound);
        }
        catch (DirectoryNotFoundException)
        {
            ChecksumResult = Format.Reason(ReasonCodes.NotFound);
        }
        catch (IOException)
        {
            ChecksumResult = Format.Reason(ReasonCodes.InUse);
        }
        catch (UnauthorizedAccessException)
        {
            ChecksumResult = Format.Reason(ReasonCodes.AccessDenied);
        }
        catch (OperationCanceledException)
        {
            ChecksumResult = Loc.T("op.cancelled");
        }
        finally
        {
            EndWork();
            IsBusy = false;
        }
    }

    partial void OnExpectedHashChanged(string value) =>
        ChecksumResult = string.IsNullOrWhiteSpace(value) || string.IsNullOrEmpty(ComputedHash) ? string.Empty : Loc.T(Checksum.Matches(ComputedHash, value) ? "utilities.hash-match" : "utilities.hash-mismatch");

    // ---- Batch rename -----------------------------------------------------
    [ObservableProperty]
    private string _renameFolder = string.Empty;

    [ObservableProperty]
    private string _renameFind = string.Empty;

    [ObservableProperty]
    private string _renameReplace = string.Empty;

    [ObservableProperty]
    private string _renamePrefix = string.Empty;

    [ObservableProperty]
    private string _renameSuffix = string.Empty;

    [ObservableProperty]
    private bool _renameNumbering;

    public ObservableCollection<RenamePreviewItem> RenamePreview { get; } = [];

    private string? _previewFolder;

    // Names given by the batches already applied with this folder and rule: a new preview leaves them alone, so a
    // folder over the limit is finished batch after batch and no file gets a prefix, suffix or number twice.
    // Kept per folder and rule for this session (a few dozen at most), so another folder in between forgets nothing.
    private readonly Dictionary<(string Folder, RenameRule Rule), HashSet<string>> _renamed = [];

    private HashSet<string> RenamedBy(string folder, RenameRule rule, bool create)
    {
        var key = (folder.ToUpperInvariant(), rule);
        if (_renamed.TryGetValue(key, out var names))
        {
            return names;
        }

        names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (create)
        {
            if (_renamed.Count >= 32)
            {
                _renamed.Clear();
            }

            _renamed[key] = names;
        }

        return names;
    }

    private bool SameRenameSetup(string folder, RenameRule rule) =>
        string.Equals(WindowsPath.Canonicalize(RenameFolder).CanonicalPath, folder, StringComparison.OrdinalIgnoreCase)
        && rule == new RenameRule(RenameFind, RenameReplace, RenamePrefix, RenameSuffix, RenameNumbering);

    // A preview belongs to one folder and one rule: changing either asks for a new preview.
    partial void OnRenameFolderChanged(string value) => RenamePreview.Clear();

    partial void OnRenameFindChanged(string value) => RenamePreview.Clear();

    partial void OnRenameReplaceChanged(string value) => RenamePreview.Clear();

    partial void OnRenamePrefixChanged(string value) => RenamePreview.Clear();

    partial void OnRenameSuffixChanged(string value) => RenamePreview.Clear();

    partial void OnRenameNumberingChanged(bool value) => RenamePreview.Clear();

    [RelayCommand]
    public void PickRenameFolder() => RenameFolder = S.Dialogs.PickFolder(Loc.T("utilities.pick-folder")) ?? RenameFolder;

    [RelayCommand]
    public async Task PreviewRename()
    {
        var c = WindowsPath.Canonicalize(RenameFolder);
        if (!c.Allowed || !S.Policy.CheckProtected(c.CanonicalPath!).Allowed)
        {
            Status = Format.Reason(c.Allowed ? ReasonCodes.ProtectedLocation : c.ReasonCode);
            return;
        }

        // Listing a folder (slow disk, USB, antivirus) never runs on the window's thread.
        var rule = new RenameRule(RenameFind, RenameReplace, RenamePrefix, RenameSuffix, RenameNumbering);
        var folder = c.CanonicalPath!;
        var total = 0;
        if (!TryStartBusy())
        {
            return;
        }

        var remembered = RenamedBy(folder, rule, create: false).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ModuleResult<IReadOnlyList<RenamePreviewItem>> preview;
        try
        {
            preview = await OffUiAsync("utilities.rename-preview", () =>
            {
                var all = S.FileSystem.Enumerate(folder, false, CancellationToken.None, withIdentity: false).ToList();
                // Only names given by earlier batches that are still there count (after an undo from «Cronologia» none
                // are, and numbering starts again from the rule's own start).
                done.UnionWith(all.Where(e => !e.IsDirectory).Select(e => WindowsPath.GetFileName(e.Path)).Where(remembered.Contains));
                // Numbering goes on from the batches already done, so one folder never holds the same number twice.
                var effective = rule.Numbering && done.Count > 0 ? rule with { Start = rule.Start + done.Count } : rule;
                // Files the rule changes come first (by name), so a folder over the limit is finished by previewing again:
                // the files already renamed never take the places of the ones still to do.
                var listed = all.Where(e => !e.IsDirectory && !e.IsReparsePoint && !done.Contains(WindowsPath.GetFileName(e.Path))).ToList();
                var changing = BatchRename.Preview(folder, listed.Select(e => WindowsPath.GetFileName(e.Path)).ToList(), rule)
                    .Where(p => !string.Equals(p.OldName, p.NewName, StringComparison.Ordinal))
                    .Select(p => p.OldName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var allFiles = listed.OrderBy(e => changing.Contains(WindowsPath.GetFileName(e.Path)) ? 0 : 1)
                    .ThenBy(e => WindowsPath.GetFileName(e.Path), StringComparer.CurrentCultureIgnoreCase).ToList();
                var files = allFiles.Take(5000).ToList();
                total = allFiles.Count;
                // Files the rename itself refuses (hard links, cloud files not downloaded) are kept out of the batch here,
                // so one of them never cancels the whole batch after a «ready». Only the files kept are looked at closely.
                var unusable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in files)
                {
                    var e = S.FileSystem.Probe(f.Path) ?? f;
                    if (e.LinkCount > 1 || e.IsCloudPlaceholder || f.IsCloudPlaceholder)
                    {
                        unusable[f.Path] = e.IsCloudPlaceholder || f.IsCloudPlaceholder ? ReasonCodes.CloudPlaceholder : ReasonCodes.HardLink;
                    }
                }

                var names = files.Select(e => WindowsPath.GetFileName(e.Path)).ToList();
                // Folders, links and files beyond the first 5000: a new name may never take one of theirs.
                var others = all.Where(e => e.IsDirectory || e.IsReparsePoint || done.Contains(WindowsPath.GetFileName(e.Path))).Concat(allFiles.Skip(5000))
                    .Select(e => WindowsPath.GetFileName(e.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // The preview applies the same checks as the rename itself, so «ready» is never followed by a refusal.
                var scope = new OperationScope("rename", [folder]);
                return BatchRename.Preview(folder, names, effective, others, S.Policy.InFolderOfAProject,
                    p => unusable.TryGetValue(p, out var why) ? why : S.Policy.CheckTarget(p, scope) is { Allowed: false } r ? r.ReasonCode : null);
            }, TimeSpan.FromMinutes(2));
        }
        finally
        {
            IsBusy = false;
        }

        if (preview.Ok)
        {
            RenamedBy(folder, rule, create: false).IntersectWith(done); // forget the names that are gone
        }

        if (!SameRenameSetup(folder, rule))
        {
            return; // the folder or the rule changed while the folder was being read: this preview is for something else
        }

        if (preview.Value is null)
        {
            Status = Format.Reason(preview.Code);
            return;
        }

        PerformanceViewModel.Fill(RenamePreview, preview.Value);
        _previewFolder = folder;
        var problems = RenamePreview.Count(p => p.ProblemCode is not null and not BatchRename.ProtectedFile);
        var kept = RenamePreview.Count(p => p.ProblemCode == BatchRename.ProtectedFile);
        Status = (problems == 0 ? Loc.F("utilities.rename-ready", RenamePreview.Count(p => p.Changes)) : Loc.F("utilities.rename-problems", problems))
            + (kept > 0 ? " " + Loc.F("utilities.rename-protected", kept) : string.Empty)
            + (total > 5000 ? " " + Loc.F("utilities.rename-first", 5000, total) : string.Empty);
    }

    [RelayCommand]
    public async Task ApplyRename()
    {
        var c = WindowsPath.Canonicalize(RenameFolder);
        if (!c.Allowed || RenamePreview.Count == 0)
        {
            return;
        }

        if (RenamePreview.Any(p => p.ProblemCode is not null and not BatchRename.ProtectedFile))
        {
            Status = Loc.T("utilities.rename-fix-first");
            return;
        }

        var rows = RenamePreview.ToList();
        var folder = c.CanonicalPath!;
        if (!string.Equals(_previewFolder, folder, StringComparison.OrdinalIgnoreCase))
        {
            RenamePreview.Clear(); // never a plan made for another folder
            return;
        }
        var built = await OffUiAsync("utilities.rename-plan", () => BatchRename.CreatePlan(folder, rows, S.FileSystem, S.Clock.Now), TimeSpan.FromMinutes(2));
        if (built.Value is not { } plan)
        {
            Status = Format.Reason(built.Code);
            return;
        }

        var rule = new RenameRule(RenameFind, RenameReplace, RenamePrefix, RenameSuffix, RenameNumbering);
        if (await ConfirmAndExecuteAsync(plan, "utilities.rename-title") is { Executed: true })
        {
            // Which new names are really on disk: one check per file, so off the window's thread (NAS, USB disks).
            var renamed = rows.Where(p => p.Changes).Select(p => p.NewName).ToList();
            var present = await OffUiAsync("utilities.rename-remember", () => renamed.Where(n => S.FileSystem.Probe(folder + "\\" + n) is not null).ToList(), TimeSpan.FromMinutes(2));
            RenamedBy(folder, rule, create: true).UnionWith(present.Value ?? []);
            RenamePreview.Clear();
        }
    }

    // ---- File locks ----------------------------------------------------------
    public ObservableCollection<LockingProcess> Lockers { get; } = [];

    [ObservableProperty]
    private string _lockFile = string.Empty;

    [RelayCommand]
    public async Task InspectLock()
    {
        var f = S.Dialogs.PickFile(Loc.T("utilities.pick-file"));
        if (f is null)
        {
            return;
        }

        LockFile = f;
        Lockers.Clear(); // the previous file's programs never stay next to this one
        var r = await OffUiAsync("utilities.locks", () => S.Locks.WhoLocks(f));
        if (!r.Ok)
        {
            Status = Format.Reason(r.Code);
            return;
        }

        if (r.Value is null)
        {
            Lockers.Clear();
            Status = Loc.T("utilities.lock-check-failed");
            return;
        }

        PerformanceViewModel.Fill(Lockers, r.Value);
        Status = Lockers.Count == 0 ? Loc.T("utilities.not-locked") : Loc.F("utilities.locked-by", Lockers.Count);
    }

    // ---- Network ---------------------------------------------------------------
    public ObservableCollection<NetworkAdapter> Adapters { get; } = [];

    [ObservableProperty]
    private string _pingText = string.Empty;

    /// <summary>Opening the page only lists the adapters (no traffic). The gateway is pinged only with the «Ping» button.</summary>
    public async Task LoadAdaptersAsync() =>
        PerformanceViewModel.Fill(Adapters, (await OffUiAsync("utilities.network", () => S.Network.Adapters())).Value ?? []);

    [RelayCommand]
    public async Task LoadNetworkAsync()
    {
        await LoadAdaptersAsync();
        var p = (await S.Sentinel.RunAsync("utilities.ping", ct => S.Network.PingGatewayAsync(ct), TimeSpan.FromSeconds(5))).Value;
        PingText = p is null ? Loc.T("network.no-gateway") : p.Value.RoundTripMs is { } ms ? Loc.F("network.ping-ok", p.Value.Gateway, ms) : Loc.F("network.ping-fail", p.Value.Gateway);
    }

    // ---- Privacy ---------------------------------------------------------------
    public ObservableCollection<PrivacyRow> PrivacyRows { get; } = [];

    [RelayCommand]
    public async Task LoadPrivacy() => PerformanceViewModel.Fill(PrivacyRows, ((await OffUiAsync("utilities.privacy", () => S.Privacy.Read())).Value ?? []).Select(p => new PrivacyRow(p)));

    [RelayCommand]
    public async Task OpenPrivacySetting(PrivacyRow? row)
    {
        if (row is not null && OfficialTools.SettingsPage(row.Setting.SettingsUri) is { } cmd)
        {
            await S.Tools.LaunchOffUiAsync(cmd);
        }
    }

    public override async Task ActivateAsync()
    {
        if (PrivacyRows.Count == 0)
        {
            await LoadPrivacy();
        }

        if (Adapters.Count == 0)
        {
            await LoadAdaptersAsync();
        }
    }
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Plugins;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

/// <summary>One plugin in the list, with the texts the page shows. The signature is filled in later, in the background.</summary>
public sealed partial class PluginRow : ObservableObject
{
    public PluginRow(AudioPlugin plugin) => Plugin = plugin;

    public AudioPlugin Plugin { get; private set; }

    public string Name => Plugin.Name;

    public string FormatText => Plugin.Format switch { PluginFormat.Vst3 => "VST3", PluginFormat.Vst2 => "VST2", _ => "CLAP" };

    public string Vendor => Plugin.Vendor ?? Loc.T("plugins.unknown");

    public string Version => Plugin.Version ?? "—";

    public string BitsText => Plugin.Architecture switch
    {
        PeArchitecture.X64 => "64 bit",
        PeArchitecture.Arm64 => "ARM64",
        PeArchitecture.X86 => "32 bit",
        _ => "—",
    };

    public long SizeBytes => Plugin.SizeBytes;

    public string Path => Plugin.Path;

    /// <summary>VST3 bundle (a folder with the plugin inside) or a single file.</summary>
    public string KindText => Loc.T(Plugin.IsBundle ? "plugins.kind-bundle" : "plugins.kind-file");

    public string FolderText => Plugin.RootPath;

    /// <summary>The other copies of the same plugin (other folders, 32/64 bit). Set after each scan.</summary>
    public IReadOnlyList<AudioPlugin> Duplicates { get; internal set; } = [];

    public string DuplicatesText => Duplicates.Count == 0 ? Loc.T("plugins.no-duplicates")
        : Loc.F("plugins.duplicates", Duplicates.Count) + "\n" + string.Join("\n", Duplicates.Select(d => "• " + d.Path + " (" + Bits(d.Architecture) + ")"));

    public bool HasDuplicates => Duplicates.Count > 0;

    public string DetailText => string.Join("\n", new[]
    {
        Loc.T("plugins.col-name") + ": " + Name,
        Loc.T("plugins.col-format") + ": " + FormatText + " · " + KindText,
        Loc.T("plugins.col-vendor") + ": " + Vendor,
        Loc.T("plugins.col-version") + ": " + Version,
        Loc.T("plugins.col-bits") + ": " + BitsText,
        Loc.T("plugins.col-size") + ": " + Format.Bytes(SizeBytes),
        Loc.T("plugins.col-date") + ": " + DateText,
        Loc.T("plugins.col-folder") + ": " + FolderText,
        Loc.T("plugins.col-program") + ": " + ProgramText,
        Loc.T("plugins.col-protected") + ": " + (IsProtected ? ProtectedText : Loc.T("plugins.state-unprotected")),
        Loc.T("plugins.col-signature") + ": " + SignatureText,
    });

    private static string Bits(PeArchitecture a) => a switch { PeArchitecture.X64 => "64 bit", PeArchitecture.Arm64 => "ARM64", PeArchitecture.X86 => "32 bit", _ => "—" };

    public string DateText => Plugin.LastWriteUtc == default ? "—" : Plugin.LastWriteUtc.ToLocalTime().ToString("d", Loc.Instance.Culture);

    public string ProgramText => Plugin.Program?.Name ?? "—";

    public bool IsProtected => Plugin.IsProtected;

    /// <summary>The list's «Stato» label: protected (by default or by you) or removable.</summary>
    public string StateText => IsProtected ? ProtectedText : Loc.T("plugins.state-removable");

    public string ProtectedText => Plugin.ProtectedBy switch
    {
        "default" => Loc.T("plugins.protected-default"),
        "user" => Loc.T("plugins.protected-user"),
        _ => string.Empty,
    };

    /// <summary>The short label for the «Stato» column; the whole reason is in <see cref="StateTip"/>.</summary>
    public string StateShort => !IsProtected ? Loc.T("plugins.state-removable") : Plugin.ProtectedBy == "user" ? Loc.T("plugins.protected-user") : Loc.T("plugins.state-protected");

    public string StateTip => IsProtected ? ProtectedText : Loc.T("plugins.state-removable");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailText))]
    private string _signatureText = Loc.T("plugins.signature-pending");

    internal void SetPlugin(AudioPlugin p)
    {
        Plugin = p;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>
/// «Gestione VST»: where VST3, VST2 and CLAP plugins are installed. Reading is safe and always allowed; removal is
/// Advanced Mode only, through Safeguard X, into the quarantine (restorable), never while a DAW is open, never for
/// protected plugins (IK Multimedia ARC by default, plus the user's list).
/// </summary>
public sealed partial class PluginsViewModel : PageViewModel
{
    public const int PageSize = 100;

    private List<PluginRow> _all = [];
    private List<PluginRow> _filtered = [];
    private CancellationTokenSource? _signatures;

    public PluginsViewModel(TitanServices services)
        : base(services, "plugins")
    {
        Formats = ["*", "VST3", "VST2", "CLAP"];
        SortChoices = new[] { "name", "format", "vendor", "version", "bits", "size", "date", "path", "folder" }.Select(k => new Choice<string>(k, "plugins.sort." + k)).ToList();
    }

    /// <summary>Vendors found by the last scan ("*" = all).</summary>
    public ObservableCollection<string> Vendors { get; } = ["*"];

    /// <summary>Folders that hold at least one plugin ("*" = all).</summary>
    public ObservableCollection<string> PluginFolders { get; } = ["*"];

    public IReadOnlyList<Choice<string>> SortChoices { get; }

    /// <summary>The sort column for the combo box (the same as clicking a column header).</summary>
    public Choice<string> SortChoice
    {
        get => SortChoices.FirstOrDefault(c => c.Value == SortBy) ?? SortChoices[0];
        set
        {
            if (value is not null)
            {
                SortBy = value.Value;
            }
        }
    }

    [ObservableProperty]
    private string _vendorFilter = "*";

    [ObservableProperty]
    private string _folderFilter = "*";

    /// <summary>Sorting applies to the whole list (all pages), not only to the rows on screen.</summary>
    [ObservableProperty]
    private string _sortBy = "name";

    [ObservableProperty]
    private bool _sortDescending;

    /// <summary>Plugins of the same folder together, folder by folder (then the chosen order inside each folder).</summary>
    [ObservableProperty]
    private bool _groupByFolder;

    [ObservableProperty]
    private string _progressText = string.Empty;

    /// <summary>Plugins removed by TITAN that are in the quarantine, one line per removal (restorable).</summary>
    public ObservableCollection<QuarantinedPlugin> Quarantined { get; } = [];

    [ObservableProperty]
    private QuarantinedPlugin? _selectedQuarantined;

    partial void OnVendorFilterChanged(string value) => ApplyFilter();

    partial void OnFolderFilterChanged(string value) => ApplyFilter();

    partial void OnSortByChanged(string value)
    {
        OnPropertyChanged(nameof(SortChoice));
        ApplyFilter();
    }

    partial void OnSortDescendingChanged(bool value) => ApplyFilter();

    partial void OnGroupByFolderChanged(bool value) => ApplyFilter();

    /// <summary>A column header was clicked: same column → reverse order; other column → that column, ascending.</summary>
    [RelayCommand]
    public void Sort(string? column)
    {
        if (string.IsNullOrEmpty(column) || !SortChoices.Any(c => c.Value == column))
        {
            return;
        }

        if (column == SortBy)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortDescending = false;
            SortBy = column;
        }
    }

    [RelayCommand]
    public void CopyPath(PluginRow? row)
    {
        var p = (row ?? Selected)?.Path;
        if (p is null)
        {
            return;
        }

        Status = S.Dialogs.CopyText(p) ? Loc.F("plugins.copied", p) : Loc.T("plugins.copy-failed");
    }

    [RelayCommand]
    public Task ExportHtml() => Export("plugin-audio.html", PluginExport.ToHtml(_filtered.Select(r => r.Plugin), Loc.T("plugins.export-title")));

    /// <summary>The removed plugins, read off the window's thread (the quarantine list may be loading from disk).</summary>
    public async Task RefreshQuarantinedAsync()
    {
        var r = await OffUiAsync("plugins.quarantined", () => S.Quarantine.Items
            .Where(i => i.Source == PluginRemoval.QuarantineSource)
            .GroupBy(i => i.OperationId ?? i.Id)
            .Select(g => QuarantinedPlugin.From(g.Key, g.ToList()))
            .OrderByDescending(q => q.When)
            .ToList(), TimeSpan.FromMinutes(1));
        if (r.Value is not null)
        {
            PerformanceViewModel.Fill(Quarantined, r.Value);
        }
    }

    /// <summary>Puts every file of one removed plugin back where it was (Safeguard X plan, confirmation, verification).</summary>
    [RelayCommand]
    public async Task RestoreQuarantined(QuarantinedPlugin? q)
    {
        q ??= SelectedQuarantined;
        if (q is null)
        {
            return;
        }

        if (await DawRunningAsync())
        {
            return;
        }

        // Whole or nothing: if any file of the plugin exists again (a newer version was installed), nothing is put back,
        // so no plugin folder ever holds a mix of two versions.
        var taken = (await OffUiAsync("plugins.restore-check", () => q.Items.Where(i => S.FileSystem.Probe(i.OriginalPath) is not null).Select(i => i.OriginalPath).ToList())).Value;
        if (taken is null || taken.Count > 0)
        {
            Status = taken is null ? Loc.T("op.tool-not-started") : Loc.F("plugins.restore-exists", q.Name, taken[0]);
            return;
        }

        var actions = q.Items.Select((it, i) => new PlannedAction("r" + i, ActionKind.RestoreQuarantineItem, it.OriginalPath, null, it.Size, RiskLevel.Safe, "restore", true,
            new Dictionary<string, string> { ["itemId"] = it.Id, ["group"] = it.OperationId ?? it.Id })).ToList();
        var report = await ConfirmAndExecuteAsync(new OperationPlan("quarantine", "restore", S.Quarantine.Scope, actions, S.Clock.Now) { Transactional = true }, "plugins.restore-title",
            summaryOverride: Loc.F("plugins.restore-summary", q.Name, q.Items.Count, Format.Bytes(q.Bytes)));
        await RefreshQuarantinedAsync();
        if (report is { Executed: true })
        {
            // All or nothing: «restored» only when every file came back; otherwise it is all still in the quarantine.
            if (report.Succeeded == actions.Count)
            {
                Status = Loc.F("plugins.restored", q.Name, report.Succeeded);
            }
            else if (report.Outcomes.Any(o => o.Detail == "rollback-failed"))
            {
                // Some files came back and could not be put back in the quarantine (a music program opened meanwhile):
                // said with their names, so the plugin folder is never believed untouched.
                var back = (await OffUiAsync("plugins.restore-check", () => q.Items.Where(i => S.FileSystem.Probe(i.OriginalPath) is not null).Select(i => i.OriginalPath).ToList())).Value ?? [];
                Status = Loc.F("plugins.restore-half", q.Name, back.Count) + (back.Count > 0 ? "\n" + string.Join("\n", back.Take(5).Select(p => "• " + p)) : string.Empty)
                    + PageViewModel.ReasonsText(report);
            }
            else
            {
                Status = Loc.F("plugins.restore-kept", q.Name) + PageViewModel.ReasonsText(report);
            }
        }
    }

    public ObservableCollection<PluginRow> Plugins { get; } = [];

    /// <summary>The exact files of the last removal preview (all of them, also those not in the confirmation text).</summary>
    public ObservableCollection<string> PendingFiles { get; } = [];

    public ObservableCollection<string> Folders { get; } = [];

    public IReadOnlyList<string> Formats { get; }

    /// <summary>Read-only hints (same plugin in several formats, copies, overlapping folders): Titan never acts on them.</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> Suggestions { get; } = [];

    [ObservableProperty]
    private string _filter = string.Empty;

    [ObservableProperty]
    private string _formatFilter = "*";

    [ObservableProperty]
    private PluginRow? _selected;

    [ObservableProperty]
    private bool _hasMore;

    [ObservableProperty]
    private string _summary = string.Empty;

    public string CustomFolderText => Settings.PluginFolder is { } f ? Loc.T("plugins.custom-folder") + ": " + f : Loc.T("plugins.no-custom-folder");

    public string ProtectedListText => string.Join(", ", PluginProtection.DefaultPatterns.Concat(Settings.ProtectedPlugins));

    public IReadOnlyList<AudioPlugin> AllPlugins => _all.Select(r => r.Plugin).ToList();

    partial void OnFilterChanged(string value) => ApplyFilter();

    partial void OnFormatFilterChanged(string value) => ApplyFilter();

    private PluginProtection Protection() => new(Settings.ProtectedPlugins, Settings.ProtectedPluginPaths);

    private IEnumerable<PluginRoot> Roots()
    {
        var roots = S.PluginLocations.StandardRoots().ToList();
        if (!string.IsNullOrWhiteSpace(Settings.PluginFolder))
        {
            roots.Add(new PluginRoot(Settings.PluginFolder, PluginRootKind.Any, "user"));
        }

        return roots;
    }

    [RelayCommand]
    public Task Analyze() => AnalyzeRootsAsync(null);

    /// <summary>Scan of the standard folders, or only of the given ones (performance probe, tests).</summary>
    public async Task AnalyzeRootsAsync(IReadOnlyList<PluginRoot>? only)
    {
        if (!TryStartBusy())
        {
            return; // a removal or restore of this page is running: the list is read again when it ends
        }

        _signatures?.Cancel();
        Status = Loc.T("plugins.scanning");
        var ct = BeginWork();
        try
        {
            var programs = (await OffUiAsync("plugins.programs", () => S.Programs.List(), TimeSpan.FromSeconds(60), ct)).Value ?? [];
            var roots = only?.ToList() ?? Roots().ToList();
            var catalog = new PluginCatalog(S.FileSystem, S.Governor);
            var progress = new Progress<PluginScanProgress>(p => ProgressText = Loc.F("plugins.progress", p.Found, p.ItemsRead, p.Folder));
            var r = await S.Sentinel.RunAsync("plugins.scan", c => Task.Run(() => catalog.ScanAsync(roots, programs, Protection(), c, progress), c), TimeSpan.FromMinutes(5), ct, pausable: true);
            if (!r.Ok || r.Value is null)
            {
                Status = Format.Reason(r.Code);
                return;
            }

            // Rows, copies, vendor and folder lists for thousands of plugins: built away from the window's thread.
            var found = r.Value;
            var built = await OffUiAsync("plugins.rows", () =>
            {
                var rows = found.Plugins.Select(p => new PluginRow(p)).ToList();
                var dupes = PluginDuplicates.Find(found.Plugins);
                foreach (var row in rows)
                {
                    row.Duplicates = dupes.TryGetValue(row.Path, out var d) ? d : [];
                }

                var vendors = new[] { "*" }.Concat(rows.Select(x => x.Plugin.Vendor).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!)
                    .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)).ToList();
                var folders = new[] { "*" }.Concat(rows.Select(x => x.FolderText).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)).ToList();
                var present = found.Roots.Where(x => S.FileSystem.Probe(x.Path) is { IsDirectory: true }).Select(x => x.Path).ToList();
                var tips = PluginInsights.SeveralFormats(found.Plugins)
                    .Select(m => Loc.F("plugins.tip-formats", m.Name, string.Join(" + ", m.Formats.Select(f => f == PluginFormat.Vst3 ? "VST3" : f == PluginFormat.Vst2 ? "VST2" : "CLAP"))))
                    .Concat(PluginInsights.OverlappingFolders(present).Select(o => Loc.F("plugins.tip-overlap", o.Inner, o.Outer)))
                    .Concat(rows.Where(x => x.Duplicates.Count > 0).GroupBy(x => PluginDuplicates.Key(x.Plugin)).Select(g => Loc.F("plugins.tip-copies", g.First().Name, g.Count())))
                    .ToList();
                return (rows, vendors, folders, present, tips);
            }, TimeSpan.FromMinutes(2), ct);
            if (!built.Ok)
            {
                Status = Format.Reason(built.Code);
                return;
            }

            _all = built.Value.rows;
            PerformanceViewModel.Fill(Vendors, built.Value.vendors);
            PerformanceViewModel.Fill(PluginFolders, built.Value.folders);
            VendorFilter = "*";
            FolderFilter = "*";
            PerformanceViewModel.Fill(Folders, built.Value.present);
            PerformanceViewModel.Fill(Suggestions, built.Value.tips);
            ApplyFilter();
            Summary = Loc.F(Folders.Count == 1 ? "plugins.summary-one-folder" : "plugins.summary", _all.Count, _all.Count(p => p.Plugin.Format == PluginFormat.Vst3), _all.Count(p => p.Plugin.Format == PluginFormat.Vst2),
                _all.Count(p => p.Plugin.Format == PluginFormat.Clap), Folders.Count);
            // The summary has its own line on the page: the status only adds what was skipped, never the same line twice.
            Status = r.Value.Skipped.Count == 0 ? string.Empty : string.Join(" · ", r.Value.Skipped.Select(kv => Format.Reason(kv.Key) + " (" + kv.Value + ")"));
        }
        catch (OperationCanceledException)
        {
            Status = Loc.T("op.cancelled");
        }
        finally
        {
            EndWork();
            IsBusy = false;
            ProgressText = string.Empty;
        }

        _ = VerifySignaturesAsync(_all.ToList());
    }

    /// <summary>Authenticode for every plugin, after the list is shown: one at a time, low priority, cancellable.</summary>
    private async Task VerifySignaturesAsync(IReadOnlyList<PluginRow> rows)
    {
        _signatures?.Cancel();
        var cts = new CancellationTokenSource();
        _signatures = cts;
        long n = 0;
        foreach (var row in rows)
        {
            if (cts.IsCancellationRequested)
            {
                return;
            }

            var binary = row.Plugin.BinaryPath;
            if (binary is null)
            {
                row.SignatureText = "—";
                continue;
            }

            try
            {
                await S.Governor.CheckpointAsync(n++, cts.Token).ConfigureAwait(true);
                var r = await S.Sentinel.RunAsync("plugins.signature", c => Task.Run(() => S.Authenticode.Verify(binary), c), TimeSpan.FromSeconds(20), cts.Token).ConfigureAwait(true);
                var sig = r.Value;
                row.SetPlugin(row.Plugin with { Signature = sig?.Status, Signer = sig?.Signer });
                row.SignatureText = sig is null ? Format.Reason(r.Code) : Format.Signature(sig.Status) + (sig.Signer is { Length: > 0 } s ? " · " + s : string.Empty);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void ApplyFilter()
    {
        var rows = _all.Where(r =>
                (FormatFilter == "*" || r.FormatText == FormatFilter)
                && (VendorFilter == "*" || string.Equals(r.Plugin.Vendor, VendorFilter, StringComparison.CurrentCultureIgnoreCase))
                && (FolderFilter == "*" || string.Equals(r.FolderText, FolderFilter, StringComparison.OrdinalIgnoreCase))
                && (string.IsNullOrWhiteSpace(Filter) || r.Name.Contains(Filter, StringComparison.CurrentCultureIgnoreCase)
                    || (r.Plugin.Vendor?.Contains(Filter, StringComparison.CurrentCultureIgnoreCase) ?? false)
                    || r.Path.Contains(Filter, StringComparison.CurrentCultureIgnoreCase)));
        _filtered = Sorted(rows).ToList();
        PerformanceViewModel.Fill(Plugins, _filtered.Take(PageSize));
        HasMore = _filtered.Count > Plugins.Count;
    }

    private IEnumerable<PluginRow> Sorted(IEnumerable<PluginRow> rows)
    {
        var text = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<PluginRow> ordered = GroupByFolder ? rows.OrderBy(r => r.FolderText, StringComparer.OrdinalIgnoreCase) : rows.OrderBy(_ => 0);
        Func<PluginRow, object> key = SortBy switch
        {
            "format" => r => r.FormatText,
            "vendor" => r => r.Plugin.Vendor ?? "\uffff",
            "version" => r => r.Plugin.Version ?? string.Empty,
            "bits" => r => r.BitsText,
            "size" => r => r.SizeBytes,
            "date" => r => r.Plugin.LastWriteUtc,
            "path" => r => r.Path,
            "folder" => r => r.FolderText,
            _ => r => r.Name,
        };
        var cmp = Comparer<object>.Create((a, b) => a is string x && b is string y ? text.Compare(x, y) : Comparer<object>.Default.Compare(a, b));
        ordered = SortDescending ? ordered.ThenByDescending(key, cmp) : ordered.ThenBy(key, cmp);
        return ordered.ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void ShowMore()
    {
        foreach (var r in _filtered.Skip(Plugins.Count).Take(PageSize))
        {
            Plugins.Add(r);
        }

        HasMore = _filtered.Count > Plugins.Count;
    }

    /// <summary>«Dettagli» in the row menu: shows that plugin's panel (full path, duplicates, actions).</summary>
    [RelayCommand]
    public void ShowDetails(PluginRow? row)
    {
        if (row is not null)
        {
            Selected = row;
        }
    }

    [RelayCommand]
    public async Task OpenFolder(PluginRow? row)
    {
        var cmd = OfficialTools.ShowInFolder((row ?? Selected)?.Path);
        if (cmd is not null)
        {
            await S.Tools.LaunchOffUiAsync(cmd);
        }
    }

    [RelayCommand]
    public Task ExportCsv() => Export("plugin-audio.csv", PluginExport.ToCsv(_filtered.Select(r => r.Plugin)));

    [RelayCommand]
    public Task ExportText() => Export("plugin-audio.txt", PluginExport.ToText(_filtered.Select(r => r.Plugin)));

    private async Task Export(string name, string content) =>
        Status = await S.Dialogs.SaveTextAsync(Loc.T("plugins.export"), name, content) switch
        {
            SaveOutcome.Saved => Loc.F("plugins.exported", _filtered.Count),
            SaveOutcome.Failed => Loc.T("plugins.export-failed"),
            _ => Loc.T("op.cancelled"),
        };

    [RelayCommand]
    public void PickCustomFolder()
    {
        var f = S.Dialogs.PickFolder(Loc.T("plugins.custom-folder"));
        var c = WindowsPath.Canonicalize(f);
        if (f is null || !c.Allowed || WindowsPath.IsDriveRoot(c.CanonicalPath!))
        {
            Status = f is null ? Loc.T("op.cancelled") : Loc.T("plugins.folder-not-valid");
            return;
        }

        S.Settings.Save(Settings with { PluginFolder = c.CanonicalPath });
        OnPropertyChanged(nameof(CustomFolderText));
    }

    [RelayCommand]
    public void ClearCustomFolder()
    {
        S.Settings.Save(Settings with { PluginFolder = null });
        OnPropertyChanged(nameof(CustomFolderText));
    }

    /// <summary>Adds the plugin to the user's protected list (by path). Protecting is always allowed, also in Simple Mode.</summary>
    [RelayCommand]
    public void Protect(PluginRow? row)
    {
        row ??= Selected;
        if (row is null || row.IsProtected)
        {
            return;
        }

        S.Settings.Save(Settings with { ProtectedPluginPaths = [.. Settings.ProtectedPluginPaths, row.Path] });
        row.SetPlugin(row.Plugin with { IsProtected = true, ProtectedBy = "user" });
        S.Audit.Write("plugins", "protect", "ok", target: row.Path);
        Status = Loc.F("plugins.now-protected", row.Name);
    }

    /// <summary>Removes the user's protection (the built-in ARC protection cannot be removed).</summary>
    [RelayCommand]
    public void Unprotect(PluginRow? row)
    {
        row ??= Selected;
        if (row is null || row.Plugin.ProtectedBy != "user")
        {
            return;
        }

        S.Settings.Save(Settings with { ProtectedPluginPaths = Settings.ProtectedPluginPaths.Where(p => !string.Equals(p, row.Path, StringComparison.OrdinalIgnoreCase)).ToList() });
        var by = Protection().ProtectedBy(row.Name, row.Plugin.Vendor, row.Path);
        row.SetPlugin(row.Plugin with { IsProtected = by is not null, ProtectedBy = by });
        Status = row.IsProtected ? Loc.T("plugins.still-protected") : Loc.F("plugins.not-protected", row.Name);
    }

    /// <summary>The plugin's own program uninstaller, with the same checks as the Utilities page (never elevated by Titan).</summary>
    [RelayCommand]
    public async Task OfficialUninstall(PluginRow? row)
    {
        row ??= Selected;
        if (row is null)
        {
            return;
        }

        if (row.IsProtected)
        {
            Status = Loc.F("plugins.refused-protected", row.Name);
            return;
        }

        if (row.Plugin.Program is not { } program)
        {
            Status = Loc.T("plugins.no-program");
            return;
        }

        if (await DawRunningAsync())
        {
            return;
        }

        await LaunchOfficialUninstallerAsync(program, Loc.T("plugins.projects-warning"));
    }

    /// <summary>«Rimuovi plugin»: preview of the exact files → confirmation → move into quarantine (all or nothing).</summary>
    [RelayCommand]
    public async Task Remove(PluginRow? row)
    {
        row ??= Selected;
        if (row is null)
        {
            return;
        }

        if (!CanModify)
        {
            Status = ReadOnlyReason;
            return;
        }

        if (row.IsProtected)
        {
            Status = Loc.F("plugins.refused-protected", row.Name);
            S.Audit.Write("plugins", "remove.refused", PluginRemoval.Protected, target: row.Path);
            return;
        }

        if (await DawRunningAsync())
        {
            return;
        }

        var plugin = row.Plugin;
        var protection = Protection();
        var pr = await OffUiAsync("plugins.preview", () => PluginRemoval.CreatePlan(plugin, S.FileSystem, protection, S.Clock.Now), TimeSpan.FromSeconds(60));
        if (!pr.Ok || pr.Value is null)
        {
            Status = Format.Reason(pr.Code);
            return;
        }

        if (pr.Value.RefusalCode is { } refusal)
        {
            Status = Format.Reason(refusal);
            S.Audit.Write("plugins", "remove.refused", refusal, target: plugin.Path);
            return;
        }

        PerformanceViewModel.Fill(PendingFiles, pr.Value.Files);
        var plan = pr.Value.Plan!;
        var lines = pr.Value.Files.Take(200).Select(f => "• " + f);
        var summary = Loc.F("plugins.remove-summary", plugin.Name, pr.Value.Files.Count, Format.Bytes(plan.Actions.Sum(a => a.SizeBytes)))
            + "\n\n" + string.Join("\n", lines) + (pr.Value.Files.Count > 200 ? "\n" + Loc.F("op.and-more", pr.Value.Files.Count - 200) : string.Empty)
            + "\n\n" + Loc.T("plugins.projects-warning") + "\n\n" + Loc.T("plugins.remove-restorable");
        var report = await ConfirmAndExecuteAsync(plan, "plugins.remove-title", summaryOverride: summary);
        if (report is null)
        {
            return;
        }

        if (report.Executed && report.Succeeded == plan.Actions.Count)
        {
            await OffUiAsync("plugins.cleanup", () =>
            {
                PluginRemoval.RemoveEmptyFolders(plugin, S.FileSystem);
                return true;
            });
            _all.Remove(row);
            ApplyFilter();
            await RefreshQuarantinedAsync();
            PendingFiles.Clear();
            Status = Loc.F("plugins.removed", plugin.Name, report.Succeeded);
        }
        else if (report.Outcomes.Any(o => o.Detail == "rollback-failed"))
        {
            Status = Loc.T("plugins.kept-in-quarantine");
            await RefreshQuarantinedAsync();
        }
        else if (report.Outcomes.Any(o => o.ReasonCode == ReasonCodes.AccessDenied))
        {
            // Titan never elevates itself: a protected folder needs the plugin's own uninstaller.
            Status = Loc.T("plugins.access-denied");
        }
    }

    /// <summary>
    /// Several plugins at once: the same checks as one (not protected, no DAW open, exact files previewed), then ONE
    /// all-or-nothing plan into quarantine. Protected or unreadable plugins are left out and named.
    /// </summary>
    [RelayCommand]
    public async Task RemoveSelected(System.Collections.IEnumerable? selection)
    {
        var rows = selection?.OfType<PluginRow>().Distinct().ToList() ?? [];
        if (rows.Count == 0)
        {
            Status = Loc.T("startup.select-first");
            return;
        }

        if (rows.Count == 1)
        {
            await Remove(rows[0]);
            return;
        }

        if (!CanModify)
        {
            Status = ReadOnlyReason;
            return;
        }

        if (await DawRunningAsync())
        {
            return;
        }

        var protection = Protection();
        var candidates = rows.Where(r => !r.IsProtected).ToList();
        var pr = await OffUiAsync("plugins.preview", () => candidates.Select(r => (Row: r, Plan: PluginRemoval.CreatePlan(r.Plugin, S.FileSystem, protection, S.Clock.Now))).ToList(), TimeSpan.FromSeconds(120));
        if (!pr.Ok || pr.Value is null)
        {
            Status = Format.Reason(pr.Code);
            return;
        }

        var ok = pr.Value.Where(x => x.Plan.RefusalCode is null && x.Plan.Plan is not null).ToList();
        var skipped = rows.Except(ok.Select(x => x.Row)).Select(r => r.Name).ToList();
        foreach (var r in rows.Where(r => r.IsProtected))
        {
            S.Audit.Write("plugins", "remove.refused", PluginRemoval.Protected, target: r.Path);
        }

        if (ok.Count == 0)
        {
            Status = Loc.F("plugins.bulk-skipped", string.Join(", ", skipped));
            return;
        }

        // One confirmation for the whole selection, then ONE plan per plugin: each plugin stays its own group in the quarantine
        // (listed, restored, explained at start-up on its own), and each one is still moved whole or not at all.
        var files = ok.SelectMany(x => x.Plan.Files).ToList();
        PerformanceViewModel.Fill(PendingFiles, files);
        var summary = Loc.F("plugins.bulk-summary", ok.Count, files.Count, Format.Bytes(ok.Sum(x => x.Plan.Plan!.Actions.Sum(a => a.SizeBytes))))
            + "\n\n" + string.Join("\n", ok.Take(40).Select(x => "• " + x.Row.Name)) + (ok.Count > 40 ? "\n" + Loc.F("op.and-more", ok.Count - 40) : string.Empty)
            + (skipped.Count > 0 ? "\n\n" + Loc.F("plugins.bulk-skipped", string.Join(", ", skipped.Take(20))) : string.Empty)
            + "\n\n" + Loc.T("plugins.projects-warning") + "\n\n" + Loc.T("plugins.remove-restorable");
        var reports = await ConfirmAndExecuteEachAsync(ok.Select(x => x.Plan.Plan!).ToList(), "plugins.remove-title", summary);
        if (reports is null)
        {
            return;
        }

        var done = ok.Zip(reports).Where(p => p.Second is { Executed: true } r && r.Succeeded == p.First.Plan.Plan!.Actions.Count).Select(p => p.First).ToList();
        await OffUiAsync("plugins.cleanup", () =>
        {
            foreach (var x in done)
            {
                PluginRemoval.RemoveEmptyFolders(x.Row.Plugin, S.FileSystem);
            }

            return true;
        });
        foreach (var x in done)
        {
            _all.Remove(x.Row);
        }

        ApplyFilter();
        await RefreshQuarantinedAsync();
        if (done.Count == ok.Count)
        {
            PendingFiles.Clear();
            Status = Loc.F("plugins.bulk-removed", ok.Count);
        }
        else if (reports.Any(r => r?.Outcomes.Any(o => o.Detail == "rollback-failed") == true))
        {
            Status = Loc.T("plugins.kept-in-quarantine");
        }
        else if (reports.Any(r => r?.Outcomes.Any(o => o.ReasonCode == ReasonCodes.AccessDenied) == true))
        {
            Status = Loc.T("plugins.access-denied");
        }
        else
        {
            Status = Loc.F("plugins.bulk-partial", done.Count, ok.Count, string.Join(", ", ok.Except(done).Select(x => x.Row.Name)));
        }
    }

    private async Task<bool> DawRunningAsync()
    {
        var daws = (await OffUiAsync("plugins.daws", () => S.RunningDaws())).Value ?? [];
        if (daws.Count == 0)
        {
            return false;
        }

        Status = Loc.F("plugins.refused-daw", string.Join(", ", daws));
        S.Audit.Write("plugins", "remove.refused", PluginRemoval.DawRunning, detail: string.Join(", ", daws));
        return true;
    }

    public override async Task ActivateAsync()
    {
        await RefreshQuarantinedAsync();
        if (_all.Count == 0 && !IsBusy)
        {
            await Analyze();
        }
    }
}

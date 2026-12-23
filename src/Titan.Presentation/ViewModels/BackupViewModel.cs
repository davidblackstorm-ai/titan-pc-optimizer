using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Backup;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

public sealed partial class BackupViewModel : PageViewModel
{
    public BackupViewModel(TitanServices services)
        : base(services, "backup")
    {
    }

    [ObservableProperty]
    private string _source = string.Empty;

    [ObservableProperty]
    private string _destination = string.Empty;

    [ObservableProperty]
    private string _backupFolder = string.Empty;

    [ObservableProperty]
    private string _restoreTarget = string.Empty;

    [ObservableProperty]
    private double _progress;

    [RelayCommand]
    public void PickSource() => Source = S.Dialogs.PickFolder(Loc.T("backup.pick-source")) ?? Source;

    [RelayCommand]
    public void PickDestination() => Destination = S.Dialogs.PickFolder(Loc.T("backup.pick-destination")) ?? Destination;

    [RelayCommand]
    public void PickBackup() => BackupFolder = S.Dialogs.PickFolder(Loc.T("backup.pick-backup")) ?? BackupFolder;

    [RelayCommand]
    public void PickRestoreTarget() => RestoreTarget = S.Dialogs.PickFolder(Loc.T("backup.pick-restore")) ?? RestoreTarget;

    /// <summary>Destination must not be protected (Windows, Program Files, other profiles, cloud folders...).</summary>
    internal string? CheckWritable(string folder)
    {
        var c = WindowsPath.Canonicalize(folder);
        if (!c.Allowed)
        {
            return c.ReasonCode;
        }

        var p = S.Policy.CheckProtected(c.CanonicalPath!);
        return p.Allowed ? null : p.ReasonCode;
    }

    [RelayCommand]
    public async Task CreateAsync()
    {
        // A backup only writes a NEW folder at the chosen destination: allowed in Simple mode too.
        if (!CanModify)
        {
            Status = ReadOnlyReason;
            return;
        }

        var problem = CheckWritable(Destination) ?? (WindowsPath.Canonicalize(Source).Allowed ? null : ReasonCodes.NotFullyQualified);
        if (problem is not null)
        {
            Status = Format.Reason(problem);
            return;
        }

        if (!S.Dialogs.ConfirmOperation(Loc.T("backup.confirm-title"), Loc.F("backup.confirm-summary", Source, Destination), RiskLevel.Safe, Loc.T("backup.create")))
        {
            Status = Loc.T("op.cancelled");
            return;
        }

        if (BlockedNow("backup", "create"))
        {
            return;
        }

        if (!TryStartBusy())
        {
            return;
        }
        try
        {
            var engine = new BackupEngine(S.BackupIo) { Governor = S.Governor };
            var progress = new Progress<double>(v => Progress = v * 100);
            BackupResult r;
            try
            {
                var mine = BeginWork(); // «Interrompi» stops the copy: the backup's own files go, nothing else
                r = await S.Running.RunAsync(ct => Linked(mine, ct, t => engine.CreateAsync(Source, Destination, progress, t)));
            }
            catch (OperationCanceledException)
            {
                S.Audit.Write("backup", "backup.create", "cancelled", target: Destination);
                Status = Loc.T("backup.create-stopped");
                return;
            }

            S.Audit.Write("backup", "backup.create", r.Code, target: Destination, detail: $"files={r.FilesCopied};bytes={r.BytesCopied}");
            Status = r.Success ? Loc.F("backup.done", r.FilesCopied, Format.Bytes(r.BytesCopied), r.Manifest?.Skipped.Count ?? 0) : Format.Reason(r.Code);
            if (r.Success)
            {
                BackupFolder = Destination;
            }
        }
        finally
        {
            EndWork();
            IsBusy = false;
        }
    }

    /// <summary>Stopped by «Interrompi» on this page or by TITAN closing, whichever comes first.</summary>
    private static async Task<T> Linked<T>(CancellationToken page, CancellationToken app, Func<CancellationToken, Task<T>> work)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(page, app);
        return await work(both.Token);
    }

    [RelayCommand]
    public async Task VerifyAsync()
    {
        if (!TryStartBusy())
        {
            return;
        }
        try
        {
            var mine = BeginWork(); // a check of a slow or hung disk can be stopped, and closing TITAN stops it too
            var folder = BackupFolder;
            var r = await S.Running.RunAsync(ct => Linked(mine, ct, t => Task.Run(() => new BackupEngine(S.BackupIo) { Governor = S.Governor }.VerifyAsync(folder, t), t)));
            Status = r.Success ? Loc.F("backup.verify-ok", r.Checked) : Loc.F("backup.verify-bad", r.Missing.Count, r.Corrupted.Count);
        }
        catch (OperationCanceledException)
        {
            Status = Loc.T("op.cancelled");
        }
        finally
        {
            EndWork();
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RestoreAsync()
    {
        // Restore writes only into an EMPTY folder (the engine refuses any other): nothing is overwritten.
        if (!CanModify)
        {
            Status = ReadOnlyReason;
            return;
        }

        var problem = CheckWritable(RestoreTarget);
        if (problem is not null)
        {
            Status = Format.Reason(problem);
            return;
        }

        if (!S.Dialogs.ConfirmOperation(Loc.T("backup.restore-title"), Loc.F("backup.restore-summary", BackupFolder, RestoreTarget), RiskLevel.Low, Loc.T("backup.restore")))
        {
            Status = Loc.T("op.cancelled");
            return;
        }

        if (BlockedNow("backup", "restore"))
        {
            return;
        }

        if (!TryStartBusy())
        {
            return;
        }
        try
        {
            var progress = new Progress<double>(v => Progress = v * 100);
            S.Audit.Write("backup", "backup.restore", "started", target: RestoreTarget); // logged before the first file is written
            BackupResult r;
            try
            {
                var mine = BeginWork();
                r = await S.Running.RunAsync(ct => Linked(mine, ct, t => new BackupEngine(S.BackupIo) { Governor = S.Governor }.RestoreAsync(BackupFolder, RestoreTarget, progress, t)));
            }
            catch (OperationCanceledException)
            {
                S.Audit.Write("backup", "backup.restore", "cancelled", target: RestoreTarget);
                Status = Loc.F("backup.stopped", RestoreTarget);
                return;
            }

            S.Audit.Write("backup", "backup.restore", r.Code, target: RestoreTarget);
            Status = r.Success ? Loc.F("backup.restored", r.FilesCopied, Format.Bytes(r.BytesCopied)) : Format.Reason(r.Code);
        }
        finally
        {
            EndWork();
            IsBusy = false;
        }
    }
}

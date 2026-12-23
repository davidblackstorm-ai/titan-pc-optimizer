using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Studio;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

/// <summary>Studio Mode: detects DAWs, pauses background scans, protects projects and plugins. Never touches audio drivers or plugins.</summary>
public sealed partial class StudioViewModel : PageViewModel
{
    public StudioViewModel(TitanServices services)
        : base(services, "studio")
    {
        foreach (var f in services.Locations.StudioFolders)
        {
            ProtectedFolders.Add(f);
        }

        ProtectedTypes = string.Join("  ", new[] { ".als", ".alc", ".adg", ".flp", ".rpp", ".ptx", ".cpr", ".song", ".bwproject", ".aup3", ".vst3", ".dll" });
    }

    public ObservableCollection<string> RunningDaws { get; } = [];

    public ObservableCollection<string> ProtectedFolders { get; } = [];

    public string ProtectedTypes { get; }

    public bool PauseOnDaw
    {
        get => Settings.PauseOnDaw;
        set
        {
            S.Settings.Save(Settings with { PauseOnDaw = value });
            S.Governor.EnabledPauseReasons = S.Settings.Current.EnabledPauseReasons;
            OnPropertyChanged();
        }
    }

    /// <summary>Always on: enforced by Safeguard X in the backend, so there is deliberately no switch to turn it off.</summary>
    public string ProtectText => Loc.T("studio.protect-always");

    public string DawText => RunningDaws.Count == 0 ? Loc.T("studio.no-daw") : Loc.F("studio.daw-running", string.Join(", ", RunningDaws));

    public string PauseText => S.Governor.LastPauseReason == PauseReason.None ? Loc.T("studio.not-paused") : Loc.T("studio.paused");

    public override Task ActivateAsync()
    {
        return Refresh();
    }

    [RelayCommand]
    public async Task Refresh()
    {
        PerformanceViewModel.Fill(RunningDaws, (await OffUiAsync("studio.daws", () => S.RunningDaws())).Value ?? []);
        S.Governor.Evaluate();
        OnPropertyChanged(nameof(DawText));
        OnPropertyChanged(nameof(PauseText));
    }

    // ---- Studio tuning (power plan, USB selective suspend), reversible ---------------------------------

    [ObservableProperty]
    private bool _tunePlan = true;

    [ObservableProperty]
    private bool _tuneUsb = true;

    [ObservableProperty]
    private string _tuningStatus = string.Empty;

    /// <summary>A snapshot exists: the changes are on and «Annulla» puts them back (also after a restart).</summary>
    public bool TuningOn => StudioTuning.IsOn(S.StudioSnapshotFile);

    /// <summary>The banner: on with the way back saved, or on with a damaged way back (Annulla then puts Windows' defaults back).</summary>
    public string TuningOnText
    {
        get
        {
            _ = StudioTuning.ReadSnapshot(S.StudioSnapshotFile, out var damaged);
            return Loc.T(damaged ? "studio.snapshot-damaged" : "studio.tuning-on");
        }
    }

    public string NotificationsReason => Loc.T("studio.notifications-reason");

    [RelayCommand]
    public async Task ApplyTuning()
    {
        if (!CanModify)
        {
            TuningStatus = ReadOnlyReason;
            return;
        }

        var what = string.Join("\n", new[] { TunePlan ? "• " + Loc.T("studio.tune-plan") : null, TuneUsb ? "• " + Loc.T("studio.tune-usb") : null }.Where(x => x is not null));
        if (what.Length == 0)
        {
            TuningStatus = Loc.T("studio.nothing-chosen");
            return;
        }

        if (!S.Dialogs.ConfirmOperation(Loc.T("studio.tune-title"), Loc.F("studio.tune-summary", what), RiskLevel.Low, Loc.T("studio.tune-start")))
        {
            TuningStatus = Loc.T("op.cancelled");
            return;
        }

        if (BlockedNow("studio", "power-plan", s => TuningStatus = s))
        {
            return;
        }

        var r = (await OffUiAsync("studio.tune", () => StudioTuning.Apply(S.Power, S.StudioSnapshotFile, TunePlan, TuneUsb, S.Clock.Now))).Value;
        Report(r, "studio.apply");
    }

    [RelayCommand]
    public async Task RevertTuning()
    {
        // Putting the plan back is a change too: in safe mode it waits (safe mode ends when TITAN is closed and reopened).
        if (BlockedNow("studio", "power-plan", s => TuningStatus = s))
        {
            return;
        }

        var r = (await OffUiAsync("studio.revert", () => StudioTuning.Revert(S.Power, S.StudioSnapshotFile))).Value;
        Report(r, "studio.revert");
    }

    private void Report(StudioResult? r, string evt)
    {
        TuningStatus = Loc.T(r?.Code ?? "studio.power-unreadable");
        S.Audit.Write(Key, evt, r?.Ok == true ? "ok" : "failed", detail: r?.Code);
        OnPropertyChanged(nameof(TuningOn));
        OnPropertyChanged(nameof(TuningOnText));
    }

    /// <summary>Studio Protect is enforced by Safeguard X: DAW folders and project/plugin types are always protected, independent of this toggle's UI.</summary>
    public bool IsProjectFileProtected(string path) =>
        ProtectionPolicy.ProtectedExtensions.Contains(WindowsPath.GetExtension(path));
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

/// <summary>One read-only status; <see cref="SettingsUri"/> opens the Windows page where the user can change it (Titan never does).</summary>
public sealed record StatusLine(string Label, string Value, bool? Good, string? SettingsUri = null)
{
    public bool HasSettings => SettingsUri is not null;
}

public sealed partial class SecurityViewModel : PageViewModel
{
    private Task? _refreshing;

    public SecurityViewModel(TitanServices services)
        : base(services, "security")
    {
    }

    public ObservableCollection<StatusLine> Lines { get; } = [];

    [ObservableProperty]
    private string? _signatureText;

    [ObservableProperty]
    private bool? _signatureGood;

    /// <summary>VOLT Guard (ClamAV) is not shipped in this version: shown disabled with the reason.</summary>
    public string VoltGuardReason => Loc.T("guard.disabled-reason");

    public override Task ActivateAsync() => RefreshAsync();

    /// <summary>Re-entrant calls (page opened while a refresh runs) share the refresh in progress.</summary>
    [RelayCommand]
    public Task RefreshAsync() => _refreshing is { IsCompleted: false } running ? running : (_refreshing = RefreshCoreAsync());

    private async Task RefreshCoreAsync()
    {
        if (!TryStartBusy(say: false))
        {
            return;
        }

        try
        {
            var r = await S.Sentinel.RunAsync("security.status", _ => Task.Run(() => S.Security.Read()), TimeSpan.FromSeconds(45));
            Lines.Clear();
            if (!r.Ok || r.Value is null)
            {
                Status = Format.Reason(r.Code);
                return;
            }

            var s = r.Value;
            if (s.Antivirus is null)
            {
                Lines.Add(new StatusLine(Loc.T("security.antivirus"), Format.Reason(s.AntivirusUnavailableCode ?? string.Empty), null, Threat));
            }
            else if (s.Antivirus.Count == 0)
            {
                Lines.Add(new StatusLine(Loc.T("security.antivirus"), Loc.T("security.none-registered"), false, Threat));
            }
            else
            {
                foreach (var av in s.Antivirus)
                {
                    Lines.Add(new StatusLine(av.Name, Loc.F("security.av-state", YesNo(av.Enabled), YesNo(av.UpToDate)), av.Enabled == true && av.UpToDate == true, Threat));
                }
            }

            Lines.Add(new StatusLine(Loc.T("security.defender-service"), YesNo(s.DefenderServiceRunning), s.DefenderServiceRunning, Threat));
            Lines.Add(new StatusLine(Loc.T("security.defender-av"), YesNo(s.DefenderAntivirusEnabled), s.DefenderAntivirusEnabled, Threat));
            Lines.Add(new StatusLine(Loc.T("security.signatures"), Format.Date(s.DefenderSignatureDate), s.DefenderSignatureDate is { } d ? S.Clock.Now - d < TimeSpan.FromDays(7) : null, Threat));
            if (s.Firewall.Count == 0)
            {
                // Could not be read: said as unknown, never left out.
                Lines.Add(new StatusLine(Loc.T("security.firewall-any"), YesNo(null), null, "windowsdefender://network"));
            }

            foreach (var f in s.Firewall)
            {
                Lines.Add(new StatusLine(Loc.F("security.firewall", f.Name), YesNo(f.Enabled), f.Enabled, "windowsdefender://network"));
            }

            Lines.Add(new StatusLine(Loc.T("security.smartscreen"), YesNo(s.SmartScreenEnabled), s.SmartScreenEnabled, "windowsdefender://appbrowser"));
            Status = Loc.T("security.source-note");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task CheckSignature()
    {
        var f = S.Dialogs.PickFile(Loc.T("security.pick-file"));
        if (f is null)
        {
            return;
        }

        if (!TryStartBusy())
        {
            return;
        }
        var res = await OffUiAsync("security.authenticode", () => S.Authenticode.Verify(f), TimeSpan.FromSeconds(30));
        IsBusy = false;
        if (!res.Ok || res.Value is null)
        {
            SignatureGood = false;
            SignatureText = Format.Reason(res.Code);
            return;
        }

        var r = res.Value;
        SignatureGood = r.Status == SignatureStatus.Valid;
        SignatureText = Loc.F("security.signature-result", Path.GetFileName(f), Loc.T("signature." + r.Status.ToString().ToLowerInvariant()), r.Signer ?? "—", r.Issuer ?? "—", r.Thumbprint ?? "—");
    }

    private const string Threat = "windowsdefender://threat";

    /// <summary>Opens the Windows Security page for that line. Only pages in Titan's allowlist; nothing is changed.</summary>
    [RelayCommand]
    public async Task OpenSetting(StatusLine? line)
    {
        if (line?.SettingsUri is { } uri && OfficialTools.SettingsPage(uri) is { } cmd)
        {
            await S.Tools.LaunchOffUiAsync(cmd);
            S.Audit.Write(Key, "tool.launch", "settings", target: uri);
        }
    }

    [RelayCommand]
    public Task OpenWindowsSecurity() => S.Tools.LaunchOffUiAsync(OfficialTools.WindowsSecurity());

    private static string YesNo(bool? v) => v is null ? Loc.T("state.unknown") : Loc.T(v.Value ? "state.yes" : "state.no");
}

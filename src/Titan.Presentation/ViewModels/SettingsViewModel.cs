using VoltMachyne.Titan.Core.Utilities;
using VoltMachyne.Titan.Core.Operations;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.Presentation.ViewModels;

public sealed record Choice<T>(T Value, string LabelKey)
{
    public string Label => Loc.T(LabelKey);
}

public sealed partial class SettingsViewModel : PageViewModel
{
    public SettingsViewModel(TitanServices services)
        : base(services, "settings")
    {
        RefreshExclusions();
        S.Policy.Exclusions.Changed += (_, _) => RefreshExclusions();
    }

    /// <summary>The «Non toccare mai più» list, in plain words, each with «Togli».</summary>
    public ObservableCollection<ExclusionRow> ExclusionRules { get; } = [];

    public bool HasExclusions => ExclusionRules.Count > 0;

    /// <summary>Entries of the settings file TITAN does not understand (typed by hand): shown, because they protect nothing.</summary>
    public string UnreadExclusionsText
    {
        get
        {
            var unread = S.Settings.Current.PathExclusions.Where(e => VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(e) is null).ToList();
            return unread.Count == 0 ? string.Empty : Loc.T("settings.exclusions-unread") + "\n" + string.Join("\n", unread.Take(20).Select(e => "• " + e));
        }
    }

    public bool HasUnreadExclusions => UnreadExclusionsText.Length > 0;

    private void RefreshExclusions()
    {
        ExclusionRules.Clear();
        foreach (var r in S.Policy.Exclusions.Rules)
        {
            ExclusionRules.Add(new ExclusionRow(r));
        }

        OnPropertyChanged(nameof(HasExclusions));
        OnPropertyChanged(nameof(UnreadExclusionsText));
        OnPropertyChanged(nameof(HasUnreadExclusions));
    }

    /// <summary>What the user types as a new rule: a folder («D:\Musica»), a file type («.wav» or «*.wav») or a wildcard («D:\Progetti\**\render»).</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string _newExclusion = string.Empty;

    /// <summary>Adding a rule only makes TITAN leave more alone: it changes no file, so it needs no confirmation.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void AddExclusion()
    {
        var rule = VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(NewExclusion);
        if (rule is null)
        {
            Status = Loc.T("settings.exclusion-not-understood");
            return;
        }

        if (!S.Policy.Exclusions.Add(rule))
        {
            Status = Loc.T("settings.exclusion-already");
            return;
        }

        S.Audit.Write("exclusions", "exclusion.add", "ok", target: rule.Pattern);
        NewExclusion = string.Empty;
        Status = Loc.T("settings.exclusion-added");
    }

    /// <summary>Picks a folder to leave alone, with Windows' own folder window.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void PickExclusionFolder()
    {
        if (S.Dialogs.PickFolder(Loc.T("settings.exclusion-pick")) is { Length: > 0 } f)
        {
            NewExclusion = f;
            AddExclusion();
        }
    }

    /// <summary>Taking a rule away only makes TITAN look there again: it changes no file, so it needs no confirmation.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void RemoveExclusion(ExclusionRow? row)
    {
        if (row is not null && S.Policy.Exclusions.Remove(row.Rule))
        {
            S.Audit.Write("exclusions", "exclusion.remove", "ok", target: row.Rule.Pattern);
            Status = Loc.T("settings.exclusion-removed");
        }
    }

    public IReadOnlyList<Choice<ThemeChoice>> Themes { get; } =
        [new(ThemeChoice.System, "settings.theme-system"), new(ThemeChoice.Light, "settings.theme-light"), new(ThemeChoice.Dark, "settings.theme-dark")];

    public IReadOnlyList<Choice<string>> LanguageChoices { get; } =
        [new("system", "settings.lang-system"), new("it", "settings.lang-it"), new("en", "settings.lang-en")];

    public IReadOnlyList<Choice<ResourceProfile>> ProfileChoices { get; } =
        [new(ResourceProfile.VeryLow, "profile.verylow"), new(ResourceProfile.LowPower, "profile.lowpower"), new(ResourceProfile.Balanced, "profile.balanced"), new(ResourceProfile.Performance, "profile.performance")];

    public ObservableCollection<AuditEntry> AuditEntries { get; } = [];

    public Choice<ThemeChoice> Theme
    {
        get => Themes.FirstOrDefault(t => t.Value == Settings.Theme) ?? Themes[0];
        set => Save(Settings with { Theme = value.Value });
    }

    public IReadOnlyList<Choice<string>> MotionChoices { get; } =
        [new("auto", "settings.motion-auto"), new("full", "settings.motion-full"), new("reduced", "settings.motion-reduced"), new("off", "settings.motion-off")];

    public Choice<string> Motion
    {
        get => MotionChoices.FirstOrDefault(m => m.Value == Settings.Motion) ?? MotionChoices[0];
        set => Save(Settings with { Motion = value.Value });
    }

    public Choice<string> Language
    {
        get => LanguageChoices.FirstOrDefault(l => l.Value == Settings.Language) ?? LanguageChoices[0];
        set
        {
            Save(Settings with { Language = value.Value });
            Loc.Instance.Language = Loc.Resolve(value.Value);
        }
    }

    public Choice<ResourceProfile> Profile
    {
        get => ProfileChoices.FirstOrDefault(p => p.Value == Settings.Profile) ?? ProfileChoices.First(p => p.Value == ResourceProfile.Balanced);
        set
        {
            Save(Settings with { Profile = value.Value, ProfileDetected = true, ProfileReason = null });
            S.Governor.Profile = value.Value;
        }
    }

    public IReadOnlyList<Choice<bool>> CloseChoices { get; } =
        [new(true, "settings.close-tray"), new(false, "settings.close-exit")];

    /// <summary>What the window's X does: hide in the notification area (default) or exit.</summary>
    public Choice<bool> CloseBehavior
    {
        get => CloseChoices.First(c => c.Value == Settings.CloseToTray);
        set => Save(Settings with { CloseToTray = value.Value });
    }

    /// <summary>"Start with Windows": read from the registry each time (the truth), off by default.</summary>
    public bool StartWithWindows
    {
        get => S.Autostart.IsEnabled;
        set
        {
            var r = S.Autostart.SetEnabled(value);
            S.Audit.Write("settings", "autostart", r.Success ? (value ? "on" : "off") : "failed:" + r.ReasonCode);
            if (!r.Success)
            {
                S.Dialogs.Info(Loc.T("settings.autostart"), Loc.F("settings.autostart-failed", Format.Reason(r.ReasonCode)));
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Network drives in the tray drive selector (off by default: they can be slow or disconnected).</summary>
    public bool TrayNetworkDrives
    {
        get => Settings.TrayNetworkDrives;
        set => Save(Settings with { TrayNetworkDrives = value });
    }

    /// <summary>Why the first-run check picked this profile (empty once the user chose one).</summary>
    public string ProfileReasonText => Settings.ProfileReason is { Length: > 0 } k ? Loc.F("profile.auto", Loc.T(k)) : string.Empty;

    public bool ExperimentalFeatures
    {
        get => Settings.ExperimentalFeatures;
        set => Save(Settings with { ExperimentalFeatures = value });
    }

    public bool PauseOnFullscreen
    {
        get => Settings.PauseOnFullscreen;
        set => SavePause(Settings with { PauseOnFullscreen = value });
    }

    public bool PauseOnDaw
    {
        get => Settings.PauseOnDaw;
        set => SavePause(Settings with { PauseOnDaw = value });
    }

    public bool PauseOnBattery
    {
        get => Settings.PauseOnBattery;
        set => SavePause(Settings with { PauseOnBattery = value });
    }

    protected override void OnModificationStateChanged() => OnPropertyChanged(nameof(SafeModeText));

    public string SafeModeText => S.Sentinel.InSafeMode ? Loc.T("settings.safe-mode-on")
        : !S.LocationsValid ? Format.Reason(RefusalCodes.LocationsUnknown)
        : Loc.T("settings.safe-mode-off");

    public string AboutText => Loc.F("settings.about", S.AppVersion);

    /// <summary>Keys of what version 1.1.0 leaves out on purpose, each shown with its reason (<c>v110.out.KEY</c> and <c>.why</c>).</summary>
    public static readonly string[] LeftOutKeys = ["restore-point", "modify-repair", "startup-impact", "end-process", "security-extra", "browser-cache", "filter-chips", "studio-notifications"];

    /// <summary>«Non in questa versione»: what was planned and is not there, and why, in plain words.</summary>
    public IReadOnlyList<string> LeftOut => LeftOutKeys.Select(k => Loc.T("v110.out." + k) + " — " + Loc.T("v110.out." + k + ".why")).ToList();

    /// <summary>MIT licence, "AS IS": the same words as the installer's licence page.</summary>
    public string WarrantyText => Loc.T("settings.warranty");

    public string IssuesUrl => OfficialTools.IssuesUrl;

    [RelayCommand]
    public Task ReportIssue() => S.Tools.LaunchOffUiAsync(OfficialTools.ReportIssue());

    public string DataFolder => S.Locations.AppDataRoot;

    public override async Task ActivateAsync()
    {
        var r = await OffUiAsync("settings.audit", () => S.Audit.ReadRecent(100));
        PerformanceViewModel.Fill(AuditEntries, r.Value ?? []);
    }

    [RelayCommand]
    public void ResetModules()
    {
        foreach (var id in S.Sentinel.State.Modules.Keys.ToList())
        {
            S.Sentinel.ResetModule(id);
        }

        Status = Loc.T("settings.modules-reset");
    }

    /// <summary>Shown after damaged settings: the user checked the folders and plugins kept, and allows changes again.</summary>
    public bool ProtectionsNeedReview => S.Settings.ProtectionsUncertain;

    private bool Unreadable => S.Settings.LoadProblem is "settings.unreadable" or "settings.review-unreadable";

    public string ProtectionsReviewText => Loc.T(Unreadable ? "settings.unreadable-retry" : "settings.protections-review");

    public string ProtectionsButtonText => Loc.T(Unreadable ? "settings.unreadable-retry-button" : "settings.protections-confirm");

    [RelayCommand]
    private void ConfirmProtections()
    {
        var wasUnreadable = Unreadable;
        Status = Loc.T(S.Settings.ConfirmProtections() ? "settings.protections-confirmed"
            : wasUnreadable && Unreadable ? "settings.unreadable-still"
            : wasUnreadable ? "settings.protections-review"
            : "settings.protections-not-saved");
        S.Audit.Write("settings", "protections.confirmed", S.Settings.ProtectionsUncertain ? "failed" : "ok");
        OnPropertyChanged(string.Empty);
    }

    private void SavePause(AppSettings s)
    {
        Save(s);
        S.Governor.EnabledPauseReasons = s.EnabledPauseReasons;
    }

    private void Save(AppSettings s)
    {
        S.Settings.Save(s);
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>One «Non toccare mai più» rule as the user reads it.</summary>
public sealed class ExclusionRow(VoltMachyne.Titan.Core.Exclusions.ExclusionRule rule)
{
    public VoltMachyne.Titan.Core.Exclusions.ExclusionRule Rule { get; } = rule;

    public string Text => Rule.Kind switch
    {
        VoltMachyne.Titan.Core.Exclusions.ExclusionKind.Path => Rule.Pattern,
        VoltMachyne.Titan.Core.Exclusions.ExclusionKind.Extension => Loc.F("settings.exclusion-ext", Rule.Pattern),
        _ => Loc.F("settings.exclusion-glob", Rule.Pattern),
    };
}

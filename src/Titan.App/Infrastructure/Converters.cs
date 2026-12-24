using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.SystemInfo;
using VoltMachyne.Titan.Presentation.Localization;

namespace VoltMachyne.Titan.App.Infrastructure;

public sealed class BytesConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        long l => Format.Bytes(l),
        int i => Format.Bytes(i),
        _ => "—",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class DateConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        DateTimeOffset d => Format.Date(d),
        DateTime d => Format.Date(new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc))),
        _ => "—",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>true → Visible. With parameter "invert": true → Collapsed. Strings: non-empty → Visible. Other objects: non-null → Visible.</summary>
public sealed class VisibleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var visible = value switch
        {
            bool b => b,
            string s => !string.IsNullOrWhiteSpace(s),
            int i => i != 0,
            null => false,
            _ => true,
        };
        if (parameter as string == "invert")
        {
            visible = !visible;
        }

        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

/// <summary>Risk/state colors are always paired with text and an icon (never color alone).</summary>
public sealed class RiskBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value switch
        {
            RiskLevel.Safe or RiskLevel.Low => "Brush.Safe",
            RiskLevel.Medium => "Brush.Warning",
            RiskLevel.High or RiskLevel.Blocked => "Brush.Danger",
            FindingSeverity.Info => "Brush.Safe",
            FindingSeverity.Attention => "Brush.Warning",
            FindingSeverity.Problem => "Brush.Danger",
            true => "Brush.Safe",
            false => "Brush.Danger",
            _ => "Brush.TextMuted",
        };
        return Application.Current?.TryFindResource(key) as Brush ?? SystemColors.ControlTextBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class RiskGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        RiskLevel.Safe or RiskLevel.Low or FindingSeverity.Info or true => "\uE73E",
        RiskLevel.Medium or FindingSeverity.Attention => "\uE7BA",
        RiskLevel.High or RiskLevel.Blocked or FindingSeverity.Problem or false => "\uEA39",
        _ => "\uE946",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class JoinConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is IEnumerable<string> list ? string.Join(", ", list) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class ReasonConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string s && s.Length > 0 ? Format.Reason(s) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Quarantine list: parameter "name" → the file name, "by" → which part of TITAN moved it, in words.</summary>
public sealed class QuarantineTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not VoltMachyne.Titan.Core.Operations.QuarantineItem q)
        {
            return string.Empty;
        }

        return (parameter as string) switch
        {
            "by" => Loc.T(q.Source switch { "plugins" => "quarantine.by-plugins", "duplicates" => "quarantine.by-duplicates", _ => "quarantine.by-files" }),
            "why" => VoltMachyne.Titan.Presentation.ViewModels.QuarantineReason.Text(q.Source),
            _ => q.OriginalPath[(q.OriginalPath.LastIndexOf('\\') + 1)..],
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>WinGet list: a note for audio-chain packages (DAW, interface, ARC), empty for the others.</summary>
public sealed class WingetNoteConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is VoltMachyne.Titan.Core.Updates.WingetPackage p && VoltMachyne.Titan.Core.Updates.WingetSafety.IsAudioCritical(p) ? Loc.T("winget.held") : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>«*» (no filter) is shown as «Tutti» / «All»; any other value as it is.</summary>
public sealed class AllChoiceConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is "*" ? VoltMachyne.Titan.Presentation.Localization.Loc.T("plugins.all") : value?.ToString() ?? string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
}

/// <summary>A word Windows gives in English, shown translated: the binding gives the text key, the parameter the raw word as a fallback.</summary>
public sealed class KeyTextConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var key = values.Length > 0 ? values[0] as string : null;
        var raw = values.Length > 1 ? values[1]?.ToString() ?? string.Empty : string.Empty;
        return key is not null && Loc.Has(Loc.Instance.Language, key) ? Loc.T(key) : raw;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => [];
}

/// <summary>A program's install date as Windows stores it (yyyyMMdd), shown as a date in the user's language.</summary>
public sealed class InstallDateConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Format.InstallDate(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>True when the value is a text that is not empty (a button that needs a folder is greyed out without one).</summary>
public sealed class HasTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is string { Length: > 0 } s && !string.IsNullOrWhiteSpace(s);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

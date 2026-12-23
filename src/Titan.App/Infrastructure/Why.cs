using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using VoltMachyne.Titan.Presentation.Localization;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>
/// «Perché è grigio?»: every button, menu item and check box that is switched off says why, as a tooltip (shown also
/// while disabled) and as help text for screen readers. <see cref="TextProperty"/> carries the specific reason; with
/// none, a disabled control explains the common case: its operation is still running.
/// </summary>
public static class Why
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(Why), new PropertyMetadata(null, (d, _) => Apply(d)));

    /// <summary>Set by the control styles: turns the behaviour on for that control.</summary>
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(Why), new PropertyMetadata(false, OnEnabled));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);

    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    /// <summary>The reason a disabled control gives (null while it is enabled).</summary>
    public static string? Reason(UIElement e) => e.IsEnabled ? null
        : !string.IsNullOrWhiteSpace(GetText(e)) ? GetText(e)
        : e is FrameworkElement { ToolTip: string t } && !string.IsNullOrWhiteSpace(t) ? t
        : Loc.T("ui.disabled-busy");

    private static void OnEnabled(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is UIElement u && e.NewValue is true)
        {
            ToolTipService.SetShowOnDisabled(u, true);
            u.IsEnabledChanged += (_, _) => Apply(u);
            Apply(u);
        }
    }



    private static void Apply(DependencyObject d)
    {
        if (d is not FrameworkElement f || !GetEnabled(f))
        {
            return;
        }

        // A tooltip of the control's own (a description) stays; only an empty one, or one we put there, is replaced.
        var ours = f.ReadLocalValue(FrameworkElement.ToolTipProperty) is var v && (v == DependencyProperty.UnsetValue || ReferenceEquals(f.GetValue(OwnedProperty), v));
        var reason = Reason(f);
        if (ours)
        {
            if (reason is null)
            {
                f.ClearValue(FrameworkElement.ToolTipProperty);
            }
            else
            {
                f.ToolTip = reason;
                f.SetValue(OwnedProperty, reason);
            }
        }

        AutomationProperties.SetHelpText(f, reason ?? string.Empty);
        
    }

    private static readonly DependencyProperty OwnedProperty = DependencyProperty.RegisterAttached("Owned", typeof(object), typeof(Why));
}

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using VoltMachyne.Titan.App.Infrastructure;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;

namespace VoltMachyne.Titan.App.Services;

/// <summary>Real dialogs. The confirmation needs an explicit tick before "Confirm" is enabled; Cancel is the default.</summary>
public sealed class WpfDialogService : IDialogService
{
    public bool ConfirmOperation(string title, string summary, RiskLevel risk, string confirmLabel)
    {
        var w = new ConfirmWindow(title, summary, risk, confirmLabel) { Owner = ActiveWindow() };
        return w.ShowDialog() == true;
    }

    /// <summary>A themed message (never the unstyled Windows message box).</summary>
    public void Info(string title, string message) => new InfoWindow(title, message) { Owner = ActiveWindow() }.ShowDialog();

    public string? PickFolder(string title)
    {
        var d = new OpenFolderDialog { Title = title, Multiselect = false };
        return d.ShowDialog(ActiveWindow()) == true ? d.FolderName : null;
    }

    public string? PickFile(string title)
    {
        var d = new OpenFileDialog { Title = title, CheckFileExists = true, Multiselect = false, DereferenceLinks = false };
        return d.ShowDialog(ActiveWindow()) == true ? d.FileName : null;
    }

    public async Task<SaveOutcome> SaveTextAsync(string title, string suggestedName, string content)
    {
        var ext = Path.GetExtension(suggestedName);
        var d = new SaveFileDialog { Title = title, FileName = suggestedName, DefaultExt = ext, Filter = $"{ext.TrimStart('.').ToUpperInvariant()} (*{ext})|*{ext}", OverwritePrompt = true, DereferenceLinks = false };
        if (d.ShowDialog(ActiveWindow()) != true)
        {
            return SaveOutcome.Cancelled;
        }

        var file = d.FileName;
        try
        {
            // A file the user named in the system dialog: written whole (UTF-8 with BOM, so Excel reads accents), off the
            // window's thread.
            await Task.Run(() => File.WriteAllText(file, content, new System.Text.UTF8Encoding(true)));
            return SaveOutcome.Saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return SaveOutcome.Failed;
        }
    }

    public bool CopyText(string text)
    {
        // Another program can hold the clipboard for a moment: a few short tries, then an honest "not copied".
        for (var i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                System.Threading.Thread.Sleep(30);
            }
        }

        return false;
    }

    // Only a window that is on screen can own a dialog (WPF refuses a never-shown owner): otherwise the dialog stands alone.
    private static Window? ActiveWindow() =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
        ?? (Application.Current?.MainWindow is { IsVisible: true } main ? main : null);
}

public sealed class ConfirmWindow : Window
{
    public ConfirmWindow(string title, string summary, RiskLevel risk, string confirmLabel)
    {
        Title = title;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 640;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Brush.Window");
        SetResourceReference(ForegroundProperty, "Brush.Text");
        TextStyle.ApplyTo(this);

        var root = new StackPanel { Margin = new Thickness(20) };
        var head = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        head.SetResourceReference(StyleProperty, "Text.H2");
        root.Children.Add(head);

        var riskRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 10) };
        var riskBrush = (Brush)new RiskBrushConverter().Convert(risk, typeof(Brush), null!, Loc.Instance.Culture);
        var glyph = new TextBlock { Text = (string)new RiskGlyphConverter().Convert(risk, typeof(string), null!, Loc.Instance.Culture), Foreground = riskBrush, Margin = new Thickness(0, 0, 8, 0) };
        glyph.SetResourceReference(StyleProperty, "Text.Icon");
        glyph.Foreground = riskBrush;
        riskRow.Children.Add(glyph);
        riskRow.Children.Add(new TextBlock { Text = Loc.T("op.risk-label") + ": " + Format.Risk(risk), Foreground = riskBrush, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(riskRow);

        var body = new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap };
        body.SetResourceReference(StyleProperty, "Text.Body");
        root.Children.Add(new ScrollViewer { Content = body, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 12) });

        var check = new CheckBox { Content = new TextBlock { Text = Loc.T("op.confirm-check"), TextWrapping = TextWrapping.Wrap } };
        AutomationProperties.SetName(check, Loc.T("op.confirm-check"));
        root.Children.Add(check);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = Loc.T("op.cancel"), IsCancel = true, IsDefault = true };
        AutomationProperties.SetName(cancel, Loc.T("op.cancel"));
        var ok = new Button { Content = confirmLabel, IsEnabled = false };
        ok.SetResourceReference(StyleProperty, "Button.Primary");
        AutomationProperties.SetName(ok, confirmLabel);
        check.Checked += (_, _) => ok.IsEnabled = true;
        check.Unchecked += (_, _) => ok.IsEnabled = false;
        ok.Click += (_, _) => DialogResult = check.IsChecked == true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) => cancel.Focus();
    }
}

/// <summary>Plain message with one «OK» button, in the app's theme (light, dark, high contrast).</summary>
public sealed class InfoWindow : Window
{
    public InfoWindow(string title, string message)
    {
        Title = title;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 640;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Brush.Window");
        SetResourceReference(ForegroundProperty, "Brush.Text");
        TextStyle.ApplyTo(this);

        var root = new StackPanel { Margin = new Thickness(20) };
        var head = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        head.SetResourceReference(StyleProperty, "Text.H2");
        root.Children.Add(head);
        var body = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        body.SetResourceReference(StyleProperty, "Text.Body");
        root.Children.Add(new ScrollViewer { Content = body, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var ok = new Button { Content = Loc.T("ui.ok"), IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        ok.SetResourceReference(StyleProperty, "Button.Primary");
        AutomationProperties.SetName(ok, Loc.T("ui.ok"));
        ok.Click += (_, _) => DialogResult = true;
        root.Children.Add(ok);
        Content = root;
        Loaded += (_, _) => ok.Focus();
    }
}

/// <summary>The app's text settings (font, 14 px, crisp text) for windows built in code.</summary>
internal static class TextStyle
{
    public static void ApplyTo(Window w)
    {
        w.SetResourceReference(Window.FontFamilyProperty, "Font.Ui");
        w.FontSize = 14;
        Controls.CrispText.Apply(w, new DpiScale(1, 1));
        w.Loaded += (_, _) => Controls.CrispText.Apply(w, VisualTreeHelper.GetDpi(w));
        w.DpiChanged += (_, e) => Controls.CrispText.Apply(w, e.NewDpi);
        w.UseLayoutRounding = true;
        w.SnapsToDevicePixels = true;
    }
}

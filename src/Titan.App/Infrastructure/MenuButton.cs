using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>The «⋯» button of a row: a click (or Enter/Space) opens the same menu as the right click, under the button.</summary>
public static class MenuButton
{
    public static readonly DependencyProperty OpensContextMenuProperty =
        DependencyProperty.RegisterAttached("OpensContextMenu", typeof(bool), typeof(MenuButton), new PropertyMetadata(false, OnChanged));

    public static bool GetOpensContextMenu(DependencyObject d) => (bool)d.GetValue(OpensContextMenuProperty);

    public static void SetOpensContextMenu(DependencyObject d, bool value) => d.SetValue(OpensContextMenuProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ButtonBase b)
        {
            b.Click -= OnClick;
            if ((bool)e.NewValue)
            {
                b.Click += OnClick;
            }
        }
    }

    private static void OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu } b)
        {
            menu.PlacementTarget = b;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }
}

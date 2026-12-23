using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>
/// A DataGrid whose rows come in pages: a click on a column header asks the view model to sort the whole list
/// (the command gets the column's SortMemberPath), instead of sorting only the rows on screen.
/// </summary>
public static class GridSort
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
        "Command", typeof(ICommand), typeof(GridSort), new PropertyMetadata(null, OnChanged));

    public static ICommand? GetCommand(DependencyObject d) => (ICommand?)d?.GetValue(CommandProperty);

    public static void SetCommand(DependencyObject d, ICommand? value) => d?.SetValue(CommandProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
        {
            return;
        }

        grid.Sorting -= OnSorting;
        if (e.NewValue is not null)
        {
            grid.Sorting += OnSorting;
        }
    }

    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        var grid = (DataGrid)sender;
        e.Handled = true;
        var key = e.Column.SortMemberPath;
        var cmd = GetCommand(grid);
        if (string.IsNullOrEmpty(key) || cmd is null || !cmd.CanExecute(key))
        {
            return;
        }

        // The arrow in the header follows the order the view model now uses.
        var next = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        foreach (var c in grid.Columns)
        {
            c.SortDirection = null;
        }

        cmd.Execute(key);
        e.Column.SortDirection = next;
    }
}

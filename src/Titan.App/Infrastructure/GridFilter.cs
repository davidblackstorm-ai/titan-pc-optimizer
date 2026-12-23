using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>
/// «Filtra» for a list: rows stay only if one of their texts (names, paths, publishers…) contains every typed word,
/// ignoring case. Only the view changes: the view model's list and any action on it are untouched.
/// </summary>
public static class GridFilter
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(GridFilter), new PropertyMetadata(string.Empty, OnChanged));

    public static string GetText(DependencyObject d) => (string)(d?.GetValue(TextProperty) ?? string.Empty);

    public static void SetText(DependencyObject d, string value) => d?.SetValue(TextProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ItemsControl list)
        {
            Apply(list, e.NewValue as string);
        }
    }

    internal static void Apply(ItemsControl list, string? text)
    {
        if (list.ItemsSource is not IEnumerable source)
        {
            return;
        }

        var words = (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var view = CollectionViewSource.GetDefaultView(source);
        if (view is null || !view.CanFilter)
        {
            return;
        }

        view.Filter = words.Length == 0 ? null : item => Matches(item, words);
    }

    /// <summary>True when every word is found in one of the item's public texts (one level deep, e.g. a row's Item).</summary>
    public static bool Matches(object? item, IReadOnlyList<string> words)
    {
        if (item is null)
        {
            return false;
        }

        var texts = Texts(item).ToList();
        return words.All(w => texts.Any(t => t.Contains(w, StringComparison.CurrentCultureIgnoreCase)));
    }

    private static IEnumerable<string> Texts(object item, int depth = 0)
    {
        if (item is string s)
        {
            yield return s;
            yield break;
        }

        foreach (var p in item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0)
            {
                continue;
            }

            object? v;
            try
            {
                v = p.GetValue(item);
            }
            catch (TargetInvocationException)
            {
                continue;
            }

            switch (v)
            {
                case string text:
                    yield return text;
                    break;
                case Enum or ValueType:
                    break;
                case not null when depth == 0 && v is not IEnumerable && v.GetType().Namespace?.StartsWith("VoltMachyne", StringComparison.Ordinal) == true:
                    foreach (var t in Texts(v, 1))
                    {
                        yield return t;
                    }

                    break;
            }
        }
    }
}

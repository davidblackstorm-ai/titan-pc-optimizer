using System.Windows.Data;
using System.Windows.Markup;
using VoltMachyne.Titan.Presentation.Localization;

namespace VoltMachyne.Titan.App.Infrastructure;

/// <summary>XAML: Text="{l:Tr nav.overview}". Live binding: switching language updates every text at once.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding("[" + Key + "]") { Source = Loc.Instance, Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}

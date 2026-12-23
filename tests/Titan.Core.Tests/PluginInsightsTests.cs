using VoltMachyne.Titan.Core.Plugins;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class PluginInsightsTests
{
    private static AudioPlugin P(string name, PluginFormat f, string? vendor = "Acme") => new()
    {
        Id = name + f, Name = name, Format = f, Vendor = vendor, Path = @"C:\Program Files\Common Files\VST3\" + name + "." + f, RootPath = @"C:\Program Files\Common Files\VST3",
    };

    [Fact]
    public void The_same_plugin_in_several_formats_is_found_and_suffixes_do_not_matter()
    {
        var r = PluginInsights.SeveralFormats([P("Synth", PluginFormat.Vst3), P("Synth x64", PluginFormat.Vst2), P("Other", PluginFormat.Vst3), P("Synth", PluginFormat.Clap, "Someone else")]);
        var m = Assert.Single(r);
        Assert.Equal([PluginFormat.Vst3, PluginFormat.Vst2], m.Formats);
    }

    [Fact]
    public void A_scan_folder_inside_another_is_reported_once_and_siblings_are_not()
    {
        var r = PluginInsights.OverlappingFolders([@"C:\VST", @"C:\VST\Synths\", @"C:\VST2", @"D:\Plugins"]);
        var o = Assert.Single(r);
        Assert.Equal(@"C:\VST\Synths", o.Inner);
        Assert.Equal(@"C:\VST", o.Outer);
    }
}

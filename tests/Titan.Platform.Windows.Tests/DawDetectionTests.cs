using VoltMachyne.Titan.Platform.Windows.Providers;
using Xunit;

namespace VoltMachyne.Titan.Platform.Windows.Tests;

public sealed class DawDetectionTests
{
    [Theory]
    [InlineData("Cubase15")]
    [InlineData("Nuendo14")]
    [InlineData("Studio One 8")]
    [InlineData("Ableton Live 13 Suite")]
    [InlineData("Dorico5")]
    [InlineData("WaveLab Pro 12")]
    [InlineData("Bitwig Studio")]
    [InlineData("reaper")]
    [InlineData("FL64")]
    [InlineData("Komplete Kontrol")]
    [InlineData("Vienna Ensemble Pro")]
    [InlineData("VST Live")]
    [InlineData("Audacity")]
    [InlineData("Carla")]
    [InlineData("MuLab")]
    [InlineData("obs64")]
    [InlineData("RX 11 Audio Editor")]
    public void New_and_known_versions_of_a_daw_are_seen_as_running(string name) => Assert.True(WindowsActivityMonitor.IsDawProcess(name));

    [Theory]
    [InlineData("explorer")]
    [InlineData("notepad")]
    [InlineData("chrome")]
    [InlineData("Obsidian")]
    [InlineData("Sonarr")]
    [InlineData("OBSBOT_Center")]
    [InlineData("Elements Organizer")]
    [InlineData("Unifying")]
    [InlineData("Logitech")]
    [InlineData("Reasonable")]
    public void Ordinary_programs_are_not_daws(string name) => Assert.False(WindowsActivityMonitor.IsDawProcess(name));

    [Fact]
    public void Element_the_chat_app_is_not_a_daw_but_element_the_plugin_host_is()
    {
        Assert.False(WindowsActivityMonitor.IsDawProcess("Element", () => @"C:\Users\u\AppData\Local\element-desktop\app-1.11.0\Element.exe|Element|Element"));
        Assert.True(WindowsActivityMonitor.IsDawProcess("Element", () => @"C:\Program Files\Kushview\Element\Element.exe|Kushview, LLC|Element"));
        Assert.True(WindowsActivityMonitor.IsDawProcess("Element", () => null)); // cannot be read: the safe side
        Assert.True(WindowsActivityMonitor.IsDawProcess("Element"));
    }
}

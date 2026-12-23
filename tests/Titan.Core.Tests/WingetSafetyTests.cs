using VoltMachyne.Titan.Core.Updates;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class WingetSafetyTests
{
    [Theory]
    [InlineData("Ableton Live 12 Suite", "Ableton.Live.12.Suite")]
    [InlineData("ARC System 4", "IKMultimedia.ARC4")]
    [InlineData("Focusrite Control 2", "Focusrite.FocusriteControl2")]
    [InlineData("REAPER", "Cockos.REAPER")]
    [InlineData("Realtek Audio Console", "9N7PCX3M6PW0")]
    public void Audio_critical_packages_are_recognised(string name, string id) =>
        Assert.True(WingetSafety.IsAudioCritical(new WingetPackage(name, id, "1", "2", "winget")));

    [Theory]
    [InlineData("7-Zip", "7zip.7zip")]
    [InlineData("Mozilla Firefox", "Mozilla.Firefox")]
    [InlineData("Arcade Hub", "Some.ArcadeHub")] // «ARC» only as a whole word
    [InlineData("Paint.NET", "dotPDN.PaintDotNet")]
    public void Ordinary_packages_are_not(string name, string id) =>
        Assert.False(WingetSafety.IsAudioCritical(new WingetPackage(name, id, "1", "2", "winget")));

    [Theory]
    [InlineData("Microsoft Visual C++ 2015-2022 Redistributable (x64)", "Microsoft Corporation", true)]
    [InlineData("Microsoft .NET Desktop Runtime - 8.0.11", "Microsoft Corporation", true)]
    [InlineData("ARC System 4", "IK Multimedia", true)]
    [InlineData("Focusrite USB Audio Driver", "Focusrite Audio Engineering", true)]
    [InlineData("Some Synth", "Native Instruments", true)]
    [InlineData("7-Zip 24.08", "Igor Pavlov", false)]
    [InlineData("Mozilla Firefox", "Mozilla", false)]
    public void Programs_others_depend_on_are_protected(string name, string publisher, bool expected) =>
        Assert.Equal(expected, WingetSafety.IsProtectedProgram(name, publisher));
}

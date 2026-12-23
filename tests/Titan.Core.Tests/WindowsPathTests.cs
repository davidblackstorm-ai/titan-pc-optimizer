using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.Tests;

public class WindowsPathTests
{
    [Theory]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\a.tmp", @"C:\Users\mario\AppData\Local\Temp\a.tmp")]
    [InlineData(@"c:/users/mario/x.txt", @"C:\users\mario\x.txt")]
    [InlineData(@"C:\\Users\\\mario\\x", @"C:\Users\mario\x")]
    [InlineData(@"C:\Users\mario\Musica\Città d'arte – è.mp3", @"C:\Users\mario\Musica\Città d'arte – è.mp3")]
    [InlineData(@"C:\Users\mario\文件\🎵 track.wav", @"C:\Users\mario\文件\🎵 track.wav")]
    [InlineData(@"C:\", @"C:\")]
    public void Accepts_and_normalizes_drive_absolute_paths(string input, string expected)
    {
        var r = WindowsPath.Canonicalize(input);
        Assert.True(r.Allowed, r.ReasonCode);
        Assert.Equal(expected, r.CanonicalPath);
    }

    [Theory]
    [InlineData(null, ReasonCodes.Empty)]
    [InlineData("", ReasonCodes.Empty)]
    [InlineData("   ", ReasonCodes.Empty)]
    [InlineData(@"\\server\share\file.txt", ReasonCodes.UncOrDevicePath)]
    [InlineData(@"//server/share/file.txt", ReasonCodes.UncOrDevicePath)]
    [InlineData(@"\\?\C:\Windows\System32", ReasonCodes.UncOrDevicePath)]
    [InlineData(@"\\?\UNC\server\share", ReasonCodes.UncOrDevicePath)]
    [InlineData(@"\\.\PhysicalDrive0", ReasonCodes.UncOrDevicePath)]
    [InlineData(@"\??\C:\Windows", ReasonCodes.UncOrDevicePath)]
    [InlineData(@"C:relative\file.txt", ReasonCodes.NotFullyQualified)]
    [InlineData(@"\Windows\System32", ReasonCodes.NotFullyQualified)]
    [InlineData(@"relative\file.txt", ReasonCodes.NotFullyQualified)]
    [InlineData(@"1:\x", ReasonCodes.NotFullyQualified)]
    [InlineData(@"C:\Users\mario\Temp\..\..\..\Windows\System32", ReasonCodes.Traversal)]
    [InlineData(@"C:\Users\mario\.\Temp", ReasonCodes.Traversal)]
    [InlineData(@"C:/Users/mario/../other", ReasonCodes.Traversal)]
    [InlineData(@"C:\Users\mario\file.txt:hidden", ReasonCodes.AlternateDataStream)]
    [InlineData(@"C:\Users\mario\file.txt::$DATA", ReasonCodes.AlternateDataStream)]
    [InlineData(@"C:\Users\mario\CON", ReasonCodes.ReservedName)]
    [InlineData(@"C:\Users\mario\nul.txt", ReasonCodes.ReservedName)]
    [InlineData(@"C:\Users\mario\COM1.log", ReasonCodes.ReservedName)]
    [InlineData(@"C:\Users\mario\lpt9", ReasonCodes.ReservedName)]
    [InlineData(@"C:\Users\mario\file.", ReasonCodes.TrailingDotOrSpace)]
    [InlineData(@"C:\Users\mario\file ", ReasonCodes.TrailingDotOrSpace)]
    [InlineData(@"C:\Users\mario\ file", ReasonCodes.TrailingDotOrSpace)]
    [InlineData(@"C:\PROGRA~1\App", ReasonCodes.PossibleShortName)]
    [InlineData(@"C:\Users\MARIO~1\x", ReasonCodes.PossibleShortName)]
    [InlineData(@"C:\Users\mario\a*.txt", ReasonCodes.InvalidCharacters)]
    [InlineData(@"C:\Users\mario\a?.txt", ReasonCodes.InvalidCharacters)]
    [InlineData("C:\\Users\\mario\\a\u0000b", ReasonCodes.InvalidCharacters)]
    [InlineData("C:\\Users\\mario\\a\tb", ReasonCodes.InvalidCharacters)]
    [InlineData("C:\\Users\\mario\\invoice\u202Etxt.exe", ReasonCodes.SpoofingCharacters)]
    [InlineData("C:\\Users\\mario\\zero\u200Bwidth", ReasonCodes.SpoofingCharacters)]
    [InlineData("C:\\Users\\mario\\bom\uFEFF", ReasonCodes.SpoofingCharacters)]
    public void Rejects_dangerous_forms(string? input, string code)
    {
        var r = WindowsPath.Canonicalize(input);
        Assert.False(r.Allowed);
        Assert.Equal(code, r.ReasonCode);
    }

    [Fact]
    public void Long_paths_are_supported_up_to_the_limit()
    {
        var seg = new string('a', 200);
        var path = @"C:\Users\mario\" + string.Join('\\', Enumerable.Repeat(seg, 100));
        Assert.True(path.Length > 260);
        Assert.True(WindowsPath.Canonicalize(path).Allowed);

        var tooLong = @"C:\" + new string('b', WindowsPath.MaxLength);
        Assert.Equal(ReasonCodes.TooLong, WindowsPath.Canonicalize(tooLong).ReasonCode);
    }

    [Theory]
    [InlineData(@"C:\Temp\a", @"C:\Temp", true)]
    [InlineData(@"C:\Temp", @"C:\Temp", true)]
    [InlineData(@"c:\temp\A", @"C:\TEMP", true)]
    [InlineData(@"C:\Temp2\a", @"C:\Temp", false)]
    [InlineData(@"C:\Tem", @"C:\Temp", false)]
    [InlineData(@"D:\Temp\a", @"C:\Temp", false)]
    public void IsSameOrUnder_uses_segment_boundaries(string path, string root, bool expected) =>
        Assert.Equal(expected, WindowsPath.IsSameOrUnder(path, root));

    [Fact]
    public void Combine_refuses_separators_in_child_names()
    {
        Assert.False(WindowsPath.Combine(@"C:\Temp", @"..\Windows").Allowed);
        Assert.False(WindowsPath.Combine(@"C:\Temp", "a/b").Allowed);
        Assert.False(WindowsPath.Combine(@"C:\Temp", "..").Allowed);
        Assert.Equal(@"C:\Temp\x.txt", WindowsPath.Combine(@"C:\Temp", "x.txt").CanonicalPath);
    }

    [Fact]
    public void Parent_and_name_helpers()
    {
        Assert.Equal(@"C:\", WindowsPath.GetParent(@"C:\a"));
        Assert.Null(WindowsPath.GetParent(@"C:\"));
        Assert.Equal("b.txt", WindowsPath.GetFileName(@"C:\a\b.txt"));
        Assert.Equal(".txt", WindowsPath.GetExtension(@"C:\a\b.txt"));
        Assert.Equal(string.Empty, WindowsPath.GetExtension(@"C:\a\.gitignore"));
    }
}

using VoltMachyne.Titan.Core.Utilities;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class CommandLineTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --minimized", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Program Files\\App\\app.exe --tray", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Tools\\run.exe", "C:\\Tools\\run.exe")]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL", "rundll32.exe")]
    [InlineData("C:\\a\\b.cmd /x", "C:\\a\\b.cmd")]
    [InlineData("\"C:\\unterminated\\app.exe", "C:\\unterminated\\app.exe")]
    public void Finds_the_program_file(string command, string expected) => Assert.Equal(expected, CommandLine.ExecutableOf(command));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"\"")]
    public void Nothing_usable_is_null(string? command) => Assert.Null(CommandLine.ExecutableOf(command));

    [Fact]
    public void Exe_inside_a_word_is_not_cut_there() =>
        Assert.Equal("C:\\x.exec\\tool", CommandLine.ExecutableOf("C:\\x.exec\\tool -a"));
}

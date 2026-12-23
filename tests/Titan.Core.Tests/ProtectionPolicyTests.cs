using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Testing;

namespace VoltMachyne.Titan.Core.Tests;

public class ProtectionPolicyTests
{
    private readonly ProtectionPolicy _policy = new(TestLocations.Default());
    private readonly OperationScope _temp = new("t", [@"C:\Users\mario\AppData\Local\Temp"]);

    [Theory]
    [InlineData(@"C:\Windows\System32\kernel32.dll")]
    [InlineData(@"c:\WINDOWS\system32\drivers\etc\hosts")]
    [InlineData(@"C:\Windows\WinSxS\x.manifest")]
    [InlineData(@"C:\Windows\Temp\x.tmp")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files (x86)\App\app.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\x.dat")]
    [InlineData(@"C:\Boot\BCD")]
    [InlineData(@"C:\EFI\Microsoft\Boot\bootmgfw.efi")]
    [InlineData(@"C:\Recovery\WindowsRE\Winre.wim")]
    [InlineData(@"C:\System Volume Information\x")]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\x")]
    [InlineData(@"C:\pagefile.sys")]
    [InlineData(@"C:\hiberfil.sys")]
    [InlineData(@"D:\Windows\System32\x.dll")]
    [InlineData(@"D:\Recovery\x")]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData(@"C:\Users\luigi\AppData\Local\Temp\x.tmp")]
    [InlineData(@"C:\Users\Public\Documents\x.txt")]
    [InlineData(@"C:\Users\Default\NTUSER.DAT")]
    [InlineData(@"C:\Users\mario")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\mario\OneDrive\Documenti\tesi.docx")]
    [InlineData(@"C:\Users\mario\Dropbox\x.txt")]
    [InlineData(@"C:\Users\mario\AppData\Local\Google\Chrome\User Data\Default\Cookies")]
    [InlineData(@"C:\Users\mario\AppData\Roaming\Mozilla\Firefox\Profiles\x\logins.json")]
    [InlineData(@"C:\Users\mario\AppData\Local\Packages\App\LocalState\x")]
    [InlineData(@"C:\Users\mario\AppData\Roaming\Microsoft\Protect\key")]
    [InlineData(@"C:\Program Files\Common Files\VST3\Synth.vst3")]
    [InlineData(@"C:\Users\mario\Documents\Ableton\Project.als")]
    [InlineData(@"C:\Users\mario\AppData\Local\Programs\PC Optimizer Pro Titan\app.exe")]
    [InlineData(@"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition")]
    public void Protected_locations_are_always_denied(string path)
    {
        var r = _policy.CheckProtected(WindowsPath.Canonicalize(path).CanonicalPath!);
        Assert.False(r.Allowed, path);
    }

    [Fact]
    public void Protected_locations_are_denied_even_if_a_scope_includes_them()
    {
        // A malicious or buggy scope that names a protected folder must not unlock it.
        var scope = new OperationScope("evil", [@"C:\Windows", @"C:\Users\luigi", @"C:\Users\mario\OneDrive"]);
        Assert.Equal(ReasonCodes.ProtectedLocation, _policy.CheckTarget(@"C:\Windows\System32\x.log", scope).ReasonCode);
        Assert.Equal(ReasonCodes.ProtectedLocation, _policy.CheckTarget(@"C:\Users\luigi\x.log", scope).ReasonCode);
        Assert.Equal(ReasonCodes.ProtectedLocation, _policy.CheckTarget(@"C:\Users\mario\OneDrive\x.log", scope).ReasonCode);
    }

    [Fact]
    public void Drive_root_can_never_be_a_scope() =>
        Assert.Throws<ArgumentException>(() => new OperationScope("root", [@"C:\"]));

    [Fact]
    public void Scope_with_traversal_is_rejected() =>
        Assert.Throws<ArgumentException>(() => new OperationScope("x", [@"C:\Users\mario\..\luigi"]));

    [Fact]
    public void Target_inside_scope_is_allowed() =>
        Assert.True(_policy.CheckTarget(@"C:\Users\mario\AppData\Local\Temp\sub\old.tmp", _temp).Allowed);

    [Theory]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp2\x.tmp")]
    [InlineData(@"C:\Users\mario\Documents\x.tmp")]
    [InlineData(@"D:\Users\mario\AppData\Local\Temp\x.tmp")]
    public void Target_outside_or_equal_to_scope_root_is_denied(string path)
    {
        var r = _policy.CheckTarget(path, _temp);
        Assert.False(r.Allowed);
    }

    [Theory]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\..\..\Roaming\x")]
    [InlineData(@"\\attacker\share\x")]
    [InlineData(@"C:\Users\mario\AppData\Local\Temp\x.tmp:ads")]
    [InlineData(@"C:\Users\mario\AppData\Local\TEMP~1\x.tmp")]
    public void Malformed_targets_are_denied_before_scope_checks(string path) =>
        Assert.False(_policy.CheckTarget(path, _temp).Allowed);

    [Theory]
    [InlineData("x.db")]
    [InlineData("x.sqlite")]
    [InlineData("mail.pst")]
    [InlineData("vault.kdbx")]
    [InlineData("song.flp")]
    [InlineData("mix.rpp")]
    [InlineData("live.ALS")]
    [InlineData("plugin.dll")]
    [InlineData("disk.vhdx")]
    public void Protected_file_types_are_denied_inside_scope(string name) =>
        Assert.Equal(ReasonCodes.ProtectedExtension, _policy.CheckTarget(@"C:\Users\mario\AppData\Local\Temp\" + name, _temp).ReasonCode);

    [Fact]
    public void App_data_children_are_never_reachable_by_ordinary_actions_even_through_a_matching_scope()
    {
        // The quarantine is emptied only by its own store (PurgeQuarantineItem), never by quarantine/recycle/rename.
        var q = new OperationScope("q", [@"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition\Quarantine"]);
        Assert.False(_policy.CheckTarget(@"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition\Quarantine\1\data.bin", q).Allowed);
        Assert.False(_policy.CheckTarget(@"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition\settings.json", q).Allowed);
    }
}

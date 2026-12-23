using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Plugins;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Testing;

namespace Titan.Audit.Core.Tests;

// Audit of v1.0.1 (new code): VST Manager path rule and protection. Each test asserts the SAFE behaviour.
public sealed class AuditCoreTests3
{
    private static readonly ProtectionPolicy Policy = new(TestLocations.Default());

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files\Common Files")]
    [InlineData(@"C:\Program Files (x86)")]
    [InlineData(@"C:\ProgramData")]
    [InlineData(@"C:\ProgramData\VST3")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\mario")]
    [InlineData(@"C:\Users\mario\Documents")]
    [InlineData(@"C:\Users\mario\Desktop")]
    [InlineData(@"C:\Users\mario\Downloads")]
    [InlineData(@"C:\Users\mario\AppData\Local")]
    [InlineData(@"C:\Users\mario\AppData\Roaming")]
    [InlineData(@"C:\Users\mario\AppData\Local\Programs")]
    [InlineData(@"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition")]
    [InlineData(@"C:\Program Files\WindowsApps")]
    [InlineData(@"C:\Program Files\Windows Defender")]
    [InlineData(@"C:\Program Files\Common Files\microsoft shared")]
    [InlineData(@"\\server\share\VST")]
    [InlineData(@"C:\Program Files\Common Files\VST3\..\..")]
    public void A_broad_or_system_folder_is_never_a_plugin_folder_that_can_be_emptied(string root)
    {
        Assert.False(Policy.IsAcceptablePluginRoot(root), root);
        OperationScope scope;
        try
        {
            scope = new OperationScope("plugins", [root]);
        }
        catch (ArgumentException)
        {
            return; // refused even as a scope: safe
        }

        Assert.False(Policy.CheckPluginTarget(root.TrimEnd('\\') + @"\something.dll", scope).Allowed, root);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Common Files\VST3", @"C:\Program Files\Common Files\VST3\Synth.vst3")]
    [InlineData(@"C:\Program Files\Steinberg\VSTPlugins", @"C:\Program Files\Steinberg\VSTPlugins\Old.dll")]
    public void A_real_plugin_folder_allows_its_plugins(string root, string target)
    {
        Assert.True(Policy.IsAcceptablePluginRoot(root));
        Assert.True(Policy.CheckPluginTarget(target, new OperationScope("plugins", [root])).Allowed);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Common Files\VST3\..\..\..\Windows\System32\kernel32.dll")]
    [InlineData(@"C:\Program Files\Common Files\VST3")]
    [InlineData(@"C:\Users\luigi\Documents\VST\x.dll")]
    [InlineData(@"C:\Program Files\Common Files\VST3\x.vst3:evil")]
    [InlineData(@"C:\Program Files\Common Files\VST3\PROGRA~1\x.dll")]
    public void Plugin_rule_refuses_traversal_the_root_itself_other_users_and_tricks(string target)
    {
        var scope = new OperationScope("plugins", [@"C:\Program Files\Common Files\VST3", @"C:\Users\luigi\Documents\VST"]);
        Assert.False(Policy.CheckPluginTarget(target, scope).Allowed, target);
    }

    [Theory]
    [InlineData("ARC System 3", "IK Multimedia")]
    [InlineData("ARC 4", "IK Multimedia Production srl")]
    [InlineData("ARC Studio", null)]
    [InlineData("ARC System 3", null)]
    [InlineData("ARC 4", null)]          // VST2 / single-file VST3 without version info: the file name is all we have
    [InlineData("ARC 3", null)]
    public void IK_ARC_room_correction_is_always_protected(string name, string? vendor)
    {
        Assert.NotNull(new PluginProtection(null, null).ProtectedBy(name, vendor, $@"C:\Program Files\Common Files\VST3\{name}.vst3"));
    }

    [Fact]
    public void Protected_plugin_cannot_be_planned_even_if_the_list_says_otherwise()
    {
        var fs = new InMemoryFileSystem();
        var p = new AudioPlugin { Id = "1", Name = "Room", Vendor = "IK Multimedia", Format = PluginFormat.Vst3, Path = @"C:\Program Files\Common Files\VST3\Room.vst3", RootPath = @"C:\Program Files\Common Files\VST3", IsProtected = false };
        var r = PluginRemoval.CreatePlan(p, fs, new PluginProtection(null, null), DateTimeOffset.UtcNow);
        Assert.Null(r.Plan);
        Assert.Equal(PluginRemoval.Protected, r.RefusalCode);
    }
}

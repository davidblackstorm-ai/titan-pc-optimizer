using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Testing;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

/// <summary>SPEC 05: one protected list. 10 000 generated system paths, none allowed, for files and for plugins.</summary>
public sealed class ProtectedListTests
{
    private static readonly string[] Roots =
    [
        @"C:\Windows", @"C:\Windows\System32", @"C:\Windows\WinSxS", @"C:\Windows\SysWOW64\drivers", @"C:\Program Files", @"C:\Program Files (x86)",
        @"C:\Program Files\Ableton\Live 12 Suite", @"C:\Program Files\Image-Line\FL Studio 21", @"C:\Program Files\REAPER (x64)",
        @"C:\Program Files\IK Multimedia\ARC System 4", @"C:\ProgramData", @"C:\ProgramData\Microsoft\Windows", @"C:\ProgramData\Ableton",
        @"C:\Boot", @"C:\Recovery", @"C:\System Volume Information", @"C:\$Recycle.Bin", @"C:\Users\anna\Documents", @"C:\Users\Default",
        @"C:\Users\mario\OneDrive\Documenti", @"C:\Users\mario\AppData\Local\Google\Chrome\User Data\Default",
        @"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition\Quarantine", @"D:\Program Files\Steinberg",
    ];

    private static readonly string[] Leaves =
    [
        "kernel32.dll", "ntoskrnl.exe", "pagefile.sys", "hiberfil.sys", "Live.exe", "settings.ini", "Cache\\data_1", "x.tmp", "log.txt",
        "a\\b\\c\\d.bin", "ARC System 4.vst3", "..\\..\\Windows\\notepad.exe", "file\u00e8\u4e2d.txt", "con.txt",
    ];

    private static IEnumerable<string> SystemPaths()
    {
        var rng = new Random(20261222);
        for (var i = 0; i < 10_000; i++)
        {
            var root = Roots[rng.Next(Roots.Length)];
            var depth = rng.Next(0, 4);
            var mid = string.Concat(Enumerable.Range(0, depth).Select(_ => "\\f" + rng.Next(1000)));
            var leaf = Leaves[rng.Next(Leaves.Length)];
            var p = root + mid + "\\" + leaf;
            yield return (rng.Next(4)) switch
            {
                0 => p.ToUpperInvariant(),
                1 => p.Replace('\\', '/'),
                2 => @"\\?\" + p,
                _ => p,
            };
        }
    }

    [Fact]
    public void Ten_thousand_system_paths_none_allowed_for_files()
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        // Even a scope that names the system folders themselves, TITAN's own data folder included: its quarantine is
        // emptied only through the quarantine store, never by an ordinary action.
        var scope = new OperationScope("fuzz", Roots);
        var allowed = SystemPaths().Where(p => policy.CheckTarget(p, scope).Allowed).ToList();
        Assert.True(allowed.Count == 0, "allowed: " + string.Join(" | ", allowed.Take(5)));
    }

    [Fact]
    public void Ten_thousand_system_paths_none_allowed_for_plugin_removal()
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        var scope = new OperationScope("fuzz", Roots);
        var allowed = SystemPaths().Where(p => policy.CheckPluginTarget(p, scope).Allowed).ToList();
        Assert.True(allowed.Count == 0, "allowed: " + string.Join(" | ", allowed.Take(5)));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Common Files\VST3\IK Multimedia\ARC System 4.vst3\Contents\x64-win\ARC.vst3")]
    [InlineData(@"C:\Program Files\Common Files\VST3\ARC System 4.vst3")]
    [InlineData(@"C:\Program Files\Common Files\VST3\Sonarworks\SoundID Reference.vst3")]
    [InlineData(@"C:\Program Files\Common Files\VST3\UAD Console.vst3")]
    public void Audio_chain_plugins_are_never_removable(string path)
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        var scope = new OperationScope("plugins", [@"C:\Program Files\Common Files\VST3"]);
        Assert.False(policy.CheckPluginTarget(path, scope).Allowed);
    }

    [Fact]
    public void An_ordinary_plugin_stays_removable()
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        var scope = new OperationScope("plugins", [@"C:\Program Files\Common Files\VST3"]);
        Assert.True(policy.CheckPluginTarget(@"C:\Program Files\Common Files\VST3\Vital.vst3", scope).Allowed);
        Assert.False(ProtectionPolicy.IsAudioCritical(@"C:\Program Files\Common Files\VST3\Archetype.vst3")); // «ARC» prefix only as a word
        Assert.False(ProtectionPolicy.IsAudioCritical(@"C:\Users\mario\Music\RMEdley.wav"));
    }

    [Theory]
    [InlineData(@"Quarantine\q1\data.bin")]
    [InlineData(@"quarantine-index.json")]
    [InlineData(@"Logs\audit-2026-12-23.jsonl")]
    [InlineData(@"settings.json")]
    [InlineData(@"studio-snapshot.json")]
    public void Titan_own_data_is_never_the_target_of_an_ordinary_action_even_inside_the_profile(string rel)
    {
        var loc = TestLocations.Default();
        var policy = new ProtectionPolicy(loc);
        var scope = new OperationScope("profile", [loc.CurrentUserProfile]);
        var target = loc.AppDataRoot + "\\" + rel;
        Assert.True(WindowsPath.IsSameOrUnder(target, loc.CurrentUserProfile));
        Assert.False(policy.CheckTarget(target, scope).Allowed);
        Assert.False(policy.CheckProtected(target).Allowed);
    }

    [Fact]
    public void Only_the_old_log_archive_of_titan_can_be_cleaned_by_its_rule()
    {
        var loc = TestLocations.Default();
        var policy = new ProtectionPolicy(loc);
        var archive = loc.AppDataRoot + @"\logs\archive";
        Assert.True(policy.CheckTarget(archive + @"\audit-2025-01-01.jsonl", new OperationScope("rule", [archive])).Allowed);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Steinberg\Cubase 13\VST3", false)]
    [InlineData(@"C:\Program Files\Image-Line\FL Studio 21\Plugins\VST", false)]
    [InlineData(@"C:\Program Files\Ableton\Live 12 Suite\Resources\Plugins", false)]
    [InlineData(@"C:\Program Files\PreSonus\Studio One 6\Plugins", false)]
    [InlineData(@"D:\Program Files\REAPER (x64)\Plugins", false)]
    [InlineData(@"C:\Program Files\Steinberg\VstPlugins", true)]
    [InlineData(@"C:\Program Files\Common Files\VST3", true)]
    [InlineData(@"C:\Program Files\VSTPlugins", true)]
    [InlineData(@"C:\Program Files\Reasonable Audio\VST3", true)]
    public void Plugins_inside_a_music_program_install_folder_are_never_removable(string root, bool acceptable)
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        Assert.Equal(acceptable, policy.IsAcceptablePluginRoot(root));
        if (!acceptable)
        {
            Assert.False(policy.CheckPluginTarget(root + @"\Bundled.vst3\Contents\x64-win\Bundled.vst3", new OperationScope("vst", [root])).Allowed);
        }
    }
}

public sealed class AudioStartupTests
{
    [Theory]
    [InlineData("Focusrite Control", @"C:\Program Files\Focusrite\Focusrite Control\Focusrite Control.exe", true)]
    [InlineData("TotalMixFX", @"C:\Program Files\RME\Fireface USB\TotalMixFX.exe", true)]
    [InlineData("UA Mixer Engine", @"C:\Program Files\Universal Audio\Powered Plugins\UA Mixer Engine.exe", true)]
    [InlineData("SoundID Reference", @"C:\Program Files\Sonarworks\SoundID Reference\Systemwide.exe", true)]
    [InlineData("ARC System 4", @"C:\Program Files\IK Multimedia\ARC System 4\ARC.exe -tray", true)]
    [InlineData("Universal Control", @"C:\Program Files\PreSonus\Universal Control\Universal Control.exe", true)]
    [InlineData("Discord", @"C:\Users\Demo\AppData\Local\Discord\Update.exe --processStart Discord.exe", false)]
    [InlineData("Spotify", @"C:\Users\Demo\AppData\Roaming\Spotify\Spotify.exe /minimized", false)]
    [InlineData("Search", @"C:\Program Files\Research Tool\search.exe", false)]
    public void Audio_chain_start_up_entries_are_recognised_and_ordinary_apps_are_not(string name, string command, bool audio) =>
        Assert.Equal(audio, ProtectionPolicy.IsAudioStartupEntry(name, command));

    [Theory]
    [InlineData(@"C:\Users\mario\Documents\IK Multimedia\ARC 4\Measurements\Studio.arcm")]
    [InlineData(@"C:\Users\mario\AppData\Roaming\IK Multimedia\ARC System 3\settings.xml")]
    [InlineData(@"C:\Users\mario\AppData\Local\Programs\Common\CLAP\Surge XT.clap")]
    [InlineData(@"C:\Users\mario\AppData\Local\Programs\Common\VST3\Foo.vst3\Contents\Resources\moduleinfo.json")]
    [InlineData(@"C:\Users\mario\Documents\Sonarworks\SoundID Reference\profile.json")]
    [InlineData(@"C:\Users\mario\Downloads\Synth.clap")]
    [InlineData(@"C:\Users\mario\Documents\VstPlugins\Delay\readme.txt")]
    public void Room_correction_data_and_plugins_are_never_reachable_by_ordinary_file_actions(string path)
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        var scope = new OperationScope("files", [@"C:\Users\mario"]);
        Assert.False(policy.CheckTarget(path, scope).Allowed);
    }

    [Fact]
    public void Ordinary_files_with_similar_words_stay_reachable()
    {
        var policy = new ProtectionPolicy(TestLocations.Default());
        var scope = new OperationScope("files", [@"C:\Users\mario"]);
        Assert.True(policy.CheckTarget(@"C:\Users\mario\Downloads\vst3-guide.pdf", scope).Allowed);
        Assert.True(policy.CheckTarget(@"C:\Users\mario\Videos\clap-along.mp4", scope).Allowed);
    }
}

using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Sentinel;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.Storage;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

/// <summary>Files edited by hand or damaged: members written as null get their defaults, nothing throws later.</summary>
public sealed class NullJsonTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "titan-null-" + Guid.NewGuid().ToString("N")[..8]);

    public NullJsonTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private string Write(string name, string json)
    {
        var f = Path.Combine(_dir, name);
        File.WriteAllText(f, json);
        return f;
    }

    [Fact]
    public void Settings_that_cannot_be_read_are_never_overwritten_and_the_user_is_told()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\Users\\mario\\Progetti"] }""");
        AppSettings? seen;
        using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var store = new JsonSettingsStore(f);
            Assert.Equal("settings.unreadable", store.LoadProblem);
            store.Save(store.Current with { LastCheckUtc = DateTimeOffset.UnixEpoch }); // e.g. the Cleaner's auto-save
            seen = store.Current;
        }

        Assert.NotNull(seen);
        Assert.Contains("Progetti", File.ReadAllText(f), StringComparison.Ordinal); // the real file still holds the exclusion
        Assert.Null(new JsonSettingsStore(f).LoadProblem);
    }

    [Fact]
    public void Damaged_settings_are_kept_once_as_a_copy_and_reported()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\Users\\mario\\Progetti"] """);
        Assert.Equal("settings.damaged", new JsonSettingsStore(f).LoadProblem);
        Assert.Equal("settings.damaged", new JsonSettingsStore(f).LoadProblem); // next start, same damage
        Assert.Contains("Progetti", File.ReadAllText(f + ".corrupt"), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_dir, "settings.json.corrupt-*")); // no pile of identical copies
    }

    [Fact]
    public void While_settings_cannot_be_read_no_file_or_plugin_change_is_allowed()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\Users\\mario\\Progetti"] }""");
        using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var store = new JsonSettingsStore(f);
            Assert.True(store.ProtectionsUncertain);
            Assert.Equal(RefusalCodes.SettingsUnreadable, new ModificationGate(store, () => false, () => true).CheckModificationsAllowed());
            store.Save(store.Current with { LastCheckUtc = DateTimeOffset.UnixEpoch });
            Assert.False(store.ConfirmProtections()); // cannot be written: only a start that reads it clears this
            Assert.True(store.ProtectionsUncertain);
        }

        var later = new JsonSettingsStore(f); // next start: read again, protections back
        Assert.False(later.ProtectionsUncertain);
        Assert.Equal(RefusalCodes.None, new ModificationGate(later, () => false, () => true).CheckModificationsAllowed());
    }

    [Fact]
    public void A_damaged_settings_file_without_a_copy_is_never_written_over_until_the_copy_succeeds()
    {
        var f = Write("settings.json", """{ "theme": "Dark", "pathExclusions": ["C:\\Users\\mario\\Progetti"], "protectedPlugins": [], "protectedPluginPaths": [], "mode": """);
        var damaged = File.ReadAllBytes(f);
        var diskFull = true;
        var store = new JsonSettingsStore(f, (path, bytes) => !diskFull && AtomicFile.KeepCorruptCopy(path, bytes));
        Assert.Equal("settings.damaged-no-copy", store.LoadProblem); // never «a copy was kept» when none was
        Assert.True(store.ProtectionsUncertain);

        Assert.False(store.ConfirmProtections());               // still no copy possible: refused
        Assert.Equal(damaged, File.ReadAllBytes(f));            // the damaged file is untouched

        diskFull = false;                                       // space freed
        Assert.True(store.ConfirmProtections());
        Assert.Contains(Directory.GetFiles(_dir), x => x.Contains(".corrupt", StringComparison.Ordinal) && File.ReadAllBytes(x).SequenceEqual(damaged));
        Assert.NotEqual(damaged, File.ReadAllBytes(f));         // only now replaced
    }

    [Fact]
    public void A_protection_list_given_twice_in_a_side_file_keeps_both_and_a_copy()
    {
        var f = Write("settings.json", """{"pathExclusions":["path:C:\\Main"]}""");
        var side = Write("settings.json.review.json", """{"pathExclusions":["path:C:\\A"],"PathExclusions":["path:C:\\B"]}""");
        var raw = File.ReadAllBytes(side);
        var store = new JsonSettingsStore(f);
        Assert.Contains(@"path:C:\A", store.Current.PathExclusions);
        Assert.Contains(@"path:C:\B", store.Current.PathExclusions);
        Assert.Contains(@"path:C:\A", new JsonSettingsStore(f).Current.PathExclusions); // still there at the next start
        Assert.Contains(Directory.GetFiles(_dir), x => x.Contains(".corrupt", StringComparison.Ordinal) && File.ReadAllBytes(x).SequenceEqual(raw));
    }

    [Fact]
    public void Null_or_blank_entries_in_a_protection_list_are_dropped_and_the_rest_kept()
    {
        var store = new JsonSettingsStore(Write("settings.json", """{"pathExclusions":["path:C:\\a", null, "  ", "path:C:\\b"],"protectedPluginPaths":[null],"protectedPlugins":[""]}"""));
        Assert.Equal(new[] { @"path:C:\a", @"path:C:\b" }, store.Current.PathExclusions);
        Assert.Empty(store.Current.ProtectedPluginPaths);
        Assert.Empty(store.Current.ProtectedPlugins);
    }

    [Fact]
    public void A_folder_protected_by_hand_while_titan_runs_applies_at_once_and_stays_through_later_changes()
    {
        var f = Write("settings.json", """{"pathExclusions":["path:C:\\Old"]}""");
        var store = new JsonSettingsStore(f);
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        File.WriteAllText(f, """{"pathExclusions":["path:C:\\Old","path:C:\\Masters"]}""");
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\Work")!);
        Assert.True(service.IsExcluded(@"C:\Masters\take.wav")); // protected now, not only at the next start
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\Work2")!);
        var again = new JsonSettingsStore(f).Current.PathExclusions;
        Assert.Contains(@"path:C:\Masters", again);
        Assert.Contains(@"path:C:\Work2", again);

        // A folder the user takes off the list in TITAN never comes back because of an unrelated hand edit.
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(f))!.AsObject();
        node["protectedPlugins"] = new System.Text.Json.Nodes.JsonArray("Serum");
        File.WriteAllText(f, node.ToJsonString());
        service.Remove(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\Old")!);
        var after = new JsonSettingsStore(f).Current;
        Assert.DoesNotContain(@"path:C:\Old", after.PathExclusions);
        Assert.Contains("Serum", after.ProtectedPlugins);
    }

    [Fact]
    public void A_hand_edit_with_a_typo_while_titan_runs_is_copied_and_never_written_over()
    {
        var f = Write("settings.json", """{"pathExclusions":[],"protectedPlugins":[]}""");
        var store = new JsonSettingsStore(f);
        var damaged = """{"language":"it" "pathExclusions":["path:C:\\Masters"],"protectedPlugins":["Serum"]}""";
        File.WriteAllText(f, damaged);
        store.Save(store.Current with { LastCheckBytes = 5 }); // a save that happens on its own
        Assert.Contains(Directory.GetFiles(_dir), x => x.Contains(".corrupt", StringComparison.Ordinal) && File.ReadAllText(x) == damaged);
        // Not everything could be read back: the protections are uncertain, the file stays as the user left it and
        // changes wait for the check on the Settings page (as when such a file is found at a start).
        Assert.True(store.ProtectionsUncertain);
        Assert.Equal(damaged, File.ReadAllText(f));
    }

    [Fact]
    public void A_protection_added_while_the_settings_file_cannot_be_written_is_still_there_at_the_next_start()
    {
        var f = Write("settings.json", """{"pathExclusions":["path:C:\\Old"]}""");
        var store = new JsonSettingsStore(f);
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        var old = File.ReadAllBytes(f);
        File.Delete(f);
        Directory.CreateDirectory(f); // the file cannot be written now (as read-only or held)
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\Masters")!);
        Directory.Delete(f);
        File.WriteAllBytes(f, old);
        Assert.Contains(@"path:C:\Masters", new JsonSettingsStore(f).Current.PathExclusions);
    }

    [Fact]
    public void A_folder_written_by_hand_without_the_prefix_is_protected_and_kept()
    {
        var f = Write("settings.json", """{"pathExclusions":["path:C:\\Old","C:\\Masters"]}""");
        var store = new JsonSettingsStore(f);
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        Assert.True(service.IsExcluded(@"C:\Masters\take.wav"));
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\Work")!);
        Assert.Contains(new JsonSettingsStore(f).Current.PathExclusions, e => e.Contains("Masters", StringComparison.Ordinal));
    }

    [Fact]
    public void A_protection_added_by_hand_applies_before_the_next_change_even_without_a_save()
    {
        var f = Write("settings.json", """{"pathExclusions":[]}""");
        var store = new JsonSettingsStore(f);
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        File.WriteAllText(f, """{"pathExclusions":["path:C:\\Masters"],"protectedPlugins":["Serum"]}""");
        store.RefreshFromDisk(); // done right before every change
        Assert.True(service.IsExcluded(@"C:\Masters\take.wav"));
        Assert.Contains("Serum", store.Current.ProtectedPlugins);
    }

    [Fact]
    public void A_side_file_edited_by_hand_is_never_deleted_or_written_over_unread()
    {
        var f = Write("settings.json", """{"pathExclusions":["path:C:\\A"],"protectedPlugins":["X" """); // damaged, not all readable
        var store = new JsonSettingsStore(f);
        Assert.True(store.ProtectionsUncertain);
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\B")!); // kept aside
        var side = f + ".review.json";
        Assert.True(File.Exists(side));
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(side))!.AsObject();
        node["pathExclusions"]!.AsArray().Add("path:C:\\Masters");
        File.WriteAllText(side, node.ToJsonString());
        Assert.True(store.ConfirmProtections());
        var next = new JsonSettingsStore(f).Current.PathExclusions;
        Assert.Contains(@"path:C:\B", next);
        Assert.Contains(@"path:C:\Masters", next);
    }

    private (JsonSettingsStore Store, VoltMachyne.Titan.Core.Exclusions.ExclusionService Service, string File, string Side) Uncertain()
    {
        var f = Write("settings.json", """{"pathExclusions":["path:C:\\A"],"protectedPlugins":["X" """); // damaged, not all readable
        var store = new JsonSettingsStore(f);
        Assert.True(store.ProtectionsUncertain);
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\B")!); // kept aside
        return (store, service, f, f + ".review.json");
    }

    [Fact]
    public void A_hand_edit_of_the_side_file_survives_every_later_save_and_applies_at_once()
    {
        var (store, service, f, side) = Uncertain();
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(side))!.AsObject();
        node["pathExclusions"]!.AsArray().Add("path:C:\\HAND");
        File.WriteAllText(side, node.ToJsonString());
        store.Save(store.Current with { LastCheckBytes = 1 });
        Assert.True(service.IsExcluded(@"C:\HAND\a.wav"));
        store.Save(store.Current with { LastCheckBytes = 2 });
        Assert.Contains("HAND", File.ReadAllText(side), StringComparison.Ordinal);
        Assert.Contains(@"path:C:\HAND", new JsonSettingsStore(f).Current.PathExclusions);
    }

    [Fact]
    public void A_side_file_edited_by_hand_with_a_typo_is_copied_and_never_written_over_from_what_was_salvaged()
    {
        var (store, _, _, side) = Uncertain();
        var typo = """{"pathExclusions":["path:C:\\A","path:C:\\HAND1" "path:C:\\HAND2"],"protectedPlugins":["Arturia"]}""";
        File.WriteAllText(side, typo);
        store.Save(store.Current with { LastCheckBytes = 1 });
        var kept = File.Exists(side) && File.ReadAllText(side) == typo
            || Directory.GetFiles(_dir).Any(x => x.Contains(".corrupt", StringComparison.Ordinal) && File.ReadAllText(x) == typo);
        Assert.True(kept); // the user's text is never lost
        Assert.True(store.ProtectionsUncertain);
    }

    [Fact]
    public void A_side_file_edited_by_hand_before_confirming_is_in_the_confirmed_lists()
    {
        var (store, service, _, side) = Uncertain();
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(side))!.AsObject();
        node["pathExclusions"]!.AsArray().Add("path:C:\\HAND");
        File.WriteAllText(side, node.ToJsonString());
        Assert.True(store.ConfirmProtections());
        Assert.Contains(@"path:C:\HAND", store.Current.PathExclusions);
        Assert.True(service.IsExcluded(@"C:\HAND\a.wav"));
    }

    [Theory]
    [InlineData("C:\\\\Musica ")]
    [InlineData(" C:\\\\Musica")]
    [InlineData("C:\\\\Musica\\t")]
    public void A_folder_typed_by_hand_with_spaces_around_it_is_protected(string entry)
    {
        var f = Write("settings.json", "{\"pathExclusions\":[\"" + entry + "\"]}");
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(new JsonSettingsStore(f));
        Assert.True(service.IsExcluded(@"C:\Musica\a.wav"));
    }

    [Fact]
    public void A_folder_taken_off_the_list_while_the_file_cannot_be_saved_does_not_come_back_at_the_next_start()
    {
        var f = Write("settings.json", """{"pathExclusions":["path:C:\\Old","path:C:\\X"]}""");
        var store = new JsonSettingsStore(f);
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        var old = File.ReadAllBytes(f);
        File.Delete(f);
        Directory.CreateDirectory(f); // held: the save fails
        service.Remove(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\X")!);
        Directory.Delete(f);
        File.WriteAllBytes(f, old); // the real file is free again, unchanged
        var next = new JsonSettingsStore(f).Current.PathExclusions;
        Assert.Contains(@"path:C:\Old", next);
        Assert.DoesNotContain(@"path:C:\X", next);
        Assert.False(File.Exists(f + ".review.json"));
    }

    [Theory]
    [InlineData("D:\\Musica\\*.wav", true)]
    [InlineData("*.wav", true)]
    [InlineData(".wav", true)]
    [InlineData("\"D:\\Musica\"", true)]
    [InlineData("D:", false)]
    [InlineData("D:\\Musica\\*\\", false)]
    [InlineData("C:\\a\\..\\*", false)]
    [InlineData("D:\\Musica \\*", false)]
    [InlineData("glob:D:\\Musica\\*\\", false)]
    [InlineData("glob:D:\\Musica\\**\\", true)]
    [InlineData("D:\\Musica\\**\\", true)]
    [InlineData("wav", false)]
    public void Entries_typed_by_hand_in_common_forms_are_understood(string entry, bool understood)
    {
        Assert.Equal(understood, VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(entry) is not null);
    }

    [Fact]
    public void A_rule_ending_in_double_star_backslash_still_protects_the_whole_tree()
    {
        var service = new VoltMachyne.Titan.Core.Exclusions.ExclusionService();
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"D:\Musica\**\")!);
        Assert.True(service.IsExcluded(@"D:\Musica\x\a.wav"));
        Assert.False(service.IsExcluded(@"D:\Altro\a.wav"));
    }

    [Fact]
    public void An_entry_titan_cannot_read_stays_in_the_file()
    {
        var f = Write("settings.json", """{"pathExclusions":["boh:qualcosa"]}""");
        var store = new JsonSettingsStore(f);
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\Other")!);
        Assert.Contains("boh:qualcosa", new JsonSettingsStore(f).Current.PathExclusions);
    }

    [Fact]
    public void A_settings_file_saved_as_ansi_keeps_every_setting_not_only_the_protections()
    {
        var f = Path.Combine(_dir, "settings.json");
        File.WriteAllBytes(f, System.Text.Encoding.Latin1.GetBytes("{\"language\":\"en\",\"firstRunCompleted\":true,\"exclusions\":[\"browser.cache\"],\"pathExclusions\":[\"path:C:\\\\Niccolò\"]}"));
        var store = new JsonSettingsStore(f);
        Assert.True(store.ProtectionsUncertain);
        Assert.True(store.ConfirmProtections());
        var next = new JsonSettingsStore(f).Current;
        Assert.Equal("en", next.Language);
        Assert.True(next.FirstRunCompleted);
        Assert.Contains("browser.cache", next.Exclusions);
        Assert.Contains(@"path:C:\Niccolò", next.PathExclusions);
    }

    [Fact]
    public void After_one_failed_save_a_folder_taken_off_the_list_later_does_not_come_back()
    {
        var f = Write("settings.json", """{"pathExclusions":["path:C:\\Old"]}""");
        var store = new JsonSettingsStore(f);
        var service = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        var old = File.ReadAllBytes(f);
        File.Delete(f);
        Directory.CreateDirectory(f); // held for a moment
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\X")!);
        Directory.Delete(f);
        File.WriteAllBytes(f, old);
        service.Add(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\Y")!); // works again
        Assert.False(File.Exists(f + ".review.json"));
        service.Remove(VoltMachyne.Titan.Core.Exclusions.ExclusionRule.Parse(@"path:C:\X")!);
        Assert.DoesNotContain(@"path:C:\X", new JsonSettingsStore(f).Current.PathExclusions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_settings_file_saved_as_ansi_never_loses_accented_folders(bool midSession)
    {
        var f = Path.Combine(_dir, "settings.json");
        var ansi = System.Text.Encoding.Latin1.GetBytes("{\"pathExclusions\":[\"path:C:\\\\Users\\\\Niccolò\\\\Progetti\"]}");
        if (midSession)
        {
            File.WriteAllText(f, "{}");
        }
        else
        {
            File.WriteAllBytes(f, ansi);
        }

        var store = new JsonSettingsStore(f);
        if (midSession)
        {
            File.WriteAllBytes(f, ansi);
            store.Save(store.Current with { LastCheckBytes = 1 });
        }

        Assert.Contains(@"path:C:\Users\Niccolò\Progetti", store.Current.PathExclusions); // read right, never with «?»
        Assert.True(store.ProtectionsUncertain);                                          // the user checks the lists
        Assert.Equal(ansi, File.ReadAllBytes(f));                                         // not written over
        Assert.Contains(Directory.GetFiles(_dir), x => x.Contains(".corrupt", StringComparison.Ordinal) && File.ReadAllBytes(x).SequenceEqual(ansi));
    }

    [Fact]
    public void Protections_added_by_hand_while_titan_runs_survive_its_next_save()
    {
        var f = Write("settings.json", """{"pathExclusions":[],"protectedPlugins":[],"protectedPluginPaths":[]}""");
        var store = new JsonSettingsStore(f);
        Thread.Sleep(20);
        File.WriteAllText(f, """{"pathExclusions":["path:C:\\Users\\mario\\Music\\Masters"],"protectedPlugins":["Serum"],"protectedPluginPaths":[]}""");
        File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(1));
        store.Save(store.Current with { LastCheckBytes = 123 }); // a save that happens on its own (after a scan)
        var again = new JsonSettingsStore(f);
        Assert.Contains(@"path:C:\Users\mario\Music\Masters", again.Current.PathExclusions);
        Assert.Contains("Serum", again.Current.ProtectedPlugins);
        Assert.Equal(123, again.Current.LastCheckBytes);
    }

    [Fact]
    public void Hand_edited_settings_never_lose_the_protections_silently()
    {
        var pascal = new JsonSettingsStore(Write("settings.json", """{"PathExclusions":["path:C:\\Users\\mario\\Music"],"ProtectedPlugins":["Waves"]}"""));
        Assert.Single(pascal.Current.PathExclusions);
        Assert.Contains("Waves", pascal.Current.ProtectedPlugins);

        var f = Write("settings2.json", """{"pathExclusions":["path:C:\\Users\\mario\\Music"],"protectedPlugins":[],"protectedPluginPaths":[],"pathExclusions":[]}""");
        var twice = File.ReadAllBytes(f);
        var store = new JsonSettingsStore(f);
        Assert.Equal("settings.damaged", store.LoadProblem);                      // said
        Assert.Contains(@"path:C:\Users\mario\Music", store.Current.PathExclusions); // both copies of the list kept
        Assert.Contains(Directory.GetFiles(_dir), x => x.Contains(".corrupt", StringComparison.Ordinal) && File.ReadAllBytes(x).SequenceEqual(twice));
    }

    [Fact]
    public void Damaged_settings_keep_the_protections_that_can_still_be_read()
    {
        var whole = Write("settings.json", """{ "theme": "Dark", "pathExclusions": ["C:\\Users\\mario\\Progetti"], "protectedPlugins": ["Demo Synth"], "protectedPluginPaths": [], "mode": """);
        var store = new JsonSettingsStore(whole);
        Assert.Equal("settings.damaged", store.LoadProblem);
        Assert.Contains(@"C:\Users\mario\Progetti", store.Current.PathExclusions);
        Assert.Contains("Demo Synth", store.Current.ProtectedPlugins);
        Assert.False(store.ProtectionsUncertain); // all three lists were intact
        Assert.Equal(RefusalCodes.None, new ModificationGate(store, () => false, () => true).CheckModificationsAllowed());

        var cut = Write("settings2.json", """{ "pathExclusions": ["C:\\Users\\mario\\Progetti", "C:\\Users\\mar""");
        var damaged = new JsonSettingsStore(cut);
        Assert.Contains(@"C:\Users\mario\Progetti", damaged.Current.PathExclusions);
        Assert.True(damaged.ProtectionsUncertain); // a list was cut: something protected may be missing
        var gate = new ModificationGate(damaged, () => false, () => true);
        Assert.Equal(RefusalCodes.SettingsUncertain, gate.CheckModificationsAllowed());
        // Automatic saves (first-run profile, last scan time, tray choices) never count as the user's check.
        VoltMachyne.Titan.Core.Resources.ProfileAdvisor.ApplyOnFirstRun(damaged, () => throw new InvalidOperationException("no hardware here"));
        damaged.Save(damaged.Current with { LastCheckUtc = DateTimeOffset.UnixEpoch, FirstRunCompleted = true });
        Assert.Equal(RefusalCodes.SettingsUncertain, gate.CheckModificationsAllowed());
        Assert.True(new JsonSettingsStore(cut).ProtectionsUncertain); // nothing written over the damaged file: next start asks again
        Assert.True(damaged.ConfirmProtections()); // the button on the Settings page, after the user looked at the lists
        Assert.Equal(RefusalCodes.None, gate.CheckModificationsAllowed());
    }

    [Fact]
    public void Protections_added_during_the_check_survive_closing_titan_before_the_button()
    {
        var cut = Write("settings.json", """{ "pathExclusions": ["C:\\Users\\mario\\Progetti", "C:\\Users\\mar""");
        var store = new JsonSettingsStore(cut);
        Assert.True(store.ProtectionsUncertain);
        store.Save(store.Current with { PathExclusions = [.. store.Current.PathExclusions, @"D:\Musica"], ProtectedPluginPaths = [@"C:\Program Files\Common Files\VST3\Demo Synth.vst3"] });
        var next = new JsonSettingsStore(cut); // TITAN closed before «Ho controllato le protezioni»
        Assert.True(next.ProtectionsUncertain);
        Assert.Contains(@"D:\Musica", next.Current.PathExclusions);
        Assert.Contains(@"C:\Users\mario\Progetti", next.Current.PathExclusions);
        Assert.Single(next.Current.ProtectedPluginPaths);
        Assert.True(next.ConfirmProtections());
        Assert.Contains(@"D:\Musica", new JsonSettingsStore(cut).Current.PathExclusions); // now in the real file
        Assert.False(File.Exists(cut + ".review.json"));
    }

    [Fact]
    public void Unreadable_settings_can_be_read_again_from_settings_without_restarting()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\Users\\mario\\Progetti"] }""");
        JsonSettingsStore store;
        using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new JsonSettingsStore(f);
            store.Save(store.Current with { PathExclusions = [@"D:\Musica"] }); // protected while the file is held
            Assert.False(store.ConfirmProtections()); // still held
            Assert.Equal("settings.unreadable", store.LoadProblem);
        }

        Assert.True(store.ConfirmProtections()); // «Riprova a leggere le impostazioni»
        Assert.Null(store.LoadProblem);
        Assert.Contains(@"C:\Users\mario\Progetti", store.Current.PathExclusions);
        Assert.Contains(@"D:\Musica", store.Current.PathExclusions); // kept aside, merged
        Assert.Equal(RefusalCodes.None, new ModificationGate(store, () => false, () => true).CheckModificationsAllowed());
    }

    [Fact]
    public void A_protection_that_could_not_be_put_aside_is_still_kept_by_the_retry()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\A"] }""");
        Directory.CreateDirectory(f + ".review.json"); // the side file cannot be written (e.g. full disk)
        JsonSettingsStore store;
        using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new JsonSettingsStore(f);
            store.Save(store.Current with { PathExclusions = [@"D:\Musica"] });
            Assert.False(store.ConfirmProtections()); // still held
            Assert.Contains(@"D:\Musica", store.Current.PathExclusions);
        }

        Directory.Delete(f + ".review.json");
        Assert.True(store.ConfirmProtections());
        Assert.Contains(@"D:\Musica", store.Current.PathExclusions);
        Assert.Contains(@"C:\A", store.Current.PathExclusions);
        Assert.Contains(@"D:\Musica", new JsonSettingsStore(f).Current.PathExclusions); // written to the real file
    }

    [Fact]
    public void A_damaged_side_file_keeps_what_it_can_and_stops_changes_until_checked()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\A"] }""");
        File.WriteAllText(f + ".review.json", """{ "pathExclusions": ["D:\\Musica", "E:\\Pro""");
        var store = new JsonSettingsStore(f);
        Assert.True(store.ProtectionsUncertain);
        Assert.Contains(@"D:\Musica", store.Current.PathExclusions);
        Assert.True(File.Exists(f + ".review.json")); // never deleted while it may hold more
        Assert.Equal(RefusalCodes.SettingsUncertain, new ModificationGate(store, () => false, () => true).CheckModificationsAllowed());
        Assert.True(store.ConfirmProtections());
        Assert.False(File.Exists(f + ".review.json"));
    }

    [Fact]
    public void An_automatic_save_never_writes_over_a_damaged_side_file()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\A"] }""");
        File.WriteAllText(f + ".review.json", """{ "pathExclusions": ["D:\\Musica", "E:\\Pro""");
        var store = new JsonSettingsStore(f);
        store.Save(store.Current with { TrayHintShown = true }); // automatic save (tray hint)
        Assert.Contains("E:", File.ReadAllText(f + ".review.json")); // untouched
        Assert.True(File.Exists(f + ".review.json.corrupt"));
        var next = new JsonSettingsStore(f);
        Assert.True(next.ProtectionsUncertain);
        Assert.Contains(@"D:\Musica", next.Current.PathExclusions);
    }

    [Fact]
    public void A_held_side_file_is_never_overwritten_or_deleted_unread()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\A"] }""");
        File.WriteAllText(f + ".review.json", """{ "pathExclusions": ["D:\\Musica"] }""");
        JsonSettingsStore store;
        using (new FileStream(f + ".review.json", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new JsonSettingsStore(f);
            Assert.True(store.ProtectionsUncertain);
            Assert.Equal("settings.review-unreadable", store.LoadProblem);
            Assert.Equal(RefusalCodes.SettingsUnreadable, new ModificationGate(store, () => false, () => true).CheckModificationsAllowed());
            store.Save(store.Current with { TrayHintShown = true, PathExclusions = [.. store.Current.PathExclusions, @"F:\Video"] });
            Assert.False(store.ConfirmProtections()); // still held: read again, nothing deleted
        }

        Assert.Contains("Musica", File.ReadAllText(f + ".review.json")); // still there, untouched
        Assert.True(store.ConfirmProtections()); // «Riprova»: now read, merged, then written
        Assert.Contains(@"D:\Musica", store.Current.PathExclusions);
        Assert.Contains(@"F:\Video", store.Current.PathExclusions);
        var next = new JsonSettingsStore(f);
        Assert.False(next.ProtectionsUncertain);
        Assert.Contains(@"D:\Musica", next.Current.PathExclusions);
        Assert.Contains(@"F:\Video", next.Current.PathExclusions);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(f)!, "settings.json.review*.json"));
    }

    [Fact]
    public void A_damaged_side_file_is_never_deleted_without_a_copy_of_its_own_damage()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\A"] }""");
        File.WriteAllText(f + ".review.json.corrupt", "old damage");
        File.WriteAllText(f + ".review.json", """{ "pathExclusions": ["D:\\M", "E:\\LOST-UNIQUE""");
        var store = new JsonSettingsStore(f);
        Assert.True(store.ConfirmProtections());
        var dir = Path.GetDirectoryName(f)!;
        Assert.Contains(Directory.GetFiles(dir), x => File.ReadAllText(x).Contains("LOST-UNIQUE"));
        Assert.Equal("old damage", File.ReadAllText(f + ".review.json.corrupt"));
    }

    [Fact]
    public void Many_starts_with_a_damaged_side_file_do_not_pile_up_files()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\A"] }""");
        File.WriteAllText(f + ".review.json", """{ "pathExclusions": ["D:\\M", "E:\\Pro""");
        for (var i = 0; i < 20; i++)
        {
            var store = new JsonSettingsStore(f);
            Assert.True(store.ProtectionsUncertain);
            store.Save(store.Current with { TrayHintShown = true, PathExclusions = [.. store.Current.PathExclusions, @"F:\N" + i] });
        }

        var dir = Path.GetDirectoryName(f)!;
        Assert.Single(Directory.GetFiles(dir, "settings.json.review-*.json"));
        Assert.Single(Directory.GetFiles(dir, "settings.json.review.json.corrupt*"));
        var last = new JsonSettingsStore(f);
        Assert.Contains(@"D:\M", last.Current.PathExclusions);
        Assert.Contains(@"F:\N0", last.Current.PathExclusions);
        Assert.Contains(@"F:\N19", last.Current.PathExclusions);
    }

    [Fact]
    public void Damaged_settings_and_a_held_side_file_ask_first_to_read_again_then_to_check()
    {
        var f = Write("settings.json", """{ "pathExclusions": ["C:\\A", "C:\\B""");
        File.WriteAllText(f + ".review.json", """{ "pathExclusions": ["D:\\M"] }""");
        JsonSettingsStore store;
        using (new FileStream(f + ".review.json", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new JsonSettingsStore(f);
            Assert.Equal("settings.review-unreadable", store.LoadProblem); // «Riprova» first, not «controlla»
            Assert.False(store.ConfirmProtections());
        }

        Assert.False(store.ConfirmProtections()); // read again: now the damaged lists must be checked
        Assert.Equal("settings.damaged", store.LoadProblem);
        Assert.Contains(@"D:\M", store.Current.PathExclusions);
        Assert.True(store.ConfirmProtections()); // «Ho controllato le protezioni»
        Assert.Contains(@"D:\M", new JsonSettingsStore(f).Current.PathExclusions);
    }

    [Fact]
    public void The_same_second_damage_is_copied_once_not_at_every_start()
    {
        var f = Write("state.json", "{ broken one");
        _ = AtomicFile.ReadJson(f, () => new AppSettings());
        File.WriteAllText(f, "{ broken two");
        for (var i = 0; i < 5; i++)
        {
            _ = AtomicFile.ReadJson(f, () => new AppSettings());
        }

        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(f)!, "state.json.corrupt*").Length);
    }

    [Fact]
    public void Settings_with_null_lists_load_as_defaults_and_can_be_saved_again()
    {
        var f = Write("settings.json", """{ "pathExclusions": null, "protectedPluginPaths": null, "protectedPlugins": null, "exclusions": null, "language": null }""");
        var s = AtomicFile.ReadJson(f, () => new AppSettings());
        Assert.NotNull(s.PathExclusions);
        Assert.NotNull(s.ProtectedPluginPaths);
        Assert.NotNull(s.Exclusions);
        Assert.Equal(new AppSettings().Language, s.Language);

        var store = new JsonSettingsStore(f);
        var exclusions = VoltMachyne.Titan.Core.Exclusions.ExclusionBinding.Bind(store);
        store.Save(store.Current with { Motion = "off" }); // threw ArgumentNullException before
        Assert.Equal("off", store.Current.Motion);
        Assert.NotNull(exclusions);
    }

    [Fact]
    public void A_sentinel_state_with_null_modules_still_works()
    {
        var f = Write("sentinel-state.json", """{ "uncleanExits": 0, "modules": null }""");
        var engine = new SentinelEngine(f);
        engine.BeginSession();
        Assert.NotNull(engine.Health("cleaner"));
        engine.EndSession();
    }

    [Fact]
    public void A_copied_or_misnamed_journal_is_set_aside_once_and_never_asks_again()
    {
        const string j = """{ "planId": "AAA", "moduleId": "cleaning", "title": "t", "startedUtc": "2026-12-01T00:00:00Z", "completed": [] }""";
        Write("op-AAA.json", j);
        Write("op-AAA - Copia.json", j);
        Write("op-BBB.json", j); // its content names another plan
        Assert.Equal("AAA", Assert.Single(OperationExecutor.FindInterrupted(_dir)).PlanId);
        Assert.True(OperationExecutor.DismissInterrupted(_dir, "AAA"));
        Assert.Empty(OperationExecutor.FindInterrupted(_dir)); // nothing comes back at the next start
        Assert.True(File.Exists(Path.Combine(_dir, "op-AAA - Copia.json.stray")));
    }

    [Fact]
    public void A_journal_with_null_members_is_still_reported_as_interrupted()
    {
        Write("op-p1.json", """{ "planId": "p1", "moduleId": null, "title": null, "startedUtc": "2026-12-01T00:00:00Z", "completed": null }"""); // stored under its own name, as the executor does
        Write("op-2.json", """{ "planId": null }""");
        var j = Assert.Single(OperationExecutor.FindInterrupted(_dir));
        Assert.Empty(j.Completed);
        Assert.Equal(string.Empty, j.Title);
    }

    [Fact]
    public void A_locked_or_unreadable_file_gives_the_defaults_without_throwing()
    {
        var f = Write("locked.json", """{ "language": "en" }""");
        using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var s = AtomicFile.ReadJson(f, () => new AppSettings());
            Assert.NotNull(s); // on Linux the lock may not apply: either the file or the defaults, never an exception
        }

        Assert.True(File.Exists(f));
    }

    [Theory]
    [InlineData("""{ "profile": 7, "profileDetected": true }""")]
    [InlineData("""{ "profile": "7", "profileDetected": true }""")]
    [InlineData("""{ "profile": -1, "profileDetected": true }""")]
    [InlineData("""{ "theme": 5, "mode": 9 }""")]
    public void A_choice_outside_the_known_ones_goes_back_to_the_default(string json)
    {
        var store = new JsonSettingsStore(Write("settings.json", json));
        Assert.True(Enum.IsDefined(store.Current.Profile));
        Assert.True(Enum.IsDefined(store.Current.Theme));
        Assert.True(Enum.IsDefined(store.Current.Mode));
        if (json.Contains("profile", StringComparison.Ordinal))
        {
            Assert.False(store.Current.ProfileDetected); // worked out from the hardware again
        }
    }

    [Theory]
    [InlineData("\"theme\": \"Neon\"")]
    [InlineData("\"lastCleanupUtc\": \"yesterday\"")]
    [InlineData("\"mode\": 1.5")]
    public void One_wrong_value_never_resets_the_other_settings(string bad)
    {
        var f = Write("settings.json", "{ " + bad + ", \"language\": \"it\", \"firstRunCompleted\": true, \"closeToTray\": false, \"pathExclusions\": [\"C:\\\\A\"], \"protectedPlugins\": [], \"protectedPluginPaths\": [] }");
        var store = new JsonSettingsStore(f);
        Assert.Equal("it", store.Current.Language);
        Assert.True(store.Current.FirstRunCompleted);
        Assert.False(store.Current.CloseToTray);
        Assert.Contains(@"C:\A", store.Current.PathExclusions);
        Assert.True(Enum.IsDefined(store.Current.Theme));
        store.Save(store.Current with { LastCheckBytes = 1 }); // e.g. the first-run profile check saving
        var again = new JsonSettingsStore(f);
        Assert.Equal("it", again.Current.Language);
        Assert.True(again.Current.FirstRunCompleted);
        Assert.Contains(@"C:\A", again.Current.PathExclusions);
    }
}

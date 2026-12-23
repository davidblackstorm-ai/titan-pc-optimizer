using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.Storage;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;

namespace VoltMachyne.Titan.Presentation.Tests;

/// <summary>Audit M2: an operation interrupted by a crash or power loss is reported at the next start.</summary>
public sealed class RecoveryTests : IDisposable
{
    private readonly string _journal = Path.Combine(Path.GetTempPath(), "titan-recovery-" + Guid.NewGuid().ToString("N"));

    public RecoveryTests() => Directory.CreateDirectory(_journal);

    public void Dispose() => Directory.Delete(_journal, true);

    /// <summary>Quarantines the demo temp files, then leaves the journal behind as a crash would.</summary>
    private async Task<(ShellViewModel Shell, TitanServices S, ScriptedDialogService Dialogs, HashSet<string> Moved)> CrashedCleaning(AppMode mode)
    {
        Loc.Instance.Language = "it";
        var dialogs = new ScriptedDialogService { Answer = true };
        var settings = new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced, Language = "it" });
        var s = DemoServices.Create(dialogs, settings, AppMode.Advanced, _journal);
        var shell = new ShellViewModel(s);
        await shell.Cleaner.ScanAsync();
        shell.Cleaner.Review();
        await shell.Cleaner.Execute();
        var items = s.Quarantine.Items;
        Assert.NotEmpty(items);
        var planId = items[0].OperationId!;
        AtomicFile.WriteJson(Path.Combine(_journal, $"op-{planId}.json"), new OperationJournal(planId, "cleaner", "Pulizia", DateTimeOffset.UtcNow, items.Select((_, i) => "a" + i).ToList()));
        settings.Save(settings.Current with { Mode = mode });
        dialogs.Log.Clear();
        return (new ShellViewModel(s), s, dialogs, items.Select(i => i.OriginalPath).ToHashSet());
    }

    [Fact]
    public async Task Rollback_restores_every_file_the_interrupted_operation_moved()
    {
        var (shell, s, dialogs, moved) = await CrashedCleaning(AppMode.Advanced);
        var fs = (InMemoryFileSystem)s.FileSystem;
        Assert.All(moved, p => Assert.False(fs.Exists(p)));
        dialogs.Answer = true;

        Assert.Equal(1, await shell.HandleInterruptedOperations());

        Assert.Contains(dialogs.Log, l => l.StartsWith("confirm:" + Loc.T("recovery.title"), StringComparison.Ordinal));
        Assert.All(moved, p => Assert.True(fs.Exists(p), p));
        Assert.Empty(s.Quarantine.Items);
        Assert.Empty(OperationExecutor.FindInterrupted(_journal));
        Assert.Equal(0, await shell.HandleInterruptedOperations()); // asked only once
    }

    [Fact]
    public async Task Keeping_the_result_leaves_files_listed_and_restorable()
    {
        var (shell, s, dialogs, moved) = await CrashedCleaning(AppMode.Advanced);
        dialogs.Answer = false;

        Assert.Equal(1, await shell.HandleInterruptedOperations());

        Assert.Equal(moved.Count, s.Quarantine.Items.Count);
        Assert.Contains(dialogs.Log, l => l.Contains(Loc.T("recovery.kept"), StringComparison.Ordinal));
        Assert.Empty(OperationExecutor.FindInterrupted(_journal));
    }

    [Fact]
    public async Task In_safe_mode_nothing_is_changed_and_the_user_is_asked_again()
    {
        var (shell, s, dialogs, moved) = await CrashedCleaning(AppMode.Simple);
        s.Sentinel.ForcedSafeMode = true;
        dialogs.Answer = true;

        await shell.HandleInterruptedOperations();

        Assert.Equal(moved.Count, s.Quarantine.Items.Count);
        Assert.Contains(dialogs.Log, l => l.Contains(Loc.T("recovery.need-advanced"), StringComparison.Ordinal));
        Assert.Single(OperationExecutor.FindInterrupted(_journal));
    }

    [Fact]
    public async Task With_unknown_windows_folders_recovery_says_why_once_and_never_nags()
    {
        var (_, s0, dialogs, moved) = await CrashedCleaning(AppMode.Advanced);
        var s = s0 with { LocationsValid = false }; // e.g. a profile redirected to a network share
        dialogs.Answer = true;

        await new ShellViewModel(s).HandleInterruptedOperations();
        Assert.DoesNotContain(dialogs.Log, l => l.Contains(Loc.T("recovery.need-advanced"), StringComparison.Ordinal));
        Assert.Contains(dialogs.Log, l => l.Contains(Loc.T("recovery.locations-kept"), StringComparison.Ordinal));
        Assert.Equal(moved.Count, s.Quarantine.Items.Count);
        Assert.Single(OperationExecutor.FindInterrupted(_journal));

        var asked = dialogs.Log.Count;
        await new ShellViewModel(s).HandleInterruptedOperations(); // next start: not asked again
        Assert.Equal(asked, dialogs.Log.Count);
        var kept = Assert.Single(OperationExecutor.FindInterrupted(_journal));
        Assert.True(kept.WaitNoticeShown); // kept in the journal, not in the monthly log: a new month does not bring it back

        // Once TITAN can see the folders again, the normal question comes back.
        await new ShellViewModel(s0).HandleInterruptedOperations();
        Assert.Contains(dialogs.Log.Skip(asked), l => l.StartsWith("confirm:" + Loc.T("recovery.title"), StringComparison.Ordinal));
    }

    /// <summary>A saved list that can be made unreadable (held by another program at boot): then it gives nothing.</summary>
    private sealed class FlakyIndex(IReadOnlyList<QuarantineItem> items) : IQuarantineIndex
    {
        private List<QuarantineItem> _items = items.ToList();

        public bool Held { get; set; }

        public bool Unreadable => Held;

        public IReadOnlyList<QuarantineItem> Load() => Held ? [] : _items.ToList();

        public void Save(IReadOnlyList<QuarantineItem> items)
        {
            if (!Held)
            {
                _items = items.ToList();
            }
        }
    }

    [Fact]
    public async Task An_unreadable_quarantine_list_never_drops_the_journal_or_says_nothing_was_moved()
    {
        var (_, s0, dialogs, moved) = await CrashedCleaning(AppMode.Advanced);
        var index = new FlakyIndex(s0.Quarantine.Items) { Held = true };
        var s = s0 with { Quarantine = new QuarantineStore(s0.Quarantine.Root, index) };
        dialogs.Answer = true;

        await new ShellViewModel(s).HandleInterruptedOperations();
        Assert.DoesNotContain(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.DoesNotContain(dialogs.Log, l => l.Contains(Loc.T("recovery.nothing-to-restore"), StringComparison.Ordinal));
        Assert.Contains(dialogs.Log, l => l.Contains("elenco della quarantena", StringComparison.Ordinal));
        Assert.Single(OperationExecutor.FindInterrupted(_journal));       // kept

        var told = dialogs.Log.Count;
        await new ShellViewModel(s).HandleInterruptedOperations();       // still held at the next start: nothing again
        Assert.Equal(told, dialogs.Log.Count);

        index.Held = false;                                              // the list reads again
        var later = s0 with { Quarantine = new QuarantineStore(s0.Quarantine.Root, index) };
        await new ShellViewModel(later).HandleInterruptedOperations();
        Assert.Contains(dialogs.Log.Skip(told), l => l.StartsWith("confirm:" + Loc.T("recovery.title"), StringComparison.Ordinal));
        var fs = (InMemoryFileSystem)s.FileSystem;
        Assert.All(moved, p => Assert.True(fs.Exists(p)));                // every file put back
    }

    [Fact]
    public async Task A_damaged_quarantine_entry_is_never_hidden_behind_a_count_that_looks_complete()
    {
        var (_, s0, dialogs, moved) = await CrashedCleaning(AppMode.Advanced);
        var file = Path.Combine(_journal, "quarantine-index.json");
        new JsonQuarantineIndex(file).Save(s0.Quarantine.Items);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsArray();
        json[0]!["size"] = "big"; // a hand edit: valid JSON, one entry unusable
        File.WriteAllText(file, json.ToJsonString());
        var s = s0 with { Quarantine = new QuarantineStore(s0.Quarantine.Root, new JsonQuarantineIndex(file)) };
        dialogs.Answer = true;

        await new ShellViewModel(s).HandleInterruptedOperations();
        var note = Loc.T("recovery.list-damaged-note");
        Assert.Contains(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal)); // asked now: waiting would not bring the entry back
        var done = Assert.Single(dialogs.Log, l => l.Contains(Loc.F("recovery.rolled-back", moved.Count - 1, 0).Split('(')[0], StringComparison.Ordinal));
        Assert.Contains(note, done, StringComparison.Ordinal);   // the count never stands alone as the whole truth
        Assert.Contains(Directory.GetFiles(_journal), f => f.Contains(".corrupt", StringComparison.Ordinal)); // the record is kept
    }

    [Fact]
    public async Task The_damaged_list_warning_is_never_given_for_an_operation_that_uses_no_quarantine()
    {
        var (_, s0, dialogs, _) = await CrashedCleaning(AppMode.Advanced);
        foreach (var f in Directory.GetFiles(_journal, "op-*.json"))
        {
            File.Delete(f);
        }

        AtomicFile.WriteJson(Path.Combine(_journal, "op-dup1.json"), new OperationJournal("dup1", "duplicates", "Duplicates", DateTimeOffset.UtcNow, ["a0"]));
        var file = Path.Combine(_journal, "quarantine-index.json");
        File.WriteAllText(file, "[ {\"id\": \"x\", oops ]"); // damaged, copy kept
        var s = s0 with { Quarantine = new QuarantineStore(s0.Quarantine.Root, new JsonQuarantineIndex(file)) };

        await new ShellViewModel(s).HandleInterruptedOperations();
        Assert.DoesNotContain(dialogs.Log, l => l.Contains(Loc.T("recovery.list-damaged-note"), StringComparison.Ordinal));
        Assert.Contains(dialogs.Log, l => l.Contains(Loc.T("recovery.nothing-to-restore"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_protections_to_check_recovery_says_why_once_and_never_asks_a_question_it_must_refuse()
    {
        var (_, s0, dialogs, moved) = await CrashedCleaning(AppMode.Advanced);
        var f = Path.Combine(_journal, "settings.json");
        File.WriteAllText(f, "{ \"pathExclusions\": [\"C:\\\\Users\\\\mario\\\\Progetti\", \"C:\\\\Users\\\\mar"); // a protection list cut short
        var s = s0 with { Settings = new JsonSettingsStore(f) };
        Assert.Equal(RefusalCodes.SettingsUncertain, s.ModificationRefusal);
        dialogs.Answer = true;

        await new ShellViewModel(s).HandleInterruptedOperations();
        Assert.DoesNotContain(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.Contains(dialogs.Log, l => l.Contains(Loc.T("recovery.locations-kept"), StringComparison.Ordinal));
        Assert.Equal(moved.Count, s.Quarantine.Items.Count);

        var told = dialogs.Log.Count;
        await new ShellViewModel(s).HandleInterruptedOperations(); // next start: nothing again
        Assert.Equal(told, dialogs.Log.Count);
        Assert.Single(OperationExecutor.FindInterrupted(_journal));
    }

    private async Task<(ShellViewModel Shell, TitanServices S, ScriptedDialogService Dialogs, List<string> Daws, IReadOnlyList<QuarantineItem> Items)> RemovedPlugin()
    {
        Loc.Instance.Language = "it";
        var dialogs = new ScriptedDialogService { Answer = true };
        var daws = new List<string>();
        var s = DemoServices.Create(dialogs, new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced, Language = "it" }), AppMode.Advanced, _journal, () => daws.ToList());
        var shell = new ShellViewModel(s);
        var plugins = (PluginsViewModel)shell.Pages["plugins"];
        await plugins.ActivateAsync();
        await plugins.Remove(plugins.Plugins.Single(p => p.Name == "Demo Synth"));
        var items = s.Quarantine.Items;
        Assert.NotEmpty(items);
        dialogs.Log.Clear();
        return (new ShellViewModel(s), s, dialogs, daws, items);
    }

    [Fact]
    public async Task A_plugin_recovery_with_a_music_program_open_moves_nothing_and_asks_again_next_time()
    {
        var (shell, s, _, daws, items) = await RemovedPlugin();
        var fs = (InMemoryFileSystem)s.FileSystem;
        var op = items[0].OperationId!;
        AtomicFile.WriteJson(Path.Combine(_journal, $"op-{op}.json"), new OperationJournal(op, "plugins", "Rimozione", DateTimeOffset.UtcNow, ["a0"]));
        daws.Add("Ableton Live");
        Assert.Equal(1, await shell.HandleInterruptedOperations());
        Assert.All(items, i => Assert.False(fs.Exists(i.OriginalPath)));
        Assert.Single(OperationExecutor.FindInterrupted(_journal)); // kept: asked again

        daws.Clear();
        Assert.Equal(1, await shell.HandleInterruptedOperations());
        Assert.All(items, i => Assert.True(fs.Exists(i.OriginalPath)));
        Assert.Empty(OperationExecutor.FindInterrupted(_journal));
    }

    [Fact]
    public async Task A_plugin_restore_interrupted_half_way_is_offered_again_and_finished_whole()
    {
        var (shell, s, dialogs, _, items) = await RemovedPlugin();
        var fs = (InMemoryFileSystem)s.FileSystem;
        var op = items[0].OperationId!;
        // The restore plan (another id) crashed: its journal names the group it was putting back.
        AtomicFile.WriteJson(Path.Combine(_journal, "op-restore1.json"), new OperationJournal("restore1", "quarantine", "Ripristino", DateTimeOffset.UtcNow, [], [op]));
        Assert.Equal(1, await shell.HandleInterruptedOperations());
        Assert.Contains(dialogs.Log, l => l.StartsWith("confirm:" + Loc.T("recovery.title"), StringComparison.Ordinal));
        Assert.All(items, i => Assert.True(fs.Exists(i.OriginalPath)));
        Assert.Empty(s.Quarantine.Items);
    }

    [Fact]
    public async Task A_journal_with_empty_group_entries_never_breaks_start_up_and_its_real_group_is_still_offered()
    {
        var (shell, s, dialogs, _, items) = await RemovedPlugin();
        var fs = (InMemoryFileSystem)s.FileSystem;
        var op = items[0].OperationId!;
        var file = Path.Combine(_journal, "op-r2.json");
        AtomicFile.WriteJson(file, new OperationJournal("r2", "quarantine", "Ripristino", DateTimeOffset.UtcNow, [], ["NULL-HERE", op]));
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"NULL-HERE\"", "null", StringComparison.Ordinal));
        Assert.Equal(1, await shell.HandleInterruptedOperations());
        Assert.False(s.Sentinel.ForcedSafeMode);
        Assert.All(items, i => Assert.True(fs.Exists(i.OriginalPath)));
    }

    [Fact]
    public async Task Two_journals_for_the_same_plugin_ask_once_and_never_report_a_false_failure()
    {
        var (shell, s, dialogs, _, items) = await RemovedPlugin();
        var fs = (InMemoryFileSystem)s.FileSystem;
        var op = items[0].OperationId!;
        AtomicFile.WriteJson(Path.Combine(_journal, $"op-{op}.json"), new OperationJournal(op, "plugins", "Rimozione", DateTimeOffset.UtcNow, ["a0"]));
        AtomicFile.WriteJson(Path.Combine(_journal, "op-r3.json"), new OperationJournal("r3", "quarantine", "Ripristino", DateTimeOffset.UtcNow, [], [op]));
        Assert.Equal(2, await shell.HandleInterruptedOperations());
        Assert.Single(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.DoesNotContain(dialogs.Log, l => l.Contains(Loc.F("recovery.rolled-back", 0, 1), StringComparison.Ordinal));
        Assert.All(items, i => Assert.True(fs.Exists(i.OriginalPath)));
        Assert.Empty(OperationExecutor.FindInterrupted(_journal));
    }

    [Fact]
    public async Task Saying_no_to_an_interrupted_plugin_operation_changes_nothing_and_asks_again()
    {
        var (shell, s, dialogs, _, items) = await RemovedPlugin();
        var fs = (InMemoryFileSystem)s.FileSystem;
        var op = items[0].OperationId!;
        AtomicFile.WriteJson(Path.Combine(_journal, "op-r4.json"), new OperationJournal("r4", "quarantine", "Ripristino", DateTimeOffset.UtcNow, [], [op]));
        dialogs.Answer = false;
        Assert.Equal(1, await shell.HandleInterruptedOperations());
        Assert.All(items, i => Assert.False(fs.Exists(i.OriginalPath))); // nothing half-done
        Assert.Single(OperationExecutor.FindInterrupted(_journal)); // asked again next time
        Assert.Contains(dialogs.Log, l => l.Contains(Loc.T("recovery.later"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_plugin_reinstalled_meanwhile_is_explained_once_and_never_asked_again()
    {
        var (shell, s, dialogs, _, items) = await RemovedPlugin();
        var fs = (InMemoryFileSystem)s.FileSystem;
        var op = items[0].OperationId!;
        AtomicFile.WriteJson(Path.Combine(_journal, $"op-{op}.json"), new OperationJournal(op, "plugins", "Rimozione", DateTimeOffset.UtcNow, ["a0"]));
        fs.AddFile(items[0].OriginalPath, 3); // a newer version is in its place
        Assert.Equal(1, await shell.HandleInterruptedOperations());
        Assert.DoesNotContain(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.Contains(dialogs.Log, l => l.Contains(Loc.F("recovery.plugin-taken", "Demo Synth"), StringComparison.Ordinal));
        Assert.Empty(OperationExecutor.FindInterrupted(_journal));
        Assert.Equal(items.Count, s.Quarantine.Items.Count); // old files still listed
        Assert.Equal(0, await shell.HandleInterruptedOperations());
    }

    [Fact]
    public async Task Saying_no_with_two_journals_for_the_same_plugin_asks_once_and_keeps_both()
    {
        var (shell, s, dialogs, _, items) = await RemovedPlugin();
        var op = items[0].OperationId!;
        AtomicFile.WriteJson(Path.Combine(_journal, $"op-{op}.json"), new OperationJournal(op, "plugins", "Rimozione", DateTimeOffset.UtcNow, ["a0"]));
        AtomicFile.WriteJson(Path.Combine(_journal, "op-r5.json"), new OperationJournal("r5", "quarantine", "Ripristino", DateTimeOffset.UtcNow, [], [op]));
        dialogs.Answer = false;
        await shell.HandleInterruptedOperations();
        Assert.Single(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.Equal(2, OperationExecutor.FindInterrupted(_journal).Count);
    }

    [Fact]
    public async Task A_restore_of_two_plugins_with_one_reinstalled_still_finishes_the_other_whole()
    {
        Loc.Instance.Language = "it";
        var dialogs = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(dialogs, new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced, Language = "it" }), AppMode.Advanced, _journal);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var b = @"C:\Program Files\Common Files\VST3\Other Synth.vst3";
        fs.AddDirectory(b);
        fs.AddFile(b + @"\Contents\x86_64-win\Other Synth.vst3", 4_000_000);
        var shell = new ShellViewModel(s);
        var plugins = (PluginsViewModel)shell.Pages["plugins"];
        await plugins.ActivateAsync();
        await plugins.Remove(plugins.Plugins.Single(p => p.Name == "Demo Synth"));
        await plugins.Remove(plugins.Plugins.Single(p => p.Name == "Other Synth"));
        var demo = s.Quarantine.Items.Where(i => i.OriginalPath.Contains("Demo Synth", StringComparison.Ordinal)).ToList();
        var other = s.Quarantine.Items.Where(i => i.OriginalPath.Contains("Other Synth", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(demo);
        Assert.NotEmpty(other);
        fs.AddFile(other[0].OriginalPath, 9); // Other Synth was reinstalled
        AtomicFile.WriteJson(Path.Combine(_journal, "op-r6.json"), new OperationJournal("r6", "quarantine", "Ripristina tutto", DateTimeOffset.UtcNow, [], [demo[0].OperationId!, other[0].OperationId!]));
        dialogs.Log.Clear();

        Assert.Equal(1, await new ShellViewModel(s).HandleInterruptedOperations());
        Assert.Contains(dialogs.Log, l => l.Contains(Loc.F("recovery.plugin-mixed", "Other Synth"), StringComparison.Ordinal));
        Assert.Single(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal)); // asked for Demo Synth only
        Assert.All(demo, i => Assert.True(fs.Exists(i.OriginalPath)));      // whole again
        Assert.All(other, i => Assert.Contains(s.Quarantine.Items, q => q.Id == i.Id)); // old copy kept, listed
        Assert.Empty(OperationExecutor.FindInterrupted(_journal));
    }

    [Fact]
    public async Task Two_journals_for_a_reinstalled_plugin_give_one_message_only()
    {
        var (shell, s, dialogs, _, items) = await RemovedPlugin();
        var fs = (InMemoryFileSystem)s.FileSystem;
        var op = items[0].OperationId!;
        AtomicFile.WriteJson(Path.Combine(_journal, $"op-{op}.json"), new OperationJournal(op, "plugins", "Rimozione", DateTimeOffset.UtcNow, ["a0"]));
        AtomicFile.WriteJson(Path.Combine(_journal, "op-r7.json"), new OperationJournal("r7", "quarantine", "Ripristino", DateTimeOffset.UtcNow, [], [op]));
        fs.AddFile(items[0].OriginalPath, 3);
        await shell.HandleInterruptedOperations();
        Assert.Single(dialogs.Log, l => l.StartsWith("info:", StringComparison.Ordinal));
        Assert.Empty(OperationExecutor.FindInterrupted(_journal));
    }

    [Fact]
    public async Task A_reinstalled_plugin_is_explained_once_even_when_the_other_plugin_is_left_for_later()
    {
        Loc.Instance.Language = "it";
        var dialogs = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(dialogs, new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced, Language = "it" }), AppMode.Advanced, _journal);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var b = @"C:\Program Files\Common Files\VST3\Other Synth.vst3";
        fs.AddDirectory(b);
        fs.AddFile(b + @"\Contents\x86_64-win\Other Synth.vst3", 4_000_000);
        var shell = new ShellViewModel(s);
        var plugins = (PluginsViewModel)shell.Pages["plugins"];
        await plugins.ActivateAsync();
        await plugins.Remove(plugins.Plugins.Single(p => p.Name == "Demo Synth"));
        await plugins.Remove(plugins.Plugins.Single(p => p.Name == "Other Synth"));
        var demo = s.Quarantine.Items.Where(i => i.OriginalPath.Contains("Demo Synth", StringComparison.Ordinal)).ToList();
        var other = s.Quarantine.Items.Where(i => i.OriginalPath.Contains("Other Synth", StringComparison.Ordinal)).ToList();
        fs.AddFile(other[0].OriginalPath, 9);
        AtomicFile.WriteJson(Path.Combine(_journal, "op-r8.json"), new OperationJournal("r8", "quarantine", "Ripristina tutto", DateTimeOffset.UtcNow, [], [demo[0].OperationId!, other[0].OperationId!]));
        dialogs.Answer = false;
        dialogs.Log.Clear();
        await new ShellViewModel(s).HandleInterruptedOperations();
        Assert.Contains(dialogs.Log, l => l.Contains(Loc.F("recovery.plugin-mixed", "Other Synth"), StringComparison.Ordinal));
        dialogs.Log.Clear();
        await new ShellViewModel(s).HandleInterruptedOperations(); // next start
        Assert.DoesNotContain(dialogs.Log, l => l.Contains("Other Synth", StringComparison.Ordinal));
        Assert.Single(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal)); // Demo Synth still asked
        Assert.Single(OperationExecutor.FindInterrupted(_journal));
    }

    [Fact]
    public async Task A_deferred_plugin_is_never_asked_again_in_the_same_start_through_an_overlapping_journal()
    {
        Loc.Instance.Language = "it";
        var dialogs = new ScriptedDialogService { Answer = false };
        var s = DemoServices.Create(dialogs, new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced, Language = "it" }), AppMode.Advanced, _journal);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var b = @"C:\Program Files\Common Files\VST3\Other Synth.vst3";
        fs.AddDirectory(b);
        fs.AddFile(b + @"\Contents\x86_64-win\Other Synth.vst3", 4_000_000);
        var shell = new ShellViewModel(s);
        var plugins = (PluginsViewModel)shell.Pages["plugins"];
        dialogs.Answer = true;
        await plugins.ActivateAsync();
        await plugins.Remove(plugins.Plugins.Single(p => p.Name == "Demo Synth"));
        await plugins.Remove(plugins.Plugins.Single(p => p.Name == "Other Synth"));
        dialogs.Answer = false;
        var opA = s.Quarantine.Items.First(i => i.OriginalPath.Contains("Demo Synth", StringComparison.Ordinal)).OperationId!;
        var opB = s.Quarantine.Items.First(i => i.OriginalPath.Contains("Other Synth", StringComparison.Ordinal)).OperationId!;
        // Whatever order the files are found in: B's removal journal and a restore journal covering A and B.
        AtomicFile.WriteJson(Path.Combine(_journal, $"op-{opB}.json"), new OperationJournal(opB, "plugins", "Rimozione", DateTimeOffset.UtcNow, ["a0"]));
        AtomicFile.WriteJson(Path.Combine(_journal, "op-r9.json"), new OperationJournal("r9", "quarantine", "Ripristina tutto", DateTimeOffset.UtcNow, [], [opA, opB]));
        dialogs.Log.Clear();
        await new ShellViewModel(s).HandleInterruptedOperations();
        Assert.Single(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.Equal(2, OperationExecutor.FindInterrupted(_journal).Count);
    }

    [Fact]
    public async Task A_reinstalled_plugin_explained_through_its_removal_journal_is_not_raised_again_by_a_kept_restore_journal()
    {
        Loc.Instance.Language = "it";
        var dialogs = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(dialogs, new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced, Language = "it" }), AppMode.Advanced, _journal);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var b = @"C:\Program Files\Common Files\VST3\Other Synth.vst3";
        fs.AddDirectory(b);
        fs.AddFile(b + @"\Contents\x86_64-win\Other Synth.vst3", 4_000_000);
        var shell = new ShellViewModel(s);
        var plugins = (PluginsViewModel)shell.Pages["plugins"];
        await plugins.ActivateAsync();
        await plugins.Remove(plugins.Plugins.Single(p => p.Name == "Demo Synth"));
        await plugins.Remove(plugins.Plugins.Single(p => p.Name == "Other Synth"));
        var opA = s.Quarantine.Items.First(i => i.OriginalPath.Contains("Demo Synth", StringComparison.Ordinal)).OperationId!;
        var other = s.Quarantine.Items.First(i => i.OriginalPath.Contains("Other Synth", StringComparison.Ordinal));
        fs.AddFile(other.OriginalPath, 9); // reinstalled
        dialogs.Answer = false;
        // The order the journals are found in is not fixed: try several names so both orders are met.
        foreach (var name in new[] { "a10", "m3", "q77", "r10", "zz10" })
        {
            foreach (var f in Directory.GetFiles(_journal, "op-*.json"))
            {
                File.Delete(f);
            }

            AtomicFile.WriteJson(Path.Combine(_journal, $"op-{other.OperationId}.json"), new OperationJournal(other.OperationId!, "plugins", "Rimozione", DateTimeOffset.UtcNow, ["a0"]));
            AtomicFile.WriteJson(Path.Combine(_journal, $"op-{name}.json"), new OperationJournal(name, "quarantine", "Ripristina tutto", DateTimeOffset.UtcNow, [], [opA, other.OperationId!]));
            dialogs.Log.Clear();
            await new ShellViewModel(s).HandleInterruptedOperations();
            Assert.Single(dialogs.Log, l => l.Contains("Other Synth", StringComparison.Ordinal));
            dialogs.Log.Clear();
            await new ShellViewModel(s).HandleInterruptedOperations(); // next start
            Assert.DoesNotContain(dialogs.Log, l => l.Contains("Other Synth", StringComparison.Ordinal));
            Assert.Single(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal)); // Demo Synth still asked
        }
    }

    [Fact]
    public async Task Plugins_removed_together_stay_separate_and_one_can_be_put_back_alone()
    {
        Loc.Instance.Language = "it";
        var dialogs = new ScriptedDialogService { Answer = true };
        var s = DemoServices.Create(dialogs, new InMemorySettingsStore(new AppSettings { Mode = AppMode.Advanced, Language = "it" }), AppMode.Advanced, _journal);
        var fs = (InMemoryFileSystem)s.FileSystem;
        var b = @"C:\Program Files\Common Files\VST3\Other Synth.vst3";
        fs.AddDirectory(b);
        fs.AddFile(b + @"\Contents\x86_64-win\Other Synth.vst3", 4_000_000);
        var plugins = (PluginsViewModel)new ShellViewModel(s).Pages["plugins"];
        await plugins.ActivateAsync();
        dialogs.Log.Clear();
        await plugins.RemoveSelected(plugins.Plugins.Where(p => p.Name is "Demo Synth" or "Other Synth").ToList());
        Assert.Single(dialogs.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal)); // asked once for both
        var groups = s.Quarantine.Items.Select(i => i.OperationId).Distinct().ToList();
        Assert.Equal(2, groups.Count); // one group per plugin
        Assert.Equal(2, plugins.Quarantined.Count);

        var other = plugins.Quarantined.Single(q => q.Name.Contains("Other Synth", StringComparison.Ordinal));
        await plugins.RestoreQuarantined(other);
        Assert.True(fs.Exists(b + @"\Contents\x86_64-win\Other Synth.vst3"));      // back, whole
        Assert.All(s.Quarantine.Items, i => Assert.Contains("Demo Synth", i.OriginalPath, StringComparison.Ordinal)); // the other stays
        Assert.Single(plugins.Quarantined);
    }
}

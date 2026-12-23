using System.Collections;
using System.Reflection;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;

namespace VoltMachyne.Titan.Presentation.Tests;

public sealed class ViewModelTests
{
    private static (ShellViewModel Shell, TitanServices S, ScriptedDialogService Dialogs) Create(AppMode mode, bool answer = true)
    {
        var dialogs = new ScriptedDialogService { Answer = answer, Folder = @"C:\Users\Demo\Music\Demo", File = @"C:\Users\Demo\Music\Demo\loop.wav" };
        var s = DemoServices.Create(dialogs, null, mode);
        return (new ShellViewModel(s), s, dialogs);
    }

    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    public Task Every_page_and_command_renders_without_missing_texts(string lang) => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = lang;
            Loc.MissingKeys.Clear();
            var (shell, _, _) = Create(AppMode.Advanced, answer: false);
            for (var i = 0; i < 3; i++)
            {
                shell.Tick();
            }

            foreach (var (key, page) in shell.Pages)
            {
                shell.NavigateToCommand.Execute(key);
                await page.ActivateAsync();
                await RunAllCommands(page);
            }

            shell.SearchText = "dupl";
            var bad = new List<string>();
            CollectStrings(shell, "shell", bad, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);
            Assert.Empty(bad);
            Assert.Empty(Loc.MissingKeys.Keys);
    });

    [Fact]
    public Task Scan_select_quarantine_restore_works_end_to_end() => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = "it";
            var (shell, s, d) = Create(AppMode.Simple, answer: true);
            var fs = (InMemoryFileSystem)s.FileSystem;
            Assert.True(s.ModificationsAllowed); // one interface: possible, but only after preview and confirmation

            await shell.Cleaner.ScanAsync();
            foreach (var r in shell.Cleaner.Rows.Where(r => r.IsSelectable))
            {
                r.IsSelected = true;
            }

            shell.Cleaner.Review();
            Assert.NotEmpty(shell.Cleaner.PreviewItems);
            await shell.Cleaner.Execute();

            // Preview → specific confirmation → into the quarantine (recoverable), never deleted for good.
            Assert.Contains(d.Log, l => l.Contains(Loc.T("cleaner.confirm-title"), StringComparison.Ordinal));
            var previewed = s.Quarantine.Items.Select(i => i.OriginalPath).ToList();
            Assert.NotEmpty(previewed);
            Assert.All(previewed, p => Assert.False(fs.Exists(p)));
            Assert.Equal(previewed.Count, shell.Cleaner.QuarantineItems.Count);

            // Restore: every file is back where it was.
            await shell.Cleaner.RestoreAll();
            Assert.Empty(s.Quarantine.Items);
            Assert.All(previewed, p => Assert.True(fs.Exists(p)));
    });

    [Fact]
    public Task Emptying_the_quarantine_says_it_cannot_be_undone_and_declining_keeps_everything() => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = "it";
            var (shell, s, d) = Create(AppMode.Simple, answer: true);
            await shell.Cleaner.ScanAsync();
            shell.Cleaner.Review();
            await shell.Cleaner.Execute();
            var stored = s.Quarantine.Items.Count;
            Assert.True(stored > 0);

            d.Answer = false;
            await shell.Cleaner.PurgeQuarantine();
            Assert.Contains(Loc.T("op.not-reversible"), d.Summaries[^1], StringComparison.Ordinal);
            Assert.Equal(stored, s.Quarantine.Items.Count);
    });

    [Fact]
    public Task Delete_permanently_goes_through_the_quarantine_and_asks_a_last_time() => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = "it";
            var (shell, s, d) = Create(AppMode.Advanced, answer: true);
            var fs = (InMemoryFileSystem)s.FileSystem;
            await shell.Cleaner.ScanAsync();
            shell.Cleaner.Review();
            var previewed = shell.Cleaner.PreviewItems.ToList();
            Assert.NotEmpty(previewed);
            Assert.False(shell.Cleaner.DeletePermanently); // default: quarantine
            shell.Cleaner.DeletePermanently = true;
            await shell.Cleaner.Execute();
            Assert.Contains(d.Log, l => l.Contains(Loc.T("cleaner.purge-now-title"), StringComparison.Ordinal));
            var last = d.Summaries[^1];
            Assert.Contains("NON RECUPERABILE", last, StringComparison.Ordinal);
            Assert.Contains(previewed.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " file", last, StringComparison.Ordinal);
            Assert.Empty(s.Quarantine.Items);
            Assert.Empty(shell.Cleaner.QuarantineItems);
            Assert.True(fs.Exists(@"C:\Users\Demo\Music\Demo\loop.wav"));
            Assert.False(shell.Cleaner.DeletePermanently); // one run only

            // The next cleanup, without ticking the box again, keeps everything in the quarantine.
            fs.AddFile(@"C:\Users\Demo\AppData\Local\Temp\again.tmp", 100, DateTime.UtcNow.AddDays(-3));
            await shell.Cleaner.ScanAsync();
            shell.Cleaner.Review();
            var again = shell.Cleaner.PreviewItems.Count;
            await shell.Cleaner.Execute();
            Assert.Equal(again, s.Quarantine.Items.Count);
    });

    [Fact]
    public Task Declining_the_last_confirmation_keeps_the_files_in_the_quarantine() => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = "it";
            var (shell, s, d) = Create(AppMode.Advanced, answer: true);
            await shell.Cleaner.ScanAsync();
            shell.Cleaner.Review();
            var previewed = shell.Cleaner.PreviewItems.Count;
            shell.Cleaner.DeletePermanently = true;
            d.AnswerFor = t => !t.Contains(Loc.T("cleaner.purge-now-title"), StringComparison.Ordinal);
            await shell.Cleaner.Execute();
            Assert.Equal(previewed, s.Quarantine.Items.Count);
            Assert.Contains(Loc.T("cleaner.purge-kept"), shell.Cleaner.Status, StringComparison.Ordinal); // never «nothing changed»
            Assert.DoesNotContain(Loc.T("op.cancelled"), shell.Cleaner.Status, StringComparison.Ordinal);
    });

    [Fact]
    public void A_removed_plugin_counts_as_old_only_when_all_of_it_is()
    {
            var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
            QuarantineItem P(string id, double days) => new(id, @"C:\p\" + id, @"C:\q\" + id, @"C:\p", 10, default, now.AddDays(-days), "synth", "plugins");
            Assert.Empty(CleanerViewModel.SelectOld([P("a", 7.0001), P("b", 6.9999)], now)); // never half a bundle
            Assert.Equal(2, CleanerViewModel.SelectOld([P("a", 8), P("b", 7.5)], now).Count);
    }

    [Fact]
    public Task The_home_notice_and_the_purge_follow_an_undo_done_elsewhere() => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = "it";
            var d = new ScriptedDialogService { Answer = true };
            var clock = new MovableClock();
            var s = DemoServices.Create(d, null, AppMode.Advanced) with { Clock = clock };
            var shell = new ShellViewModel(s);
            await shell.Cleaner.ScanAsync();
            shell.Cleaner.Review();
            await shell.Cleaner.Execute();
            Assert.NotEmpty(s.Quarantine.Items);
            clock.Now = clock.Now.AddDays(8);
            await shell.Cleaner.RefreshQuarantineAsync();
            Assert.True(shell.Cleaner.HasOldQuarantine); // pointed out on the Home page
            clock.Now = DateTimeOffset.UtcNow;            // the undo is confirmed now
            var history = (HistoryViewModel)shell.Pages["history"]; // the cleanup is undone from the History page
            await history.ActivateAsync();
            await history.UndoCommand.ExecuteAsync(history.Rows.First(r => r.CanUndo));
            Assert.Empty(s.Quarantine.Items);
            clock.Now = clock.Now.AddDays(8);
            d.Log.Clear();
            await shell.Cleaner.PurgeOldQuarantine();
            Assert.DoesNotContain(d.Log, l => l.Contains(Loc.T("cleaner.purge-first-title"), StringComparison.Ordinal)); // never asks about files not there
            Assert.False(shell.Cleaner.HasOldQuarantine);
    });

    [Fact]
    public void Only_files_older_than_seven_days_are_pointed_out()
    {
            var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
            QuarantineItem Item(string id, double days) => new(id, @"C:\a\" + id, @"C:\q\" + id, @"C:\a", 10, default, now.AddDays(-days), "op", "cleaner");
            var old = CleanerViewModel.SelectOld([Item("new", 1), Item("week", 7), Item("old", 8), Item("older", 30)], now);
            Assert.Equal(["old", "older"], old.Select(i => i.Id).ToArray());
    }

    [Fact]
    public Task Cancelled_confirmation_changes_nothing() => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = "it";
            var (shell, s, _) = Create(AppMode.Advanced, answer: false);
            var fs = (InMemoryFileSystem)s.FileSystem;
            await shell.Cleaner.ScanAsync();
            shell.Cleaner.Review();
            await shell.Cleaner.Execute();
            Assert.Empty(fs.Mutations);
            Assert.Equal(Loc.T("op.cancelled"), shell.Cleaner.Status);
    });

    [Fact]
    public Task Advanced_cleaning_quarantines_only_previewed_files_and_restores_them() => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = "it";
            var (shell, s, _) = Create(AppMode.Advanced, answer: true);
            var fs = (InMemoryFileSystem)s.FileSystem;
            var before = fs.AllPaths.Where(p => p.Contains(@"\Temp\", StringComparison.Ordinal)).ToHashSet();
            await shell.Cleaner.ScanAsync();
            shell.Cleaner.Review();
            var previewed = shell.Cleaner.PreviewItems.Count;
            Assert.True(previewed > 0);
            await shell.Cleaner.Execute();
            Assert.Equal(previewed, s.Quarantine.Items.Count);
            Assert.All(fs.Mutations, m => Assert.DoesNotContain(@"\Music\", m, StringComparison.Ordinal));
            Assert.True(fs.Exists(@"C:\Users\Demo\Music\Demo\loop.wav"));

            await shell.Cleaner.RestoreAll();
            Assert.Empty(s.Quarantine.Items);
            Assert.All(before, p => Assert.True(fs.Exists(p), p));
    });

    [Fact]
    public Task Startup_toggle_is_reversible_and_machine_entries_stay_read_only() => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = "it";
            var (shell, s, _) = Create(AppMode.Advanced, answer: true);
            var perf = (PerformanceViewModel)shell.Pages["performance"];
            await perf.RefreshAsync();
            await perf.ToggleAsync(perf.Startup.First(r => r.Item.Name == "Chat App"));
            Assert.False(s.Startup.List().First(i => i.Name == "Chat App").Enabled);
            await perf.ToggleAsync(perf.Startup.First(r => r.Item.Name == "Chat App"));
            Assert.True(s.Startup.List().First(i => i.Name == "Chat App").Enabled);
            await perf.ToggleAsync(perf.Startup.First(r => r.Item.Scope == VoltMachyne.Titan.Core.SystemInfo.StartupScope.AllUsers));
            Assert.True(s.Startup.List().First(i => i.Scope == VoltMachyne.Titan.Core.SystemInfo.StartupScope.AllUsers).Enabled);
    });

    [Fact]
    public Task Startup_entry_off_and_back_on_only_after_confirmation() => UiThread.RunAsync(async () =>
    {
            Loc.Instance.Language = "it";
            var (shell, s, d) = Create(AppMode.Simple, answer: true);
            var perf = (PerformanceViewModel)shell.Pages["performance"];
            await perf.RefreshAsync();
            await perf.ToggleAsync(perf.Startup.First(r => r.Item.Name == "Chat App"));
            Assert.Contains(d.Log, l => l.StartsWith("confirm:", StringComparison.Ordinal));
            Assert.False(s.Startup.List().First(i => i.Name == "Chat App").Enabled);
            await perf.ToggleAsync(perf.Startup.First(r => r.Item.Name == "Chat App"));
            Assert.True(s.Startup.List().First(i => i.Name == "Chat App").Enabled);
    });

    [Fact]
    public void Demo_data_is_always_labelled()
    {
        var (shell, s, _) = Create(AppMode.Simple);
        Assert.True(shell.IsDemo);
        Assert.True(s.Metrics.Sample().IsDemo);
        Assert.False(string.IsNullOrWhiteSpace(Loc.T("demo.banner")));
    }

    [Fact]
    public void Search_finds_features_in_both_languages()
    {
        var (shell, _, _) = Create(AppMode.Simple);
        Loc.Instance.Language = "it";
        shell.SearchText = "duplicati";
        Assert.Contains(shell.SearchResults, h => h.PageKey == "files");
        Loc.Instance.Language = "en";
        shell.SearchText = "startup";
        Assert.Contains(shell.SearchResults, h => h.PageKey == "performance");
        Loc.Instance.Language = "it";
    }

    private static async Task RunAllCommands(object vm)
    {
        foreach (var p in vm.GetType().GetProperties().Where(p => typeof(ICommand).IsAssignableFrom(p.PropertyType)))
        {
            var cmd = (ICommand)p.GetValue(vm)!;
            if (!cmd.CanExecute(null))
            {
                continue;
            }

            if (cmd is IAsyncRelayCommand a)
            {
                await a.ExecuteAsync(null);
            }
            else
            {
                cmd.Execute(null);
            }
        }
    }

    private static void CollectStrings(object? o, string path, List<string> bad, HashSet<object> seen, int depth)
    {
        if (o is null || depth > 6 || o is string || o.GetType().IsPrimitive || !seen.Add(o))
        {
            return;
        }

        var ns = o.GetType().Namespace ?? string.Empty;
        if (o is IEnumerable e)
        {
            var i = 0;
            foreach (var item in e)
            {
                if (item is string str)
                {
                    Check(str, $"{path}[{i}]", bad);
                }
                else
                {
                    CollectStrings(item, $"{path}[{i}]", bad, seen, depth + 1);
                }

                if (++i > 50)
                {
                    break;
                }
            }

            if (o is not ObservableObjectMarker)
            {
                return;
            }
        }

        if (!ns.StartsWith("VoltMachyne.Titan.Presentation", StringComparison.Ordinal))
        {
            return;
        }

        foreach (var p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
        {
            object? v;
            try
            {
                v = p.GetValue(o);
            }
            catch (TargetInvocationException)
            {
                continue;
            }

            if (v is string s)
            {
                Check(s, path + "." + p.Name, bad);
            }
            else if (v is not ICommand)
            {
                CollectStrings(v, path + "." + p.Name, bad, seen, depth + 1);
            }
        }
    }

    private static void Check(string s, string path, List<string> bad)
    {
        if (s.Contains('⟦', StringComparison.Ordinal))
        {
            bad.Add(path + " = " + s);
        }
    }

    private interface ObservableObjectMarker
    {
    }
}

internal sealed class MovableClock : IClock
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
}

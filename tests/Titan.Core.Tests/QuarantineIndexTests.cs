using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Storage;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class QuarantineIndexTests : IDisposable
{
    private const string Root = @"C:\Users\mario\AppData\Local\VoltMachyne\TitanEdition\Quarantine";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "titan-qidx-" + Guid.NewGuid().ToString("N"));

    public QuarantineIndexTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private static QuarantineItem Item(string id) =>
        new(id, @"C:\Users\mario\AppData\Local\Temp\" + id, Root + @"\" + id + @"\data.bin", @"C:\Users\mario\AppData\Local\Temp", 1, new FileIdentity("v", id, 1, 1), DateTimeOffset.UnixEpoch, "op", "cleaner");

    [Fact]
    public void Adds_and_removals_survive_a_restart_and_compaction()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        for (var i = 0; i < 1200; i++)
        {
            Assert.True(store.TryAdd(Item("i" + i), out _));
        }

        Assert.True(store.TryRemove("i5"));
        Assert.True(store.TryRemove("i1100"));

        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.Equal(1198, again.Items.Count);
        Assert.Null(again.Find("i5"));
        Assert.Null(again.Find("i1100"));
        Assert.NotNull(again.Find("i1199"));
        Assert.True(File.Exists(file)); // compaction wrote a snapshot
    }

    [Fact]
    public void A_torn_last_line_is_ignored_and_the_next_write_stays_readable()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(store.TryAdd(Item("a"), out _));
        File.AppendAllText(file + ".log", "\n{\"item\":{\"id\":\"half"); // power cut in the middle of a write
        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.Single(again.Items);
        Assert.True(again.TryAdd(Item("b"), out _));
        var third = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.Equal(["a", "b"], third.Items.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void A_copy_that_succeeds_later_is_never_reported_as_missing()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        File.WriteAllText(file, "[ {\"id\": \"a\", oops ]");
        var failing = new JsonQuarantineIndex(file) { KeepCopy = (_, _) => false };
        _ = failing.Load();
        Assert.True(failing.CopyFailed);
        failing.KeepCopy = AtomicFile.KeepCorruptCopy;     // space freed
        _ = failing.Load();
        Assert.False(failing.CopyFailed);
        Assert.True(failing.Damaged);
    }

    [Theory]
    [InlineData("\"identity\": null")]
    [InlineData("\"size\": \"big\"")]
    [InlineData("\"originalPath\": null")]
    [InlineData("\"quarantinedUtc\": \"yesterday\"")]
    public void A_hand_edited_entry_that_cannot_be_used_is_reported_and_copied_before_any_rewrite(string edit)
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(store.TryAdd(Item("a"), out _));
        Assert.True(store.TryAdd(Item("b"), out _));
        new JsonQuarantineIndex(file).Save(new JsonQuarantineIndex(file).Load()); // snapshot only
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsArray();
        var b = json.Single(n => (string?)n!["id"] == "b")!.AsObject();
        var (key, value) = (edit[1..edit.IndexOf('"', 1)], System.Text.Json.Nodes.JsonNode.Parse(edit[(edit.IndexOf(':') + 1)..]));
        b[key] = value;
        File.WriteAllText(file, json.ToJsonString());
        var edited = File.ReadAllBytes(file);

        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.Single(again.Items);
        Assert.Equal("quarantine.index-damaged", again.IndexProblem);           // said, never silent
        Assert.Contains(Directory.GetFiles(_dir), f => f.Contains(".corrupt", StringComparison.Ordinal) && File.ReadAllBytes(f).SequenceEqual(edited));
    }

    [Fact]
    public void A_power_cut_in_the_middle_of_a_write_never_shows_as_damage_later()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(store.TryAdd(Item("a"), out _));
        File.AppendAllText(file + ".log", "\n{\"item\":{\"id\":\"half"); // power cut in the middle of a write
        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(again.TryAdd(Item("b"), out _));
        var third = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.Equal(["a", "b"], third.Items.Select(i => i.Id).ToArray());
        Assert.False(third.IndexDamaged);
        Assert.Null(third.IndexProblem);
        Assert.Empty(Directory.GetFiles(_dir, "*.corrupt*"));
    }

    [Fact]
    public void A_power_cut_that_leaves_zero_bytes_at_the_end_is_a_torn_write_not_damage()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(store.TryAdd(Item("a"), out _));
        File.AppendAllText(file + ".log", "\n{\"item\":{\"id\":\"a1\",\"originalPath\":\"C:\\\\x\0\0\0\0");
        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.Equal(["a"], again.Items.Select(i => i.Id).ToArray());
        Assert.Null(again.IndexProblem);
        Assert.Empty(Directory.GetFiles(_dir, "*.corrupt*"));
    }

    [Fact]
    public void A_bad_byte_in_the_last_complete_line_is_damage_its_record_kept_and_copied()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(store.TryAdd(Item("a"), out _));
        Assert.True(store.TryAdd(Item("b"), out _));
        var log = file + ".log";
        var text = File.ReadAllText(log);
        var at = text.LastIndexOf("{\"item\":", StringComparison.Ordinal);
        text = text[..at] + "{\"item\"#" + text[(at + "{\"item\":".Length)..]; // one bad byte in b's (last) line
        File.WriteAllText(log, text);
        var damaged = File.ReadAllBytes(log);
        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.Equal(["a", "b"], again.Items.Select(i => i.Id).OrderBy(x => x).ToArray());
        Assert.Equal("quarantine.index-damaged", again.IndexProblem);
        Assert.Equal(damaged, File.ReadAllBytes(log + ".corrupt"));
    }

    [Fact]
    public void A_damaged_middle_log_line_is_reported_copied_exactly_and_its_record_kept()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        foreach (var id in new[] { "a", "b", "c" })
        {
            Assert.True(store.TryAdd(Item(id), out _));
        }

        var log = file + ".log";
        var lines = File.ReadAllText(log).Split('\n');
        var bi = Array.FindIndex(lines, l => l.Contains("\"b\"", StringComparison.Ordinal));
        lines[bi] = lines[bi].Replace("{\"item\":", "{\"item\"#", StringComparison.Ordinal); // one bad byte before b's record
        File.WriteAllText(log, string.Join('\n', lines));
        var damaged = File.ReadAllBytes(log);

        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(again.IndexDamaged);                                  // said, never silent
        Assert.Equal(["a", "b", "c"], again.Items.Select(i => i.Id).OrderBy(x => x).ToArray()); // b salvaged
        Assert.Equal(damaged, File.ReadAllBytes(log + ".corrupt"));       // byte-exact copy of the damage

        // No copy possible (full disk): the damaged log is never written over or deleted.
        File.Delete(log + ".corrupt");
        File.WriteAllBytes(log, damaged); // (with the copy in place TITAN had already rewritten the list safely)
        var idx = new JsonQuarantineIndex(file) { KeepCopy = (_, _) => false };
        _ = idx.Load();
        Assert.True(idx.Unreadable);
        Assert.True(idx.CopyFailed); // told as «no copy could be kept», never «a copy was kept»
        Assert.Equal("quarantine.index-damaged-no-copy", new QuarantineStore(Root, new JsonQuarantineIndex(file) { KeepCopy = (_, _) => false }).IndexProblem);
        Assert.Throws<IOException>(() => idx.Save([]));
        Assert.Equal(damaged, File.ReadAllBytes(log));
    }

    [Fact]
    public void Each_add_costs_the_same_however_full_the_quarantine_is()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
        {
            store.TryAdd(Item("f" + i), out _);
        }

        var first = sw.ElapsedMilliseconds;
        sw.Restart();
        for (var i = 1000; i < 2000; i++)
        {
            store.TryAdd(Item("f" + i), out _);
        }

        var second = sw.ElapsedMilliseconds;
        Assert.True(second < Math.Max(first, 100) * 3, $"first 1000: {first} ms, next 1000: {second} ms");
    }

    [Fact]
    public void One_damaged_entry_in_the_snapshot_never_hides_the_others()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var good = System.Text.Json.JsonSerializer.Serialize(Item("ok1"), VoltMachyne.Titan.Core.Storage.AtomicFile.JsonOptions);
        var bad = good.Replace("ok1", "bad1", StringComparison.Ordinal);
        bad = System.Text.RegularExpressions.Regex.Replace(bad, "\"identity\"\\s*:\\s*\\{[^}]*\\}", "\"identity\": null");
        Assert.Contains("\"identity\": null", bad);
        File.WriteAllText(file, "[" + good + "," + bad + ", 42, \"x\"]");
        var loaded = new JsonQuarantineIndex(file).Load();
        Assert.Equal("ok1", Assert.Single(loaded).Id);
    }

    [Fact]
    public void An_earlier_damaged_copy_is_never_overwritten()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        File.WriteAllText(file, "{ torn");
        _ = new JsonQuarantineIndex(file).Load();
        File.WriteAllText(file, "[ torn again");
        _ = new JsonQuarantineIndex(file).Load();
        Assert.Equal("{ torn", File.ReadAllText(file + ".corrupt"));
        Assert.Single(Directory.GetFiles(_dir, "quarantine-index.json.corrupt-*"));
    }

    [Fact]
    public void A_damaged_list_is_never_written_over_when_no_copy_of_it_can_be_kept()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        for (var i = 0; i < 3; i++)
        {
            Assert.True(store.TryAdd(Item("i" + i), out _));
        }

        new JsonQuarantineIndex(file).Save(new JsonQuarantineIndex(file).Load());
        File.Delete(file + ".log");
        var full = File.ReadAllText(file);
        var torn = full[..full.LastIndexOf('}')]; // cut inside the last entry (line endings differ between systems)
        File.WriteAllText(file, torn);
        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file) { KeepCopy = (_, _) => false }); // full disk
        Assert.Equal(2, again.Items.Count);
        Assert.Equal(torn, File.ReadAllText(file)); // the only full copy of the list stays as it was
        Assert.True(again.TryAdd(Item("n1"), out _)); // new items still recorded (in the log)
        var later = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.Contains(later.Items, x => x.Id == "n1");
        Assert.True(File.Exists(file + ".corrupt")); // copy made as soon as it can be
    }

    [Fact]
    public void A_copy_of_damage_is_made_under_another_name_when_the_usual_one_is_taken()
    {
        var f = Path.Combine(_dir, "x.json");
        File.WriteAllText(f, "{ torn");
        Directory.CreateDirectory(f + ".corrupt");
        Assert.True(AtomicFile.KeepCorruptCopy(f, "{ torn"u8.ToArray()));
        Assert.True(AtomicFile.KeepCorruptCopy(f, "{ torn"u8.ToArray())); // same damage: no second copy
        Assert.Single(Directory.GetFiles(_dir, "x.json.corrupt-*"));
        Assert.False(AtomicFile.KeepCorruptCopy(Path.Combine(_dir, "missing", "y.json"), "z"u8.ToArray()));
    }

    [Fact]
    public void The_copy_of_damage_is_byte_exact_and_two_different_bad_bytes_give_two_copies()
    {
        var f = Path.Combine(_dir, "s.json");
        byte[] one = [0xEF, 0xBB, 0xBF, .. "{\"Theme\":\"Dark\", \"x\": "u8, 0xF5, 0x22];
        File.WriteAllBytes(f, one);
        _ = AtomicFile.ReadJson(f, () => new Dictionary<string, string>());
        Assert.Equal(one, File.ReadAllBytes(f + ".corrupt")); // BOM and the bad byte kept as they were
        File.WriteAllBytes(f, [0x7B, 0xF6]);
        _ = AtomicFile.ReadJson(f, () => new Dictionary<string, string>());
        File.WriteAllBytes(f, [0x7B, 0xF7]); // decodes to the same text as the one before, but is other damage
        _ = AtomicFile.ReadJson(f, () => new Dictionary<string, string>());
        Assert.Equal(3, Directory.GetFiles(_dir, "s.json.corrupt*").Length);
    }

    [Fact]
    public void A_torn_list_keeps_every_entry_before_the_damage_and_says_so()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        for (var i = 0; i < 3; i++)
        {
            Assert.True(store.TryAdd(Item("i" + i), out _));
        }

        new JsonQuarantineIndex(file).Save(new JsonQuarantineIndex(file).Load()); // fold the log into the snapshot
        File.Delete(file + ".log");
        var text = File.ReadAllText(file);
        var torn = text[..text.LastIndexOf('}')]; // torn tail, inside the last entry (line endings differ between systems)
        File.WriteAllText(file, torn);
        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(again.IndexDamaged);
        Assert.Equal(2, again.Items.Count); // the last, torn entry is the only one lost
        Assert.Equal(torn, File.ReadAllText(file + ".corrupt")); // and its text is kept aside
        for (var i = 0; i < 600; i++)
        {
            Assert.True(again.TryAdd(Item("n" + i), out _));
        }

        Assert.Equal(602, new QuarantineStore(Root, new JsonQuarantineIndex(file)).Items.Count);
    }

    [Fact]
    public void A_list_that_cannot_be_read_is_unknown_not_empty_and_is_never_written_over()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        for (var i = 0; i < 3; i++)
        {
            Assert.True(store.TryAdd(Item("i" + i), out _));
        }

        new JsonQuarantineIndex(file).Save(new JsonQuarantineIndex(file).Load());
        var before = File.ReadAllText(file);
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var held = new QuarantineStore(Root, new JsonQuarantineIndex(file));
            Assert.True(held.IndexDamaged); // said, not shown as an empty quarantine
            for (var i = 0; i < 600; i++)
            {
                held.TryAdd(Item("n" + i), out _); // the log still records them
            }

            Assert.Equal(0, held.Reconcile(new VoltMachyne.Titan.Core.Demo.InMemoryFileSystem()));
        }

        Assert.Equal(before, File.ReadAllText(file));
        Assert.Equal(603, new QuarantineStore(Root, new JsonQuarantineIndex(file)).Items.Count);
    }

    [Fact]
    public void A_quarantine_log_that_cannot_be_read_never_throws()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(store.TryAdd(Item("a"), out _));
        using var hold = new FileStream(file + ".log", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var again = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        _ = again.Items;
        Assert.True(again.IndexDamaged);
    }

    [Fact]
    public void One_bad_byte_in_the_middle_loses_only_the_entry_it_is_in()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        new JsonQuarantineIndex(file).Save(Enumerable.Range(0, 5).Select(i => Item("i" + i)).ToList());
        var text = File.ReadAllText(file);
        var at = text.IndexOf("\"i2\"", StringComparison.Ordinal) + 40;
        File.WriteAllText(file, text[..at] + "\u0001{{" + text[(at + 1)..]);
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.True(store.IndexDamaged);
        Assert.Equal(["i0", "i1", "i3", "i4"], store.Items.Select(i => i.Id).Order().ToArray());
        for (var i = 0; i < 600; i++)
        {
            Assert.True(store.TryAdd(Item("n" + i), out _));
        }

        Assert.Equal(604, new QuarantineStore(Root, new JsonQuarantineIndex(file)).Items.Count);
    }

    [Fact]
    public void While_the_list_cannot_be_read_it_is_not_read_again_for_every_file()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        new JsonQuarantineIndex(file).Save(Enumerable.Range(0, 2000).Select(i => Item("i" + i)).ToList());
        // Baseline: the same 1000 additions with a readable list. Each one is written through to the disk, which costs
        // what the disk costs (tens of ms on some runners); a locked list must add no re-reading on top of that.
        var other = Path.Combine(_dir, "baseline-index.json");
        new JsonQuarantineIndex(other).Save(Enumerable.Range(0, 2000).Select(i => Item("i" + i)).ToList());
        var normal = new QuarantineStore(Root, new JsonQuarantineIndex(other));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
        {
            Assert.True(normal.TryAdd(Item("b" + i), out _));
        }

        var baseline = sw.ElapsedMilliseconds;
        using var hold = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        sw.Restart();
        for (var i = 0; i < 1000; i++)
        {
            Assert.True(store.TryAdd(Item("n" + i), out _));
            Assert.NotNull(store.Find("n" + i));
        }

        Assert.True(sw.ElapsedMilliseconds < (baseline * 2) + 3000, $"{sw.ElapsedMilliseconds} ms (readable list: {baseline} ms)");
        Assert.True(store.IndexDamaged);
    }

    [Fact]
    public void A_large_torn_list_is_rebuilt_in_linear_time_and_written_back_once()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");

        // Linear, not quadratic: measured as how the time grows from 5 000 to 20 000 entries (×4 entries: about ×4 time;
        // quadratic would be ×16), so a slow or busy test machine cannot fail it and a quadratic rebuild always does.
        double Rebuild(int n)
        {
            var best = double.MaxValue;
            for (var round = 0; round < 3; round++)
            {
                new JsonQuarantineIndex(file).Save(Enumerable.Range(0, n).Select(i => Item("i" + i)).ToList());
                File.WriteAllText(file, File.ReadAllText(file)[..^50]);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var s = new QuarantineStore(Root, new JsonQuarantineIndex(file));
                best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                Assert.Equal(n - 1, s.Items.Count);
                Assert.True(s.IndexDamaged);
            }

            return best;
        }

        var small = Rebuild(5_000);
        var large = Rebuild(20_000);
        Assert.True(large < Math.Max(small, 20) * 8, $"5 000: {small:0} ms, 20 000: {large:0} ms");
        Assert.True(large < 15_000, $"{large:0} ms");

        new JsonQuarantineIndex(file).Save(Enumerable.Range(0, 20_000).Select(i => Item("i" + i)).ToList());
        File.WriteAllText(file, File.ReadAllText(file)[..^50]);
        var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
        Assert.Equal(19_999, store.Items.Count);
        Assert.True(store.IndexDamaged);
        var next = new QuarantineStore(Root, new JsonQuarantineIndex(file)); // repaired on disk: no salvage at the next start
        Assert.False(next.IndexDamaged);
        Assert.Equal(19_999, next.Items.Count);
    }

    [Fact]
    public async Task A_start_up_load_and_a_reconcile_together_never_lose_the_recent_entries()
    {
        var file = Path.Combine(_dir, "quarantine-index.json");
        new JsonQuarantineIndex(file).Save(Enumerable.Range(0, 3000).Select(i => Item("i" + i)).ToList());
        var text = File.ReadAllText(file);
        var at = text.IndexOf("\"i5\"", StringComparison.Ordinal) + 40;
        File.WriteAllText(file, text[..at] + "\u0001{{" + text[(at + 1)..]);
        var log = new JsonQuarantineIndex(file);
        for (var i = 0; i < 50; i++)
        {
            log.Append(Item("new" + i));
        }

        var fs = new VoltMachyne.Titan.Core.Demo.InMemoryFileSystem();
        for (var run = 0; run < 20; run++)
        {
            var store = new QuarantineStore(Root, new JsonQuarantineIndex(file));
            await Task.WhenAll(Task.Run(store.Preload), Task.Run(store.Preload), Task.Run(() => _ = store.Items));
            Assert.Equal(50, store.Items.Count(x => x.Id.StartsWith("new", StringComparison.Ordinal)));
        }

        Assert.Equal(50, new QuarantineStore(Root, new JsonQuarantineIndex(file)).Items.Count(x => x.Id.StartsWith("new", StringComparison.Ordinal)));
    }
}

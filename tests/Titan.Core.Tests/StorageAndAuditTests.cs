using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Storage;
using VoltMachyne.Titan.Testing;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class StorageAndAuditTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "titan-tests-" + Guid.NewGuid().ToString("N"));

    public StorageAndAuditTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed record Sample(string Name, int Value);

    [Fact]
    public void Atomic_json_roundtrip_and_no_temp_leftovers()
    {
        var f = Path.Combine(_dir, "s.json");
        AtomicFile.WriteJson(f, new Sample("a", 1));
        AtomicFile.WriteJson(f, new Sample("b", 2));
        Assert.Equal(new Sample("b", 2), AtomicFile.ReadJson(f, () => new Sample("x", 0)));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Corrupt_json_falls_back_and_is_preserved()
    {
        var f = Path.Combine(_dir, "c.json");
        File.WriteAllText(f, "{ not json");
        Assert.Equal(new Sample("x", 0), AtomicFile.ReadJson(f, () => new Sample("x", 0)));
        Assert.True(File.Exists(f + ".corrupt"));
    }

    [Fact]
    public void Recent_entries_come_from_the_end_of_a_large_log_newest_first_and_the_chain_stays_valid()
    {
        var log = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero)));
        for (var i = 0; i < 6_000; i++)
        {
            log.Write("cleaner", "action.QuarantineFile", "ok", "op", @"C:\Users\mario\AppData\Local\Temp\file-" + i + "-è中.tmp");
        }

        File.AppendAllText(log.CurrentFile, "{ torn line without end");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var recent = log.ReadRecent(100);
        sw.Stop();
        Assert.Equal(100, recent.Count);
        Assert.EndsWith("file-5999-è中.tmp", recent[0].Target, StringComparison.Ordinal);
        Assert.EndsWith("file-5900-è中.tmp", recent[^1].Target, StringComparison.Ordinal);
        Assert.True(sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms");
        Assert.Equal(5, log.ReadRecent(5).Count);
        Assert.Empty(log.ReadRecent(0));
    }

    private sealed class FullDisk : IAuditLog
    {
        public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null) =>
            throw new IOException("There is not enough space on the disk.");

        public IReadOnlyList<AuditEntry> ReadRecent(int max) => throw new IOException("busy");
    }

    [Fact]
    public void A_line_torn_by_a_power_cut_never_swallows_the_next_entry()
    {
        var log = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero)));
        log.Write("app", "e1", "ok");
        File.AppendAllText(log.CurrentFile, "{\"timestampUtc\":\"2026-12-22T00:0");
        log.Write("cleaner", "operation.start", "ok", "PLAN1");
        log.Write("app", "e3", "ok");
        var recent = log.ReadRecent(10);
        Assert.Equal(["e3", "operation.start", "e1"], recent.Select(e => e.Event).ToArray());
    }

    [Fact]
    public void A_log_file_held_by_another_program_never_stops_the_start()
    {
        var log = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero)));
        log.Write("app", "start", "ok");
        using var hold = new FileStream(log.CurrentFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var again = new SafeAuditLog(new AuditLog(_dir, new FakeTime(new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero))));
        again.Write("app", "start", "ok");
        Assert.True(again.Unavailable);
    }

    [Fact]
    public void A_full_disk_never_turns_a_log_line_into_a_crash_but_is_reported()
    {
        var log = new SafeAuditLog(new FullDisk());
        log.Write("app", "tray", "ok"); // a page or start-up writing a line
        Assert.True(log.Unavailable);
        Assert.False(log.TryWrite("cleaner", "operation.start", "ok"));
        Assert.Empty(log.ReadRecent(10));
    }

    [Fact]
    public void Audit_keeps_twelve_months_and_touches_nothing_else()
    {
        Directory.CreateDirectory(_dir);
        // 14 months of files: the 12 newest stay, the two oldest go; files that are not this log's stay.
        var months = Enumerable.Range(0, 14).Select(i => new DateTime(2025, 11, 1).AddMonths(i).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)).ToList();
        foreach (var m in months)
        {
            File.WriteAllText(Path.Combine(_dir, $"audit-{m}.jsonl"), string.Empty);
        }

        File.WriteAllText(Path.Combine(_dir, "audit-2020-01.jsonl.bak"), "keep");
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "keep");
        _ = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero)));
        var left = Directory.GetFiles(_dir).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["audit-2020-01.jsonl.bak", .. months.Skip(2).Select(m => $"audit-{m}.jsonl"), "notes.txt"], left);
    }

    [Fact]
    public void A_clock_set_far_ahead_never_deletes_the_real_months()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "audit-2026-12.jsonl"), string.Empty);
        var ahead = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2028, 1, 5, 0, 0, 0, TimeSpan.Zero)));
        ahead.Write("cleaning", "x", "ok");
        _ = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2028, 1, 6, 0, 0, 0, TimeSpan.Zero)));
        Assert.True(File.Exists(Path.Combine(_dir, "audit-2026-12.jsonl")));
    }

    [Fact]
    public void A_start_with_the_clock_set_ahead_never_pushes_a_real_month_out()
    {
        Directory.CreateDirectory(_dir);
        var months = Enumerable.Range(0, 12).Select(i => new DateTime(2026, 1, 1).AddMonths(i).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)).ToList();
        foreach (var m in months)
        {
            File.WriteAllText(Path.Combine(_dir, $"audit-{m}.jsonl"), string.Empty);
        }

        new AuditLog(_dir, new FakeTime(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero))).Write("x", "ahead", "ok");
        _ = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero))); // clock right again
        Assert.All(months, m => Assert.True(File.Exists(Path.Combine(_dir, $"audit-{m}.jsonl")), m));
    }

    [Fact]
    public void History_stays_readable_on_the_first_of_the_month()
    {
        var time = new FakeTime(new DateTimeOffset(2026, 12, 31, 23, 58, 0, TimeSpan.Zero));
        var log = new AuditLog(_dir, time);
        log.Write("cleaning", "a", "ok");
        log.Write("cleaning", "b", "ok");
        log.Write("cleaning", "c", "ok");
        var next = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2027, 1, 1, 0, 1, 0, TimeSpan.Zero)));
        Assert.Equal(3, next.ReadRecent(10).Count);
        next.Write("cleaning", "d", "ok");
        Assert.Equal(["d", "c", "b", "a"], next.ReadRecent(10).Select(e => e.Event));
    }

    [Fact]
    public void A_clock_set_back_keeps_writing_into_the_newest_month()
    {
        var log = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero)));
        log.Write("cleaning", "a", "ok");
        var back = new AuditLog(_dir, new FakeTime(new DateTimeOffset(2025, 3, 1, 0, 0, 0, TimeSpan.Zero)));
        back.Write("cleaning", "b", "ok");
        Assert.False(File.Exists(Path.Combine(_dir, "audit-2025-03.jsonl")));
        Assert.Equal(["b", "a"], back.ReadRecent(10).Select(e => e.Event));
    }

    [Fact]
    public void Audit_chain_verifies_and_detects_tampering()
    {
        var time = new FakeTime(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var log = new AuditLog(_dir, time);
        log.Write("cleaner", "action", "ok", "p1", @"C:\x");
        log.Write("cleaner", "action", "ok", "p1", @"C:\y");
        log.Write("cleaner", "end", "ok", "p1");
        Assert.Equal(-1, AuditLog.Verify(log.CurrentFile));
        Assert.Equal(3, log.ReadRecent(10).Count);

        // Chain continues across instances.
        var log2 = new AuditLog(_dir, time);
        log2.Write("x", "y", "z");
        Assert.Equal(-1, AuditLog.Verify(log.CurrentFile));

        var lines = File.ReadAllLines(log.CurrentFile);
        lines[1] = lines[1].Replace(@"C:\\y", @"C:\\z", StringComparison.Ordinal);
        File.WriteAllLines(log.CurrentFile, lines);
        Assert.Equal(1, AuditLog.Verify(log.CurrentFile));
    }
}

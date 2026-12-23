using VoltMachyne.Titan.Core.Demo;
using VoltMachyne.Titan.Core.Utilities;
using System.Text;
using VoltMachyne.Titan.Core.Backup;
using VoltMachyne.Titan.Core.Duplicates;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Resources;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Storage;
using VoltMachyne.Titan.Testing;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "titan-backup-" + Guid.NewGuid().ToString("N"));

    public BackupTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "sub"));
        File.WriteAllText(Path.Combine(_root, "src", "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(_root, "src", "sub", "è b.txt"), "beta ünicode");
        File.WriteAllBytes(Path.Combine(_root, "src", "big.bin"), new byte[300_000]);
    }

    private string Src => Path.Combine(_root, "src");

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task Backup_verify_restore_roundtrip()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var dst = Path.Combine(_root, "bk");
        var r = await engine.CreateAsync(Src, dst, null, CancellationToken.None);
        Assert.True(r.Success, r.Code);
        Assert.Equal(3, r.FilesCopied);
        Assert.True((await engine.VerifyAsync(dst, CancellationToken.None)).Success);

        var target = Path.Combine(_root, "restored");
        var rr = await engine.RestoreAsync(dst, target, null, CancellationToken.None);
        Assert.True(rr.Success, rr.Code);
        Assert.Equal("beta ünicode", File.ReadAllText(Path.Combine(target, "sub", "è b.txt")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Src, "big.bin")), File.ReadAllBytes(Path.Combine(target, "big.bin")));
    }

    [Fact]
    public async Task A_restore_onto_a_drive_too_small_is_refused_before_writing_anything()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var dst = Path.Combine(_root, "bk");
        Assert.True((await engine.CreateAsync(Src, dst, null, CancellationToken.None)).Success);
        var target = Path.Combine(_root, "restored");
        var rr = await new BackupEngine(new SmallDiskIo(new LocalBackupIo(), 1000)).RestoreAsync(dst, target, null, CancellationToken.None);
        Assert.Equal("backup.not-enough-space", rr.Code);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public async Task A_disk_filling_up_during_a_restore_never_says_the_space_was_freed()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var dst = Path.Combine(_root, "bk");
        Assert.True((await engine.CreateAsync(Src, dst, null, CancellationToken.None)).Success);
        var rr = await new BackupEngine(new FullDiskIo(10)).RestoreAsync(dst, Path.Combine(_root, "restored"), null, CancellationToken.None);
        Assert.Equal("backup.restore-disk-full", rr.Code);
    }

    private sealed class SmallDiskIo(IBackupIo inner, long free) : IBackupIo
    {
        public IEnumerable<(string Relative, long Size, DateTime LastWriteUtc, bool IsLink)> EnumerateFiles(string root, CancellationToken cancellationToken) => inner.EnumerateFiles(root, cancellationToken);

        public Stream OpenRead(string path) => inner.OpenRead(path);

        public Stream CreateNew(string path) => inner.CreateNew(path);

        public bool FileExists(string path) => inner.FileExists(path);

        public bool DirectoryExistsAndNotEmpty(string path) => inner.DirectoryExistsAndNotEmpty(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public void DeleteOwnPartialFile(string path) => inner.DeleteOwnPartialFile(path);

        public long? FreeBytes(string path) => free;
    }

    [Fact]
    public async Task A_missing_source_is_a_clear_answer_never_an_exception()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var r = await engine.CreateAsync(Path.Combine(_root, "nope"), Path.Combine(_root, "bk"), null, CancellationToken.None);
        Assert.Equal("backup.source-missing", r.Code);
        Assert.False(Directory.Exists(Path.Combine(_root, "bk")));
    }

    [Fact]
    public async Task A_manifest_listing_the_same_file_twice_is_refused_before_anything_is_written()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var dst = Path.Combine(_root, "bk");
        Assert.True((await engine.CreateAsync(Src, dst, null, CancellationToken.None)).Success);
        var mf = Path.Combine(dst, BackupManifest.FileName);
        var m = BackupEngine.ReadManifest(dst)!;
        var dup = m with { Files = [.. m.Files, m.Files[0] with { RelativePath = m.Files[0].RelativePath.ToUpperInvariant() }] };
        File.WriteAllText(mf, System.Text.Json.JsonSerializer.Serialize(dup, VoltMachyne.Titan.Core.Storage.AtomicFile.JsonOptions));
        Assert.Null(BackupEngine.ReadManifest(dst));
        var target = Path.Combine(_root, "restored");
        var rr = await engine.RestoreAsync(dst, target, null, CancellationToken.None);
        Assert.False(rr.Success);
        Assert.False(Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any());
    }

    [Fact]
    public async Task A_restore_that_meets_a_file_it_cannot_write_stops_without_overwriting_and_without_throwing()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var dst = Path.Combine(_root, "bk");
        Assert.True((await engine.CreateAsync(Src, dst, null, CancellationToken.None)).Success);
        var target = Path.Combine(_root, "restored");
        Directory.CreateDirectory(target);
        // The target is empty at the check; a folder named like the second file appears where the file must go.
        var m = BackupEngine.ReadManifest(dst)!;
        var blocker = Path.Combine(target, m.Files[^1].RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var io = new BlockingIo(new LocalBackupIo(), () => Directory.CreateDirectory(blocker));
        var rr = await new BackupEngine(io).RestoreAsync(dst, target, null, CancellationToken.None);
        Assert.Equal("backup.restore-failed", rr.Code);
        Assert.True(Directory.Exists(blocker)); // untouched
    }

    [Fact]
    public async Task A_backup_file_that_cannot_be_read_is_reported_never_thrown()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var dst = Path.Combine(_root, "bk");
        Assert.True((await engine.CreateAsync(Src, dst, null, CancellationToken.None)).Success);
        var m = BackupEngine.ReadManifest(dst)!;
        var held = Path.Combine(dst, "data", m.Files[0].RelativePath.Replace('/', Path.DirectorySeparatorChar));
        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var v = await engine.VerifyAsync(dst, CancellationToken.None);
            Assert.False(v.Success);
            Assert.Contains(m.Files[0].RelativePath, v.Missing);
            Assert.Equal("backup.verify-failed", (await engine.RestoreAsync(dst, Path.Combine(_root, "r"), null, CancellationToken.None)).Code);
        }

        using (new FileStream(Path.Combine(dst, BackupManifest.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Null(BackupEngine.ReadManifest(dst));
        }
    }

    [Fact]
    public async Task A_restored_file_that_does_not_match_or_is_cut_off_is_never_left_under_its_name()
    {
        var dst = Path.Combine(_root, "bk");
        Assert.True((await new BackupEngine(new LocalBackupIo()).CreateAsync(Src, dst, null, CancellationToken.None)).Success);

        // The backup drive gives other bytes on the second read (verification read first, copy second).
        var target = Path.Combine(_root, "restored");
        var r = await new BackupEngine(new ChangingIo(new LocalBackupIo(), "a.txt")).RestoreAsync(dst, target, null, CancellationToken.None);
        Assert.Equal("backup.restore-hash-mismatch", r.Code);
        Assert.False(File.Exists(Path.Combine(target, "a.txt")));

        // TITAN closing in the middle of a copy: the file being written goes, nothing cut off stays.
        using var cts = new CancellationTokenSource();
        var target2 = Path.Combine(_root, "restored2");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new BackupEngine(new BlockingIo(new LocalBackupIo(), cts.Cancel)).RestoreAsync(dst, target2, null, cts.Token));
        Assert.Empty(Directory.Exists(target2) ? Directory.GetFiles(target2, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task A_backup_stopped_while_copying_into_a_new_subfolder_leaves_no_folder_behind()
    {
        using var cts = new CancellationTokenSource();
        var dst = Path.Combine(_root, "bk");
        var io = new BlockingIo(new LocalBackupIo(), () => { }) { BeforeCreate = p => { if (p.Contains("sub", StringComparison.Ordinal)) { cts.Cancel(); throw new OperationCanceledException(cts.Token); } } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BackupEngine(io).CreateAsync(Src, dst, null, cts.Token));
        Assert.Empty(Directory.Exists(dst) ? Directory.GetFileSystemEntries(dst, "*", SearchOption.AllDirectories) : []);
        Assert.True((await new BackupEngine(new LocalBackupIo()).CreateAsync(Src, dst, null, CancellationToken.None)).Success); // same folder again
    }

    [Fact]
    public async Task A_stopped_backup_leaves_the_destination_empty_so_it_can_be_made_again()
    {
        using var cts = new CancellationTokenSource();
        var dst = Path.Combine(_root, "bk");
        var calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new BackupEngine(new BlockingIo(new LocalBackupIo(), () => { }) { OnEachCreate = () => { if (++calls == 2) { cts.Cancel(); } } }).CreateAsync(Src, dst, null, cts.Token));
        Assert.Empty(Directory.Exists(dst) ? Directory.GetFileSystemEntries(dst, "*", SearchOption.AllDirectories) : []);
        Assert.True((await new BackupEngine(new LocalBackupIo()).CreateAsync(Src, dst, null, CancellationToken.None)).Success); // same folder again
    }

    [Fact]
    public async Task A_file_another_program_puts_in_the_restore_folder_meanwhile_is_never_deleted()
    {
        var dst = Path.Combine(_root, "bk");
        Assert.True((await new BackupEngine(new LocalBackupIo()).CreateAsync(Src, dst, null, CancellationToken.None)).Success);
        var target = Path.Combine(_root, "restored");
        var theirs = Path.Combine(target, "a.txt");
        var io = new BlockingIo(new LocalBackupIo(), () => { }) { BeforeCreate = p => { if (Path.GetFileName(p) == "a.txt") { File.WriteAllText(theirs, "theirs"); } } };
        var r = await new BackupEngine(io).RestoreAsync(dst, target, null, CancellationToken.None);
        Assert.False(r.Success);
        Assert.Equal("theirs", File.ReadAllText(theirs));
    }

    private sealed class ChangingIo(IBackupIo inner, string name) : IBackupIo
    {
        private int _reads;

        public IEnumerable<(string Relative, long Size, DateTime LastWriteUtc, bool IsLink)> EnumerateFiles(string root, CancellationToken cancellationToken) => inner.EnumerateFiles(root, cancellationToken);

        public Stream OpenRead(string path) =>
            Path.GetFileName(path) == name && ++_reads == 2 ? new MemoryStream("CHANGED"u8.ToArray()) : inner.OpenRead(path);

        public Stream CreateNew(string path) => inner.CreateNew(path);

        public bool FileExists(string path) => inner.FileExists(path);

        public bool DirectoryExistsAndNotEmpty(string path) => inner.DirectoryExistsAndNotEmpty(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public void DeleteOwnPartialFile(string path) => inner.DeleteOwnPartialFile(path);

        public void DeleteOwnEmptyDirectory(string path) => inner.DeleteOwnEmptyDirectory(path);

        public long? FreeBytes(string path) => inner.FreeBytes(path);

        public bool IsReparsePoint(string path) => inner.IsReparsePoint(path);
    }

    private sealed class BlockingIo(IBackupIo inner, Action onFirstCopy) : IBackupIo
    {
        private bool _done;

        public IEnumerable<(string Relative, long Size, DateTime LastWriteUtc, bool IsLink)> EnumerateFiles(string root, CancellationToken cancellationToken) => inner.EnumerateFiles(root, cancellationToken);

        public Stream OpenRead(string path) => inner.OpenRead(path);

        public Action? OnEachCreate { get; init; }

        public Action<string>? BeforeCreate { get; init; }

        public Stream CreateNew(string path)
        {
            if (!_done)
            {
                _done = true;
                onFirstCopy();
            }

            BeforeCreate?.Invoke(path);
            var stream = inner.CreateNew(path);
            OnEachCreate?.Invoke();
            return stream;
        }

        public bool FileExists(string path) => inner.FileExists(path);

        public bool DirectoryExistsAndNotEmpty(string path) => inner.DirectoryExistsAndNotEmpty(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public void DeleteOwnPartialFile(string path) => inner.DeleteOwnPartialFile(path);

        public void DeleteOwnEmptyDirectory(string path) => inner.DeleteOwnEmptyDirectory(path);

        public long? FreeBytes(string path) => inner.FreeBytes(path);

        public bool IsReparsePoint(string path) => inner.IsReparsePoint(path);
    }

    [Fact]
    public async Task Corruption_is_detected_and_blocks_restore()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var dst = Path.Combine(_root, "bk");
        await engine.CreateAsync(Src, dst, null, CancellationToken.None);
        File.WriteAllText(Path.Combine(dst, "data", "a.txt"), "tampered");
        var v = await engine.VerifyAsync(dst, CancellationToken.None);
        Assert.False(v.Success);
        Assert.Contains("a.txt", v.Corrupted);
        Assert.Equal("backup.verify-failed", (await engine.RestoreAsync(dst, Path.Combine(_root, "r"), null, CancellationToken.None)).Code);
    }

    [Fact]
    public async Task Never_writes_into_a_non_empty_folder_or_inside_the_source()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var dst = Path.Combine(_root, "full");
        Directory.CreateDirectory(dst);
        File.WriteAllText(Path.Combine(dst, "keep.txt"), "mine");
        Assert.Equal("backup.destination-not-empty", (await engine.CreateAsync(Src, dst, null, CancellationToken.None)).Code);
        Assert.Equal("backup.destination-inside-source", (await engine.CreateAsync(Src, Path.Combine(Src, "inner"), null, CancellationToken.None)).Code);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(dst, "keep.txt")));

        var bk = Path.Combine(_root, "bk");
        await engine.CreateAsync(Src, bk, null, CancellationToken.None);
        Assert.Equal("backup.restore-target-not-empty", (await engine.RestoreAsync(bk, dst, null, CancellationToken.None)).Code);
    }

    [Fact]
    public async Task Disk_full_aborts_and_removes_only_the_partial_file()
    {
        var io = new FullDiskIo(failAfterBytes: 100_000);
        var engine = new BackupEngine(io);
        var dst = Path.Combine(_root, "bk");
        var r = await engine.CreateAsync(Src, dst, null, CancellationToken.None);
        Assert.False(r.Success);
        Assert.Equal("backup.disk-full", r.Code);
        Assert.False(File.Exists(Path.Combine(dst, "data", "big.bin")));
        Assert.True(File.Exists(Path.Combine(Src, "big.bin")));
        Assert.Empty(Directory.Exists(dst) ? Directory.GetFiles(dst, "*", SearchOption.AllDirectories) : []); // no half backup holding the space
    }

    [Fact]
    public async Task A_backup_stopped_during_its_final_check_is_removed_and_a_chosen_empty_folder_stays()
    {
        var dst = Path.Combine(_root, "bk");
        Directory.CreateDirectory(dst); // the user picked an existing empty folder
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(v => { if (v >= 1) { cts.Cancel(); } }); // all copied: the final check is next
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BackupEngine(new LocalBackupIo()).CreateAsync(Src, dst, progress, cts.Token));
        Assert.True(Directory.Exists(dst));
        Assert.Empty(Directory.GetFileSystemEntries(dst));
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public async Task Manifest_with_traversal_is_refused_on_restore()
    {
        var engine = new BackupEngine(new LocalBackupIo());
        var bk = Path.Combine(_root, "bk");
        await engine.CreateAsync(Src, bk, null, CancellationToken.None);
        var m = BackupEngine.ReadManifest(bk)!;
        var evil = m with { Files = [m.Files[0] with { RelativePath = "../escape.txt" }] };
        Directory.CreateDirectory(Path.Combine(_root, "escape-src"));
        File.Copy(Path.Combine(bk, "data", m.Files[0].RelativePath), Path.Combine(bk, "escape.txt"));
        AtomicFile.WriteJson(Path.Combine(bk, BackupManifest.FileName), evil);
        var target = Path.Combine(_root, "t");
        var r = await engine.RestoreAsync(bk, target, null, CancellationToken.None);
        Assert.False(r.Success);
        Assert.False(File.Exists(Path.Combine(_root, "escape.txt")));
    }

    [Fact]
    public async Task Links_inside_source_are_not_followed()
    {
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "s");
        Directory.CreateSymbolicLink(Path.Combine(Src, "link"), outside);
        var engine = new BackupEngine(new LocalBackupIo());
        var r = await engine.CreateAsync(Src, Path.Combine(_root, "bk"), null, CancellationToken.None);
        Assert.True(r.Success);
        Assert.Contains("link", r.Manifest!.Skipped);
        Assert.DoesNotContain(r.Manifest.Files, f => f.RelativePath.Contains("secret", StringComparison.Ordinal));
    }

    private sealed class FullDiskIo(long failAfterBytes) : IBackupIo
    {
        private readonly LocalBackupIo _inner = new();

        public IEnumerable<(string Relative, long Size, DateTime LastWriteUtc, bool IsLink)> EnumerateFiles(string root, CancellationToken cancellationToken) => _inner.EnumerateFiles(root, cancellationToken);

        public Stream OpenRead(string path) => _inner.OpenRead(path);

        public Stream CreateNew(string path) => new LimitedStream(_inner.CreateNew(path), failAfterBytes);

        public bool FileExists(string path) => _inner.FileExists(path);

        public bool DirectoryExistsAndNotEmpty(string path) => _inner.DirectoryExistsAndNotEmpty(path);

        public void CreateDirectory(string path) => _inner.CreateDirectory(path);

        public void DeleteOwnPartialFile(string path) => _inner.DeleteOwnPartialFile(path);

        public long? FreeBytes(string path) => null;
    }

    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        private long _written;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _written;

        public override long Position { get => _written; set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (_written + count > limit)
            {
                throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
            }

            inner.Write(buffer, offset, count);
            _written += count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.ToArray(), 0, buffer.Length);
            return ValueTask.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

public class DuplicateAndStorageTests
{
    private const string Music = @"C:\Users\mario\Music";
    private readonly InMemoryFileSystem _fs = new();
    private readonly ResourceGovernor _gov = new(new NoActivityMonitor(), ResourceProfile.Performance);

    private void Put(string path, string content, int links = 1, bool placeholder = false, bool reparse = false)
    {
        _fs.AddFile(path, content.Length, links: links, placeholder: placeholder, reparse: reparse);
        _fs.SetContent(path, Encoding.UTF8.GetBytes(content));
    }

    [Fact]
    public async Task Finds_true_duplicates_and_skips_hardlinks_placeholders_and_links()
    {
        var big = new string('x', 70_000);
        Put(Music + @"\a.mp3", big);
        Put(Music + @"\copy\a.mp3", big);
        Put(Music + @"\copy\a (2).mp3", big);
        Put(Music + @"\same-size-different.mp3", new string('y', 70_000));
        Put(Music + @"\prefix-same.mp3", new string('x', 69_999) + "z");
        Put(Music + @"\hard.mp3", big, links: 2);
        Put(Music + @"\cloud.mp3", big, placeholder: true);
        Put(Music + @"\link.mp3", big, reparse: true);

        var f = new DuplicateFinder(_fs, new ProtectionPolicy(TestLocations.Default()), _gov);
        var r = await f.ScanAsync(Music, 1024, verifyBytes: true, null, CancellationToken.None);
        var g = Assert.Single(r.Groups);
        Assert.Equal(3, g.Files.Count);
        Assert.True(g.ByteVerified);
        Assert.Equal(140_000, g.ReclaimableBytes);
        Assert.Equal(1, r.Skipped[ReasonCodes.HardLink]);
        Assert.Equal(1, r.Skipped[ReasonCodes.CloudPlaceholder]);
        Assert.Equal(1, r.Skipped[ReasonCodes.ReparsePoint]);
        Assert.Empty(_fs.Mutations);
    }

    [Fact]
    public async Task Audio_scanned_below_a_project_file_one_folder_up_is_never_offered_as_a_duplicate()
    {
        Put(Music + @"\Brano\Brano.RPP", "project");
        Put(Music + @"\Brano\Audio\voce.wav", "same-content-1234");
        Put(Music + @"\Brano\Audio\voce (2).wav", "same-content-1234");
        var policy = new ProtectionPolicy(TestLocations.Default()) { ProjectProbe = _fs };
        var r = await new DuplicateFinder(_fs, policy, _gov).ScanAsync(Music + @"\Brano\Audio", 1, false, null, CancellationToken.None);
        Assert.Empty(r.Groups);
        Assert.Equal(2, r.Skipped[ReasonCodes.StudioProject]);
    }

    [Fact]
    public void On_a_slow_drive_the_project_folder_check_still_reads_each_folder_once()
    {
        Put(Music + @"\A\B\C\D\x.wav", "a"); // deep path: the walk takes longer than the cache lifetime
        long ticks = 0;
        var listings = 0;
        _fs.OnEnumerate = _ => { listings++; ticks += 2000; }; // 2 s per folder listing
        var policy = new ProtectionPolicy(TestLocations.Default()) { ProjectProbe = _fs, Ticks = () => ticks };
        Assert.False(policy.InFolderOfAProject(Music + @"\A\B\C\D\x.wav"));
        var first = listings;
        Assert.False(policy.InFolderOfAProject(Music + @"\A\B\C\D\x.wav"));
        Assert.Equal(first, listings);
    }

    [Fact]
    public void A_slow_walk_never_overwrites_a_newer_reading_that_found_a_project()
    {
        Put(Music + @"\A\B\x.wav", "a");
        Put(Music + @"\A\B\y.wav", "a");
        long ticks = 0;
        ProtectionPolicy? policy = null;
        var inner = false;
        _fs.OnEnumerate = d =>
        {
            ticks += 1000;
            if (!inner && d.EndsWith(@"\Music", StringComparison.OrdinalIgnoreCase))
            {
                inner = true; // another thread, later: a project was saved into B meanwhile
                ticks += 6000;
                Put(Music + @"\A\B\song.RPP", "p");
                Assert.True(policy!.InFolderOfAProject(Music + @"\A\B\y.wav"));
            }
        };
        policy = new ProtectionPolicy(TestLocations.Default()) { ProjectProbe = _fs, Ticks = () => ticks };
        Assert.False(policy.InFolderOfAProject(Music + @"\A\B\x.wav")); // the slow walk began before the project
        Assert.True(policy.InFolderOfAProject(Music + @"\A\B\y.wav"));
    }

    [Fact]
    public void The_rename_preview_marks_audio_of_a_project_folder_as_kept_as_the_plan_does()
    {
        Put(Music + @"\Brano\Brano.RPP", "project");
        Put(Music + @"\Brano\voce.wav", "a");
        Put(Music + @"\Other\foto.jpg", "b");
        var policy = new ProtectionPolicy(TestLocations.Default()) { ProjectProbe = _fs };
        var p = BatchRename.Preview(Music + @"\Brano", ["Brano.RPP", "voce.wav"], new RenameRule(Prefix: "x_"), inProjectFolder: policy.InFolderOfAProject);
        Assert.All(p, i => Assert.Equal(BatchRename.ProtectedFile, i.ProblemCode));
        Assert.False(policy.InFolderOfAProject(Music + @"\Other\foto.jpg"));
    }

    [Fact]
    public async Task Plan_always_keeps_one_copy()
    {
        Put(Music + @"\a.mp3", "same-content-1234");
        Put(Music + @"\b.mp3", "same-content-1234");
        var f = new DuplicateFinder(_fs, new ProtectionPolicy(TestLocations.Default()), _gov);
        var g = (await f.ScanAsync(Music, 1, false, null, CancellationToken.None)).Groups.Single();
        var plan = DuplicateFinder.CreatePlan(Music, [(g, Music + @"\a.mp3")], DateTimeOffset.UtcNow);
        var a = Assert.Single(plan.Actions);
        Assert.Equal(Music + @"\b.mp3", a.Target);
        Assert.Equal(Music + @"\a.mp3", a.Param("keepPath"));
        Assert.Equal(ActionKind.RecycleFile, a.Kind);
        Assert.Throws<InvalidOperationException>(() => DuplicateFinder.CreatePlan(Music, [(g, @"C:\other.mp3")], DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Storage_analyzer_sums_by_folder_and_category_without_following_links()
    {
        Put(Music + @"\a.mp3", "12345");
        Put(Music + @"\sub\b.mp3", "123");
        Put(Music + @"\doc.pdf", "1");
        _fs.AddDirectory(Music + @"\junction", reparse: true);
        _fs.AddFile(Music + @"\junction\huge.bin", 1_000_000);
        var r = await new StorageAnalyzer(_fs, _gov).AnalyzeAsync(Music, 2, null, CancellationToken.None);
        Assert.Equal(9, r.TotalBytes);
        Assert.Equal(3, r.TotalFiles);
        Assert.Equal(1, r.SkippedReparsePoints);
        Assert.Equal(8, r.Categories.Single(c => c.Category == "audio").Bytes);
        Assert.Equal(2, r.LargestFiles.Count);
        Assert.Equal(Music + @"\a.mp3", r.LargestFiles[0].Path);
        Assert.Contains(r.Children, c => c.Path == Music + @"\sub" && c.Bytes == 3);
    }

    [Fact]
    public async Task Storage_analyzer_counts_a_hard_linked_file_once_and_cloud_only_files_apart()
    {
        _fs.AddFile(Music + @"\big.wav", 1_000_000);
        _fs.AddHardLink(Music + @"\big.wav", Music + @"\copy\big-link.wav"); // the same file under a second name
        _fs.AddFile(Music + @"\cloud.wav", 5_000_000, placeholder: true);     // online-only: no space on this disk
        var r = await new StorageAnalyzer(_fs, _gov).AnalyzeAsync(Music, 5, null, CancellationToken.None);
        Assert.Equal(1_000_000, r.TotalBytes);
        Assert.Equal(1, r.TotalFiles);
        Assert.Equal((5_000_000L, 1), (r.CloudBytes, r.CloudFiles));
        Assert.DoesNotContain(r.LargestFiles, f => f.Path.EndsWith("cloud.wav", StringComparison.Ordinal));
        Assert.Single(r.LargestFiles);
    }
}

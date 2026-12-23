using VoltMachyne.Titan.Core.Backup;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class BackupManifestTamperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "titan-tamper-" + Guid.NewGuid().ToString("N"));

    public BackupManifestTamperTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "a.txt"), "alpha");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task A_refused_restore_leaves_no_folder_behind()
    {
        var bk = Path.Combine(_root, "bk");
        Directory.CreateDirectory(bk);
        File.WriteAllText(Path.Combine(bk, BackupManifest.FileName), "{\"schemaVersion\":1,\"app\":\"x\",\"createdUtc\":\"2020-01-01T00:00:00Z\",\"sourceFolder\":\"x\",\"files\":[{\"relativePath\":\"../evil\",\"size\":1,\"sha256\":\"00\",\"lastWriteUtc\":\"2020-01-01T00:00:00Z\"}],\"skipped\":[]}");
        var t = Path.Combine(_root, "newtarget", "deep");
        var r = await new BackupEngine(new LocalBackupIo()).RestoreAsync(bk, t, null, CancellationToken.None);
        Assert.Equal("backup.manifest-traversal", r.Code);
        Assert.False(Directory.Exists(Path.Combine(_root, "newtarget")));
    }

    [Fact]
    public async Task A_manifest_with_a_negative_size_is_refused()
    {
        var dst = Path.Combine(_root, "bk");
        Assert.True((await new BackupEngine(new LocalBackupIo()).CreateAsync(Path.Combine(_root, "src"), dst, null, CancellationToken.None)).Success);
        var mf = Path.Combine(dst, BackupManifest.FileName);
        var text = File.ReadAllText(mf);
        Assert.Contains("\"size\": 5", text, StringComparison.Ordinal);
        File.WriteAllText(mf, text.Replace("\"size\": 5", "\"size\": -9000000000", StringComparison.Ordinal));
        var r = await new BackupEngine(new LocalBackupIo()).RestoreAsync(dst, Path.Combine(_root, "r6"), null, CancellationToken.None);
        Assert.False(r.Success);
        Assert.True(r.BytesCopied >= 0);
        Assert.False(Directory.Exists(Path.Combine(_root, "r6")));
    }
}

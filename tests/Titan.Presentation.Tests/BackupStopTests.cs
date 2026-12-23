using VoltMachyne.Titan.Core.Backup;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Presentation.Demo;
using VoltMachyne.Titan.Presentation.Localization;
using VoltMachyne.Titan.Presentation.Services;
using VoltMachyne.Titan.Presentation.ViewModels;
using Xunit;

namespace VoltMachyne.Titan.Presentation.Tests;

public sealed class BackupStopTests
{
    /// <summary>A disk that never answers: each read waits until it is stopped.</summary>
    private sealed class HungDisk(IBackupIo inner) : IBackupIo
    {
        public readonly TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IEnumerable<(string Relative, long Size, DateTime LastWriteUtc, bool IsLink)> EnumerateFiles(string root, CancellationToken cancellationToken) => inner.EnumerateFiles(root, cancellationToken);
        public Stream OpenRead(string path) => new Hung(this);
        public Stream CreateNew(string path) => inner.CreateNew(path);
        public bool FileExists(string path) => inner.FileExists(path);
        public bool DirectoryExistsAndNotEmpty(string path) => inner.DirectoryExistsAndNotEmpty(path);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void DeleteOwnPartialFile(string path) => inner.DeleteOwnPartialFile(path);
        public long? FreeBytes(string path) => inner.FreeBytes(path);

        private sealed class Hung(HungDisk d) : MemoryStream
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                d.Reading.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }
    }

    [Fact]
    public Task A_check_of_a_disk_that_does_not_answer_can_be_stopped() => UiThread.RunAsync(async () =>
    {
        Loc.Instance.Language = "en";
        var root = Path.Combine(Path.GetTempPath(), "titan-hung-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            File.WriteAllText(Path.Combine(root, "src", "a.txt"), "alpha");
            var bk = Path.Combine(root, "bk");
            Assert.True((await new BackupEngine(new LocalBackupIo()).CreateAsync(Path.Combine(root, "src"), bk, null, CancellationToken.None)).Success);
            var s0 = DemoServices.Create(new ScriptedDialogService { Answer = true }, null, AppMode.Advanced);
            var hung = new HungDisk(new LocalBackupIo());
            var b = new BackupViewModel(s0 with { BackupIo = hung }) { BackupFolder = bk };
            var verify = b.VerifyAsync();
            await hung.Reading.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(b.IsBusy && b.CanCancel); // «Interrompi» is offered
            b.Cancel();
            await verify.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(b.IsBusy || b.CanCancel);
            Assert.Equal(Loc.T("op.cancelled"), b.Status);
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
        }
    });
}

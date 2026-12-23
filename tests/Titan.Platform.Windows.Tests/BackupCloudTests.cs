using VoltMachyne.Titan.Core.Backup;

namespace VoltMachyne.Titan.Platform.Windows.Tests;

public sealed class BackupCloudTests
{
    [Fact]
    public void An_online_only_cloud_file_is_listed_as_skipped_and_never_read()
    {
        var dir = Directory.CreateTempSubdirectory("titan-backup-cloud-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "here.txt"), "on this disk");
            var cloud = Path.Combine(dir, "cloud.txt");
            File.WriteAllText(cloud, "pretend this is only in the cloud");
            File.SetAttributes(cloud, File.GetAttributes(cloud) | FileAttributes.Offline); // what OneDrive sets on online-only files
            var list = new LocalBackupIo().EnumerateFiles(dir, CancellationToken.None).ToList();
            Assert.Contains(list, f => f.Relative == "here.txt" && !f.IsLink && f.Size > 0);
            Assert.Contains(list, f => f.Relative == "cloud.txt" && f.IsLink && f.Size == 0);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(dir, true);
        }
    }
}

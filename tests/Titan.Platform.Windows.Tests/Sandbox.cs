using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Platform.Windows.Native;

namespace VoltMachyne.Titan.Platform.Windows.Tests;

/// <summary>
/// Real-disk sandbox: "Users\tester\..." holds the targets, "Outside" holds files that must never change.
/// <see cref="Dispose"/> asserts the Outside tree is byte-for-byte identical to when it was created.
/// </summary>
public sealed class Sandbox : IDisposable
{
    public Sandbox()
    {
        var baseDir = Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? Path.GetTempPath();
        Root = WindowsPath.Canonicalize(Win32Path.ToLongPath(Path.Combine(baseDir, "titan-it-" + Guid.NewGuid().ToString("N")[..8])).TrimEnd('\\')).CanonicalPath
            ?? throw new InvalidOperationException("Sandbox path not canonical");
        Profile = Root + @"\Users\tester";
        Temp = Profile + @"\AppData\Local\Temp";
        Outside = Root + @"\Outside";
        Directory.CreateDirectory(Temp);
        Directory.CreateDirectory(Outside);
        File.WriteAllText(Outside + @"\precious.txt", "do not touch");
        File.WriteAllBytes(Outside + @"\data.bin", RandomNumberGenerator.GetBytes(4096));
        Directory.CreateDirectory(Outside + @"\sub");
        File.WriteAllText(Outside + @"\sub\deep.txt", "deep");
        _outsideBefore = Snapshot(Outside);
    }

    private readonly string _outsideBefore;

    public string Root { get; }

    public string Profile { get; }

    public string Temp { get; }

    public string Outside { get; }

    public KnownLocations Locations => new()
    {
        WindowsDirectory = WindowsPath.Canonicalize(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).CanonicalPath!,
        UsersRoot = Root + @"\Users",
        CurrentUserProfile = Profile,
        LocalAppData = Profile + @"\AppData\Local",
        RoamingAppData = Profile + @"\AppData\Roaming",
        UserTemp = Temp,
        AppDataRoot = Profile + @"\AppData\Local\VoltMachyne\TitanEdition",
    };

    public string File1(string name, string content = "x", DateTime? lastWrite = null)
    {
        var p = Temp + "\\" + name;
        Directory.CreateDirectory(Path.GetDirectoryName(Win32Path.Extended(p))!);
        File.WriteAllText(Win32Path.Extended(p), content);
        File.SetLastWriteTimeUtc(Win32Path.Extended(p), lastWrite ?? DateTime.UtcNow.AddDays(-7));
        return p;
    }

    public static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    public string OutsideSnapshot() => Snapshot(Outside);

    public void Dispose()
    {
        var after = Snapshot(Outside);
        try
        {
            // Remove junctions/symlinks first so cleanup never follows them.
            foreach (var d in Directory.EnumerateFileSystemEntries(Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }).ToList())
            {
                var a = File.GetAttributes(d);
                if ((a & FileAttributes.ReparsePoint) != 0)
                {
                    if ((a & FileAttributes.Directory) != 0)
                    {
                        Directory.Delete(d);
                    }
                    else
                    {
                        File.Delete(d);
                    }
                }
            }

            Directory.Delete(Win32Path.Extended(Root), recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        Assert.Equal(_outsideBefore, after);
    }

    private static string Snapshot(string dir)
    {
        var sb = new StringBuilder();
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            sb.Append(f).Append('|').Append(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).Append('|').Append(File.GetLastWriteTimeUtc(f).Ticks).Append('\n');
        }

        return sb.ToString();
    }
}

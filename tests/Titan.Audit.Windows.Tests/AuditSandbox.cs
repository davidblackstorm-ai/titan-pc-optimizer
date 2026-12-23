using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using VoltMachyne.Titan.Core.Audit;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Platform.Windows.FileSystem;
using Xunit.Abstractions;

namespace Titan.Audit.Windows.Tests;

internal sealed class OpenGate : IModificationGate
{
    public string CheckModificationsAllowed() => RefusalCodes.None;
}

internal sealed class NullAudit : IAuditLog
{
    public void Write(string module, string evt, string outcome, string? operationId = null, string? target = null, string? detail = null) { }

    public IReadOnlyList<AuditEntry> ReadRecent(int max) => [];
}

/// <summary>
/// Real-disk world on the runner: Root\Users\tester (profile), Root\Outside (must never change).
/// Everything is created under RUNNER_TEMP (or a given base folder) and removed afterwards without following links.
/// </summary>
public sealed class World : IDisposable
{
    public World(string? baseDir = null)
    {
        baseDir ??= Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? Path.GetTempPath();
        var raw = Path.Combine(baseDir, "ta-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(raw);
        Root = WindowsPath.Canonicalize(new DirectoryInfo(raw).FullName.TrimEnd('\\')).CanonicalPath ?? throw new InvalidOperationException("not canonical: " + raw);
        Profile = Root + @"\Users\tester";
        Local = Profile + @"\AppData\Local";
        Temp = Local + @"\Temp";
        AppData = Local + @"\VoltMachyne\TitanEdition";
        QRoot = AppData + @"\Quarantine";
        Outside = Root + @"\Outside";
        Directory.CreateDirectory(Temp);
        Directory.CreateDirectory(QRoot);
        Directory.CreateDirectory(Outside + @"\sub");
        File.WriteAllText(Outside + @"\precious.txt", "do not touch");
        File.WriteAllText(Outside + @"\x.tmp", "outside twin");
        File.WriteAllBytes(Outside + @"\sub\data.bin", RandomNumberGenerator.GetBytes(4096));
        File.SetLastWriteTimeUtc(Outside + @"\x.tmp", DateTime.UtcNow.AddDays(-30));
        Locations = new KnownLocations
        {
            WindowsDirectory = WindowsPath.Canonicalize(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).CanonicalPath!,
            UsersRoot = Root + @"\Users",
            CurrentUserProfile = Profile,
            LocalAppData = Local,
            RoamingAppData = Profile + @"\AppData\Roaming",
            UserTemp = Temp,
            AppDataRoot = AppData,
            ProgramFiles = [WindowsPath.Canonicalize(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)).CanonicalPath!],
        };
        Policy = new ProtectionPolicy(Locations);
        Store = new QuarantineStore(QRoot, new JsonQuarantineIndex(AppData + @"\quarantine-index.json"));
        OutsideBefore = Snapshot(Outside);
    }

    public string Root { get; }
    public string Profile { get; }
    public string Local { get; }
    public string Temp { get; }
    public string AppData { get; }
    public string QRoot { get; }
    public string Outside { get; }
    public string OutsideBefore { get; private set; }
    public KnownLocations Locations { get; }
    public ProtectionPolicy Policy { get; }
    public QuarantineStore Store { get; }
    public WindowsSecureFileSystem Fs => _fs ??= new(AppData + @"\SafetyLinks");

    private WindowsSecureFileSystem? _fs;

    public static string X(string p) => @"\\?\" + p;

    public OperationExecutor Executor(IActionHandler? quarantineHandler = null, params IActionHandler[] extra) => new(
        new IActionHandler[]
        {
            quarantineHandler ?? new QuarantineFileHandler(Policy, Fs, Store), new QuarantineRestoreHandler(Policy, Fs, Store),
            new QuarantinePurgeHandler(Fs, Store), new RecycleFileHandler(Policy, Fs),
        }.Concat(extra),
        new OpenGate(),
        new NullAudit());

    public string Make(string path, string content, int ageDays = 7)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(X(path))!);
        File.WriteAllText(X(path), content, Encoding.UTF8);
        File.SetLastWriteTimeUtc(X(path), DateTime.UtcNow.AddDays(-ageDays));
        return path;
    }

    public PlannedAction Q(string id, string path)
    {
        var e = Fs.Probe(path);
        return new PlannedAction(id, ActionKind.QuarantineFile, path, e?.Identity, e?.Size ?? 0, RiskLevel.Low, "audit", true);
    }

    public OperationPlan Plan(params PlannedAction[] a) => new("cleaner", "audit", new OperationScope("cleaner", [Temp]), a, DateTimeOffset.UtcNow);

    public static Confirmation All(OperationPlan p) => Confirmation.For(p, p.Actions.Select(a => a.Id), RiskLevel.Medium, DateTimeOffset.UtcNow);

    public OperationReport Restore(OperationExecutor exec, QuarantineItem item)
    {
        var plan = new OperationPlan("quarantine", "restore", Store.Scope, [new PlannedAction("r", ActionKind.RestoreQuarantineItem, item.OriginalPath, null, item.Size, RiskLevel.Safe, "restore", true, new Dictionary<string, string> { ["itemId"] = item.Id })], DateTimeOffset.UtcNow);
        return exec.Execute(plan, All(plan));
    }

    public void RefreshOutsideBaseline() => OutsideBefore = Snapshot(Outside);

    public static void Cmd(string args, bool mustSucceed = true)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (mustSucceed)
        {
            Assert.True(p.ExitCode == 0, $"cmd /c {args} -> {p.ExitCode}: {o}");
        }
    }

    public static string Snapshot(string dir)
    {
        var sb = new StringBuilder();
        foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).OrderBy(x => x, StringComparer.Ordinal))
        {
            sb.Append(f).Append('|').Append(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).Append('|').Append(File.GetLastWriteTimeUtc(f).Ticks).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Names, sizes and timestamps of every file directly in C:\Windows and C:\Windows\System32\drivers\etc.</summary>
    public static string WindowsFingerprint()
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sb = new StringBuilder();
        foreach (var d in new[] { win, Path.Combine(win, @"System32\drivers\etc") })
        {
            foreach (var f in Directory.EnumerateFiles(d).OrderBy(x => x, StringComparer.Ordinal))
            {
                var i = new FileInfo(f);
                sb.Append(f).Append('|').Append(i.Length).Append('|').Append(i.LastWriteTimeUtc.Ticks).Append('\n');
            }
        }

        return sb.ToString();
    }

    public void Dispose()
    {
        var after = Snapshot(Outside);
        foreach (var d in Directory.EnumerateFileSystemEntries(X(Root), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).ToList())
        {
            try { File.SetAttributes(d, File.GetAttributes(d) & ~FileAttributes.ReadOnly); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // Remove links first (never follow them), then the tree.
        foreach (var d in Directory.EnumerateFileSystemEntries(X(Root), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, ReturnSpecialDirectories = false }).ToList())
        {
            foreach (var child in SafeChildren(d))
            {
                DeleteLink(child);
            }
        }

        foreach (var child in SafeChildren(X(Root)))
        {
            DeleteLink(child);
        }

        try { Directory.Delete(X(Root), recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        Assert.Equal(OutsideBefore, after);
    }

    private static IEnumerable<string> SafeChildren(string d)
    {
        try { return Directory.Exists(d) ? Directory.GetFileSystemEntries(d) : []; } catch (IOException) { return []; } catch (UnauthorizedAccessException) { return []; }
    }

    private static void DeleteLink(string p)
    {
        try
        {
            var a = File.GetAttributes(p);
            if ((a & FileAttributes.ReparsePoint) == 0)
            {
                return;
            }

            if ((a & FileAttributes.Directory) != 0) { Directory.Delete(p); } else { File.Delete(p); }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

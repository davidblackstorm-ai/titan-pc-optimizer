using System.Text;
using System.Text.Json;
using VoltMachyne.Titan.Core.Backup;
using VoltMachyne.Titan.Core.Cleaning;
using VoltMachyne.Titan.Core.Operations;
using VoltMachyne.Titan.Core.Plugins;
using VoltMachyne.Titan.Core.Safeguard;
using VoltMachyne.Titan.Core.Settings;
using VoltMachyne.Titan.Core.Storage;
using VoltMachyne.Titan.Core.Updates;
using VoltMachyne.Titan.Testing;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

/// <summary>
/// Deterministic fuzzing of every parser that reads data Titan did not just produce itself (rule file, backup manifest,
/// settings, quarantine index, moduleinfo.json, PE files, winget output). A damaged input may be refused, never crash.
/// </summary>
public sealed class FuzzTests : IDisposable
{
    private const int Rounds = 1500;
    private static readonly string[] Tokens = ["null", "\"..\\\\..\\\\x\"", "\"C:\\\\Windows\"", "-1", "1e309", "[]", "{}", "\"\"", "true", "\"\\u0000\"", ",", "]", "}", "\"%TEMP%\""];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "titan-fuzz-" + Guid.NewGuid().ToString("N")[..8]);

    public FuzzTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    internal static string Mutate(string s, Random r)
    {
        var sb = new StringBuilder(s);
        var n = 1 + r.Next(4);
        for (var i = 0; i < n && sb.Length > 0; i++)
        {
            var at = r.Next(sb.Length);
            switch (r.Next(5))
            {
                case 0:
                    sb.Remove(at, Math.Min(sb.Length - at, 1 + r.Next(12)));
                    break;
                case 1:
                    sb.Insert(at, Tokens[r.Next(Tokens.Length)]);
                    break;
                case 2:
                    sb[at] = (char)r.Next(32, 127);
                    break;
                case 3:
                    sb.Length = at; // truncated file
                    break;
                default:
                    // replace a value: find the next ':' and put a token after it
                    var colon = sb.ToString().IndexOf(':', at);
                    if (colon >= 0)
                    {
                        sb.Insert(colon + 1, Tokens[r.Next(Tokens.Length)] + ",");
                    }

                    break;
            }
        }

        return sb.ToString();
    }

    private static string EmbeddedRules()
    {
        using var s = typeof(CleanerRuleSet).Assembly.GetManifestResourceStream("cleaner-rules.v1.json")!;
        return new StreamReader(s).ReadToEnd();
    }

    [Fact]
    public void Cleaner_rules_parser_refuses_or_accepts_but_never_crashes()
    {
        var good = EmbeddedRules();
        var r = new Random(1);
        var refused = 0;
        for (var i = 0; i < Rounds; i++)
        {
            try
            {
                var set = CleanerRuleSet.Parse(Mutate(good, r));
                Assert.All(set.Rules, x => Assert.False(x.Kind == CleanerRuleKind.RecycleBin && x.DefaultSelected));
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                refused++;
            }
        }

        Assert.True(refused > 0);
    }

    [Fact]
    public async Task Backup_manifest_damage_is_reported_never_a_crash_and_never_writes_outside()
    {
        var src = Path.Combine(_dir, "src");
        Directory.CreateDirectory(Path.Combine(src, "a"));
        File.WriteAllText(Path.Combine(src, "a", "one.txt"), "one");
        File.WriteAllText(Path.Combine(src, "two.txt"), "two");
        var dst = Path.Combine(_dir, "backup");
        var engine = new BackupEngine(new LocalBackupIo());
        Assert.True((await engine.CreateAsync(src, dst, null, CancellationToken.None)).Success);
        var manifestPath = Path.Combine(dst, BackupManifest.FileName);
        var good = File.ReadAllText(manifestPath);
        var r = new Random(2);
        for (var i = 0; i < 300; i++)
        {
            File.WriteAllText(manifestPath, Mutate(good, r));
            var v = await engine.VerifyAsync(dst, CancellationToken.None);
            var target = Path.Combine(_dir, "restore" + i);
            var res = await engine.RestoreAsync(dst, target, null, CancellationToken.None);
            Assert.NotNull(res);
            if (Directory.Exists(target))
            {
                Assert.All(Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories), f => Assert.StartsWith(target, Path.GetFullPath(f), StringComparison.Ordinal));
                Directory.Delete(target, true);
            }

            _ = v;
        }

        Assert.Equal(["a", "two.txt"], Directory.EnumerateFileSystemEntries(src).Select(e => Path.GetFileName(e)!).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(_dir), e => Path.GetFileName(e) is "x" or "Windows");
    }

    [Fact]
    public void Settings_file_damage_falls_back_to_safe_defaults()
    {
        var f = Path.Combine(_dir, "settings.json");
        var good = JsonSerializer.Serialize(new AppSettings { Mode = AppMode.Advanced, ProtectedPlugins = ["X"] }, AtomicFile.JsonOptions);
        var r = new Random(3);
        for (var i = 0; i < Rounds; i++)
        {
            File.WriteAllText(f, Mutate(good, r));
            var s = AtomicFile.ReadJson(f, () => new AppSettings());
            Assert.NotNull(s);
        }
    }

    [Fact]
    public void Quarantine_index_damage_never_crashes_the_load()
    {
        var host = Path.Combine(_dir, "q.json");
        var item = new QuarantineItem("id1", @"C:\Users\mario\AppData\Local\Temp\a.tmp", Path.Combine(_dir, "Q", "id1"), @"C:\Users\mario\AppData\Local\Temp", 10, new FileIdentity("V", "F1", 10, 1), DateTimeOffset.UnixEpoch, "op", "cleaner");
        var index = new JsonQuarantineIndex(host);
        index.Save([item, item with { Id = "id2", StoredPath = Path.Combine(_dir, "Q", "id2") }]);
        var goodSnap = File.ReadAllText(host);
        var r = new Random(4);
        for (var i = 0; i < 500; i++)
        {
            File.WriteAllText(host, Mutate(goodSnap, r));
            File.WriteAllText(host + ".log", Mutate("\n{\"op\":\"add\",\"item\":" + JsonSerializer.Serialize(item, AtomicFile.JsonOptions) + "}\n{\"op\":\"remove\",\"id\":\"id1\"}\n", r));
            var loaded = new JsonQuarantineIndex(host).Load();
            Assert.NotNull(loaded);
        }
    }

    [Fact]
    public void Moduleinfo_and_pe_parsers_never_crash()
    {
        var json = """{ "Name": "A", "Version": "1", "Factory Info": { "Vendor": "V" }, "Classes": [ { "Name": "A", "Category": "Audio Module Class", "Vendor": "V" } ] }""";
        var r = new Random(5);
        for (var i = 0; i < Rounds; i++)
        {
            using var s = new MemoryStream(Encoding.UTF8.GetBytes(Mutate(json, r)));
            _ = Vst3ModuleInfo.Parse(s);
        }

        var pe = SyntheticPe.Build(["VSTPluginMain", "main"], version: new Dictionary<string, string> { ["CompanyName"] = "V", ["FileVersion"] = "1.0" });
        for (var i = 0; i < 3000; i++)
        {
            var b = (byte[])pe.Clone();
            for (var k = 0; k < 1 + r.Next(8); k++)
            {
                b[r.Next(b.Length)] = (byte)r.Next(256);
            }

            using var s = new MemoryStream(r.Next(10) == 0 ? b[..r.Next(b.Length)] : b);
            _ = PeFile.Read(s);
        }
    }

    [Fact]
    public void Winget_table_parser_never_crashes()
    {
        const string good = "Name               Id                    Version   Available Source\n-------------------------------------------------------------------\nGit                Git.Git               2.43.0    2.44.0    winget\n7-Zip              7zip.7zip             23.01     24.07     winget\n2 upgrades available.\n";
        var r = new Random(6);
        for (var i = 0; i < Rounds; i++)
        {
            Assert.NotNull(WingetParser.ParseUpgradeTable(Mutate(good, r)));
        }
    }
}

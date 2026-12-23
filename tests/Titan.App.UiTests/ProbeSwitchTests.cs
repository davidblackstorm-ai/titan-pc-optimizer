using System.Diagnostics;
using System.IO;

namespace VoltMachyne.Titan.App.UiTests;

/// <summary>The CI-only cleanup probe never runs on a user's PC.</summary>
public sealed class ProbeSwitchTests
{
    [Fact]
    public void The_lowend_probe_does_nothing_outside_the_ci_runner()
    {
        var dll = typeof(App).Assembly.Location;
        var exe = Path.ChangeExtension(dll, ".exe");
        var dir = Directory.CreateTempSubdirectory("titan-probe-").FullName;
        try
        {
            var outFile = Path.Combine(dir, "out.json");
            var psi = File.Exists(exe) ? new ProcessStartInfo(exe) : new ProcessStartInfo("dotnet") { ArgumentList = { dll } };
            psi.ArgumentList.Add("--lowend-probe");
            psi.ArgumentList.Add(dir);
            psi.ArgumentList.Add(outFile);
            psi.UseShellExecute = false;
            psi.Environment.Remove("GITHUB_ACTIONS"); // a user's PC
            psi.Environment.Remove("RUNNER_OS");
            psi.Environment.Remove("RUNNER_TEMP");
            using var p = Process.Start(psi)!;
            Assert.True(p.WaitForExit(60_000), "the probe switch must end at once outside CI");
            Assert.Equal(2, p.ExitCode);
            Assert.False(File.Exists(outFile));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

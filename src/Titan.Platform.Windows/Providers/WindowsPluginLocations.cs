using Microsoft.Win32;
using VoltMachyne.Titan.Core.Plugins;

namespace VoltMachyne.Titan.Platform.Windows.Providers;

/// <summary>
/// Standard plugin folders of Windows: VST3 and CLAP in Common Files (64 and 32 bit) and in the user's own programs
/// folder, VST2 from the registry (VSTPluginsPath, 64-bit and 32-bit views, machine and user) and the usual VST2 folders.
/// Read-only. The registry hives can be replaced for tests.
/// </summary>
public sealed class WindowsPluginLocations : IPluginLocations
{
    private readonly RegistryKey _hkcu;
    private readonly RegistryKey? _hklm;
    private readonly string _vstKey;
    private readonly Func<string, string?> _env;

    public WindowsPluginLocations()
        : this(Registry.CurrentUser, Registry.LocalMachine, @"SOFTWARE\VST", Environment.GetEnvironmentVariable)
    {
    }

    public WindowsPluginLocations(RegistryKey hkcu, RegistryKey? hklm, string vstKey, Func<string, string?> env)
    {
        _hkcu = hkcu;
        _hklm = hklm;
        _vstKey = vstKey;
        _env = env;
    }

    public IReadOnlyList<PluginRoot> StandardRoots()
    {
        var list = new List<PluginRoot>();
        var common64 = _env("CommonProgramW6432") ?? _env("CommonProgramFiles");
        var common32 = _env("CommonProgramFiles(x86)");
        var pf64 = _env("ProgramW6432") ?? _env("ProgramFiles");
        var pf32 = _env("ProgramFiles(x86)");
        var local = _env("LOCALAPPDATA");
        foreach (var c in new[] { common64, common32 }.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            list.Add(new PluginRoot(c + @"\VST3", PluginRootKind.Vst3, "standard"));
            list.Add(new PluginRoot(c + @"\CLAP", PluginRootKind.Clap, "standard"));
            list.Add(new PluginRoot(c + @"\VST2", PluginRootKind.Vst2, "standard"));
            list.Add(new PluginRoot(c + @"\Steinberg\VST2", PluginRootKind.Vst2, "standard"));
        }

        if (!string.IsNullOrEmpty(local))
        {
            list.Add(new PluginRoot(local + @"\Programs\Common\VST3", PluginRootKind.Vst3, "standard"));
            list.Add(new PluginRoot(local + @"\Programs\Common\CLAP", PluginRootKind.Clap, "standard"));
        }

        foreach (var pf in new[] { pf64, pf32 }.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            list.Add(new PluginRoot(pf + @"\VSTPlugins", PluginRootKind.Vst2, "standard"));
            list.Add(new PluginRoot(pf + @"\Steinberg\VSTPlugins", PluginRootKind.Vst2, "standard"));
        }

        foreach (var (hive, label) in new[] { (_hklm, "HKLM"), ((RegistryKey?)_hkcu, "HKCU") })
        {
            if (hive is null)
            {
                continue;
            }

            foreach (var key in new[] { _vstKey, _vstKey.Replace(@"SOFTWARE\", @"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase) }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var path = ReadPath(hive, key);
                if (path is not null)
                {
                    list.Add(new PluginRoot(path, PluginRootKind.Vst2, label + @"\" + key + @"\VSTPluginsPath"));
                }
            }
        }

        return list;
    }

    private static string? ReadPath(RegistryKey hive, string key)
    {
        try
        {
            using var k = hive.OpenSubKey(key);
            var v = (k?.GetValue("VSTPluginsPath") as string)?.Trim().Trim('"');
            return string.IsNullOrWhiteSpace(v) ? null : Environment.ExpandEnvironmentVariables(v);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

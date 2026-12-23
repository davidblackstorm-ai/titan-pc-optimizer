using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Core.SystemInfo;

public enum StartupScope
{
    CurrentUser,
    AllUsers,
}

public sealed record StartupItem(string Id, string Name, string Command, string Location, StartupScope Scope, bool Enabled, bool CanToggle, string? NotToggleableReasonCode, string Kind);

public interface IStartupProvider
{
    IReadOnlyList<StartupItem> List();

    /// <summary>Reversible toggle via the StartupApproved mechanism used by Task Manager.</summary>
    FsResult SetEnabled(string itemId, bool enabled);
}

public sealed record ProcessEntry(int Pid, string Name, long WorkingSetBytes, string? Path, string? Description);

public interface IProcessProvider
{
    IReadOnlyList<ProcessEntry> List();
}

public sealed record ServiceEntry(string Name, string DisplayName, string Status, string StartType)
{
    /// <summary>Key of the translated text for <see cref="Status"/> (Windows gives English words such as «Running»).</summary>
    public string StatusKey => "service.status." + Status.ToLowerInvariant();

    /// <summary>Key of the translated text for <see cref="StartType"/> («Automatic», «Manual», «Disabled»…).</summary>
    public string StartKey => "service.start." + StartType.ToLowerInvariant();
}

public interface IServiceInventory
{
    IReadOnlyList<ServiceEntry> List();
}

public enum EventLevel
{
    Critical = 1,
    Error = 2,
    Warning = 3,
    Information = 4,
}

public sealed record EventEntry(DateTimeOffset TimeUtc, string Log, EventLevel Level, string Source, int EventId, string Message);

public interface IEventLogReader
{
    /// <summary>Read-only query of recent critical/error events.</summary>
    IReadOnlyList<EventEntry> ReadRecent(string log, TimeSpan window, int max);
}

public sealed record InstalledProgram(string Id, string Name, string? Publisher, string? Version, string? InstallDate, long? SizeBytes, string? UninstallCommand, string? ProductCode, StartupScope Scope, bool IsSystemComponent, string? InstallLocation = null);

public interface IUninstallInventory
{
    IReadOnlyList<InstalledProgram> List();
}

public sealed record AntivirusProduct(string Name, bool? Enabled, bool? UpToDate);

public sealed record FirewallProfile(string Name, bool? Enabled);

public sealed record SecurityStatus(
    IReadOnlyList<AntivirusProduct>? Antivirus,
    string? AntivirusUnavailableCode,
    bool? DefenderServiceRunning,
    bool? DefenderAntivirusEnabled,
    DateTimeOffset? DefenderSignatureDate,
    IReadOnlyList<FirewallProfile> Firewall,
    bool? SmartScreenEnabled);

public interface ISecurityStatusProvider
{
    SecurityStatus Read();
}

public enum SignatureStatus
{
    Valid,
    NotSigned,
    Invalid,
    Untrusted,
    Error,
}

public sealed record SignatureInfo(SignatureStatus Status, string? Signer, string? Issuer, string? Thumbprint, DateTimeOffset? NotAfter);

public interface IAuthenticodeVerifier
{
    SignatureInfo Verify(string path);
}

public sealed record LockingProcess(int Pid, string Name, string Type);

public interface IFileLockInspector
{
    /// <summary>The programs holding the file; empty: none; null: the check itself could not be done (never shown as "none").</summary>
    IReadOnlyList<LockingProcess>? WhoLocks(string path);
}

public sealed record PrivacySetting(string Id, bool? Enabled, string SettingsUri);

public interface IPrivacyInspector
{
    IReadOnlyList<PrivacySetting> Read();
}

public interface IRecycleBin
{
    (long Bytes, long Items)? Query();

    FsResult Empty();
}

/// <summary>One drive for the tray selector. <see cref="Available"/> is false when it did not answer in time.</summary>
public sealed record DriveEntry(string Name, string Label, string Kind, long TotalBytes, long FreeBytes, bool Available)
{
    public double FreePercent => TotalBytes <= 0 ? 0 : 100.0 * FreeBytes / TotalBytes;
}

public interface IDriveSource
{
    /// <summary>Every drive the user can see; network drives only when asked. A drive that does not answer within the time limit is listed as unavailable.</summary>
    IReadOnlyList<DriveEntry> List(bool includeNetwork);
}

/// <summary>Drives taken from the last metrics sample (demo, tests): fixed drives only, always available.</summary>
public sealed class SnapshotDriveSource(Func<SystemSnapshot?> last) : IDriveSource
{
    public IReadOnlyList<DriveEntry> List(bool includeNetwork) =>
        (last()?.Disks ?? []).Select(d => new DriveEntry(d.Name, d.Label, "fixed", d.TotalBytes, d.FreeBytes, true)).ToList();
}

/// <summary>"Start with Windows" for TITAN itself: one value under HKCU\...\Run, off unless the user turns it on.</summary>
public interface IAutostart
{
    bool IsEnabled { get; }

    FsResult SetEnabled(bool enabled);
}

public sealed class InMemoryAutostart : IAutostart
{
    public bool IsEnabled { get; private set; }

    public FsResult SetEnabled(bool enabled)
    {
        IsEnabled = enabled;
        return FsResult.Ok;
    }
}

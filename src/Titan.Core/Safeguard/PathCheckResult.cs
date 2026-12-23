namespace VoltMachyne.Titan.Core.Safeguard;

/// <summary>Outcome of a Safeguard X path check. Reason codes are stable identifiers used by tests and audit.</summary>
public sealed record PathCheckResult(bool Allowed, string? CanonicalPath, string ReasonCode)
{
    public static PathCheckResult Allow(string canonical) => new(true, canonical, ReasonCodes.Ok);

    public static PathCheckResult Deny(string reasonCode, string? canonical = null) => new(false, canonical, reasonCode);
}

public static class ReasonCodes
{
    public const string Ok = "ok";
    public const string Empty = "path.empty";
    public const string InvalidCharacters = "path.invalid-characters";
    public const string SpoofingCharacters = "path.spoofing-characters";
    public const string UncOrDevicePath = "path.unc-or-device";
    public const string NotFullyQualified = "path.not-fully-qualified";
    public const string Traversal = "path.traversal";
    public const string AlternateDataStream = "path.alternate-data-stream";
    public const string ReservedName = "path.reserved-device-name";
    public const string TrailingDotOrSpace = "path.trailing-dot-or-space";
    public const string PossibleShortName = "path.possible-8dot3-short-name";
    public const string TooLong = "path.too-long";
    public const string OutsideAllowedScope = "policy.outside-allowed-scope";
    public const string ProtectedLocation = "policy.protected-location";
    public const string ProtectedExtension = "policy.protected-file-type";

    /// <summary>The user said «Non toccare mai più» for this path, folder, wildcard or file type.</summary>
    public const string UserExcluded = "policy.user-excluded";

    /// <summary>A program or script: opening it would run it, so TITAN never opens it.</summary>
    public const string RunnableFile = "policy.runnable-file";
    public const string DriveRoot = "policy.drive-root";
    public const string ReparsePoint = "fs.reparse-point";
    public const string HardLink = "fs.hard-link";
    public const string IdentityChanged = "fs.identity-changed";
    public const string CloudPlaceholder = "fs.cloud-placeholder";
    public const string NotFound = "fs.not-found";

    /// <summary>A folder on the way is now a file with the same name.</summary>
    public const string NotAFolder = "fs.not-a-folder";
    public const string InUse = "fs.in-use";
    public const string AccessDenied = "fs.access-denied";
    public const string DiskFull = "fs.disk-full";
    public const string DifferentVolume = "fs.different-volume";
    public const string DestinationExists = "fs.destination-exists";
    public const string FinalPathMismatch = "fs.final-path-outside-scope";
    public const string IoError = "fs.io-error";
    public const string RecycleUnavailable = "fs.recycle-unavailable";

    /// <summary>The file belongs to a music project folder (samples, audio, project files).</summary>
    public const string StudioProject = "policy.studio-project";
}

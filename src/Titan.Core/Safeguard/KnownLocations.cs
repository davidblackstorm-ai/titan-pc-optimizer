namespace VoltMachyne.Titan.Core.Safeguard;

/// <summary>
/// System locations Safeguard X needs to know about. All paths must be canonical
/// (see <see cref="WindowsPath.Canonicalize"/>). Supplied by the platform layer or by tests.
/// </summary>
public sealed record KnownLocations
{
    public required string WindowsDirectory { get; init; }

    public required string UsersRoot { get; init; }

    public required string CurrentUserProfile { get; init; }

    public required string LocalAppData { get; init; }

    public required string RoamingAppData { get; init; }

    public required string UserTemp { get; init; }

    /// <summary>The application's own data folder (settings, logs, quarantine).</summary>
    public required string AppDataRoot { get; init; }

    public IReadOnlyList<string> ProgramFiles { get; init; } = [];

    public string? ProgramData { get; init; }

    /// <summary>Folder the application binaries are installed to.</summary>
    public string? AppInstallDirectory { get; init; }

    /// <summary>Cloud-synchronised folders (OneDrive, Dropbox, Google Drive, iCloud, ...).</summary>
    public IReadOnlyList<string> CloudFolders { get; init; } = [];

    /// <summary>Browser profile folders (cookies, passwords, history live here).</summary>
    public IReadOnlyList<string> BrowserProfileFolders { get; init; } = [];

    /// <summary>Audio plugin and DAW folders protected by Studio Protect.</summary>
    public IReadOnlyList<string> StudioFolders { get; init; } = [];

    /// <summary>Any additional folders the user excluded.</summary>
    public IReadOnlyList<string> UserExclusions { get; init; } = [];
}

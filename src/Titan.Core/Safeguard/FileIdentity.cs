namespace VoltMachyne.Titan.Core.Safeguard;

/// <summary>
/// Identity of a file captured at discovery time and re-checked on an open handle immediately before
/// acting (TOCTOU defence). Volume serial + file id identify the object; size and last-write time
/// detect content changes.
/// </summary>
public readonly record struct FileIdentity(string VolumeSerial, string FileId, long Size, long LastWriteUtcTicks)
{
    public bool SameObjectAndContent(FileIdentity other) =>
        string.Equals(VolumeSerial, other.VolumeSerial, StringComparison.Ordinal)
        && string.Equals(FileId, other.FileId, StringComparison.Ordinal)
        && Size == other.Size
        && LastWriteUtcTicks == other.LastWriteUtcTicks;

    public override string ToString() => $"{VolumeSerial}:{FileId}:{Size}:{LastWriteUtcTicks}";
}

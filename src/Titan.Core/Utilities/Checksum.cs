using System.Security.Cryptography;

namespace VoltMachyne.Titan.Core.Utilities;

public enum HashAlgorithmKind
{
    Sha256,
    Sha512,
    Sha1,
}

public static class Checksum
{
    public static async Task<string> ComputeAsync(Stream stream, HashAlgorithmKind kind, IProgress<double>? progress, CancellationToken cancellationToken, int bufferSize = 256 * 1024, Func<CancellationToken, ValueTask>? throttle = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var h = kind switch
        {
            HashAlgorithmKind.Sha512 => IncrementalHash.CreateHash(HashAlgorithmName.SHA512),
            HashAlgorithmKind.Sha1 => IncrementalHash.CreateHash(HashAlgorithmName.SHA1),
            _ => IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
        };
        var buf = new byte[bufferSize];
        long done = 0;
        var total = stream.CanSeek ? stream.Length : -1;
        int n;
        while ((n = await stream.ReadAsync(buf, cancellationToken).ConfigureAwait(false)) > 0)
        {
            h.AppendData(buf, 0, n);
            done += n;
            if (throttle is not null)
            {
                await throttle(cancellationToken).ConfigureAwait(false);
            }
            if (total > 0)
            {
                progress?.Report((double)done / total);
            }
        }

        return Convert.ToHexString(h.GetHashAndReset());
    }

    /// <summary>Compares a computed hash with what the user pasted (case, spaces and dashes ignored).</summary>
    public static bool Matches(string computed, string? expected)
    {
        ArgumentNullException.ThrowIfNull(computed);
        if (string.IsNullOrWhiteSpace(expected))
        {
            return false;
        }

        var e = new string(expected.Where(char.IsAsciiHexDigit).ToArray());
        return e.Length == computed.Length && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(e.ToUpperInvariant()),
            System.Text.Encoding.ASCII.GetBytes(computed.ToUpperInvariant()));
    }
}

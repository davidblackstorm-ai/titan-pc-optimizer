using System.Text;
using System.Text.Json;

namespace VoltMachyne.Titan.Core.Storage;

/// <summary>Crash-safe writes: data goes to a temp file in the same folder, is flushed to disk, then atomically replaces the target.</summary>
public static class AtomicFile
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true, // a hand edit with «PathExclusions» still reads the user's protections
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static void WriteAllText(string path, string content)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(content);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new ArgumentException("No parent directory.", nameof(path));
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                var bytes = new UTF8Encoding(false).GetBytes(content);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                File.Delete(tmp);
            }
        }
    }

    public static void WriteJson<T>(string path, T value) => WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions));

    /// <summary>Reads JSON; returns <paramref name="fallback"/> if the file is missing or corrupt (a corrupt file is preserved as *.corrupt).</summary>
    public static T ReadJson<T>(string path, Func<T> fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        if (!File.Exists(path))
        {
            return fallback();
        }

        string text;
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
            text = Decode(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return fallback(); // locked or unreadable right now: defaults, the file itself is left as it is
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(text, JsonOptions);
            return value is null ? fallback() : FillNulls(value, fallback);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            _ = KeepCorruptCopy(path, bytes);
            return fallback();
        }
    }

    /// <summary>
    /// Makes sure a copy of this damaged text is kept next to the file (path.corrupt, or path.corrupt-n if that holds other
    /// damage: an earlier copy is never overwritten, and the same damage is not copied again). True only if such a copy
    /// exists now: a caller may write over a damaged file only then.
    /// </summary>
    public static bool KeepCorruptCopy(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        string[] copies;
        try
        {
            copies = Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileName(path) + ".corrupt*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        // Compared and written byte for byte: a bad byte or a BOM is kept exactly as it was on disk.
        foreach (var c in copies)
        {
            try
            {
                if (new FileInfo(c).Length == bytes.Length && File.ReadAllBytes(c).AsSpan().SequenceEqual(bytes))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // that one cannot be compared: it is simply not counted
            }
        }

        var target = path + ".corrupt";
        for (var n = 0; Path.Exists(target); n++)
        {
            target = path + ".corrupt-" + DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + (n > 0 ? "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty);
        }

        try
        {
            using (var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(true);
            }

            return File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Text of the bytes read from a file, decoded exactly as File.ReadAllText does (BOM detected, UTF-8 by default).</summary>
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var r = new StreamReader(new MemoryStream(bytes, writable: false), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return r.ReadToEnd();
    }

    /// <summary>
    /// Like <see cref="Decode"/>, but bytes that are not valid UTF-8 (a file saved as «ANSI» by an older editor) are never
    /// replaced silently: <paramref name="valid"/> is false and the text is read as Windows-1252, so «Niccolò» stays readable.
    /// </summary>
    public static string DecodeStrict(byte[] bytes, out bool valid)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        valid = true;
        var hasBom = bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)
            || (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF));
        if (hasBom)
        {
            return Decode(bytes);
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            valid = false;
            return CodePagesEncodingProvider.Instance.GetEncoding(1252)?.GetString(bytes) ?? Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>
    /// A member written as <c>null</c> in the file («"pathExclusions": null») gets the value a fresh object has, so no code
    /// meets a null list or object it never expects. Only settable/init members that are null and non-null by default change.
    /// </summary>
    public static T FillNulls<T>(T value, Func<T> fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        if (value is null || typeof(T).IsValueType || typeof(T) == typeof(string))
        {
            return value;
        }

        T defaults;
        try
        {
            defaults = fallback();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return value;
        }

        if (defaults is null || defaults.GetType() != value.GetType())
        {
            return value;
        }

        foreach (var prop in value.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!prop.CanRead || !prop.CanWrite || prop.PropertyType.IsValueType || prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (prop.GetValue(value) is null && prop.GetValue(defaults) is { } d)
            {
                prop.SetValue(value, d);
            }
        }

        return value;
    }
}

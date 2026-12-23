using System.Text;

namespace VoltMachyne.Titan.Core.Plugins;

public enum PeArchitecture
{
    Unknown,
    X86,
    X64,
    Arm64,
}

/// <summary>What a PE file (DLL, .vst3, .clap) declares about itself. Read from bytes only: the file is never loaded or run.</summary>
public sealed record PeInfo(
    PeArchitecture Architecture,
    bool IsDll,
    IReadOnlyList<string> Exports,
    string? CompanyName,
    string? ProductName,
    string? FileDescription,
    string? FileVersion,
    string? ProductVersion)
{
    public bool HasExport(string name) => Exports.Contains(name, StringComparer.Ordinal);
}

/// <summary>
/// Minimal, defensive PE reader: headers, section table, export names and the version resource. Every offset and size
/// is bounds-checked against the stream; malformed files give null. It never calls LoadLibrary or executes anything.
/// </summary>
public static class PeFile
{
    private const int MaxExports = 65_536;
    private const int MaxNameLength = 512;
    private const int MaxVersionResource = 256 * 1024;

    private sealed record Section(uint VirtualAddress, uint VirtualSize, uint RawPointer, uint RawSize);

    public static PeInfo? Read(Stream s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (!s.CanSeek || !s.CanRead)
        {
            return null;
        }

        try
        {
            return ReadCore(s);
        }
        catch (EndOfStreamException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static PeInfo? ReadCore(Stream s)
    {
        var len = s.Length;
        if (len < 0x40)
        {
            return null;
        }

        var r = new BinaryReader(s, Encoding.ASCII, leaveOpen: true);
        s.Position = 0;
        if (r.ReadUInt16() != 0x5A4D) // "MZ"
        {
            return null;
        }

        s.Position = 0x3C;
        var peOffset = r.ReadUInt32();
        if (peOffset > len - 24)
        {
            return null;
        }

        s.Position = peOffset;
        if (r.ReadUInt32() != 0x00004550) // "PE\0\0"
        {
            return null;
        }

        var machine = r.ReadUInt16();
        var sections = r.ReadUInt16();
        s.Position += 12;
        var optSize = r.ReadUInt16();
        var characteristics = r.ReadUInt16();
        var optStart = s.Position;
        if (sections == 0 || sections > 96 || optStart + optSize > len)
        {
            return null;
        }

        var magic = r.ReadUInt16();
        var dirStart = magic switch
        {
            0x10B => optStart + 96,
            0x20B => optStart + 112,
            _ => -1L,
        };
        if (dirStart < 0 || dirStart + 24 > optStart + optSize)
        {
            return null;
        }

        s.Position = dirStart - 4;
        var dirCount = r.ReadUInt32();
        s.Position = dirStart;
        var exportRva = r.ReadUInt32();
        var exportSize = r.ReadUInt32();
        uint resourceRva = 0;
        if (dirCount >= 3)
        {
            s.Position = dirStart + 16;
            resourceRva = r.ReadUInt32();
        }

        s.Position = optStart + optSize;
        var table = new List<Section>(sections);
        for (var i = 0; i < sections; i++)
        {
            if (s.Position + 40 > len)
            {
                return null;
            }

            s.Position += 8;
            var vsize = r.ReadUInt32();
            var va = r.ReadUInt32();
            var rawSize = r.ReadUInt32();
            var rawPtr = r.ReadUInt32();
            s.Position += 16;
            table.Add(new Section(va, vsize, rawPtr, rawSize));
        }

        long ToOffset(uint rva)
        {
            foreach (var sec in table)
            {
                var size = Math.Max(sec.VirtualSize, sec.RawSize);
                if (rva >= sec.VirtualAddress && rva < sec.VirtualAddress + size)
                {
                    var off = (long)sec.RawPointer + (rva - sec.VirtualAddress);
                    return off < len ? off : -1;
                }
            }

            return -1;
        }

        var exports = exportRva != 0 && exportSize != 0 ? ReadExports(s, r, ToOffset, exportRva) : [];
        var version = resourceRva != 0 ? ReadVersion(s, r, ToOffset, resourceRva) : null;
        var arch = machine switch
        {
            0x14C => PeArchitecture.X86,
            0x8664 => PeArchitecture.X64,
            0xAA64 => PeArchitecture.Arm64,
            _ => PeArchitecture.Unknown,
        };
        return new PeInfo(
            arch,
            (characteristics & 0x2000) != 0,
            exports,
            version?.GetValueOrDefault("CompanyName"),
            version?.GetValueOrDefault("ProductName"),
            version?.GetValueOrDefault("FileDescription"),
            version?.GetValueOrDefault("FileVersion"),
            version?.GetValueOrDefault("ProductVersion"));
    }

    private static List<string> ReadExports(Stream s, BinaryReader r, Func<uint, long> toOffset, uint exportRva)
    {
        var list = new List<string>();
        var dir = toOffset(exportRva);
        if (dir < 0 || dir + 40 > s.Length)
        {
            return list;
        }

        s.Position = dir + 24;
        var count = r.ReadUInt32();
        s.Position = dir + 32;
        var namesRva = r.ReadUInt32();
        var names = toOffset(namesRva);
        if (names < 0 || count > MaxExports)
        {
            return list;
        }

        for (uint i = 0; i < count; i++)
        {
            var at = names + (i * 4);
            if (at + 4 > s.Length)
            {
                break;
            }

            s.Position = at;
            var nameOff = toOffset(r.ReadUInt32());
            if (nameOff < 0)
            {
                continue;
            }

            s.Position = nameOff;
            var sb = new StringBuilder();
            for (var k = 0; k < MaxNameLength && s.Position < s.Length; k++)
            {
                var b = r.ReadByte();
                if (b == 0)
                {
                    break;
                }

                sb.Append((char)b);
            }

            list.Add(sb.ToString());
        }

        return list;
    }

    private static Dictionary<string, string>? ReadVersion(Stream s, BinaryReader r, Func<uint, long> toOffset, uint resourceRva)
    {
        var root = toOffset(resourceRva);
        if (root < 0)
        {
            return null;
        }

        // Resource tree: type (16 = RT_VERSION) -> first name -> first language -> data entry.
        var typeDir = FindEntry(s, r, root, 0, id: 16);
        var nameDir = typeDir is { } t && t.IsDirectory ? FirstEntry(s, r, root, t.Offset) : null;
        var langData = nameDir is { } n && n.IsDirectory ? FirstEntry(s, r, root, n.Offset) : nameDir;
        if (langData is not { IsDirectory: false } leaf)
        {
            return null;
        }

        s.Position = root + leaf.Offset;
        var dataRva = r.ReadUInt32();
        var size = r.ReadUInt32();
        var data = toOffset(dataRva);
        if (data < 0 || size == 0 || size > MaxVersionResource || data + size > s.Length)
        {
            return null;
        }

        s.Position = data;
        var bytes = r.ReadBytes((int)size);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        ParseVersionBlock(bytes, 0, bytes.Length, values, 0);
        return values;
    }

    private readonly record struct Entry(bool IsDirectory, long Offset);

    private static Entry? FindEntry(Stream s, BinaryReader r, long root, long dir, int id)
    {
        foreach (var (entryId, entry) in Entries(s, r, root, dir))
        {
            if (entryId == id)
            {
                return entry;
            }
        }

        return null;
    }

    private static Entry? FirstEntry(Stream s, BinaryReader r, long root, long dir)
    {
        foreach (var (_, entry) in Entries(s, r, root, dir))
        {
            return entry;
        }

        return null;
    }

    private static IEnumerable<(int Id, Entry Entry)> Entries(Stream s, BinaryReader r, long root, long dir)
    {
        var at = root + dir;
        if (at < 0 || at + 16 > s.Length)
        {
            yield break;
        }

        s.Position = at + 12;
        var named = r.ReadUInt16();
        var ids = r.ReadUInt16();
        var total = Math.Min(named + ids, 4096);
        for (var i = 0; i < total; i++)
        {
            var e = at + 16 + (i * 8);
            if (e + 8 > s.Length)
            {
                yield break;
            }

            s.Position = e;
            var name = r.ReadUInt32();
            var off = r.ReadUInt32();
            var isNamed = (name & 0x80000000) != 0;
            yield return (isNamed ? -1 : (int)(name & 0xFFFF), new Entry((off & 0x80000000) != 0, off & 0x7FFFFFFF));
        }
    }

    /// <summary>VS_VERSIONINFO / StringFileInfo / StringTable / String blocks (UTF-16, 32-bit aligned).</summary>
    private static void ParseVersionBlock(byte[] b, int start, int end, Dictionary<string, string> values, int depth)
    {
        var pos = start;
        while (pos + 6 <= end && depth < 6)
        {
            var length = BitConverter.ToUInt16(b, pos);
            var valueLength = BitConverter.ToUInt16(b, pos + 2);
            var type = BitConverter.ToUInt16(b, pos + 4);
            if (length < 6 || pos + length > end)
            {
                return;
            }

            var blockEnd = pos + length;
            var keyStart = pos + 6;
            var keyEnd = keyStart;
            while (keyEnd + 1 < blockEnd && (b[keyEnd] != 0 || b[keyEnd + 1] != 0))
            {
                keyEnd += 2;
            }

            var key = Encoding.Unicode.GetString(b, keyStart, keyEnd - keyStart);
            var valueStart = Align4(keyEnd + 2);
            if (key == "VS_VERSION_INFO")
            {
                ParseVersionBlock(b, Align4(valueStart + valueLength), blockEnd, values, depth + 1);
            }
            else if (key is "StringFileInfo" || (depth >= 2 && type == 1 && valueLength == 0 && key.Length == 8))
            {
                ParseVersionBlock(b, valueStart, blockEnd, values, depth + 1);
            }
            else if (type == 1 && valueLength > 0 && valueStart < blockEnd)
            {
                var chars = Math.Min(valueLength * 2, blockEnd - valueStart);
                var v = Encoding.Unicode.GetString(b, valueStart, chars).TrimEnd('\0').Trim();
                if (v.Length > 0 && !values.ContainsKey(key))
                {
                    values[key] = v.Length > MaxNameLength ? v[..MaxNameLength] : v;
                }
            }

            pos = Align4(blockEnd);
        }
    }

    private static int Align4(int x) => (x + 3) & ~3;
}

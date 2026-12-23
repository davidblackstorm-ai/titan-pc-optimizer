using System.Text;

namespace VoltMachyne.Titan.Testing;

/// <summary>
/// Builds tiny but structurally valid PE files for tests: a DLL with chosen export names and a version resource.
/// They contain no code that could run (exports point at a single RET-free data byte) and are never loaded.
/// </summary>
public static class SyntheticPe
{
    public static byte[] Build(IReadOnlyList<string> exports, ushort machine = 0x8664, IReadOnlyDictionary<string, string>? version = null, int padding = 0)
    {
        ArgumentNullException.ThrowIfNull(exports);
        const uint sectionRva = 0x1000;
        const int fileAlign = 0x200;
        var sec = new List<byte>();

        // ---- export directory
        var names = exports.OrderBy(e => e, StringComparer.Ordinal).ToList();
        var exportDir = sec.Count;
        sec.AddRange(new byte[40]);
        var funcs = sec.Count;
        sec.AddRange(new byte[4 * Math.Max(1, names.Count)]);
        var nameArr = sec.Count;
        sec.AddRange(new byte[4 * Math.Max(1, names.Count)]);
        var ords = sec.Count;
        sec.AddRange(new byte[2 * Math.Max(1, names.Count)]);
        var dllName = sec.Count;
        sec.AddRange(Encoding.ASCII.GetBytes("plugin.dll\0"));
        var nameRvas = new List<uint>();
        foreach (var n in names)
        {
            nameRvas.Add(sectionRva + (uint)sec.Count);
            sec.AddRange(Encoding.ASCII.GetBytes(n + "\0"));
        }

        var exportSize = sec.Count - exportDir;
        Put32(sec, exportDir + 12, sectionRva + (uint)dllName);
        Put32(sec, exportDir + 16, 1);
        Put32(sec, exportDir + 20, (uint)names.Count);
        Put32(sec, exportDir + 24, (uint)names.Count);
        Put32(sec, exportDir + 28, sectionRva + (uint)funcs);
        Put32(sec, exportDir + 32, sectionRva + (uint)nameArr);
        Put32(sec, exportDir + 36, sectionRva + (uint)ords);
        for (var i = 0; i < names.Count; i++)
        {
            Put32(sec, funcs + (4 * i), sectionRva + (uint)dllName); // points at data, never code
            Put32(sec, nameArr + (4 * i), nameRvas[i]);
            Put16(sec, ords + (2 * i), (ushort)i);
        }

        // ---- resource directory with RT_VERSION
        Align(sec, 4);
        var resRoot = sec.Count;
        uint resourceSize = 0;
        if (version is not null)
        {
            var ver = VersionResource(version);
            // root(16+8) -> type dir(16+8) -> name dir(16+8) -> data entry(16) -> data
            sec.AddRange(new byte[(24 * 3) + 16]);
            var typeDir = 24;
            var nameDir = 48;
            var dataEntry = 72;
            Put16(sec, resRoot + 14, 1);
            Put32(sec, resRoot + 16, 16);
            Put32(sec, resRoot + 20, 0x80000000u | (uint)typeDir);
            Put16(sec, resRoot + typeDir + 14, 1);
            Put32(sec, resRoot + typeDir + 16, 1);
            Put32(sec, resRoot + typeDir + 20, 0x80000000u | (uint)nameDir);
            Put16(sec, resRoot + nameDir + 14, 1);
            Put32(sec, resRoot + nameDir + 16, 0x409);
            Put32(sec, resRoot + nameDir + 20, (uint)dataEntry);
            Align(sec, 4);
            var data = sec.Count;
            sec.AddRange(ver);
            Put32(sec, resRoot + dataEntry, sectionRva + (uint)data);
            Put32(sec, resRoot + dataEntry + 4, (uint)ver.Length);
            resourceSize = (uint)(sec.Count - resRoot);
        }

        sec.AddRange(new byte[padding]);
        var rawSize = (sec.Count + fileAlign - 1) / fileAlign * fileAlign;
        sec.AddRange(new byte[rawSize - sec.Count]);

        // ---- headers
        var h = new List<byte>(new byte[fileAlign]);
        h[0] = (byte)'M';
        h[1] = (byte)'Z';
        const int pe = 0x80;
        Put32(h, 0x3C, pe);
        h[pe] = (byte)'P';
        h[pe + 1] = (byte)'E';
        Put16(h, pe + 4, machine);
        Put16(h, pe + 6, 1); // sections
        var is64 = machine != 0x14C;
        var optSize = is64 ? 240 : 224;
        Put16(h, pe + 20, (ushort)optSize);
        Put16(h, pe + 22, 0x2002); // executable image | DLL
        var opt = pe + 24;
        Put16(h, opt, (ushort)(is64 ? 0x20B : 0x10B));
        var dirs = opt + (is64 ? 112 : 96);
        Put32(h, dirs - 4, 16);
        Put32(h, dirs, sectionRva + (uint)exportDir);
        Put32(h, dirs + 4, (uint)exportSize);
        if (version is not null)
        {
            Put32(h, dirs + 16, sectionRva + (uint)resRoot);
            Put32(h, dirs + 20, resourceSize);
        }

        var st = opt + optSize;
        var nameBytes = Encoding.ASCII.GetBytes(".rdata");
        for (var i = 0; i < nameBytes.Length; i++)
        {
            h[st + i] = nameBytes[i];
        }

        Put32(h, st + 8, (uint)sec.Count);
        Put32(h, st + 12, sectionRva);
        Put32(h, st + 16, (uint)rawSize);
        Put32(h, st + 20, fileAlign);
        Put32(h, st + 36, 0x40000040); // initialized data | read
        return [.. h, .. sec];
    }

    private static byte[] VersionResource(IReadOnlyDictionary<string, string> values)
    {
        var strings = new List<byte>();
        foreach (var (k, v) in values)
        {
            strings.AddRange(Block(k, Encoding.Unicode.GetBytes(v + "\0"), (ushort)(v.Length + 1), 1, []));
        }

        var table = Block("040904B0", [], 0, 1, [.. strings]);
        var sfi = Block("StringFileInfo", [], 0, 1, table);
        var fixedInfo = new byte[52];
        BitConverter.GetBytes(0xFEEF04BDu).CopyTo(fixedInfo, 0);
        return Block("VS_VERSION_INFO", fixedInfo, 52, 0, sfi);
    }

    private static byte[] Block(string key, byte[] value, ushort valueLength, ushort type, byte[] children)
    {
        var b = new List<byte>(new byte[6]);
        b.AddRange(Encoding.Unicode.GetBytes(key + "\0"));
        Align(b, 4);
        b.AddRange(value);
        Align(b, 4);
        b.AddRange(children);
        Put16(b, 0, (ushort)b.Count);
        Put16(b, 2, valueLength);
        Put16(b, 4, type);
        return [.. b];
    }

    private static void Align(List<byte> b, int a)
    {
        while (b.Count % a != 0)
        {
            b.Add(0);
        }
    }

    private static void Put16(List<byte> b, int at, ushort v)
    {
        b[at] = (byte)v;
        b[at + 1] = (byte)(v >> 8);
    }

    private static void Put32(List<byte> b, int at, uint v)
    {
        for (var i = 0; i < 4; i++)
        {
            b[at + i] = (byte)(v >> (8 * i));
        }
    }
}

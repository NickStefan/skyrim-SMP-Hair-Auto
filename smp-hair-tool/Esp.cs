using System.IO.Compression;
using System.Text;

namespace SmpHairTool;

internal sealed record Subrecord(string Type, byte[] Data)
{
    public string Text => Encoding.Latin1.GetString(Data).TrimEnd('\0');
    public uint U32 => BitConverter.ToUInt32(Data, 0);
}

/// <summary>One plugin record with its subrecords (decompressed).</summary>
internal sealed class EspRecord
{
    public string Type = "";
    public uint Flags;
    public uint FormId;
    public uint VersionControl;
    public ushort FormVersion = 44;
    public ushort VersionControl2;
    public List<Subrecord> Subs = [];

    public string? EditorId => Subs.FirstOrDefault(s => s.Type == "EDID")?.Text;
    public string? Model => Subs.FirstOrDefault(s => s.Type == "MODL")?.Text;
}

/// <summary>The parts of a plugin this tool needs: its masters and its records of selected types.</summary>
internal sealed class EspFile
{
    public string Name = "";
    public string Path = "";
    public List<string> Masters = [];
    public List<EspRecord> Records = [];

    /// <summary>The plugin a form ID belongs to, using this file's master list.</summary>
    public string Owner(uint formId)
    {
        int idx = (int)(formId >> 24);
        return idx < Masters.Count ? Masters[idx] : Name;
    }

    /// <summary>Reads the TES4 header and the top-level groups of the given record types (TES5 SE format).</summary>
    public static EspFile Read(string path, params string[] types)
    {
        var f = new EspFile { Name = System.IO.Path.GetFileName(path), Path = path };
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);
        var tes4 = ReadRecord(br);
        f.Masters = tes4.Subs.Where(s => s.Type == "MAST").Select(s => s.Text).ToList();
        while (fs.Position < fs.Length)
        {
            string gtype = Ascii(br.ReadBytes(4));
            uint size = br.ReadUInt32();
            if (gtype != "GRUP") throw new InvalidDataException($"expected GRUP at {fs.Position - 8}");
            string label = Ascii(br.ReadBytes(4));
            br.ReadBytes(12);
            long end = fs.Position - 24 + size;
            if (!types.Contains(label)) { fs.Position = end; continue; }
            while (fs.Position < end)
            {
                var r = ReadRecord(br);
                if (types.Contains(r.Type)) f.Records.Add(r);
            }
        }
        return f;
    }

    private static string Ascii(byte[] b) => Encoding.ASCII.GetString(b);

    private static EspRecord ReadRecord(BinaryReader br)
    {
        var r = new EspRecord { Type = Ascii(br.ReadBytes(4)) };
        uint size = br.ReadUInt32();
        r.Flags = br.ReadUInt32();
        r.FormId = br.ReadUInt32();
        r.VersionControl = br.ReadUInt32();
        r.FormVersion = br.ReadUInt16();
        r.VersionControl2 = br.ReadUInt16();
        byte[] data = br.ReadBytes((int)size);
        if ((r.Flags & 0x00040000) != 0)
        {
            data = Inflate(data);
            r.Flags &= ~0x00040000u;
        }
        int i = 0; uint big = 0;
        while (i + 6 <= data.Length)
        {
            string st = Encoding.ASCII.GetString(data, i, 4);
            int sz = BitConverter.ToUInt16(data, i + 4);
            i += 6;
            if (st == "XXXX") { big = BitConverter.ToUInt32(data, i); i += sz; continue; }
            if (big != 0) { sz = (int)big; big = 0; }
            r.Subs.Add(new Subrecord(st, data[i..(i + sz)]));
            i += sz;
        }
        return r;
    }

    private static byte[] Inflate(byte[] data)
    {
        int len = BitConverter.ToInt32(data, 0);
        using var ms = new MemoryStream(data, 4, data.Length - 4);
        using var z = new ZLibStream(ms, CompressionMode.Decompress);
        var outBuf = new byte[len];
        int read = 0;
        while (read < len) { int n = z.Read(outBuf, read, len - read); if (n == 0) break; read += n; }
        return outBuf;
    }
}

/// <summary>Writes a small SSE plugin: TES4 header with masters, then one group per record type.</summary>
internal static class EspWriter
{
    public const uint LightFlag = 0x200;

    public static void Write(string path, IReadOnlyList<string> masters, IEnumerable<EspRecord> records, bool light, string author, string description)
    {
        var recs = records.ToList();
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        var tes4 = new EspRecord { Type = "TES4", Flags = light ? LightFlag : 0, FormVersion = 44 };
        var hedr = new byte[12];
        BitConverter.GetBytes(1.70f).CopyTo(hedr, 0);  // 1.70 keeps 0x800+ ESL form IDs valid on 1.5.97 without BEES
        BitConverter.GetBytes(recs.Count).CopyTo(hedr, 4);
        uint next = recs.Where(r => r.FormId >> 24 == masters.Count).Select(r => r.FormId & 0xFFFFFF).DefaultIfEmpty(0x7FFu).Max() + 1;
        BitConverter.GetBytes(next).CopyTo(hedr, 8);
        tes4.Subs.Add(new("HEDR", hedr));
        tes4.Subs.Add(new("CNAM", Z(author)));
        tes4.Subs.Add(new("SNAM", Z(description)));
        foreach (var m in masters)
        {
            tes4.Subs.Add(new("MAST", Z(m)));
            tes4.Subs.Add(new("DATA", new byte[8]));
        }
        WriteRecord(bw, tes4);

        foreach (var group in recs.GroupBy(r => r.Type))
        {
            using var gms = new MemoryStream();
            using (var gbw = new BinaryWriter(gms, Encoding.ASCII, leaveOpen: true))
                foreach (var r in group.OrderBy(r => r.FormId)) WriteRecord(gbw, r);
            bw.Write(Encoding.ASCII.GetBytes("GRUP"));
            bw.Write((uint)(gms.Length + 24));
            bw.Write(Encoding.ASCII.GetBytes(group.Key));
            bw.Write(0u);        // group type: top
            bw.Write(0u);        // timestamp
            bw.Write(0u);        // version control
            bw.Write(gms.ToArray());
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ms.ToArray());
    }

    public static byte[] Z(string s) => Encoding.Latin1.GetBytes(s + "\0");

    private static void WriteRecord(BinaryWriter bw, EspRecord r)
    {
        using var ms = new MemoryStream();
        foreach (var s in r.Subs)
        {
            if (s.Data.Length > ushort.MaxValue)
            {
                ms.Write(Encoding.ASCII.GetBytes("XXXX")); ms.Write(BitConverter.GetBytes((ushort)4)); ms.Write(BitConverter.GetBytes((uint)s.Data.Length));
                ms.Write(Encoding.ASCII.GetBytes(s.Type)); ms.Write(BitConverter.GetBytes((ushort)0));
            }
            else
            {
                ms.Write(Encoding.ASCII.GetBytes(s.Type)); ms.Write(BitConverter.GetBytes((ushort)s.Data.Length));
            }
            ms.Write(s.Data);
        }
        bw.Write(Encoding.ASCII.GetBytes(r.Type));
        bw.Write((uint)ms.Length);
        bw.Write(r.Flags);
        bw.Write(r.FormId);
        bw.Write(r.VersionControl);
        bw.Write(r.FormVersion);
        bw.Write(r.VersionControl2);
        bw.Write(ms.ToArray());
    }
}

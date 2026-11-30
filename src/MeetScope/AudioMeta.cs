using System.Buffers.Binary;
using System.Text;

namespace MeetScope;

/// <summary>Writes Author / Source / Website tags into M4A (MP4 iTunes-style metadata) and WAV (RIFF INFO) files.</summary>
static class AudioMeta
{
    public static void Stamp(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".m4a" or ".mp4") StampMp4(path);
            else if (ext == ".wav") StampWav(path);
        }
        catch (Exception ex) { Log.Write($"Audio metadata for {Path.GetFileName(path)}: {ex.Message}"); }
    }

    // ---------------- MP4 / M4A ----------------

    record struct Atom(string Type, long Start, long Size, int Header);

    static List<Atom> Children(byte[] b, long start, long end)
    {
        var list = new List<Atom>();
        long p = start;
        while (p + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan((int)p));
            var type = Encoding.Latin1.GetString(b, (int)p + 4, 4);
            int header = 8;
            if (size == 1) { size = (long)BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan((int)p + 8)); header = 16; }
            else if (size == 0) size = end - p;
            if (size < header || p + size > end) break;
            list.Add(new Atom(type, p, size, header));
            p += size;
        }
        return list;
    }

    static void StampMp4(string path)
    {
        var b = File.ReadAllBytes(path);
        var top = Children(b, 0, b.Length);
        var moov = top.FirstOrDefault(a => a.Type == "moov");
        if (moov.Type == null) return;

        // new moov = moov header + children without any old udta + our udta
        using var body = new MemoryStream();
        foreach (var c in Children(b, moov.Start + moov.Header, moov.Start + moov.Size))
            if (c.Type != "udta") body.Write(b, (int)c.Start, (int)c.Size);
        body.Write(Udta());
        var inner = body.ToArray();
        var newMoov = new byte[8 + inner.Length];
        BinaryPrimitives.WriteUInt32BigEndian(newMoov, (uint)newMoov.Length);
        Encoding.Latin1.GetBytes("moov").CopyTo(newMoov, 4);
        inner.CopyTo(newMoov, 8);

        // media data after moov moves: shift chunk offsets
        long delta = newMoov.Length - moov.Size;
        if (delta != 0 && top.Any(a => a.Type == "mdat" && a.Start > moov.Start))
            ShiftOffsets(newMoov, 8, newMoov.Length, delta, moov.Start + moov.Size);

        using var outMs = new MemoryStream(b.Length + newMoov.Length);
        outMs.Write(b, 0, (int)moov.Start);
        outMs.Write(newMoov);
        outMs.Write(b, (int)(moov.Start + moov.Size), (int)(b.Length - moov.Start - moov.Size));
        var tmp = path + ".tag";
        File.WriteAllBytes(tmp, outMs.ToArray());
        File.Move(tmp, path, overwrite: true);
    }

    static readonly string[] Containers = ["trak", "mdia", "minf", "stbl", "edts", "dinf"];

    static void ShiftOffsets(byte[] b, long start, long end, long delta, long oldMoovEnd)
    {
        foreach (var a in Children(b, start, end))
        {
            if (Containers.Contains(a.Type)) { ShiftOffsets(b, a.Start + a.Header, a.Start + a.Size, delta, oldMoovEnd); continue; }
            if (a.Type is not ("stco" or "co64")) continue;
            int p = (int)(a.Start + a.Header) + 4;           // skip version/flags
            int n = (int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p)); p += 4;
            for (int i = 0; i < n; i++)
            {
                if (a.Type == "stco")
                {
                    long v = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p));
                    if (v >= oldMoovEnd) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(p), (uint)(v + delta));
                    p += 4;
                }
                else
                {
                    long v = (long)BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(p));
                    if (v >= oldMoovEnd) BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(p), (ulong)(v + delta));
                    p += 8;
                }
            }
        }
    }

    static byte[] Box(string type, params byte[][] parts)
    {
        int len = 8 + parts.Sum(x => x.Length);
        var r = new byte[len];
        BinaryPrimitives.WriteUInt32BigEndian(r, (uint)len);
        Encoding.Latin1.GetBytes(type).CopyTo(r, 4);
        int o = 8;
        foreach (var x in parts) { x.CopyTo(r, o); o += x.Length; }
        return r;
    }

    static byte[] Data(string text) =>
        Box("data", [0, 0, 0, 1], [0, 0, 0, 0], Encoding.UTF8.GetBytes(text)); // type 1 = UTF-8

    static byte[] Freeform(string name, string value) =>
        Box("----",
            Box("mean", [0, 0, 0, 0], Encoding.UTF8.GetBytes("com.apple.iTunes")),
            Box("name", [0, 0, 0, 0], Encoding.UTF8.GetBytes(name)),
            Data(value));

    static byte[] Udta()
    {
        var hdlr = Box("hdlr", new byte[8], Encoding.Latin1.GetBytes("mdirappl"), new byte[9]);
        var ilst = Box("ilst",
            Box("©ART", Data(AppInfo.Author)),        // artist / author
            Box("©too", Data(AppInfo.Source)),        // encoding tool
            Box("©cmt", Data(AppInfo.Website)),       // comment
            Freeform("Author", AppInfo.Author),
            Freeform("Source", AppInfo.Source),
            Freeform("Website", AppInfo.Website));
        return Box("udta", Box("meta", [0, 0, 0, 0], hdlr, ilst));
    }

    // ---------------- WAV ----------------

    static void StampWav(string path)
    {
        var info = new MemoryStream();
        info.Write(Encoding.ASCII.GetBytes("INFO"));
        foreach (var (id, v) in new[] { ("IART", AppInfo.Author), ("ISFT", AppInfo.Source), ("ICMT", AppInfo.Website) })
        {
            var data = Encoding.UTF8.GetBytes(v + "\0");
            info.Write(Encoding.ASCII.GetBytes(id));
            Span<byte> n = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(n, (uint)data.Length);
            info.Write(n);
            info.Write(data);
            if (data.Length % 2 == 1) info.WriteByte(0);
        }
        var list = info.ToArray();
        using var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        Span<byte> head = stackalloc byte[12];
        f.ReadExactly(head);
        if (Encoding.ASCII.GetString(head[..4]) != "RIFF" || Encoding.ASCII.GetString(head[8..12]) != "WAVE") return;
        f.Seek(0, SeekOrigin.End);
        if (f.Length % 2 == 1) f.WriteByte(0);
        Span<byte> hdr = stackalloc byte[8];
        Encoding.ASCII.GetBytes("LIST").CopyTo(hdr);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[4..], (uint)list.Length);
        f.Write(hdr);
        f.Write(list);
        Span<byte> riff = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(riff, (uint)(f.Length - 8));
        f.Seek(4, SeekOrigin.Begin);
        f.Write(riff);
    }
}

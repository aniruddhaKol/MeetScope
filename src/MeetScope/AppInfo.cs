using System.Buffers.Binary;
using System.Text;

namespace MeetScope;

/// <summary>Author / source / website written into every file MeetScope generates.</summary>
public static class AppInfo
{
    public const string Author = "Aniruddha DuttaChowdhury";
    public const string Source = "MeetScope";
    public const string Website = "https://www.linkedin.com/in/adchowdhury/";

    /// <summary>The three values as an object for JSON files.</summary>
    public static object Generator => new { author = Author, source = Source, website = Website };

    /// <summary>"Author: ... | Source: ... | Website: ..." for text headers.</summary>
    public static string Line => $"Author: {Author} | Source: {Source} | Website: {Website}";
}

/// <summary>Adds tEXt chunks (Author, Source, Website) to a PNG file.</summary>
static class PngMeta
{
    public static void Stamp(string path)
    {
        try
        {
            var png = File.ReadAllBytes(path);
            // IEND is the last chunk: 4 length + "IEND" + 4 CRC
            int iend = png.Length - 12;
            if (iend < 8 || Encoding.ASCII.GetString(png, iend + 4, 4) != "IEND") return;
            using var ms = new MemoryStream();
            ms.Write(png, 0, iend);
            foreach (var (k, v) in new[] { ("Author", AppInfo.Author), ("Source", AppInfo.Source), ("Website", AppInfo.Website) })
                WriteChunk(ms, "tEXt", Encoding.Latin1.GetBytes(k + "\0" + v));
            ms.Write(png, iend, 12);
            File.WriteAllBytes(path, ms.ToArray());
        }
        catch (Exception ex) { Log.Write($"PNG metadata for {Path.GetFileName(path)}: {ex.Message}"); }
    }

    static void WriteChunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var t = Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        uint crc = Crc32(t, data);
        BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        s.Write(len);
    }

    static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    static uint Crc32(byte[] a, byte[] b)
    {
        uint c = 0xFFFFFFFFu;
        foreach (var x in a) c = Table[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (var x in b) c = Table[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}

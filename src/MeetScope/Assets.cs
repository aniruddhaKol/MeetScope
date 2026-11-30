using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace MeetScope;

/// <summary>Images and icons embedded in the exe (assets/*).</summary>
static class Assets
{
    public static Stream Open(string name) =>
        typeof(Assets).Assembly.GetManifestResourceStream("assets/" + name)
        ?? throw new FileNotFoundException($"Embedded asset missing: {name}");

    public static Bitmap Bitmap(string name)
    {
        using var s = Open(name);
        using var b = new Bitmap(s);
        return new Bitmap(b); // detached from the stream
    }

    public static Icon Icon(string name, Size size)
    {
        using var s = Open(name);
        return new Icon(s, size);
    }

    public static byte[] Bytes(string name)
    {
        using var s = Open(name);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public static float DpiScale()
    {
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        return g.DpiY / 96f;
    }

    /// <summary>Square icon scaled for DPI (size in logical pixels).</summary>
    public static Bitmap? Scaled(string name, int size)
    {
        try
        {
            using var src = Bitmap(name);
            int px = (int)Math.Round(size * DpiScale());
            var dst = new Bitmap(px, px, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(dst);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, 0, 0, px, px);
            return dst;
        }
        catch (Exception ex)
        {
            Log.Write($"Icon {name}: {ex.Message}");
            return null;
        }
    }
}

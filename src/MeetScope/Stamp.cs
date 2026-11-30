using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace MeetScope;

/// <summary>Author stamp, same style as the PDF footer: low opacity, tilted -6°.</summary>
static class Stamp
{
    public const float Opacity = 0.1f;
    public const float Angle = -6f;

    /// <summary>Faded, rotated stamp bitmap of the given height (logical pixels, scaled for DPI).</summary>
    public static Bitmap Faded(int height)
    {
        using var src = Assets.Bitmap("author-stamp.png");
        int h = (int)Math.Round(height * Assets.DpiScale());
        int w = (int)Math.Round(h * (double)src.Width / src.Height);
        double rad = Math.Abs(Angle) * Math.PI / 180;
        int bw = (int)Math.Ceiling(w * Math.Cos(rad) + h * Math.Sin(rad)) + 2;
        int bh = (int)Math.Ceiling(w * Math.Sin(rad) + h * Math.Cos(rad)) + 2;
        var dst = new Bitmap(bw, bh, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.TranslateTransform(bw / 2f, bh / 2f);
        g.RotateTransform(Angle);
        using var ia = new ImageAttributes();
        ia.SetColorMatrix(new ColorMatrix { Matrix33 = Opacity });
        g.DrawImage(src, new Rectangle(-w / 2, -h / 2, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
        return dst;
    }
}

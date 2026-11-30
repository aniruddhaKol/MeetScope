using System.Drawing.Imaging;

namespace MeetScope;

/// <summary>Measures what a control actually draws (its "ink"), so dialogs can align visible edges, not control boxes.</summary>
static class Ink
{
    /// <summary>Bounds of pixels that differ from the background.</summary>
    public static Rectangle Bounds(Bitmap b, Color bg, Rectangle area)
    {
        area.Intersect(new Rectangle(0, 0, b.Width, b.Height));
        if (area.IsEmpty) return Rectangle.Empty;
        int l = int.MaxValue, t = int.MaxValue, r = -1, btm = -1;
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var px = new byte[d.Stride * b.Height];
        System.Runtime.InteropServices.Marshal.Copy(d.Scan0, px, 0, px.Length);
        b.UnlockBits(d);
        for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
            {
                int i = y * d.Stride + x * 4;
                if (Math.Abs(px[i] - bg.B) + Math.Abs(px[i + 1] - bg.G) + Math.Abs(px[i + 2] - bg.R) <= 40) continue;
                if (x < l) l = x; if (x > r) r = x;
                if (y < t) t = y; if (y > btm) btm = y;
            }
        return r < 0 ? Rectangle.Empty : Rectangle.FromLTRB(l, t, r + 1, btm + 1);
    }

    public static Rectangle Bounds(Bitmap b, Color bg) => Bounds(b, bg, new Rectangle(0, 0, b.Width, b.Height));

    /// <summary>Renders a container as it would appear on the given background.</summary>
    public static Bitmap Render(Control c, Color bg)
    {
        var bmp = new Bitmap(Math.Max(1, c.Width), Math.Max(1, c.Height));
        using (var g = Graphics.FromImage(bmp)) g.Clear(bg);
        c.DrawToBitmap(bmp, new Rectangle(Point.Empty, c.Size));
        return bmp;
    }

    /// <summary>Control's bounds relative to an ancestor.</summary>
    public static Rectangle RectIn(Control child, Control ancestor)
    {
        var p = ancestor.PointToClient(child.PointToScreen(Point.Empty));
        return new Rectangle(p, child.Size);
    }

    /// <summary>
    /// Shifts <paramref name="text"/> (or the icon, if the text would have to move up): a single line of text
    /// is centred on the icon; two or more lines start level with the icon top.
    /// </summary>
    public static void AlignTops(Control container, Control icon, Control text, Color bg)
    {
        container.PerformLayout();
        using var bmp = Render(container, bg);
        var iconInk = Bounds(bmp, bg, RectIn(icon, container));
        var textInk = Bounds(bmp, bg, RectIn(text, container));
        if (iconInk.IsEmpty || textInk.IsEmpty) return;
        // a single line is centred on the icon; two or more lines start level with the icon top
        int lineHeight = TextRenderer.MeasureText("Ag", text.Font).Height;
        bool singleLine = textInk.Height < lineHeight * 1.5;
        int delta = singleLine
            ? (iconInk.Top + iconInk.Height / 2) - (textInk.Top + textInk.Height / 2)
            : iconInk.Top - textInk.Top; // > 0: text is too high
        if (delta == 0) return;
        if (text.Margin.Top + delta >= 0)
            text.Margin = new Padding(text.Margin.Left, text.Margin.Top + delta, text.Margin.Right, text.Margin.Bottom);
        else
            icon.Margin = new Padding(icon.Margin.Left, icon.Margin.Top - delta - text.Margin.Top, icon.Margin.Right, icon.Margin.Bottom);
        container.PerformLayout();
    }
}

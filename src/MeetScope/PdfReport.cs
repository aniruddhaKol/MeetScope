using System.Drawing.Imaging;
using System.Globalization;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace MeetScope;

/// <summary>
/// report.pdf: meeting header, then each screenshot with the discussion while it was on screen.
/// Footer on every page: "Powered by Quadrafort" (left), author stamp + "n / N" (right).
/// </summary>
sealed class PdfReport
{
    const double PageW = 595.28, PageH = 841.89, Margin = 42, FooterH = 34;
    const string FontName = "Segoe UI", IndicFont = "Nirmala UI", SymbolFont = "Segoe UI Symbol";

    static readonly XColor Ink = XColor.FromArgb(33, 37, 41);
    static readonly XColor Muted = XColor.FromArgb(108, 117, 125);
    static readonly XColor Accent = XColor.FromArgb(30, 58, 110);
    static readonly XColor Rule = XColor.FromArgb(222, 226, 230);

    readonly ReportConfig _cfg;
    readonly string _folder;
    readonly SessionInfo _info;
    readonly List<ScreenshotInfo> _shots;
    readonly List<Segment> _segments;
    readonly PdfDocument _doc = new();
    XGraphics? _g;
    double _y;

    readonly XFont _title = new(FontName, 18, XFontStyleEx.Bold);
    readonly XFont _h2 = new(FontName, 12, XFontStyleEx.Bold);
    readonly XFont _body = new(FontName, 9.5);
    readonly XFont _bodyBold = new(FontName, 9.5, XFontStyleEx.Bold);
    readonly XFont _small = new(FontName, 8);
    readonly XFont _smallBold = new(FontName, 8, XFontStyleEx.Bold);

    static PdfReport()
    {
        if (GlobalFontSettings.FontResolver == null) GlobalFontSettings.FontResolver = new WindowsFontResolver();
    }

    public PdfReport(ReportConfig cfg, string folder, SessionInfo info, List<ScreenshotInfo> shots, List<Segment> segments)
    {
        _cfg = cfg; _folder = folder; _info = info; _shots = shots; _segments = segments;
    }

    public void Save(string path)
    {
        _doc.Info.Title = _info.Title;
        _doc.Info.Creator = "MeetScope";
        _doc.Info.Author = "MeetScope - Quadrafort";

        NewPage();
        Header();

        var general = _segments.Where(s => s.Screenshot == null).ToList();
        if (general.Count > 0)
        {
            Heading("General discussion", "Speech while no screenshot was on screen");
            Discussion(general);
        }

        for (int i = 0; i < _shots.Count; i++)
        {
            var s = _shots[i];
            Space(14);
            Ensure(20 + ImageHeight(s) + 6); // keep heading and image together
            Heading($"Screenshot {i + 1} of {_shots.Count}", $"{ScreenWatcher.Offset(s.T)} - {ScreenWatcher.Offset(s.Until)}");
            Image(s);
            Discussion(_segments.Where(x => x.Screenshot == s.Id).ToList());
        }

        if (_shots.Count == 0 && _segments.Count == 0)
            Paragraph("Nothing was captured in this session.", _body, Muted);

        _g?.Dispose();
        Footers();
        _doc.Save(path);
    }

    // ---------- layout ----------

    void NewPage()
    {
        _g?.Dispose();
        var page = _doc.AddPage();
        page.Width = XUnit.FromPoint(PageW);
        page.Height = XUnit.FromPoint(PageH);
        _g = XGraphics.FromPdfPage(page);
        _y = Margin;
    }

    double Bottom => PageH - Margin - FooterH;

    void Ensure(double h)
    {
        if (_y + h > Bottom) NewPage();
    }

    void Space(double h) => _y += h;

    static readonly XColor CardFill = XColor.FromArgb(248, 249, 251);
    static readonly XColor IconInk = XColor.FromArgb(73, 80, 87);
    static readonly XColor Green = XColor.FromArgb(25, 135, 84);

    /// <summary>Centred meeting name, then one card row: date | duration | screenshots, spread equally.</summary>
    void Header()
    {
        var g = _g!;
        double w = PageW - 2 * Margin;
        foreach (var line in Wrap(_info.Title, _title, w))
        {
            g.DrawString(line, _title, new XSolidBrush(Accent), new XRect(Margin, _y, w, 24), XStringFormats.TopCenter);
            _y += 24;
        }
        _y += 8;

        const double h = 54, r = 8;
        double x0 = Margin, y0 = _y, colW = w / 3;
        g.DrawRoundedRectangle(new XPen(Rule, 0.75), new XSolidBrush(CardFill), x0, y0, w, h, r * 2, r * 2);
        var sep = new XPen(Rule, 0.75);
        g.DrawLine(sep, x0 + colW, y0 + 12, x0 + colW, y0 + h - 12);
        g.DrawLine(sep, x0 + 2 * colW, y0 + 12, x0 + 2 * colW, y0 + h - 12);

        var start = _info.Start.LocalDateTime;
        var date = start.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) + " \u00B7 " + start.ToString("HH:mm", CultureInfo.InvariantCulture);
        var day = start.ToString("dddd", CultureInfo.InvariantCulture);
        int n = _shots.Count;

        // date: value on top, weekday below
        Cell(x0, y0, colW, h, CalendarIcon, date, _value, Ink, day, _label, Muted);
        // duration / screenshots: label on top, value below
        Cell(x0 + colW, y0, colW, h, StopwatchIcon, "Duration", _label, Muted, ScreenWatcher.Offset(_info.DurationSec), _value, Ink);
        Cell(x0 + 2 * colW, y0, colW, h, ScreenshotsIcon, n == 1 ? "Screenshot" : "Screenshots", _label, Muted,
            n.ToString("00", CultureInfo.InvariantCulture), _value, Green);

        _y = y0 + h + 14;
    }

    readonly XFont _label = new(FontName, 8.5);
    readonly XFont _value = new(FontName, 12, XFontStyleEx.Bold);

    /// <summary>Icon + two text lines, centred as a group inside its column.</summary>
    void Cell(double x, double y, double w, double h, Action<XGraphics, double, double, double> icon,
              string top, XFont topFont, XColor topColor, string bottom, XFont bottomFont, XColor bottomColor)
    {
        var g = _g!;
        const double iconSize = 18, gap = 9;
        double textW = Math.Max(g.MeasureString(top, topFont).Width, g.MeasureString(bottom, bottomFont).Width);
        double gx = x + (w - (iconSize + gap + textW)) / 2;
        double cy = y + h / 2;
        icon(g, gx, cy - iconSize / 2, iconSize);
        double tx = gx + iconSize + gap;
        double topH = topFont.Size * 1.25, bottomH = bottomFont.Size * 1.25;
        double ty = cy - (topH + bottomH) / 2;
        g.DrawString(top, topFont, new XSolidBrush(topColor), tx, ty + topFont.Size);
        g.DrawString(bottom, bottomFont, new XSolidBrush(bottomColor), tx, ty + topH + bottomFont.Size);
    }

    static XPen IconPen => new(IconInk, 1.3) { LineCap = XLineCap.Round, LineJoin = XLineJoin.Round };

    static void CalendarIcon(XGraphics g, double x, double y, double s)
    {
        var p = IconPen;
        g.DrawRoundedRectangle(p, x + s * 0.08, y + s * 0.16, s * 0.84, s * 0.78, s * 0.3, s * 0.3);
        g.DrawLine(p, x + s * 0.08, y + s * 0.38, x + s * 0.92, y + s * 0.38);
        g.DrawLine(p, x + s * 0.3, y + s * 0.04, x + s * 0.3, y + s * 0.24);
        g.DrawLine(p, x + s * 0.7, y + s * 0.04, x + s * 0.7, y + s * 0.24);
        var dot = new XSolidBrush(IconInk);
        foreach (var (dx, dy) in new[] { (0.3, 0.56), (0.5, 0.56), (0.7, 0.56), (0.3, 0.76), (0.5, 0.76) })
            g.DrawEllipse(dot, x + s * dx - s * 0.045, y + s * dy - s * 0.045, s * 0.09, s * 0.09);
    }

    static void StopwatchIcon(XGraphics g, double x, double y, double s)
    {
        var p = IconPen;
        double cx = x + s * 0.5, cy = y + s * 0.58, r = s * 0.38;
        g.DrawEllipse(p, cx - r, cy - r, 2 * r, 2 * r);
        g.DrawLine(p, x + s * 0.36, y + s * 0.04, x + s * 0.64, y + s * 0.04);
        g.DrawLine(p, cx, cy, cx, cy - r * 0.6);
    }

    static void ScreenshotsIcon(XGraphics g, double x, double y, double s)
    {
        var p = IconPen;
        // back card (tilted) and front picture card
        var st = g.Save();
        g.RotateAtTransform(-14, new XPoint(x + s * 0.55, y + s * 0.4));
        g.DrawRoundedRectangle(p, x + s * 0.3, y + s * 0.06, s * 0.6, s * 0.6, s * 0.2, s * 0.2);
        g.Restore(st);
        g.DrawRoundedRectangle(p, new XSolidBrush(CardFill), x + s * 0.06, y + s * 0.32, s * 0.6, s * 0.6, s * 0.2, s * 0.2);
        g.DrawLines(p, [new XPoint(x + s * 0.14, y + s * 0.84), new XPoint(x + s * 0.32, y + s * 0.62),
                        new XPoint(x + s * 0.44, y + s * 0.74), new XPoint(x + s * 0.52, y + s * 0.66), new XPoint(x + s * 0.62, y + s * 0.8)]);
        g.DrawEllipse(p, x + s * 0.44, y + s * 0.42, s * 0.1, s * 0.1);
    }

    void Heading(string text, string sub)
    {
        Ensure(40);
        var g = _g!;
        g.DrawString(text, _h2, new XSolidBrush(Accent), Margin, _y + 12);
        var w = g.MeasureString(text, _h2).Width;
        g.DrawString(sub, _small, new XSolidBrush(Muted), Margin + w + 10, _y + 12);
        _y += 20;
    }

    void Image(ScreenshotInfo s)
    {
        var path = Path.Combine(_folder, s.File);
        if (!File.Exists(path)) return;
        using var img = LoadImage(path);
        double maxW = PageW - 2 * Margin;
        double w = maxW, h = w * img.PixelHeight / img.PixelWidth;
        double maxH = Bottom - Margin - 30;
        if (h > maxH) { h = maxH; w = h * img.PixelWidth / img.PixelHeight; }
        Ensure(h + 6);
        _g!.DrawImage(img, Margin, _y, w, h);
        _g.DrawRectangle(new XPen(Rule, 0.75), Margin, _y, w, h);
        _y += h + 8;
    }

    double ImageHeight(ScreenshotInfo s)
    {
        if (s.Width <= 0 || s.Height <= 0) return 200;
        double w = PageW - 2 * Margin, h = w * s.Height / s.Width;
        return Math.Min(h, Bottom - Margin - 30);
    }

    XImage LoadImage(string path)
    {
        if (!_cfg.PdfImages.Equals("jpeg", StringComparison.OrdinalIgnoreCase)) return XImage.FromFile(path);
        using var bmp = new Bitmap(path);
        var ms = new MemoryStream();
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Clamp(_cfg.JpegQuality, 30, 100));
        bmp.Save(ms, codec, ep);
        ms.Position = 0;
        return XImage.FromStream(ms);
    }

    void Discussion(List<Segment> segs)
    {
        if (segs.Count == 0)
        {
            Paragraph("No speech while this was on screen.", _small, Muted);
            return;
        }
        double textX = Margin + 112, textW = PageW - Margin - textX;
        foreach (var s in segs)
        {
            Ensure(14);
            var g = _g!;
            g.DrawString(ScreenWatcher.Offset(s.T), _small, new XSolidBrush(Muted), Margin, _y + 9);
            var who = Fit(s.Speaker, _bodyBold, 62);
            g.DrawString(who, _bodyBold, new XSolidBrush(Accent), Margin + 46, _y + 9);
            DrawWrapped(s.Text, FontFor(s.Text, _body), Ink, textX, textW, 12.5);
            _y += 2;
        }
    }

    void Paragraph(string text, XFont font, XColor color)
    {
        Ensure(14);
        DrawWrapped(text, font, color, Margin, PageW - 2 * Margin, font.Size + 3.5);
        _y += 4;
    }

    /// <summary>Word-wraps text at the current y, breaking pages as needed.</summary>
    void DrawWrapped(string text, XFont font, XColor color, double x, double width, double lineH)
    {
        var brush = new XSolidBrush(color);
        foreach (var line in Wrap(text, font, width))
        {
            Ensure(lineH);
            _g!.DrawString(line, font, brush, x, _y + font.Size);
            _y += lineH;
        }
    }

    IEnumerable<string> Wrap(string text, XFont font, double width)
    {
        foreach (var para in text.Replace("\r", "").Split('\n'))
        {
            var words = para.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var line = "";
            foreach (var word in words)
            {
                var test = line.Length == 0 ? word : line + " " + word;
                if (_g!.MeasureString(test, font).Width <= width || line.Length == 0) { line = test; continue; }
                yield return line;
                line = word;
            }
            if (line.Length > 0) yield return line;
        }
    }

    string Fit(string text, XFont font, double width)
    {
        if (_g!.MeasureString(text, font).Width <= width) return text;
        while (text.Length > 1 && _g.MeasureString(text + "...", font).Width > width) text = text[..^1];
        return text + "...";
    }

    static readonly Dictionary<double, XFont> IndicCache = [];
    static XFont FontFor(string text, XFont latin)
    {
        if (!text.Any(c => c > 'ɏ')) return latin;
        if (!IndicCache.TryGetValue(latin.Size, out var f))
        {
            try { f = new XFont(IndicFont, latin.Size); }
            catch (Exception ex) { Log.Write($"Indic font unavailable: {ex.Message}"); f = latin; }
            IndicCache[latin.Size] = f;
        }
        return f;
    }

    // ---------- footer ----------

    /// <summary>Slim footer: hairline, "Powered by Quadrafort" left; faded stamp + "n / N" right.</summary>
    void Footers()
    {
        using var qStream = new MemoryStream(Assets.Bytes("quadrafort-q.png"));
        using var q = XImage.FromStream(qStream);
        using var stampStream = FadedStamp(Stamp.Opacity);
        using var stamp = XImage.FromStream(stampStream);
        var font = new XFont(FontName, 7);
        var fontBold = new XFont(FontName, 7, XFontStyleEx.Bold);
        var bolt = new XFont(SymbolFont, 7);
        var soft = new XSolidBrush(XColor.FromArgb(134, 142, 150));
        var hair = new XPen(XColor.FromArgb(233, 236, 239), 0.5);
        int total = _doc.PageCount;

        for (int i = 0; i < total; i++)
        {
            using var g = XGraphics.FromPdfPage(_doc.Pages[i], XGraphicsPdfPageOptions.Append);
            double baseY = PageH - Margin + 8;
            g.DrawLine(hair, Margin, baseY - 12, PageW - Margin, baseY - 12);

            // left: ⚡ Powered by [Q]uadrafort
            double x = Margin;
            g.DrawString("\u26A1", bolt, new XSolidBrush(XColor.FromArgb(245, 160, 30)), x, baseY);
            x += g.MeasureString("\u26A1", bolt).Width + 1.5;
            g.DrawString("Powered by ", font, soft, x, baseY);
            x += g.MeasureString("Powered by ", font).Width;
            double qh = 7.8;
            g.DrawImage(q, x, baseY - qh + 1.3, qh, qh);
            x += qh + 0.3;
            g.DrawString("uadrafort", fontBold, soft, x, baseY);

            // right: [stamp] n / N
            var pageText = $"{i + 1} / {total}";
            double pw = g.MeasureString(pageText, font).Width;
            double px = PageW - Margin - pw;
            g.DrawString(pageText, font, soft, px, baseY);

            double sh = 11, sw = sh * stamp.PixelWidth / stamp.PixelHeight;
            double sx = px - 8 - sw, sy = baseY - sh + 2.2;
            var state = g.Save();
            g.RotateAtTransform(Stamp.Angle, new XPoint(sx + sw / 2, sy + sh / 2));
            g.DrawImage(stamp, sx, sy, sw, sh);
            g.Restore(state);
        }
    }

    /// <summary>Copy of the stamp PNG with its alpha scaled (PDF images carry opacity in their alpha mask).</summary>
    static MemoryStream FadedStamp(float opacity)
    {
        using var src = Assets.Bitmap("author-stamp.png");
        using var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            var cm = new ColorMatrix { Matrix33 = opacity };
            using var ia = new ImageAttributes();
            ia.SetColorMatrix(cm);
            g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
        }
        var ms = new MemoryStream();
        dst.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        return ms;
    }
}

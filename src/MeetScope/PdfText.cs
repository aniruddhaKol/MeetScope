using System.Runtime.InteropServices;
using System.Text;

namespace MeetScope;

/// <summary>
/// Keeps PDF text readable: characters the report font cannot draw (which would show as boxes),
/// and Whisper's broken characters, are replaced by "…".
/// </summary>
static class PdfText
{
    [StructLayout(LayoutKind.Sequential)] struct WCRANGE { public ushort wcLow; public ushort cGlyphs; }

    [DllImport("gdi32.dll")] static extern uint GetFontUnicodeRanges(IntPtr hdc, IntPtr lpgs);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

    static readonly Dictionary<string, List<(int Low, int High)>> Cache = [];

    /// <summary>Unicode ranges the font has glyphs for (asked from Windows).</summary>
    static List<(int, int)> Ranges(string family)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(family, out var r)) return r;
            r = [];
            try
            {
                using var font = new Font(family, 10);
                using var g = Graphics.FromHwnd(IntPtr.Zero);
                var hdc = g.GetHdc();
                var hfont = font.ToHfont();
                var old = SelectObject(hdc, hfont);
                uint size = GetFontUnicodeRanges(hdc, IntPtr.Zero);
                var buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    GetFontUnicodeRanges(hdc, buf);
                    int count = Marshal.ReadInt32(buf, 12);           // GLYPHSET.cRanges
                    for (int i = 0; i < count; i++)
                    {
                        var w = Marshal.PtrToStructure<WCRANGE>(buf + 16 + i * 4);
                        r.Add((w.wcLow, w.wcLow + w.cGlyphs - 1));
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                    SelectObject(hdc, old);
                    DeleteObject(hfont);
                    g.ReleaseHdc(hdc);
                }
            }
            catch (Exception ex) { Log.Write($"Font coverage for {family}: {ex.Message}"); }
            Cache[family] = r;
            return r;
        }
    }

    static bool Drawable(char c, List<(int Low, int High)> ranges)
    {
        if (c == '�' || char.IsSurrogate(c) || char.IsControl(c)) return false;
        if (c < 0x250) return true;                              // Latin is always there
        if (ranges.Count == 0) return false;
        foreach (var (lo, hi) in ranges) if (c >= lo && c <= hi) return true;
        return false;
    }

    /// <summary>True when the text has letters outside Latin (Hindi, Bengali, Arabic, Cyrillic...): these are drawn by Windows.</summary>
    public static bool NeedsShaping(string text) =>
        text.Any(c => c > 0x24F && char.IsLetter(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark
                                                       or System.Globalization.UnicodeCategory.SpacingCombiningMark && c > 0x24F);

    /// <summary>Replaces each run of undrawable characters with "…"; a line with nothing readable becomes "…".</summary>
    public static string Clean(string text, string family = "Segoe UI")
    {
        var ranges = Ranges(family);
        var sb = new StringBuilder(text.Length);
        bool inGap = false;
        foreach (var c in text)
        {
            if (Drawable(c, ranges) || (char.IsWhiteSpace(c) && !inGap)) { sb.Append(c); inGap = false; continue; }
            if (char.IsWhiteSpace(c)) continue;                  // spaces inside an unreadable run
            if (!inGap) { sb.Append('…'); inGap = true; }
        }
        var s = sb.ToString().Trim();
        // collapse "… …" into one
        while (s.Contains("… …")) s = s.Replace("… …", "…");
        while (s.Contains("……")) s = s.Replace("……", "…");
        // nothing readable left (only dots and punctuation): a single "…"
        return s.Any(char.IsLetterOrDigit) ? s : "…";
    }
}
